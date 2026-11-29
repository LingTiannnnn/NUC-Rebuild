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

`UniwillConsoleShell.exe` 由服务自身拉起，是托盘侧组件，只实现 `IUniwillConsoleShellService`。`IUniwillConsoleService` 的客户端是另一个二进制 `UniwillConsole.exe`（含 `KeyLockType` 与 `DisplayColorSetting`），本机已被改名为 `1UniwillConsole.bak`，所以该端点当前无客户端。服务在 OnStart 与 OnSessionChange（登录/解锁类原因）里经 `UserProcess.StartProcessAndByWinLogon`/`StartProcessAndByCurrentUser` 把这两个进程拉进用户会话（IL 里没有 `Process.Start`），OnStop 调 `UserProcess.EndProcess` 结束它们。因此改名是持久屏蔽（下次拉起会因文件不存在失败，跨重启与会话切换都成立），而改回原名不会立刻有进程，要等下次服务启动或会话切换。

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
- **注入点不在 `.ctor`。** `.ctor`（IL 24097–24300，直线非混淆）在 `IL_0222` 只 `newobj UWFanCurveTable` 后 `set_Default_Curve_Table`，此时四张 `FanModeTable` 都还没灌；EC 数据由 `UWPerformance::LoadDefaultFanCurveTable` 在之后填入，唯一调用点在 `UWManager::_uLm34Q57yhjAK7ttEXnnJUPHyiE`（IL 18068）。在 `.ctor` 里把 AC/DC 指向 `Default_Curve_Table` 会拿到空表，`GetRamFanTable` 仍解引用空的 `FanModeTable`。正确注入点是 `LoadDefaultFanCurveTable` 末尾 `IL_00A5 ret` 之前，那里 performance/standard/quiet/whisper 四张表都已由 `PerfMode::LoadFanModeDefaultTable(FanMode)` 填好。
- **AC/DC 必须是独立表对象。** `SetRamFanTable` 写 `FanModeTable` 的 `CPU_Tup`/`CPU_Tdown`/`CPU_Fan` 字节数组，两侧指向同一个 `UWFanCurveTable` 会让写 AC 同时改 DC。注入要构造两份独立表或深拷贝，不能共享引用。
- **生成器能力缺口。** 现有生成器只改 catch handler。上述注入需要「在指定方法体偏移插入指令序列」，并可附加注入一个构造独立表的静态助手方法。`LoadDefaultFanCurveTable` 顶部有 4 状态平坦化分派器，但插入点在其后的直线块内，不需要理解混淆逻辑。
- **接管面。** 风扇格接管的是三档 AC/DC 风扇模式（经 `profileConfig`，电源模式为性能时厂商拒绝噪声低风扇）与厂商默认曲线只读展示；曲线编辑因上述厂商缺陷不接管。

## 小键盘

`staging/NumPadProbe.exe`（由 `staging/build-numpadprobe.cmd` 编译，复用 `NUCFix.Contracts.dll`）默认只读，带 `write` 参数才翻一次 NumPad 并留人工观察窗，`finally` 无条件还原。还原判据走 `KeyStateNotification` 回调，getter 只作并列报告——getter 不跟随写入，用它判还原会恒 FAIL。

