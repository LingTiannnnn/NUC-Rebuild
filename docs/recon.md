# P0 取证报告

## 环境

| 项 | 值 |
|---|---|
| 主机 | NUC-LINGTIAN |
| 系统 | Windows 10 IoT Enterprise LTSC 10.0.19045 |
| 架构 | x64 |
| 构建工具 | .NET Framework 自带 `csc.exe`（C# 5） |
| IDE / dotnet SDK | 无 |

## 服务与驱动包

```
SERVICE_NAME        UniwillService
TYPE                WIN32_OWN_PROCESS
START_TYPE          AUTO_START
SERVICE_START_NAME  LocalSystem
BINARY_PATH_NAME    C:\Windows\System32\UniwillService\UniwillService.exe
FAILURE_ACTIONS     重启 × 3，各 60 秒后
```

`UniwillService.inf` 关键行：

```
DriverVer    = 05/27/2022,1.0.3.11
CatalogFile  = UniwillService.cat
PnpLockDown  = 1
Class        = Extension
ClassGuid    = {e2f84ce7-8efa-411c-aa69-97454ca4cb57}
ServiceBinary = %11%\UniwillService\UniwillService.exe
```

即 `%11%` 展开为 `C:\Windows\System32`，服务二进制位于 `System32\UniwillService\` 而不是 `drivers\`。

设备：

```
实例 ID        ACPI\INOU0000\0
状态           已启动
基础驱动       oem46.inf  原始名 uwacpidriver.inf  版本 10/13/2021 8.56.35.536
扩展驱动       oem47.inf  原始名 uniwillservice.inf 版本 05/27/2022 1.0.3.11
签名者         Microsoft Windows Hardware Compatibility Publisher
```

驱动包源目录：`C:\Program Files\UniwillService\`，含 `ACPIDriver\` 与 `UniwillService\` 两个子包，附带 `devcon.exe` 与安装/卸载批处理。

## 硬链接关系（关键）

`System32\UniwillService\` 下的二进制与 `C:\Windows\System32\DriverStore\FileRepository\uniwillservice.inf_amd64_98f8981abf71cc43\` 是**同一份数据**（链接计数 2）。

直接原地写文件会同时改掉驱动存储中的副本，且让 `uniwillservice.cat` 与原包不再匹配。由此确定补丁落位方式：

- 不原地写。先写入暂存文件，校验后以「替换目录项」的方式落位（重命名/`MoveFileEx` 替换）。
- 替换后 DriverStore 副本保持原始字节，成为权威还原源。
- `.cat` 与 System32 侧不再匹配；用户态服务启动不校验目录签名，该不匹配只影响驱动重装、SFC、Windows Update 等路径。这些路径已在还原与守卫设计中覆盖。

## WCF 接口

绑定为 `NetHttpBinding`（含 WebSockets），由 `ServiceHost` 自托管，经 http.sys 注册，因此不出现在服务进程的 TCP 连接表里。

| 端点 | 契约 | 操作数 |
|---|---|---|
| `http://+:58594/UniwillService/` | `IUniwillService` / 回调 `IUniwillServiceCallback` | 41 / 19 |
| `http://+:58594/UniwillConsoleService/` | `IUniwillConsoleService` / 回调 `IUniwillConsoleServiceCallback` | 8 / 9 |
| `http://+:58594/UniwillConsoleShellService/` | `IUniwillConsoleShellService` | 1 |

端点地址在程序集内以字符串加密形式存在，运行时解密后由 `_wRDupZh4bZZAWcRFidjfZukPSBc` 构造函数装配。本次地址由 http.sys 的注册状态读出，未依赖解密。

契约覆盖面：性能档位、风扇曲线、键盘与灯条、电池充电、显示模式与色彩、Whisper Mode、Benchmark、OSD、系统监控订阅。`IUniwillService` 中与监控相关的操作是 `SysMonitorSubscribe(List<SysMonType>)` 与 `StopMonitoring()`。

## 崩溃点（IL 证据）

