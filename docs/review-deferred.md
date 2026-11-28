# 审查延后项

本文件记录暂不实施的审查问题。除注明由侧边任务处理的条目外，不改变对应代码、脚本或文档行为。

## P2：等待后的健康断言缺少独立覆盖

真实后端的 `Wait-Dump` 已要求 `lastError` 为空且 `errorSource=none`，随后再次检查同一条件，因此该断言不能独立失败。候选修复是等待 3 秒后重新读取 dump，确认后续 watch 帧没有污染健康样本；暂不修改现有断言结构。

## P2：PLAN 的 dry-run 命令参数不完整

P3.1.6 部分文字只写 `NUCFix.Patcher restore --dry-run` 返回 0，但服务运行时还需要 `--stop-service` 才能通过服务状态保护。实际门禁使用 `--dry-run --stop-service`，该组合在 dry-run 下不会停止服务。相关文字校准延后。

## P3：Git 行尾规则是路径白名单

`.gitattributes` 当前只覆盖指定目录，新的安装载荷目录若不在规则内，仍可能受到全局 `core.autocrlf=true` 的换行转换影响。此项由侧边任务处理，本阶段不修改 `.gitattributes` 或 baseline。

## P3：`ErrorPrimary` 没有 `MinValue` 保护

请求错误和 stale 文案直接格式化 `lastRefreshUtc`。当前所有终态写点都同时设置终态与时刻，因此 `00:00:00` 分支不可达；未来新增写点需要维持成对赋值。防御性保护或重构延后。

## P3：探针只发送一次的自检覆盖的是本地发送失败

现有探针重试用例通过未启动客户端得到 `send-failed`，验证了重试谓词，但没有覆盖生产中的「发送成功 → Core 返回 stale → 未连接快照不补发」链路。更完整的假管道集成测试延后。

## P3：busy 文案存在短暂相位竞态

`_phase` 通过 Dispatcher 异步更新，`_writable` 在客户端线程同步变化。拒绝连接后的极短窗口内点击刷新，仍可能记录为 `send-failed` 而非 `busy: local`。该问题只影响短暂外观，不扩大当前修复范围。

## P3.2：profile 应用后的 benchmark/passive 回落

UI 写入 `benchmarkMode` 当下可 `confirmed/observed=true`，但 `profile` 应用后真机可能把 live 回落为 `false`，`desired` 仍保留 `true`；`passiveCooling` 也可能被之后的 profile 重新应用改写。p3 已记录该回落、在末尾按原值恢复并通过；是否将 benchmark 留在控制集合、或在应用结束后二次校验/重写，延后决定，不阻塞 P3.2 关闭。

## P3.2.4：狂暴互斥只在 Core 写入口保证

后端在狂暴开启时仍接受 `ApplyProfile`、`UpdateProfile` 与被动散热，只有写 Whisper 会关闭狂暴；直接绕过 Core 的 WCF 客户端仍可造成冲突。当前由 UI 锁灰与 Core 守卫拒绝冲突写入，未修改厂商服务行为。

## P3.2.4：Whisper 类型会重置后端帧率

`SetWhisperModeType` 会把 FPS 重置为该风量档默认值（平衡 60、低噪声 40、更低噪声 30）。UI 固定先写类型再写目标帧率；外部调用方只写类型时，目标帧率会被后端重置，Core 不保存/回放旧帧率。

## P3.2.4：性能配置只校验目标档位

`profileConfig` 写入后只回读并比对目标档位，不检测其他档位是否被外部改动；`ProfileSetting` 通知只更新对应档位缓存。完整三档一致性校验延后。

## P3.3：回放轮内已确认项不重复

服务在回放轮内重启可能重置已确认项；按「已完成项不重复」的设计，本轮不会补写，下一次 Core 启动才按状态文件重放。是否在轮内重新校验已确认项并补写，延后决定。

## P3.3：狂暴开启时回放直接部分失败

狂暴开启时回放被 Core 守卫拒绝，每项尝试 3 次后整轮 `partial`，不会等狂暴关闭后自动继续；继续需要下一次 Core 启动。是否把守卫拒绝视为暂停而非失败，延后决定。

## P3.3：状态保存失败只进日志

状态文件保存失败只写 `core.log`，快照 `restore.error` 不体现；已确认的硬件写入不回滚。是否需要 UI 可见或重试保存，延后决定。

## P4：原生 NSS 启动任务按 State 直接读写

