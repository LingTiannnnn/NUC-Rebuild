using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace NUCFix.Core
{
    // The vendor console's idle actor does not touch the keyboard power switch: it writes
    // brightness 0 through RGBKeyboard_ITE.SetEffectLight -> HID_Set_Brightness_Level_09H.
    // The service owns no useful state for this write (its cache field is store-only), so a
    // transient report from Core is the same wire operation the original console triggers.
    internal static class KeyboardHidBrightness
    {
        private static readonly Guid HidInterfaceGuid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        private const string IteMatch = "vid_048d&pid_6006";

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        // [0, 0x09, 0x02, level, 0, 0, 0, 0, 0] is the 9-byte feature report the vendor uses.
        // level is the 0-100 profile brightness; 0 dims the whole keyboard without changing Power.
        internal static byte[] BuildReport(byte level)
        {
            byte[] report = new byte[9];
            report[1] = 0x09;
            report[2] = 0x02;
            report[3] = level;
            return report;
        }

        // The active side follows the same rule as the vendor's GetAcDcLight: AC only when the
        // power line is known to be plugged in, otherwise the battery value.
        internal static int ActiveLevel(int ac, int dc, bool pluggedIn)
        {
            int level = pluggedIn ? ac : dc;
            if (level < 0) return -1;
            return level > 100 ? 100 : level;
        }

        public static bool TrySet(byte level, out string error)
        {
            error = null;
            List<string> paths;
            try
            {
                paths = EnumerateItePaths();
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }

            if (paths.Count == 0)
            {
                error = "no ITE HID interface";
                return false;
            }

            byte[] report = BuildReport(level);
            foreach (string path in paths)
            {
                IntPtr handle = Open(path);
                if (IsInvalid(handle))
                {
                    error = "open failed " + Marshal.GetLastWin32Error();
                    continue;
                }

                try
                {
                    if (SetFeature(handle, report)) return true;
                    error = "SetFeature failed " + Marshal.GetLastWin32Error();
                }
                finally
                {
                    Close(handle);
                }
            }
            return false;
        }

        private static List<string> EnumerateItePaths()
        {
            List<string> result = new List<string>();
            Guid guid = HidInterfaceGuid;
            int length;
            if (CM_Get_Device_Interface_List_Size(out length, ref guid, null, 0) != 0 || length <= 0)
                return result;

            char[] buffer = new char[length];
            if (CM_Get_Device_Interface_List(ref guid, null, buffer, length, 0) != 0)
                return result;

            string multi = new string(buffer).TrimEnd('\0');
            foreach (string path in multi.Split('\0'))
            {
                if (path.Length == 0) continue;
                if (path.IndexOf(IteMatch, StringComparison.OrdinalIgnoreCase) >= 0)
                    result.Add(path);
            }
            return result;
        }

        private static IntPtr Open(string path)
        {
            return CreateFile(path, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        private static bool IsInvalid(IntPtr handle)
        {
            return handle == IntPtr.Zero || handle == new IntPtr(-1);
        }

        private static void Close(IntPtr handle)
        {
            if (!IsInvalid(handle)) CloseHandle(handle);
        }

        private static bool SetFeature(IntPtr handle, byte[] report)
        {
            return HidD_SetFeature(handle, report, report.Length);
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_Size(out int length,
            ref Guid interfaceClassGuid, string deviceId, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List(ref Guid interfaceClassGuid,
            string deviceId, char[] buffer, int bufferLength, int flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetFeature(IntPtr handle, byte[] buffer, int length);
    }
}