using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NUCFix.Ui
{
    internal static class NativeTheme
    {
        // DWMWA_USE_IMMERSIVE_DARK_MODE: build 18985+ (Windows 10 2004 and later).
        private const int ImmersiveDarkMode = 20;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void ApplyDarkCaption(Window window, bool dark)
        {
            if (window == null) return;
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            try
            {
                DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref value, sizeof(int));
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }
    }
}