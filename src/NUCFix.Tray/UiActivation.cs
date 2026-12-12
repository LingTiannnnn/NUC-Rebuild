using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace NUCFix.Tray
{
    internal static class UiActivation
    {
        private const string UiProcessName = "NUCFix.Ui";
        private const int SwShow = 5;
        private const int SwRestore = 9;

        public static string ResolveUiPath(string baseDir)
        {
            return ResolveUiPath(baseDir, File.Exists);
        }

        // Installed layout keeps every exe together; the dev layout has the UI one project over.
        internal static string ResolveUiPath(string baseDir, Func<string, bool> exists)
        {
            string direct = Path.Combine(baseDir, "NUCFix.Ui.exe");
            if (exists(direct)) return direct;

            string dev;
            try
            {
                dev = Path.GetFullPath(Path.Combine(baseDir,
                    "..", "..", "NUCFix.Ui", "bin", "NUCFix.Ui.exe"));
            }
            catch
            {
                return direct;
            }
            return exists(dev) ? dev : direct;
        }

        public static bool FocusOrLaunch(string uiPath, int sessionId, out bool launched, out string error)
        {
            launched = false;
            error = null;

            IntPtr window = FindMainWindow(sessionId);
            if (window == IntPtr.Zero && AnyProcess(sessionId))
            {
                // A resident console has no window; ask it to show one. No-op when nobody is
                // resident, so the "building its window" case below is unchanged.
                UiWake.TrySignal();

                // A UI that is still building its window must not be started twice.
                for (int attempt = 0; attempt < 20 && window == IntPtr.Zero; attempt++)
                {
                    Thread.Sleep(100);
                    window = FindMainWindow(sessionId);
                }
            }

            if (window != IntPtr.Zero)
            {
                Focus(window);
                return true;
            }
            if (AnyProcess(sessionId)) return true;

            if (string.IsNullOrEmpty(uiPath) || !File.Exists(uiPath))
            {
                error = "NUCFix.Ui.exe not found";
                return false;
            }

            try
            {
                // explorer starts the UI outside Core's kill-on-close job.
                ProcessStartInfo info = new ProcessStartInfo("explorer.exe", "\"" + uiPath + "\"");
                info.UseShellExecute = false;
                Process.Start(info);
                launched = true;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name;
                return false;
            }
        }

        private static IntPtr FindMainWindow(int sessionId)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(UiProcessName); }
            catch { return IntPtr.Zero; }

            IntPtr found = IntPtr.Zero;
            foreach (Process process in processes)
            {
                try
                {
                    if (process.SessionId != sessionId) continue;
                    if (process.MainWindowHandle != IntPtr.Zero)
                    {
                        found = process.MainWindowHandle;
                        break;
                    }
                }
                catch
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
            return found;
        }

        private static bool AnyProcess(int sessionId)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(UiProcessName); }
            catch { return false; }

            bool found = false;
            foreach (Process process in processes)
            {
                try
                {
                    if (process.SessionId == sessionId)
                    {
                        found = true;
                        break;
                    }
                }
                catch
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
            return found;
        }

        // A visible panel that never got activation would never receive Deactivate; the same
        // attach trick as window focusing forces it when the foreground lock refuses.
        internal static bool EnsureForeground(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            if (NativeMethods.GetForegroundWindow() == window) return true;
            if (NativeMethods.SetForegroundWindow(window)) return true;

            uint current = NativeMethods.GetCurrentThreadId();
            uint foreground = NativeMethods.GetWindowThreadProcessId(
                NativeMethods.GetForegroundWindow(), IntPtr.Zero);
            if (foreground == 0 || foreground == current) return false;
            if (!NativeMethods.AttachThreadInput(current, foreground, true)) return false;

            try { NativeMethods.SetForegroundWindow(window); }
            finally { NativeMethods.AttachThreadInput(current, foreground, false); }
            return NativeMethods.GetForegroundWindow() == window;
        }

        private static void Focus(IntPtr window)
        {
            NativeMethods.ShowWindowAsync(window, NativeMethods.IsIconic(window) ? SwRestore : SwShow);
            if (NativeMethods.SetForegroundWindow(window)) return;

            // Foreground locks reject a plain call; attaching to the foreground thread lifts it
            // for the duration of this one attempt.
            uint current = NativeMethods.GetCurrentThreadId();
            uint foreground = NativeMethods.GetWindowThreadProcessId(
                NativeMethods.GetForegroundWindow(), IntPtr.Zero);
            if (foreground == 0 || foreground == current) return;

            if (NativeMethods.AttachThreadInput(current, foreground, true))
            {
                NativeMethods.SetForegroundWindow(window);
                NativeMethods.AttachThreadInput(current, foreground, false);
            }
        }

        private static class NativeMethods
        {
            [DllImport("user32.dll")]
            public static extern bool ShowWindowAsync(IntPtr window, int command);

            [DllImport("user32.dll")]
            public static extern bool IsIconic(IntPtr window);

            [DllImport("user32.dll")]
            public static extern bool SetForegroundWindow(IntPtr window);

            [DllImport("user32.dll")]
            public static extern IntPtr GetForegroundWindow();

            [DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);

            [DllImport("user32.dll")]
            public static extern bool AttachThreadInput(uint attach, uint attachTo, bool value);

            [DllImport("kernel32.dll")]
            public static extern uint GetCurrentThreadId();
        }
    }
}
