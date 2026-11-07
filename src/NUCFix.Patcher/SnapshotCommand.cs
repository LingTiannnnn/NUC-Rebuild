using System;
using System.Collections.Generic;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal static class SnapshotCommand
{
    private const string ServiceName = "UniwillService";
    private const string ServiceRegKey = @"SYSTEM\CurrentControlSet\Services\UniwillService";
    private const string SoftwareRegKey = @"SOFTWARE\Uniwill";
    private const string HkcuRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string HklmRunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string HkcuApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string HklmApprovedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppModelRepository =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private const string NssPackagePrefix = "AppUp.IntelNUCSoftwareStudio_";

    private static readonly string[] TrackedDrivers = { "uniwillservice.inf", "uwacpidriver.inf" };

    public static int Run(string outDir, string toolVersion)
    {
        string manifestPath = Path.Combine(outDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            Console.WriteLine("refused   : baseline already exists at " + Path.GetFullPath(manifestPath)
                + "; use --out <new dir>");
            return 2;
        }

        Directory.CreateDirectory(outDir);

        Manifest m = new Manifest();
        m.ToolVersion = toolVersion;
        m.CapturedAt = DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");

        Console.WriteLine("snapshot -> " + Path.GetFullPath(outDir));

        m.Machine = ReadMachine();
        m.Service = ReadService(m);

        CollectFiles(Path.Combine(outDir, "files"), m);
        CollectRegistry(Path.Combine(outDir, "registry"), m);
        CollectDrivers(Path.Combine(outDir, "drivers"), m);
        CollectStartup(m);
        CollectNss(m);

        WriteJson(manifestPath, m);

        Console.WriteLine();
        Console.WriteLine("files     : " + m.Files.Count);
        Console.WriteLine("hardlinks : " + m.Hardlinks.Count);
        Console.WriteLine("registry  : " + m.Registry.Count);
        Console.WriteLine("drivers   : " + m.Drivers.Count);
        Console.WriteLine("startup   : " + m.Startup.Count);
        Console.WriteLine("nss       : " + DescribeNss(m.Nss));
        Console.WriteLine("manifest  : " + Path.GetFullPath(manifestPath));

        if (m.Complete)
        {
            Console.WriteLine("result    : complete");
            return 0;
        }

        Console.WriteLine("result    : incomplete");
        foreach (string reason in m.IncompleteReasons)
        {
            Console.WriteLine("  - " + reason);
        }
        return 3;
    }

    public static void WriteJson(string path, Manifest m)
    {
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        serializer.MaxJsonLength = int.MaxValue;
        string json = serializer.Serialize(m);

        // A torn manifest jams rollback: verify cannot read it, so the state file survives and
        // preflight then refuses every install. Run refuses an existing manifest, so a durable
        // temp plus a same-directory rename is enough to land it whole.
        string temp = path + ".tmp";
        using (FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(json);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        File.Move(temp, path);
    }

    private static MachineInfo ReadMachine()
    {
        MachineInfo info = new MachineInfo();
        info.Host = Environment.MachineName;
        info.Os = Native.ReadString("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
        info.Version = Environment.OSVersion.Version.ToString();
        info.Arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
        return info;
    }

    private static ServiceInfo ReadService(Manifest m)
    {
        ServiceInfo info = new ServiceInfo();
        info.Name = ServiceName;
        info.DisplayName = Native.ReadString("HKLM", ServiceRegKey, "DisplayName");
        info.ImagePath = Native.ReadString("HKLM", ServiceRegKey, "ImagePath");
        info.Start = Native.ReadInt("HKLM", ServiceRegKey, "Start", -1);
        info.Type = Native.ReadInt("HKLM", ServiceRegKey, "Type", -1);
        info.ErrorControl = Native.ReadInt("HKLM", ServiceRegKey, "ErrorControl", -1);
        info.Account = Native.ReadString("HKLM", ServiceRegKey, "ObjectName");
        info.Description = Native.ReadString("HKLM", ServiceRegKey, "Description");
        info.Owners = Native.ReadString("HKLM", ServiceRegKey, "Owners");
        info.FailureActionsOnNonCrashFailures = Native.ReadInt("HKLM", ServiceRegKey, "FailureActionsOnNonCrashFailures", 0);
        info.DelayedAutoStart = Native.ReadInt("HKLM", ServiceRegKey, "DelayedAutoStart", 0);

        object failure = Native.ReadValue("HKLM", ServiceRegKey, "FailureActions");
        byte[] bytes = failure as byte[];
        info.FailureActionsHex = bytes == null ? null : Native.ToHex(bytes);

        if (info.ImagePath == null && info.Type < 0)
        {
            m.Complete = false;
            m.IncompleteReasons.Add("service registry key not readable: HKLM\\" + ServiceRegKey);
        }

        try
        {
            using (ServiceController sc = new ServiceController(ServiceName))
            {
                info.State = sc.Status.ToString();
            }
        }
        catch (Exception ex)
        {
            info.State = "unknown: " + ex.GetType().Name;
        }

        return info;
    }

    private static void CollectFiles(string backupRoot, Manifest m)
    {
        Directory.CreateDirectory(backupRoot);

        string[][] roots = new string[][]
        {
            new string[] { "system32", Native.ServiceDirectory },
            new string[] { "package", Native.PackageDirectory }
        };

        foreach (string[] root in roots)
        {
            string label = root[0];
            string dir = root[1];
            if (!Directory.Exists(dir))
            {
                m.Complete = false;
                m.IncompleteReasons.Add("directory missing: " + dir);
                continue;
            }

            string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                string rel = file.Substring(dir.Length).TrimStart('\\');
                string backupRel = Path.Combine(label, rel);
                string backupPath = Path.Combine(backupRoot, backupRel);

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath));
                    File.Copy(file, backupPath, true);

                    FileEntry entry = new FileEntry();
                    entry.Path = file;
                    entry.Size = new FileInfo(backupPath).Length;
                    entry.Sha256 = Native.Sha256(backupPath);
                    entry.Backup = Path.Combine("files", backupRel);
                    m.Files.Add(entry);

                    string sourceHash = Native.Sha256(file);
                    if (!string.Equals(sourceHash, entry.Sha256, StringComparison.Ordinal))
                    {
                        m.Complete = false;
                        m.IncompleteReasons.Add("hash mismatch after copy: " + file);
                    }
                }
                catch (Exception ex)
                {
                    m.Complete = false;
                    m.IncompleteReasons.Add("copy failed " + file + ": " + ex.GetType().Name + " " + ex.Message);
                }

                HardlinkEntry link = ReadHardlinks(file);
                if (link != null)
                {
                    m.Hardlinks.Add(link);
                }
            }
        }
    }

    private static HardlinkEntry ReadHardlinks(string path)
    {
        try
        {
            ProcessResult r = Native.Run("fsutil.exe", "hardlink list \"" + path + "\"");
            if (r.ExitCode != 0)
            {
                return null;
            }

            List<string> targets = new List<string>();
            foreach (string line in r.Output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = line.Trim();
                if (t.Length > 0 && t.StartsWith("\\"))
                {
                    targets.Add(t);
                }
            }

            if (targets.Count < 2)
            {
                return null;
            }

            HardlinkEntry entry = new HardlinkEntry();
            entry.Path = path;
            entry.Targets = targets;
            return entry;
        }
        catch
        {
            return null;
        }
    }

    private static void CollectRegistry(string dir, Manifest m)
    {
        Directory.CreateDirectory(dir);

        string[][] keys = new string[][]
        {
            new string[] { @"HKLM\SYSTEM\CurrentControlSet\Services\UniwillService", "hklm_service_uniwillservice.reg" },
            new string[] { @"HKLM\SOFTWARE\Uniwill", "hklm_software_uniwill.reg" },
            new string[] { @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "hkcu_run.reg", "startup" },
            new string[] { @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "hklm_run.reg", "startup" },
            new string[] { @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "hkcu_startupapproved_run.reg", "startup" },
            new string[] { @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "hklm_startupapproved_run.reg", "startup" }
        };

        foreach (string[] item in keys)
        {
            string key = item[0];
            string file = Path.Combine(dir, item[1]);
            ProcessResult r = Native.Run("reg.exe", "export \"" + key + "\" \"" + file + "\" /y");
            if (r.ExitCode == 0 && item.Length > 2 && item[2] == "startup") FilterStartupReg(file);

            RegistryExport entry = new RegistryExport();
            entry.Key = key;
            entry.File = Path.Combine("registry", item[1]);
            entry.Result = r.ExitCode == 0 ? "ok" : "failed(" + r.ExitCode + "): " + r.Combined;
            m.Registry.Add(entry);

            if (r.ExitCode != 0)
            {
                m.Complete = false;
                m.IncompleteReasons.Add("reg export failed: " + key + " -> " + r.Combined);
            }
        }
    }

    /// 只保留表头、键名行与本项目跟踪的自启值，让 reg import 不会写回第三方自启项。
    private static void FilterStartupReg(string file)
    {
        byte[] raw = File.ReadAllBytes(file);
        bool utf16 = raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE;
        string text;
        if (utf16) text = Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        else if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) text = Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        else text = Encoding.UTF8.GetString(raw);

        string[] lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        List<string> kept = new List<string>();
        bool keepValue = false;
        bool inValue = false;

        foreach (string line in lines)
        {
            if (inValue)
            {
                if (keepValue) kept.Add(line);
                inValue = line.EndsWith("\\");
                continue;
            }

            int sep = line.StartsWith("\"", StringComparison.Ordinal) ? line.IndexOf("\"=", StringComparison.Ordinal) : -1;
            if (sep > 0)
            {
                keepValue = StartupScope.IsTrackedName(line.Substring(1, sep - 1));
                inValue = line.EndsWith("\\");
                if (keepValue) kept.Add(line);
                continue;
            }

            kept.Add(line);
        }

        string result = string.Join("\r\n", kept.ToArray());
        byte[] bom = utf16 ? new byte[] { 0xFF, 0xFE } : new byte[] { 0xEF, 0xBB, 0xBF };
        byte[] body = utf16 ? Encoding.Unicode.GetBytes(result) : Encoding.UTF8.GetBytes(result);
        byte[] output = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, output, 0, bom.Length);
        Buffer.BlockCopy(body, 0, output, bom.Length, body.Length);
        File.WriteAllBytes(file, output);
    }

    private static void CollectDrivers(string dir, Manifest m)
    {
        Directory.CreateDirectory(dir);

        ProcessResult list = Native.Run("pnputil.exe", "/enum-drivers");
        if (list.ExitCode != 0)
        {
            m.Complete = false;
            m.IncompleteReasons.Add("pnputil /enum-drivers failed: " + list.Combined);
            return;
        }

        List<string[]> packages = ParseDriverList(list.Output);
        foreach (string[] pkg in packages)
        {
            string published = pkg[0];
            string original = pkg[1];

            bool tracked = false;
            foreach (string name in TrackedDrivers)
            {
                if (string.Equals(original, name, StringComparison.OrdinalIgnoreCase))
                {
                    tracked = true;
                    break;
                }
            }
            if (!tracked)
            {
                continue;
            }

            string folderName = Path.GetFileNameWithoutExtension(original) + "_" + Path.GetFileNameWithoutExtension(published);
            string target = Path.Combine(dir, folderName);
            Directory.CreateDirectory(target);

            ProcessResult export = Native.Run("pnputil.exe", "/export-driver " + published + " \"" + target + "\"");

            DriverExport entry = new DriverExport();
            entry.OriginalInf = original;
            entry.PublishedInf = published;
            entry.Directory = Path.Combine("drivers", folderName);
            entry.Result = export.ExitCode == 0 ? "ok" : "failed(" + export.ExitCode + "): " + export.Combined;
            m.Drivers.Add(entry);

            if (export.ExitCode != 0)
            {
                m.Complete = false;
                m.IncompleteReasons.Add("driver export failed: " + published + " -> " + export.Combined);
            }
        }

        if (m.Drivers.Count == 0)
        {
            m.Complete = false;
            m.IncompleteReasons.Add("no tracked driver package found in pnputil output");
        }
    }

    private static List<string[]> ParseDriverList(string output)
    {
        List<string[]> result = new List<string[]>();
        string published = null;
        string original = null;

        foreach (string raw in output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            string[] parts = line.Split(new char[] { ':' }, 2);
            if (parts.Length != 2)
            {
                continue;
            }

            string label = parts[0].Trim();
            string value = parts[1].Trim();

            if (label == "发布名称" || label.Equals("Published Name", StringComparison.OrdinalIgnoreCase))
            {
                if (published != null && original != null)
                {
                    result.Add(new string[] { published, original });
                }
                published = value;
                original = null;
            }
            else if (label == "原始名称" || label.Equals("Original Name", StringComparison.OrdinalIgnoreCase))
            {
                original = value;
            }
        }

        if (published != null && original != null)
        {
            result.Add(new string[] { published, original });
        }

        return result;
    }

    private static void CollectStartup(Manifest m)
    {
        AddRunValues("HKCU", HkcuRunKey, HkcuApprovedKey, m);
        AddRunValues("HKLM", HklmRunKey, HklmApprovedKey, m);
    }

    private static void CollectNss(Manifest m)
    {
        NssInfo info = new NssInfo();
        info.PackageName = "AppUp.IntelNUCSoftwareStudio";
        info.EntryPoint = @"NucSoftwareStudio\NucSoftwareStudio.exe ""tray""";
        info.BinaryBackedUp = false;
        info.BackupScope = "WindowsApps MSIX package: binaries stay inside the package and are never copied; the installed package is the only recovery source";

        string[] names = Native.EnumerateSubKeyNames("HKCU", AppModelRepository);
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        string full = null;
        foreach (string name in names)
        {
            if (name.StartsWith(NssPackagePrefix, StringComparison.OrdinalIgnoreCase))
            {
                full = name;
                break;
            }
        }

        if (full == null)
        {
            info.Installed = false;
            info.Healthy = false;
            info.HealthNote = "package not installed";
            m.Nss = info;
            return;
        }

        info.Installed = true;
        info.PackageFullName = full;
        string[] parts = full.Split('_');
        if (parts.Length >= 2) info.Version = parts[1];
        info.Publisher = parts[parts.Length - 1];
        info.PackageRoot = Native.ReadString("HKCU", AppModelRepository + "\\" + full, "PackageRootFolder");
        if (info.PackageRoot == null) info.PackageRoot = "";

        string entry = Path.Combine(info.PackageRoot, "NucSoftwareStudio", "NucSoftwareStudio.exe");
        bool rootOk = info.PackageRoot.Length > 0 && Directory.Exists(info.PackageRoot);
        bool entryOk = rootOk && File.Exists(entry);
        info.Healthy = rootOk && entryOk;
        if (!info.Healthy)
        {
            info.HealthNote = rootOk ? "package entry is missing: " + entry : "package root is missing: " + info.PackageRoot;
        }
        m.Nss = info;
    }

    private static string DescribeNss(NssInfo nss)
    {
        if (nss == null)
        {
            return "not recorded";
        }
        if (!nss.Installed)
        {
            return "package not installed (binary is never backed up)";
        }
        return nss.PackageName + " " + nss.Version + (nss.Healthy ? " (installed)" : " (unhealthy)")
            + "; binary not backed up";
    }

    private static void AddRunValues(string hive, string runKey, string approvedKey, Manifest m)
    {
        string[] names = Native.EnumerateValueNames(hive, runKey);
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);

        foreach (string name in names)
        {
            if (!StartupScope.IsTrackedName(name)) continue;

            StartupEntry entry = new StartupEntry();
            entry.Hive = hive;
            entry.Key = runKey;
            entry.Name = name;
            entry.Value = Native.ReadString(hive, runKey, name);

            object approved = Native.ReadValue(hive, approvedKey, name);
            byte[] approvedBytes = approved as byte[];
            entry.ApprovedHex = approvedBytes == null ? null : Native.ToHex(approvedBytes);

            m.Startup.Add(entry);
        }
    }
}
