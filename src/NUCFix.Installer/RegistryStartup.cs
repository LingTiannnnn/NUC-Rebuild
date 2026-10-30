using System;
using System.Globalization;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    internal sealed class StartupBackup
    {
        public bool RunPresent;
        public string RunValue;
        public int RunKind;
        public bool ApprovedPresent;
        public string ApprovedHex;

        public StartupBackup()
        {
            RunValue = "";
            RunKind = (int)RegistryValueKind.String;
            ApprovedHex = "";
        }
    }

    internal static class RegistryStartup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Name = "NssStartupGuard";

        public static StartupBackup Capture()
        {
            StartupBackup backup = new StartupBackup();

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
            {
                if (key != null)
                {
                    object value = key.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (value != null)
                    {
                        backup.RunPresent = true;
                        backup.RunValue = Convert.ToString(value, CultureInfo.InvariantCulture);
                        backup.RunKind = (int)key.GetValueKind(Name);
                    }
                }
            }

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKey, false))
            {
                if (key != null)
                {
                    object value = key.GetValue(Name, null);
                    byte[] bytes = value as byte[];
                    if (bytes != null)
                    {
                        backup.ApprovedPresent = true;
                        backup.ApprovedHex = ToHex(bytes);
                    }
                    else if (value != null)
                    {
                        throw new InvalidOperationException("NssStartupGuard StartupApproved value is not binary");
                    }
                }
            }

            return backup;
        }

        public static void Disable(StartupBackup backup)
        {
            if (backup == null || !backup.RunPresent) return;

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) throw new InvalidOperationException("HKCU Run key is missing");
                key.DeleteValue(Name, false);
                if (key.GetValue(Name, null) != null)
                    throw new InvalidOperationException("NssStartupGuard Run value is still present");
            }
        }

        public static void Restore(StartupBackup backup)
        {
            if (backup == null) return;

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (backup.RunPresent)
                {
                    if (key == null) keyCreateFail();
                    key.SetValue(Name, backup.RunValue, (RegistryValueKind)backup.RunKind);
                }
                else if (key != null)
                {
                    key.DeleteValue(Name, false);
                }
            }

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
            {
                if (backup.ApprovedPresent)
                {
                    if (key == null) approvedCreateFail();
                    key.SetValue(Name, FromHex(backup.ApprovedHex), RegistryValueKind.Binary);
                }
                else if (key != null)
                {
                    key.DeleteValue(Name, false);
                }
            }
        }

        public static bool Matches(StartupBackup expected)
        {
            if (expected == null) return false;
            StartupBackup current = Capture();
            if (current.RunPresent != expected.RunPresent) return false;
            if (current.ApprovedPresent != expected.ApprovedPresent) return false;
            if (expected.RunPresent
                && (current.RunValue != expected.RunValue || current.RunKind != expected.RunKind))
                return false;
            if (expected.ApprovedPresent
                && !string.Equals(current.ApprovedHex, expected.ApprovedHex, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        public static string ToHex(byte[] bytes)
        {
            if (bytes == null) return "";
            return BitConverter.ToString(bytes).Replace("-", "");
        }

        public static byte[] FromHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return new byte[0];
            if ((hex.Length & 1) != 0) throw new InvalidOperationException("odd hex length");
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }

        private static void keyCreateFail()
        {
            throw new InvalidOperationException("HKCU Run key is missing");
        }

        private static void approvedCreateFail()
        {
            throw new InvalidOperationException("HKCU StartupApproved Run key is missing");
        }
    }
}
