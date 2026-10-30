using System;
using System.Globalization;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    internal sealed class NssTaskBackup
    {
        public bool PackageInstalled;
        public bool Found;
        public string FamilyName;
        public bool StatePresent;
        public int State;
        public bool Created;

        public NssTaskBackup()
        {
            FamilyName = "";
        }
    }

    // NSS declares a windows.startupTask named NucSoftwareStudioStartupTask. Its per-user
    // state lives under AppModel\SystemAppData; State 2/4 means the task is enabled.
    internal static class NssStartupTask
    {
        public const string TaskId = "NucSoftwareStudioStartupTask";
        private const string PackagePrefix = "AppUp.IntelNUCSoftwareStudio_";
        private const string SystemAppData =
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
        private const string Repository =
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        public static NssTaskBackup Detect()
        {
            NssTaskBackup backup = new NssTaskBackup();
            bool packageInstalled;
            string family = FindFamilyName(out packageInstalled);
            backup.PackageInstalled = packageInstalled;
            backup.FamilyName = family ?? "";

            if (string.IsNullOrEmpty(family)) return backup;

            using (RegistryKey task = Registry.CurrentUser.OpenSubKey(
                SystemAppData + "\\" + family + "\\" + TaskId, false))
            {
                if (task == null) return backup;
                backup.Found = true;
                object state = task.GetValue("State", null);
                if (state != null)
                {
                    backup.StatePresent = true;
                    backup.State = Convert.ToInt32(state, CultureInfo.InvariantCulture);
                }
            }
            return backup;
        }

        public static void Disable(NssTaskBackup backup, out bool changed)
        {
            changed = false;
            if (!backup.PackageInstalled) return;

            string family = backup.FamilyName;
            if (string.IsNullOrEmpty(family))
            {
                bool installed;
                family = FindFamilyName(out installed);
                backup.FamilyName = family ?? "";
            }
            if (string.IsNullOrEmpty(family))
                throw new InvalidOperationException("NSS package family name was not found");

            string taskPath = SystemAppData + "\\" + family + "\\" + TaskId;
            using (RegistryKey task = Registry.CurrentUser.OpenSubKey(taskPath, false))
            {
                if (task == null)
                {
                    using (RegistryKey created = Registry.CurrentUser.CreateSubKey(taskPath))
                    {
                        created.SetValue("State", 1, RegistryValueKind.DWord);
                    }
                    backup.Created = true;
                    changed = true;
                    return;
                }

                object stateValue = task.GetValue("State", null);
                if (stateValue == null)
                {
                    using (RegistryKey writable = Registry.CurrentUser.OpenSubKey(taskPath, true))
                    {
                        if (writable == null) throw new InvalidOperationException("NSS startup task key is not writable");
                        writable.SetValue("State", 1, RegistryValueKind.DWord);
                    }
                    changed = true;
                    return;
                }

                int state = Convert.ToInt32(stateValue, CultureInfo.InvariantCulture);
                backup.Found = true;
                backup.StatePresent = true;
                backup.State = state;

                if (state == 4)
                    throw new InvalidOperationException("NSS startup task is enabled by policy; disable it in Windows settings");
                if (state == 2)
                {
                    using (RegistryKey writable = Registry.CurrentUser.OpenSubKey(taskPath, true))
                    {
                        if (writable == null) throw new InvalidOperationException("NSS startup task key is not writable");
                        writable.SetValue("State", 1, RegistryValueKind.DWord);
                    }
                    changed = true;
                }

                using (RegistryKey check = Registry.CurrentUser.OpenSubKey(taskPath, false))
                {
                    object after = check == null ? null : check.GetValue("State", null);
                    int current;
                    if (after == null || !int.TryParse(Convert.ToString(after, CultureInfo.InvariantCulture),
                        out current) || !IsDisabledState(current))
                        throw new InvalidOperationException("NSS startup task did not become disabled");
                }
            }
        }

        public static void Restore(NssTaskBackup backup)
        {
            if (backup == null || !backup.PackageInstalled) return;

            string family = backup.FamilyName;
            if (string.IsNullOrEmpty(family)) return;
            string taskPath = SystemAppData + "\\" + family + "\\" + TaskId;

            if (backup.Found)
            {
                using (RegistryKey task = Registry.CurrentUser.OpenSubKey(taskPath, true))
                {
                    if (task == null) throw new InvalidOperationException("NSS startup task key is missing");
                    if (backup.StatePresent)
                        task.SetValue("State", backup.State, RegistryValueKind.DWord);
                    else
                        task.DeleteValue("State", false);
                }
                return;
            }

            if (backup.Created)
                Registry.CurrentUser.DeleteSubKeyTree(taskPath, false);
        }

        public static bool Matches(NssTaskBackup backup)
        {
            if (backup == null || !backup.PackageInstalled) return true;
            if (string.IsNullOrEmpty(backup.FamilyName)) return false;
            string taskPath = SystemAppData + "\\" + backup.FamilyName + "\\" + TaskId;

            using (RegistryKey task = Registry.CurrentUser.OpenSubKey(taskPath, false))
            {
                if (!backup.Found) return task == null;
                if (task == null) return false;
                object value = task.GetValue("State", null);
                if (!backup.StatePresent) return value == null;
                if (value == null) return false;
                int state = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return state == backup.State;
            }
        }

        public static bool IsDisabled()
        {
            NssTaskBackup current = Detect();
            if (!current.PackageInstalled) return true;
            if (!current.Found || !current.StatePresent) return false;
            return IsDisabledState(current.State);
        }

        public static bool IsDisabledState(int state)
        {
            return state == 0 || state == 1 || state == 3;
        }

        public static bool IsEnabledState(int state)
        {
            return state == 2 || state == 4;
        }

        public static string StateText(int state, bool present)
        {
            if (!present) return "unknown";
            if (state == 0) return "disabled";
            if (state == 1) return "disabled-by-user";
            if (state == 2) return "enabled";
            if (state == 3) return "disabled-by-policy";
            if (state == 4) return "enabled-by-policy";
            return "state-" + state.ToString(CultureInfo.InvariantCulture);
        }

        public static string ParseFamilyName(string fullPackageName)
        {
            if (string.IsNullOrEmpty(fullPackageName)) return null;
            int first = fullPackageName.IndexOf('_');
            int last = fullPackageName.LastIndexOf('_');
            if (first <= 0 || last <= first) return null;
            string name = fullPackageName.Substring(0, first);
            string publisher = fullPackageName.Substring(last + 1);
            if (publisher.Length == 0) return null;
            return name + "_" + publisher;
        }

        private static string FindFamilyName(out bool packageInstalled)
        {
            packageInstalled = false;
            using (RegistryKey data = Registry.CurrentUser.OpenSubKey(SystemAppData, false))
            {
                if (data != null)
                {
                    string[] names = data.GetSubKeyNames();
                    foreach (string name in names)
                    {
                        if (!name.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        packageInstalled = true;
                        if (FamilyHasTask(data, name)) return name;
                    }
                    foreach (string name in names)
                    {
                        if (name.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)) return name;
                    }
                }
            }

            using (RegistryKey repo = Registry.CurrentUser.OpenSubKey(Repository, false))
            {
                if (repo != null)
                {
                    string[] names = repo.GetSubKeyNames();
                    foreach (string name in names)
                    {
                        if (!name.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        packageInstalled = true;
                        string family = ParseFamilyName(name);
                        if (!string.IsNullOrEmpty(family)) return family;
                    }
                }
            }
            return null;
        }

        private static bool FamilyHasTask(RegistryKey data, string family)
        {
            using (RegistryKey task = data.OpenSubKey(family + "\\" + TaskId, false))
            {
                return task != null;
            }
        }
    }
}
