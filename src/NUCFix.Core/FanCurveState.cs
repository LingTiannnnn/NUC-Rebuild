using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32;
using IntelSDK;

namespace NUCFix.Core
{
    internal sealed class FanCurveTable
    {
        public const int Rows = 16;

        public int Mode;
        public bool Cpu;
        public int[] Up = new int[Rows];
        public int[] Down = new int[Rows];
        public int[] Duty = new int[Rows];

        public FanCurveTable Copy()
        {
            FanCurveTable copy = new FanCurveTable();
            copy.Mode = Mode;
            copy.Cpu = Cpu;
            Array.Copy(Up, copy.Up, Rows);
            Array.Copy(Down, copy.Down, Rows);
            Array.Copy(Duty, copy.Duty, Rows);
            return copy;
        }
    }

    internal sealed class FanCurveValue
    {
        public string Mode;
        public string Type;
        public FanCurveTable Table;
    }

    // Custom fan curves are per fan mode (1=performance, 2=standard, 3=quiet) and fan type; the
    // vendor pushes one table per apply and does not split AC/DC, so the item carries six possible
    // tables. The factory rows come from the vendor's own default tables and are persisted once as
    // the baseline: the EC RAM that Init reads may already hold our custom rows after a service
    // restart, so RestoreFanCurve cannot be trusted as the safety reference after the first write.
    //
    // The factory tables are not strictly increasing (consecutive points share a temperature) and
    // some rows carry down > up, so the write rules anchor on the baseline instead: thresholds may
    // only move earlier or stay, the sentinel shape is fixed, and duty has a floor. Everything that
    // the vendor ships is therefore re-writable as-is, which "restore this table" relies on.
    internal static class FanCurveState
    {
        private const string RegistryPath = @"SOFTWARE\NUCFix\FanCurve";
        private const string CurvesValue = "Curves";
        private const string BaselineValue = "Baseline";

        public const int BlobVersion = 1;
        public const int BlobLength = 290;
        public const int BaselineLength = 288;
        public const int RowCount = FanCurveTable.Rows;
        public const int MaxDuty = 200;
        public const int MinUp = 40;
        public const int Sentinel = 255;

        public static readonly string[] ModeNames = { "Performance", "Standard", "Quiet" };

        public static int ModeIndex(string name)
        {
            if (name == null) return -1;
            for (int i = 0; i < ModeNames.Length; i++)
            {
                if (ModeNames[i] == name) return i;
            }
            return -1;
        }

        public static string ModeName(int mode)
        {
            return mode >= 1 && mode <= ModeNames.Length ? ModeNames[mode - 1] : "";
        }

        public static bool IsModeName(string name)
        {
            return ModeIndex(name) >= 0;
        }

        public static string TypeName(bool cpu)
        {
            return cpu ? "Cpu" : "Gpu";
        }

        public static bool TryParseType(string name, out bool cpu)
        {
            cpu = true;
            if (name == "Cpu") return true;
            if (name == "Gpu") { cpu = false; return true; }
            return false;
        }

        public static bool TryParse(string text, out FanCurveValue value)
        {
            value = null;
            if (string.IsNullOrEmpty(text)) return false;

            string[] parts = text.Split('|');
            if (parts.Length != 3) return false;

            int index = ModeIndex(parts[0]);
            if (index < 0) return false;

            bool cpu;
            if (!TryParseType(parts[1], out cpu)) return false;

            string[] rows = parts[2].Split(';');
            if (rows.Length != RowCount) return false;

            FanCurveTable table = new FanCurveTable();
            table.Mode = index + 1;
            table.Cpu = cpu;
            for (int i = 0; i < RowCount; i++)
            {
                string[] cells = rows[i].Split('/');
                if (cells.Length != 3) return false;

                int up, down, duty;
                if (!TryInt(cells[0], out up)) return false;
                if (!TryInt(cells[1], out down)) return false;
                if (!TryInt(cells[2], out duty)) return false;
                if (up < 0 || up > 255 || down < 0 || down > 255) return false;
                if (duty < 0 || duty > MaxDuty) return false;

                table.Up[i] = up;
                table.Down[i] = down;
                table.Duty[i] = duty;
            }

            value = new FanCurveValue();
            value.Mode = ModeNames[index];
            value.Type = TypeName(cpu);
            value.Table = table;
            return true;
        }

        public static string Format(FanCurveValue value)
        {
            if (value == null) return "";
            return Format(value.Mode, value.Table);
        }

        public static string Format(string mode, FanCurveTable table)
        {
            if (table == null) return "";
            string[] rows = new string[RowCount];
            for (int i = 0; i < RowCount; i++)
            {
                rows[i] = table.Up[i].ToString(CultureInfo.InvariantCulture) + "/"
                    + table.Down[i].ToString(CultureInfo.InvariantCulture) + "/"
                    + table.Duty[i].ToString(CultureInfo.InvariantCulture);
            }
            return mode + "|" + TypeName(table.Cpu) + "|" + string.Join(";", rows);
        }

