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

        public static bool TryRead(out byte acLine)
        {
            SystemPowerStatus status = new SystemPowerStatus();
            if (!GetSystemPowerStatus(out status))
            {
                acLine = 255;
                return false;
            }
            acLine = status.ACLineStatus;
            return true;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
    }
}