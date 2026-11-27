using System;
using System.Collections.Generic;
using System.Globalization;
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

            OsdOverlay overlay = new OsdOverlay();
            OsdClient client = new OsdClient(pipe);

            long lastSeq = -1;
            bool primed = false;

            client.Frame += delegate(Dictionary<string, object> frame)
            {
                app.Dispatcher.BeginInvoke((Action)delegate
                {
                    OsdFrameAction action = DecideFrame(frame);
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
                    string text = type == "CapsLock"
                        ? OsdCodes.DescribeCaps(OsdKeyState.CapsOn())
                        : OsdCodes.Describe(type, OsdCodes.ParseStatus(
                            frame.ContainsKey("status") ? frame["status"] : null));
                    if (text.Length == 0) return;
                    PresentIfAllowed(overlay, text);
                });
            };

            overlay.PowerToast += delegate(string text)
            {
                app.Dispatcher.BeginInvoke((Action)delegate { PresentIfAllowed(overlay, text); });
            };

            client.Exhausted += delegate
            {
                app.Dispatcher.BeginInvoke((Action)delegate { Stop(app, client, overlay); });
            };

            app.Exit += delegate { client.Stop(); };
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

        // Only a settled "off" ends the process. A Core that has not read the flag yet pushes
        // enabled=false too, and exiting on that frame would leave nothing to relaunch us.
        internal static OsdFrameAction DecideFrame(Dictionary<string, object> frame)
        {
            if (frame == null) return OsdFrameAction.Ignore;
            object rawKnown;
            if (!frame.TryGetValue("known", out rawKnown) || !(rawKnown is bool) || !(bool)rawKnown)
                return OsdFrameAction.Ignore;
            object rawEnabled;
            bool enabled = frame.TryGetValue("enabled", out rawEnabled) && rawEnabled is bool && (bool)rawEnabled;
            return enabled ? OsdFrameAction.Render : OsdFrameAction.Stop;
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