`WCFUniwillService::_N8ak4psuC1TdRXu15XRFTphwloC`，实例方法，单参数 `SystemMonitorData`（IL 中 `ldarg.1` 即数据）。

```il
  IL_0000 ldarg.0
  IL_0001 ldfld  WCFService.WCFUniwillService::_HWhWT3oLLIz9GDGDwG9fH14ovEbA
  IL_0006 dup
  IL_0007 brtrue.s -> IL_000B
  IL_0009 pop
  IL_000A ret
  IL_000B ldarg.1
  IL_000C callvirt WCFService.IUniwillServiceCallback::SysMonitorNotification(SystemMonitorData)
  IL_0011 ret
```

- 该方法由 `IntelSDK` 的 `SysMonitorNotificationEvent` 触发，`add_` / `remove_` 的 IL 中可见对应委托构造。
- 方法内**没有任何异常处理器**。客户端断开后通道失效，`callvirt` 在被 SDK 回调线程上调起时抛 `WebSocketException` / `CommunicationException`，异常逃逸导致进程终止。
- 现存的自我修复只是 SCM 的失败重启：中断约 60 秒，期间硬件策略不可控。

同类未保护的回调转发点（结构相同，均为 `ldfld` 字段判空后直接 `callvirt`）：

```
WCFUniwillService::_tY6On5UfFYDM3wUrayFNvtiG4XD   -> IUniwillServiceCallback::DisplayModeCallback
WCFUniwillConsoleService::_RZNnpnDtxHo1Hm6cGpWKC9HiIuO -> KeyboardIdleTimerNotification
WCFUniwillConsoleService::_f05VHCFlICpk7ttW2vAnQAMWzID -> LightBarIdleTimerNotification
WCFUniwillConsoleService::_0e7JI6wWwqFByFWzAdpoFIKaSTl -> DisplayOffNotification
WCFUniwillConsoleService::_BFJzpky8g01AilRtw9YHJZ9BWqE -> DisplayApplyColorNotification
WCFUniwillConsoleService::_Cn31YKxB2GBGb9olQDTy3BMYgio -> ConsoleKeyLockNotification
WCFUniwillConsoleService::_wlWZNrW9WrPuq9s7btSE4t5FjHK -> ConsoleQueryKeyStatusNotification
WCFUniwillConsoleService::_WQewd3WNXDcmOTFKrMBD8ENHTMO -> ConsoleSetWhisperModeNotification
WCFUniwillConsoleService::_Ok77WZC1KTIBuEdFa97hYZCYdvX -> ConsoleSetWhisperModeFpsNotification
WCFUniwillConsoleService::_OGKyMT4qcSt7DHYQ6TRtVn5fjOi -> ConsoleRegisterWhisperModeStateChangedNotification
```

全程序集共有 140 个异常处理器，说明代码并非全无保护，遗漏的是回调转发这一层。

### 覆盖面

`WCFUniwillService` 在初始化时把 19 个 IntelSDK 事件全部转接到 WCF 回调：

```
DisplayModeEvent              -> DisplayModeCallback
SysMonitorNotificationEvent   -> SysMonitorNotification
KeyStateNotificationEvent     -> KeyStateNotification
CurrentProfileEvent           -> CurrentProfile
ProfileSettingEvent           -> ProfileSetting
UpdateFanCurveSettingEvent    -> UpdateFanCurveSetting
BatteryStateEvent             -> BatteryStateNotification
KeyboardBrightnessNotificationEvent -> KeyboardBrightnessNotification
CurrentKeyboardLedProfileNotificationEvent -> CurrentKeyboardLedProfileNotification
EnableKeyboardLedsNotificationEvent -> EnableKeyboardLedsNotification
ProjectAuroraStateNotificationEvent -> ProjectAuroraStateNotification
OsdNotificationEvent          -> OsdNotification
IdleTimerNotificationEvent    -> IdleTimerNotification
LightBarIdleTimerNotificationEvent -> LightBarIdleTimerNotification
BenchmarkModeEvent            -> BenchmarkMode
WhisperModeTypeEvent          -> WhisperModeTypeNotification
WhisperModeFpsEvent           -> WhisperModeFpsNotification
PassiveCoolingModeEvent       -> PassiveCoolingMode
CurrentLightbarProfileNotificationEvent -> CurrentLightbarProfileNotification
```

