using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace NUCFix.Osd
{
    internal static class OsdConfig
    {
        public static string PipeName
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("NUCFIX_OSD_PIPE");
                return string.IsNullOrEmpty(v) ? "NUCFix.Osd.v1" : v;
            }
        }
    }

    internal enum OsdFrameAction
    {
        Ignore,
        Stop,
        Render
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest") return OsdSelfTest.Run();

            string pipe = OsdConfig.PipeName;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pipe" && i + 1 < args.Length) pipe = args[++i];
                else if (args[i] == "--help")
                {
                    Console.WriteLine("NUCFix.Osd [--pipe <name>] [--selftest]");
                    return 0;
                }
            }

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // The pipe is single-client and the hotkeys are per-binding, so a second renderer can
            // win the hotkey registration while losing the pipe and then silently drop intents.
            // One renderer per pipe name, first one wins.
            Mutex instance = new Mutex(false, "Local\\NUCFix.Osd.instance." + pipe);
            bool ownsInstance;
            try { ownsInstance = instance.WaitOne(0); }
            catch (AbandonedMutexException) { ownsInstance = true; }
            if (!ownsInstance)
            {
                Console.WriteLine("another renderer already owns " + pipe + "; exiting");
                return 0;
            }

            OsdOverlay overlay = new OsdOverlay();
            ArmOverlay(overlay);
            OsdClient client = new OsdClient(pipe);
            HotkeyHost hotkeys = new HotkeyHost();
            // Turning toasts off must silence the renderer, including the hotkey feedback below.
            // An unknown flag leaves the last settled value alone, as DecideFrame does.
            bool renderEnabled = false;
            hotkeys.Pressed += delegate(string item)
            {
                if (client.SendIntent(item)) return;
                if (renderEnabled) PresentIfAllowed(overlay, OsdCodes.DescribeCoreLost());
            };
            hotkeys.Tick();

            // CapsLock and NumLock come from the local system key state on the raw key-down: the
            // vendor's status is unreliable and its callback lands ~200ms later. Core drops those
            // two vendor codes, so this is the only trigger and the text is read here.
            hotkeys.LocalToggle += delegate(string toggle)
            {
                if (!renderEnabled) return;
                string text = toggle == "CapsLock"
                    ? OsdCodes.DescribeCaps(OsdKeyState.CapsOn())
                    : OsdCodes.DescribeNumPad(OsdKeyState.NumPadOn());
                PresentIfAllowed(overlay, text);
            };

            DispatcherTimer hotkeyPoll = new DispatcherTimer();
            hotkeyPoll.Interval = TimeSpan.FromSeconds(1);
            hotkeyPoll.Tick += delegate { hotkeys.Tick(); };
            hotkeyPoll.Start();

            long lastSeq = -1;
            bool primed = false;

            client.Frame += delegate(Dictionary<string, object> frame)
            {
                app.Dispatcher.BeginInvoke((Action)delegate
                {
                    renderEnabled = RenderFlag(frame, renderEnabled);
                    OsdFrameAction action = DecideFrame(frame, hotkeys.Enabled);
                    if (action == OsdFrameAction.Stop)
                    {
                        Stop(app, client, overlay);
                        return;
                    }
                    if (action == OsdFrameAction.Ignore) return;

                    long seq = ReadSeq(frame);
                    // The first frame after a connect is current state, not a new key press:
                    // replaying it would toast a code the user already saw.
                    if (!primed)
                    {
                        primed = true;
                        lastSeq = seq;
                        return;
                    }
                    if (seq == lastSeq) return;
                    lastSeq = seq;

                    string type = frame.ContainsKey("type") ? frame["type"] as string : null;
                    string text = OsdCodes.Describe(type, OsdCodes.ParseStatus(
                        frame.ContainsKey("status") ? frame["status"] : null));
                    if (text.Length == 0) return;
                    PresentIfAllowed(overlay, text);
                });
            };

            overlay.PowerToast += delegate(string text)
            {
                app.Dispatcher.BeginInvoke((Action)delegate
                {
                    if (!renderEnabled) return;
                    PresentIfAllowed(overlay, text);
                });
            };

            client.Exhausted += delegate
            {
                app.Dispatcher.BeginInvoke((Action)delegate { Stop(app, client, overlay); });
            };

            app.Exit += delegate { hotkeyPoll.Stop(); hotkeys.Stop(); client.Stop(); };
            // Prewarm on idle so the first hotkey after logon skips WPF layered-window and font
            // initialization without delaying pipe connect or hotkey registration.
            app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate
            {
                ShowInFullscreen();
                overlay.WarmUp();
            });
            client.Start();
            app.Run();
            return 0;
        }

        private static void Stop(Application app, OsdClient client, OsdOverlay overlay)
        {
            client.Stop();
            overlay.HidePanel();
            app.Shutdown();
        }

        // The toast window is only created on the first Present, so a session that never toasts
        // would have no HWND and miss every WM_POWERBROADCAST. EnsureHandle creates the same
        // window hidden and raises SourceInitialized, which installs the extended styles and the
        // WndProc hook; the first Show then reuses that handle.
        internal static void ArmOverlay(OsdOverlay overlay)
        {
            new System.Windows.Interop.WindowInteropHelper(overlay).EnsureHandle();
            overlay.ArmPowerBaseline();
        }

        private static void PresentIfAllowed(OsdOverlay overlay, string text)
        {
            if (text.Length == 0) return;
            if (!ShowInFullscreen() && FullscreenDetector.IsForegroundFullscreen()) return;
            overlay.Present(text);
        }

        internal static bool ShowInFullscreen()
        {
            Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix");
            if (key == null) return false;
            using (key)
            {
                return FullscreenDetector.ParseShowFlag(key.GetValue("OsdShowInFullscreen"));
            }
        }

        // Only a settled "off" ends the process, and only when hotkeys are off too: the renderer
        // also hosts the global hotkeys, so turning toasts off must not kill them. A Core that has
        // not read the flag yet pushes enabled=false too, and exiting on that frame would leave
        // nothing to relaunch us.
        internal static OsdFrameAction DecideFrame(Dictionary<string, object> frame, bool hotkeyEnabled)
        {
            if (frame == null) return OsdFrameAction.Ignore;
            object rawKnown;
            if (!frame.TryGetValue("known", out rawKnown) || !(rawKnown is bool) || !(bool)rawKnown)
                return OsdFrameAction.Ignore;
            object rawEnabled;
            bool enabled = frame.TryGetValue("enabled", out rawEnabled) && rawEnabled is bool && (bool)rawEnabled;
            if (enabled) return OsdFrameAction.Render;
            return hotkeyEnabled ? OsdFrameAction.Ignore : OsdFrameAction.Stop;
        }

        // Whether toasts may be drawn at all, including the hotkey feedback. An unknown flag keeps
        // the last settled value: a Core that has not read the switch yet must not silence it.
        internal static bool RenderFlag(Dictionary<string, object> frame, bool previous)
        {
            if (frame == null) return previous;
            object rawKnown;
            if (!frame.TryGetValue("known", out rawKnown) || !(rawKnown is bool) || !(bool)rawKnown)
                return previous;
            object rawEnabled;
            return frame.TryGetValue("enabled", out rawEnabled) && rawEnabled is bool && (bool)rawEnabled;
        }

        private static long ReadSeq(Dictionary<string, object> frame)
        {
            object raw;
            if (!frame.TryGetValue("seq", out raw)) return 0;
            try { return Convert.ToInt64(raw, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }
    }
}