安装器通过 `SystemAppData\<包族名>\NucSoftwareStudioStartupTask\State` 读取和关闭原生启动任务，没有调用 `Windows.ApplicationModel.StartupTask` API；门禁验证了 State 2→1→2 的读写与恢复，但未在下次登录时实测任务是否启动。若某些 Windows 版本忽略直接写入，需要在系统设置中手动关闭该启动任务。

## P4：管道 ACL 仍允许 BuiltinUsers

安装器没有收紧 `\\.\pipe\NUCFix.Core.v1` 的 ACL，仍是创建者与 `LocalSystem` 完全控制、`BuiltinUsers` 读写。按安装用户收紧需要 Core 读取允许的 SID 配置；WCF 端点本身无认证，ACL 不构成机密边界，收紧延后。

## P4：回滚降级路径未单独注入

卸载在 T0 损坏时的降级路径由 p4 门禁实测；回滚与卸载共用 `RestoreVendorBinary` 分支，但门禁没有在安装中途同时破坏安装器自己的 T0 再触发回滚。注入需要改写 snapshot 之后、失败之前的 T0，暂无独立用例。

## 数字键盘不在能力目录内

`EnableKey` 的 NumPad 分支走 `KeyLockSetHandler`、`GetCurrentKeyStates` 的 NumPad 项走 `KeyLockGetHandler`，两者在厂商内部都转发到 `IUniwillConsoleService` 的实现，不走 EC——与 WinKey/FnKey 的 `EcKeySetting` 路径不同。**但主端点的 `GetCurrentKeyStates` 实测确实返回 `NumPad` 项**，所以回读源存在，接管不需要连 console 端点。仍未确证的是写入是否生效：P5.1 在 KEY85 上记录为不生效，BIOS 放开小键盘后需重测。本机键盘能力仍声明 `KEY85`（无物理数字键盘），87 键经 NumLock 改键实现。极性采集需要 `keyOsd=true`。取证手段与实测结果见 `docs/recon.md` 的小键盘段；写入与极性确证前该项不进目录。

## OSD 只渲染已确定极性的类型

屏显已接管：`keyOsd` 写 `EnableOnScreenDisplay`，回读走 `HKLM\SOFTWARE\Uniwill\OSD` 的 `Enable`（无 WCF getter），事件经 `OsdNotification` 进缓存并由第二条管道推给 `NUCFix.Osd.exe` 渲染。厂商服务端只做 EC 码分派与上报，没有任何渲染代码，所以接管必须自带屏显。

status 的极性按类型不同，已确定的有：`WindowsKeyLock` 的 status 是启用标志（锁定写上报 0、解锁写上报 1，真机实测），渲染按反向文案；`FnLock` 反向、`TouchpadOn` 与 `DisableTouchpadToggle` 同向（`SyncTouchPadStatus`/`SyncDisableTouchpadToggleStatus` 的 `state?1:0`）、`AirplaneMode` 同向、`PerformanceMode` 的 status 是 `ProfileIndex`（1 高性能 / 2 均衡 / 3 省电）。`RGBKeyboardBrightness` 已接入（status 为三档索引 0/1/2 → 0/50/100%）；`CapsLock` 渲染改取系统键态（vendor status 实测不可靠）；`MicrophoneMute` 已接入（实测 status0=静音开）；`NumPad` 因 BIOS 关闭延后；`PowerAdapter` 厂商无上报点（见下），电源吐司由屏显进程自研电源状态检测承担。

## 充电速率厂商没有实现

`FeatureType.BatteryChargeRate = 21` 只是枚举成员：`GetSupportedFeatures` 两个分支的硬编码清单都是 3,4,6,8,9,10,11,12,13,14,17,22，不含 21；三个 WCF 端点没有任何充电速率操作；电池 EC 路径只有充电上限位（1977）与 `IsChargeFullOver24hrs`（1990）；注册表 `BatteryCharging` 只有 `Mode`/`Custom_ChargeLimit`。唯一带 Rate 的 `SystemInfoModel.BatteryInformation.DischargeRate` 只被 `GetBatteryDeviceInfomation` 赋值、全程序集无消费点，Battery 监控字段里也没有速率。这一项已从目录移除而不是标记延后。

## 电源适配器事件厂商没有上报点

