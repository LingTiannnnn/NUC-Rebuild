using System;
using System.Runtime.InteropServices;

namespace NUCFix.Osd
{
    internal static class OsdKeyState
    {
        private const int VkCapital = 0x14;
        private const int VkNumLock = 0x90;
        private const uint PmNoremove = 0;

        public static bool CapsOn()
        {
            // GetKeyState reports the toggle as of the last input message this thread retrieved;
            // one non-consuming peek synchronizes that copy. Looping would spin forever because
            // PM_NOREMOVE leaves the message in the queue.
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PmNoremove);
            return (GetKeyState(VkCapital) & 1) != 0;
        }

        public static bool NumPadOn()
        {
            // GetKeyState reports the toggle as of the last input message this thread retrieved;
            // one non-consuming peek synchronizes that copy. Looping would spin forever because
            // PM_NOREMOVE leaves the message in the queue.
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PmNoremove);
            return (GetKeyState(VkNumLock) & 1) != 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
    }
}