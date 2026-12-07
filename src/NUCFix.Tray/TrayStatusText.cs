using System;

namespace NUCFix.Tray
{
    internal struct TrayRow
    {
        public readonly string Text;
        public readonly TrayRole Role;

        public TrayRow(string text, TrayRole role)
        {
            Text = text;
            Role = role;
        }

        public static TrayRow Unknown
        {
            get { return new TrayRow("—", TrayRole.Muted); }
        }
    }

    // Pure text mapping shared by the panel and the selftest. Unknown inputs never fall back to
    // a default value, an English enum name or a guessed boolean.
    internal static class TrayStatusText
    {
        public static TrayRow Profile(string profile, bool benchmark, bool benchmarkKnown)
        {
            if (!benchmarkKnown) return TrayRow.Unknown;
            if (benchmark) return new TrayRow("狂暴", TrayRole.Off);
            switch (profile)
            {
                case "Performance": return new TrayRow("性能", TrayRole.Accent);
                case "Balanced": return new TrayRow("平衡", TrayRole.Plain);
                case "BatterySaver": return new TrayRow("省电", TrayRole.Eco);
                default: return TrayRow.Unknown;
            }
        }

        public static TrayRow Fan(bool benchmark, bool benchmarkKnown, bool powerKnown, int fanMode)
        {
            if (!benchmarkKnown) return TrayRow.Unknown;
            if (benchmark) return new TrayRow("满速", TrayRole.Off);
            if (!powerKnown) return TrayRow.Unknown;
            switch (fanMode)
            {
                case 1: return new TrayRow("性能", TrayRole.Accent);
                case 2: return new TrayRow("标准", TrayRole.Plain);
                case 3: return new TrayRow("静音", TrayRole.Eco);
                default: return TrayRow.Unknown;
            }
        }

        public static TrayRow Passive(bool known, bool on)
        {
            if (!known) return TrayRow.Unknown;
            return on
                ? new TrayRow("开启", TrayRole.Accent)
                : new TrayRow("关闭", TrayRole.Off);
        }

        public static TrayRow Charge(string batteryMode, int charge)
        {
            switch (batteryMode)
            {
                case "AcMode": return new TrayRow("100%", TrayRole.Muted);
                case "BestBattery": return new TrayRow("65%", TrayRole.Muted);
                case "Custom":
                    return charge >= 50 && charge <= 100
                        ? new TrayRow(charge + "%", TrayRole.Muted)
                        : TrayRow.Unknown;
                default: return TrayRow.Unknown;
            }
        }

        public static TrayRow Service(bool running)
        {
            return running
                ? new TrayRow("运行中", TrayRole.Good)
                : new TrayRow("出错", TrayRole.Alert);
        }

        public static TrayRow Console(bool enabled, bool running)
        {
            if (enabled && running) return new TrayRow("运行中", TrayRole.Good);
            if (!enabled && !running) return new TrayRow("已屏蔽", TrayRole.Muted);
            return new TrayRow("出错", TrayRole.Alert);
        }

        public static TrayRow Osd(bool running, bool runKeyPresent)
        {
            if (running) return new TrayRow("运行中", TrayRole.Good);
            return runKeyPresent
                ? new TrayRow("出错", TrayRole.Alert)
                : new TrayRow("未启用", TrayRole.Muted);
        }
    }
}
