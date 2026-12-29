# 取证报告

范围：厂商服务/驱动、WCF 契约、崩溃点、复现、程序集、NSS 自启、各硬件能力的取证事实与基线状态。
权威：本文记录实测与 IL 结论；实现口径见 `docs/core.md`，延后决定见 `docs/review-deferred.md`。
不在这里：安装流程 → `docs/installer.md`；UI 行为 → `docs/ui.md`。

## 关键结论

- `System32\UniwillService` 与 DriverStore 的厂商二进制共享数据块（链接计数 2）；补丁只能替换目录项，不能原地写。
- 崩溃是整层回调转发缺少异常边界：`IUniwillService` 19 个回调 + `IUniwillConsoleService` 9 个转发点同一模式；补丁规格覆盖 29 个转发点。
- `GetFanCurve`/`SetFanTable` 在 1.0.3.11 解引用恒 null 的 AC/DC 曲线表，必然故障；`RestoreFanCurve` 是纯读。
- 功耗墙在 EC 路径可达，但 WCF 契约没有参数面；自定义走 8 点功能补丁 + 注册表值通道，厂商仍是唯一 EC 写者。
- 显示色彩数据面全通，物理生效链断在被改名屏蔽的 `UniwillConsole.exe` 上。
- 光条四操作可达；profile 回调零调用，空闲定时器回调可达；档位 0–100，服务不夹取。
- 基线是屏蔽态、Win 键开启（`keyWinLock=false`）、Fn 锁开启（`keyFnLock=true`）。
- 厂商三端点绑定 `http://+:58594`（所有接口），本机防火墙是否拦截未验证。

## 环境

| 项 | 值 |
|---|---|
| 主机 | NUC-LINGTIAN |
| 系统 | Windows 10 IoT Enterprise LTSC 10.0.19045 |
| 架构 | x64 |
| 构建工具 | .NET Framework 自带 `csc.exe`（C# 5） |
| IDE / dotnet SDK | 无 |

## 服务与驱动包

- 服务：`UniwillService` / `WIN32_OWN_PROCESS` / `AUTO_START` / `LocalSystem`；二进制 `C:\Windows\System32\UniwillService\UniwillService.exe`；失败重启 × 3，各 60 秒后。
- INF：`DriverVer 05/27/2022,1.0.3.11`；`CatalogFile UniwillService.cat`；`PnpLockDown 1`；`Class Extension`；`ServiceBinary %11%\UniwillService\UniwillService.exe`。
- `%11%` 展开为 `C:\Windows\System32`，服务二进制在 `System32\UniwillService\`，不在 `drivers\`。
- 驱动包源目录 `C:\Program Files\UniwillService\`，含 `ACPIDriver\` 与 `UniwillService\` 两个子包，附 `devcon.exe` 与安装/卸载批处理。
- 设备 `ACPI\INOU0000\0`，已启动；基础驱动 `oem46.inf`（`uwacpidriver.inf` 8.56.35.536），扩展驱动 `oem47.inf`（`uniwillservice.inf` 1.0.3.11），签名者 Microsoft Windows Hardware Compatibility Publisher。

## 硬链接关系

- `System32\UniwillService\` 与 `DriverStore\FileRepository\uniwillservice.inf_amd64_98f8981abf71cc43\` 是同一份数据（链接计数 2）。
- 原地写会同时改掉 DriverStore 副本，并让 `uniwillservice.cat` 与原包不匹配。
- 落位方式：暂存文件 + 替换目录项（重命名/`MoveFileEx`）；DriverStore 副本保持原厂字节，成为权威还原源。
- `.cat` 不匹配只影响驱动重装、SFC、Windows Update 等路径；用户态服务启动不校验目录签名，这些路径已在还原与守卫设计中覆盖。

## WCF 接口

- 绑定 `NetHttpBinding`（含 WebSockets），`ServiceHost` 自托管，经 http.sys 注册，不出现在服务进程的 TCP 连接表。
- 端点地址在程序集内以字符串加密存在，运行时解密装配；本次地址由 http.sys 注册状态读出，未依赖解密。

| 端点 | 契约 | 操作数 |
|---|---|---|
| `http://+:58594/UniwillService/` | `IUniwillService` / 回调 `IUniwillServiceCallback` | 41 / 19 |
| `http://+:58594/UniwillConsoleService/` | `IUniwillConsoleService` / 回调 `IUniwillConsoleServiceCallback` | 8 / 9 |
| `http://+:58594/UniwillConsoleShellService/` | `IUniwillConsoleShellService` | 1 |

- 契约覆盖：性能档位、风扇曲线、键盘与灯条、电池充电、显示模式与色彩、Whisper、Benchmark、OSD、系统监控订阅。
- `IUniwillService` 的监控操作是 `SysMonitorSubscribe(List<SysMonType>)` 与 `StopMonitoring()`。
- **`StopMonitoring()` 是厂商全局开关，不是按会话的**：任一客户端调它，所有订阅者的推送一起停，且不会自行恢复。实测另一客户端调用后 Core 的 `notifications` 立刻冻结并保持不变；WCF 通道仍健康、`connected` 仍 true、`lastReadUtc` 仍被每 5 秒的组件重读推进，所以只看这三个量察觉不到。
- 恢复只需在**现有通道**上重调 `SysMonitorSubscribe`，推送即回来，不必断链重连（实测冻结后约 15 秒恢复爬升）。Core 自己断连时也会调 `StopMonitoring`，所以多个 Core 实例并存时后来者退出会打断前者的推送。
- 第二进程只读 EC（反射 `ACPICtrl::Read`，不碰 WCF）**不会**打断推送：40 次调用、320 次读均未冻结。归因要落在 `StopMonitoring`，不是 EC 争用。

## 崩溃点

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

- 方法由 `IntelSDK` 的 `SysMonitorNotificationEvent` 触发；方法内没有任何异常处理器。
- 客户端断开后通道失效，`callvirt` 在 SDK 回调线程上抛 `WebSocketException`/`CommunicationException`，异常逃逸终止进程。
- 现存自我修复只有 SCM 失败重启：中断约 60 秒，期间硬件策略不可控。

同类未保护转发点（结构相同：`ldfld` 字段判空后直接 `callvirt`）：

