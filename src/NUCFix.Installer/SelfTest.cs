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
            StateSurvivesWriteFailure();
            StartupHexRoundtrip();
            NssTaskDetectionLogic();
            RollbackStageOrder();
            PlacementLogic();
            ConsoleRenamePair();
            NssPackageMessages();
            ArpCommandFormatting();
            PathContainmentLogic();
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
                state.MaxStage = "patched";
                state.InstallDir = @"C:\Program Files\NUCFix";
                state.BackupDir = @"C:\ProgramData\NUCFix\backups\install-test";
                state.ManifestPath = Path.Combine(state.BackupDir, "manifest.json");
                state.PatchedSha256 = "abc";
                state.BackupPath = @"C:\Windows\System32\UniwillService\UniwillService.exe.bak";
                state.BackupSha256 = "def";
                state.Degraded = true;
                state.DegradedReason = "T0 baseline unusable";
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
                state.InstalledVersion = "0.4.0";
                state.ArpRegistered = true;
                state.UninstallerPath = @"C:\Program Files\NUCFix\NUCFix.Uninstall.exe";

                string error;
                Check(InstallStateStore.Save(path, state, out error), "state: save succeeds");
                Check(!File.Exists(path + ".tmp"), "state: save leaves no temp file");

                InstallerState loaded = InstallStateStore.Load(path, out error);
                Check(error.Length == 0 && loaded != null,
                    "state: load succeeds");
                Check(loaded != null && loaded.Stage == "patched" && loaded.VendorPid == "1234"
                    && loaded.MaxStage == "patched"
                    && loaded.VendorWasRunning && loaded.NssRunPresent
                    && loaded.NssApprovedHex == "020000000000000000000000"
                    && loaded.NssTaskPackageInstalled && loaded.NssTaskFound
                    && loaded.NssTaskStatePresent && loaded.NssTaskState == 2
                    && loaded.BackupPath.EndsWith("UniwillService.exe.bak", StringComparison.OrdinalIgnoreCase)
                    && loaded.BackupSha256 == "def" && loaded.Degraded
                    && loaded.DegradedReason == "T0 baseline unusable"
                    && loaded.ShortcutCreated
                    && loaded.InstalledVersion == "0.4.0"
                    && loaded.ArpRegistered
                    && loaded.UninstallerPath.EndsWith("NUCFix.Uninstall.exe", StringComparison.OrdinalIgnoreCase),
                    "state: roundtrip keeps fields");

                string legacyPath = Path.Combine(directory, "legacy.json");
                File.WriteAllText(legacyPath, "{\"Schema\":1,\"Stage\":\"installed\",\"InstallDir\":\"C:\\\\Program Files\\\\NUCFix\"}", Encoding.UTF8);
                InstallerState legacy = InstallStateStore.Load(legacyPath, out error);
                Check(error.Length == 0 && legacy != null && legacy.Stage == "installed"
                    && legacy.InstalledVersion == "" && !legacy.ArpRegistered && legacy.UninstallerPath == "",
                    "state: legacy schema 1 without new fields loads cleanly");

                Check(InstallStateStore.Load(Path.Combine(directory, "missing.json"), out error) == null
                    && error.Length == 0,
                    "state: a missing file is empty");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void StateSurvivesWriteFailure()
        {
            string directory = NewTempDirectory("state-share");
            string path = Path.Combine(directory, "installer-state.json");
            try
            {
                string error;
                InstallerState first = new InstallerState();
                first.Stage = "installed";
                Check(InstallStateStore.Save(path, first, out error), "state: the initial save succeeds");

                bool saved;
                using (FileStream hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    InstallerState second = new InstallerState();
                    second.Stage = "uninstalling";
                    saved = InstallStateStore.Save(path, second, out error);
                }
                Check(!saved, "state: a save fails while the target is held for read");
                Check(File.Exists(path) && File.Exists(path + ".tmp"),
                    "state: a failed save keeps the target and its temp");

                InstallerState loaded = InstallStateStore.Load(path, out error);
                Check(loaded != null && loaded.Stage == "installed",
                    "state: a failed save leaves the previous state readable");

                File.Delete(path);
                loaded = InstallStateStore.Load(path, out error);
                Check(loaded != null && loaded.Stage == "uninstalling",
                    "state: a missing target falls back to the temp file");

                InstallStateStore.Delete(path);
                Check(!File.Exists(path) && !File.Exists(path + ".tmp")
                    && InstallStateStore.Load(path, out error) == null,
                    "state: delete removes the temp fallback too");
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
            Check(!Installer.Reached("snapshot", "vendor-stopped"),
                "rollback: snapshot has not touched the vendor, so it skips the baseline verify");
            Check(Installer.Reached("vendor-stopped", "vendor-stopped")
                && Installer.Reached("patched", "vendor-stopped"),
                "rollback: stopping the vendor is the point where the baseline must be confirmed");
            Check(Installer.Reached("patched", "patched"), "rollback: same stage is reached");
            Check(Installer.Reached("installed", "startup"), "rollback: installed includes startup");
            Check(!Installer.Reached("vendor-stopped", "files"), "rollback: stopped service is before files");
            Check(!Installer.Reached("rollback-failed", "patched"), "rollback: unknown stage is not reached");

            InstallerState interrupted = new InstallerState();
            Installer.NoteStage(interrupted, "snapshot");
            Installer.NoteStage(interrupted, "patched");
            Installer.NoteStage(interrupted, "uninstalling");
            interrupted.Stage = "uninstall-failed";
            Check(interrupted.MaxStage == "patched" && Installer.RollbackStage(interrupted) == "patched",
                "rollback: an interrupted uninstall keeps the furthest install stage");

            InstallerState legacy = new InstallerState();
            legacy.Stage = "installed";
            Check(Installer.RollbackStage(legacy) == "installed",
                "rollback: a version 1 state falls back to its stage");

            InstallerState failed = new InstallerState();
            Installer.NoteStage(failed, "startup");
            failed.Stage = "rollback-failed";
            Check(Installer.RollbackStage(failed) == "startup"
                && Installer.Reached(Installer.RollbackStage(failed), "files"),
                "rollback: a failed rollback does not hide the install progress");

            InstallerState backwards = new InstallerState();
            Installer.NoteStage(backwards, "verified");
            Installer.NoteStage(backwards, "preflight");
            Check(backwards.MaxStage == "verified" && backwards.Stage == "preflight",
                "rollback: a later stage never moves backwards");
        }

        private static void PlacementLogic()
        {
            string directory = NewTempDirectory("placement");
            try
            {
                string target = Path.Combine(directory, "target.bin");
                string staged = Path.Combine(directory, "staged.bin");
                File.WriteAllText(target, "ORIGINAL");
                File.WriteAllText(staged, "PATCHED");
                string originalHash = FilePlacement.Sha256(target);
                string bak = FilePlacement.BackupPathFor(target);

                PlacementResult first = FilePlacement.Replace(staged, target, originalHash, true, false);
                Check(first.BackupCreated && File.Exists(bak)
                    && FilePlacement.SameHash(FilePlacement.Sha256(bak), originalHash),
                    "placement: creates the managed .bak with the original bytes");
                Check(File.ReadAllText(target) == "PATCHED",
                    "placement: the target becomes the staged file");

                File.WriteAllText(staged, "PATCHED-2");
                PlacementResult second = FilePlacement.Replace(staged, target, originalHash, true, false);
                Check(second.BackupReused && !second.BackupCreated,
                    "placement: reuses an existing managed .bak");
                Check(File.ReadAllText(bak) == "ORIGINAL",
                    "placement: keeps the managed .bak bytes on a repeated placement");

                string foreign = Path.Combine(directory, "foreign.bin");
                File.WriteAllText(foreign, "ORIGINAL");
                File.WriteAllText(FilePlacement.BackupPathFor(foreign), "FOREIGN");
                File.WriteAllText(staged, "PATCHED-3");
                string foreignHash = FilePlacement.Sha256(foreign);
                bool refused = false;
                try
                {
                    FilePlacement.Replace(staged, foreign, foreignHash, true, false);
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }
                Check(refused && File.ReadAllText(FilePlacement.BackupPathFor(foreign)) == "FOREIGN",
                    "placement: refuses to overwrite a foreign .bak");

                string consume = Path.Combine(directory, "consume.bin");
                File.WriteAllText(consume, "PATCHED");
                File.WriteAllText(FilePlacement.BackupPathFor(consume), "ORIGINAL");
                FilePlacement.ConsumeBackup(FilePlacement.BackupPathFor(consume), consume);
                Check(File.ReadAllText(consume) == "ORIGINAL"
                    && !File.Exists(FilePlacement.BackupPathFor(consume)),
                    "placement: a degraded restore consumes the .bak");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        // restore 归一与 prune 保留都只认这一对名字加原厂哈希；真正的改名/删除由 p4 在
        // 启用态下跑完整卸载与回滚覆盖，自检不碰 System32。
        private static void ConsoleRenamePair()
        {
            Check(ConsoleComponent.IsRenamePair(ConsoleComponent.BlockedPath) &&
                ConsoleComponent.IsRenamePair(ConsoleComponent.EnabledPath),
                "console: both names of the pair are recognized, whichever one T0 captured");
            Check(!ConsoleComponent.IsRenamePair(Path.Combine(ConsoleComponent.InstallDirectory, "other.bak")) &&
                !ConsoleComponent.IsRenamePair(Path.Combine(Path.GetTempPath(), ConsoleComponent.BlockedName)) &&
                !ConsoleComponent.IsRenamePair(Path.Combine(Path.GetTempPath(), ConsoleComponent.EnabledName)),
                "console: lookalike names outside the vendor directory are not the pair");
            Check(ConsoleComponent.CounterpartPath(ConsoleComponent.BlockedPath) == ConsoleComponent.EnabledPath &&
                ConsoleComponent.CounterpartPath(ConsoleComponent.EnabledPath) == ConsoleComponent.BlockedPath,
                "console: the counterpart resolves in both directions");
            Check(ConsoleComponent.CounterpartPath(Path.Combine(ConsoleComponent.InstallDirectory, "other.bak")) == null &&
                ConsoleComponent.CounterpartPath(null) == null,
                "console: a path outside the pair has no counterpart");

            string directory = Path.Combine(Path.GetTempPath(), "NUCFix.SelfTest." + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(directory);
                string foreign = Path.Combine(directory, ConsoleComponent.EnabledName);
                File.WriteAllBytes(foreign, new byte[] { 9, 8, 7 });
                Check(!ConsoleComponent.IsOriginal(foreign),
                    "console: foreign bytes never pass the hash guard, so normalize and prune keep them");
                Check(!ConsoleComponent.IsOriginal(Path.Combine(directory, "absent.exe")),
                    "console: a missing enabled name needs no normalization");
            }
            finally
            {
                try { Directory.Delete(directory, true); }
                catch { }
            }
        }

        private static void NssPackageMessages()
        {
            NssPackageInfo missing = new NssPackageInfo();
            missing.Installed = false;
            string missingLine = NssPackage.BoundaryLine(missing);
            Check(missingLine.IndexOf("not installed", StringComparison.OrdinalIgnoreCase) >= 0
                && missingLine.IndexOf("nothing to restore", StringComparison.OrdinalIgnoreCase) >= 0
                && missingLine.IndexOf("unaffected", StringComparison.OrdinalIgnoreCase) >= 0,
                "nss package: an absent package is reported as a neutral boundary");
            Check(NssPackage.Describe(missing).IndexOf("does not affect", StringComparison.OrdinalIgnoreCase) >= 0
                && NssPackage.Describe(missing).IndexOf("reinstall", StringComparison.OrdinalIgnoreCase) < 0,
                "nss package: an absent package does not affect the restore and needs no fix");

            NssPackageInfo present = new NssPackageInfo();
            present.Installed = true;
            present.Healthy = true;
            present.Version = "1.44.25758.0";
            string presentLine = NssPackage.BoundaryLine(present);
            Check(presentLine.IndexOf("1.44.25758.0", StringComparison.Ordinal) >= 0
                && presentLine.IndexOf("does not recover", StringComparison.OrdinalIgnoreCase) >= 0,
                "nss package: an installed package reports the boundary with its version");
        }

        private static void ArpCommandFormatting()
        {
            string dir = @"C:\Program Files\NUCFix\";
            Check(UninstallRegistry.BuildUninstallCommand(dir, true)
                == "\"C:\\Program Files\\NUCFix\\NUCFix.Uninstall.exe\" --uninstall",
                "arp: GUI uninstall command quotes path and trims trailing slash");
            Check(UninstallRegistry.BuildUninstallCommand(dir, false)
                == "\"C:\\Program Files\\NUCFix\\NUCFix.Installer.exe\" uninstall",
                "arp: CLI uninstall command quotes path");
            Check(UninstallRegistry.BuildQuietUninstallCommand(dir)
                == "\"C:\\Program Files\\NUCFix\\NUCFix.Installer.exe\" uninstall",
                "arp: quiet uninstall command quotes path");
        }

        private static void PathContainmentLogic()
        {
            Check(Installer.IsPathUnder(@"C:\Program Files\NUCFix", @"C:\Program Files\NUCFix"),
                "path: exact directory matches");
            Check(Installer.IsPathUnder(@"c:\program files\nucfix\NUCFix.Installer.exe", @"C:\Program Files\NUCFix\"),
                "path: nested file matches case-insensitively");
            Check(!Installer.IsPathUnder(@"C:\Program Files\NUCFix2\NUCFix.Installer.exe", @"C:\Program Files\NUCFix"),
                "path: sibling prefix directory does not match");
        }

        private static void PayloadPresence()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string[] files =
            {
                "NUCFix.Core.exe", "NUCFix.Contracts.dll", "NUCFix.Ui.exe", "NUCFix.Osd.exe",
                "NUCFix.Tray.exe", "console-defaults.json", "NUCFix.Patcher.exe", "Mono.Cecil.dll",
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
