using System;
using System.Runtime.InteropServices;

namespace NUCFix.Ui
{
    // The 87-key remap area follows the system NumLock toggle, not the vendor NumPad flag:
    // the vendor accepts EnableKey(NumPad) and confirms it by callback, but the hardware never
    // changes (its own console switch fails the same way). The toggle can only be read or set
    // from the user session, so this row is a local UI effect, not a Core write item.
    internal static class SystemNumLock
    {
        private const int VkNumLock = 0x90;
        private const uint KeyeventfKeyup = 0x2;
        private const uint PmNoremove = 0;

        public static bool IsOn()
        {
            // GetKeyState reports the toggle as of the last input message this thread retrieved.
            // One non-consuming peek synchronizes that copy; looping here would spin forever
            // because PM_NOREMOVE leaves the message in the queue.
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PmNoremove);
            return (GetKeyState(VkNumLock) & 1) != 0;
        }

        // A toggle key has no "set" API: reaching a target state means pressing it once, and
        // only when the current state differs.
        public static bool NeedsPress(bool current, bool target)
        {
            return current != target;
        }

        public static bool Set(bool on)
        {
            if (!NeedsPress(IsOn(), on)) return true;
            byte scan = (byte)MapVirtualKey((uint)VkNumLock, 0);
            keybd_event((byte)VkNumLock, scan, 0, UIntPtr.Zero);
            keybd_event((byte)VkNumLock, scan, KeyeventfKeyup, UIntPtr.Zero);
            return IsOn() == on;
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

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    }
}