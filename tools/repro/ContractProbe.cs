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

    private static int CpuFieldCount(ProbeCallback cb)
    {
        lock (cb.Last)
        {
            SystemMonitorData cpu;
            if (cb.Last.TryGetValue(SysMonType.Cpu, out cpu) && cpu.Data != null) return cpu.Data.Count;
        }
        return 0;
    }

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
            if (mode == "watchcpu")
            {
                for (int i = 1; i <= 30; i++)
                {
                    Thread.Sleep(1000);
                    string sample = "";
                    lock (cb.Last)
                    {
                        SystemMonitorData cpu;
                        if (cb.Last.TryGetValue(SysMonType.Cpu, out cpu) && cpu.Data != null)
                        {
                            foreach (KeyValuePair<string, string> pair in cpu.Data) sample += " " + pair.Key + "=" + pair.Value;
                        }
                    }
                    Console.WriteLine("t=" + i + "s cpu=" + sample.Trim());
                }
            }
            else if (mode == "keys")
            {
                for (int i = 1; i <= 4; i++)
                {
                    Thread.Sleep(4000);
                    string error = null;
                    try { proxy.GetCurrentKeyStates(); } catch (Exception ex) { error = ex.GetType().Name; }
                    Thread.Sleep(1000);
                    Console.WriteLine("keys round " + i + " at ~" + (i * 5) + "s error=" + (error ?? "-") + " cpuFields=" + CpuFieldCount(cb));
                }
            }
            else if (mode == "bisect")
            {
                Thread.Sleep(4000);
                Console.WriteLine("step 0 cpuFields=" + CpuFieldCount(cb));
                List<string> names = new List<string>();
                List<Action> calls = new List<Action>();
                calls.Add(delegate { proxy.GetSupportedFeatures(); }); names.Add("features");
                calls.Add(delegate { proxy.GetCurrentState(); }); names.Add("state");
                calls.Add(delegate { proxy.GetCurrentProfiles(); }); names.Add("profiles");
                calls.Add(delegate { proxy.GetBatteryChargingLevel(); proxy.GetBatteryMode(); }); names.Add("battery");
                calls.Add(delegate { proxy.GetWhisperModeType(); proxy.GetWhisperModeFps(); }); names.Add("whisper");
                calls.Add(delegate { proxy.GetCurrentKeyStates(); }); names.Add("keys");
                calls.Add(delegate { proxy.GetSavedDisplayModes(); }); names.Add("displayModes");
                calls.Add(delegate { proxy.GetCurrentKeyboardLedProfile(); }); names.Add("keyboard");
                calls.Add(delegate { proxy.GetIdleTimerValue(); }); names.Add("keyboardIdle");
                calls.Add(delegate { proxy.GetCurrentLightbarProfile(); }); names.Add("lightbar");
                calls.Add(delegate { proxy.GetLightBarIdleTimerValue(); }); names.Add("lightbarIdle");
                calls.Add(delegate { proxy.GetProjectAuroraState(); }); names.Add("aurora");
                calls.Add(delegate { proxy.RestoreFanCurve(1, FanType.Cpu, true); }); names.Add("fanCurve");

                for (int i = 0; i < calls.Count; i++)
                {
                    string error = null;
                    try { calls[i](); } catch (Exception ex) { error = ex.GetType().Name; }
                    Thread.Sleep(4000);
                    int count = CpuFieldCount(cb);
                    string sample = "";
                    lock (cb.Last)
                    {
                        SystemMonitorData cpu;
                        if (cb.Last.TryGetValue(SysMonType.Cpu, out cpu) && cpu.Data != null)
                        {
                            foreach (KeyValuePair<string, string> pair in cpu.Data) sample += " " + pair.Key + "=" + pair.Value;
                        }
                    }
                    Console.WriteLine("step " + (i + 1) + " " + names[i] + " error=" + (error ?? "-") + " cpuFields=" + count + sample);
                    if (count > 0) break;
                }
            }
            else if (mode == "resub")
            {
                DateTime end = DateTime.UtcNow.AddSeconds(seconds);
                while (DateTime.UtcNow < end)
                {
                    Thread.Sleep(3000);
                    bool again = proxy.SysMonitorSubscribe(new List<SysMonType>(all));
                    int cpuFields = 0;
                    lock (cb.Last)
                    {
                        SystemMonitorData cpu;
                        if (cb.Last.TryGetValue(SysMonType.Cpu, out cpu) && cpu.Data != null) cpuFields = cpu.Data.Count;
                    }
                    Console.WriteLine("resub=" + again + " cpuFields=" + cpuFields + " notifications=" + cb.Notifications);
                }
            }
            else
            {
                Thread.Sleep(seconds * 1000);
            }

            Console.WriteLine("notifications=" + cb.Notifications);
            lock (cb.Last)
            {
                foreach (KeyValuePair<SysMonType, SystemMonitorData> kv in cb.Last)
                {
                    string sample = "";
                    foreach (KeyValuePair<string, string> d in kv.Value.Data)
                    {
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
