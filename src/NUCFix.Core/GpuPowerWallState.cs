using System;
using System.Globalization;
using Microsoft.Win32;

namespace NUCFix.Core
{
    internal sealed class GpuPowerWallValue
    {
        public string Mode;
        public int Tgp;
        public int Db;
    }

    // dGPU TGP and Dynamic Boost, delivered through a second value under the same key as the CPU
    // walls so uninstall/rollback removes both with one key delete. Both registers are watt
    // offsets above the card's 80 W base, not absolute watts, and the vendor's own factory table
    // encodes "off" as value 0 with the enable bit clear - so 0 means disabled here too and the
    // injected helper derives the enable bit from the value.
    // Bounds are the extremes the vendor itself writes: cTGP 0..45, Dynamic Boost 0..20.
    internal static class GpuPowerWallState
    {
        private const string RegistryPath = @"SOFTWARE\NUCFix\PowerWall";
        private const string WallsValue = "GpuWalls";

        public static readonly int[] DefaultTgp = { 25, 0, 0, 45 };
        public static readonly int[] DefaultDb = { 20, 20, 0, 20 };

        public const int MinTgp = 0;
        public const int MaxTgp = 45;
        public const int MinDb = 0;
        public const int MaxDb = 20;

        public static bool InRange(int tgp, int db)
        {
            return tgp >= MinTgp && tgp <= MaxTgp && db >= MinDb && db <= MaxDb;
        }

        public static bool TryParse(string text, out GpuPowerWallValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split('|');
            if (parts.Length != 3) return false;
            int index = PowerWallState.ModeIndex(parts[0]);
            if (index < 0) return false;
            int tgp, db;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out tgp)) return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out db)) return false;
            if (!InRange(tgp, db)) return false;
            value = new GpuPowerWallValue { Mode = PowerWallState.ModeNames[index], Tgp = tgp, Db = db };
            return true;
        }

        public static string Format(GpuPowerWallValue value)
        {
            return value.Mode + "|" + value.Tgp.ToString(CultureInfo.InvariantCulture)
                + "|" + value.Db.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatPair(int tgp, int db)
        {
            return tgp.ToString(CultureInfo.InvariantCulture) + "|" + db.ToString(CultureInfo.InvariantCulture);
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
                    if (read == null || read.Length != PowerWallState.ModeNames.Length * 2) return false;
                    blob = read;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool TryRead(string mode, out int tgp, out int db)
        {
            tgp = 0;
            db = 0;
            int index = PowerWallState.ModeIndex(mode);
            byte[] blob;
            if (index < 0 || !TryReadBlob(out blob)) return false;
            tgp = blob[index * 2];
            db = blob[index * 2 + 1];
            return true;
        }

        // Read-modify-write so a single-mode commit never disturbs the other three pairs.
        public static bool TryWrite(string mode, int tgp, int db)
        {
            int index = PowerWallState.ModeIndex(mode);
            if (index < 0 || !InRange(tgp, db)) return false;
            byte[] blob;
            if (!TryReadBlob(out blob))
            {
                blob = new byte[PowerWallState.ModeNames.Length * 2];
                for (int i = 0; i < PowerWallState.ModeNames.Length; i++)
                {
                    blob[i * 2] = (byte)DefaultTgp[i];
                    blob[i * 2 + 1] = (byte)DefaultDb[i];
                }
            }
            blob[index * 2] = (byte)tgp;
            blob[index * 2 + 1] = (byte)db;
            return TryWriteBlob(blob);
        }

        public static bool TryWriteBlob(byte[] blob)
        {
            if (blob == null || blob.Length != PowerWallState.ModeNames.Length * 2) return false;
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