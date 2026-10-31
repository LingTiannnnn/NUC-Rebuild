using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using IntelSDK;

namespace NUCFix.Core
{
    // The vendor service persists the whole-keyboard power switch in its own registry key
    // (UWLedKeyboard.SetPower). The WCF contract has no getter for that switch, so this is the
    // only readback source; a missing value stays unknown and is never treated as "on".
    internal static class KeyboardLighting
    {
        private const string RegistryPath = @"SOFTWARE\Uniwill\RGBKeyboard";
        private const string PowerValue = "Power";

        public static bool TryReadEnabled(out bool enabled)
        {
            enabled = false;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return false;
                    object value = key.GetValue(PowerValue);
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

        public static string FormatColor(RGB color)
        {
            return color.R.ToString("X2", CultureInfo.InvariantCulture)
                + color.G.ToString("X2", CultureInfo.InvariantCulture)
                + color.B.ToString("X2", CultureInfo.InvariantCulture);
        }

        // The vendor service scales the green component of warm colors (R>230, B<20) by
        // 0.7 while applying a profile. Its profile then contains the scaled color, so a
        // second apply would dim it again. The canonical color keeps already-reachable
        // warm colors and projects only out-of-gamut ones into the 0..178 range.
        public static RGB ProjectColor(RGB color)
        {
            if (color.R > 230 && color.B < 20)
            {
                int scaled = (int)Math.Floor(color.G * 0.7);
                color.G = (byte)(scaled < 0 ? 0 : scaled > 255 ? 255 : scaled);
            }
            return color;
        }

        public static RGB CanonicalColor(RGB color)
        {
            if (color.R > 230 && color.B < 20 && color.G > 178)
                return ProjectColor(color);
            return color;
        }

        // Inverse of the vendor's scale for one warm-color application: sending this value
        // makes the vendor store the canonical color instead of dimming it again.
        public static RGB PrepareColor(RGB canonical)
        {
            if (canonical.R > 230 && canonical.B < 20 && canonical.G > 0)
            {
                int pre = (int)Math.Ceiling(canonical.G / 0.7);
                canonical.G = (byte)(pre > 255 ? 255 : pre);
            }
            return canonical;
        }

        // Canonical form is six upper-case hex digits without a leading '#'; both forms are
        // accepted from the pipe so the UI and command line can stay readable.
        public static bool TryParseColor(string text, out RGB color)
        {
            color = new RGB();
            if (string.IsNullOrEmpty(text)) return false;
            if (text[0] == '#') text = text.Substring(1);
            if (text.Length != 6) return false;

            int value;
            if (!int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value)) return false;
            color.R = (byte)((value >> 16) & 0xFF);
            color.G = (byte)((value >> 8) & 0xFF);
            color.B = (byte)(value & 0xFF);
            return true;
        }
    }

    internal static class PowerState
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        // Same source and same semantics as the NSS PowerUtil and the vendor service:
        // only ACLineStatus==1 (Online) is AC; 255 is unknown, everything else is DC.
        public static bool TryIsPluggedIn(out bool pluggedIn)
        {
            pluggedIn = false;
            try
            {
                SystemPowerStatus status;
                if (!GetSystemPowerStatus(out status)) return false;
                if (status.ACLineStatus == 255) return false;
                pluggedIn = status.ACLineStatus == 1;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
