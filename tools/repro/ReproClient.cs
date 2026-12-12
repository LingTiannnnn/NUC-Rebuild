using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ServiceModel;
using System.Threading;
using IntelSDK;
using WCFService;

internal sealed class Callback : IUniwillServiceCallback
{
    private int _notifications;
    private int _abortAt;

    public int Notifications { get { return _notifications; } }
    public IClientChannel Channel;

    public void ArmAbort(int threshold)
    {
        _abortAt = threshold;
    }

    public void IdleTimerNotification(int AcSeconds, int DcSeconds) { }
    public void LightBarIdleTimerNotification(int AcSeconds, int DcSeconds) { }
    public void EnableKeyboardLedsNotification(bool Enable) { }
    public void ProjectAuroraStateNotification(bool Enable) { }
    public void CurrentKeyboardLedProfileNotification(KeyboardLedProfile CurrentProfile) { }
    public void KeyboardBrightnessNotification(int Ac, int Dc) { }
    public void CurrentLightbarProfileNotification(LightbarProfile CurrentProfile) { }
    public void KeyStateNotification(KeyState State) { }
    public void CurrentProfile(ProfileIndex Index) { }
    public void ProfileSetting(PerformanceProfile Profile) { }
    public void BenchmarkMode(bool On) { }
    public void WhisperModeTypeNotification(WhisperModeType Type) { }
    public void WhisperModeFpsNotification(int Fps) { }
    public void PassiveCoolingMode(bool Disabled) { }
    public void UpdateFanCurveSetting(FanCurveSetting Setting) { }
    public void BatteryStateNotification(BatteryState CurrentState) { }
    public void OsdNotification(OsdType Type, int Status) { }
    public void DisplayModeCallback(DisplayMode Mode, bool Current) { }

    public void SysMonitorNotification(SystemMonitorData Data)
    {
        int n = Interlocked.Increment(ref _notifications);
        if (_abortAt > 0 && n == _abortAt && Channel != null)
        {
            IClientChannel ch = Channel;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { ch.Abort(); } catch { }
            });
        }
    }
}

