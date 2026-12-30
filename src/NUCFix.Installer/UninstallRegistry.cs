using System;
using System.IO;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    internal static class UninstallRegistry
    {
        public const string SubKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NUCFix";

        public static string BuildUninstallCommand(string installDir, bool hasGuiUninstaller)
        {
            string normalized = Path.GetFullPath(installDir).TrimEnd('\\');
            if (hasGuiUninstaller)
                return "\"" + Path.Combine(normalized, "NUCFix.Uninstall.exe") + "\" --uninstall";
            return "\"" + Path.Combine(normalized, "NUCFix.Installer.exe") + "\" uninstall";
        }

        public static string BuildQuietUninstallCommand(string installDir)
        {
            string normalized = Path.GetFullPath(installDir).TrimEnd('\\');
            return "\"" + Path.Combine(normalized, "NUCFix.Installer.exe") + "\" uninstall";
        }

        public static void Write(string installDir, string version, bool hasGuiUninstaller, int estimatedSizeKb)
        {
            string normalized = Path.GetFullPath(installDir).TrimEnd('\\');
            using (RegistryKey key = Registry.LocalMachine.CreateSubKey(SubKeyPath))
            {
                if (key == null)
                    throw new InvalidOperationException("cannot create ARP uninstall registry key: " + SubKeyPath);

                key.SetValue("DisplayName", ProductVersion.DisplayName, RegistryValueKind.String);
                key.SetValue("DisplayVersion",
                    string.IsNullOrEmpty(version) ? ProductVersion.Current : version, RegistryValueKind.String);
                key.SetValue("Publisher", ProductVersion.Publisher, RegistryValueKind.String);
                key.SetValue("InstallLocation", normalized, RegistryValueKind.String);
                key.SetValue("DisplayIcon", Path.Combine(normalized, "NUCFix.Ui.exe") + ",0", RegistryValueKind.String);
                key.SetValue("UninstallString", BuildUninstallCommand(normalized, hasGuiUninstaller), RegistryValueKind.String);
                key.SetValue("QuietUninstallString", BuildQuietUninstallCommand(normalized), RegistryValueKind.String);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", Math.Max(1, estimatedSizeKb), RegistryValueKind.DWord);
            }
        }

        public static void Delete()
        {
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(SubKeyPath, false);
            }
            catch (Exception ex)
            {
                InstallerLog.Write("arp registry delete: " + ex.Message);
            }
        }

        public static bool Exists()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(SubKeyPath, false))
            {
                return key != null;
            }
        }

        public static bool MatchesInstallDir(string installDir)
        {
            if (string.IsNullOrEmpty(installDir)) return false;
            string expected = Path.GetFullPath(installDir).TrimEnd('\\');
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(SubKeyPath, false))
            {
                if (key == null) return false;
                string location = Convert.ToString(key.GetValue("InstallLocation", null));
                string uninstall = Convert.ToString(key.GetValue("UninstallString", null));
                if (string.IsNullOrEmpty(location) || string.IsNullOrEmpty(uninstall)) return false;
                string actual = Path.GetFullPath(location).TrimEnd('\\');
                return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