```text
WCFUniwillService::_tY6On5UfFYDM3wUrayFNvtiG4XD   -> DisplayModeCallback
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

- 全程序集有 140 个异常处理器，遗漏的是回调转发这一层。
- `WCFUniwillService` 初始化时把 19 个 IntelSDK 事件全部转接到 WCF 回调，含 `SysMonitorNotification`、`DisplayModeCallback`、`KeyStateNotification`、`CurrentProfile`、`ProfileSetting`、`BatteryStateNotification`、键盘/灯条/OSD/空闲/Whisper/Benchmark/Aurora 等回调；补丁按接口匹配覆盖整层，不按事件逐个修。
- 这些事件由 Intel SDK/ACPI 侧触发，不在 WCF 调度线程上，每一处都是同一崩溃模式。
- `WCFUniwillConsoleService` 的 9 个转发点由计时器与 UWManager 事件驱动，签名形态 `(Object, EventArgs)`，同样落在线程池线程上。

## 复现

- 触发条件：`SysMonitorNotification` 在 WebSocket 非 Open 时由 SDK 的 Timer 线程推到 WCF 回调，`WebSocket.ThrowOnInvalidState` 的 `WebSocketException` 从 `TimerQueueTimer.Fire()` 逃逸。
- 稳态复现：持续接收通知约 50 秒后强制结束客户端，下一轮监控定时器触发同一事件；修补后的二进制不再产生。
- 确定性复现用 `tools/repro/CrashProbe.exe`：`GetUninitializedObject` 构造 `WCFUniwillService`（不执行构造函数、不接触硬件），反射把回调字段指向抛 `WebSocketException` 的桩，反射调用转发方法，判断异常是否逃逸。
- 原版输出 `result: escaped` / `exception: WebSocketException`；探针不依赖时序，可重复执行，作为补丁回归验收工具：打补丁后必须输出 `contained`。

## 程序集特征

| 项 | 值 |
|---|---|
| Assembly | `UniwillService, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null` |
| Runtime | .NET Framework v4.0.30319 (Net_4_0) |
| Types | 200 |
| 资源 | 含一个混淆命名的资源 |
| 引用 | `System.ServiceModel`、`PresentationFramework`、`System.Windows.Forms`、`System.Management`、`NAudio`、`System.Drawing`、`Windows`、`ixJUurwrNENCEMLDvdhfAZZXHoypA` |

- 无强名称，IL 修补不需要重签名。
- 方法名与控制流有混淆（`switch` 分派、不可见字符、字符串加密）；WCF 契约类型、`UniwillManager`、`IntelSDK`、`Aurora` 命名空间保持可读。
- 混淆只影响阅读与注入点定位，不影响 Cecil 按方法签名定位目标。

## NSS 与自启链

| 项 | 值 |
|---|---|
| 包名 | `AppUp.IntelNUCSoftwareStudio` |
| 版本 | `1.44.25758.0` |
| 类型 | 全信任 Win32 应用（`Windows.FullTrustApplication`），非 UWP |
| 入口 | `NucSoftwareStudio\NucSoftwareStudio.exe`，参数 `"tray"` |
| 清单扩展 | 无 `startupTask` |

- 本机自启由 `HKCU\...\Run\NssStartupGuard` 承担（`StartupApproved\Run` 已启用），Intel 原启动任务不存在；守卫是 .NET 4.6.1 单文件工具：等 `UniwillService` PID 稳定 → 通过 AUMID 拉起 NSS `tray` → 观测 20 秒服务未重启即退出。
- 进程树：`services.exe -> UniwillService -> UniwillConsoleShell`；瞬时 launcher 已退出 → `NucSoftwareStudio`。`UniwillConsoleShell.exe` 只实现 `IUniwillConsoleShellService`；`IUniwillConsoleService` 的客户端 `UniwillConsole.exe` 已改名为 `1UniwillConsole.bak`，端点无客户端。
- 服务在 OnStart 与 OnSessionChange 经 `UserProcess.StartProcessAndByWinLogon`/`StartProcessAndByCurrentUser` 把两个进程拉进用户会话，OnStop 调 `UserProcess.EndProcess`；改名是持久屏蔽，改回原名要等下次服务启动或会话切换才出现进程。
- `tray` 分支 `SubscribeEvent(false)` 后直接返回，不显示主窗口；`UniwillClient` 对该事件为 false 时 `StopMonitoringAsync`，窗口转前台或恢复才重新订阅 10 类监控。
- 只有 `FeatureMgr` 主动初始化；性能、键盘灯、灯条、电池、显示、监控等 12 个模块 OnDemand；仅 tray 且未开窗口时没有 `MobilePerformanceSettingsMgr`/`KeyboardProfileManager`。`KeyboardProfileManager` 构造时读取保存的键盘配置并立即 `ApplyProfile`；`MobilePerformanceSettingsMgr` 构造时读取客户端/自定义默认值；配置应用与状态读取依赖主窗口打开。

## 键盘灯光与电源状态

- 真机 `GetSupportedFeatures` 报告 `KeyboardLedIndividualKeyControl`（没有 `KeyboardLedSingleColor`），`GetSupportedCapabilities` 为 `KEY85`；当前 profile 是 `Monocolor`、`ColorLength=1`、单元素 `Color`、空 `KeyColor`、AC/DC 亮度 `0/0`，注册表 `Power=1`。
- AC/DC 与开关：NSS/厂商都用 `PowerLineStatus`/`ACLineStatus`；`EnableKeyboardLeds` 把 `bPowerOn` 写入 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power` 并调 `SetPower`，服务初始化从 `Power` 读回，缺省值才是 1；关闭状态下写 profile/亮度不改 `Power`（`LightingProbe` 实测）。
- NSS 重启回开：`KeyboardProfileManager` 构造即 `ApplyProfile`，`KeyboardPatternManager._on` 初值 `true`，未把 `Power` 当启动真值；Core 不复制，回放只在存档开关为 `true` 时应用颜色/亮度。
- 暖色：`ColorProbe` 实测 `R>230` 且 `B<20` 时 `G` 乘 0.7 并写回（`FFA500→FF7300`、`FF7300→FF5000`、`FFFF00→FFB200`）；重复应用会逐次变暗。Core 发请求色、不逆缩放，`desired`/状态文件保存请求色，快照保留实际值；回读接受请求色或投影，live 已满足时跳过 setter。
- 空闲：NSS `KeyboardIdleTimer` 是 0–13 档（0 不超时、1=5 秒、2=10 秒、3=15 秒、4=30 秒、5=45 秒、6=1 分钟、7=2 分钟、8=5 分钟、9=10 分钟、10=30 分钟、11=1 小时、12=2 小时、13=3 小时），写入前换算秒；`GetIdleTimerValue()` 返回 `(AcSeconds,DcSeconds)`，真机 `(0,30)`；注册表 `Timer_DC`（0）与 `Light_AC`（20）落后于 live（30/100），配置只取 live；Core 保存 0–86400，UI 六档；空闲不点亮键盘，不受开关门控。厂商服务 `UWLedKeyboard.SetIdleTimer` 只存值与注册表，不写硬件。原版执行者 `UniwillConsole.TimerCloseLed`（已被屏蔽）按当前电源侧取秒数，`System.Timers.Timer` 到点经 console 端点 `SwitchKeyboardLED(false)` → `UWLedKeyboard.SwitchLight(false)` → `RGBKeyboard_ITE.SetEffectLight(0)` → `HID_Set_Brightness_Level_09H`，9 字节 feature 报文 `[0,0x09,0x02,level,0,0,0,0,0]`；输入时写回 `GetAcDcLight()`（`Brightness_AC`/`DC`）。它不写 `Power`/`keyboardLedsEnabled`，开关保持原状。同一 `TimerCloseLed` 还处理光条（`SwitchLightBarLED`），当前未接管。
- 原厂输入层：`InputEvents.MessagePumpInit` 在专用 STA 线程的隐藏 WinForms Form 上跑 `Application.Run`，用 SharpDX `Device.RegisterDevice` 注册键盘（UsagePage/Usage=1/6）与鼠标（1/2），`flags=256`（`RIDEV_INPUTSINK`）。`DeviceOnKeyboardInput` 过滤 `Key==255` 与 make/break，`DeviceOnMouseInput` 不过滤；两者都经 `WindowsHook` → `GlobalHook` 触发 `TimerCloseLed` 的 `Stop/Start` 并即时恢复。**没有按设备过滤：任何键盘或鼠标都重置计时并唤醒**。
- 产品偏离（按用户决定）：托盘只注册键盘 Raw Input（1/6，`RIDEV_INPUTSINK`），不注册鼠标，按设备名子串过滤到内置键盘；熄灭用一次性 deadline 计时器（偏离原厂重复 interval），到点发一次 `idle off=true`，内置按键即时恢复。探针 `staging/RawInputProbe` 确认内置普通按键落在 `\\?\ACPI#MSFT0001#4&1513ce6c&0#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}`（i8042 PS/2），稳定子串 `MSFT0001`；外接键盘是 `HID#VID_EB33&PID_0001&MI_02&Col04`、鼠标是 `HID#VID_249A&PID_5C2F&MI_00`，均不命中。内置 Fn/热键（VKey 255/174/175）也落在 MSFT0001，算内置活动。三路输入都是事件驱动、无定时查询：活动来自 Raw Input；电源侧来自 `SystemEvents.PowerModeChanged`（框架托管的隐藏窗口，状态变化与恢复时重读 `GetSystemPowerStatus`，与 OSD 的 `WM_POWERBROADCAST` 同源；Core 没有 AC/DC 事件，`UniwillClient.BatteryStateNotification` 是空实现）；开关与空闲阈值来自状态管道 `watch` 推送。AC/DC 切换时厂商重新应用 profile 亮度会使 owned cut 失效，托盘在电源侧变化时释放 cut、发一次幂等 `off=false` 并重启空闲时钟，新侧超时随即重新生效；配置推送把空闲改为不超时或把阈值抬过已空闲时长时，托盘释放 cut 并立即恢复亮度；UI 应用开关/颜色/效果/亮度后厂商重应用档案把键盘点亮，watch 帧的灯光计数变化让托盘释放 cut、补一次 `off=false` 并重启时钟，超时不会因此失效。托盘启动首个会话对账一次 `off=false`；Core 在服务停机或托盘管道无会话超过宽限时补一次恢复。
- 键盘灯光的设备能力、HID 协议、服务端动画循环与实测数据见 `keyboard-lighting.md`。

