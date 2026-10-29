using System.Collections.Generic;

// Namespaces and type shapes must match the vendor assembly exactly: these DTOs carry no
// serialization attributes, so DataContractSerializer derives the wire namespace from the CLR
// namespace. Moving them into NUCFix.* would change the contract and break deserialization.
namespace IntelSDK
{
    public enum IntelPlatformType { UNKNOWN = 0, KC = 1, RC = 2, AC = 3 }

    public enum FeatureType
    {
        Error = -1,
        Updates = 0,
        ChassisLed = 1,
        KeyboardLedSingleColor = 2,
        KeyboardLedIndividualKeyControl = 3,
        LightbarSingleColor = 4,
        LightbarMultiColor = 5,
        CpuPowerMode = 6,
        dGpuPoewrMode = 7,
        FanPowerMode = 8,
        SystemMonitor = 9,
        DisplaySettings = 10,
        KeyWinLock = 11,
        KeyFnLock = 12,
        KeyNumPad = 13,
        KeyOSD = 14,
        NucWakeSleepSettings = 15,
        UserPresence = 16,
        BatteryChargeLimit = 17,
        TrackpadEnable = 18,
        IntelligentCollab = 19,
        AudioTuning = 20,
        BatteryChargeRate = 21,
        WhisperMode = 22,
        UserPresenceCst = 23
    }

    public enum FeatureInterfaceType { Error = -1, Wmi = 0, Mmio = 1, Arduino = 2, Usb = 3, OdmSdk = 4, Nss = 5, Alexa = 6 }

    public enum RGBKeyboardCapabilities { UNKNOWN = 0, KEY85 = 1, KEY86 = 2, KEY87 = 3, KEY88 = 4 }

    public enum RGBKeyboardEffect
    {
        Monocolor = 0,
        Breathing = 1,
        Wave = 2,
        Reactive = 3,
        Rainbow = 4,
        Ripple = 5,
        Raindrop = 6,
        Marquee = 7,
        Aurora = 8,
        Spark = 9,
        Music = 10,
        UserMode = 11,
        GamingMode = 12
    }

    public enum RGBKeyboardDirection { None = 0, Right = 1, Left = 2, Up = 3, Down = 4, Auto = 5, PressAnyKey = 6 }

    public enum LightBarEffect { Monocolor = 0, Rainbow = 1 }

    public enum KeyType { WinKey = 0, FnKey = 1, NumPad = 2, DisableTouchPadToggle = 3 }

    public enum ProfileIndex { Performance = 1, Balanced = 2, BatterySaver = 3 }

    public enum FanType { Cpu = 0, Gpu = 1 }

    public enum BatteryMode { AcMode = 0, Custom = 1, BestBattery = 2 }

    public enum BatteryState { TimeAt100Elapsed = 0, ErmTimeThresholdReached = 1 }

    public enum OsdType
    {
        PerformanceMode = 0,
        AirplaneMode = 1,
        TouchpadOn = 2,
        FnLock = 3,
        NumPad = 4,
        CapsLock = 5,
        WindowsKeyLock = 6,
        PowerAdapter = 7,
        MicrophoneMute = 8,
        RGBKeyboardBrightness = 9,
        DisableTouchpadToggle = 10
    }

    public enum DisplayModeType { Standard = 0, Gaming = 1, Video = 2, Reading = 3, Custom = 4 }

    public enum SysMonType
    {
        Cpu = 0,
        Memory = 1,
        dGpu = 2,
        dGpu_basic = 3,
        iGpu = 4,
        Network = 5,
        Battery = 6,
        HwFuelGauge = 7,
        Storage = 8,
        Fan = 9,
        SystemInfo = 10
    }

    public enum WhisperModeType { Off = 0, Quieter = 1, Quiet = 2, Balanced = 3 }

    public struct RGB
    {
        public byte R;
        public byte G;
        public byte B;
    }

    public class Feature
    {
        public FeatureType Type { get; set; }
        public List<FeatureInterfaceType> SupportedInterfaces { get; set; }
        public int PriorityLevel { get; set; }
        public int Index { get; set; }
    }

    public class SystemMonitorData
    {
        public SysMonType DataType { get; set; }
        public Dictionary<string, string> Data { get; set; }
    }

    public class PerformanceState
    {
        public ProfileIndex SelectedProfileIndex { get; set; }
        public bool BenchmarkMode { get; set; }
        public bool PassiveCooling { get; set; }
    }

    public class PerformanceMode
    {
        public int CpuMode { get; set; }
        public int DGpuMode { get; set; }
        public int FanMode { get; set; }
    }

    public class PerformanceProfile
    {
        public ProfileIndex Index { get; set; }
        public PerformanceMode Ac { get; set; }
        public PerformanceMode Dc { get; set; }
    }

    public class FanTable
    {
        public int Id { get; set; }
        public int UpT { get; set; }
        public int DownT { get; set; }
        public int Duty { get; set; }
        public int PreTime { get; set; }
        public int PostTime { get; set; }
    }

    public class FanCurveSetting
    {
        public int FanMode { get; set; }
        public FanType TableType { get; set; }
        public bool AC { get; set; }
        public List<FanTable> FanCurve { get; set; }
    }

    public class KeyboardLedProfile
    {
        public RGBKeyboardEffect Effect;
        public int ColorLength;
        public RGB[] Color;
        public RGB[] KeyColor;
        public int Speed;
        public int Brightness_AC;
        public int Brightness_DC;
        public RGBKeyboardDirection Direction;
    }

    public class LightbarSetting
    {
        public LightBarEffect Effect { get; set; }
        public int R_Brightness { get; set; }
        public int G_Brightness { get; set; }
        public int B_Brightness { get; set; }
    }

    public class LightbarProfile
    {
        public LightbarSetting AcSetting;
        public LightbarSetting DcSetting;
        public bool BreathingEnable;
    }

    public class KeyState
    {
        public KeyType Type { get; set; }
        public bool State { get; set; }
    }

    public class DisplayMode
    {
        public int Index { get; set; }
        public DisplayModeType Type { get; set; }
        public int BrightnessAC { get; set; }
        public int BrightnessDC { get; set; }
        public float Contrast { get; set; }
        public int ColorTemp { get; set; }
        public int Red { get; set; }
        public int Green { get; set; }
        public int Blue { get; set; }
    }
}
