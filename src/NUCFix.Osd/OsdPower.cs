using System;
using System.Runtime.InteropServices;

namespace NUCFix.Osd
{
    // The vendor never reports PowerAdapter (no report site in its OSD helper), so the
    // adapter toast is derived from the OS power status instead of a vendor event.
    internal static class OsdPower
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte Reserved1;
            public uint BatteryLifeTime;
            public uint BatteryFullLifeTime;
        }

        public static string Describe(byte acLine)
        {
            if (acLine == 1) return "电源已连接";
            if (acLine == 0) return "电源已断开";
            return null;
        }

        // Windows raises PBT_APMPOWERSTATUSCHANGE for battery flag and percentage changes too.
        // Toasting the current AC state on every broadcast repeats "电源已连接" while a full
        // battery tops up and stops. Only a real AC transition is worth a toast; the first
        // known reading arms the state silently.
        public static string Decide(byte previous, byte current, out byte next)
        {
            next = current == UnknownAcLine ? previous : current;
            if (current == UnknownAcLine || previous == UnknownAcLine || previous == current)
                return null;
            return Describe(current);
        }

        public const byte UnknownAcLine = 255;

        public static bool TryRead(out byte acLine)
        {
            SystemPowerStatus status = new SystemPowerStatus();
            if (!GetSystemPowerStatus(out status))
            {
                acLine = UnknownAcLine;
                return false;
            }
            acLine = status.ACLineStatus;
            return true;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
    }
}