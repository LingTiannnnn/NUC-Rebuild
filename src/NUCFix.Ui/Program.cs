using System;
using System.Collections.Generic;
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
            string initialPage = "control";
            string defaultsPath = null;
            List<KeyValuePair<string, string>> setOnce = new List<KeyValuePair<string, string>>();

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
                else if (argument == "--page" && i + 1 < args.Length)
                {
                    string page = args[++i];
                    initialPage = page == "monitor" ? "monitor" : "control";
                }
                else if (argument == "--defaults" && i + 1 < args.Length)
                {
                    defaultsPath = args[++i];
                }
                else if (argument == "--set-once" && i + 1 < args.Length)
                {
                    string spec = args[++i];
                    int separator = spec.IndexOf('=');
                    if (separator > 0 && separator < spec.Length - 1)
                    {
                        setOnce.Add(new KeyValuePair<string, string>(
                            spec.Substring(0, separator), spec.Substring(separator + 1)));
                    }
                    else
                    {
                        setOnce.Add(new KeyValuePair<string, string>(spec, ""));
                    }
                }
                else if (argument == "--refresh-once")
                {
                    refreshOnce = true;
                }
            }

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow window = new MainWindow(pipe, interval, dumpPath, refreshOnce, initialPage, defaultsPath, setOnce);
            app.Run(window);
            return 0;
        }
    }
}