这些事件由 Intel SDK / ACPI 侧触发，不在 WCF 调度线程上，因此每一处都是同一个崩溃模式。

结论：崩溃不是「一条已知路径 + 可能还有一条」，而是**同一模式覆盖整个回调转发层**。补丁不能只修 `SysMonitorNotification`，否则只是把崩溃点从监控转到下一个事件。`WCFUniwillConsoleService` 的 9 个转发点由计时器与 UWManager 事件驱动，签名形态（`Object, EventArgs`）表明同样落在线程池线程上，按同一模式处理。

## 复现

历史崩溃记录（Application 日志，`.NET Runtime` 源，多次出现）给出了完整签名：

```
应用程序: UniwillService.exe
Framework 版本: v4.0.30319
说明: 由于未经处理的异常，进程终止。
异常信息: System.Net.WebSockets.WebSocketException
   在 System.Net.WebSockets.WebSocket.ThrowOnInvalidState(...)
   在 System.Net.WebSockets.WebSocketBase+<SendAsyncCore>d__47.MoveNext()
   在 WCFService.IUniwillServiceCallback.SysMonitorNotification(IntelSDK.SystemMonitorData)
   在 UniwillManager.UWSystemMonitor._BkDL5fhbtCNwxFL9WLUXPq5bqiJ(System.Object)
   在 System.Threading.TimerQueueTimer.CallCallback()
   在 System.Threading.TimerQueueTimer.Fire()
```

即：SDK 的 `Timer` 线程把监控数据推给 WCF 回调，WebSocket 已处于非 Open 状态，发送立即抛异常，异常沿 `TimerQueue` 线程逃逸，进程终止。

主动复现的四种做法全部未能触发（服务均存活）：

| 手法 | 结果 | 说明 |
|---|---|---|
| 正常 `Abort()` 断开 | 存活 | 服务在拆除会话时停止监控 |
| 订阅中强杀客户端进程 | 存活 | 订阅后 1.5 秒内结束，拆除先于触发 |
| 客户端冻结不读，保持连接 | 存活 180 秒 | 未产生发送失败 |
| 回调到达瞬间 `Abort()` | 存活 | 拆除仍先于下一次定时器触发 |

结论：在订阅后立刻断开的条件下，会话拆除通常先于下一次定时器触发，因此早期四种尝试都未命中。

稳态订阅下强杀客户端可以命中：以 Core 的形态持续接收通知约 50 秒后强制结束客户端进程，下一轮监控定时器触发即产生与历史一致的 `.NET Runtime` 1026 事件（`WebSocketException` → `CommunicationException` → `SysMonitorNotification` → `TimerQueueTimer`），进程终止。同一操作在修补后的二进制上不再产生事件。差别在于回调定时器已处于活跃周期，拆除不再抢先。

确定性复现仍以进程内的方法级探针 `tools/repro/CrashProbe.exe` 为准：

1. `FormatterServices.GetUninitializedObject` 构造 `WCFUniwillService`（不执行构造函数，不接触硬件）。
2. 用反射把回调字段 `_HWhWT3oLLIz9GDGDwG9fH14ovEbA` 指向一个在 `SysMonitorNotification` 中抛 `WebSocketException` 的桩实现。
3. 反射调用转发方法，判断异常是否从方法内逃逸。

对当前原版二进制的结果：

```
result    : escaped
exception : System.Net.WebSockets.WebSocketException
```

该探针不依赖时序，可重复执行，直接作为 P1 的回归验收工具：打补丁后必须输出 `contained`。

## 程序集特征

```
Assembly   UniwillService, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null
Runtime    .NET Framework v4.0.30319 (Net_4_0)
Types      200
资源        含一个混淆命名的资源
引用        System.ServiceModel, PresentationFramework, System.Windows.Forms,
           System.Management, NAudio, System.Drawing, Windows,
           ixJUurwrNENCEMLDvdhfAZZXHoypA（混淆辅助程序集）
```

