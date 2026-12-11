using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using Microsoft.Win32;

namespace NUCFix.Tray
{
    internal struct TrayBackendState
    {
        public TrayRow Service;
        public TrayRow Console;
        public TrayRow Core;
        public TrayRow Osd;
    }

    internal static class BackendProbe
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string OsdRunValue = "NUCFixOsd";

        public static TrayBackendState Probe(bool statusPipeAnswered)
        {
            TrayBackendState state = new TrayBackendState();
            state.Service = ServiceRow("UniwillService");

            try { state.Console = ConsoleRow(); }
            catch { state.Console = TrayRow.Unknown; }

            // The status pipe answering is the strongest proof Core is up; it also covers the
            // console development mode where no service is registered.
            state.Core = statusPipeAnswered ? TrayStatusText.Service(true) : ServiceRow("NUCFixCore");

            try { state.Osd = OsdRow(); }
            catch { state.Osd = TrayRow.Unknown; }
            return state;
        }

        private static TrayRow ServiceRow(string name)
        {
            bool? running = ServiceRunning(name);
            if (running == null) return TrayRow.Unknown;
            return TrayStatusText.Service(running.Value);
        }

        private static bool? ServiceRunning(string name)
        {
            try
            {
                using (ServiceController controller = new ServiceController(name))
                    return controller.Status == ServiceControllerStatus.Running;
            }
            catch (InvalidOperationException)
            {
                // The controller reports a missing service this way; for a status indicator
                // "not installed" and "stopped" are the same red line.
                return false;
            }
            catch
            {
                return null;
            }
        }

        private static TrayRow ConsoleRow()
        {
            bool enabledPresent = File.Exists(ConsoleNames.EnabledPath);
            bool blockedPresent = File.Exists(ConsoleNames.BlockedPath);
            if (enabledPresent == blockedPresent) return TrayRow.Unknown;

            bool running = ProcessRunning(ConsoleNames.ProcessName, ConsoleNames.EnabledPath);
            return TrayStatusText.Console(enabledPresent, running);
        }

        private static TrayRow OsdRow()
        {
            string expected = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NUCFix.Osd.exe");
            bool running = ProcessRunning("NUCFix.Osd", expected);
            return TrayStatusText.Osd(running, RunKeyPresent());
        }

        private static bool ProcessRunning(string processName, string expectedPath)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(processName); }
            catch { return false; }

            int current;
            using (Process self = Process.GetCurrentProcess()) current = self.SessionId;

            bool nameOnly = false;
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (process.SessionId != current) continue;
                        try
                        {
                            string path = process.MainModule.FileName;
                            if (string.Equals(path, expectedPath, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                        catch
                        {
                            // Another account's process hides its image path; fall back to the name
                            // in this session rather than reporting a false red line.
                            nameOnly = true;
                        }
                    }
                    catch
                    {
                        nameOnly = true;
                    }
                }
            }
            finally
            {
                foreach (Process process in processes)
                {
                    if (process != null) process.Dispose();
                }
            }
            return nameOnly;
        }

        private static bool RunKeyPresent()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                    return key != null && key.GetValue(OsdRunValue) != null;
            }
            catch
            {
                return false;
            }
        }
    }
}