## 风扇模式与风扇曲线

- 契约面：`GetFanCurve`、one-way `SetFanTable`、`RestoreFanCurve`、回调 `UpdateFanCurveSetting`；没有 `SetFanMode`/`GetFanMode`，风扇模式是 `PerformanceMode.FanMode`，经 `UpdateProfile` + `ApplyProfile` 写入，已由 `profileConfig` 覆盖。
- `FanType` 只有 `Cpu=0`/`Gpu=1`；`FanMode` 内部 1=performance、2=standard、3=quiet、4=whisper，但 `UWManager` 只映射 1/2/3，其余静默落 2，whisper 表经 WCF 不可达；每侧 16 行，EC 只消费 `Id`/`UpT`/`DownT`/`Duty`。
- 曲线读写在厂商实现中不可达：AC/DC 曲线表后备字段只在自身 getter/setter 出现，两个 setter 零调用，`.ctor` 只初始化 `Default_Curve_Table`；`GetRamFanTable`/`SetRamFanTable` 取恒 null 表后不判空，必然 NullReferenceException。12 组探针在健康通道上全部 `FaultException Code=Receiver`，`ContractDump` 证明线形一致，是厂商缺陷。
- `RestoreFanCurve` 在 1.0.3.11 是纯读：只组装 `Default_Curve_Table` 的 performance/standard/quiet 三张表，方法内无 `PerfMode`/`ACPICtrl` 调用；12 组实测成功、每表 16 行、首次 31 ms，其余 0 ms；只读性依赖厂商版本。默认表由 `UWManager.Init` 经 EC 握手从 0xF00–0xF50 六个 16 字节块灌入。
- 默认表：`Duty` 是 EC 原始值不是百分比，本机 0–200；温度 55–89 °C，`255` 是无阈值哨兵；有效点之后是填充。`metrics.Fan.fields` 是 `CpuFanSpeed`/`GpuFanSpeed` + `CpuFanDuty`/`GpuFanDuty`；p3 用连续 `CpuFanSpeed` 断言（1207 → 1207）。`UpdateFanCurveNotification` 无调用点，回调不能作回读源。
- 真机 12 组默认表：AC/DC 逐字节相同（`RestoreFanCurve` 的 AC 参数只回填标签，数据同源）；有阈值的行数 m1 Cpu 8、m1 Gpu 9、m2 Cpu 7、m2 Gpu 7、m3 Cpu 5、m3 Gpu 6；升温阈值非严格递增（如 m1 Gpu 60/60/60），部分行 `down > up`（如 m1 Gpu 第 6 行 71 > 70）；首个 `up=255` 行可能仍带有效 `down`（m1 Cpu 第 8 行 down=89 duty=180）。所以安全规则不能按「严格递增」写，只能按「不低于原厂的攻击性」写。
- 注入点：`UWPerformance::_ZwxbWGvwcWMNvm7DUVlcP0RLo8l` 内三处 `ldfld UWFanCurveTable::{performance|standard|quiet}_table`，下一指令都是 `callvirt PerfMode::SetEcRamFanModeAsync`，正好 3 点；Whisper 点（`whisper_table`，另一方法）字段名不同，天然不命中。`SetRamFanTable`/`RestoreRamFanDefaultTable` 里同名字段的 `ldfld` 后接 `stloc`，也不会误命中。
- 写入链：`SetEcRamFanModeAsync` 是异步推送（表存字段后 `Task.Run` 落 EC）；EC 行地址 CPU 3840/3856/3872、GPU 3888/3904/3920，每行一次 1990 读改写；银行选择 3933/3934/3935 只出现在 `LoadFanModeDefaultTable`（读默认表前写 3933=253、3934=201、3935=模式序号），推送本身不写银行。实测切档后 EC 窗口 0xF00–0xF4F 逐字节等于推送表，`0xF5D–0xF5F` 随模式变化（模式 1=C8、模式 2=82）。
- 物理生效实测（`staging/FanEcProbe.cs` 只读直读 EC）：静置时 EC 不随表变化（任何表下的 duty 都恒约 20、rpm 约 1150）；CPU 持续负载下风扇模式决定转速——原厂模式 1 duty 55 / rpm 3157，模式 2 duty 65 / rpm 3724；强制表（全部有效行 up=40、duty=200）在同一负载下 duty 峰值 90 / rpm 4749，随后随温度回落。EC 不逐值执行表里的 duty（表值 200 实测峰 90），转速是 EC 内部闭环的输出；表内容只作控制输入。`metrics.Cpu.fields.Temperature` 空闲时常为空、负载下才出现，物理判据用 `metrics.Fan.fields`。
- 接管面：三档风扇模式（经 `profileConfig` 切档时推送）与默认曲线只读；曲线编辑经补丁 helper 在三个推送点接管（`UniwillManager.NucFixFanCurve::Resolve`），Whisper 表不接管。自定义行推送后重启厂商服务，新 Init 读回的仍是原厂行——重启会重置 EC 窗口，自定义表只活在本次服务生命周期内；实现因此在首次读到默认表时把 288 字节原厂基线持久化到注册表 `Baseline`，安全下限与「恢复默认」都以它为锚，而不依赖 EC 读回。

