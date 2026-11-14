using System;
using System.Globalization;
using Microsoft.Win32;

namespace NUCFix.Core
{
    // EnableOnScreenDisplay has no WCF getter. The vendor persists the flag in its own registry
    // key (UWOSD.Enable), so this is the only readback source; a missing value stays unknown and
    // is never treated as "on". Same shape as KeyboardLighting.TryReadEnabled.
    internal static class OsdState
    {
        private const string RegistryPath = @"SOFTWARE\Uniwill\OSD";
        private const string EnableValue = "Enable";

        public static bool TryReadEnabled(out bool enabled)
        {
            enabled = false;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return false;
                    object value = key.GetValue(EnableValue);
                    if (value == null) return false;
                    enabled = Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}