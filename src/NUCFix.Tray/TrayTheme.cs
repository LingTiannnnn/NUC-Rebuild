using System;
using Microsoft.Win32;

namespace NUCFix.Tray
{
    internal static class TrayTheme
    {
        private const string PersonalizeKey =
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string TaskbarLightValue = "SystemUsesLightTheme";

        public static bool SystemUsesLight()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, false))
                {
                    if (key == null) return true;
                    object value = key.GetValue(TaskbarLightValue);
                    if (!(value is int)) return true;
                    return (int)value != 0;
                }
            }
            catch
            {
                return true;
            }
        }

        public static string ResourceName(bool systemUsesLight)
        {
            // The tile is the inverse of the taskbar so the mark itself stands out.
            return systemUsesLight ? "NUCFix.Tray.logo-black" : "NUCFix.Tray.logo-white";
        }
    }
}
