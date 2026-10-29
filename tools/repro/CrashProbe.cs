using System;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using IntelSDK;
using WCFService;

internal sealed class ThrowingCallback : IUniwillServiceCallback
{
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
        throw new WebSocketException(WebSocketError.InvalidState,
            "simulated: websocket aborted while a notification was in flight");
    }
}

internal static class Program
{
    private const string HostType = "WCFService.WCFUniwillService";
    private const string CallbackField = "_HWhWT3oLLIz9GDGDwG9fH14ovEbA";
    private const string MonitorHandler = "_N8ak4psuC1TdRXu15XRFTphwloC";

    private static int JitCheck(string assemblyPath)
    {
        Assembly asm = Assembly.LoadFrom(assemblyPath);
        int ok = 0;
        int bad = 0;

        foreach (Type type in asm.GetTypes())
        {
            if (type.FullName == null || !type.FullName.StartsWith("WCFService.", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (method.IsAbstract || method.GetMethodBody() == null)
                {
                    continue;
                }

                try
                {
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    ok++;
                }
                catch (Exception ex)
                {
                    bad++;
                    Console.WriteLine("jit fail  : " + type.FullName + "::" + method.Name + " -> " + ex.GetType().Name);
                }
            }
        }

        Console.WriteLine("jit       : " + ok + " ok, " + bad + " failed");
        return bad == 0 ? 0 : 1;
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        string assemblyPath = args.Length > 0 ? args[0] : "UniwillService.exe";

        if (assemblyPath == "--jit")
        {
            return JitCheck("UniwillService.exe");
        }

        Assembly asm = Assembly.LoadFrom(assemblyPath);
        Type host = asm.GetType(HostType, true);

        object instance = FormatterServices.GetUninitializedObject(host);

        FieldInfo field = host.GetField(CallbackField,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field == null)
        {
            Console.WriteLine("field not found: " + CallbackField);
            return 2;
        }

        field.SetValue(instance, new ThrowingCallback());

        MethodInfo handler = null;
        foreach (MethodInfo m in host.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (m.Name == MonitorHandler)
            {
                handler = m;
                break;
            }
        }

        if (handler == null)
        {
            Console.WriteLine("handler not found: " + MonitorHandler);
            return 2;
        }

        Console.WriteLine("assembly  : " + asm.FullName);
        Console.WriteLine("handler   : " + handler.Name + " params=" + handler.GetParameters().Length);

        try
        {
            object[] argv = new object[handler.GetParameters().Length];
            handler.Invoke(instance, argv);
            Console.WriteLine("result    : contained");
            return 0;
        }
        catch (TargetInvocationException tie)
        {
            Exception inner = tie.InnerException;
            Console.WriteLine("result    : escaped");
            Console.WriteLine("exception : " + (inner == null ? "(none)" : inner.GetType().FullName));
            Console.WriteLine("message   : " + (inner == null ? "" : inner.Message));
            return 1;
        }
    }
}