OSD 上报 helper `_eypIohAng4WcawOFdWbeyJaYuqb(OsdType, Int32)` 全程序 16 个调用点（IL 23310–23706）覆盖 type 0/1/3/4/5/6/8/9 与三个 sync 函数，**没有 type 7（PowerAdapter）的上报点**。观察窗实测插拔电源不产生 `OsdNotification`，属厂商无实现而不是检测缺陷；已从待实测清单移除，渲染器继续忽略该类型。

## 色温滑条范围是产品决定

厂商不夹取色温：3000/4000/5000/6500/7500/9000/10000/12000 全部原样保存。因此滑条范围是产品决定而非厂商契约，定为 4000–10000、步长 100，覆盖厂商 5000/6500 默认。

## P5.1：键锁不进入默认值文件

`console-defaults.json` 仍只包含性能与电池的 10 项。键锁没有可依据的跨机型默认值，恢复默认值不重置用户的键位偏好；键锁仍可通过快捷开关页单独修改，并经 Core 期望状态回放。

## P5.1：键锁的跨重启持久化未单独验证

门禁验证了键锁写入、回读、状态文件落盘、同键间隔与 Core 启动回放；没有重启整机验证厂商 EC 是否在冷启动后保留键锁状态。即使 EC 不保留，Core 也会在稳定窗口后按存档值回放；冷启动后的实际时延与厂商服务初始化顺序仍需后续阶段实测。

## P5.1：WinKey 去抖阈值来自实测

WinKey 同一键连续写入的去抖约 800 ms，Core 固定 1 秒间隔；该阈值来自本机探针，不是厂商契约。不同固件版本可能需要更长间隔，门禁的同键写回断言会暴露回归。

## P5.10：显示色彩的物理生效依赖厂商色彩组件

`displaySettings` 是「色彩编辑 + 色彩管理总开关 + 厂商组件开关」的 umbrella 目录项，本身不是写项。数据面全通：五个已保存模式的亮度 AC/DC、对比度、色温与 RGB 逐值保真，恢复默认回到出厂值，`ModeEnable` 跟随写入。但 apply 链最终走 console 端点回调，服务自带的 gamma ramp 实现是零调用点的死代码，所以物理生效取决于 `UniwillConsole.exe` 是否在位并被拉起。

组件屏蔽态下编辑只改厂商存档与注册表；启用只改名，进程要等厂商服务下次启动或会话切换才出现，本次会话看不到物理变化。内置屏的实际效果、以及外接屏是否受影响（用户当前用外接屏），由观察窗人工确认，门禁只验证数据面。观察窗结论：厂商 gamma ramp 作用于所有输出，且与 Windows 色彩管理冲突（内屏偏红、两屏对比度加深，切换 Windows 色彩配置文件后恢复）；厂商没有任何模式不做颜色变换，所以在 Windows 有色彩管理文件时默认屏蔽组件是保持色准的正确方式，启用只作为用户显式选择。

`EnableDisplay(bool)` 不接管：厂商忽略入参、无条件调 `OffDisplay()`，语义是关屏而不是开关显示管理。`displayModeRecover` 不进期望状态也不回放，否则每次启动都会抹掉用户编辑。

## P5.2：显示模式回读依赖回调

`GetCurrentDisplayMode` 是 one-way，回读依赖 `DisplayModeCallback(Current=true)`；Core 最多等 2 秒，超时记为 `TimeoutException`。如果厂商服务未开启显示模式管理或回调丢失，`displayModeKnown` 会保持 false，显示页禁用该行。门禁只覆盖本机回调正常路径，未覆盖回调丢失时的 UI 重试。

## P5.2：显示模式不进入默认值文件

`console-defaults.json` 仍只包含性能与电池的 10 项。显示模式没有跨机型默认值，恢复默认值不改用户的显示偏好；显示模式仍可通过显示设置页单独修改，并经 Core 期望状态回放。

## P5.2：显示模式的跨重启时延未单独验证

门禁验证了显示模式写入、回调回读、状态文件落盘与 Core 启动回放；厂商服务自身也会持久化当前模式，门禁没有重启整机验证冷启动后两者先后顺序。若厂商服务在 Core 回放前自行套用另一模式，用户可能看到一次短暂切换。

## P5.3：键盘灯仍未接管灯条、逐键与效果模式

灯条、机箱灯、逐键颜色、效果模式（呼吸/波浪/彩虹等）、速度与方向仍不接管；P5.4 已接管两侧空闲熄灭。单区颜色写入会把 profile 归一为 `Monocolor`（`ColorLength=1`、`Speed=0`、`Direction=None`），这会覆盖用户上次的非单色效果；在这台 KEY85 上 UI 只提供单色语义，属于本阶段范围。

