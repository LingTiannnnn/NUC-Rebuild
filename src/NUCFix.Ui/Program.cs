using System;
using System.Windows;

namespace NUCFix.Ui
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest")
            {
                return UiSelfTest.Run(args.Length > 1 ? args[1] : null);
            }

            string pipe = "NUCFix.Core.v1";
            int interval = 1000;
            string dumpPath = null;
            bool refreshOnce = false;

            for (int i = 0; i < args.Length; i++)
            {
                string argument = args[i];
                if (argument == "--pipe" && i + 1 < args.Length)
                {
                    pipe = args[++i];
                }
                else if (argument == "--interval" && i + 1 < args.Length)
                {
                    int parsed;
                    if (int.TryParse(args[++i], out parsed) && parsed >= 200 && parsed <= 10000) interval = parsed;
                }
                else if (argument == "--dump-state" && i + 1 < args.Length)
                {
                    dumpPath = args[++i];
                }
                else if (argument == "--refresh-once")
                {
                    refreshOnce = true;
                }
            }

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow window = new MainWindow(pipe, interval, dumpPath, refreshOnce);
            app.Run(window);
            return 0;
        }
    }
}
