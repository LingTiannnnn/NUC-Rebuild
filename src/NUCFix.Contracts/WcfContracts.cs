using System;
using System.Collections.Generic;
using System.ServiceModel;
using IntelSDK;

// CLR namespace, interface names, operation names and IsOneWay flags must match the vendor
// assembly: WCF derives contract name, namespace and message actions from them.
namespace WCFService
{
    [ServiceContract]
    public interface IUniwillServiceCallback
    {
        [OperationContract(IsOneWay = true)] void IdleTimerNotification(int AcSeconds, int DcSeconds);
        [OperationContract(IsOneWay = true)] void LightBarIdleTimerNotification(int AcSeconds, int DcSeconds);
        [OperationContract(IsOneWay = true)] void EnableKeyboardLedsNotification(bool Enable);
        [OperationContract(IsOneWay = true)] void ProjectAuroraStateNotification(bool Enable);
        [OperationContract(IsOneWay = true)] void CurrentKeyboardLedProfileNotification(KeyboardLedProfile CurrentProfile);
        [OperationContract(IsOneWay = true)] void KeyboardBrightnessNotification(int Ac, int Dc);
        [OperationContract(IsOneWay = true)] void CurrentLightbarProfileNotification(LightbarProfile CurrentProfile);
        [OperationContract(IsOneWay = true)] void KeyStateNotification(KeyState State);
        [OperationContract(IsOneWay = true)] void CurrentProfile(ProfileIndex Index);
        [OperationContract(IsOneWay = true)] void ProfileSetting(PerformanceProfile Profile);
        [OperationContract(IsOneWay = true)] void BenchmarkMode(bool On);
        [OperationContract(IsOneWay = true)] void WhisperModeTypeNotification(WhisperModeType Type);
        [OperationContract(IsOneWay = true)] void WhisperModeFpsNotification(int Fps);
        [OperationContract(IsOneWay = true)] void PassiveCoolingMode(bool Disabled);
        [OperationContract(IsOneWay = true)] void UpdateFanCurveSetting(FanCurveSetting Setting);
        [OperationContract(IsOneWay = true)] void BatteryStateNotification(BatteryState CurrentState);
        [OperationContract(IsOneWay = true)] void OsdNotification(OsdType Type, int Status);
        [OperationContract(IsOneWay = true)] void DisplayModeCallback(DisplayMode Mode, bool Current);
        [OperationContract(IsOneWay = true)] void SysMonitorNotification(SystemMonitorData Data);
    }

    [ServiceContract(SessionMode = SessionMode.Required, CallbackContract = typeof(IUniwillServiceCallback))]
    public interface IUniwillService
    {
        [OperationContract] List<Feature> GetSupportedFeatures();
        [OperationContract(IsOneWay = true)] void SetIdleTimerValue(int Seconds, bool Ac);
        [OperationContract] Tuple<int, int> GetIdleTimerValue();
        [OperationContract(IsOneWay = true)] void SetLightBarIdleTimerValue(int Seconds, bool Ac);
        [OperationContract] Tuple<int, int> GetLightBarIdleTimerValue();
        [OperationContract(IsOneWay = true)] void EnableKeyboardLeds(bool Enable);
        [OperationContract(IsOneWay = true)] void EnableProjectAurora(bool Enable);
        [OperationContract] bool GetProjectAuroraState();
        [OperationContract] bool GetProjectAuroraInstalled();
        [OperationContract(IsOneWay = true)] void SetKeyboardBrightness(int Brightness, bool Ac);
        [OperationContract] Tuple<int, int> GetKeyboardBrightness();
        [OperationContract(IsOneWay = true)] void ApplyKeyboardLedProfile(KeyboardLedProfile Profile);
        [OperationContract] KeyboardLedProfile GetCurrentKeyboardLedProfile();
        [OperationContract] RGBKeyboardCapabilities GetSupportedCapabilities();
        [OperationContract(IsOneWay = true)] void SetLightbarProfile(LightbarProfile Profile);
        [OperationContract] LightbarProfile GetCurrentLightbarProfile();
        [OperationContract(IsOneWay = true)] void EnableKey(KeyState State);
        [OperationContract] List<KeyState> GetCurrentKeyStates();
        [OperationContract] List<PerformanceProfile> GetDefaultProfiles();
        [OperationContract] ProfileIndex GetDefaultProfile();
        [OperationContract] List<PerformanceProfile> GetCurrentProfiles();
        [OperationContract] PerformanceState GetCurrentState();
        [OperationContract(IsOneWay = true)] void ApplyProfile(ProfileIndex Index);
        [OperationContract(IsOneWay = true)] void UpdateProfile(ProfileIndex Index, PerformanceMode Ac, PerformanceMode Dc);
        [OperationContract] WhisperModeType GetWhisperModeType();
        [OperationContract(IsOneWay = true)] void SetWhisperModeType(WhisperModeType Type);
        [OperationContract] int GetWhisperModeFps();
        [OperationContract(IsOneWay = true)] void SetWhisperModeFps(int Fps);
        [OperationContract(IsOneWay = true)] void ApplyBenchmarkMode(bool On);
        [OperationContract(IsOneWay = true)] void DisablePassiveCoolingMode(bool Disable);
        [OperationContract] FanCurveSetting GetFanCurve(int FanMode, FanType TableType, bool AC);
        [OperationContract(IsOneWay = true)] void SetFanTable(int FanMode, FanType TableType, bool AC, FanTable Table);
        [OperationContract] FanCurveSetting RestoreFanCurve(int FanMode, FanType TableType, bool AC);
        [OperationContract] int GetBatteryChargingLevel();
        [OperationContract(IsOneWay = true)] void SetBatteryChargingLevel(int Level);
        [OperationContract(IsOneWay = true)] void SetBatteryMode(BatteryMode NewMode);
        [OperationContract] BatteryMode GetBatteryMode();
        [OperationContract] Tuple<bool, bool> GetBatteryState();
        [OperationContract] int SetDGpuTargetTemperature(int Temperature);
        [OperationContract] bool EnableOnScreenDisplay(bool Enable);
        [OperationContract] bool EnableDisplay(bool Enable);
        [OperationContract] bool EnableDisplayModeManagement(bool Enable);
        [OperationContract] List<DisplayMode> GetSavedDisplayModes();
        [OperationContract(IsOneWay = true)] void GetCurrentDisplayMode();
        [OperationContract(IsOneWay = true)] void SetDisplayMode(int Index);
        [OperationContract(IsOneWay = true)] void UpdateDisplayMode(DisplayMode Mode);
        [OperationContract(IsOneWay = true)] void RecoverDisplayMode(int Index);
        [OperationContract] bool SysMonitorSubscribe(List<SysMonType> Types);
        [OperationContract] bool StopMonitoring();
    }
}