## 小键盘

- 探针：`staging/NumPadProbe.cs` 默认只读，`write` 参数才翻一次并留人工观察窗，`finally` 无条件还原；还原判据走 `KeyStateNotification`，getter 只作并列报告。
- 读路径可达：主端点 `GetCurrentKeyStates` 返回 `NumPad` 项（本机 `False`，与 WinKey/FnKey/DisableTouchPadToggle 同列）；键盘能力仍是 `KEY85`（无物理数字键盘），87 键经 NumLock 改键实现。
- 写入与回读不一致：写 `EnableKey(NumPad=True)` 后回调收到 `True`，但 2 秒内 getter 仍 `False`；同一次写入 `OsdNotification` 计数 0；经 UI 三次写开/关，Core 日志 `confirmed=True`、约 110 ms，但改键区始终是字母，原厂 NSS 自己的开关同样无效。回调确认只表示厂商接受值。
- 物理按键极性不可靠：人工按物理组合 7 次，每次 `OsdNotification(NumPad,0)` 且 `KeyStateNotification(NumPad=False)`；与 CapsLock 同类，渲染只能取系统 `GetKeyState(VK_NUMLOCK)`。
- 改键区由系统 NumLock 决定：物理 Fn+NumLock 后改键区出数字；`NumLockProbe.exe` 模拟一次 `VK_NUMLOCK` 即可翻转 toggle 并保持。数字键盘由 UI 在用户会话直接控制系统 NumLock；Core 是 LocalSystem、session 0，读不到也改不了用户会话键态。
- 键态读取三个坑：`GetKeyState` 的 toggle 位是「调用线程最后处理输入消息时」的状态，不泵消息读旧值；`GetAsyncKeyState` 最低位是「自查询以来是否按过」，不是 toggle；读前 `PeekMessage`：`PM_REMOVE` 可循环排空，`PM_NOREMOVE` 只能调用一次（套 `while` 会死循环；UI/OSD 用这种避免抢 WPF 输入）；写入后不要 `Thread.Sleep` 等生效。

## 功耗墙

