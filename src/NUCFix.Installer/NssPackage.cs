using System;
using System.IO;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    internal sealed class NssPackageInfo
    {
        public bool Installed;
        public string PackageName;
        public string FullName;
        public string Version;
        public string Publisher;
        public string Root;
        public bool Healthy;
        public string HealthNote;

        public NssPackageInfo()
        {
            PackageName = NssPackage.Name;
            FullName = "";
            Version = "";
            Publisher = "";
            Root = "";
            HealthNote = "";
        }
    }

    // NSS 主程序是 WindowsApps MSIX 包，包内二进制不进备份；这里只探测身份与完整性。
    internal static class NssPackage
    {
        public const string Name = "AppUp.IntelNUCSoftwareStudio";
        public const string EntryPoint = @"NucSoftwareStudio\NucSoftwareStudio.exe ""tray""";
        private const string Prefix = "AppUp.IntelNUCSoftwareStudio_";
        private const string Repository =
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        public static NssPackageInfo Detect()
        {
            NssPackageInfo info = new NssPackageInfo();
            string full = null;

            using (RegistryKey repo = Registry.CurrentUser.OpenSubKey(Repository, false))
            {
                if (repo != null)
                {
                    string[] names = repo.GetSubKeyNames();
                    Array.Sort(names, StringComparer.OrdinalIgnoreCase);
                    foreach (string name in names)
                    {
                        if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        full = name;
                        break;
                    }
                }
            }

            if (full == null)
            {
                info.Installed = false;
                info.Healthy = false;
                info.HealthNote = "package not installed";
                return info;
            }

            info.Installed = true;
            info.FullName = full;
            string[] parts = full.Split('_');
            if (parts.Length >= 2) info.Version = parts[1];
            info.Publisher = parts[parts.Length - 1];

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Repository + "\\" + full, false))
            {
                if (key != null) info.Root = Convert.ToString(key.GetValue("PackageRootFolder", ""));
            }

            string entry = Path.Combine(info.Root, "NucSoftwareStudio", "NucSoftwareStudio.exe");
            bool rootOk = !string.IsNullOrEmpty(info.Root) && Directory.Exists(info.Root);
            bool entryOk = rootOk && File.Exists(entry);
            info.Healthy = rootOk && entryOk;
            if (!info.Healthy)
            {
                info.HealthNote = rootOk
                    ? "package entry is missing: " + entry
                    : "package root is missing: " + info.Root;
            }
            return info;
        }

        public static string Describe(NssPackageInfo info)
        {
            if (info == null || !info.Installed)
            {
                return "nssPackage=missing; the NSS program itself is not covered by the backup "
                    + "and cannot be restored from it; reinstall the package to recover it; ";
            }
            if (!info.Healthy)
            {
                return "nssPackage=" + info.PackageName + " " + info.Version + " (" + info.HealthNote + "); ";
            }
            return "nssPackage=" + info.PackageName + " " + info.Version + "; ";
        }

        public static string BoundaryLine(NssPackageInfo info)
        {
            if (info == null || !info.Installed)
            {
                return "nss       : " + Name
                    + " is not installed; the NSS program is not covered by the backup and must be reinstalled";
            }
            return "nss       : " + info.PackageName + " " + info.Version
                + " is not backed up (WindowsApps package); this restore does not recover the NSS program itself";
        }
    }
}
