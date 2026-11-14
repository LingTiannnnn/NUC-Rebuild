using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace NUCFix.Ui
{
    // The renderer is a conditional autostart, not a login autostart: it exists only while the
    // OSD feature is on. The console UI owns both the Run value and the process, so the
    // installer only has to clean them up on uninstall.
    internal sealed class OsdAutostart
    {
        public const string ValueName = "NUCFixOsd";
        private const string DefaultRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const int KillWaitMs = 2000;

        private readonly string _runPath;
        private readonly string _exePath;

        public OsdAutostart()
            : this(DefaultRunPath, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NUCFix.Osd.exe"))
        {
        }

        public OsdAutostart(string runPath, string exePath)
        {
            _runPath = runPath;
            _exePath = exePath;
        }

        public string ExePath
        {
            get { return _exePath; }
        }

        public bool RunKeyPresent
        {
            get
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_runPath, false))
                    {
                        return key != null && key.GetValue(ValueName) != null;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool ProcessRunning
        {
            get { return Matching().Length > 0; }
        }

        public bool Enable(out string error)
        {
            error = "";
            if (!File.Exists(_exePath))
            {
                error = "osd executable not found";
                return false;
            }

            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_runPath))
                {
                    if (key == null)
                    {
                        error = "run key unavailable";
                        return false;
                    }
                    key.SetValue(ValueName, "\"" + _exePath + "\"", RegistryValueKind.String);
                }
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name;
                return false;
            }

            if (ProcessRunning) return true;

            try
            {
                ProcessStartInfo start = new ProcessStartInfo();
                start.FileName = _exePath;
                start.UseShellExecute = true;
                start.WorkingDirectory = Path.GetDirectoryName(_exePath);
                using (Process.Start(start)) { }
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name;
                return false;
            }

            return true;
        }

        public bool Disable(out string error)
        {
            error = "";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_runPath, true))
                {
                    if (key != null && key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name;
                return false;
            }

            Process[] matches = Matching();
            foreach (Process process in matches)
            {
                try
                {
                    if (!process.HasExited) process.Kill();
                    process.WaitForExit(KillWaitMs);
                }
                catch
                {
                }
                finally
                {
                    process.Dispose();
                }
            }

            if (ProcessRunning)
            {
                error = "osd process did not exit";
                return false;
            }
            return true;
        }

        // Match on the image path, not the process name: an unrelated executable that happens
        // to share the name must never be killed.
        private Process[] Matching()
        {
            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName("NUCFix.Osd");
            }
            catch
            {
                return new Process[0];
            }

            System.Collections.Generic.List<Process> kept = new System.Collections.Generic.List<Process>();
            foreach (Process process in candidates)
            {
                bool same = false;
                try
                {
                    same = string.Equals(process.MainModule.FileName, _exePath,
                        StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                }

                if (same) kept.Add(process);
                else process.Dispose();
            }
            return kept.ToArray();
        }
    }
}