- 契约面没有功耗墙操作：`IUniwillService` 的 41 个操作没有 PL1/PL2/TDP 参数面，`PerformanceMode` 只有 `CpuMode`/`DGpuMode`/`FanMode`；功耗墙在厂商内部是 EC 字节值，读写路径完整，缺的是参数面。IL 证据在 `staging/p57-all.il`；探针 `staging/PowerWallProbe.exe` 默认只读，写项 `finally` 无条件还原。
- 写路径：`PerfMode::SetEcPowerMode` → `SetEcPL1Value` → `ACPICtrl::Write(1923,byte)`，`SetEcPL2Value` → `Write(1924,byte)`；PL1/PL2 共用这对寄存器，不按档位分；「各档位功耗墙」是切档时把该档缓存值写回同一对寄存器。
- 默认值地址分两组，不是同一组：`GetEcDefaultPL1` 取 **1959(Mode1)/1840(Mode2)/1844(Mode3)**，`GetEcDefaultPL2` 取 **1960(Mode1)/1841(Mode2)/1845(Mode3)**，都按 `mode-1` 三路 switch 后 `ACPICtrl::Read`。本机实测默认：性能 65/90、平衡 45/65、省电 30/60。Mode=4 没有 EC 默认寄存器，`UWPerformance::Init` 硬编码 100/110。
- 单位是瓦特，EC 不夹取：写 1923/1924 为 60/85 与 70/95 都原样读回。厂商自己写过的取值范围是 15（Whisper Quieter 的 PL1）到 110（Mode4 的 PL2），自定义夹取以此为锚。
- 物理生效已实测：定负载下 65/90 墙持续 4033 MHz、90 °C、`CpuFanDuty` 60；30/60 墙持续 2837 MHz、82 °C、duty 32。`metrics.Cpu.fields` 只有 `Usage`/`Temperature`/`HostClockFrequency`/`MaxTurboFrequency`，**没有封装功耗字段**，物理判据只能用持续频率加温度/风扇旁证。
- Mode=4 就是狂暴（benchmark）：`ApplyBenchmarkMode(true)` 后 live pair 变 100/110，关闭后回到当前档位墙。
- 最后写者：切档、狂暴关闭、Whisper 退出都会重套当前档位墙，Core 不需要在 Whisper 退出后补写。Whisper 三档硬编码 Quieter=15/60、Quiet=20/60、Balanced=30/60，绕过档位缓存，不接管。
- 写回点恰好 8 处 `ldfld PL1/PL2`（四对），分布在 `UWPerformance::_LlMOCmkFArrhjHG0KIZ2VewWVXt`（狂暴，1 对）与 `_ZwxbWGvwcWMNvm7DUVlcP0RLo8l`（3 对）；四对各绑定 Mode 4/1/2/3 的 `Find` 谓词，四档各覆盖一次、无重复无遗漏。这两个方法无 exception handler、无转发点调用，与 29 点 catch pass 互不干扰。`stfld PL1/PL2` 8 处全在 `Init`，改那里需重启厂商服务才生效，所以注入点选写回点。
- 注入契约：保留原 `ldfld`，其后插入 `ldloc; ldfld Mode; ldc.i4.<0|1>; call`；helper 是新类型 `UniwillManager.NucFixPowerWall::Resolve(Byte original, Int32 mode, Boolean pl2)`，只引 BCL，`MaxStackSize` 加 2。原 `ldfld` 先执行，`List.Find` 返回 null 时 NRE 仍在原位抛出，不会退化成向 EC 写 0。
- 值通道：`HKLM\SOFTWARE\NUCFix\PowerWall` 的 REG_BINARY `Walls`，8 字节 `[M1PL1,M1PL2,M2PL1,M2PL2,M3PL1,M3PL2,M4PL1,M4PL2]`。helper 每次写墙都读它，所以改值不需要重启厂商服务，厂商自发的切档也带自定义值；缺失、长度不符、mode 越界或任何异常都回退到缓存值。真机实测覆写后切档得 70/95、50/70、35/65，狂暴得 95/105，服务 PID 全程不变。
- **`Registry.GetValue` 必须传完整基项路径**（`HKEY_LOCAL_MACHINE\SOFTWARE\...`）；相对子键路径抛 `ArgumentException`，会被 helper 的 catch-all 吞成静默回退。
- EC 第二进程可达：探针反射调用厂商 `ACPICtrl::Read/Write` 即可读写，无需提权；`ACPICtrl.cctor` 自建单例，每次调用自己 `CreateFile(shareMode=3)`。
- 落位约束：`patch --in X --to X` 会因 Cecil 持有输入句柄而共享冲突；`File.Replace` 不能跨卷。必须 staged/live 两步，且暂存目录与 System32 同卷（安装器用 `%ProgramData%\NUCFix\staging`）。`restore --prune` 在没有文件需要还原时会保留受管 `.bak`，探针收尾要按「基名 + 原厂哈希」显式删除。

## 显卡功耗墙

- 契约面同样没有参数面：`PerformanceMode.DGpuMode` 只是档位号，Core 让它跟随 CPU 档位，不是瓦数。GPU 功耗在厂商内部是 EC 字节值，自定义走功能补丁 + 注册表值通道。IL 证据在 `tools/inspect/il_dump.txt`；探针 `staging/GpuPowerProbe.exe` 默认只读，写项 `finally` 无条件还原；EC 1931 只读不写。
- 写路径：`PerfMode::SetEcOCConfigureTGP(bool,byte)` 把入参原值写 **EC 1860**（启用与关闭两条分支都写），启用时读 1859 `|5`、关闭时 `&251`；`SetEcOCDynamicBoost(bool,byte)` 把入参原值写 **EC 1862**，启用时 **1861=45**、1859 `|3`，关闭时 **1861=0**、1859 `&253`。
- 1859 位语义：**bit2 = cTGP 启用，bit1 = Dynamic Boost 启用，bit0 = 两者共用的「OC 生效」位**（两个 setter 都置位、都不清）。1861 只随 DB 启用位在 45/0 之间取值。
- **单位是 80 W 基座之上的瓦数偏移，不是绝对瓦数**。关掉 DB 后扫 1860，NVIDIA 侧上限精确等于 `80 + 值`：0→80.00、10→90.00、25→105.00、35→115.00、45→125.00 W，0–45 区间不夹取。DB 开启时上限再叠加一个动态量（不超过 1862），所以带着 DB 扫 1860 的读数是抖的，定标必须先关 DB。
- 默认值**不读 EC**：`GetDefaultCTGP`/`GetDefaultDynamicBoost` 是按 GPU 模块 + 档位的硬编码表（与 PL1/PL2 读 EC 1959/1840/1844 不同）。模块类型由 `PlatformInfo::_hGMjPXxmzqz4OPzhyTVAAoQr4QJ` 读 **EC 2003** 后按 48/64/80/96/112/128/144 阈值树映射到 `GPU_MODULE` 0..6；本机 EC 2003=80 → `GN20_E5`(4)。
- 本机原厂表（切档实测与反射调用厂商默认 getter 两路一致）：**性能 25/20、平衡 0/20、省电 0/0、狂暴 45/20**（CTGP/DB）。**值 0 ⇔ 启用位 false**，四档都成立，所以「0 表示关闭」与厂商自己的编码同构。
- 写回点 **19 处 `ldfld`**，在与 CPU 相同的两个 apply 方法里：`CTGP` 6（四对 + 两处计算读）、`bEnalbeCTGP` 5、`DB` 4、`bEnableDB` 4。两处计算读是 `CTGP > 10` 守卫与 `CTGP - 10`，派生出第三条写回路径、用 `ldloc.3` 传值而不是字段读；**只匹配「`ldfld` 紧跟 setter 调用」会漏掉这条路径**，覆写全部 `ldfld` 才能让派生路径跟着走。`GPU_DState` 4 处不在接管面内。
- 减 10 分支是条件性的：接电源时四档都不走它（覆写 25 落 EC 仍是 25，不是 15）。覆写值 ≤10 时 `>10` 守卫挡住减法，实测覆写 5 落 EC 就是 5，不会下溢。两处计算读都覆写，所以该分支无论何时被走到都用自定义值。
- Whisper 三档都用常量实参调 TGP(false,0)/DB(false,0)，无 `ldfld`，补丁够不到；实测三档都把 1859 压到 0x01、1860/1861/1862 全 0，退出 Whisper 厂商自己重套当前档位值。
- GPU D-state 走 `SetEcGPUDstate(byte)`，对 **EC 1931** 读改写 `(v & 248) + arg`；省电档置 2，其余档置 1。不是瓦数，不接管。
- 值通道：同一个键 `HKLM\SOFTWARE\NUCFix\PowerWall` 下的第二个 REG_BINARY 值 `GpuWalls`，8 字节 `[M1TGP,M1DB,M2TGP,M2DB,M3TGP,M3DB,M4TGP,M4DB]`。helper 每次写墙都读它，缺失、长度不符、mode 越界或任何异常都回退到缓存值。同键意味着安装器删整键时两个 blob 一并清掉。
- 覆写实测（对已打补丁的真机服务植 blob 后逐档重套）：blob `30/15、20/10、0/0、40/20` 时四档 EC 1860/1862 逐一等于 blob 值，**平衡档的 cTGP 启用位被从原厂的 false 抬成 true**（否则设了值也不生效），省电档 0/0 让两个启用位都落回 false；厂商服务 PID 全程不变，收尾还原 `match=True`。
- 启用位由值推导（`值 != 0`）与厂商原厂表同构，所以 blob 只存值、不存启用位；`ResolveEnable` 用 `cgt.un` 对 0 比较得布尔。
- 物理判据取 `nvidia-smi -q -d POWER` 的 Current Power Limit，它直接报告生效上限，不需要烤机负载。**显示器待机、dGPU 不工作时该读数不更新**（会停在旧值或 N/A），取数必须在 dGPU 醒着时做。
- `metrics.dGpu` 字段是 `Usage`/`CoreFrequency`/`MemoryFrequency`/`Memory`/`PState`/`Temperature`，`dGpu_basic` 是 `Usage`/`Temperature`，**都没有功耗字段**，所以监控不能作 GPU 墙的生效判据。