        private static bool TryInt(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        public static bool TryReadBlob(out byte[] blob)
        {
            return TryReadValue(CurvesValue, BlobLength, out blob);
        }

        public static bool TryWriteBlob(byte[] blob)
        {
            return TryWriteValue(CurvesValue, blob, BlobLength);
        }

        public static bool TryReadBaseline(out byte[] baseline)
        {
            return TryReadValue(BaselineValue, BaselineLength, out baseline);
        }

        public static bool TryWriteBaseline(byte[] baseline)
        {
            return TryWriteValue(BaselineValue, baseline, BaselineLength);
        }

        private static bool TryReadValue(string name, int length, out byte[] data)
        {
            data = null;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.OpenSubKey(RegistryPath, false))
                {
                    if (key == null) return false;
                    byte[] read = key.GetValue(name) as byte[];
                    if (read == null || read.Length != length) return false;
                    data = read;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryWriteValue(string name, byte[] data, int length)
        {
            if (data == null || data.Length != length) return false;
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = baseKey.CreateSubKey(RegistryPath, RegistryKeyPermissionCheck.ReadWriteSubTree))
                {
                    if (key == null) return false;
                    key.SetValue(name, data, RegistryValueKind.Binary);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        // Picks the AC side of every default table; the vendor reports identical AC/DC data.
        public static byte[] BaselineFromDefaults(List<FanCurveSetting> curves)
        {
            if (curves == null) return null;
            byte[] baseline = new byte[BaselineLength];
            bool[] seen = new bool[ModeNames.Length * 2];

            foreach (FanCurveSetting curve in curves)
            {
                if (curve == null || !curve.AC) continue;
                if (curve.FanMode < 1 || curve.FanMode > ModeNames.Length) continue;
                if (curve.FanCurve == null) continue;

                bool cpu = curve.TableType == FanType.Cpu;
                int bit = (curve.FanMode - 1) * 2 + (cpu ? 0 : 1);
                if (seen[bit]) continue;

                int offset = bit * 48;
                for (int row = 0; row < RowCount; row++)
                {
                    FanTable point = row < curve.FanCurve.Count ? curve.FanCurve[row] : null;
                    baseline[offset + row * 3] = (byte)(point == null ? 0 : ClampByte(point.UpT));
                    baseline[offset + row * 3 + 1] = (byte)(point == null ? 0 : ClampByte(point.DownT));
                    baseline[offset + row * 3 + 2] = (byte)(point == null ? 0 : ClampByte(point.Duty));
                }
                seen[bit] = true;
            }

            for (int i = 0; i < seen.Length; i++)
            {
                if (!seen[i]) return null;
            }
            return baseline;
        }

        private static int ClampByte(int value)
        {
            if (value < 0) return 0;
            if (value > 255) return 255;
            return value;
        }

        public static bool TryParseBaseline(byte[] baseline, out List<FanCurveTable> tables)
        {
            tables = null;
            if (baseline == null || baseline.Length != BaselineLength) return false;
            List<FanCurveTable> list = new List<FanCurveTable>();
            for (int mode = 1; mode <= ModeNames.Length; mode++)
            {
                for (int t = 0; t < 2; t++)
                {
                    list.Add(ReadRows(baseline, 0, mode, t == 0));
                }
            }
            tables = list;
            return true;
        }

        public static FanCurveTable ReadBaselineTable(byte[] baseline, int mode, bool cpu)
        {
            if (baseline == null || baseline.Length != BaselineLength) return null;
            if (mode < 1 || mode > ModeNames.Length) return null;
            return ReadRows(baseline, 0, mode, cpu);
        }

        private static FanCurveTable ReadRows(byte[] data, int header, int mode, bool cpu)
        {
            int offset = header + ((mode - 1) * 2 + (cpu ? 0 : 1)) * 48;
            FanCurveTable table = new FanCurveTable();
            table.Mode = mode;
            table.Cpu = cpu;
            for (int row = 0; row < RowCount; row++)
            {
                table.Up[row] = data[offset + row * 3];
                table.Down[row] = data[offset + row * 3 + 1];
                table.Duty[row] = data[offset + row * 3 + 2];
            }
            return table;
        }

        // The custom mask is the only "customised" signal; a table that matches the factory
        // rows byte for byte must not keep it set.
        public static bool MatchesBaseline(FanCurveTable table, byte[] baseline, int mode, bool cpu)
        {
            FanCurveTable factory = ReadBaselineTable(baseline, mode, cpu);
            if (table == null || factory == null) return false;
            for (int row = 0; row < RowCount; row++)
            {
                if (table.Up[row] != factory.Up[row] || table.Down[row] != factory.Down[row]
                    || table.Duty[row] != factory.Duty[row]) return false;
            }
            return true;
        }

        public static bool IsFactoryText(string canonical)
        {
            FanCurveValue value;
            if (!TryParse(canonical, out value)) return false;
            byte[] baseline;
            if (!TryReadBaseline(out baseline)) return false;
            return MatchesBaseline(value.Table, baseline, value.Table.Mode, value.Table.Cpu);
        }

        // Returns the custom table only when its mask bit is set; the fallback is the baseline.
        public static bool TryReadTable(byte[] blob, int mode, bool cpu, out FanCurveTable table)
        {
            table = null;
            if (blob == null || blob.Length != BlobLength) return false;
            if (blob[0] != BlobVersion) return false;
            if (mode < 1 || mode > ModeNames.Length) return false;
            int bit = (mode - 1) * 2 + (cpu ? 0 : 1);
            if ((blob[1] & (1 << bit)) == 0) return false;
            table = ReadRows(blob, 2, mode, cpu);
            return true;
        }

        // Read-modify-write of one table: seeds a missing blob from the baseline so the unmasked
        // tables in the payload always mirror factory values.
        public static bool TryWriteTable(FanCurveValue value)
        {
            if (value == null || value.Table == null) return false;
            FanCurveTable table = value.Table;
            int mode = table.Mode;
            if (mode < 1 || mode > ModeNames.Length) return false;

            byte[] baseline;
            bool hasBaseline = TryReadBaseline(out baseline);
            bool factory = hasBaseline && MatchesBaseline(table, baseline, mode, table.Cpu);

            byte[] blob;
            if (!TryReadBlob(out blob))
            {
                // A table that already equals the factory rows needs no custom blob at all.
                if (factory) return true;
                if (!hasBaseline) return false;
                blob = new byte[BlobLength];
                blob[0] = BlobVersion;
                Array.Copy(baseline, 0, blob, 2, BaselineLength);
            }

            int bit = (mode - 1) * 2 + (table.Cpu ? 0 : 1);
            int offset = 2 + bit * 48;
            for (int row = 0; row < RowCount; row++)
            {
                blob[offset + row * 3] = (byte)table.Up[row];
                blob[offset + row * 3 + 1] = (byte)table.Down[row];
                blob[offset + row * 3 + 2] = (byte)table.Duty[row];
            }
            blob[1] = factory
                ? (byte)(blob[1] & ~(1 << bit))
                : (byte)(blob[1] | (1 << bit));
            return TryWriteBlob(blob);
        }

        // The vendor's default tables are not strictly increasing and a few rows carry
        // down > up, so strict ordering would reject the factory table itself. The rule below is
        // "never less aggressive than the factory table": thresholds may move earlier but not
        // later, sentinel rows stay sentinel, and duty keeps a floor.
        public static string Validate(FanCurveValue value, FanCurveTable baseline)
        {
            if (value == null || value.Table == null) return "invalid fan curve";
            if (baseline == null) return "fan curve baseline unavailable";

            FanCurveTable table = value.Table;
            if (table.Mode != baseline.Mode || table.Cpu != baseline.Cpu) return "fan curve table mismatch";

            int previousUp = int.MinValue;
            int previousDown = int.MinValue;
            for (int row = 0; row < RowCount; row++)
            {
                int baseUp = baseline.Up[row];
                int baseDown = baseline.Down[row];
                int baseDuty = baseline.Duty[row];
                int up = table.Up[row];
                int down = table.Down[row];
                int duty = table.Duty[row];

                if (baseUp == Sentinel)
                {
                    if (up != Sentinel) return "row " + row + ": up threshold is fixed";
                }
                else
                {
                    if (up == Sentinel) return "row " + row + ": up threshold is required";
                    if (up < MinUp || up > baseUp)
                        return "row " + row + ": up threshold must stay between " + MinUp + " and the factory value";
                    if (up < previousUp) return "row " + row + ": up thresholds must not decrease";
                    previousUp = up;
                }

                if (baseDown == Sentinel)
                {
                    if (down != Sentinel) return "row " + row + ": down threshold is fixed";
                }
                else
                {
                    if (down == Sentinel) return "row " + row + ": down threshold is required";
                    if (down > baseDown)
                        return "row " + row + ": down threshold must stay at or below the factory value";
                    if (down < previousDown) return "row " + row + ": down thresholds must not decrease";
                    previousDown = down;
                }

                if (baseUp == Sentinel && baseDown == Sentinel)
                {
                    if (duty != baseDuty) return "row " + row + ": duty is fixed";
                }
                else
                {
                    int floor = (baseDuty * 4 + 4) / 5;
                    if (baseUp != Sentinel && baseUp >= 80 && duty < baseDuty) floor = baseDuty;
                    if (duty < floor || duty > MaxDuty)
                        return "row " + row + ": duty must stay between " + floor + " and " + MaxDuty;
                }
            }
            return "";
        }
    }
}
