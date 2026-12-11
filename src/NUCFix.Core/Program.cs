using System;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace NUCFix.Core
{
    internal static class CoreConfig
    {
        public static string PipeName
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("NUCFIX_PIPE");
                return string.IsNullOrEmpty(v) ? "NUCFix.Core.v1" : v;
            }
        }

        public static string OsdPipeName
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("NUCFIX_OSD_PIPE");
                return string.IsNullOrEmpty(v) ? "NUCFix.Osd.v1" : v;
            }
        }

        public static string StatusPipeName
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("NUCFIX_STATUS_PIPE");
                return string.IsNullOrEmpty(v) ? "NUCFix.Status.v1" : v;
            }
        }

        public static string TrayPipeName
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("NUCFIX_TRAY_PIPE");
                return string.IsNullOrEmpty(v) ? "NUCFix.Status.Watch.v1" : v;
            }
        }

        public static string Address
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("NUCFIX_ADDRESS");
                return string.IsNullOrEmpty(v) ? "ws://127.0.0.1:58594/UniwillService" : v;
            }
        }

        public static bool AutoStartService
        {
            get { return Environment.GetEnvironmentVariable("NUCFIX_AUTOSTART_SERVICE") != "0"; }
        }

        public static string StatePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "NUCFix", "desired.json");
            }
        }
    }

    internal static class Program
    {
        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run();

            bool console = false;
            string pipe = CoreConfig.PipeName;
            string osdPipe = CoreConfig.OsdPipeName;
            string statusPipe = CoreConfig.StatusPipeName;
            string trayPipe = CoreConfig.TrayPipeName;
            bool statusPipeGiven = false;
            bool trayPipeGiven = false;
            string address = CoreConfig.Address;
            bool autoStart = CoreConfig.AutoStartService;
            int exitAfterMs = 0;
            string statePath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--console") console = true;
                else if (a == "--pipe" && i + 1 < args.Length) pipe = args[++i];
                else if (a == "--osd-pipe" && i + 1 < args.Length) osdPipe = args[++i];
                else if (a == "--status-pipe" && i + 1 < args.Length) { statusPipe = args[++i]; statusPipeGiven = true; }
                else if (a == "--tray-pipe" && i + 1 < args.Length) { trayPipe = args[++i]; trayPipeGiven = true; }
                else if (a == "--address" && i + 1 < args.Length) address = args[++i];
                else if (a == "--state" && i + 1 < args.Length) statePath = args[++i];
                else if (a == "--no-service-start") autoStart = false;
                else if (a == "--exit-after-ms" && i + 1 < args.Length)
                {
                    int.TryParse(args[++i], out exitAfterMs);
                    if (exitAfterMs < 0) exitAfterMs = 0;
                }
                else if (a == "--help")
                {
                    Console.WriteLine("NUCFix.Core [--console] [--pipe <name>] [--osd-pipe <name>] [--status-pipe <name>] [--tray-pipe <name>] [--address <ws-url>] [--state <path>] [--no-service-start] [--exit-after-ms <ms>]");
                    return 0;
                }
            }

            // A caller that isolates the diagnostic pipe must also isolate the tray pipe: the
            // default tray name would collide with a real service's resident tray and silently
            // leave it without a subscription. Refuse instead of deriving a name.
            if (statusPipeGiven && !trayPipeGiven)
            {
                Console.Error.WriteLine("NUCFix.Core: --status-pipe requires --tray-pipe");
                return 2;
            }

            // Each service or console run gets a fresh core.log; --selftest and --help never
            // reach this point, so checks cannot evict run history.
            Logger.RotateForNewRun();

            if (!console)
            {
                Logger serviceLog = new Logger(false);
                if (!IsLoopback(address))
                {
                    serviceLog.Write("refused to start: address is not loopback: " + address);
                    return 3;
                }

                ServiceBase.Run(new CoreService());
                return 0;
            }

            Logger log = new Logger(true);
            if (!IsLoopback(address))
            {
                log.Write("refused to start: address is not loopback: " + address);
                Console.Error.WriteLine("NUCFix.Core refuses a non-loopback address: " + address);
                return 3;
            }

            Engine engine = new Engine(address, pipe, autoStart, log, statePath, osdPipe, statusPipe, trayPipe);

            ManualResetEvent stop = new ManualResetEvent(false);
            int presses = 0;
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
            {
                // First press stops gracefully; a second one must always win.
                if (Interlocked.Increment(ref presses) == 1)
                {
                    e.Cancel = true;
                    stop.Set();
                }
                else
                {
                    e.Cancel = false;
                }
            };

            int exitCode;
            if (!engine.Start(out exitCode))
            {
                Console.WriteLine("NUCFix.Core refused to start, code=" + exitCode + ", see core.log");
                return exitCode;
            }

            Console.WriteLine("NUCFix.Core console mode, pipe=" + pipe + ", address=" + address + ", ctrl-c to stop");
            if (exitAfterMs > 0)
            {
                Console.WriteLine("NUCFix.Core will stop after " + exitAfterMs + " ms (test mode)");
                stop.WaitOne(exitAfterMs);
            }
            else
            {
                stop.WaitOne();
            }
            engine.Stop();
            return 0;
        }

        // The service endpoint has no transport security, so a non-loopback address would expose
        // hardware control traffic to the network once write commands exist.
        private static bool IsLoopback(string address)
        {
            Uri uri;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != "ws" && uri.Scheme != "http") return false;
            return uri.IsLoopback;
        }
    }
}
