using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    internal sealed class InjectedFailureException : Exception
    {
        public InjectedFailureException(string message) : base(message) { }
    }

    internal static class Installer
    {
        public const string CoreService = "NUCFixCore";
        public const string VendorService = "UniwillService";
        public const string CorePipe = "NUCFix.Core.v1";
        public const string CoreDisplayName = "NUCFix Core";

        public static readonly string[] InjectionStages =
        {
            "snapshot", "vendor-stopped", "patched", "files", "service",
            "startup", "vendor-started", "core-started", "verified"
        };

        private static readonly string[] StageOrder =
        {
            "preflight", "snapshot", "vendor-stopped", "patched", "files",
            "service", "startup", "vendor-started", "core-started", "verified", "installed"
        };

        private static readonly string[] PayloadFiles =
        {
            "NUCFix.Core.exe", "NUCFix.Contracts.dll", "NUCFix.Ui.exe", "NUCFix.Osd.exe",
            "NUCFix.Tray.exe", "console-defaults.json", "NUCFix.Patcher.exe", "Mono.Cecil.dll"
        };

        public static int RunInstall(InstallerOptions options)
        {
            DateTime startedLocal = DateTime.Now;
            string preflight;
            try
            {
                preflight = Preflight.Run(options);
            }
            catch (Exception ex)
            {
                InstallerLog.Write("preflight failed: " + ex.Message);
                return 1;
            }

            InstallerLog.Write("preflight: " + preflight);
            if (options.FailAt == "preflight")
            {
                InstallerLog.Write("injected failure at preflight");
                return 1;
            }
            if (options.DryRun)
            {
                InstallerLog.Write("dry run: no changes written");
                return 0;
            }

            InstallerState state = new InstallerState();
            state.InstallDir = options.InstallDir;
            state.ShortcutPath = Shortcut.DefaultPath;
            state.StartedUtc = UtcNow();
            state.Stage = "preflight";
            state.BackupDir = Path.Combine(options.BackupRoot,
                "install-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            state.ManifestPath = Path.Combine(state.BackupDir, "manifest.json");

            StartupBackup nss = RegistryStartup.Capture();
            state.NssRunPresent = nss.RunPresent;
            state.NssRunValue = nss.RunValue;
            state.NssRunKind = nss.RunKind;
            state.NssApprovedPresent = nss.ApprovedPresent;
            state.NssApprovedHex = nss.ApprovedHex;
            ApplyNssTaskBackup(state, NssStartupTask.Detect());
            state.VendorWasRunning = ServiceControl.QueryState(VendorService) == "Running";

            try
            {
                SaveState(state, options);

                Preflight.RequireDeviceOk();
                SaveStage(state, options, "snapshot");
                Snapshot(options, state);
                SaveState(state, options);
                Inject(options, "snapshot");

                SaveStage(state, options, "vendor-stopped");
                StopForInstall();
                SaveState(state, options);
                Inject(options, "vendor-stopped");

                SaveStage(state, options, "patched");
                PatchVendor(options, state);
                SaveState(state, options);
                Inject(options, "patched");

                SaveStage(state, options, "files");
                DeployFiles(options, state);
                SaveState(state, options);
                Inject(options, "files");

                SaveStage(state, options, "service");
                ServiceControl.Create(CoreService, CoreDisplayName,
                    "\"" + CorePath(state.InstallDir) + "\"", "NUCFix hardware control service");
                SaveState(state, options);
                Inject(options, "service");

                SaveStage(state, options, "startup");
                RegistryStartup.Disable(nss);
                NssTaskBackup task = BuildNssTaskBackup(state);
                bool taskChanged;
                NssStartupTask.Disable(task, out taskChanged);
                ApplyNssTaskBackup(state, task);
                InstallerLog.Write("startup: nssGuard=" + (nss.RunPresent ? "deleted" : "absent")
                    + " nssTask=" + (NssStartupTask.IsDisabled() ? "disabled" : "enabled")
                    + " changed=" + taskChanged);
                SaveState(state, options);
                Inject(options, "startup");

                SaveStage(state, options, "vendor-started");
                StartVendor(state);
                SaveState(state, options);
                Inject(options, "vendor-started");

                SaveStage(state, options, "core-started");
                StartCore(state);
                SaveState(state, options);
                Inject(options, "core-started");

                SaveStage(state, options, "verified");
                VerifyInstall(options, state, startedLocal);
                SaveState(state, options);
                Inject(options, "verified");

                if (options.StartUi)
                    ProcessControl.StartViaExplorer(Path.Combine(state.InstallDir, "NUCFix.Ui.exe"));

                state.Stage = "installed";
                state.FinishedUtc = UtcNow();
                SaveState(state, options);
                InstallerLog.Write("installed to " + state.InstallDir);
                return 0;
            }
            catch (Exception ex)
            {
                InstallerLog.Write("install failed: " + ex.GetType().Name + ": " + ex.Message);
                Rollback(options, state, ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        public static int RunUninstall(InstallerOptions options)
        {
            InstallerState state = LoadState(options);
            if (state == null)
            {
                InstallerLog.Write("no installer state; nothing to uninstall");
                return 2;
            }

            if (state.Stage != "installed" && state.Stage != "verified")
            {
                InstallerLog.Write("state is not a complete install (" + state.Stage + "); rolling back instead");
                return Rollback(options, state, "uninstall found a partial install") ? 0 : 1;
            }

            try
            {
                RequireSafeStatePaths(state);
            }
            catch (Exception ex)
            {
                InstallerLog.Write("uninstall refused: " + ex.Message);
                return 1;
            }

            DateTime startedLocal = DateTime.Now;
            try
            {
                state.Stage = "uninstalling";
                SaveState(state, options);
                InstallerLog.Write(NssPackage.BoundaryLine(NssPackage.Detect()));

                InstallerLog.Write("stage=uninstall-stop");
                StopNewProcesses();
                if (ServiceControl.Exists(CoreService)) ServiceControl.Delete(CoreService);
                StopVendor();

                InstallerLog.Write("stage=uninstall-restore");
                string restoreError;
                if (!RestoreVendorBinary(options, state, out restoreError))
                    throw new InvalidOperationException("restore failed: " + restoreError);
                RemovePowerWallBlob();
                RemoveFanCurveBlob();

                InstallerLog.Write("stage=uninstall-cleanup");
                DeleteInstallDirectory(state.InstallDir);
                Shortcut.Delete(state.ShortcutPath);
                UninstallRegistry.Delete();
                RegistryStartup.Restore(BuildStartupBackup(state));
                OsdStartup.Remove();
                NssTaskBackup task = BuildNssTaskBackup(state);
                NssStartupTask.Restore(task);
                if (!NssStartupTask.Matches(task))
                    throw new InvalidOperationException("NSS native startup task did not restore");

                if (state.VendorWasRunning) StartVendorAfterRestore();
                InstallerLog.Write("stage=uninstall-verify");
                VerifyUninstall(options, state, startedLocal, state.Degraded);

                if (state.Degraded)
                {
                    state.Stage = "uninstalled-degraded";
                    state.FinishedUtc = UtcNow();
                    SaveState(state, options);
                    InstallerLog.Write("uninstalled (DEGRADED): service configuration and device state "
                        + "were not fully restored; installer state and backups are kept for inspection");
                    return 0;
                }

                InstallStateStore.Delete(options.StatePath);
                DeleteDirectory(state.BackupDir);
                DeleteEmptyBackupRoot(state.BackupDir);
                DeleteFile(Path.Combine(InstallerOptions.CommonData, "NUCFix", "desired.json"));
                DeleteDirectory(Path.Combine(InstallerOptions.CommonData, "NUCFix", "staging"));
                InstallerLog.Write("uninstalled");
                return 0;
            }
            catch (Exception ex)
            {
                InstallerLog.Write("uninstall failed: " + ex.GetType().Name + ": " + ex.Message);
                state.Stage = "uninstall-failed";
                state.LastError = ex.GetType().Name + ": " + ex.Message;
                TrySaveState(state, options);
                try { if (ServiceControl.QueryState(VendorService) != "Running") StartVendorAfterRestore(); } catch { }
                return 1;
            }
        }

        public static int RunUpgrade(InstallerOptions options)
        {
            InstallerState state = LoadState(options);
            if (state == null)
            {
                if (!ServiceControl.Exists(CoreService) && !Directory.Exists(options.InstallDir))
                {
                    InstallerLog.Write("upgrade: no existing installation found; performing fresh install");
                    return RunInstall(options);
                }
                InstallerLog.Write("upgrade refused: unmanaged installation residue exists without installer state");
                return 2;
            }

            if (state.Stage != "installed" && state.Stage != "verified")
            {
                InstallerLog.Write("upgrade refused: existing installation is not complete (" + state.Stage + "); run rollback first");
                return 2;
            }

            try
            {
                RequireSafeStatePaths(state);
                string preflight = Preflight.RunForUpgrade(options, state);
                InstallerLog.Write("upgrade preflight: " + preflight);
            }
            catch (Exception ex)
            {
                InstallerLog.Write("upgrade preflight failed: " + ex.Message);
                return 1;
            }

            if (options.DryRun)
            {
                InstallerLog.Write("dry run: upgrade preflight passed; no changes written");
                return 0;
            }

            string dataDir = Path.Combine(InstallerOptions.CommonData, "NUCFix");
            string desiredPath = Path.Combine(dataDir, "desired.json");
            string tempBackup = Path.Combine(dataDir, "upgrade-desired-" + Guid.NewGuid().ToString("N") + ".tmp");
            byte[] savedDesired = null;

            if (options.KeepConfig && File.Exists(desiredPath))
            {
                try
                {
                    savedDesired = File.ReadAllBytes(desiredPath);
                    Directory.CreateDirectory(dataDir);
                    WriteAllBytesDurable(tempBackup, savedDesired);
                }
                catch (Exception ex)
                {
                    DeleteFile(tempBackup);
                    InstallerLog.Write("upgrade failed to back up desired.json: " + ex.Message);
                    return 1;
                }
            }

            InstallerLog.Write("upgrade: config=" + (options.KeepConfig ? (savedDesired != null ? "keep" : "keep (none found)") : "clear"));
            InstallerLog.Write("stage=upgrade-uninstall");

            int uninstallCode = RunUninstall(options);
            if (uninstallCode != 0 || File.Exists(options.StatePath))
            {
                if (savedDesired != null && !File.Exists(desiredPath))
                {
                    try { RestoreDesiredBytes(desiredPath, savedDesired); }
                    catch (Exception ex) { InstallerLog.Write("upgrade: failed to restore desired.json after abort: " + ex.Message); }
                }
                DeleteFile(tempBackup);
                InstallerLog.Write(File.Exists(options.StatePath)
                    ? "upgrade aborted: uninstall ended in degraded or incomplete state"
                    : "upgrade aborted: uninstall failed (exit " + uninstallCode + ")");
                return 1;
            }

            if (options.KeepConfig && savedDesired != null)
            {
                try
                {
                    RestoreDesiredBytes(desiredPath, savedDesired);
                    DeleteFile(tempBackup);
                    InstallerLog.Write("upgrade: restored desired.json (" + savedDesired.Length + " bytes)");
                }
                catch (Exception ex)
                {
                    InstallerLog.Write("upgrade failed to restore desired.json: " + ex.Message + "; backup kept at " + tempBackup);
                    return 1;
                }
            }
            else
            {
                DeleteFile(tempBackup);
            }

            InstallerLog.Write("stage=upgrade-install");
            return RunInstall(options);
        }

        private static void WriteAllBytesDurable(string path, byte[] bytes)
        {
            using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
        }

        private static void RestoreDesiredBytes(string desiredPath, byte[] bytes)
        {
            string directory = Path.GetDirectoryName(desiredPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temp = desiredPath + ".tmp";
            WriteAllBytesDurable(temp, bytes);
            if (File.Exists(desiredPath))
            {
                try
                {
                    File.Replace(temp, desiredPath, null, true);
                }
                catch (IOException)
                {
                    File.Delete(desiredPath);
                    File.Move(temp, desiredPath);
                }
            }
            else
            {
                File.Move(temp, desiredPath);
            }
        }

        public static int RunRollback(InstallerOptions options)
        {
            InstallerState state = LoadState(options);
            if (state == null)
            {
                InstallerLog.Write("no installer state; nothing to roll back");
                return 2;
            }
            return Rollback(options, state, "manual rollback") ? 0 : 1;
        }

        public static int RunDetect(InstallerOptions options)
        {
            StartupBackup guard = RegistryStartup.Capture();
            NssTaskBackup task = NssStartupTask.Detect();
            NssPackageInfo package = NssPackage.Detect();

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["nssGuardPresent"] = guard.RunPresent;
            result["nssGuardValue"] = guard.RunValue;
            result["nssTaskPackageInstalled"] = task.PackageInstalled;
            result["nssTaskFound"] = task.Found;
            result["nssTaskFamily"] = task.FamilyName;
            result["nssTaskStatePresent"] = task.StatePresent;
            result["nssTaskState"] = task.State;
            result["nssTaskStateText"] = NssStartupTask.StateText(task.State, task.StatePresent);
            result["nssTaskDisabled"] = NssStartupTask.IsDisabled();
            result["nssPackageName"] = package.PackageName;
            result["nssPackageInstalled"] = package.Installed;
            result["nssPackageFullName"] = package.FullName;
            result["nssPackageVersion"] = package.Version;
            result["nssPackageHealthy"] = package.Healthy;
            result["nssBinaryBackedUp"] = false;
            result["nssPackageBoundary"] = NssPackage.BoundaryLine(package);
            Console.WriteLine(new JavaScriptSerializer().Serialize(result));
            return 0;
        }

        public static int RunStatus(InstallerOptions options)
        {
            InstallerState state = LoadState(options);
            Dictionary<string, object> status = new Dictionary<string, object>();
            status["installed"] = state != null &&
                (state.Stage == "installed" || state.Stage == "verified");
            status["state"] = state;
            Console.WriteLine(new JavaScriptSerializer().Serialize(status));
            return 0;
        }

        private static void Snapshot(InstallerOptions options, InstallerState state)
        {
            DeleteDirectory(state.BackupDir);

            // a stale managed .bak must not enter T0: it is a T1 artifact created after the
            // snapshot, and capturing it would make the post-uninstall verify expect it back
            string original = PatcherRunner.LoadSpec(options.SpecPath).OriginalSha256;
            string keptReason;
            FilePlacement.TryDeleteManagedBackup(VendorBinary, original, out keptReason);
            if (!string.IsNullOrEmpty(keptReason))
            {
                InstallerLog.Write("snapshot: " + keptReason);
            }

            ProcessResult result = PatcherRunner.Snapshot(options.PayloadDir, state.BackupDir, 180000);
            if (result.ExitCode != 0)
                throw new InvalidOperationException("snapshot failed: " + result.Output);
            if (!File.Exists(state.ManifestPath))
                throw new InvalidOperationException("snapshot did not write a manifest");
        }

        private static void StopForInstall()
        {
            ProcessControl.StopByName("NssStartupGuard", 5000);
            ProcessControl.StopByName("NucSoftwareStudio", 5000);
            StopNewProcesses();
            StopVendor();
        }

        private static void StopNewProcesses()
        {
            ProcessControl.StopByName("NUCFix.Ui", 5000);
            ProcessControl.StopByName("NUCFix.Osd", 5000);
            ProcessControl.StopByName("NUCFix.Core", 5000);
            ProcessControl.StopByName("NUCFix.Tray", 5000);
        }

        private static void StopVendor()
        {
            ServiceControl.Stop(VendorService, 30000);
            ProcessControl.WaitForExit(VendorService, 30000);
            Preflight.RequireDeviceOk();
        }

        private static void PatchVendor(InstallerOptions options, InstallerState state)
        {
            string live = VendorBinary;
            string stagingDir = Path.Combine(InstallerOptions.CommonData, "NUCFix", "staging");
            DeleteDirectory(stagingDir);
            Directory.CreateDirectory(stagingDir);
            string staged = Path.Combine(stagingDir, "UniwillService.nucfix.exe");

            try
            {
                ProcessResult patch = PatcherRunner.Patch(options.PayloadDir, live, staged, options.SpecPath, 180000);
                if (patch.ExitCode != 0)
                    throw new InvalidOperationException("patch failed: " + patch.Output);
                if (!File.Exists(staged))
                    throw new InvalidOperationException("patch did not write a staged binary");

                string stagedHash = Hashing.Sha256(staged);
                string original = PatcherRunner.LoadSpec(options.SpecPath).OriginalSha256;
                if (Hashing.Equals(stagedHash, original))
                    throw new InvalidOperationException("patched binary is unchanged");

                PlacementResult placement;
                try
                {
                    placement = FilePlacement.Replace(staged, live, original, true, true);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("managed backup or placement refused: " + ex.Message);
                }
                if (!placement.BackupCreated && !placement.BackupReused)
                    throw new InvalidOperationException(
                        "no managed .bak was created for " + live + " (" + placement.Note + ")");

                string liveHash = Hashing.Sha256(live);
                if (!Hashing.Equals(liveHash, stagedHash))
                    throw new InvalidOperationException("live binary does not match the staged patch");

                state.PatchedSha256 = liveHash;
                state.BackupPath = placement.BackupPath;
                state.BackupSha256 = placement.BackupSha256;
                InstallerLog.Write("backup: " + (placement.BackupCreated ? "created " : "kept ")
                    + placement.BackupPath + " sha256 " + placement.BackupSha256);
            }
            finally
            {
                DeleteDirectory(stagingDir);
            }
        }

        /// 先按 T0 整体还原；T0 缺失或还原失败时退到显式降级路径，只换 .bak 里的原厂二进制。
        private static bool RestoreVendorBinary(InstallerOptions options, InstallerState state, out string error)
        {
            error = "";
            string original = PatcherRunner.LoadSpec(options.SpecPath).OriginalSha256;

            if (File.Exists(state.ManifestPath))
            {
                ProcessResult restore = PatcherRunner.Restore(options.PayloadDir, state.ManifestPath, 180000);
                if (restore.ExitCode == 0)
                {
                    CleanupManagedBackup(original);
                    return true;
                }
                error = "patcher restore exit " + restore.ExitCode + ": " + restore.Output;
            }
            else
            {
                error = "backup manifest is missing: " + state.ManifestPath;
            }

            InstallerLog.Write("restore: " + error);
            InstallerLog.Write("restore: trying the managed .bak path (degraded)");
            ProcessResult degraded = PatcherRunner.RestoreDegraded(options.PayloadDir, state.ManifestPath,
                VendorBinary, original, 180000);
            LogOutput("degraded", degraded.Output);
            if (degraded.ExitCode != 4)
            {
                error = error + "; degraded restore exit " + degraded.ExitCode;
                return false;
            }

            state.Degraded = true;
            state.DegradedReason = "T0 baseline unusable; only the vendor binary was restored from its managed .bak";
            InstallerLog.Write("restore: DEGRADED — service configuration and device state were not restored");
            CleanupManagedBackup(original);
            return true;
        }

        private static void CleanupManagedBackup(string originalSha256)
        {
            string keptReason;
            FilePlacement.TryDeleteManagedBackup(VendorBinary, originalSha256, out keptReason);
            if (!string.IsNullOrEmpty(keptReason))
            {
                InstallerLog.Write("backup: " + keptReason);
            }
        }

        // The vendor restore only reimports SOFTWARE\Uniwill, so the override blob the patched
        // service reads has to be removed explicitly or a later install inherits stale walls.
        private static void RemovePowerWallBlob()
        {
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\NUCFix\PowerWall", false); }
            catch (Exception ex) { InstallerLog.Write("power wall blob: " + ex.Message); }
        }

        // Only the customised Curves value goes; Baseline stays so a later install still has
        // the factory curve to validate against.
        private static void RemoveFanCurveBlob()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\NUCFix\FanCurve", true))
                {
                    if (key != null) key.DeleteValue("Curves", false);
                }
            }
            catch (Exception ex) { InstallerLog.Write("fan curve blob: " + ex.Message); }
        }

        private static void LogOutput(string prefix, string output)
        {
            if (string.IsNullOrEmpty(output)) return;
            string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                InstallerLog.Write(prefix + ": " + line.Trim());
            }
        }

        private static void DeployFiles(InstallerOptions options, InstallerState state)
        {
            Directory.CreateDirectory(state.InstallDir);
            foreach (string name in PayloadFiles) CopyPayload(options, state.InstallDir, name);

            string specName = Path.GetFileName(options.SpecPath);
            CopyFileVerified(options.SpecPath, Path.Combine(state.InstallDir, specName));

            string installerSource = options.PayloadFile("NUCFix.Installer.exe");
            if (!File.Exists(installerSource))
            {
                Assembly entry = Assembly.GetEntryAssembly();
                if (entry != null) installerSource = entry.Location;
            }
            CopyFileVerified(installerSource, Path.Combine(state.InstallDir, "NUCFix.Installer.exe"));

            if (!string.IsNullOrEmpty(options.UninstallerSource))
            {
                string uninstallerTarget = Path.Combine(state.InstallDir, "NUCFix.Uninstall.exe");
                CopyFileVerified(options.UninstallerSource, uninstallerTarget);
                state.UninstallerPath = uninstallerTarget;
            }

            string ui = Path.Combine(state.InstallDir, "NUCFix.Ui.exe");
            Shortcut.Create(state.ShortcutPath, ui, state.InstallDir, "NUC控制台");
            state.ShortcutCreated = true;

            state.InstalledVersion = ProductVersion.Current;
            int estimatedSizeKb = ComputeDirectorySizeKb(state.InstallDir);
            UninstallRegistry.Write(state.InstallDir, state.InstalledVersion,
                !string.IsNullOrEmpty(state.UninstallerPath), estimatedSizeKb);
            state.ArpRegistered = true;
        }

        private static void CopyPayload(InstallerOptions options, string installDir, string name)
        {
            string source = options.PayloadFile(name);
            string target = Path.Combine(installDir, name);
            CopyFileVerified(source, target);
        }

        private static void CopyFileVerified(string source, string target)
        {
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
                throw new FileNotFoundException("payload file missing", source);
            if (File.Exists(target)) throw new IOException("target already exists: " + target);

            File.Copy(source, target, false);
            if (!Hashing.Equals(Hashing.Sha256(source), Hashing.Sha256(target)))
                throw new IOException("payload copy hash mismatch: " + target);
        }

        private static int ComputeDirectorySizeKb(string directory)
        {
            long bytes = 0;
            foreach (string file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(file).Length; } catch { }
            }
            long kb = (bytes + 1023L) / 1024L;
            if (kb < 1L) return 1;
            if (kb > int.MaxValue) return int.MaxValue;
            return (int)kb;
        }

        private static void StartVendor(InstallerState state)
        {
            ServiceControl.Start(VendorService, 30000);
            int pid = WaitVendorPid(30000);
            Thread.Sleep(3000);
            int pidAgain = WaitVendorPid(30000);
            if (pid != pidAgain) throw new InvalidOperationException("vendor service pid changed during startup");
            state.VendorPid = pid.ToString(CultureInfo.InvariantCulture);

            if (state.PatchedSha256.Length != 0 &&
                !Hashing.Equals(Hashing.Sha256(VendorBinary), state.PatchedSha256))
                throw new InvalidOperationException("vendor binary is not the patched file");

            Preflight.RequireDeviceOk();
        }

        private static void StartVendorAfterRestore()
        {
            ServiceControl.Start(VendorService, 30000);
            WaitVendorPid(30000);
            Preflight.RequireDeviceOk();
        }

        private static int WaitVendorPid(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                Process[] processes = Process.GetProcessesByName(VendorService);
                try
                {
                    if (processes.Length == 1) return processes[0].Id;
                    if (processes.Length > 1)
                        throw new InvalidOperationException("multiple UniwillService processes");
                }
                finally
                {
                    foreach (Process process in processes) process.Dispose();
                }
                Thread.Sleep(200);
            }
            throw new TimeoutException("UniwillService process did not appear");
        }

        private static void StartCore(InstallerState state)
        {
            ServiceControl.Start(CoreService, 30000);
            Dictionary<string, object> snapshot = PipeProbe.WaitConnected(CorePipe, 45000);
            string pid = Convert.ToString(snapshot["servicePid"], CultureInfo.InvariantCulture);
            if (pid != state.VendorPid)
                throw new InvalidOperationException("core connected to the wrong vendor pid " + pid);
        }

        private static void VerifyInstall(InstallerOptions options, InstallerState state, DateTime startedLocal)
        {
            Dictionary<string, object> snapshot = PipeProbe.WaitConnected(CorePipe, 45000);
            if (!Convert.ToBoolean(snapshot["everConnected"]))
                throw new InvalidOperationException("core never connected");
            if (Convert.ToInt32(snapshot["featureCount"], CultureInfo.InvariantCulture) <= 0)
                throw new InvalidOperationException("core did not enumerate features");
            if (Convert.ToString(snapshot["profile"], CultureInfo.InvariantCulture) == "Unknown")
                throw new InvalidOperationException("core did not read the performance profile");
            if (!Convert.ToBoolean(snapshot["benchmarkModeKnown"]) ||
                !Convert.ToBoolean(snapshot["passiveCoolingKnown"]))
                throw new InvalidOperationException("core did not confirm performance fields");

            if (ServiceControl.QueryState(CoreService) != "Running")
                throw new InvalidOperationException("NUCFixCore is not running");
            if (ServiceControl.QueryState(VendorService) != "Running")
                throw new InvalidOperationException("UniwillService is not running");
            int vendorPid = WaitVendorPid(5000);
            if (vendorPid.ToString(CultureInfo.InvariantCulture) != state.VendorPid)
                throw new InvalidOperationException("vendor service pid changed after startup");
            if (state.PatchedSha256.Length != 0 &&
                !Hashing.Equals(Hashing.Sha256(VendorBinary), state.PatchedSha256))
                throw new InvalidOperationException("vendor binary is not the patched file");

            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\NUCFixCore"))
            {
                if (key == null) throw new InvalidOperationException("NUCFixCore registry key is missing");
                string imagePath = Convert.ToString(key.GetValue("ImagePath", null));
                if (imagePath == null || !imagePath.StartsWith("\"", StringComparison.Ordinal))
                    throw new InvalidOperationException("NUCFixCore ImagePath is not quoted");
                if (imagePath.IndexOf(CorePath(state.InstallDir), StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException("NUCFixCore ImagePath does not point at the install dir");
                if (Convert.ToInt32(key.GetValue("Start", 0), CultureInfo.InvariantCulture) != 2)
                    throw new InvalidOperationException("NUCFixCore is not set to automatic start");
            }

            StartupBackup current = RegistryStartup.Capture();
            if (current.RunPresent)
                throw new InvalidOperationException("NssStartupGuard Run value is still present");
            if (!NssStartupTask.IsDisabled())
                throw new InvalidOperationException("NSS native startup task is still enabled");

            if (!File.Exists(state.ShortcutPath))
                throw new InvalidOperationException("start menu shortcut is missing");
            if (!File.Exists(Path.Combine(state.InstallDir, "NUCFix.Installer.exe")))
                throw new InvalidOperationException("local installer copy is missing");
            if (!UninstallRegistry.MatchesInstallDir(state.InstallDir))
                throw new InvalidOperationException("ARP uninstall registry entry is missing or mismatched");

            UiProbe.Verify(state.InstallDir, 30000);

            string eventError;
            if (!EventLogCheck.Check(startedLocal, out eventError))
                throw new InvalidOperationException(eventError);

            Preflight.RequireDeviceOk();
        }

        private static void VerifyUninstall(InstallerOptions options, InstallerState state, DateTime startedLocal,
            bool degraded)
        {
            if (!degraded)
            {
                if (!File.Exists(state.ManifestPath))
                    throw new FileNotFoundException("backup manifest is missing", state.ManifestPath);
                ProcessResult verify = PatcherRunner.Verify(options.PayloadDir, state.ManifestPath, 180000);
                if (verify.ExitCode != 0)
                    throw new InvalidOperationException("baseline verify failed: " + verify.Output);
            }
            else
            {
                string original = PatcherRunner.LoadSpec(options.SpecPath).OriginalSha256;
                if (!File.Exists(VendorBinary) || !Hashing.Equals(Hashing.Sha256(VendorBinary), original))
                    throw new InvalidOperationException("degraded uninstall did not restore the vendor binary");
            }

            if (!RegistryStartup.Matches(BuildStartupBackup(state)))
                throw new InvalidOperationException("NssStartupGuard startup values do not match");
            if (!NssStartupTask.Matches(BuildNssTaskBackup(state)))
                throw new InvalidOperationException("NSS native startup task does not match");

            if (ServiceControl.Exists(CoreService))
                throw new InvalidOperationException("NUCFixCore still exists");
            if (Directory.Exists(state.InstallDir))
                throw new InvalidOperationException("install directory still exists");
            if (ProcessControl.IsRunning("NUCFix.Ui") || ProcessControl.IsRunning("NUCFix.Core"))
                throw new InvalidOperationException("NUCFix process still running");
            if (File.Exists(state.ShortcutPath))
                throw new InvalidOperationException("start menu shortcut still exists");
            if (UninstallRegistry.Exists())
                throw new InvalidOperationException("ARP uninstall registry key still exists");

            if (state.VendorWasRunning)
            {
                if (ServiceControl.QueryState(VendorService) != "Running")
                    throw new InvalidOperationException("UniwillService is not running");
                Preflight.RequireDeviceOk();
            }

            string eventError;
            if (!EventLogCheck.Check(startedLocal, out eventError))
                throw new InvalidOperationException(eventError);
        }

        private static bool Rollback(InstallerOptions options, InstallerState state, string reason)
        {
            string failedStage = RollbackStage(state);
            InstallerLog.Write("rollback: stage=" + failedStage + " reason=" + reason);
            InstallerLog.Write(NssPackage.BoundaryLine(NssPackage.Detect()));
            state.LastError = reason;
            TrySaveState(state, options);

            try
            {
                RequireSafeStatePaths(state);
                StopNewProcesses();
                if (ServiceControl.Exists(CoreService)) ServiceControl.Delete(CoreService);
                Shortcut.Delete(state.ShortcutPath);
                UninstallRegistry.Delete();

                if (Reached(failedStage, "files") && Directory.Exists(state.InstallDir))
                    DeleteInstallDirectory(state.InstallDir);

                // The vendor binary comes back before the NSS startup chain, as in uninstall: a
                // startup restore that cannot succeed must not leave the patched binary in place,
                // because the surviving state file then makes preflight refuse every install.
                if (Reached(failedStage, "vendor-stopped"))
                {
                    ServiceControl.Stop(VendorService, 30000);
                    ProcessControl.WaitForExit(VendorService, 30000);

                    if (Reached(failedStage, "patched"))
                    {
                        string restoreError;
                        if (!RestoreVendorBinary(options, state, out restoreError))
                            throw new InvalidOperationException("patcher restore failed: " + restoreError);
                        RemovePowerWallBlob();
                        RemoveFanCurveBlob();
                    }
                }

                if (Reached(failedStage, "startup"))
                {
                    RegistryStartup.Restore(BuildStartupBackup(state));
                    OsdStartup.Remove();
                    NssTaskBackup task = BuildNssTaskBackup(state);
                    NssStartupTask.Restore(task);
                    if (!NssStartupTask.Matches(task))
                        throw new InvalidOperationException("NSS native startup task did not restore");
                }

                if (Reached(failedStage, "vendor-stopped") && state.VendorWasRunning)
                    StartVendorAfterRestore();

                // Before vendor-stopped nothing was modified, so there is no baseline to confirm.
                // Verifying anyway turns an unreadable T0 into a permanent lockout: rollback fails,
                // the state file survives, and preflight then refuses every install.
                if (!state.Degraded && Reached(failedStage, "vendor-stopped") && File.Exists(state.ManifestPath))
                {
                    ProcessResult verify = PatcherRunner.Verify(options.PayloadDir, state.ManifestPath, 180000);
                    if (verify.ExitCode != 0)
                        throw new InvalidOperationException("baseline verify failed: " + verify.Output);
                }

                if (Reached(failedStage, "startup") && !RegistryStartup.Matches(BuildStartupBackup(state)))
                    throw new InvalidOperationException("NssStartupGuard startup values do not match");
                if (ServiceControl.Exists(CoreService))
                    throw new InvalidOperationException("NUCFixCore still exists");
                if (Directory.Exists(state.InstallDir))
                    throw new InvalidOperationException("install directory still exists");
                if (ProcessControl.IsRunning("NUCFix.Ui") || ProcessControl.IsRunning("NUCFix.Core"))
                    throw new InvalidOperationException("NUCFix process still running");
                if (UninstallRegistry.Exists())
                    throw new InvalidOperationException("ARP uninstall registry key still exists");

                if (state.Degraded)
                {
                    state.Stage = "rollback-degraded";
                    TrySaveState(state, options);
                    InstallerLog.Write("rollback complete (DEGRADED): only the vendor binary was restored; "
                        + "installer state and backups are kept for inspection");
                    return true;
                }

                InstallStateStore.Delete(options.StatePath);
                DeleteDirectory(state.BackupDir);
                DeleteEmptyBackupRoot(state.BackupDir);
                InstallerLog.Write("rollback complete");
                return true;
            }
            catch (Exception ex)
            {
                state.Stage = "rollback-failed";
                state.LastError = reason + "; rollback: " + ex.GetType().Name + ": " + ex.Message;
                TrySaveState(state, options);
                InstallerLog.Write("rollback failed: " + ex.GetType().Name + ": " + ex.Message);
                // A stopped vendor service means no fan control; never leave the machine that way.
                try { if (ServiceControl.QueryState(VendorService) != "Running") StartVendorAfterRestore(); } catch { }
                return false;
            }
        }

        private static StartupBackup BuildStartupBackup(InstallerState state)
        {
            StartupBackup backup = new StartupBackup();
            backup.RunPresent = state.NssRunPresent;
            backup.RunValue = state.NssRunValue ?? "";
            backup.RunKind = state.NssRunKind;
            backup.ApprovedPresent = state.NssApprovedPresent;
            backup.ApprovedHex = state.NssApprovedHex ?? "";
            return backup;
        }

        private static void ApplyNssTaskBackup(InstallerState state, NssTaskBackup backup)
        {
            state.NssTaskPackageInstalled = backup.PackageInstalled;
            state.NssTaskFound = backup.Found;
            state.NssTaskFamily = backup.FamilyName ?? "";
            state.NssTaskStatePresent = backup.StatePresent;
            state.NssTaskState = backup.State;
            state.NssTaskCreated = backup.Created;
        }

        private static NssTaskBackup BuildNssTaskBackup(InstallerState state)
        {
            NssTaskBackup backup = new NssTaskBackup();
            backup.PackageInstalled = state.NssTaskPackageInstalled;
            backup.Found = state.NssTaskFound;
            backup.FamilyName = state.NssTaskFamily ?? "";
            backup.StatePresent = state.NssTaskStatePresent;
            backup.State = state.NssTaskState;
            backup.Created = state.NssTaskCreated;
            return backup;
        }

        internal static bool Reached(string stage, string target)
        {
            int actual = Array.IndexOf(StageOrder, stage);
            int wanted = Array.IndexOf(StageOrder, target);
            if (actual < 0 || wanted < 0) return false;
            return actual >= wanted;
        }

        private static void Inject(InstallerOptions options, string stage)
        {
            if (!string.IsNullOrEmpty(options.FailAt) && options.FailAt == stage)
                throw new InjectedFailureException("injected failure after " + stage);
        }

        private static InstallerState LoadState(InstallerOptions options)
        {
            string error;
            InstallerState state = InstallStateStore.Load(options.StatePath, out error);
            if (error.Length != 0) InstallerLog.Write("installer state: " + error);
            return state;
        }

        private static void SaveState(InstallerState state, InstallerOptions options)
        {
            string error;
            if (!InstallStateStore.Save(options.StatePath, state, out error))
                throw new IOException("installer state save failed: " + error);
        }

        private static void TrySaveState(InstallerState state, InstallerOptions options)
        {
            string error;
            if (!InstallStateStore.Save(options.StatePath, state, out error))
                InstallerLog.Write("installer state save failed: " + error);
        }

        private static void SaveStage(InstallerState state, InstallerOptions options, string stage)
        {
            NoteStage(state, stage);
            SaveState(state, options);
            InstallerLog.Write("stage=" + stage);
        }

        // Stage only ever holds the current step, which during an interrupted uninstall or a
        // failed rollback is no longer an install step. Rollback needs the furthest install
        // stage that was actually reached, so it is tracked separately here.
        internal static void NoteStage(InstallerState state, string stage)
        {
            state.Stage = stage;
            int index = Array.IndexOf(StageOrder, stage);
            if (index < 0) return;
            int highest = Array.IndexOf(StageOrder, state.MaxStage ?? "");
            if (index > highest) state.MaxStage = stage;
        }

        internal static string RollbackStage(InstallerState state)
        {
            if (!string.IsNullOrEmpty(state.MaxStage)) return state.MaxStage;
            return state.Stage ?? "";
        }

        private static string UtcNow()
        {
            return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        }

        internal static bool IsPathUnder(string candidate, string root)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(root)) return false;
            string fullCandidate = Path.GetFullPath(candidate).TrimEnd('\\');
            string fullRoot = Path.GetFullPath(root).TrimEnd('\\');
            if (string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
            return fullCandidate.StartsWith(fullRoot + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string VendorBinary
        {
            get { return Path.Combine(Environment.SystemDirectory, "UniwillService", "UniwillService.exe"); }
        }

        private static string CorePath(string installDir)
        {
            return Path.Combine(installDir, "NUCFix.Core.exe");
        }

        private static void RequireSafeStatePaths(InstallerState state)
        {
            string install = Path.GetFullPath(state.InstallDir);
            string programFiles = Path.GetFullPath(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd('\\') + "\\";
            if (!install.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("install directory is outside Program Files: " + install);

            string backup = Path.GetFullPath(state.BackupDir);
            string backupRoot = Path.GetFullPath(
                Path.Combine(InstallerOptions.CommonData, "NUCFix")).TrimEnd('\\') + "\\";
            if (!backup.StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("backup directory is outside ProgramData\\NUCFix: " + backup);

            string shortcut = Path.GetFullPath(state.ShortcutPath);
            string startMenu = Path.GetFullPath(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)).TrimEnd('\\') + "\\";
            if (!shortcut.StartsWith(startMenu, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("shortcut is outside the common start menu: " + shortcut);
        }

        private static void DeleteInstallDirectory(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            Directory.Delete(path, true);
        }

        private static void DeleteDirectory(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            try { Directory.Delete(path, true); } catch { }
        }

        private static void DeleteEmptyBackupRoot(string backupDir)
        {
            try
            {
                string parent = Path.GetDirectoryName(backupDir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)
                    && Directory.GetFileSystemEntries(parent).Length == 0)
                    Directory.Delete(parent);
            }
            catch
            {
            }
        }

        private static void DeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