- 无强名称（`PublicKeyToken=null`），IL 修补不需要重签名。
- 方法名与控制流有混淆（大量 `switch` 分派、方法名替换为不可见字符），字符串加密；但 WCF 契约类型、`UniwillManager`、`IntelSDK`、`Aurora` 命名空间保持可读。
- 混淆只影响阅读与注入点定位，不影响 Cecil 按方法签名定位目标。

## NSS 与自启链

```
包名      AppUp.IntelNUCSoftwareStudio
版本      1.44.25758.0
类型      全信任 Win32 应用（Windows.FullTrustApplication），非 UWP
入口      NucSoftwareStudio\NucSoftwareStudio.exe，参数 "tray"
清单扩展  无 startupTask
```

开机自启由用户自研组件承担，Intel 原启动任务不再存在：

```
HKCU\...\Run\NssStartupGuard -> "D:\Portable Programs\NssStartupGuard\NssStartupGuard.exe"
StartupApproved\Run\NssStartupGuard = 02 00 ...（已启用）
```

该程序为 .NET 4.6.1 单文件工具：等待 `UniwillService` PID 稳定 → 通过 AUMID 拉起 NSS（`tray`）→ 观测 20 秒服务未重启即退出。配置见同目录 `nss_startup_guard.config.json`，日志见 `logs\`。

进程树现状：

```
services.exe(1480) -> UniwillService(5356) -> UniwillConsoleShell(20820)
(瞬时 launcher 19380，已退出) -> NucSoftwareStudio(22060)
```

`UniwillConsoleShell.exe` 由服务自身拉起，是托盘侧组件。

### 托盘启动与状态同步

- `tray` 分支在 `App.OnInitialized` 发布 `SubscribeEvent(false)` 后直接返回，不调用基类显示主窗口；`UniwillClient` 对该事件为 `false` 时调用 `StopMonitoringAsync`，窗口转前台或恢复时才重新订阅 10 类监控。
- 模块目录只有 `FeatureMgr` 主动初始化；性能、键盘灯、灯条、电池、显示、监控等 12 个功能模块为 OnDemand。仅以 `tray` 启动且未打开窗口的进程中没有 `MobilePerformanceSettingsMgr` 或 `KeyboardProfileManager`，打开主窗口后才会构造。
- `KeyboardProfileManager` 构造函数读取保存的键盘配置文件并立即 `ApplyProfile`；`MobilePerformanceSettingsMgr` 在构造时读取客户端/自定义默认值，首次启动会应用默认配置。配置应用与状态读取因此依赖主窗口打开。

## 键盘灯光与电源状态

真机 `GetSupportedFeatures` 报告 `KeyboardLedIndividualKeyControl`（没有 `KeyboardLedSingleColor`），`GetSupportedCapabilities` 为 `KEY85`；当前 profile 是 `Monocolor`、`ColorLength=1`、单元素 `Color`、空 `KeyColor`、AC/DC 亮度 `0/0`，厂商注册表 `HKLM\SOFTWARE\Uniwill\RGBKeyboard` 的 `Power=1`。

- **AC/DC 判断。** NSS 的 `Infrastructure.Utilities.PowerUtil.IsPluggedIn()` 只有一条判断：`SystemInformation.PowerStatus.PowerLineStatus == Online`；`KeyboardProfileManager.OnBrightnessChange` 用它决定更新 AC 还是 DC 的显示值。厂商服务 `UWLedKeyboardLedData.GetAcDcLight()` 使用同一来源，`UWLedKeyboard.ApplyCurrentSetting()` 在 `UM_SYSTEM_EVENT.AcDc_Changed`（由服务 `OnPowerEvent` 的电源状态变化触发）时按当前电源重应用对应侧亮度。Core 用 `GetSystemPowerStatus` 读取同一事实，插拔切换交给厂商服务。
- **开关持久化。** `WCFUniwillService.EnableKeyboardLeds` → `UWManager.EnableKeyboardLeds` → `UWLedKeyboard.SetPower`，后者把 `bPowerOn` 写入注册表 `Power` 并调用 `RGBKeyboard_ITE.SetPower`；服务初始化时 `UWLedKeyboard.Init` 从 `Power` 读回，缺省值才是 1。`EnableKeyboardLedsNotification`/`CurrentKeyboardLedProfileNotification`/`KeyboardBrightnessNotification` 会把状态变化转发给客户端。
- **原版 NSS 的重启回开。** `KeyboardPatternManager` 的 `_on` 字段初始值为 `true`；`KeyboardProfileManager` 构造时调用 `ApplyProfile`，`ApplyProfile` 在未从设备读取真实开关状态的情况下调用 `ApplySelectedPattern`；`KeyboardProfileManager.SelectedLedControl` 的 setter 在选中 `ENABLE_LEDS` 时也会无条件 `set_On(true)`。这条路径没有把厂商注册表 `Power` 作为启动真值，因此重启后会回到开。Core 不复制该路径，且启动回放只在存档开关为 `true` 时应用颜色/亮度；空闲定时器不受该开关门控。
- **真机探针。** `staging/LightingProbe.exe` 与临时 Core 的写探针确认：`EnableKeyboardLeds(false)` 后 `Power=0` 且回调 `false`；关闭状态下 `ApplyKeyboardLedProfile`（1 元素 `Color`）与 `SetKeyboardBrightness` 只更新 profile/`Light_AC`/`Light_DC`，不改变 `Power`；`EnableKeyboardLeds(true)` 后 `Power=1`，profile/亮度保留并触发 `CurrentKeyboardLedProfileNotification`。写入/还原后原始 profile、亮度和 `Power` 回到起点。
- **暖色缩放。** `staging/ColorProbe.exe` 对 Monocolor 逐色写入确认：当 `R>230` 且 `B<20` 时，厂商服务把 `G` 乘以 0.7 并截断（`FFA500→FF7300`、`FF7300→FF5000`、`FFFF00→FFB200`）；`R=230`、`B=20` 或冷色不缩放。缩放后的值会写回 profile，所以同一颜色重复应用会逐次变暗。Core 尊重该行为：写入时发送用户请求色，不做逆缩放；`desired` 与状态文件保存请求色，快照 `keyboardColor` 与 `lastWrite.observed` 保留厂商实际值；回读接受请求色或其投影，live 已满足时跳过 setter，因此重复应用不再变暗。UI 只显示请求色，不显示厂商校准后的实际色。
- **空闲熄灭。** NSS `KeyboardIdleTimer` 是 0–13 档（0=不超时，1=5 秒，2=10 秒，3=15 秒，4=30 秒，5=45 秒，6=1 分钟，7=2 分钟，8=5 分钟，9=10 分钟，10=30 分钟，11=1 小时，12=2 小时，13=3 小时），写入前换算成秒再调用 `SetIdleTimerValue(int Seconds, bool Ac)`；`GetIdleTimerValue()` 返回 `(AcSeconds, DcSeconds)`，`IdleTimerNotification(int AcSeconds, int DcSeconds)` 回读。真机 `GetIdleTimerValue()` 返回 `(0, 30)`，与注册表 `HKLM\SOFTWARE\Uniwill\RGBKeyboard` 的 `Timer_AC=0`、`Timer_DC=30` 一致，确认 WCF 单位是秒、0 表示不超时。Core 以秒保存两侧值（0–86400），UI 只暴露六档（0/5/30/60/300/1800）；空闲定时器不点亮键盘，因此不受开关门控，关闭状态下也回放。物理熄灭由厂商 console/EC 执行，WCF 只能验证设置、profile 与注册表回读。

## 风扇模式与风扇曲线

契约面只有三个操作与一个回调：`GetFanCurve(int FanMode, FanType TableType, bool AC)`、one-way 的 `SetFanTable(int FanMode, FanType TableType, bool AC, FanTable Table)`、`RestoreFanCurve(int FanMode, FanType TableType, bool AC)`，以及 `UpdateFanCurveSetting(FanCurveSetting)`。没有 `SetFanMode`/`GetFanMode`：风扇模式是 `PerformanceMode.FanMode`，经 `UpdateProfile` + `ApplyProfile` 写入，已由 `profileConfig` 覆盖。`FanType` 只有 `Cpu=0`/`Gpu=1`；`FanMode` 是 int，厂商内部枚举 1=performance、2=standard、3=quiet、4=whisper，但 `UWManager.GetFanCurve`/`SetFanTable` 只映射 1/2/3，其余值静默落到 2，因此 whisper 表经 WCF 不可达。每侧曲线 16 行，EC 路径只消费 `Id`/`UpT`/`DownT`/`Duty`（`PerfMode.SetEcRamFanIndex`），`PreTime`/`PostTime` 不参与。

- **曲线读写在厂商实现中不可达。** `UWPerformanceData` 的 AC/DC 曲线表后备字段 `_UyTMwVWhytJu1R65QBOYuxUcYqf` 与 `_nYkdnIHZDfleJBLuX9VccPl4W3t` 在整个程序集里只出现在自己的 getter/setter 中，`set_AC_Curve_Table`/`set_DC_Curve_Table` 零调用，`.ctor` 只初始化 `Default_Curve_Table`。`GetRamFanTable` 与 `SetRamFanTable` 取这两张恒为 null 的表后立即 `ldfld performance_table`，中间没有判空，必然 NullReferenceException。
- **动态取证与线形对拍。** `staging/FanCurveProbe.exe` 对 3 模式 × Cpu/Gpu × AC/DC 共 12 组各新建通道：组内 `GetCurrentState()` 先成功（10–15 ms，证明通道健康），随后 `GetFanCurve` 全部抛 `FaultException`，`Code=Receiver`，厂商未开 `IncludeExceptionDetailInFaults` 所以无 detail。`ContractDump.exe` 对 `IntelSDK.FanCurveSetting` 的序列化输出在厂商程序集与 `NUCFix.Contracts` 之间逐字节相同，排除我方契约线形不匹配。全程厂商服务 PID 不变、无新增 1026。
- **`RestoreFanCurve` 在本版本是纯读。** `RestoreRamFanDefaultTable` 只调 `get_Default_Curve_Table()` 取 performance/standard/quiet 三张表，按 `CPU_Tup`/`CPU_Tdown`/`CPU_Fan`（GPU 侧对应 `GPU_*`）组装 16 行 `FanTable` 后返回，`PreTime`/`PostTime` 置 0，方法内没有任何 `PerfMode`/`ACPICtrl` 调用，即不写 EC。12 组实测全部成功、每表 16 行、首次 31 ms 其余 0 ms，服务 PID 不变、无新增事件。默认表由 `UWManager.Init` 经 EC 握手从 0xF00–0xF50 的六个 16 字节块灌入。该只读性依赖厂商版本，换版本必须重新取证。
- **默认表的数据口径。** `Duty` 是 EC 原始值而不是百分比，本机实测取值 0/40/60/70/90/110/120/124/130/140/160/180/200；温度阈值实测 55–89 °C，`255` 是「无阈值」哨兵。有效点之后的行是填充（`up=down=255`、duty 恒定），例如 performance/Cpu/AC 的有效点是 0–8，quiet/Cpu/AC 是 0–5。
- **转速指标键名。** `metrics.Fan.fields` 的键是 `CpuFanSpeed`/`GpuFanSpeed`（RPM）与 `CpuFanDuty`/`GpuFanDuty`（百分比），由厂商 `SystemMonitorData.Data` 决定；风扇页转速读前两个键。p3 在风扇写入前与默认曲线读取后各取一次 `CpuFanSpeed` 断言连续（实测 1207 → 1207）。默认曲线在首次 refresh 惰性读取、与该次快照同帧，门内不存在独立的「读取前」基线，连续性断言覆盖的是风扇写入与曲线展示期间。
- **注册表与回调。** `HKLM\SOFTWARE\Uniwill\Performance\{Performance,Balanced,batterysaver}` 有 `FanMode_AC`/`FanMode_DC`，没有风扇曲线键，曲线只存在于 EC 与厂商内存。`UWManager.UpdateFanCurveNotification` 在程序集内找不到调用点，回调不能作为回读源，曲线读取只能主动调用。
- **接管面。** 风扇格接管的是三档 AC/DC 风扇模式（经 `profileConfig`，电源模式为性能时厂商拒绝噪声低风扇）与厂商默认曲线只读展示；曲线编辑因上述厂商缺陷不接管。

## 现存偏离基线的改动

`System32\UniwillService\` 下的 `UniwillConsole.exe` 已不在原位，同目录存在 `1UniwillConsole.bak`，其 SHA-256 与 DriverStore 中的 `UniwillConsole.exe` 一致，链接计数仍为 2——即该文件只是被改名，数据仍是原厂字节。

改名是刻意为之，不是故障：NUC 默认的色彩管理是错的，把 `UniwillConsole.exe` 改名后它无法启动，屏幕色彩交由 Windows 自身的色彩管理处理。长期保持该状态不影响 UniwillService 与控制台运行，也没有产生额外报错。

对后续工作的含义：

- 这是当前环境的既定状态，T0 快照按现状记录，`1UniwillConsole.bak` 不作为异常上报，也不需要「修复」。
- 还原时不能假设文件名与 INF 的 copy 列表一致，必须按 manifest 逐项比对；还原到这个状态是正确行为。
- 新控制台阶段有两条可选路径：反编译 `UniwillConsole` 找到关闭其色彩管理的位置，或继续沿用改名方式让它不启动、完全忽略该组件。两条都能用，届时按实际验证结果取舍，现在不做决定。

`UniwillService.exe` 当前与 DriverStore 副本是两份独立文件：两边链接计数均为 1，字节都是原厂哈希；baseline 的 Hardlinks 只记录仍为双链接的文件。硬链接不变量约束的是「绝不原地写」，不是「始终保持双链接」。

## 安全观察

三个端点绑定在 `http://+:58594`，即所有网络接口，而非仅回环。双向回调意味着任何能连上该端口的进程都可以订阅硬件通知。本机防火墙是否拦截该端口未验证。新 Core 只连 `127.0.0.1`，不改动该绑定。