- **读路径可达。** 主端点 `GetCurrentKeyStates` **确实返回 `NumPad` 项**（本机实测 `NumPad=False`，与 WinKey/FnKey/DisableTouchPadToggle 同列）。因此回读源存在，不需要连 console 端点。
- **键盘能力仍是 KEY85。** `GetSupportedCapabilities` 返回 `KEY85`（无物理数字键盘）。BIOS 放开小键盘后该能力声明不变，87 键经 NumLock 改键实现。
- **写入与回读不一致（实测）。** 屏显开启态下写 `EnableKey(NumPad=True)`：厂商**确实处理了**——`KeyStateNotification` 回调收到 `NumPad=True`；但 2 秒内 `GetCurrentKeyStates` 仍返回 `NumPad=False`，回读不成立。Core 的「回读相等才 confirmed」协议在这一项上永远无法确认。
- **WCF 写不产生屏显事件。** 同一次写入期间 `OsdNotification` 计数为 0（屏显已置 1）。厂商只在物理热键路径上报 NumPad，WCF 写不报。
- **物理按键极性不可靠（实测）。** 屏显开启态下人工按物理组合 7 次，每次都上报 `OsdNotification(NumPad, 0)` 且 `KeyStateNotification(NumPad=False)`，**从不为 1**。与 CapsLock 同一类缺陷：厂商 status 不反映真实键态。渲染若要接管，只能像 CapsLock 那样改取系统 `GetKeyState(VK_NUMLOCK)`，厂商事件仅作触发。
- **厂商写入无硬件效果（实测）。** 经 UI 三次写数字键盘开/关，Core 日志每次 `confirmed=True`、`observed` 等于请求值、耗时约 110 ms，但 87 键改键区始终是字母；打开原厂 NSS 用它自己的数字键盘开关同样无效。所以回调确认只表示厂商接受了该值，`EnableKey(NumPad)` 在本机不改硬件键态，厂商写项不具备接管前提。
- **改键区由系统 NumLock 决定（实测）。** 按物理 Fn+NumLock 后改键区出数字，屏显按系统 `GetKeyState(VK_NUMLOCK)` 渲染的「数字键盘 开/关」与之一致。`staging/NumLockProbe.exe`（由 `staging/build-numlockprobe.cmd` 编译）模拟一次 `VK_NUMLOCK` 按键即可翻转该 toggle 并保持，人工确认改键区随之出数字，探针 `finally` 还原原态。因此数字键盘由 UI 在用户会话里直接控制系统 NumLock，不经厂商写项——Core 是 LocalSystem 服务、跑在 session 0，读不到也改不了用户会话的键态。
- **键态读取的三个坑。** `GetKeyState` 的 toggle 位是「调用线程最后处理输入消息时」的状态，不泵消息的控制台进程会读到旧值；`GetAsyncKeyState` 的最低位是「自上次查询以来是否按过」，不是 toggle。同步办法是读前 `PeekMessage`：`PM_REMOVE` 可以循环排空（探针与门脚本用），但 **`PM_NOREMOVE` 只能调用一次**——消息不被移除，套 `while` 会因恒返回 true 而死循环；UI 与屏显用这一种，避免抢走 WPF 的输入。另外写入后不要用 `Thread.Sleep` 等生效：阻塞 UI 线程恰好让它处理不了注入的按键，读到的仍是按键前的值。
- **边界。** 探针不改名厂商组件；需要组件在位时用 Core 的 `vendorConsole` 写项，让改名对守卫与 bounded kill 留在一个地方。探针记录厂商 PID 前后并要求不变，并还原 NumPad 与屏显开关；`osdoff` 参数用于单独把屏显关回起点。

## 功耗墙

契约面没有功耗墙操作：`IUniwillService` 的 41 个操作里没有 PL1/PL2/TDP 参数面，`PerformanceMode` 只有 `CpuMode`/`DGpuMode`/`FanMode`。功耗墙在厂商内部是 EC 字节值，读写路径完整可达，缺的是参数面。IL 证据在 `staging/p57-all.il`。

