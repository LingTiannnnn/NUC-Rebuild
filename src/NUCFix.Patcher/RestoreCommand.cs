using System;
using System.Collections.Generic;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Web.Script.Serialization;

internal static class RestoreCommand
{
    private const string ServiceName = "UniwillService";

    public static int Run(string manifestPath, bool dryRun, bool prune, bool stopService, bool startService)
    {
        if (!File.Exists(manifestPath))
        {
            Console.WriteLine("manifest not found: " + manifestPath);
            return 2;
        }

        Manifest m;
        try
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = int.MaxValue;
            m = serializer.Deserialize<Manifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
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

        int invalid = ValidateBackups(m, baseDir);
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
        int registryChanged = RestoreRegistry(m, baseDir, dryRun);
        int pruned = prune ? PruneExtras(m, dryRun) : 0;

        Console.WriteLine();
        Console.WriteLine("files        : " + restored + " restored");
        Console.WriteLine("registry     : " + registryChanged + " imported");
        if (prune)
        {
            Console.WriteLine("pruned       : " + pruned);
        }

        if (dryRun)
        {
            Console.WriteLine("result       : dry run, nothing written");
            return 0;
        }

        int mismatches = VerifyAfter(m);
        if (mismatches > 0)
        {
            Console.WriteLine("result       : restored with " + mismatches + " mismatch(es)");
            return 1;
        }

        if (startService)
        {
            if (!StartService())
            {
                Console.WriteLine("result       : restored, but service did not start");
                return 1;
            }
        }

        Console.WriteLine("result       : restored and verified");
        return 0;
    }

    private static int ValidateBackups(Manifest m, string baseDir)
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
        return restored;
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

    private static int RestoreRegistry(Manifest m, string baseDir, bool dryRun)
    {
        int imported = 0;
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

            string file = Path.Combine(baseDir, entry.File);
            if (!File.Exists(file))
            {
                Console.WriteLine("registry - : missing " + entry.File);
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
            }
        }
        return imported;
    }

    private static int PruneExtras(Manifest m, bool dryRun)
    {
        HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FileEntry entry in m.Files)
        {
            known.Add(entry.Path);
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
                if (known.Contains(file))
                {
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

    private static int VerifyAfter(Manifest m)
    {
        int mismatches = 0;
        foreach (FileEntry entry in m.Files)
        {
            if (!File.Exists(entry.Path))
            {
                Console.WriteLine("verify -- : missing " + entry.Path);
                mismatches++;
                continue;
            }

            if (Native.Sha256(entry.Path) != entry.Sha256)
            {
                Console.WriteLine("verify ~  : hash mismatch " + entry.Path);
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
