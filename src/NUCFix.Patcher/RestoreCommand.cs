using System;
using System.Collections.Generic;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Web.Script.Serialization;

internal static class RestoreCommand
{
    private const string ServiceName = "UniwillService";

    public static int Run(string manifestPath, bool dryRun, bool prune, bool stopService, bool startService,
        bool degraded, string target, string originalSha256)
    {
        if (degraded)
        {
            return RunDegraded(manifestPath, target, originalSha256, dryRun, prune, stopService, startService);
        }

        if (manifestPath == null || !File.Exists(manifestPath))
        {
            Console.WriteLine("manifest not found: " + manifestPath);
            return 2;
        }

        Manifest m;
        try
        {
            m = LoadManifest(manifestPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine("manifest unreadable: " + ex.GetType().Name + " " + ex.Message);
            return 2;
        }

        string baseDir = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
        Console.WriteLine("restore from " + Path.GetFullPath(manifestPath));
        Console.WriteLine("captured at  " + m.CapturedAt);
        Console.WriteLine("mode         : " + (dryRun ? "dry run" : "apply"));
        PrintNssBoundary(m);

        if (m.Files == null || m.Files.Count == 0)
        {
            Console.WriteLine("refused      : manifest has no files");
            return 2;
        }

        Console.WriteLine();
        if (!dryRun && !IsAdministrator())
        {
            Console.WriteLine("refused      : restore needs elevation, run from an administrator shell");
            return 2;
        }

        int invalid = ValidateBackups(m, baseDir, dryRun);
        if (invalid > 0)
        {
            Console.WriteLine("refused      : baseline is incomplete or corrupt (" + invalid + " problem(s))");
            return 2;
        }
        Console.WriteLine("baseline     : verified (" + m.Files.Count + " files)");

        bool running = IsServiceRunning();
        bool touchesService = TouchesService(m);
        Console.WriteLine("service      : " + (running ? "running" : "not running"));

        if (touchesService && running && !stopService)
        {
            Console.WriteLine("refused      : service is running, pass --stop-service or stop it first");
            return 2;
        }

        if (touchesService && running && stopService && !dryRun)
        {
            if (!StopService())
            {
                Console.WriteLine("refused      : service did not stop");
                return 2;
            }
        }

        int restored = RestoreFiles(m, baseDir, dryRun);
        int registryImported;
        int registryFailed = RestoreRegistry(m, baseDir, dryRun, out registryImported);
        int pruned = prune ? PruneExtras(m, dryRun) : 0;

        Console.WriteLine();
        Console.WriteLine("files        : " + restored + " restored");
        Console.WriteLine("registry     : " + registryImported + " imported"
            + (registryFailed > 0 ? ", " + registryFailed + " failed" : ""));
        if (prune)
        {
            Console.WriteLine("pruned       : " + pruned);
        }

        if (dryRun)
        {
            Console.WriteLine("result       : dry run, nothing written");
            return 0;
        }

        List<FileEntry> failed;
        int mismatches = VerifyAfter(m, out failed);
        if (mismatches > 0)
        {
            int repaired = RepairFromManagedBackups(failed, dryRun);
            mismatches -= repaired;
            if (repaired > 0)
            {
                Console.WriteLine("recovered : " + repaired + " file(s) from the managed .bak");
            }
        }

        if (mismatches > 0)
        {
            Console.WriteLine("result       : restored with " + mismatches + " mismatch(es)"
                + (registryFailed > 0 ? ", " + registryFailed + " registry failure(s)" : ""));
            return 1;
        }

        if (startService)
        {
            if (!StartService())
            {
                Console.WriteLine("result       : restored, but service did not start"
                    + (registryFailed > 0 ? ", " + registryFailed + " registry failure(s)" : ""));
                return 1;
            }
        }

        if (registryFailed > 0)
        {
            Console.WriteLine("result       : files restored, " + registryFailed + " registry failure(s)");
            return 1;
        }

        Console.WriteLine("result       : restored and verified");
        return 0;
    }

    private static Manifest LoadManifest(string path)
    {
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        serializer.MaxJsonLength = int.MaxValue;
        return serializer.Deserialize<Manifest>(File.ReadAllText(path, Encoding.UTF8));
    }

    private static void PrintNssBoundary(Manifest m)
    {
        NssInfo nss = m.Nss;
        if (nss == null)
        {
            Console.WriteLine("nss          : not recorded; NSS binaries are never backed up");
            return;
        }
        if (!nss.Installed)
        {
            Console.WriteLine("nss          : " + nss.PackageName
                + " is not installed; nothing to restore for NSS (driver-side restore is unaffected)");
            return;
        }
        Console.WriteLine("nss          : " + nss.PackageName + " " + nss.Version
            + " is not backed up (WindowsApps package); this restore does not recover the NSS program itself");
    }

    private static int RunDegraded(string manifestPath, string target, string originalSha256,
        bool dryRun, bool prune, bool stopService, bool startService)
    {
        List<FileEntry> targets = new List<FileEntry>();
        Manifest m = null;

        if (manifestPath != null && File.Exists(manifestPath))
        {
            try
            {
                m = LoadManifest(manifestPath);
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(target))
                {
                    Console.WriteLine("manifest unreadable: " + ex.GetType().Name + " " + ex.Message);
                    return 2;
                }
                Console.WriteLine("manifest unreadable, continuing with --target: " + ex.GetType().Name + " " + ex.Message);
                m = null;
            }
            if (m != null && m.Files != null)
            {
                foreach (FileEntry entry in m.Files)
                {
                    AddTarget(targets, entry.Path, entry.Sha256);
                }
            }
        }

        if (!string.IsNullOrEmpty(target))
        {
            if (string.IsNullOrEmpty(originalSha256))
            {
                Console.WriteLine("refused      : --target needs --original-sha256");
                return 2;
            }
            AddTarget(targets, target, originalSha256);
        }

        if (targets.Count == 0)
        {
            Console.WriteLine("refused      : degraded restore needs a readable manifest or --target");
            return 2;
        }

        Console.WriteLine("restore from : managed .bak only" + (m == null ? " (no manifest)" : " (" + Path.GetFullPath(manifestPath) + ")"));
        Console.WriteLine("mode         : degraded (T1 .bak only)");
        if (prune)
        {
            Console.WriteLine("prune        : ignored in degraded mode");
        }
        if (m != null)
        {
            PrintNssBoundary(m);
        }
        else
        {
            Console.WriteLine("nss          : not recorded; NSS binaries are never backed up");
        }

        if (!dryRun && !IsAdministrator())
        {
            Console.WriteLine("refused      : restore needs elevation, run from an administrator shell");
            return 2;
        }

        bool running = IsServiceRunning();
        bool touchesService = TouchesServiceTargets(targets);
        Console.WriteLine("service      : " + (running ? "running" : "not running"));

        if (touchesService && running && !stopService)
        {
            Console.WriteLine("refused      : service is running, pass --stop-service or stop it first");
            return 2;
        }

        bool stoppedByUs = false;
        if (touchesService && running && stopService && !dryRun)
        {
            // The normal path validates the baseline before it stops the service. Stopping first
            // and then finding no usable .bak leaves the machine without fan control.
            if (CountUsableBackups(targets) == 0)
            {
                Console.WriteLine("refused      : no usable .bak found");
                return 2;
            }
            if (!StopService())
            {
                Console.WriteLine("refused      : service did not stop");
                return 2;
            }
            stoppedByUs = true;
        }

        int restored = 0;
        int already = 0;
        int skipped = 0;
        int failed = 0;

        foreach (FileEntry entry in targets)
        {
            string bak = FilePlacement.BackupPathFor(entry.Path);
            if (!File.Exists(bak))
            {
                Console.WriteLine("bak --    : missing " + bak);
                skipped++;
                continue;
            }

            if (!FilePlacement.SameHash(FilePlacement.Sha256(bak), entry.Sha256))
            {
                Console.WriteLine("bak ~     : corrupt or foreign " + bak);
                skipped++;
                continue;
            }

            bool liveMatches = File.Exists(entry.Path) &&
                FilePlacement.SameHash(FilePlacement.Sha256(entry.Path), entry.Sha256);
            if (liveMatches)
            {
                Console.WriteLine("bak ok    : live already matches " + entry.Path);
                already++;
                continue;
            }

            if (dryRun)
            {
                Console.WriteLine("would restore: " + entry.Path + " from " + bak);
                restored++;
                continue;
            }

            try
            {
                FilePlacement.ConsumeBackup(bak, entry.Path);
                if (FilePlacement.SameHash(FilePlacement.Sha256(entry.Path), entry.Sha256))
                {
                    Console.WriteLine("restored  : " + entry.Path + " (from " + bak + ")");
                    restored++;
                }
                else
                {
                    Console.WriteLine("failed    : hash mismatch after restore " + entry.Path);
                    failed++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("failed    : " + entry.Path + " " + ex.GetType().Name + " " + ex.Message);
                failed++;
            }
        }

        Console.WriteLine();
        Console.WriteLine("files        : " + restored + " restored from .bak, " + already + " already original, "
            + skipped + " skipped");

        if (restored + already == 0)
        {
            RestartAfterFailure(stoppedByUs);
            Console.WriteLine("refused      : no usable .bak found");
            return 2;
        }

        if (dryRun)
        {
            Console.WriteLine("result       : dry run, nothing written");
            return 0;
        }

        if (failed > 0)
        {
            RestartAfterFailure(stoppedByUs);
            Console.WriteLine("result       : degraded restore failed (" + failed + " file(s))");
            return 1;
        }

        if (startService)
        {
            if (!StartService())
            {
                Console.WriteLine("result       : degraded restore done, but service did not start");
                return 1;
            }
        }

        Console.WriteLine("restored: DEGRADED — 服务配置与设备状态未完整恢复（仅还原 " + restored
            + " 个二进制；注册表/服务配置/启动链未恢复）");
        return 4;
    }

    // Must match the restore loop exactly: a missing or foreign .bak is skipped there even when
    // the live file already holds the original bytes, so it cannot count as usable here.
    private static int CountUsableBackups(List<FileEntry> targets)
    {
        int usable = 0;
        foreach (FileEntry entry in targets)
        {
            string bak = FilePlacement.BackupPathFor(entry.Path);
            if (!File.Exists(bak)) continue;
            if (!FilePlacement.SameHash(FilePlacement.Sha256(bak), entry.Sha256)) continue;
            usable++;
        }
        return usable;
    }

    // A command that stopped the vendor service itself must not leave it stopped on a failure
    // exit: no vendor service means no fan control. ConsumeBackup swaps directory entries, so a
    // failed restore leaves the target as it was and the .bak in place.
    private static void RestartAfterFailure(bool stoppedByUs)
    {
        if (!stoppedByUs || IsServiceRunning()) return;
        StartService();
    }

    private static void AddTarget(List<FileEntry> targets, string path, string sha256)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(sha256))
        {
            return;
        }
        foreach (FileEntry entry in targets)
        {
            if (string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        FileEntry added = new FileEntry();
        added.Path = path;
        added.Sha256 = sha256;
        targets.Add(added);
    }

    private static bool TouchesServiceTargets(List<FileEntry> targets)
    {
        foreach (FileEntry entry in targets)
        {
            if (entry.Path != null &&
                entry.Path.StartsWith(Native.ServiceDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static int RepairFromManagedBackups(List<FileEntry> failed, bool dryRun)
    {
        int repaired = 0;
        foreach (FileEntry entry in failed)
        {
            string bak = FilePlacement.BackupPathFor(entry.Path);
            if (!File.Exists(bak))
            {
                continue;
            }
            if (!FilePlacement.IsManagedBackup(bak, entry.Path, entry.Sha256))
            {
                Console.WriteLine("bak ~     : not a managed backup " + bak);
                continue;
            }

            if (dryRun)
            {
                Console.WriteLine("would recover: " + entry.Path + " from " + bak);
                repaired++;
                continue;
            }

            try
            {
                FilePlacement.ConsumeBackup(bak, entry.Path);
                if (FilePlacement.SameHash(FilePlacement.Sha256(entry.Path), entry.Sha256))
                {
                    Console.WriteLine("recovered : " + entry.Path + " (from " + bak + ")");
                    repaired++;
                }
                else
                {
                    Console.WriteLine("recovered !: " + entry.Path + " still mismatched");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("recovered !: " + entry.Path + " " + ex.GetType().Name + " " + ex.Message);
            }
        }
        return repaired;
    }

    private static int ValidateBackups(Manifest m, string baseDir, bool dryRun)
    {
        int problems = 0;
        foreach (FileEntry entry in m.Files)
        {
            string backup = Path.Combine(baseDir, entry.Backup);
            if (!File.Exists(backup))
            {
                Console.WriteLine("backup -- : missing " + entry.Backup);
                problems++;
                continue;
            }

            if (Native.Sha256(backup) != entry.Sha256)
            {
                Console.WriteLine("backup ~  : corrupt " + entry.Backup);
                problems++;
            }
        }

        // A dry run reports a missing export from RestoreRegistry instead of refusing, so the
        // diagnostic path stays usable; an apply refuses before touching the service.
        if (!dryRun && m.Registry != null)
        {
            foreach (RegistryExport entry in m.Registry)
            {
                if (!IsRestorableKey(entry.Key)) continue;
                string export = string.IsNullOrEmpty(entry.File) ? null : Path.Combine(baseDir, entry.File);
                if (export == null || !File.Exists(export))
                {
                    Console.WriteLine("backup -- : missing registry export "
                        + (string.IsNullOrEmpty(entry.File) ? "(none recorded)" : entry.File));
                    problems++;
                }
            }
        }
        return problems;
    }

    private static bool IsAdministrator()
    {
        using (System.Security.Principal.WindowsIdentity identity =
            System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            System.Security.Principal.WindowsPrincipal principal =
                new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    private static bool TouchesService(Manifest m)
    {
        string serviceDir = Native.ServiceDirectory;
        foreach (FileEntry entry in m.Files)
        {
            if (entry.Path != null && entry.Path.StartsWith(serviceDir, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (m.Registry != null)
        {
            foreach (RegistryExport entry in m.Registry)
            {
                if (entry.Key != null &&
                    entry.Key.StartsWith(@"HKLM\SYSTEM\CurrentControlSet\Services\", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsRestorableKey(string key)
    {
        if (key == null)
        {
            return false;
        }

        // startup entries are managed explicitly by the installer, not by whole-key import:
        // importing a Run key can silently re-enable entries that were deliberately turned off
        if (key.StartsWith(@"HKLM\SYSTEM\CurrentControlSet\Services\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return key.Equals(@"HKLM\SOFTWARE\Uniwill", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsServiceRunning()
    {
        try
        {
            using (ServiceController sc = new ServiceController(ServiceName))
            {
                return sc.Status == ServiceControllerStatus.Running;
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool StopService()
    {
        try
        {
            using (ServiceController sc = new ServiceController(ServiceName))
            {
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    sc.Stop();
                }
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                Console.WriteLine("service      : stopped");
                return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("service      : stop failed " + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }

    private static bool StartService()
    {
        try
        {
            using (ServiceController sc = new ServiceController(ServiceName))
            {
                if (sc.Status != ServiceControllerStatus.Running)
                {
                    sc.Start();
                }
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                Console.WriteLine("service      : started");
                return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("service      : start failed " + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }

    private static int RestoreFiles(Manifest m, string baseDir, bool dryRun)
    {
        int restored = 0;
        foreach (FileEntry entry in m.Files)
        {
            string current = null;
            if (File.Exists(entry.Path))
            {
                current = Native.Sha256(entry.Path);
            }

            if (string.Equals(current, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (dryRun)
            {
                Console.WriteLine("would fix : " + entry.Path);
                restored++;
                continue;
            }

            string backup = Path.Combine(baseDir, entry.Backup);
            try
            {
                ReplaceEntry(backup, entry.Path);
                restored++;
                Console.WriteLine("restored  : " + entry.Path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("failed    : " + entry.Path + " " + ex.GetType().Name + " " + ex.Message);
            }
        }
        restored += NormalizeConsole(m, dryRun);
        return restored;
    }

    /// 改名对归一：清单记录的名字就是基线名，另一个只是它的受管替代名。T0 可能采集到
    /// 任一方向，卸载与回滚也可能发生在任一开关态，归一到基线名之后 verify 才能回 match。
    private static int NormalizeConsole(Manifest m, bool dryRun)
    {
        FileEntry entry = null;
        foreach (FileEntry candidate in m.Files)
        {
            if (ConsoleComponent.IsRenamePair(candidate.Path))
            {
                entry = candidate;
                break;
            }
        }
        if (entry == null) return 0;
        string other = ConsoleComponent.CounterpartPath(entry.Path);
        if (other == null || !File.Exists(other)) return 0;
        // 不是原厂字节就不删：那可能是唯一降级源，交 verify 报偏差更安全。
        if (!ConsoleComponent.IsOriginal(other)) return 0;
        // 基线名没落位就删替代名，会让目录里一个组件名都不剩。dry-run 不写盘，
        // 按「RestoreFiles 会把它还原」判断。
        if (!dryRun && !BaselineInPlace(entry))
        {
            Console.WriteLine("console   : kept " + other + " (baseline name not in place)");
            return 0;
        }

        if (dryRun)
        {
            Console.WriteLine("would normalize: " + other);
            return 1;
        }

        try
        {
            File.Delete(other);
            Console.WriteLine("console   : normalized " + entry.Path);
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("failed    : " + other + " " + ex.GetType().Name + " " + ex.Message);
            return 0;
        }
    }

    private static bool BaselineInPlace(FileEntry entry)
    {
        return File.Exists(entry.Path) &&
            string.Equals(Native.Sha256(entry.Path), entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static void ReplaceEntry(string backup, string target)
    {
        string dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // writing through the existing entry would follow hardlinks into the driver store,
        // so replace the directory entry instead
        string temp = target + ".nucfix.new";
        File.Copy(backup, temp, true);
        if (File.Exists(target))
        {
            File.Replace(temp, target, null);
        }
        else
        {
            File.Move(temp, target);
        }
    }

    private static int RestoreRegistry(Manifest m, string baseDir, bool dryRun, out int imported)
    {
        imported = 0;
        int failed = 0;
        if (m.Registry == null)
        {
            return 0;
        }

        foreach (RegistryExport entry in m.Registry)
        {
            if (!IsRestorableKey(entry.Key))
            {
                Console.WriteLine("registry ~ : deferred " + entry.Key);
                continue;
            }

            string file = string.IsNullOrEmpty(entry.File) ? null : Path.Combine(baseDir, entry.File);
            if (file == null || !File.Exists(file))
            {
                Console.WriteLine("registry - : missing "
                    + (string.IsNullOrEmpty(entry.File) ? "(none recorded)" : entry.File));
                failed++;
                continue;
            }

            if (dryRun)
            {
                Console.WriteLine("would import: " + entry.Key);
                imported++;
                continue;
            }

            ProcessResult r = Native.Run("reg.exe", "import \"" + file + "\"");
            if (r.ExitCode == 0)
            {
                imported++;
            }
            else
            {
                Console.WriteLine("registry ! : " + entry.Key + " " + r.Combined);
                failed++;
            }
        }
        return failed;
    }

    private static int PruneExtras(Manifest m, bool dryRun)
    {
        Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FileEntry entry in m.Files)
        {
            known[entry.Path] = entry.Sha256;
            string dir = Path.GetDirectoryName(entry.Path);
            if (!string.IsNullOrEmpty(dir))
            {
                dirs.Add(dir);
            }
        }

        int removed = 0;
        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (string file in Directory.GetFiles(dir))
            {
                if (known.ContainsKey(file))
                {
                    continue;
                }

                if (IsManagedBackup(file, known))
                {
                    Console.WriteLine("prune --  : kept managed .bak " + file);
                    continue;
                }

                // 基线名不在位时，替代名是目录里仅存的组件名，绝不能删；基线名在位时
                // 它只是重复项，交给 prune 清掉才能让 verify 回 match。
                if (ConsoleComponent.IsRenamePair(file) && ConsoleComponent.IsOriginal(file) &&
                    !BaselineEntryInPlace(ConsoleComponent.CounterpartPath(file), known))
                {
                    Console.WriteLine("prune --  : kept console rename pair " + file);
                    continue;
                }

                if (dryRun)
                {
                    Console.WriteLine("would prune: " + file);
                    removed++;
                    continue;
                }

                try
                {
                    File.Delete(file);
                    removed++;
                    Console.WriteLine("pruned    : " + file);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("prune !   : " + file + " " + ex.GetType().Name);
                }
            }
        }
        return removed;
    }

    private static bool IsManagedBackup(string file, Dictionary<string, string> known)
    {
        if (!file.EndsWith(FilePlacement.BackupSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string stem = file.Substring(0, file.Length - FilePlacement.BackupSuffix.Length);
        string sha;
        if (!known.TryGetValue(stem, out sha))
        {
            return false;
        }
        return FilePlacement.IsManagedBackup(file, stem, sha);
    }

    private static bool BaselineEntryInPlace(string baseline, Dictionary<string, string> known)
    {
        if (baseline == null) return false;
        string sha;
        if (!known.TryGetValue(baseline, out sha)) return false;
        return File.Exists(baseline) &&
            string.Equals(Native.Sha256(baseline), sha, StringComparison.OrdinalIgnoreCase);
    }

    private static int VerifyAfter(Manifest m, out List<FileEntry> failed)
    {
        failed = new List<FileEntry>();
        int mismatches = 0;
        foreach (FileEntry entry in m.Files)
        {
            if (!File.Exists(entry.Path))
            {
                Console.WriteLine("verify -- : missing " + entry.Path);
                failed.Add(entry);
                mismatches++;
                continue;
            }

            if (Native.Sha256(entry.Path) != entry.Sha256)
            {
                Console.WriteLine("verify ~  : hash mismatch " + entry.Path);
                failed.Add(entry);
                mismatches++;
            }
        }

        if (mismatches == 0)
        {
            Console.WriteLine("verify    : all files match baseline");
        }
        return mismatches;
    }
}
