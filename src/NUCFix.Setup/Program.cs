using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows;

namespace NUCFix.Setup
{
    internal static class Program
    {
        private const string MutexName = @"Global\NUCFix.Setup.SingleInstance";

        private static bool _handedOff;

        [STAThread]
        private static int Main(string[] args)
        {
            bool uninstallMode = false;
            bool relocated = false;
            bool cleanupTemp = false;
            int parentPid = 0;
            SetupAction? autoAction = null;
            bool autoKeepConfig = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--selftest" || arg == "selftest")
                    return SetupSelfTest.Run();
                if (arg == "-h" || arg == "--help")
                {
                    Console.WriteLine("NUCFix.Setup " + ProductVersion.Current);
                    Console.WriteLine("usage: NUCFix.Setup [--uninstall] [--selftest]");
                    return 0;
                }
                if (arg == "--uninstall") uninstallMode = true;
                else if (arg == "--relocated") relocated = true;
                else if (arg == "--cleanup-temp") cleanupTemp = true;
                else if (arg == "--keep-config") autoKeepConfig = true;
                else if (arg == "--clear-config") autoKeepConfig = false;
                else if (arg == "--parent-pid" && i + 1 < args.Length) int.TryParse(args[++i], out parentPid);
                else if (arg == "--auto-action" && i + 1 < args.Length) autoAction = ParseAction(args[++i]);
            }

            if (parentPid > 0) WaitForParentExit(parentPid, 5000);

            string selfExe = Assembly.GetEntryAssembly().Location;
            if (!relocated && ShouldRelocate(selfExe, uninstallMode))
            {
                if (RelocateAndLaunch(selfExe, uninstallMode, autoAction, autoKeepConfig))
                    return 0;
            }

            Mutex mutex = null;
            bool acquired = false;
            try
            {
                mutex = new Mutex(false, MutexName);
                try
                {
                    acquired = mutex.WaitOne(3000);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    MessageBox.Show("NUC 控制台安装程序已在运行中。", "NUC 控制台安装程序",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                SetupTheme.ApplyFromPrefs();
                DetectedInstallInfo info = InstallDetector.Detect();

                Application app = new Application();
                SetupWindow window = new SetupWindow(info, uninstallMode, selfExe, autoAction, autoKeepConfig,
                    delegate(SetupAction action, bool keepConfig, bool isUninstall)
                    {
                        bool launched = TryRelaunchElevated(selfExe, action, keepConfig, isUninstall, relocated, cleanupTemp);
                        if (launched)
                        {
                            _handedOff = true;
                            try { if (acquired && mutex != null) { mutex.ReleaseMutex(); acquired = false; } } catch { }
                        }
                        return launched;
                    });
                app.Run(window);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("安装程序启动失败：\n" + ex.Message, "NUC 控制台安装程序",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
            finally
            {
                if (acquired && mutex != null)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
                if (mutex != null) mutex.Dispose();

                if (cleanupTemp && !_handedOff)
                    ScheduleSelfTempCleanup(selfExe);
            }
        }

        internal static bool IsPathUnder(string candidate, string root)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(root)) return false;
            string fullCandidate = Path.GetFullPath(candidate).TrimEnd('\\');
            string fullRoot = Path.GetFullPath(root).TrimEnd('\\');
            if (string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
            return fullCandidate.StartsWith(fullRoot + "\\", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool ShouldRelocate(string selfExe, bool uninstallMode)
        {
            if (IsPathUnder(selfExe, InstallDetector.DefaultInstallDir)) return true;
            if (uninstallMode && !IsPathUnder(selfExe, Path.GetTempPath())) return true;
            return false;
        }

        public static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        private static bool RelocateAndLaunch(string selfExe, bool uninstallMode, SetupAction? autoAction, bool autoKeepConfig)
        {
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "NUCFix-Uninstall-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                string targetExe = Path.Combine(tempDir, "NUCFix.Uninstall.exe");
                File.Copy(selfExe, targetExe, true);

                string args = "--relocated --cleanup-temp --parent-pid " + Process.GetCurrentProcess().Id;
                if (uninstallMode) args += " --uninstall";
                if (autoAction.HasValue)
                {
                    args += " --auto-action " + ActionName(autoAction.Value)
                        + (autoKeepConfig ? " --keep-config" : " --clear-config");
                }

                ProcessStartInfo info = new ProcessStartInfo(targetExe, args);
                info.UseShellExecute = false;
                info.WorkingDirectory = tempDir;
                Process.Start(info);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryRelaunchElevated(string selfExe, SetupAction action, bool keepConfig,
            bool uninstallMode, bool relocated, bool cleanupTemp)
        {
            string args = "--auto-action " + ActionName(action)
                + (keepConfig ? " --keep-config" : " --clear-config")
                + " --parent-pid " + Process.GetCurrentProcess().Id;
            if (uninstallMode) args += " --uninstall";
            if (relocated) args += " --relocated";
            if (cleanupTemp) args += " --cleanup-temp";

            ProcessStartInfo info = new ProcessStartInfo(selfExe, args);
            info.UseShellExecute = true;
            info.Verb = "runas";
            info.WorkingDirectory = Path.GetDirectoryName(selfExe);
            try
            {
                Process.Start(info);
                return true;
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return false;
                throw;
            }
        }

        private static void WaitForParentExit(int pid, int timeoutMs)
        {
            try
            {
                using (Process parent = Process.GetProcessById(pid))
                {
                    parent.WaitForExit(timeoutMs);
                }
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private static void ScheduleSelfTempCleanup(string selfExe)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(selfExe));
                if (string.IsNullOrEmpty(dir)) return;
                string leaf = Path.GetFileName(dir.TrimEnd('\\'));
                if (!IsPathUnder(dir, Path.GetTempPath())
                    || !leaf.StartsWith("NUCFix-Uninstall-", StringComparison.OrdinalIgnoreCase))
                    return;

                ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                    "/c ping -n 2 127.0.0.1 >nul & rd /s /q \"" + dir.TrimEnd('\\') + "\"");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(info);
            }
            catch
            {
            }
        }

        private static SetupAction? ParseAction(string text)
        {
            if (string.Equals(text, "install", StringComparison.OrdinalIgnoreCase)) return SetupAction.Install;
            if (string.Equals(text, "upgrade", StringComparison.OrdinalIgnoreCase)) return SetupAction.Upgrade;
            if (string.Equals(text, "uninstall", StringComparison.OrdinalIgnoreCase)) return SetupAction.Uninstall;
            if (string.Equals(text, "rollback", StringComparison.OrdinalIgnoreCase)) return SetupAction.Rollback;
            return null;
        }

        private static string ActionName(SetupAction action)
        {
            if (action == SetupAction.Install) return "install";
            if (action == SetupAction.Upgrade) return "upgrade";
            if (action == SetupAction.Uninstall) return "uninstall";
            return "rollback";
        }
    }
}