- **写路径。** `PerfMode::SetEcPowerMode(Byte, Byte)` → `SetEcPL1Value` → `ACPICtrl::Write(1923, byte)`，`SetEcPL2Value` → `ACPICtrl::Write(1924, byte)`。PL1/PL2 共用这一对寄存器，不按档位分寄存器；「各档位功耗墙」是靠切档时把该档缓存值写回同一对寄存器实现的。
- **默认值来源。** `PerfMode::GetEcDefaultPL1(PowerMode)` 与 `GetEcDefaultPL2(PowerMode)` 按档位选 EC 地址后 `ACPICtrl::Read` 读回当前值，两者的地址集合都是 {1841, 1845, 1960}，按 `mode-1` 三路 switch 选择。方法体是控制流平坦化混淆（xor/mul 状态机 + switch），语义就是「选地址 → 读 EC → 返回」，不是返回硬编码常量。
- **缓存与灌入。** `UWPerformance::Init` 建 `Default_PerMode_List`，四个 `UWPowerModeData` 条目：Mode=4 的 PL1/PL2 是硬编码 100/110，Mode=1/2/3 经上述 getter 从 EC 读。全库 `stfld PL1` 与 `stfld PL2` 各 4 处且全部在 `Init` 内，没有任何 `set_PL1`/`set_PL2` 调用点。
- **写回站点。** `ldfld PL1` 各 4 处（IL 26092/26504/26526/26592，PL2 紧邻），取缓存值调 `SetEcPowerMode`。另有 3 处 `SetEcPowerMode` 用硬编码常量 30/60、15/60、20/60，都在同一个 Whisper 处理方法内（该方法有 `SetWhisperModeChangedHandler::Invoke`），即 Whisper 覆盖功耗墙且绕过档位缓存。
- **可达性结论。** 要自定义各档位功耗墙必须改厂商 IL。最小注入面是 `Init` 里 8 处 `stfld PL1/PL2`（都落在平坦化分派器下的直线块内），或把两个 getter 整体包一层——后者只覆盖 Mode 1/2/3，Mode 4 与 Whisper 的硬编码不受影响。现有 Patcher 生成器只会改 catch handler，两种做法都需要新的生成能力。
- **待取证。** Mode=4 对应哪个产品档位；EC 1923/1924 的单位与上下限（100/110 与 30/60 的量纲）；EC 侧是否夹取；切档与 Whisper 退出时谁最后写 1923/1924。这些决定安全下限，未实测前不实施。

## 光条

「光条」是厂商契约里的 lightbar（`IntelSDK.LightbarProfile`），不是 `ChassisLed`。取证对在位二进制重跑，IL 落 `staging/p57-all.il`、`staging/p57-lb-uwled.il`、`staging/p57-nss-lb.il`、`staging/p57-features.il`，动态结果落 `staging/p57-lightbar-probe.txt`。