## 光条

- 「光条」是 lightbar（`IntelSDK.LightbarProfile`），不是 `ChassisLed`；IL 落 `staging/p57-*.il`；NSS 语义矩阵与彩虹聚焦的结论见本节。
- 四个主端点操作可达且是真实 EC 写入：`SetLightbarProfile` → `UWManager.SetLightbarProfile` → `UWLedLightBar.SetCurrentProfile`：存静态字段 → 写注册表（10 次 `URegistry.RegistryValueWrite`）→ 写 EC；`GetCurrentLightbarProfile` 返回静态字段。
- EC 层：`RGBLightbar_EC.ApplySetting`/`ApplyOnOff` 经 `ACPICtrl.Read/Write` 操作 1864/2018/2020 等端口，`R_level` 乘 2 后落字节；无不可达分支。
- 回调：profile 回调零调用点（`CurrentLightbarProfileNotification` 只有定义，`ProfileChangedHandler` 无 add/remove；真机 12 次写入计数 0），颜色/效果/呼吸只能主动回读；空闲定时器回调可达，`SetLightBarIdleTimerValue(5,false)` 后约 123 ms 收到 `ac=0 dc=5`。
- 注册表 `HKLM\SOFTWARE\Uniwill\RGBLightbar` 有 9 个 profile 值（`Effect_AC`/`R_AC`/`G_AC`/`B_AC` 与 DC 同形、`BreathingEnable`）与 `Timer_AC`/`Timer_DC`；本机取证前全 0、`BreathingEnable=0`、`Timer_AC=0`、`Timer_DC=30`，与 NSS 默认一致；`HidLightbar` 是另一套指示器配置，Core 不碰。
- 档位 0–100，服务不夹取：NSS `RgbMin=0`/`RgbMax=100`，hex 往返有损；真机写 `100|0|0`、`100|100|100`、`127|0|0`、`255|0|0`，注册表与回读原样保存；EC 侧乘 2 后 `conv.u1` 截断，Core 按声明面固定在 100。写→回读 send 0–22 ms、read 0–4 ms。
- 熄灭判据：主端点没有光条开关，`SwitchLightBarLED`/`QueryLightBarLedIdleTimer` 只在 `IUniwillConsoleService`，其客户端已改名屏蔽，Core 不连；NSS 的 `isEnabled(Color)=Color!=Black` 只用于派生界面开关。真机写 `0|0|0` 会落注册表，但 `Effect=Rainbow` 配 `0|0|0` 仍亮；物理熄灭必须 `Effect=Monocolor` 配 `0|0|0`。
- 两侧独立：写 DC `0|0|100` 后 AC 保持 `0|100|0`；写呼吸不动颜色；`SetCurrentProfile` 不判空即解引用两侧，任一侧 null 会让服务崩，Core 读改写前强制非 null，失败抛 `LightbarProfileNotFoundException`。
- 彩虹：服务接受但厂商不声明。`GetSupportedFeatures` 常量只含 `LightbarSingleColor`(4)，不含 `LightbarMultiColor`(5) 与 `ChassisLed`(1)；NSS 却把 AC 默认设为 Rainbow；真机写 `Effect=Rainbow` 落 `Effect_AC=1` 且回读 `Rainbow`。真机矩阵实测该效果物理可见（动态彩虹）；`Effect=Rainbow` 配 `0|0|0` 仍亮，熄灭必须 `Effect=Monocolor` 配 `0|0|0`。NSS 主界面控件与禁用态未动态验证，数据语义以 IL 为准。
- AC 侧空闲定时：真机写 `Timer_AC=5` 后回调可达，但 AC 供电下 8 秒后 profile 仍非 0、注册表定时仍为 5；物理是否熄灭未确认。DC 侧定时物理行为沿用人工观察结论。
- NSS 光条页没有重启回开：构造只 `LoadCustomDefaults`/`LoadClientDefaults`，`SetLightbarProfile` 调用点都在用户动作；`_previousProfile` 只存进程内，存档色全 0 时用白色兜底。
- 空闲上限 5 小时：NSS `IDLE_MAX_INT=18000`；Core 范围 `0`–`18000`，比键盘窄；真机写 5 秒后 9 秒观察窗内 profile 与注册表不变，写 0 后回读 0。
- 空闲执行者：`SetLightBarIdleTimerValue` 只存值与写注册表，`UWLedLightBar.SetIdleTimer` 不启动计时；倒计时与关灯在 console 客户端（`TimerCloseLed` → console 端点 `SwitchLightBarLED` → `RGBLightbar_EC.ApplyOnOff`），该客户端被改名屏蔽。主端点没有瞬态开关，所以本产品由 Core 以一次持久 profile 写表达熄灭（当前电源侧 `Monocolor` + `0|0|0`，捕获该侧后回读确认），恢复写回捕获值。
- 补丁规格无需改动：两个转发点都在 19 个 `IUniwillServiceCallback` 站点内，已被 29 点规格覆盖；探针末步写回基线，回读与注册表逐值相等（`restore MATCH`），服务 PID 不变。

