using System;
using System.Globalization;
using Microsoft.Win32;

namespace NUCFix.Core
{
    internal sealed class DisplayColorValues
    {
        public int BrightnessAc;
        public int BrightnessDc;
        public int Contrast;
        public int ColorTemp;
        public int Red;
        public int Green;
        public int Blue;
    }

    // EnableDisplayModeManagement has no WCF getter and the saved-mode table lives in the
    // service process, so the vendor's registry is the independent readback. Value names are
    // the vendor's own: Temperature, not ColorTemp. Missing keys stay unknown.
    internal static class DisplayColorState
    {
        private const string RegistryPath = @"SOFTWARE\Uniwill\Display\DisplayColor";
        private const string ManagementValue = "ModeEnable";

        public static bool TryReadManagement(out bool enabled)
        {
            enabled = false;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return false;
                    object value = key.GetValue(ManagementValue);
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

        public static bool TryReadMode(int index, out DisplayColorValues values)
        {
            values = null;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(RegistryPath + @"\Color" + index.ToString(CultureInfo.InvariantCulture), false))
                {
                    if (key == null) return false;
                    DisplayColorValues read = new DisplayColorValues();
                    if (!TryInt(key, "BrightnessAC", out read.BrightnessAc)) return false;
                    if (!TryInt(key, "BrightnessDC", out read.BrightnessDc)) return false;
                    if (!TryInt(key, "Contrast", out read.Contrast)) return false;
                    if (!TryInt(key, "Temperature", out read.ColorTemp)) return false;
                    if (!TryInt(key, "Red", out read.Red)) return false;
                    if (!TryInt(key, "Green", out read.Green)) return false;
                    if (!TryInt(key, "Blue", out read.Blue)) return false;
                    values = read;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryInt(RegistryKey key, string name, out int value)
        {
            value = 0;
            object raw = key.GetValue(name);
            if (raw == null) return false;
            try
            {
                value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}