- **四个主端点操作全部可达，且是真实 EC 写入。** `WCFUniwillService.SetLightbarProfile` → `UWManager.SetLightbarProfile` → `UWLedLightBar.SetCurrentProfile`：存进程内静态字段 → `_2gvdIurmAgxQHCl5ekflCoJaYSK` 写注册表（10 次 `URegistry.RegistryValueWrite`）→ `_eA0p9GKppcfaqkqfbUukji6ilWG` 写 EC。`GetCurrentLightbarProfile` 直接返回该静态字段。EC 层是 `LightingModel.RGBLightbar_EC.ApplySetting(bAC, RGBLB_SETTING, breathing)` 与 `ApplyOnOff(bAC, bOn)`，经 `ACPICtrl.Read/Write` 操作 1864(0x748)/2018(0x7E2)/2020(0x7E4) 等端口，`R_level` 等档位乘 2 后落字节。与风扇曲线的恒 null 表缺陷不同，这条路径没有不可达分支。
- **profile 回调零调用点。** `UWManager::CurrentLightbarProfileNotification` 在全程序集只有定义没有调用，`UWLedLightBar/ProfileChangedHandler` 也没有 add/remove 入口。真机探针连续 12 次写入期间该回调计数为 0，动态证实静态结论。颜色、效果与呼吸只能主动回读。
- **空闲定时器回调可达。** `UWManager.Init` 把 `UWLedLightBar.IdleTimerChangedEvent` 接到 `LightBarLedIdleTimerNotification`，再转发 WCF `LightBarIdleTimerNotification(Ac,Dc)`。真机写入 `SetLightBarIdleTimerValue(5,false)` 后约 123 ms 收到回调，值为 `ac=0 dc=5`。
- **注册表与厂商默认值。** `HKLM\SOFTWARE\Uniwill\RGBLightbar` 有 `Effect_AC`/`R_AC`/`G_AC`/`B_AC`、`Effect_DC`/`R_DC`/`G_DC`/`B_DC`、`BreathingEnable`、`Timer_AC`、`Timer_DC`（11 值 = 9 profile + 2 timer，与 IL 的 10 写 / 11 读吻合）。本机取证前为全 0、`BreathingEnable=0`、`Timer_AC=0`、`Timer_DC=30`，与 NSS `.cctor` 的 `AC_DEFAULT=0`、`DC_DEFAULT=30` 逐项一致，说明停在厂商默认。`HKLM\SYSTEM\CurrentControlSet\Services\UniwillService\SOFTWARE\Uniwill\HidLightbar` 是另一套指示器配置（Audio/BatteryChargeState/CpuFrequency/Rainbow/Solid/VoiceAssistant），本机走的是 `RGBLightbar` + EC，Core 不触碰该子树。
- **档位是 0–100，服务不夹取。** NSS `MobileLightbarSettingsMgr` 的 `RgbMin=0`、`RgbMax=100`；`GetByte(level)=(byte)(level/100.0*255)`、`ReturnInt(b)=b*100/255`，所以厂商 UI 的 hex 往返本身有损。真机依次写 `100|0|0`、`100|100|100`、`127|0|0`、`255|0|0`，注册表与回读都原样保存（`R_AC=127`、`R_AC=255`），服务不做范围校验；EC 侧乘 2 后 `conv.u1` 会截断，因此 Core 按厂商声明面把上限固定在 100。写→回读时延 send 0–22 ms、read 0–4 ms，无需 settle，`ApplyGapMs` 为 0。
- **熄灭就是全 0。** NSS `isEnabled(Color)=Color!=Black`、`DetermineEnabledStatus` 由两侧颜色派生 `acEnabled`/`dcEnabled`/`lightbarEnabled`，`DisableAc`/`DisableDc`/`DisableLightbar` 就是把对应侧 R/G/B 置 0 后 `SetLightbarProfile`。主端点没有光条开关操作；`SwitchLightBarLED(bool)` 与 `QueryLightBarLedIdleTimer()` 只在 `IUniwillConsoleService`，该端点的客户端是服务自己拉起的 `UniwillConsole.exe`（本机已改名为 `1UniwillConsole.bak`，端点无客户端），Core 不连。真机写 `0|0|0` 后回读与注册表都为 0。
- **两侧独立，未写侧不被改动。** 真机写 DC `0|0|100` 后 AC 侧保持 `0|100|0`；写呼吸不动两侧颜色。`SetCurrentProfile` 不判空即持久化并解引用两侧，任一侧 setting 为 null 会让厂商服务 NullReferenceException，因此 Core 读改写前强制校验两侧非 null，失败抛 `LightbarProfileNotFoundException`。
- **彩虹：服务接受但厂商不声明该能力。** `UWManager.GetSupportedFeatures` 的 `set_Type` 常量序列是 3,4,6,8,9,10,11,12,13,14,17,22，只含 `LightbarSingleColor`(4)，不含 `LightbarMultiColor`(5) 与 `ChassisLed`(1)，且是硬编码而非按设备探测。NSS 的 `CreateDefaultProfile` 却把 AC 默认设为 Rainbow + 100/100/100。真机写 `Effect=Rainbow` 后注册表 `Effect_AC=1`、回读 `Rainbow`，服务不拒绝。Core 只接管单色：被写侧 `Effect` 固定 `Monocolor`，未写侧原样保留，彩虹不在 UI 暴露。
- **NSS 光条页没有「重启回开」缺陷。** `MobileLightbarSettingsMgr` 构造函数只调 `LoadCustomDefaults`/`LoadClientDefaults`，后者仅在内存建默认 profile；`SetLightbarProfile` 的调用点都在用户动作里（`ChooseNewColor`/`DisableLightbar`/`SendProfileToSDK`）。与键盘 `KeyboardProfileManager` 构造即 `ApplyProfile` 的路径不同。NSS 的还原记忆 `_previousProfile` 也只存在进程内，存档色全 0 时用白色 100/100/100 兜底。
- **空闲定时器的厂商上限是 5 小时。** NSS `.cctor` 的 `IDLE_MAX_INT = TimeSpan.FromHours(5).TotalSeconds = 18000`，`SecondsToTimerString` 把 0 显示为 Off。Core 的光条定时器范围取 `0`–`18000`，比键盘的 `0`–`86400` 窄。真机写 5 秒后在 9 秒观察窗内 profile 与注册表都不变（厂商只关 EC，不改 profile），写 0 后回读为 0。
- **补丁规格无需改动。** `LightBarIdleTimerNotification` 与 `CurrentLightbarProfileNotification` 两个转发点都在 19 个 `IUniwillServiceCallback` 站点内，已被 29 点规格按接口匹配覆盖。
- **还原证明。** 探针末步把 profile 与两个定时器写回基线，回读与注册表逐值相等（`restore MATCH`），`UniwillService` PID 全程 12940 不变，观察窗内无新增涉及 `NUCFix`/`UniwillService` 的事件。

