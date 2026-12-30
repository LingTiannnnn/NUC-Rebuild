using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace NUCFix.Installer
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            if (args.Length > 0 && (args[0] == "selftest" || args[0] == "--selftest"))
                return SelfTest.Run();

            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
            {
                PrintUsage();
                return 0;
            }

            string command = args[0].ToLowerInvariant();
            if (ElevationRequired(command) && !Preflight.IsAdministrator())
                return RelaunchElevated();

            try
            {
                return Dispatch(args);
            }
            catch (Exception ex)
            {
                InstallerLog.Write("unhandled: " + ex.GetType().FullName + ": " + ex.Message);
                return 2;
            }
        }

        private static bool ElevationRequired(string command)
        {
            return command == "install" || command == "uninstall" || command == "rollback" || command == "upgrade";
        }

        private static int RelaunchElevated()
        {
            ProcessStartInfo info = new ProcessStartInfo(
                Assembly.GetEntryAssembly().Location,
                ArgumentsAfterExecutable(Environment.CommandLine));
            info.UseShellExecute = true;
            info.Verb = "runas";
            info.WorkingDirectory = Environment.CurrentDirectory;

            Console.WriteLine("administrator rights required; requesting elevation");
            try
            {
                using (Process process = Process.Start(info))
                {
                    process.WaitForExit();
                    return process.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                    Console.WriteLine("elevation cancelled; nothing changed");
                else
                    Console.WriteLine("elevation failed: " + ex.Message);
                return 2;
            }
        }

        private static string ArgumentsAfterExecutable(string commandLine)
        {
            string text = commandLine.TrimStart();
            int index;
            if (text.Length > 0 && text[0] == '"')
            {
                int close = text.IndexOf('"', 1);
                index = close < 0 ? text.Length : close + 1;
            }
            else
            {
                index = text.IndexOf(' ');
                if (index < 0) index = text.Length;
            }
            return text.Substring(index).TrimStart();
        }

        private static int Dispatch(string[] args)
        {
            InstallerOptions options = new InstallerOptions();
            options.Command = args[0].ToLowerInvariant();
            options.PayloadDir = AppDomain.CurrentDomain.BaseDirectory;
            options.InstallDir = InstallerOptions.DefaultInstallDir;
            options.StatePath = InstallerOptions.DefaultStatePath;
            options.BackupRoot = InstallerOptions.DefaultBackupRoot;
            options.StartUi = true;

            for (int i = 1; i < args.Length; i++)
            {
                string argument = args[i];
                if (argument == "--payload" && i + 1 < args.Length) options.PayloadDir = args[++i];
                else if (argument == "--install-dir" && i + 1 < args.Length) options.InstallDir = args[++i];
                else if (argument == "--state" && i + 1 < args.Length) options.StatePath = args[++i];
                else if (argument == "--backup-root" && i + 1 < args.Length) options.BackupRoot = args[++i];
                else if (argument == "--spec" && i + 1 < args.Length) options.SpecPath = args[++i];
                else if (argument == "--uninstaller" && i + 1 < args.Length) options.UninstallerSource = args[++i];
                else if (argument == "--fail-at" && i + 1 < args.Length) options.FailAt = args[++i];
                else if (argument == "--parent-pid" && i + 1 < args.Length)
                {
                    int pid;
                    if (!int.TryParse(args[++i], out pid) || pid <= 0)
                    {
                        InstallerLog.Write("invalid --parent-pid value");
                        return 2;
                    }
                    options.ParentPid = pid;
                }
                else if (argument == "--keep-config") options.KeepConfig = true;
                else if (argument == "--clear-config") options.KeepConfig = false;
                else if (argument == "--relocated") options.Relocated = true;
                else if (argument == "--no-start-ui") options.StartUi = false;
                else if (argument == "--dry-run") options.DryRun = true;
                else
                {
                    InstallerLog.Write("unknown argument: " + argument);
                    return 2;
                }
            }

            options.PayloadDir = Path.GetFullPath(options.PayloadDir);
            options.InstallDir = Path.GetFullPath(options.InstallDir);
            options.StatePath = Path.GetFullPath(options.StatePath);
            options.BackupRoot = Path.GetFullPath(options.BackupRoot);
            if (!string.IsNullOrEmpty(options.UninstallerSource))
                options.UninstallerSource = Path.GetFullPath(options.UninstallerSource);
            if (string.IsNullOrEmpty(options.SpecPath))
                options.SpecPath = Path.Combine(options.PayloadDir, "uniwillservice-1.0.3.11.json");
            options.SpecPath = Path.GetFullPath(options.SpecPath);

            if (options.ParentPid > 0) WaitForParentExit(options.ParentPid, 5000);

            if (!string.IsNullOrEmpty(options.FailAt))
            {
                if (Environment.GetEnvironmentVariable("NUCFIX_INSTALL_TEST") != "1")
                {
                    InstallerLog.Write("--fail-at is only available with NUCFIX_INSTALL_TEST=1");
                    return 2;
                }
                if (options.FailAt != "preflight" && Array.IndexOf(Installer.InjectionStages, options.FailAt) < 0)
                {
                    InstallerLog.Write("unknown fail stage: " + options.FailAt);
                    return 2;
                }
            }

            if ((options.Command == "uninstall" || options.Command == "rollback") && !options.Relocated)
            {
                int relocated;
                if (TryRelocateAndRun(options, out relocated)) return relocated;
            }

            // Each install, uninstall, rollback or upgrade starts with a fresh installer.log; a
            // dry run and the usage refusals above only append.
            if (ElevationRequired(options.Command) && !options.DryRun) InstallerLog.RotateForNewRun();

            bool cleanupTemp = ShouldCleanupTempPayload(options);
            try
            {
                if (options.Command == "install") return Installer.RunInstall(options);
                if (options.Command == "upgrade") return Installer.RunUpgrade(options);
                if (options.Command == "uninstall") return Installer.RunUninstall(options);
                if (options.Command == "rollback") return Installer.RunRollback(options);
                if (options.Command == "status") return Installer.RunStatus(options);
                if (options.Command == "detect") return Installer.RunDetect(options);

                PrintUsage();
                return 2;
            }
            finally
            {
                if (cleanupTemp) ScheduleDirectoryDelete(options.PayloadDir);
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

        private static bool TryRelocateAndRun(InstallerOptions options, out int exitCode)
        {
            exitCode = 0;
            string error;
            InstallerState state = InstallStateStore.Load(options.StatePath, out error);
            if (state == null || string.IsNullOrEmpty(state.InstallDir)) return false;

            string selfPath = Assembly.GetEntryAssembly().Location;
            if (!Installer.IsPathUnder(selfPath, state.InstallDir)
                && !Installer.IsPathUnder(options.PayloadDir, state.InstallDir))
                return false;

            string tempDir = Path.Combine(Path.GetTempPath(), "NUCFix-CliUninstall-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            string specName = Path.GetFileName(options.SpecPath);
            string[] files = { "NUCFix.Installer.exe", "NUCFix.Patcher.exe", "Mono.Cecil.dll", specName };
            foreach (string file in files)
            {
                string source = file == specName ? options.SpecPath : options.PayloadFile(file);
                if (!File.Exists(source))
                    throw new FileNotFoundException("required file missing for relocated uninstall", source);
                File.Copy(source, Path.Combine(tempDir, file), true);
            }

            string targetExe = Path.Combine(tempDir, "NUCFix.Installer.exe");
            string args = options.Command
                + " --payload \"" + tempDir.TrimEnd('\\') + "\""
                + " --state \"" + options.StatePath.TrimEnd('\\') + "\""
                + " --spec \"" + Path.Combine(tempDir, specName).TrimEnd('\\') + "\""
                + " --relocated --parent-pid " + Process.GetCurrentProcess().Id;

            ProcessStartInfo info = new ProcessStartInfo(targetExe, args);
            info.UseShellExecute = false;
            info.WorkingDirectory = tempDir;
            Process.Start(info);
            return true;
        }

        private static bool ShouldCleanupTempPayload(InstallerOptions options)
        {
            if (!options.Relocated) return false;
            string full = Path.GetFullPath(options.PayloadDir).TrimEnd('\\');
            string leaf = Path.GetFileName(full);
            return Installer.IsPathUnder(full, Path.GetTempPath())
                && leaf.StartsWith("NUCFix-CliUninstall-", StringComparison.OrdinalIgnoreCase);
        }

        private static void ScheduleDirectoryDelete(string directory)
        {
            try
            {
                string full = Path.GetFullPath(directory).TrimEnd('\\');
                ProcessStartInfo info = new ProcessStartInfo("cmd.exe",
                    "/c ping -n 2 127.0.0.1 >nul & rd /s /q \"" + full + "\"");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(info);
            }
            catch
            {
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("NUCFix.Installer " + ProductVersion.Current);
            Console.WriteLine();
            Console.WriteLine("usage:");
            Console.WriteLine("  NUCFix.Installer install   [--payload <dir>] [--install-dir <dir>] [--state <path>]");
            Console.WriteLine("                             [--backup-root <dir>] [--spec <path>] [--uninstaller <path>]");
            Console.WriteLine("                             [--no-start-ui] [--dry-run]");
            Console.WriteLine("  NUCFix.Installer upgrade   [--payload <dir>] [--install-dir <dir>] [--state <path>]");
            Console.WriteLine("                             [--backup-root <dir>] [--spec <path>] [--uninstaller <path>]");
            Console.WriteLine("                             [--clear-config | --keep-config] [--no-start-ui] [--dry-run]");
            Console.WriteLine("  NUCFix.Installer uninstall [--payload <dir>] [--state <path>]");
            Console.WriteLine("  NUCFix.Installer rollback  [--payload <dir>] [--state <path>]");
            Console.WriteLine("  NUCFix.Installer status    [--state <path>]");
            Console.WriteLine("  NUCFix.Installer detect");
            Console.WriteLine("  NUCFix.Installer selftest");
            Console.WriteLine();
            Console.WriteLine("  --fail-at <stage>          test only, requires NUCFIX_INSTALL_TEST=1");
            Console.WriteLine("exit: 0 ok, 1 failed/rolled back, 2 usage/refused");
        }
    }
}
