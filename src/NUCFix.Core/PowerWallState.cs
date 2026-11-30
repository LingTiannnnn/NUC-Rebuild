using System;
using System.Globalization;
using Microsoft.Win32;

namespace NUCFix.Core
{
    internal sealed class PowerWallValue
    {
        public string Mode;
        public int Pl1;
        public int Pl2;
    }

    // The vendor exposes no WCF parameter surface for PL1/PL2. The patched service reads this
    // blob every time it writes the shared EC pair, so the registry is the value channel and
    // the only readback source: an observed value confirms the commit, not the EC register.
    // Bounds are anchored to the extremes the vendor itself writes - Whisper Quieter's PL1 of
    // 15 and benchmark Mode 4's 100/110 - because the EC does not clamp.
    internal static class PowerWallState
    {
        private const string RegistryPath = @"SOFTWARE\NUCFix\PowerWall";
        private const string WallsValue = "Walls";

        public static readonly string[] ModeNames = { "Performance", "Balanced", "BatterySaver", "Benchmark" };
        public static readonly int[] DefaultPl1 = { 65, 45, 30, 100 };
        public static readonly int[] DefaultPl2 = { 90, 65, 60, 110 };

        public const int MinPl1 = 15;
        public const int MaxPl1 = 100;
        public const int MinPl2 = 15;
        public const int MaxPl2 = 110;

        public static bool IsModeName(string name)
        {
            return ModeIndex(name) >= 0;
        }

        public static int ModeIndex(string name)
        {
            for (int i = 0; i < ModeNames.Length; i++)
                if (string.Equals(ModeNames[i], name, StringComparison.Ordinal)) return i;
            return -1;
        }

        public static bool InRange(int pl1, int pl2)
        {
            return pl1 >= MinPl1 && pl1 <= MaxPl1
                && pl2 >= MinPl2 && pl2 <= MaxPl2
                && pl2 >= pl1;
        }

        public static bool TryParse(string text, out PowerWallValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split('|');
            if (parts.Length != 3) return false;
            int index = ModeIndex(parts[0]);
            if (index < 0) return false;
            int pl1, pl2;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out pl1)) return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out pl2)) return false;
            if (!InRange(pl1, pl2)) return false;
            value = new PowerWallValue { Mode = ModeNames[index], Pl1 = pl1, Pl2 = pl2 };
            return true;
        }

        public static string Format(PowerWallValue value)
        {
            return value.Mode + "|" + value.Pl1.ToString(CultureInfo.InvariantCulture)
                + "|" + value.Pl2.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatPair(int pl1, int pl2)
        {
            return pl1.ToString(CultureInfo.InvariantCulture) + "|" + pl2.ToString(CultureInfo.InvariantCulture);
        }

        public static bool TryReadBlob(out byte[] blob)
        {
            blob = null;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return false;
                    byte[] read = key.GetValue(WallsValue) as byte[];
                    if (read == null || read.Length != ModeNames.Length * 2) return false;
                    blob = read;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool TryRead(string mode, out int pl1, out int pl2)
        {
            pl1 = 0;
            pl2 = 0;
            int index = ModeIndex(mode);
            byte[] blob;
            if (index < 0 || !TryReadBlob(out blob)) return false;
            pl1 = blob[index * 2];
            pl2 = blob[index * 2 + 1];
            return true;
        }

        // Read-modify-write so a single-mode commit never disturbs the other three pairs.
        public static bool TryWrite(string mode, int pl1, int pl2)
        {
            int index = ModeIndex(mode);
            if (index < 0 || !InRange(pl1, pl2)) return false;
            byte[] blob;
            if (!TryReadBlob(out blob))
            {
                blob = new byte[ModeNames.Length * 2];
                for (int i = 0; i < ModeNames.Length; i++)
                {
                    blob[i * 2] = (byte)DefaultPl1[i];
                    blob[i * 2 + 1] = (byte)DefaultPl2[i];
                }
            }
            blob[index * 2] = (byte)pl1;
            blob[index * 2 + 1] = (byte)pl2;
            return TryWriteBlob(blob);
        }

        public static bool TryWriteBlob(byte[] blob)
        {
            if (blob == null || blob.Length != ModeNames.Length * 2) return false;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.CreateSubKey(RegistryPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    if (key == null) return false;
                    key.SetValue(WallsValue, blob, RegistryValueKind.Binary);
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