using System;
using System.Runtime.InteropServices;

namespace NUCFix.Tray
{
    // AC/DC read for the local power event handler. Mirrors OsdPower.TryRead in the OSD
    // process and PowerState in Core: the same GetSystemPowerStatus source, only
    // ACLineStatus==1 is AC, 255 is unknown, everything else is DC.
    internal static class TrayPower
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

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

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
