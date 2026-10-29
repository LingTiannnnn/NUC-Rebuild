using System;
using System.Collections.Generic;
using System.ServiceModel;
using System.Threading;
using IntelSDK;
using WCFService;

internal sealed class ProbeCallback : IUniwillServiceCallback
{
    private int _notifications;
    private readonly Dictionary<SysMonType, SystemMonitorData> _last = new Dictionary<SysMonType, SystemMonitorData>();

    public int Notifications { get { return _notifications; } }

    public Dictionary<SysMonType, SystemMonitorData> Last { get { return _last; } }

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
        Interlocked.Increment(ref _notifications);
        lock (_last) _last[Data.DataType] = Data;
    }
}

internal static class Program
{
    private const string DefaultAddress = "ws://localhost:58594/UniwillService";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        string mode = args.Length > 0 ? args[0] : "read";
        string address = args.Length > 1 ? args[1] : DefaultAddress;

        ProbeCallback cb = new ProbeCallback();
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
                new InstanceContext(cb), binding, new EndpointAddress(address));
            IUniwillService proxy = factory.CreateChannel();

            List<Feature> features = proxy.GetSupportedFeatures();
            PerformanceState state = proxy.GetCurrentState();
            int charge = proxy.GetBatteryChargingLevel();
            Console.WriteLine("features=" + features.Count + " state=" + state.SelectedProfileIndex +
                " benchmark=" + state.BenchmarkMode + " charge=" + charge);

            if (mode == "read")
            {
                ((IClientChannel)proxy).Close();
                return 0;
            }

            SysMonType[] all = (SysMonType[])Enum.GetValues(typeof(SysMonType));
            bool ok = proxy.SysMonitorSubscribe(new List<SysMonType>(all));
            Console.WriteLine("subscribe=" + ok + " types=" + all.Length);

            int seconds = args.Length > 2 ? int.Parse(args[2]) : 5;
            Thread.Sleep(seconds * 1000);

            Console.WriteLine("notifications=" + cb.Notifications);
            lock (cb.Last)
            {
                foreach (KeyValuePair<SysMonType, SystemMonitorData> kv in cb.Last)
                {
                    string sample = "";
                    int n = 0;
                    foreach (KeyValuePair<string, string> d in kv.Value.Data)
                    {
                        if (n++ == 3) break;
                        sample += " " + d.Key + "=" + d.Value;
                    }
                    Console.WriteLine("  " + kv.Key + " fields=" + kv.Value.Data.Count + sample);
                }
            }

            bool stopped = proxy.StopMonitoring();
            Console.WriteLine("stop=" + stopped);
            ((IClientChannel)proxy).Close();
            return cb.Notifications > 0 ? 0 : 3;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }
}
