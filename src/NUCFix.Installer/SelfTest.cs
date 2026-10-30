using System;
using System.IO;
using System.Text;

namespace NUCFix.Installer
{
    internal static class SelfTest
    {
        private static int _failures;

        public static int Run()
        {
            _failures = 0;

            OptionsDefaults();
            StateRoundtrip();
            StateRejectsBadFiles();
            StartupHexRoundtrip();
            NssTaskDetectionLogic();
            RollbackStageOrder();
            PayloadPresence();

            Console.WriteLine(_failures == 0 ? "installer selftest: PASS" : "installer selftest: FAIL (" + _failures + ")");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string name)
        {
            if (condition)
            {
                Console.WriteLine("PASS " + name);
            }
            else
            {
                _failures++;
                Console.WriteLine("FAIL " + name);
            }
        }

        private static void OptionsDefaults()
        {
            Check(InstallerOptions.DefaultInstallDir.EndsWith("NUCFix", StringComparison.OrdinalIgnoreCase),
                "options: installs under Program Files\\NUCFix");
            Check(InstallerOptions.DefaultStatePath.IndexOf("installer-state.json", StringComparison.OrdinalIgnoreCase) >= 0,
                "options: state file is named");
            Check(Installer.InjectionStages.Length == 9,
                "options: nine injection stages");
        }

        private static void StateRoundtrip()
        {
            string directory = NewTempDirectory("state");
            string path = Path.Combine(directory, "installer-state.json");
            try
            {
                InstallerState state = new InstallerState();
                state.Stage = "patched";
                state.InstallDir = @"C:\Program Files\NUCFix";
                state.BackupDir = @"C:\ProgramData\NUCFix\backups\install-test";
                state.ManifestPath = Path.Combine(state.BackupDir, "manifest.json");
                state.PatchedSha256 = "abc";
                state.VendorPid = "1234";
                state.VendorWasRunning = true;
                state.NssRunPresent = true;
                state.NssRunValue = @"D:\Portable Programs\NssStartupGuard\NssStartupGuard.exe";
                state.NssRunKind = 1;
                state.NssApprovedPresent = true;
                state.NssApprovedHex = "020000000000000000000000";
                state.NssTaskPackageInstalled = true;
                state.NssTaskFound = true;
                state.NssTaskFamily = "AppUp.IntelNUCSoftwareStudio_8j3eq9eme6ctt";
                state.NssTaskStatePresent = true;
                state.NssTaskState = 2;
                state.NssTaskCreated = false;
                state.ShortcutCreated = true;
                state.ShortcutPath = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\NUC控制台.lnk";

                string error;
                Check(InstallStateStore.Save(path, state, out error), "state: save succeeds");
                Check(!File.Exists(path + ".tmp"), "state: save leaves no temp file");

                InstallerState loaded = InstallStateStore.Load(path, out error);
                Check(error.Length == 0 && loaded != null,
                    "state: load succeeds");
                Check(loaded != null && loaded.Stage == "patched" && loaded.VendorPid == "1234"
                    && loaded.VendorWasRunning && loaded.NssRunPresent
                    && loaded.NssApprovedHex == "020000000000000000000000"
                    && loaded.NssTaskPackageInstalled && loaded.NssTaskFound
                    && loaded.NssTaskStatePresent && loaded.NssTaskState == 2
                    && loaded.ShortcutCreated,
                    "state: roundtrip keeps fields");

                Check(InstallStateStore.Load(Path.Combine(directory, "missing.json"), out error) == null
                    && error.Length == 0,
                    "state: a missing file is empty");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void StateRejectsBadFiles()
        {
            string directory = NewTempDirectory("state-bad");
            string path = Path.Combine(directory, "installer-state.json");
            try
            {
                string error;
                File.WriteAllText(path, "{not json", Encoding.UTF8);
                Check(InstallStateStore.Load(path, out error) == null && error.Length != 0,
                    "state: corrupt json is rejected");

                File.WriteAllText(path, "{\"Schema\":2,\"Stage\":\"installed\"}", Encoding.UTF8);
                Check(InstallStateStore.Load(path, out error) == null
                    && error.IndexOf("schema", StringComparison.OrdinalIgnoreCase) >= 0,
                    "state: unknown schema is rejected");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void StartupHexRoundtrip()
        {
            byte[] bytes = RegistryStartup.FromHex("020000000000000000000000");
            Check(bytes.Length == 12 && bytes[0] == 2,
                "startup: approved bytes parse");
            Check(RegistryStartup.ToHex(bytes) == "020000000000000000000000",
                "startup: approved bytes format");
            Check(RegistryStartup.FromHex("").Length == 0,
                "startup: empty approved bytes");
        }

        private static void NssTaskDetectionLogic()
        {
            Check(NssStartupTask.ParseFamilyName(
                "AppUp.IntelNUCSoftwareStudio_1.44.25758.0_x64__8j3eq9eme6ctt")
                == "AppUp.IntelNUCSoftwareStudio_8j3eq9eme6ctt",
                "nss task: package family is derived from the full name");
            Check(NssStartupTask.IsEnabledState(2) && NssStartupTask.IsEnabledState(4),
                "nss task: enabled states are detected");
            Check(!NssStartupTask.IsEnabledState(1) && !NssStartupTask.IsEnabledState(0)
                && !NssStartupTask.IsEnabledState(3),
                "nss task: disabled states are not enabled");
            Check(NssStartupTask.IsDisabledState(0) && NssStartupTask.IsDisabledState(1)
                && NssStartupTask.IsDisabledState(3),
                "nss task: disabled states are detected");
        }

        private static void RollbackStageOrder()
        {
            Check(!Installer.Reached("snapshot", "patched"), "rollback: snapshot is before patch");
            Check(Installer.Reached("patched", "patched"), "rollback: same stage is reached");
            Check(Installer.Reached("installed", "startup"), "rollback: installed includes startup");
            Check(!Installer.Reached("vendor-stopped", "files"), "rollback: stopped service is before files");
            Check(!Installer.Reached("rollback-failed", "patched"), "rollback: unknown stage is not reached");
        }

        private static void PayloadPresence()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string[] files =
            {
                "NUCFix.Core.exe", "NUCFix.Contracts.dll", "NUCFix.Ui.exe",
                "console-defaults.json", "NUCFix.Patcher.exe", "Mono.Cecil.dll",
                "uniwillservice-1.0.3.11.json"
            };
            bool all = true;
            foreach (string file in files)
            {
                if (!File.Exists(Path.Combine(dir, file))) all = false;
            }
            Check(all, "payload: build copied every runtime file");
        }

        private static string NewTempDirectory(string name)
        {
            string directory = Path.Combine(Path.GetTempPath(),
                "nucfix-installer-" + name + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }
    }
}