## 待执行

| 项 | 状态 | 说明 |
|---|---|---|
| 崩溃复现 | 完成 | 方法级探针确定性触发；原生时序竞争未能在主动尝试中命中，历史日志已给出完整签名 |
| 驱动包导出 | 未执行 | `pnputil /export-driver` 需要提权，随快照工具一并实现 |
| 回调线程归属 | 完成 | 19 个转发点均由 IntelSDK 事件驱动，落在线程池/定时器线程，不在 WCF 调度线程 |
| 网络暴露面验证 | 未执行 | 确认 58594 是否对外可达 |

## 对后续阶段的影响

1. **补丁落位方式已确定**：替换目录项，不原地写。这条约束来自硬链接事实，不是设计偏好。
2. **还原源已明确**：DriverStore 副本 + T0 快照包（文件、注册表、服务配置、启动项、导出驱动包）；补丁落位时创建的受管 `.bak` 是 T1 降级源，按原厂哈希创建、校验和消费，任何操作都不写 DriverStore。
3. **补丁范围需要证伪**：`SysMonitorNotification` 是已证实的一处，不能默认它是唯一一处。P1 的验收要覆盖「客户端异常断开 × 多种回调」的组合。
4. **自启接管对象已定位**：禁用原 NSS 自启 = 处理 `NssStartupGuard` 这条 HKCU Run 链；新 Core 注册后不应与守卫并存，否则会出现双拉起。
5. **NSS 的 `tray` 拉起方式**（AUMID）可直接复用，Core 不需要自己实现 MSIX 激活。

## 基线清单

见 `baseline/manifest.json`，包含全部关键文件的 SHA-256、服务配置、设备映射、端点、NSS 包身份与自启链。
