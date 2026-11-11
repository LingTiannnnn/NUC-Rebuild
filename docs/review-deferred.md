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

## P3.2.4：基准互斥只在 Core 写入口保证

后端在基准开启时仍接受 `ApplyProfile`、`UpdateProfile` 与被动散热，只有写 Whisper 会关闭基准；直接绕过 Core 的 WCF 客户端仍可造成冲突。当前由 UI 锁灰与 Core 守卫拒绝冲突写入，未修改厂商服务行为。

## P3.2.4：Whisper 类型会重置后端帧率

`SetWhisperModeType` 会把 FPS 重置为该风量档默认值（平衡 60、低噪声 40、更低噪声 30）。UI 固定先写类型再写目标帧率；外部调用方只写类型时，目标帧率会被后端重置，Core 不保存/回放旧帧率。

## P3.2.4：性能配置只校验目标档位

`profileConfig` 写入后只回读并比对目标档位，不检测其他档位是否被外部改动；`ProfileSetting` 通知只更新对应档位缓存。完整三档一致性校验延后。

## P3.3：回放轮内已确认项不重复

服务在回放轮内重启可能重置已确认项；按「已完成项不重复」的设计，本轮不会补写，下一次 Core 启动才按状态文件重放。是否在轮内重新校验已确认项并补写，延后决定。

## P3.3：基准开启时回放直接部分失败

基准开启时回放被 Core 守卫拒绝，每项尝试 3 次后整轮 `partial`，不会等基准关闭后自动继续；继续需要下一次 Core 启动。是否把守卫拒绝视为暂停而非失败，延后决定。

## P3.3：状态保存失败只进日志

状态文件保存失败只写 `core.log`，快照 `restore.error` 不体现；已确认的硬件写入不回滚。是否需要 UI 可见或重试保存，延后决定。

## P4：原生 NSS 启动任务按 State 直接读写

安装器通过 `SystemAppData\<包族名>\NucSoftwareStudioStartupTask\State` 读取和关闭原生启动任务，没有调用 `Windows.ApplicationModel.StartupTask` API；门禁验证了 State 2→1→2 的读写与恢复，但未在下次登录时实测任务是否启动。若某些 Windows 版本忽略直接写入，需要在系统设置中手动关闭该启动任务。

## P4：管道 ACL 仍允许 BuiltinUsers

安装器没有收紧 `\\.\pipe\NUCFix.Core.v1` 的 ACL，仍是创建者与 `LocalSystem` 完全控制、`BuiltinUsers` 读写。按安装用户收紧需要 Core 读取允许的 SID 配置；WCF 端点本身无认证，ACL 不构成机密边界，收紧延后。

## P4：回滚降级路径未单独注入

卸载在 T0 损坏时的降级路径由 p4 门禁实测；回滚与卸载共用 `RestoreVendorBinary` 分支，但门禁没有在安装中途同时破坏安装器自己的 T0 再触发回滚。注入需要改写 snapshot 之后、失败之前的 T0，暂无独立用例。

## P5.1：数字键盘特性已报告但写入不生效

本机 `GetSupportedFeatures` 报告 `KeyNumPad`，但键盘能力为 `KEY85`（无数字键盘），`EnableKey(NumPad)` 写入 6 秒内不回读变化。目录保留 `keyNumPad` 为未接管，UI 只显示「本组其余 2 项尚未接管」。若后续设备带数字键盘，需要重新取证后再接管。

## P5.1：OSD 没有读回接口

`EnableOnScreenDisplay(bool)` 只返回厂商 SDK 的布尔结果，没有对应的 getter，`GetCurrentKeyStates` 也不包含 OSD。缺少回读就无法满足「写入/回读断言齐」，因此 `keyOSD` 保持未接管。

## P5.1：键锁不进入默认值文件

`console-defaults.json` 仍只包含性能与电池的 10 项。键锁没有可依据的跨机型默认值，恢复默认值不重置用户的键位偏好；键锁仍可通过快捷开关页单独修改，并经 Core 期望状态回放。

## P5.1：键锁的跨重启持久化未单独验证

门禁验证了键锁写入、回读、状态文件落盘、同键间隔与 Core 启动回放；没有重启整机验证厂商 EC 是否在冷启动后保留键锁状态。即使 EC 不保留，Core 也会在稳定窗口后按存档值回放；冷启动后的实际时延与厂商服务初始化顺序仍需后续阶段实测。

## P5.1：WinKey 去抖阈值来自实测

WinKey 同一键连续写入的去抖约 800 ms，Core 固定 1 秒间隔；该阈值来自本机探针，不是厂商契约。不同固件版本可能需要更长间隔，门禁的同键写回断言会暴露回归。

## P5.2：显示设置只接管已保存模式选择

`displaySettings` 目录项保留为未接管：亮度、对比度、色温、RGB 自定义颜色、`UpdateDisplayMode` 编辑保存模式、`RecoverDisplayMode` 与 `EnableDisplay`/`EnableDisplayModeManagement` 都不在本阶段。当前设置页只渲染「显示模式」一行。

## P5.2：显示模式回读依赖回调

`GetCurrentDisplayMode` 是 one-way，回读依赖 `DisplayModeCallback(Current=true)`；Core 最多等 2 秒，超时记为 `TimeoutException`。如果厂商服务未开启显示模式管理或回调丢失，`displayModeKnown` 会保持 false，设置页禁用该行。门禁只覆盖本机回调正常路径，未覆盖回调丢失时的 UI 重试。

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

## P5.6：基准模式与曲线写入的互斥未实测

厂商 `SetRamFanTable` 只写 EC RAM 索引，IL 中看不到基准分支，但 `ApplyProfileIndex`/`ApplyCurrentSetting` 会重套风扇模式，基准期间写曲线是否被覆盖或覆盖基准散热策略未知。曲线不可写，本切片无需该守卫；若后续接管曲线写入，按最严处理与基准互斥，并补真机取证。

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