## 屏显与显示色彩

实测记录在 `staging/p58-recon.txt`（探针 `staging/P58Probe.exe`，逐项还原，服务 PID 全程不变）。

**屏显。** `EnableOnScreenDisplay(bool)` 置静态标志并写 `HKLM\SOFTWARE\Uniwill\OSD\Enable`（装箱 Boolean + `RegistryValueKind.DWord`，实测确实落盘为 1/0），所以注册表是唯一回读源。同一标志门控 `OsdCodeReportHandler`：开启态写 FnKey 收到 1 条 `OsdNotification`，关闭态同样操作收到 0 条；WCF 写键锁也触发屏显事件，不只是物理热键。服务端 `UWOSD::Osd_Event` 全是 EC 码分派（读 ACPI → 执行动作 → 上报），没有任何渲染代码——渲染原本是 NSS 的事。

status 的极性按类型不同，不能统一取反：`WindowsKeyLock`(6) 的 vendor status 是启用标志（真机写锁定上报 0、写解锁上报 1，事件时刻同步），渲染按反向文案（0→已锁定）；`FnLock`(3) 反向（未锁定=1，与 `SyncFnKeyLockStatus` 的 `state?0:1` 一致）、`CapsLock`(5) 反向（开=0）；`TouchpadOn`(2) 与 `DisableTouchpadToggle`(10) 由 `SyncTouchPadStatus`/`SyncDisableTouchpadToggleStatus` 的 `state?1:0` 确定为同向；`AirplaneMode`(1) 的 status 是 `SwitchAirplane()` 结果，`PerformanceMode`(0) 的 status 是 `SwitchNextProfileIndex()` 即 `ProfileIndex`，`RGBKeyboardBrightness`(9) 的 status 是 `FnCycleLight()` 返回元组的 `Item2`。`RGBKeyboardBrightness`(9) 的 status 是三档亮度索引（实测循环 1→2→0，对应 0/50/100%）；`MicrophoneMute`(8) 实测 0/1 切换且 **status0=静音开**（观察窗对照系统声音设置监听定标），渲染已接入；`CapsLock`(5) 的 vendor status 实测不可靠（四次切换全 0），渲染改取系统 `GetKeyState(VK_CAPITAL)` 真实状态，vendor 事件只作触发；`PerformanceMode`(0) 的路径是 `Osd_Event` → `SwitchNextProfileIndex()` → 上报 (0, ProfileIndex)，Whisper 开启时该函数先 `SetWhisperModeType(0,false)` 再返回保留的 `Current_index`（即第一次按键回到打开覆盖前的档位），benchmark 走独立 EC 码 `OSD_ToggleBenchmarkMode`；`PowerAdapter`(7) 全程序无上报点（上报 helper 16 个调用点无 type 7），插拔电源在本机不产生事件，属厂商无实现；电源吐司改由屏显进程自研检测（`WM_POWERBROADCAST`/`PBT_APMPOWERSTATUSCHANGE` + `GetSystemPowerStatus`，仅 keyOsd 开启时常驻，与其余吐司同生命周期与全屏抑制）；`NumPad`(4) 的 vendor status 实测恒 0（人工按物理组合 7 次全 0），渲染取系统 `GetKeyState(VK_NUMLOCK)`，厂商事件仅作触发；本机键盘能力声明 `KEY85`，87 键经 NumLock 改键实现。

**显示色彩。** 5 个已保存模式各写一组范围内值，`GetSavedDisplayModes` 与注册表 `Display\DisplayColor\Color<Index>` 全部逐值相等：厂商 clamp 对范围内值无投影，`Contrast` 的 float→DWord 无精度损失，未写模式不受影响。回调的 `Current` 标志正确（写活动模式为 true，其余为 false），所以编辑保存模式的回读用 `GetSavedDisplayModes` 而不是回调。`RecoverDisplayMode` 对 5 个模式都回到出厂值。`EnableDisplayModeManagement` 后注册表 `ModeEnable` 跟随写入，`GetSavedDisplayModes` 不受影响。色温厂商不夹取（3000–12000 全部原样保存），滑条范围因此是产品决定。编辑 Reading/Custom 后厂商新建了 `Color3`/`Color4` 子键，值等于出厂默认，属首次写入的正常行为。