## P5.3：开关回读依赖厂商注册表

WCF 契约没有 `GetKeyboardLedsEnabled`，Core 只能回读 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power`。路径或值名随厂商升级变化时开关会变成未知（不会默认成开），需要按版本重新取证；值缺失时 UI 禁用开关行，CLI 写入仍会尝试并由回读超时报告失败。

## P5.3：AC/DC 切换未做实机插拔

真机取证确认 NSS 与厂商服务都用 `PowerLineStatus`/`GetSystemPowerStatus`，服务在电源状态变化时调用 `ApplyCurrentSetting` 重应用对应侧亮度；门禁只验证两侧亮度与空闲定时器的独立写入/回读、当前电源标记与快照字段，没有物理拔插电源并观察键盘亮度或空闲定时的切换。后续可在受控电源事件下补一次端到端断言。

## P5.3：开关关闭时颜色/亮度仍写入 profile

真机探针确认关闭状态下写 profile/亮度不会改变 `Power`，因此 UI 允许在关闭时保存颜色/亮度并在开启时生效；空闲定时器不点亮键盘，关闭状态下也直接写入并回放。如果未来固件把 profile 写入重新点亮，UI 需要改为关闭时锁灰或写入后重关。门禁的 `Power` 不变断言会暴露该回归。

## P5.4：暖色只显示请求色与旧状态迁移

厂商服务在 `R>230`、`B<20` 时把绿色乘 0.7 并写回 profile。Core 现在尊重该行为：发送用户请求色、不做逆缩放，`desired` 与状态文件保存请求色，快照 `keyboardColor`/`lastWrite.observed` 保留厂商实际值；回读接受请求色或投影色，live 已满足时跳过 setter。UI 按产品决定只显示请求色，不显示实际色，暖色校准因此不可见。状态文件升级到版本 2；加载版本 1 时丢弃暖色 `keyboardColor`（硬件保留旧色，页面显示 `—`），冷色与其它项保留，避免旧预补偿值在首次回放中再暗 30%。若后续产品希望显示厂商实际色，需要重新讨论该决定。

## P5.4：空闲熄灭只验证设置与回读

`GetIdleTimerValue()`/`SetIdleTimerValue` 与注册表 `Timer_AC`/`Timer_DC` 已在真机确认；门禁写入原值之外的档位并分侧回读、断言另一侧不变、注册表一致，然后恢复原值。物理 5 秒熄灭依赖厂商 console/EC，门禁不等待真实熄灭；非预设值（如 10 秒）只在 UI 显示「非预设」，不自动改写。若固件改为按索引而非秒返回，快照与注册表的对比会暴露。

## P5.3：旧控制台会干扰灯光真值

观察窗内 NSS 在收到 profile/亮度回调后可能套用自己的保存 profile，导致真机颜色/亮度与 Core 刚恢复的值不同。生产安装器会禁用 NSS 自启并在安装时阻止旧控制台运行；p3 在写灯光前调用 `Stop-OldConsole`，门禁结果不代表 NSS 同时运行时的行为。

## P5.6：风扇曲线读写接口在厂商实现中不可达

`UWPerformanceData` 的 AC/DC 曲线表后备字段全库只出现在自己的 getter/setter，两个 setter 零调用，`.ctor` 只初始化 `Default_Curve_Table`；`GetRamFanTable`/`SetRamFanTable` 取表后不判空直接 `ldfld`，必然 NullReferenceException。12 组只读探针在「新通道 + 健康前置调用成功」的条件下全部得到 `FaultException Code=Receiver`，`ContractDump` 证明线形一致，因此是厂商缺陷而非我方契约问题。曲线编辑不接管，风扇格只接管风扇模式与默认曲线只读展示。判别方法与 IL 位置见 `docs/recon.md`；厂商换版本后需重新取证再决定是否接管。不通过给厂商二进制追加 IL 补丁来「修好」这两张表——那超出补丁规格的 29 个转发点范围。

## P5.6：`RestoreFanCurve` 的只读性依赖厂商版本

Core 用 `RestoreFanCurve` 取厂商默认曲线，依据是本版本 `RestoreRamFanDefaultTable` 只读 `Default_Curve_Table`、方法内无任何 `PerfMode`/`ACPICtrl` 调用。该操作名义上是「恢复默认」，换厂商版本后可能真的写 EC。Core 未加运行时二进制哈希守卫：Core 现无该机制，安装器状态文件在 console 形态与 p3 门禁下不存在，强加会破坏门禁。当前约束是进程内只取一次、失败只置 `fanCurveDefaultsKnown=false` 且不影响其它读取项，并由 p3 断言读取后风扇转速仍上报、验收窗口内无新增事件。

## P5.6：曲线安全下限与高温锁定是未来口径

若后续厂商版本使曲线可写，写入需以厂商默认表为基准设硬下限（每点 duty 不低于默认值的 80%）、高温段（默认升温阈值 ≥80 °C）不低于默认值、温度阈值严格单调递增，越界在 Core 写入口拒绝。80% 与 80 °C 来自方案论证（占空比与风量近似线性、散热能力随风量次线性增长，降 20% 约占散热能力 12–16%，且高温段被锁死），不是厂商契约。权威默认表只能取自 `RestoreFanCurve`，不能用「当前表」当基线，否则用户已调低的表会成为新下限。本切片不实施。

## P5.6：狂暴模式与曲线写入的互斥未实测

厂商 `SetRamFanTable` 只写 EC RAM 索引，IL 中看不到狂暴分支，但 `ApplyProfileIndex`/`ApplyCurrentSetting` 会重套风扇模式，狂暴期间写曲线是否被覆盖或覆盖狂暴散热策略未知。曲线不可写，本切片无需该守卫；若后续接管曲线写入，按最严处理与狂暴互斥，并补真机取证。

## 功耗墙没有参数面，自定义需要扩大补丁规格

厂商的 PL1/PL2 是 EC 字节值：写经 `ACPICtrl::Write(1923/1924)`，默认值经 `GetEcDefaultPL1/2(PowerMode)` 从 EC 1841/1845/1960 读回，缓存在 `UWPowerModeData`，由 `UWPerformance::Init` 一次灌入。WCF 三个端点都没有功耗墙操作，`PerformanceMode` 只有三个模式字段，因此现有契约下无法按档位设瓦数。数据面完整、参数面缺失，与风扇曲线的恒 null 表是同一类缺陷但成因不同：曲线是表从未初始化，功耗墙是值有来源却没有对外入口。

自定义需要改厂商 IL，最小注入面是 `Init` 里 8 处 `stfld PL1/PL2`，或把两个 getter 包一层（只覆盖 Mode 1/2/3）。Mode 4 的 100/110 与 Whisper 的 30/60、15/60、20/60 是硬编码，不走缓存。现有 Patcher 生成器只改 catch handler，实施前要先加新的生成能力，并补 EC 单位、上下限、夹取与最后写者的真机取证。安全下限不能套用风扇曲线的 80% 口径，需按功耗与散热的关系另行论证。IL 证据与待取证项见 `docs/recon.md` 的功耗墙段。

## P5.17：p3 的同键间隔断言对无关耗时敏感

p3 用「写回调用耗时 ≥700 ms」作为 1 秒同键间隔被执行的代理判据。该耗时等于 1000 ms 减去两次 apply 之间其它工作占掉的时间，因此键锁写入与状态文件读取只要慢约 80 ms 就会跌破阈值，而间隔机制本身仍在生效（实测调用阻塞 618 ms 而非立即返回）。`ApplyGapMs`/`IsKeyLockItem`/`WriteGap` 与 `WriteRunner` 的标记时机均未改动。真正的不变量是两次 apply 的间隔 ≥1000 ms，脚本已算出 `$keyWinIntervalMs` 但只报告不断言。收口方向是改断言间隔本身、保留调用耗时作为辅助报告，而不是放宽阈值；本轮未改，避免为了让门通过而动判据。

## 小键盘接管：写入生效但确认源弱于 getter

取证结论是「可以做，但确认方式要退一档」。写 `EnableKey(NumPad)` 对硬件真实生效（人工观察窗确认 87 键改键区出数字），但主端点 `GetCurrentKeyStates` 不跟随（写后 2 秒仍为 `False`），而厂商对 WCF 写不发 `OsdNotification`。唯一可用的确认源是 `KeyStateNotification` 回调——实测写入时收到 `NumPad=True`，它反映厂商接受的值而不是硬件键态，比 getter 回读弱。

接管的落地方式已定：`PerformanceControls` 加 `keyNumPad`，`Apply` 调 `EnableKey(KeyType.NumPad, …)`，`Read` 走缓存（`StateCache.SetKeyStates` 补 `KeyType.NumPad`），`Engine.Set` 对该项改用缓存值做 `WriteRunner` 的确认轮询；目录 shortcuts 组加项（23/17→24/18），`SelfTest` 反转「keyNumPad 已移除」的断言，`DesiredStateStore.TryKeyFor` 加回放键，设置页加行（7→8），渲染侧 `OsdCodes` 加 `case "NumPad"` 并改取系统 `GetKeyState(VK_NUMLOCK)`（厂商 status 实测恒 0，与 CapsLock 同一类缺陷）。

未做的理由是收尾时不想在当天最后一步引入一个需要全量重跑 p2/p3/p4 且确认语义更弱的新写项；方向与改动面都已在上面写清，随时可按此实施。

## P5.7：光条彩虹不接管，尽管服务接受写入

厂商 `GetSupportedFeatures` 的硬编码清单只声明 `LightbarSingleColor`，不含 `LightbarMultiColor`；但 NSS 的客户端默认 profile 把 AC 侧设为 Rainbow，真机写 `Effect=Rainbow` 也被服务接受并落注册表 `Effect_AC=1`。能力声明与实际行为不一致，无法判断彩虹在本机是完整支持还是未声明的残留路径。本切片只接管单色：被写侧 `Effect` 固定 `Monocolor`，未写侧原样保留，UI 不暴露彩虹开关，只在厂商当前为彩虹时提示「应用后改为单色」。若后续要接管，需要先确认彩虹的硬件效果与厂商能力声明的关系，再决定是否把 `lightbarMultiColor` 转已接管。

## P5.7：光条开关记忆不持久化

开关行的还原记忆（`lightbarLastColorAc/Dc`）只存在 Core 进程内的 `StateCache`，不进期望状态文件：`DesiredStateStore.Load` 会拒绝任何非回放键，塞记忆键需要改存储契约与版本，代价大于收益。Core 是长驻服务，记忆可跨 UI 重启；Core 或厂商服务重启后记忆丢失，UI 开启时回退白色 `100|100|100`，与厂商 NSS `SetPreviousProfile` 的兜底一致。若后续要持久化，应作为独立的非回放存储而不是混进回放集。

## P5.7：console 端点的光条开关未使用

`IUniwillConsoleService.SwitchLightBarLED(bool)` 是厂商唯一的光条开关操作，但该端点的客户端是服务自己拉起的 `UniwillConsole.exe`（本机默认由 `vendorConsole` 改名屏蔽，端点无客户端），Core 只连主端点。本切片用厂商自己的模型（RGB 全 0 即熄灭）表达关闭，不新增第二个 WCF 客户端。若后续需要真正的开关语义（例如保留颜色但断电），要先取证 console 端点是否允许多客户端、`ReportUniwillConsoleReady` 的前置要求，以及会不会干扰厂商 OSD/热键。

## P5.7：光条物理效果由人工确认，门禁只验证数据面

p3 断言的是应答、快照 live、注册表与期望状态文件，以及「未写侧不被改动」「熄灭保留记忆」这类数据不变量；光条是否真的点亮、变色、呼吸、到点熄灭由取证探针的观察窗人工确认。门禁不驱动图像采集，也不假设 EC 写入必然产生可见光。厂商换版本或换机型后需要重新人工确认。

## P5.7：`HidLightbar` 注册表子树未取证

`HKLM\SYSTEM\CurrentControlSet\Services\UniwillService\SOFTWARE\Uniwill\HidLightbar` 是另一套指示器配置（Audio/BatteryChargeState/CpuFrequency/Rainbow/Solid/VoiceAssistant），与本机实际走的 `HKLM\SOFTWARE\Uniwill\RGBLightbar` + EC 路径不同。本切片不触碰该子树，也没有取证它与光条硬件的关系。若后续机型走 HID 指示器路径，需要重新取证再决定接管面。

## P5.5：IL 生成器的默认值构造只覆盖当前站点

`CreateDefault` 只发出 `ldnull` 或布尔零，没有 `conv.i8` 与结构体默认值。当前 29 个站点中 28 个返回 `Void`、1 个返回 `Boolean`（`Ldc_I4_0` 合法），没有 Int64、枚举或结构体返回。站点形状变化时需要同时扩展生成器。

## P5.5：switch 表的分支重定向是死代码

`CollectBranchesTo` 用 `ins.Operand == target` 判定分支目标，对 `Instruction[]`（switch 跳转表）永不匹配。实测 `switch-to-site=0`，直接分支已正确重定向。厂商代码若在站点方法内引入 switch，需要单独处理表项。

## P5.5：catch 改写作用于方法内所有 handler

`CloseHandlers` 改写方法内每个 handler 的 `TryEnd`，而不只是新增的那个。当前 29 个方法都只有一个站点且 `preEH=0`，不受影响；厂商版本若在同一方法内出现多个 try 块，需要收窄到目标 handler。

## P5.5：`AlreadyPatched` 按方法跳过

只要方法里存在一个同名 catch，整个方法就被视为已打补丁而跳过。与上一条同一前提：当前每个方法只有一个站点，跳过整个方法等价于跳过该站点。

## P5.5：`VerifyCommand` 不比对启动项 Approved

`VerifyStartup` 接收规格里的 `ApprovedHex` 却不参与比对，只校验 Run 值是否存在与内容。安装器侧的 `RegistryStartup.Matches` 已覆盖 HKCU `NssStartupGuard` 的 Approved 校验，`patcher verify` 的比对边界见 `docs/installer.md`。

## P5.5：`StartupGuard.SafeName` 的字符折叠不是单射

管道名里的不同字符折叠后可能同名，导致互斥过严。只影响奇异管道名，方向是 fail-safe（误拒并以退出码 4 报冲突）。

## P5.5：安装器没有 `recover` 命令

回滚在 `snapshot` 及更早阶段跳过基线校验，`patched` 及之后阶段在 T0 不可读时自愈成 `Degraded`，锁死链条已断开。不新增单独的状态清理命令。

## P5.5：设置页发送被拒时只有断连路径保留暂存

`Apply()` 在控制服务断连时直接返回，暂存批次保留。其余拒绝路径（已有写入在进行、canonical 校验失败）仍会清空暂存；统一处理需要跨三个页面与 `IWriteProgress` 契约，暂缓。

## P5.5：停机不取消在途 WCF 调用

`Engine.Stop` 用 `Join(5000)` 封顶，worker 是后台线程，超时后照常走完收尾；连接阶段另有 `OpenTimeout` 5 秒上限。实测 `channel.Abort()` 0 ms 返回但打不断在途 `Open`（仍跑满 5 秒超时），因此「先 Abort 再 Join」换不来可测收益，当前不采用。若要更快停机，方向是收紧 Join 预算或把连接尝试移出 worker。

## P5.12：Core 服务没有 SCM 失败恢复

安装器创建 `NUCFixCore` 时只设置描述，没有配置 failure actions，进程级崩溃后 SCM 不会自动拉起。候选方案是 `ChangeServiceConfig2` 设 restart 5/10/30 秒、reset 86400 秒，只对 Core 服务、不动厂商服务，干净停止不被拉起。暂不实施：它与安装器「先按名强杀 Core 再删服务」的顺序有交互，需要完整 p4 证明 `Test-Clean` 的无服务/无进程残留断言不被恢复动作打破。worker 顶层护栏落地后主要崩溃源已消除，恢复策略的收益进一步下降。

## P5.18：NSS 任务恢复对中断残留不自愈

`NssStartupTask.Restore` 在备份说「键不存在、也不是我们创建的」时空转，而 `Matches` 要求键确实不存在。安装 `startup` 阶段先写阶段标记再改注册表，进程在两者之间中断就会留下「键已创建、备份未存」的状态，回滚因此必然失败；状态文件留存后预检拒装，脱困要手工删状态文件。回滚顺序保证此时厂商二进制已回原厂、服务已拉起，设备是安全的。收口方向：`!Found && !Created` 且键存在且 `State==1`（`Disable` 唯一会写的值）时删键回到捕获态。本轮不做，因为它需要删/建真实任务键才能实测，且会把 p4 的中断残留用例从「断言失败但设备安全」翻成「断言回滚成功」。

## P5.18：渲染进程退避耗尽即退出

`OsdClient` 的重连预算（1/2/4/8/10 秒）耗尽即触发 `Exhausted`，进程退出，由 UI 在 10 秒冷却后重拉。热键由该进程承载，所以 Core 恢复而 UI 没开时，热键要等下次登录才回来。热键本身必须经 Core 写入才生效，Core 不在时按键无法生效，因此这不扩大断连期间的功能损失。收口方向：热键开着时不因退避耗尽退出（改为按最大延迟持续重连），或给渲染进程一个不依赖 UI 的监督。前者要改「Exhausted 仍退出」的现行口径与 OSD 生命周期真值表。

## P5.18：UI 只在快照到达时对账屏显进程

`SyncOsdAutostart` 的唯一调用点在 `ApplySnapshot` 里，而 Core 断连只报相位、不发快照，所以断连期间 UI 不会重拉已退出的渲染进程。Core 恢复后第一份快照即触发对账，UI 开着时热键随之回来。收口方向是 UI 侧加一个与冷却同周期的定时对账，或让渲染进程常驻（见上一条）。

## P5.18：Core 与厂商断连时热键仍无反馈

渲染器只在 `SendIntent` 本地失败时弹「控制服务已断开」。意图发送成功但 Core 连不上厂商服务时，写入失败不合成屏显帧（`ApplyWriteOutcome` 只在 `Confirmed` 时合成），按键同样静默。收口方向是 Core 对热键驱动的失败写入推一条失败帧，需要新增文案与极性口径。

## P5.18：新起的渲染进程在拿到首帧前不弹反馈吐司

`RenderFlag` 的初值是「不画」，未知标志保持上一个已确定值。所以一个刚起、还没收到任何帧的渲染进程即使热键注册成功、意图发不出去，也不弹「控制服务已断开」。生产里这个窗口很短：UI 只在快照到达（Core 在线）时重拉渲染进程，新实例约 1 秒内就拿到 `enabled=true`；登录自启时 Core 可能还在启动。观察窗里用「Core 停着仍强行保活」的辅助循环会稳定造出这个静默态。默认静默是为了守住「关屏显只关渲染」——默认画会在屏确实关着时违反用户开关。收口方向是给渲染进程一个不依赖首帧的屏显开关来源，或让 Core 在会话建立时无条件推一帧已确定的标志。

## P5.18：强杀渲染进程后屏显管道会话可能卡在占用态

观察窗实测：强杀 `NUCFix.Osd` 后，新起的渲染进程按约 25–33 秒周期反复退出（退避预算耗尽），期间热键注册成功但按键不产生任何 Core 意图；重启 Core 后同一渲染进程稳定存活、按键立即生效。`OsdPipeServer.PushLoop` 在会话建立时就会推一帧（`first=true`），连上即重置退避预算，所以周期自杀意味着它根本没连上。候选机制：`AcceptLoop` 在 `_activeClient==1` 时直接丢弃新连接，而该标记只在 `PushLoop` 返回后清零；客户端被强杀后若 `server.IsConnected` 未及时转假、`TryWrite` 又因缓冲而继续成功，会话就永不退出。本轮未改管道代码。p3 只断言「UI 把进程拉起来了」，不断言「拉起来的进程连上了管道」，所以门抓不到这一条。收口方向是给 `PushLoop` 加会话存活判据（写失败/客户端消失即退出），并把 p3 的断言从进程存在改成管道会话建立。

## P5.18：热键注册失败对用户不可见

注册失败只写 `%LOCALAPPDATA%\NUCFix\hotkeys.log`，UI 没有读取渲染进程注册状态的通道。设置页录入侧已有试注册探测与 self/external/invalid 分类，所以缺口只在「注册成功之后被别的程序占住」与「登录时就被占住」两种情形。收口方向是屏显管道加一条注册状态上报，或 UI 读日志尾行；前者要扩管道契约。

## P5.18：`rewrite` 与 patch 输入哈希的手动路径

`rewrite` 不带 `--original-sha256` 时不建受管 `.bak` 就替换目标目录项，没有任何原厂哈希守卫；全仓库无门或工具调用它，是纯手动诊断命令。`patch` 的输入哈希与实际读取是两次打开（TOCTOU），但安装器路径先停厂商服务、再复核 staged≠原厂与 live==staged，且落位层只在目标等于原厂时才建 `.bak`，否则安装器直接抛错；手动 `patch` 写的是暂存路径。收口方向是 `rewrite` 在目标为厂商二进制且无 `--original-sha256` 时拒绝。

## P5.18：环境 ACL 未加固

`%ProgramData%\NUCFix` 不做 ACL 加固，首装前可被本地低权用户占位并预植状态文件或 staging；仓库所在盘对 `Authenticated Users` 可写，而门禁提权运行其产物。单账户机上暂无可利用者。与管道 ACL 项同类，多账户部署前需要一并收。
