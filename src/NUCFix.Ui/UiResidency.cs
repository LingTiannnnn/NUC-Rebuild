using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace NUCFix.Ui
{
    // Process-level warm standby. While resident the console keeps only the process and the WPF
    // runtime warm: no window, no pages, no backend connection. A later launch skips the one-time
    // WPF startup cost (~1.4s on this machine) instead of paying it in a fresh process.
    internal static class UiResidency
    {
        private const string KeyPath = @"Software\NUCFix";
        private const string ValueName = "UiResident";

        internal static bool Enabled
        {
            get
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(KeyPath, false))
                    {
                        if (key == null) return false;
                        object raw = key.GetValue(ValueName);
                        return raw is int && (int)raw != 0;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        internal static void Write(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (key == null) return;
                    key.SetValue(ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch
            {
            }
        }

        internal static EventWaitHandle CreateWakeEvent()
        {
            return UiWake.Create();
        }

        // Drop the resident working set so Task Manager shows the low footprint the option
        // promises. Pages fault back in on wake, which is why the next start is fast but not
        // instant.
        internal static void TrimWorkingSet()
        {
            try
            {
                using (Process self = Process.GetCurrentProcess())
                    SetProcessWorkingSetSize(self.Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch
            {
            }
        }

        // EcoQoS: the same execution-speed throttling Task Manager's "efficiency mode" uses.
        // Unavailable on older builds; the call just fails and we ignore it.
        internal static void SetThrottled(bool throttled)
        {
            try
            {
                ThrottlingState state = new ThrottlingState();
                state.Version = 1;
                state.ControlMask = 0x1;
                state.StateMask = throttled ? 0x1u : 0u;
                using (Process self = Process.GetCurrentProcess())
                    SetProcessInformation(self.Handle, 4, ref state, (uint)Marshal.SizeOf(typeof(ThrottlingState)));
            }
            catch
            {
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr process, int informationClass,
            ref ThrottlingState information, uint informationLength);
    }
}
