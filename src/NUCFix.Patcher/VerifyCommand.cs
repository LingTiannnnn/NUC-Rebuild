using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal static class VerifyCommand
{
    public static int Run(string manifestPath)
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
        Console.WriteLine("verify against " + Path.GetFullPath(manifestPath));
        Console.WriteLine("captured at    " + m.CapturedAt);
        Console.WriteLine();

        int drift = 0;
        drift += VerifyService(m);
        drift += VerifyFiles(m);
        drift += VerifyStartup(m);
        drift += VerifyDrivers(m, baseDir);

        Console.WriteLine();
        if (drift == 0)
        {
            Console.WriteLine("result    : match");
            return 0;
        }

        Console.WriteLine("result    : drift (" + drift + ")");
        return 1;
    }

    private static int VerifyService(Manifest m)
    {
        int drift = 0;
        ServiceInfo current = ReadServiceNow();

        drift += Compare("service.ImagePath", m.Service.ImagePath, current.ImagePath);
        drift += Compare("service.Start", m.Service.Start.ToString(), current.Start.ToString());
        drift += Compare("service.Type", m.Service.Type.ToString(), current.Type.ToString());
        drift += Compare("service.ErrorControl", m.Service.ErrorControl.ToString(), current.ErrorControl.ToString());
        drift += Compare("service.Account", m.Service.Account, current.Account);
        drift += Compare("service.FailureActions", m.Service.FailureActionsHex, current.FailureActionsHex);

        if (drift == 0)
        {
            Console.WriteLine("service   : match");
        }
        return drift;
    }

    private static ServiceInfo ReadServiceNow()
    {
        const string key = @"SYSTEM\CurrentControlSet\Services\UniwillService";
        ServiceInfo info = new ServiceInfo();
        info.ImagePath = Native.ReadString("HKLM", key, "ImagePath");
        info.Start = Native.ReadInt("HKLM", key, "Start", -1);
        info.Type = Native.ReadInt("HKLM", key, "Type", -1);
        info.ErrorControl = Native.ReadInt("HKLM", key, "ErrorControl", -1);
        info.Account = Native.ReadString("HKLM", key, "ObjectName");

        object failure = Native.ReadValue("HKLM", key, "FailureActions");
        byte[] bytes = failure as byte[];
        info.FailureActionsHex = bytes == null ? null : Native.ToHex(bytes);
        return info;
    }

    private static int VerifyFiles(Manifest m)
    {
        int drift = 0;
        Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (FileEntry entry in m.Files)
        {
            known[entry.Path] = entry.Sha256;

            if (!File.Exists(entry.Path))
            {
                string counterpart = ConsoleComponent.CounterpartPath(entry.Path);
                if (counterpart != null && File.Exists(counterpart))
                {
                    FileInfo other = new FileInfo(counterpart);
                    if (other.Length == entry.Size && string.Equals(Native.Sha256(counterpart),
                        entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        // 受管改名对：另一个名字在位且字节仍是原厂，说明用户翻了开关，不是偏差。
                        // 登记进 known，ReportExtraFiles 才不会把它当垃圾报。
                        known[counterpart] = entry.Sha256;
                        bool enabledInPlace = string.Equals(Path.GetFileName(counterpart),
                            ConsoleComponent.EnabledName, StringComparison.OrdinalIgnoreCase);
                        Console.WriteLine("console   : " + (enabledInPlace ? "enabled" : "blocked") + " (rename pair)");
                        continue;
                    }
                }
                Console.WriteLine("missing   : " + entry.Path);
                drift++;
                continue;
            }

            FileInfo fi = new FileInfo(entry.Path);
            if (fi.Length != entry.Size)
            {
                Console.WriteLine("size      : " + entry.Path + " expected " + entry.Size + " got " + fi.Length);
                drift++;
                continue;
            }

            string hash = Native.Sha256(entry.Path);
            if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("hash      : " + entry.Path);
                drift++;
            }
        }

        drift += ReportExtraFiles(Native.ServiceDirectory, known, "system32");
        drift += ReportExtraFiles(Native.PackageDirectory, known, "package");

        if (drift == 0)
        {
            Console.WriteLine("files     : match (" + m.Files.Count + ")");
        }
        return drift;
    }

    private static int ReportExtraFiles(string root, Dictionary<string, string> known, string label)
    {
        if (!Directory.Exists(root))
        {
            Console.WriteLine("missing   : directory " + root);
            return 1;
        }

        int drift = 0;
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            if (known.ContainsKey(file))
            {
                continue;
            }

            if (IsManagedBackup(file, known))
            {
                Console.WriteLine("backup    : [" + label + "] " + file + " (managed .bak)");
                continue;
            }

            Console.WriteLine("extra     : [" + label + "] " + file);
            drift++;
        }
        return drift;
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

    private static int VerifyStartup(Manifest m)
    {
        List<StartupEntry> current = new List<StartupEntry>();
        Collect("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", current);
        Collect("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", current);

        Dictionary<string, StartupEntry> map = new Dictionary<string, StartupEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (StartupEntry e in m.Startup)
        {
            map[e.Hive + "|" + e.Key + "|" + e.Name] = e;
        }

        int drift = 0;
        foreach (StartupEntry e in current)
        {
            string id = e.Hive + "|" + e.Key + "|" + e.Name;
            StartupEntry expected;
            if (!map.TryGetValue(id, out expected))
            {
                Console.WriteLine("startup + : " + id + " = " + e.Value);
                drift++;
                continue;
            }

            if (!string.Equals(expected.Value, e.Value, StringComparison.Ordinal))
            {
                Console.WriteLine("startup ~ : " + id);
                drift++;
            }
            map.Remove(id);
        }

        foreach (StartupEntry e in map.Values)
        {
            Console.WriteLine("startup - : " + e.Hive + "|" + e.Key + "|" + e.Name);
            drift++;
        }

        if (drift == 0)
        {
            Console.WriteLine("startup   : match (" + current.Count + ")");
        }
        return drift;
    }

    private static void Collect(string hive, string runKey, string approvedKey, List<StartupEntry> target)
    {
        string[] names = Native.EnumerateValueNames(hive, runKey);
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);

        foreach (string name in names)
        {
            if (!StartupScope.IsTrackedName(name)) continue;

            StartupEntry e = new StartupEntry();
            e.Hive = hive;
            e.Key = runKey;
            e.Name = name;
            e.Value = Native.ReadString(hive, runKey, name);

            object approved = Native.ReadValue(hive, approvedKey, name);
            byte[] bytes = approved as byte[];
            e.ApprovedHex = bytes == null ? null : Native.ToHex(bytes);
            target.Add(e);
        }
    }

    private static int VerifyDrivers(Manifest m, string baseDir)
    {
        if (m.Drivers == null || m.Drivers.Count == 0)
        {
            Console.WriteLine("drivers   : none recorded");
            return 0;
        }

        int drift = 0;
        string temp = Path.Combine(Path.GetTempPath(), "nucfix_drivercheck_" + Guid.NewGuid().ToString("N"));

        try
        {
            foreach (DriverExport d in m.Drivers)
            {
                string expectedDir = Path.Combine(baseDir, d.Directory);
                if (!Directory.Exists(expectedDir))
                {
                    Console.WriteLine("drivers - : missing backup " + d.Directory);
                    drift++;
                    continue;
                }

                string target = Path.Combine(temp, Path.GetFileName(d.Directory));
                Directory.CreateDirectory(target);

                ProcessResult r = Native.Run("pnputil.exe", "/export-driver " + d.PublishedInf + " \"" + target + "\"");
                if (r.ExitCode != 0)
                {
                    Console.WriteLine("drivers ! : export failed " + d.PublishedInf + " " + r.Combined);
                    drift++;
                    continue;
                }

                Dictionary<string, string> expected = MapDirectory(expectedDir);
                Dictionary<string, string> actual = MapDirectory(target);

                foreach (KeyValuePair<string, string> pair in expected)
                {
                    string actualHash;
                    if (!actual.TryGetValue(pair.Key, out actualHash))
                    {
                        Console.WriteLine("drivers - : " + d.PublishedInf + " missing " + pair.Key);
                        drift++;
                    }
                    else if (!string.Equals(actualHash, pair.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("drivers ~ : " + d.PublishedInf + " changed " + pair.Key);
                        drift++;
                    }
                }

                foreach (string name in actual.Keys)
                {
                    if (!expected.ContainsKey(name))
                    {
                        Console.WriteLine("drivers + : " + d.PublishedInf + " extra " + name);
                        drift++;
                    }
                }
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }

        if (drift == 0)
        {
            Console.WriteLine("drivers   : match (" + m.Drivers.Count + ")");
        }
        return drift;
    }

    private static Dictionary<string, string> MapDirectory(string dir)
    {
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        foreach (string file in files)
        {
            string rel = file.Substring(dir.Length).TrimStart('\\');
            map[rel] = Native.Sha256(file);
        }
        return map;
    }

    private static int Compare(string label, string expected, string actual)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return 0;
        }
        Console.WriteLine(label + " : expected [" + expected + "] got [" + actual + "]");
        return 1;
    }
}