## 屏显与显示色彩

- 探针：`staging/P58Probe.cs`（`build-p58probe.cmd` 编译），逐项还原，服务 PID 不变。
- 屏显开关：`EnableOnScreenDisplay(bool)` 置静态标志并写 `HKLM\SOFTWARE\Uniwill\OSD\Enable`（DWord 1/0），注册表是唯一回读源。
- 事件源：同一标志门控 `OsdCodeReportHandler`；开启态写 FnKey 收到 1 条 `OsdNotification`，关闭态 0 条；WCF 写键锁也触发屏显事件，不只物理热键。
- 服务端 `UWOSD::Osd_Event` 全是 EC 码分派（读 ACPI → 执行动作 → 上报），没有渲染代码；渲染原本是 NSS 的事。
- 触控板有两个切换键：键盘 Fn 组合键不受 EC bit3 控制；触控板左上角双击切换键受 `EnableKey(DisableTouchPadToggle)`（EC 1958 bit6）控制。该位只影响双击键与 type-10 吐司，不碰本体、不碰镜像；NSS 的触控板行（资源名 `TrackPadString`）接的就是该位。
- 本体切换在固件/驱动层：物理生效 + 写 HKCU `PrecisionTouchPad\Status\Enabled` 镜像 + 报 `TouchpadOn`(2)。外部写镜像（含 `WM_SETTINGCHANGE` 广播）无物理效果；`UniwillConsoleShell` 启动只监控该镜像键，变化时读 `Enabled` 经 `ReportTouchStatus` 上报，是本体吐司的来源。

status 极性按类型不同，不能统一取反：

| 类型 | status 含义 | 渲染 |
|---|---|---|
| `WindowsKeyLock`(6) | 启用标志：锁定写上报 0、解锁 1 | 反向文案（0→已锁定） |
| `FnLock`(3) | 未锁定=1，锁定=0 | 反向 |
| `CapsLock`(5) | 开=0；vendor status 实测不可靠 | 屏显进程 Raw Input 本地触发，文案取系统 `GetKeyState(VK_CAPITAL)` |
| `TouchpadOn`(2) | `state?1:0`，本体状态（固件层切换写镜像并上报） | 同向 |
| `DisableTouchpadToggle`(10) | 禁用标志：1=双击切换键被禁用 | 反向文案（1→切换键 关） |
| `AirplaneMode`(1) | `SwitchAirplane()` 结果 | 同向 |
| `PerformanceMode`(0) | `SwitchNextProfileIndex()` 即 `ProfileIndex`（1/2/3） | 性能档吐司；Whisper 开启时先关覆盖再返回保留档 |
| `RGBKeyboardBrightness`(9) | `FnCycleLight()` 返回元组 `Item2`，循环 1→2→0，对应 0/50/100% | 亮度吐司 |
| `MicrophoneMute`(8) | 0/1 切换，status0=静音开 | 已接入 |
| `NumPad`(4) | vendor status 实测恒 0 | 屏显进程 Raw Input 本地触发，文案取系统 `GetKeyState(VK_NUMLOCK)`；裸按 NumLock 与 UI 改数字键盘都会弹 |
| `PowerAdapter`(7) | 全程序无上报点 | 屏显进程自研：进程启动即 `EnsureHandle` 建隐藏窗口、用 `GetSystemPowerStatus` 建 AC 基线，`PBT_APMPOWERSTATUSCHANGE`/`PBT_APMRESUMEAUTOMATIC` 同路径重读比较，只在 `ACLineStatus` 真变化时吐司且受渲染开关门控；钩子按句柄安装（`HwndSource.FromHwnd`），因为 `EnsureHandle` 触发 `SourceInitialized` 时视觉树尚未挂接 |

- 屏显延迟实测：CapsLock 从按键边沿到厂商 `OsdNotification` 稳态约 194–202ms（首按冷启可达 300–420ms）。本地 Raw Input 触发几乎即时，故 CapsLock/NumPad 改由屏显进程本地渲染，Core 丢弃这两类的厂商码且不推进 `osdSeq`。Raw Input 触发后 `PeekMessage`+`GetKeyState` 读数即时正确，无需本地跟踪态。
- 命令项确认实测（打补丁后端、Core 控制台、`CoreCli set` 回执 `elapsedMs`）：`profileNext` 约 300–550ms，`benchmarkToggle` 约 280–500ms；把这两项的回读节拍从 100ms 改成 25ms 复测无可辨差异（`profileNext` 491–755ms、`benchmarkToggle` 282–504ms）。耗时由 EC 回读与厂商状态翻转主导，回读节拍不是瓶颈。
- 显示色彩数据面：5 个已保存模式各写一组范围内值，`GetSavedDisplayModes` 与注册表 `Display\DisplayColor\Color<Index>` 逐值相等；厂商 clamp 对范围内值无投影，`Contrast` 的 float→DWord 无损失，未写模式不受影响。
- 回调 `Current` 正确（活动模式 true，其余 false），编辑保存模式用 `GetSavedDisplayModes` 回读；`RecoverDisplayMode` 对 5 个模式回到出厂值；`EnableDisplayModeManagement` 后 `ModeEnable` 跟随写入。
- 色温厂商不夹取（3000–12000 原样保存），滑条 4000–10000 是产品决定；编辑 Reading/Custom 后厂商新建 `Color3`/`Color4` 子键，值等于出厂默认，属首次写入正常行为。
- 注册表值名是 `Temperature` 不是 `ColorTemp`；`Display\DisplayColor` 还有 `ModeEnable` 与 `ModeIndex`。
- 物理生效链断在被改名的 `UniwillConsole.exe`：apply 链最终调 `ConsoleDisplayApplyColorNotification` → console 端点回调；服务自带 `DisplayModel.DisplayColorSetting::Apply`（gamma ramp）零调用点，是死代码；`displayMode` 在本机同样是纯数据面。
- `EnableDisplay(bool)` 忽略入参、无条件调 `OffDisplay()`，语义是关屏，不暴露；`RecoverDisplayMode` 对不存在索引不判空直接解引用，必然 NullReferenceException，写入口必须先校验。
- 观察窗：`staging/ConsoleObserveProbe.cs`（`build-consoleobserve.cmd` 编译）把组件改回原名并拉起，留 `--hold <秒>` 确认内置屏亮度/对比度/色温/RGB、外接屏影响与 Windows 色彩管理冲突；随后按映像路径结束、改名回屏蔽态；记录两名 SHA-256 与硬链接，断言厂商 PID 不变、字节仍原厂。
- 观察窗结论：厂商 gamma ramp 作用于所有输出，不是只内置屏，且与 Windows 色彩管理冲突（内屏偏红、两屏对比度加深，切换 Windows 色彩配置文件后恢复）；厂商没有任何模式不调整色彩，默认屏蔽是保持色准的正确方式。

