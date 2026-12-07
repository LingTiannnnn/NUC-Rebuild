using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace NUCFix.Tray
{
    internal static class Program
    {
        private const string SingleInstanceName = "Local\\NUCFix.TrayHost";

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--selftest")
                return TraySelfTest.Run();

            if (Process.GetCurrentProcess().SessionId == 0)
                return 0;

            using (Mutex single = new Mutex(false, SingleInstanceName))
            {
                try
                {
                    if (!single.WaitOne(3000)) return 0;
                }
                catch (AbandonedMutexException)
                {
                }

                try
                {
                    NativeMethods.SetProcessDPIAware();
                    using (TrayHost host = new TrayHost(TrayTheme.SystemUsesLight()))
                    {
                        host.Show();
                        Application.Run(new ApplicationContext());
                    }
                }
                finally
                {
                    single.ReleaseMutex();
                }
            }
            return 0;
        }
    }

    internal static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
    }
}