注册表值名是 `Temperature` 而不是 `ColorTemp`；`Display\DisplayColor` 还有 `ModeEnable` 与 `ModeIndex`。数据面全通，但物理生效链断在被改名的 `UniwillConsole.exe` 上：apply 链最终调 `ConsoleDisplayApplyColorNotification` → console 端点回调，而服务自带的 `DisplayModel.DisplayColorSetting::Apply`（gamma ramp）全程序集零调用点，是死代码。已接管的 `displayMode` 在本机同样是纯数据面。另外 `EnableDisplay(bool)` 忽略入参、无条件调 `OffDisplay()`，语义是关屏而不是开关显示管理，不暴露；`RecoverDisplayMode` 对不存在的索引不判空直接解引用，必然 NullReferenceException，写入口必须先校验索引。

**观察窗（需人工确认）。** `staging/ConsoleObserveProbe.exe`（由 `staging/build-consoleobserve.cmd` 编译，复用 `src/Shared/ConsoleComponent.cs` 的落位知识与哈希守卫）在提权的交互会话里把组件改回原名并拉起一次，留出 `--hold <秒>`（默认 90，可 5–1800）供人工确认内置屏的亮度/对比度/色温/RGB 是否真的变化、外接屏是否受影响、是否与 Windows 色彩管理冲突；随后按映像路径结束进程、改名回屏蔽态。全程记录两名各自的 SHA-256 与 `fsutil hardlink list`，并断言厂商服务 PID 不变、结束回到屏蔽态且字节仍是原厂。探针不连厂商 WCF 端点（Core 是唯一客户端），观察期间的色彩编辑另用 UI 或 CoreCli。`MicrophoneMute`/`PowerAdapter`/`RGBKeyboardBrightness` 的 status 极性同样需要物理热键观察窗。

**观察窗实测。** 组件启用并拉起后，内置屏与外接屏都会随色彩编辑变色——厂商 gamma ramp 作用于所有输出，不是只作用于内置屏，且与 Windows 色彩管理冲突：内置屏在厂商色调下呈现明显偏红、两屏对比度同时加深，在 Windows 设置里切换一次内屏色彩配置文件后该内屏偏红才消失；还原厂商色彩后内屏仍残留偏色，同样要在 Windows 设置里再切一次配置文件才恢复。厂商没有任何一个模式是不调整色彩的，默认模式也加了一层颜色变换。结论：Windows 有色彩管理文件时 Uniwill 色彩管理不应参与，默认屏蔽（`vendorConsole=false`）是保持色准的正确方式。显示页的组件开关与进程态跟随外部改名与会话切换拉起：Core 工作线程每 5 秒重读 `vendorConsole`，p3 以「在 Core 背后改名、仅 watch 帧跟随」作回归断言。OSD 观察窗（`staging/observe-osd.ps1`）无人值守跑完机械面并自行还原基线：UI `--set-once` 开启、UIA 点击关闭，自启键与进程随开关增删并清零；写键锁触发吐司后前景窗口不变、窗口带 topmost ex-style、4 秒内自动隐藏、FnLock 写回原值，吐司屏幕区域截图在 `staging/observe-osd-toast.png`。极性链端到端自洽：锁定写→status=0→吐司「Fn 键已锁定」，与取证解锁→status=1→「Fn 键已解锁」互反。屏蔽态下每轮门重启厂商服务后都无 console 进程出现，即服务下次拉起因启用名不存在而失败；启用态的拉起要等会话切换。屏幕观感与各热键吐司已在复测窗人工确认。

## 现存偏离基线的改动

