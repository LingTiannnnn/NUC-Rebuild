using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NUCFix.Osd
{
    internal static class FullscreenDetector
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int cbSize;
            public Rect rcMonitor;
            public Rect rcWork;
            public uint dwFlags;
        }

        public static bool CoversMonitor(Rect window, Rect monitor)
        {
            return window.Left <= monitor.Left && window.Top <= monitor.Top
                && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;
        }

        // The toast lives on the primary monitor. Comparing against the monitor bounds rather
        // than the work area also tells fullscreen apart from a maximized window: a maximized
        // window stops above the taskbar, while a fullscreen app covers the monitor edge.
        public static bool Suppresses(Rect window, Rect toastMonitor)
        {
            return CoversMonitor(window, toastMonitor);
        }

        public static bool ParseShowFlag(object raw)
        {
            return raw is int && (int)raw == 1;
        }

        public static bool IsForegroundFullscreen()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;

            StringBuilder className = new StringBuilder(64);
            GetClassName(hwnd, className, className.Capacity);
            string name = className.ToString();
            if (name == "Progman" || name == "WorkerW") return false;

            Rect window;
            if (!GetWindowRect(hwnd, out window)) return false;

            Point origin = new Point();
            IntPtr monitor = MonitorFromPoint(origin, 2);
            MonitorInfo info = new MonitorInfo();
            info.cbSize = Marshal.SizeOf(typeof(MonitorInfo));
            if (!GetMonitorInfo(monitor, ref info)) return false;

            return Suppresses(window, info.rcMonitor);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
    }
}