## 系统监控指标

- 探针：`tools/repro/ContractProbe.exe watch ws://localhost:58594/UniwillService <秒>` 订阅全部 11 种 `SysMonType` 并打印每通道全部字段；末尾 `StopMonitoring` 是厂商全局停推送，跑前停 UI/Core，跑后重启 Core 让其重新订阅。
- 本机实测（空闲与多核负载结果一致，负载时 `Fan` 由 3654/3558 升到 4436/4329 RPM、Duty 60→80）：
  - `Memory`：`Usage` 百分比数字；`MemoryUsableSize`/`MemoryTotalSize` 自带 `GB`；`MemoryFrequency` 自带 `MHz`。
  - `dGpu`：`Usage` 百分比数字；`CoreFrequency`/`MemoryFrequency` 自带 `Mhz`；`Memory` 自带 `GB`；`PState` 与 `Temperature` 为数字。
  - `dGpu_basic`：仅 `Usage` 与 `Temperature`；与 `dGpu` 同时推送时以 `dGpu` 为准，缺失键由 basic 补。
  - `iGpu`：`Usage` 百分比数字；`SliceGraphicsFrequency`/`UnsliceGraphicsFrequency` 自带 `Mhz`；`Memory` 自带 `GB`；`Temperature` 为数字。
  - `Network`：`Upload`/`Download` 自带 `Kbps`。
  - `Battery`：`Percent` 百分比数字；`TimeRemaining` 插电恒 -1；`Abnormal` 0 表示正常；`CycleCount` 为数字；`DesignCapacity` 自带 `mWh`；`DesignVoltage`/`Voltage`/`Current` 为纯数字（按 V/A 显示）。
  - `Storage`：单盘 `Index=1`；`Model`/`Type`/`Interface` 为文本；`Usage` 百分比数字；`Temperature` 为数字；`PowerOnHours`/`PowerOnCount` 为数字。
  - `Fan`：`CpuFanSpeed`/`GpuFanSpeed` 为 RPM；`CpuFanDuty`/`GpuFanDuty` 是 EC 原始值不是百分比，UI 不显示。
- `Cpu`：`Usage` 百分比数字、`Temperature` 为数字、`HostClockFrequency`/`MaxTurboFrequency` 自带 `Mhz`。厂商对该通道约每秒交替推送一帧空 `Data` 与一帧真实字段；逐秒采样可见空/满交替。Core 忽略空帧、保留最后一次真实样本，否则 1 秒 watch 与空帧同相时界面会长期显示空。
- 温度按 °C、风扇按 RPM、使用率按 %；与 NSS 界面数值的目视对照由用户完成。
- OSD 观察窗：`staging/observe-osd.ps1` 无人值守跑完机械面并自行还原；UI `--set-once` 开启、UIA 点击关闭，自启键与进程随开关增删并清零；写键锁触发吐司后前景窗口不变、topmost、4 秒内自动隐藏、FnLock 写回原值。极性链自洽：锁定写→status=0→「Fn 键已锁定」，解锁→status=1→「Fn 键已解锁」。屏幕观感与各热键吐司已人工确认。

## 基线状态

- `System32\UniwillService\` 下的 `UniwillConsole.exe` 不在原位，同目录有 `1UniwillConsole.bak`，SHA-256 与 DriverStore 的 `UniwillConsole.exe` 一致；经基线还原重建目录项后链接计数为 1（与 DriverStore 是两份独立文件），字节仍是原厂。
- 硬链接不变量约束的是「绝不原地写」，不是「始终保持双链接」；`UniwillService.exe` 当前与 DriverStore 副本也是两份独立文件，两边链接计数 1，字节都是原厂；baseline 的 Hardlinks 只记录仍为双链接的文件。
- 改名是刻意为之：NUC 默认色彩管理是错的，改名后 `UniwillConsole.exe` 无法启动，屏幕色彩交给 Windows 自身管理；长期保持不影响 `UniwillService` 与控制台运行，无额外报错。
- 基线仍以屏蔽态记录：T0 按现状记录 `1UniwillConsole.bak`，不作为异常上报；`vendorConsole` 写项把这对名字变成用户开关，默认屏蔽；`verify` 对启用态豁免、`restore` 归一回屏蔽名，任意开关态下卸载/回滚都能通过基线校验。
- 还原不能假设文件名与 INF copy 列表一致，必须按 manifest 逐项比对；还原到屏蔽态是正确行为。
- 取舍：沿用改名控制组件是否启动，不反编译、不改厂商二进制；启用只改名，进程由厂商服务下次启动/会话切换拉起；屏蔽改名后按映像路径结束进程。
- 基线键锁态：Win 键开启（`keyWinLock=false`）、Fn 锁开启（`keyFnLock=true`）。

## 安全观察

- 三个端点绑定 `http://+:58594`（所有网络接口），不是仅回环；双向回调意味着任何能连上该端口的进程都可订阅硬件通知；本机防火墙是否拦截未验证。
- 新 Core 只连 `127.0.0.1`，不改绑定；在不可信网络使用前需要验证并收紧防火墙。

## 基线清单

见 `baseline/manifest.json`：全部关键文件 SHA-256、服务配置、设备映射、端点、NSS 包身份与自启链。