`System32\UniwillService\` 下的 `UniwillConsole.exe` 已不在原位，同目录存在 `1UniwillConsole.bak`，其 SHA-256 与 DriverStore 中的 `UniwillConsole.exe` 一致；经基线还原重建目录项后链接计数为 1（与 DriverStore 副本是两份独立文件），字节仍是原厂。硬链接不变量约束的是「绝不原地写」，不是「始终保持双链接」。

改名是刻意为之，不是故障：NUC 默认的色彩管理是错的，把 `UniwillConsole.exe` 改名后它无法启动，屏幕色彩交由 Windows 自身的色彩管理处理。长期保持该状态不影响 UniwillService 与控制台运行，也没有产生额外报错。

对后续工作的含义：

- 基线仍以屏蔽态记录：T0 快照按现状记录 `1UniwillConsole.bak`，不作为异常上报。`vendorConsole` 写项把这一对名字变成用户可切换的开关（显示设置页「厂商色彩组件」），默认屏蔽；`verify` 对启用态豁免、`restore` 归一回屏蔽名，所以任意开关态下卸载/回滚都能通过基线校验。
- 还原时不能假设文件名与 INF 的 copy 列表一致，必须按 manifest 逐项比对；还原到屏蔽态是正确行为。
- 取舍已定：沿用改名方式控制该组件是否启动，不反编译、不改厂商二进制。启用只改名，进程由厂商服务在下次启动或会话切换时拉起；屏蔽改名后按映像路径结束进程。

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
| 厂商色彩组件物理生效 | 完成 | 两屏都随编辑变色已人工确认；与 Windows 色彩管理冲突已确认：厂商色调导致内屏偏红、两屏对比度加深，切换 Windows 色彩配置文件后内屏恢复；还原后内屏仍需再切一次配置文件才完全恢复。默认模式也做颜色变换，屏蔽态是保持色准的正确方式 |
| 物理热键极性 | 部分完成 | 亮度三档/触摸板/键锁/麦克风（status0=静音开）已实测接入；性能键三档与 Whisper 首按保留档已实测；`PowerAdapter` 厂商无上报点改自研检测、`NumPad` 渲染取系统 NumLock 态（vendor status 恒 0），不再列待测 |
| Win 键物理屏蔽 | 完成 | 根因是语义反转：vendor `EnableWinKey(State)` 的 State 是启用标志（true＝Win 键可用），与 `keyWinLock` 锁定语义相反；Core 已在写入/回读/缓存边界取反，真机两段验证锁定态 Win/Win+D 无反应、解锁态可用。厂商 `WindowsKeyLock` 屏显 status 即该启用标志（锁定 0/解锁 1），吐司按反向文案渲染。基线键锁态：Win 键开启（`keyWinLock=false`）、Fn 锁开启（`keyFnLock=true`） |
| 屏显外观 | 完成 | 不抢焦点、topmost ex-style、4 秒内自动隐藏、FnLock 还原原值已机器断言；面板减半 180×38（字号不变、状态变化重弹）、亮度三档百分比、Caps 系统态、麦克风方向（status0=静音开）、电源插拔自研吐司、Win 键锁定/解锁文案经复测窗人工确认；全屏抑制真机 A/B 通过（F11 全屏下默认不画，开关置 1 后正常显示）。Win 键物理屏蔽两段验证通过（锁定态按 Win 无反应、解锁态可用）；截图 `staging/observe-osd-toast.png` |

## 对后续阶段的影响

1. **补丁落位方式已确定**：替换目录项，不原地写。这条约束来自硬链接事实，不是设计偏好。
2. **还原源已明确**：DriverStore 副本 + T0 快照包（文件、注册表、服务配置、启动项、导出驱动包）；补丁落位时创建的受管 `.bak` 是 T1 降级源，按原厂哈希创建、校验和消费，任何操作都不写 DriverStore。
3. **补丁范围需要证伪**：`SysMonitorNotification` 是已证实的一处，不能默认它是唯一一处。P1 的验收要覆盖「客户端异常断开 × 多种回调」的组合。
4. **自启接管对象已定位**：禁用原 NSS 自启 = 处理 `NssStartupGuard` 这条 HKCU Run 链；新 Core 注册后不应与守卫并存，否则会出现双拉起。
5. **NSS 的 `tray` 拉起方式**（AUMID）可直接复用，Core 不需要自己实现 MSIX 激活。

## 基线清单

见 `baseline/manifest.json`，包含全部关键文件的 SHA-256、服务配置、设备映射、端点、NSS 包身份与自启链。
