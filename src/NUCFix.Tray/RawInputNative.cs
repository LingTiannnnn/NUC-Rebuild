using System;
using System.Runtime.InteropServices;

namespace NUCFix.Tray
{
    // Raw-input interop for the keyboard activity window. anycpu-safe: every handle is IntPtr.
    // Only the keyboard usage (1,6) is registered; the mouse is deliberately not registered so
    // mouse movement never counts as built-in keyboard activity.
    internal static class RawInputNative
    {
        internal const int WM_INPUT = 0x00FF;
        internal const uint RIDEV_REMOVE = 0x00000001;
        internal const uint RIDEV_INPUTSINK = 0x00000100;
        internal const uint RID_INPUT = 0x10000003;
        internal const uint RIDI_DEVICENAME = 0x20000007;
        internal const uint RIM_TYPEKEYBOARD = 1;
        internal static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint cbSize);

        [DllImport("user32.dll")]
        internal static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        internal static int HeaderSize { get { return Marshal.SizeOf(typeof(RAWINPUTHEADER)); } }
        internal static int DeviceSize { get { return Marshal.SizeOf(typeof(RAWINPUTDEVICE)); } }

        // Register a keyboard-only input sink on the given message-only window.
        internal static bool RegisterKeyboard(IntPtr hwnd)
        {
            RAWINPUTDEVICE[] devices = new RAWINPUTDEVICE[1];
            devices[0].usUsagePage = 1;
            devices[0].usUsage = 6;
            devices[0].dwFlags = RIDEV_INPUTSINK;
            devices[0].hwndTarget = hwnd;
            return RegisterRawInputDevices(devices, 1, (uint)DeviceSize);
        }

        // Remove the keyboard registration. RIDEV_REMOVE requires a NULL target.
        internal static void UnregisterKeyboard()
        {
            RAWINPUTDEVICE[] remove = new RAWINPUTDEVICE[1];
            remove[0].usUsagePage = 1;
            remove[0].usUsage = 6;
            remove[0].dwFlags = RIDEV_REMOVE;
            remove[0].hwndTarget = IntPtr.Zero;
            RegisterRawInputDevices(remove, 1, (uint)DeviceSize);
        }

        // Decode a WM_INPUT lParam into the source device handle for a keyboard event, or
        // IntPtr.Zero for anything else (mouse/HID) or a failed read. make and break both count.
        internal static IntPtr KeyboardDevice(IntPtr lParam, IntPtr buffer, int headerSize)
        {
            uint size = 64;
            uint copied = GetRawInputData(lParam, RID_INPUT, buffer, ref size, (uint)headerSize);
            if (copied == 0 || copied == unchecked((uint)-1)) return IntPtr.Zero;
            RAWINPUTHEADER header = (RAWINPUTHEADER)Marshal.PtrToStructure(buffer, typeof(RAWINPUTHEADER));
            if (header.dwType != RIM_TYPEKEYBOARD) return IntPtr.Zero;
            return header.hDevice;
        }

        // Two-call device-name lookup. Returns "" on failure; callers treat that as non-built-in.
        internal static string DeviceName(IntPtr hDevice)
        {
            uint chars = 0;
            GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
            if (chars == 0 || chars >= 4096) return "";
            IntPtr buf = Marshal.AllocHGlobal((int)chars * 2);
            try
            {
                uint got = GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, buf, ref chars);
                if (got == unchecked((uint)-1)) return "";
                return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}