using System;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    // The renderer's Run value is created by the console UI, not by the installer, so there is
    // no original to restore: uninstall simply removes it.
    internal static class OsdStartup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "NUCFixOsd";

        public static bool Present
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return key != null && key.GetValue(Name) != null;
                }
            }
        }

        public static void Remove()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) return;
                key.DeleteValue(Name, false);
            }
            if (Present) throw new InvalidOperationException("NUCFixOsd Run value is still present");
        }
    }
}