internal static class Program
{
    private const string DefaultAddress = "ws://localhost:58594/UniwillService";

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    private static int ServicePid()
    {
        Process[] p = Process.GetProcessesByName("UniwillService");
        return p.Length == 0 ? 0 : p[0].Id;
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        string mode = args.Length > 0 ? args[0] : "abort";

        if (mode == "watch")
        {
            return Watch(int.Parse(args[1]), int.Parse(args[2]));
        }

        if (mode == "read")
        {
            return ReadProbe(args.Length > 1 ? args[1] : DefaultAddress);
        }

        if (mode == "stopmon")
        {
            return StopMon(args.Length > 1 ? args[1] : DefaultAddress);
        }

        bool selfKill = mode == "kill";
        bool freeze = mode == "freeze";
        bool race = mode == "race";
        int threshold = args.Length > 4 ? int.Parse(args[4]) : 3;
        string address = args.Length > 1 ? args[1] : DefaultAddress;
        int holdMs = args.Length > 2 ? int.Parse(args[2]) : 1500;
        int watchSec = args.Length > 3 ? int.Parse(args[3]) : 75;

        int pidBefore = ServicePid();
        Console.WriteLine("service pid before : " + pidBefore);
        if (pidBefore == 0)
        {
            Console.WriteLine("service not running");
            return 2;
        }

        Callback cb = new Callback();
        NetHttpBinding binding = new NetHttpBinding();
        binding.Security.Mode = BasicHttpSecurityMode.None;
        binding.MaxBufferPoolSize = int.MaxValue;
        binding.MaxBufferSize = int.MaxValue;
        binding.MaxReceivedMessageSize = int.MaxValue;
        binding.OpenTimeout = TimeSpan.FromSeconds(10);
        binding.SendTimeout = TimeSpan.FromSeconds(10);
        binding.ReceiveTimeout = TimeSpan.FromSeconds(10);

        IUniwillService proxy;

        try
        {
            DuplexChannelFactory<IUniwillService> factory = new DuplexChannelFactory<IUniwillService>(
                new InstanceContext(cb), binding, new EndpointAddress(address));
            proxy = factory.CreateChannel();

            SysMonType[] all = (SysMonType[])Enum.GetValues(typeof(SysMonType));
            bool ok = proxy.SysMonitorSubscribe(new List<SysMonType>(all));
            Console.WriteLine("sysmon subscribe   : " + ok + " (" + all.Length + " types)");
            if (!ok)
            {
                ((IClientChannel)proxy).Abort();
                return 2;
            }

            Thread.Sleep(holdMs);
            Console.WriteLine("notifications held : " + cb.Notifications);

            if (race)
            {
                cb.Channel = (IClientChannel)proxy;
                cb.ArmAbort(threshold);
                Console.WriteLine("race armed         : abort on notification #" + threshold);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("connect/subscribe failed: " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }

        if (selfKill)
        {
            Console.WriteLine("self kill at       : " + DateTime.Now.ToString("HH:mm:ss.fff"));
            Console.Out.Flush();
            Process.GetCurrentProcess().Kill();
            Thread.Sleep(5000);
            return 3;
        }

        if (freeze)
        {
            Console.WriteLine("freezing at        : " + DateTime.Now.ToString("HH:mm:ss.fff") + " pid=" + Process.GetCurrentProcess().Id);
            Console.Out.Flush();
            NtSuspendProcess(Process.GetCurrentProcess().Handle);
            Thread.Sleep(Timeout.Infinite);
            return 3;
        }

        if (race)
        {
            Console.WriteLine("race started at    : " + DateTime.Now.ToString("HH:mm:ss.fff"));
        }
        else
        {
            ((IClientChannel)proxy).Abort();
            Console.WriteLine("channel aborted at : " + DateTime.Now.ToString("HH:mm:ss.fff"));
        }

        int pidAfter = pidBefore;
        int goneAt = -1;
        string state = "alive";

        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < watchSec)
        {
            Thread.Sleep(250);
            int p = ServicePid();
            if (p == 0)
            {
                if (goneAt < 0)
                {
                    goneAt = (int)sw.Elapsed.TotalSeconds;
                    state = "crashed";
                    Console.WriteLine("service gone at    : +" + goneAt + "s");
                }
            }
            else if (goneAt >= 0 && p != pidBefore)
            {
                state = "restarted";
                Console.WriteLine("service back at    : +" + (int)sw.Elapsed.TotalSeconds + "s pid=" + p);
                break;
            }
        }

        Console.WriteLine("result             : " + state + " pid=" + ServicePid());
        return state == "alive" ? 1 : 0;
    }

    private static int ReadProbe(string address)
    {
        NetHttpBinding binding = new NetHttpBinding();
        binding.Security.Mode = BasicHttpSecurityMode.None;
        binding.MaxBufferPoolSize = int.MaxValue;
        binding.MaxBufferSize = int.MaxValue;
        binding.MaxReceivedMessageSize = int.MaxValue;
        binding.OpenTimeout = TimeSpan.FromSeconds(10);
        binding.SendTimeout = TimeSpan.FromSeconds(10);
        binding.ReceiveTimeout = TimeSpan.FromSeconds(10);

        try
        {
            DuplexChannelFactory<IUniwillService> factory = new DuplexChannelFactory<IUniwillService>(
                new InstanceContext(new Callback()), binding, new EndpointAddress(address));
            IUniwillService proxy = factory.CreateChannel();

            int features = proxy.GetSupportedFeatures().Count;
            int charge = proxy.GetBatteryChargingLevel();
            PerformanceState state = proxy.GetCurrentState();

            Console.WriteLine("read ok   : features=" + features + " charge=" + charge + " state=" + state);
            ((IClientChannel)proxy).Close();
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("read fail : " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    // StopMonitoring is a vendor-wide switch, not a per-session one: any client calling it
    // stops the push for every other subscriber. The gates use this to reproduce that fault.
    private static int StopMon(string address)
    {
        NetHttpBinding binding = new NetHttpBinding();
        binding.Security.Mode = BasicHttpSecurityMode.None;
        binding.OpenTimeout = TimeSpan.FromSeconds(10);
        binding.SendTimeout = TimeSpan.FromSeconds(10);
        binding.ReceiveTimeout = TimeSpan.FromSeconds(10);

        try
        {
            DuplexChannelFactory<IUniwillService> factory = new DuplexChannelFactory<IUniwillService>(
                new InstanceContext(new Callback()), binding, new EndpointAddress(address));
            IUniwillService proxy = factory.CreateChannel();
            proxy.StopMonitoring();
            Console.WriteLine("stopmon ok: monitoring stopped for every subscriber");
            // A vendor notification can arrive between the call returning and the close; abort
            // instead of failing the fault injection on that benign channel race.
            try { ((IClientChannel)proxy).Close(); }
            catch { ((IClientChannel)proxy).Abort(); }
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("stopmon fail : " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    private static int Watch(int expectedPid, int watchSec)
    {
        Console.WriteLine("watch start        : " + DateTime.Now.ToString("HH:mm:ss.fff") + " pid=" + expectedPid);
        Stopwatch sw = Stopwatch.StartNew();
        bool gone = false;

        while (sw.Elapsed.TotalSeconds < watchSec)
        {
            Thread.Sleep(250);
            int p = ServicePid();
            if (p == 0 && !gone)
            {
                gone = true;
                Console.WriteLine("SERVICE GONE       : +" + (int)sw.Elapsed.TotalSeconds + "s");
            }
            else if (p != 0 && gone)
            {
                Console.WriteLine("SERVICE BACK       : +" + (int)sw.Elapsed.TotalSeconds + "s pid=" + p);
                return 0;
            }
        }

        if (gone)
        {
            Console.WriteLine("still down after   : " + watchSec + "s");
            return 0;
        }

        Console.WriteLine("service stayed alive for " + watchSec + "s");
        return 1;
    }
}
