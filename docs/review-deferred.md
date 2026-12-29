# 审查延后项

范围：暂不实施的审查问题、已定取舍、厂商能力缺口与后续方向。
用法：带 `[候选]` 的条目有收口方向；`[不修]` 是已定取舍或不可达项，不要重复上报；`[取证]` 需要补实测再决定。
不在这里：取证事实与 IL 证据 → `docs/recon.md`；当前实现口径 → `docs/core.md`、`docs/ui.md`、`docs/installer.md`。

## Core 写与回放

### 等待后的健康断言缺少独立覆盖 [候选]
`Wait-Dump` 已要求 `lastError` 为空且 `errorSource=none`，随后重复同一条件，不能独立失败。方向是等待 3 秒后重读 dump，确认后续 watch 帧不污染健康样本；暂不改现有断言结构。

### profile 应用后的 benchmark/passive 回落 [候选]
`benchmarkMode` 写入当下可 confirmed，但 `profile` 应用后真机可能把 live 回落为 false，`passiveCooling` 也可能被后续 profile 改写；p3 记录该回落并在末尾恢复。是否二次校验/重写未定。

### 狂暴互斥只在 Core 写入口保证 [不修]
厂商在狂暴开启时仍接受 `ApplyProfile`、`UpdateProfile` 与被动散热，只有写 Whisper 会关闭狂暴；直接绕过 Core 的 WCF 客户端仍可冲突。当前由 UI 锁灰 + Core 守卫拒绝，不改厂商行为。

### Whisper 类型会重置后端帧率 [不修]
`SetWhisperModeType` 把 FPS 重置为风量档默认值（平衡 60、低噪声 40、更低噪声 30）；UI 固定先写类型再写目标帧率；外部只写类型会被重置，Core 不保存/回放旧帧率。

### 性能配置只校验目标档位 [候选]
`profileConfig` 写入后只回读目标档位，不检测其他档位是否被外部改动；`ProfileSetting` 只更新对应档位缓存。完整三档一致性校验延后。

### `benchmarkToggle` 不复用 Guard 已读的性能状态 [候选]
`benchmarkToggle` 由 `PerformanceControls` 在确认后读一次 `PerformanceState`（`GetCurrentState`，服务端含 EC 读）来定方向，而 Guard 前一步已读过同一状态。复用可省一次往返与一次 EC 读，但方向决策点会前移，厂商物理键或 NSS 在这两步之间翻转时会被忽略，与「目标在 apply 时按 live 计算」的约定冲突；保持现状语义。

### 回放轮内已确认项不重复 [候选]
服务在回放轮内重启可能重置已确认项；按「已完成项不重复」的设计，轮内不会补写，下一次 Core 启动才按状态文件重放。是否轮内重新校验并补写，延后决定。

### 狂暴开启时回放直接部分失败 [候选]
狂暴开启时回放被 Core 守卫拒绝，每项尝试 3 次后整轮 `partial`，不会等狂暴关闭后自动继续；继续需要下一次 Core 启动。是否把守卫拒绝视为暂停而非失败，延后决定。

### 状态保存失败只进日志 [候选]
状态文件保存失败只写 `core.log`，快照 `restore.error` 不体现；已确认的硬件写入不回滚。是否需要 UI 可见或重试保存，延后决定。

### 旧 Core 读到新回放键会丢弃整份状态 [候选]
`DesiredStateStore.Load` 对不可回放键抛异常并丢弃整份 `desired.json`，不是只丢那一项。`cpuPower.*` 与 `gpuPower.*` 都会触发：降级到不认识这些键的版本前必须先手工删该文件。方向是按键跳过未知项而不是整份拒绝，但那会改变「状态文件要么全有效要么不用」的现有契约，需要单独定夺。

### 键锁不进入默认值文件 [不修]
`console-defaults.json` 只含性能与电池 10 项；键锁没有跨机型默认值，不进文件。主页「恢复默认值」按代码追加把键锁重置为产品默认（Windows 键开、Fn 锁定、屏显关），仍经 Core 回放；单改不受影响。
### 键锁的跨重启持久化未单独验证 [取证]
门禁验证了写入、回读、状态文件落盘、同键间隔与 Core 启动回放；没有重启整机验证厂商 EC 是否在冷启动后保留键锁。即使 EC 不保留，Core 也会在稳定窗口后按存档值回放。

### WinKey 去抖阈值来自实测 [不修]
WinKey 同键连续写入的去抖约 800 ms，Core 固定 1 秒；阈值来自本机探针，不是厂商契约。不同固件可能需要更长间隔，门禁的同键写回断言会暴露回归。

### p3 的同键间隔断言对无关耗时敏感 [候选]
p3 用「调用耗时 ≥700 ms」代理 1 秒同键间隔，该耗时受两次 apply 之间其它工作影响；真正的不变量是两次 apply 间隔 ≥1000 ms。方向是改断言间隔本身、保留调用耗时作辅助报告；暂不改判据。

### 暂存保留策略按页不同 [候选]
断连时各页都由连接门槛直接返回、暂存保留；显示页在写入停止或 `failed>0` 时也保留暂存，风扇、功耗墙、性能配置、灯效、设置五页的 `ApplyCompleted` 无条件清空。发送被拒（已有写入在进行、canonical 校验失败）时全部清空。统一处理需要跨页与 `IWriteProgress` 契约，暂缓。

### 特性未知时行级仍渲染成不支持 [候选]
一级格已把 `featureCount<0` 渲染成「特性未知」；设置页行与光条可用性仍直接按特性集合判定，特性读取失败时性能/电池组内的门控行显示「本机不支持」。方向是把 `featuresKnown` 传到行级判定。

## UI / OSD / 热键

### busy 文案存在短暂相位竞态 [不修]
`_phase` 由 Dispatcher 异步更新，`_writable` 在客户端线程同步变化；拒绝连接后的极短窗口点击刷新，可能记 `send-failed` 而非 `busy: local`。只影响短暂外观。

### 显示模式回读依赖回调 [不修]
`GetCurrentDisplayMode` 是 one-way，回读依赖 `DisplayModeCallback(Current=true)`，Core 最多等 2 秒，超时记 `TimeoutException`。回调丢失时 `displayModeKnown=false`，显示页禁用该行；门禁只覆盖正常路径。

### OSD 只渲染已确定极性的类型 [不修]
已接管 `keyOsd`、`OsdNotification` 与第二条管道；各类型极性见 `docs/recon.md`；`PowerAdapter` 无厂商上报点，由屏显进程自研检测；未确定类型继续忽略。

### 显示模式的跨重启时延未单独验证 [取证]
门禁验证了写入、回调回读、状态文件落盘与 Core 启动回放；厂商服务也持久化当前模式，冷启动后两者先后顺序未实测。若厂商先套用另一模式，用户可能看到一次短暂切换。

### AC/DC 切换未做实机插拔 [取证]
取证确认 NSS 与厂商服务都用 `PowerLineStatus`/`GetSystemPowerStatus`，服务在电源变化时重应用对应侧亮度；门禁只验证两侧亮度/空闲独立写入、当前电源标记与快照字段，没有物理拔插观察切换。

### 渲染进程退避耗尽即退出 [候选]
`OsdClient` 重连预算 1/2/4/8/10 秒耗尽即 `Exhausted`，进程退出，由 UI 10 秒冷却后重拉。热键由该进程承载，Core 恢复而 UI 没开时热键要等下次登录；方向是热键开着时不因退避耗尽退出，或给渲染进程独立监督。

### UI 只在快照到达时对账屏显进程 [候选]
`SyncOsdAutostart` 只在 `ApplySnapshot` 调用；Core 断连只报相位、不发快照，断连期间不会重拉已退出的渲染进程。Core 恢复后首份快照触发对账；方向是定时对账或让渲染进程常驻。

### Core 与厂商断连时热键仍无反馈 [候选]
渲染器只在 `SendIntent` 本地失败时弹「控制服务已断开」；意图发送成功但 Core 连不上厂商时，写入失败不合成屏显帧，按键同样静默。方向是 Core 对热键驱动的失败写入推一条失败帧，需要新增文案与极性口径。

### 新起的渲染进程在拿到首帧前不弹反馈吐司 [候选]
`RenderFlag` 初值是「不画」；刚起、未收到任何帧的渲染进程即使热键注册成功、意图发不出去，也不弹断开提示。生产窗口很短，默认静默是为了守住「关屏显只关渲染」；方向是提供不依赖首帧的开关来源，或 Core 在会话建立时无条件推一帧已确定的标志。

### 强杀渲染进程后屏显管道会话可能卡在占用态 [候选]
强杀 `NUCFix.Osd` 后，新渲染进程约 25–33 秒周期反复退出，期间热键注册成功但按键无 Core 意图；重启 Core 后稳定。候选机制是 `OsdPipeServer.AcceptLoop` 在 `_activeClient==1` 时丢弃新连接，而该标记只在 `PushLoop` 返回后清零；`server.IsConnected` 未及时转假、`TryWrite` 因缓冲继续成功，会话就不退出。方向是给 `PushLoop` 加会话存活判据，并把 p3 断言从进程存在改成管道会话建立。

### 热键注册失败对用户不可见 [候选]
注册失败只写 `%LocalAppData%\NUCFix\logs\hotkeys.log`，UI 没有读取渲染进程注册状态的通道。录入侧已有试注册探测与 self/external/invalid 分类；缺口在「注册成功后被别的程序占住」与「登录时被占住」。方向是管道加注册状态上报，或 UI 读日志尾行。

### FnLock/WinLock 的厂商 OSD 通知时机未实测 [取证]
CapsLock/NumPad 的「按键→厂商 `OsdNotification`」已实测约 190–210ms（首按冷启 300–420ms），这两项已改由屏显进程 Raw Input 本地触发。FnLock/WinLock 仍是厂商回调，本地无读点；若要评估另找触发源，需人工按 Fn+ 组合键，用 `staging/OsdLatencyProbe.cs`（已带回调与按键打点）量出「按键→回调」时机，并同步其 HKLM OSD 开关的开启与还原。

### 命令项回读节拍固定 100ms [不修]
主管道 `set` 的回读循环用 `ConfirmPollMs=100`，热键命令项也走这条。实测命令项确认耗时 `profileNext` 约 300–550ms、`benchmarkToggle` 约 280–500ms；把这两项单独改成 25ms 节拍复测无可辨差异（491–755ms / 282–504ms），耗时由 EC 回读与厂商状态翻转主导。保持 100ms，不再压缩；其他写项未单独评估。复现脚本 `staging/run-osd-command.ps1`（打补丁、起 Core 控制台、`CoreCli set` 取 `elapsedMs`、还原）。

### 其余吐司项仍等厂商回调 [不修]
CapsLock/NumPad 已由屏显进程 Raw Input（`INPUTSINK`、不按设备名过滤）本地触发，按下即弹，Core 按类型丢弃这两项的厂商码。剩余项不本地接管：FnLock/WinLock 是 EC 侧状态、本地无 API；触控板本体在固件层、无软件写点（切换键位已由 Core `keyTouchpadLock` 接管，本体吐司仍走厂商回调）；Airplane/Microphone 无本地读点；RGB 亮度只有 `FnCycleLight` 循环、没有独立事件源。

### WPF 首帧地板约 1.4 秒 [不修]
最小对照探针（裸 `Window` + 一个 `TextBlock`，`staging/WpfStartupProbe.cs`）首帧约 1435ms，本控制台自有构造与连接约占 380ms。地板由 JIT、依赖属性注册与渲染线程决定，自有部分继续压缩收益低，已停手；惰性构造与空闲预加载只消化页构造成本。

### NGen 预编译与骨架先出 [不修]
NGen 预编译需要框架目录写权限与更新对账，且与「不引入 MSBuild / 不做安装包」的构建口径冲突；先显示空壳再填内容只让首帧画面提前，可交互时间不变。两者都不做。

### 灯效页行分块构造 [候选]
灯效页 13 行在首次进入时一次性构造。空闲预加载已把这段移出点击路径，只有预加载被连续写入长期打断时才会落回点击时构造；届时可按可见区域分块构造，前提是先固定行高与滚动结构。暂不实施。

## 托盘 / 状态管道

### `TickKeyboardPower` 在 worker 上同步写 [候选]
`Engine.cs` 在 `_queue.Take(250)` 之前 inline 跑 `WriteRunner.Run`，`apply()` 没有内部超时、受 WCF `SendTimeout`(10s) 支配；`TickPerformanceProfile` 的 inline 写属同一类。触发面窄（开关已知为关时按 Fn 亮度键），且 `keyboardLedsEnabled` 的回读是本地注册表读：健康后端下耗时 = apply + 一次读，通道卡死时排队 `set` 的 5s 超时由通道本身决定，不是恢复写造成的。改成 fire-and-forget 入队会把恢复写排到已入队的显式关灯写之后。方向：两处一起改，入队 body 校验期间没有更新的显式 `keyboardLedsEnabled` 意图再写。

### 常驻 watch 的 1s 兜底与 500ms watchdog [不修]
1s 是缓存比较、不是设备轮询，`KeyboardChanged` 在时是变化即推；watchdog 对 `Watching` 会话是 2 次/秒纯开销。worker 的 250ms 是主要唤醒源，收益有限。

### watch 被拒后的 1s 热重连 [候选]
客户端连接成功即把退避清零，托盘指向诊断管道（版本错配或误指）时约每秒重连一次；Core 侧对拒绝每实例只记一行日志。方向：被拒时保留退避或拉长重连间隔。

### 托盘状态客户端没有活性探测 [候选]
`watch` 推送只在配置变化时写，客户端不收到帧是稳态而非异常，不能用「N 秒无帧」判死。方向：用 `ping` 请求做活性探测（需要把应答与会话存活区分开），不能用帧超时。

### `idle` 应答不区分「已应用」与「已跳过」 [候选]
`{"ok":true}` 只表示请求被接受；开关/亮度/电源未知时 Core 跳过写但托盘仍把它当成功，熄灭被跳过时托盘会持有所有权到下一次按键。恢复方向已由 Core 侧待补重试闭合；熄灭方向仍是语义缺口。方向：应答带 `applied`，托盘所有权以实际结果为准。

### 空闲熄灭的硬崩溃恢复依赖外部事件 [候选]
键盘：Core 进程崩溃时无法在停机路径恢复已应用的熄灭，硬件会停在亮度 0，直到托盘按键、厂商重应用 profile 或下一次熄灭周期；方向仍是状态文件持久化 cut 标志。光条已闭合：cut 捕获写入状态文件 `memory` 段（`lightbarIdleCut*`），下次 Core 启动写回并清掉。

### HID 写失败的空闲恢复不重试 [不修]
`KeyboardHidBrightness.TrySet` 真失败（接口不在、句柄打不开）只写日志、不重试；只有未知前提的跳过走待补重试。持续失败重试只会刷日志。

## 安装器 / Patcher / 安全

### Git 行尾规则是路径白名单 [不修]
`.gitattributes` 只覆盖指定目录；新的安装载荷目录若不在规则内，仍可能受全局 `core.autocrlf=true` 影响。新增载荷目录时同步扩规则。

### `ErrorPrimary` 没有 `MinValue` 保护 [不修]
请求错误与 stale 文案直接格式化 `lastRefreshUtc`；当前所有终态写点都同时设置终态与时刻，`00:00:00` 分支不可达。未来新增写点需要维持成对赋值；防御保护或重构延后。

### 探针只发送一次的自检覆盖的是本地发送失败 [候选]
现有探针通过未启动客户端得到 `send-failed`，验证了重试谓词；没有覆盖「发送成功 → Core 返回 stale → 未连接快照不补发」链路。更完整的假管道集成测试延后。

### 原生 NSS 启动任务按 State 直接读写 [取证]
安装器通过 `SystemAppData\<包族名>\NucSoftwareStudioStartupTask\State` 读写，没有调用 `Windows.ApplicationModel.StartupTask` API；门禁验证了 State 2→1→2 与恢复，但未在下次登录实测任务是否启动。若某些 Windows 版本忽略直接写入，需要手动关闭该任务。

### 管道 ACL 仍允许 BuiltinUsers [候选]
`\\.\pipe\NUCFix.Core.v1` 仍是创建者与 `LocalSystem` 完全控制、`BuiltinUsers` 读写。按安装用户收紧需要 Core 读取允许的 SID 配置；WCF 端点无认证，ACL 不构成机密边界，收紧延后。

### 管道会话没有空闲上限 [候选]
连接后 10 秒内没有请求会结束会话，但收到任意一行（含 `ping`、畸形行）之后不再有闲置或会话时长上限，一个连接可永久占用唯一客户端名额。方向是握手死线加空闲上限，**必须豁免 `watch(seconds=0)` 长连接**（订阅后不再发请求），否则会误杀正常 UI。

### 请求体与反序列化没有上限 [候选]
`PipeServer`/`OsdPipeServer` 的 `StreamReader.ReadLine` 无长度上限，`JavaScriptSerializer` 用默认 2 MB；`NUCFixCore` 服务注册没有 failure actions，`OnStart` 失败直接抛出。方向是行长度上限、显式 `MaxJsonLength` 与 SCM 恢复策略。

### 端口 58594 的对外可达性与 WCF 绑定上限 [取证]
厂商端点绑定与可达性见 `docs/recon.md` 「安全」。新 Core 只连 `127.0.0.1`，不改绑定；不可信网络使用前需要实测可达性，再定防火墙规则、绑定上限或对端校验。

### 回滚降级路径未单独注入 [候选]
卸载在 T0 损坏时的降级由 p4 实测；回滚与卸载共用 `RestoreVendorBinary`，但门禁没有在安装中途同时破坏安装器 T0 再触发回滚。注入需要改写 snapshot 之后、失败之前的 T0，暂无独立用例。

### IL 生成器的默认值构造只覆盖当前站点 [不修]
`CreateDefault` 只发 `ldnull` 或布尔零，没有 `conv.i8` 与结构体默认值；当前 29 站点中 28 个返回 `Void`、1 个 `Boolean`，没有 Int64/枚举/结构体。站点形状变化时扩展生成器。

### switch 表的分支重定向是死代码 [不修]
`CollectBranchesTo` 用 `ins.Operand == target` 判定，对 `Instruction[]` switch 跳转表永不匹配；实测 `switch-to-site=0`，直接分支已正确重定向。厂商代码若在站点方法内引入 switch，需要单独处理表项。

### catch 改写作用于方法内所有 handler [不修]
`CloseHandlers` 改写方法内每个 handler 的 `TryEnd`，不只新增的那个。当前 29 个方法都只有一个站点且 `preEH=0`；厂商版本若同一方法有多个 try 块，需要收窄到目标 handler。

### `AlreadyPatched` 按方法跳过 [不修]
只要方法里存在一个同名 catch，整个方法就被视为已打补丁；当前每个方法只有一个站点，跳过整个方法等价于跳过该站点。

### `VerifyCommand` 不比对启动项 Approved [不修]
`VerifyStartup` 接收 `ApprovedHex` 但不参与比对，只校验 Run 值存在与内容。安装器侧 `RegistryStartup.Matches` 已覆盖 HKCU `NssStartupGuard` 的 Approved 校验；`patcher verify` 的边界见 `docs/installer.md`。

### `VerifyCommand` 与 `restore` 不校验功耗墙注册表 [不修]
`HKLM\SOFTWARE\NUCFix\PowerWall` 下的 `Walls` 与 `GpuWalls` 都不在 `verify` 的比对项里，`restore` 也不碰它们——整键清理由安装器的 `RemovePowerWallBlob` 在卸载与回滚时执行。基线判据是厂商二进制与启动链，值通道残留由安装器负责。

### `StartupGuard.SafeName` 的字符折叠不是单射 [不修]
不同字符折叠后可能同名，导致互斥过严。只影响奇异管道名，方向是 fail-safe（误拒并以退出码 4 报冲突）。

### 安装器没有 `recover` 命令 [不修]
回滚在 `snapshot` 及更早阶段跳过基线校验，`patched` 及之后在 T0 不可读时自愈成 `Degraded`，锁死链条已断开。不新增单独的状态清理命令。

### 停机不取消在途 WCF 调用 [不修]
`Engine.Stop` 用 `Join(5000)` 封顶，worker 后台走完收尾；连接阶段另有 `OpenTimeout` 5 秒。实测 `channel.Abort()` 0 ms 返回但打不断在途 `Open`，先 Abort 再 Join 没有可测收益；更快停机需收紧 Join 预算或把连接尝试移出 worker。

### Core 服务没有 SCM 失败恢复 [候选]
安装器创建 `NUCFixCore` 时只设描述，没有 failure actions；进程崩溃后 SCM 不会拉起。方案是 `ChangeServiceConfig2` 设 restart 5/10/30 秒、reset 86400 秒，只对 Core；与安装器「先按名强杀 Core 再删服务」交互，需要 p4 证明无残留；worker 护栏落地后收益下降。

### NSS 任务恢复对中断残留不自愈 [候选]
`NssStartupTask.Restore` 在「键不存在、也不是我们创建」时空转，而 `Matches` 要求键确实不存在；`startup` 先写阶段标记再改注册表，进程在两者之间中断会留下「键已创建、备份未存」，回滚必然失败。方向是 `!Found && !Created` 且键存在且 `State==1` 时删键回捕获态；需删/建真实任务键实测。

### `rewrite` 与 patch 输入哈希的手动路径 [候选]
`rewrite` 不带 `--original-sha256` 时不建受管 `.bak` 就替换目标，没有原厂哈希守卫；全仓库无门/工具调用，是纯手动诊断。`patch` 的输入哈希与实际读取是两次打开（TOCTOU），安装器路径有 staged/live 复核；方向是 `rewrite` 对厂商二进制且无哈希时拒绝。

### 安装器状态与恢复路径信任可写环境 [候选]
`%ProgramData%\NUCFix` 不做目录 ACL 加固（全仓无 `DirectorySecurity`），首装前可被本地低权用户占位并预植状态文件或 staging；状态文件用固定名 `.tmp` + `FileMode.Create` 落位；`RequireSafeStatePaths` 不校验 `ManifestPath`/`BackupPath`；`restore` 对清单 `Files[].Path` 没有白名单、`.reg` 原样 `reg import`。单账户暂无可利用者；多账户部署前需随机临时名、路径白名单与 ACL 加固一并收。

## 厂商能力缺口

### 充电速率厂商没有实现 [不修]
`FeatureType.BatteryChargeRate=21` 只是枚举成员；`GetSupportedFeatures` 两个分支都不含 21；三个 WCF 端点没有充电速率操作；EC 路径只有充电上限位（1977）与 `IsChargeFullOver24hrs`（1990）；注册表只有 `Mode`/`Custom_ChargeLimit`。不在能力目录内。

### 厂商 NumPad 写项无硬件效果 [不修]
`EnableKey(NumPad)` 被服务接受并由回调确认，但 87 键改键区始终是字母，原厂 NSS 自己的开关同样无效；改键区由系统 NumLock 决定。数字键盘由 UI 在用户会话直接控制 toggle，厂商写项不进白名单与目录。

### 开关回读依赖厂商注册表 [不修]
WCF 契约没有 `GetKeyboardLedsEnabled`，Core 只能回读 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power`；路径或值名随厂商升级变化时开关变成未知（不会默认成开），需要按版本重新取证。值缺失时 UI 禁用开关行，CLI 写入仍会尝试并由回读超时报告失败。

### 电源适配器事件厂商没有上报点 [不修]
OSD 上报 helper 16 个调用点覆盖 type 0/1/3/4/5/6/8/9，没有 type 7（PowerAdapter）；插拔电源不产生 `OsdNotification`，属厂商无实现；渲染器忽略该类型，电源吐司由屏显进程自研检测。

### 风扇曲线读写接口在厂商实现中不可达 [不修]
`GetRamFanTable`/`SetRamFanTable` 在健康通道上必然抛异常，不通过追加 IL 补丁「修好」这两张表；曲线编辑由补丁在三个 `SetEcRamFanModeAsync` 推送点接管（见 `docs/recon.md` 与 `docs/core.md` 的 `fanCurve`）。

### `RestoreFanCurve` 的只读性依赖厂商版本 [取证]
本版本 `RestoreRamFanDefaultTable` 只读 `Default_Curve_Table`，方法内无 `PerfMode`/`ACPICtrl` 调用；Core 未加运行时二进制哈希守卫（Core 无该机制，安装器状态在 console/p3 下不存在）。约束是每进程只取一次、失败只置 `fanCurveDefaultsKnown=false`，p3 断言读取后转速仍上报、窗口内无新增事件。

### 光条空闲熄灭只提供六档 [不修]
NSS 有 14 档（不超时/5 秒/10 秒/15 秒/30 秒/45 秒/1/2/5/10/30 分钟/1/2/3 小时）；本产品与键盘共用六档（不超时/5 秒/30 秒/1 分钟/5 分钟/30 分钟）。非 NSS 值从状态文件回放仍可写入，UI 显示「非预设」并保持未暂存。

### `HidLightbar` 注册表子树未取证 [取证]
`HKLM\SYSTEM\CurrentControlSet\Services\UniwillService\SOFTWARE\Uniwill\HidLightbar` 是另一套指示器配置（Audio/BatteryChargeState/CpuFrequency/Rainbow/Solid/VoiceAssistant），本机走 `RGBLightbar` + EC。当前不触碰；后续 HID 机型需重新取证再决定接管面。

### console 端点的光条开关未使用 [不修]
`IUniwillConsoleService.SwitchLightBarLED(bool)` 是厂商唯一的光条开关，但该端点客户端是服务拉起的 `UniwillConsole.exe`（本机默认改名屏蔽，端点无客户端），Core 只连主端点。当前用 `Monocolor` + `0|0|0` 表达关闭；真正开关语义需先取证多客户端、`ReportUniwillConsoleReady` 前置与 OSD/热键干扰。空闲熄灭不走这个开关：由 Core 以持久 profile cut 执行，见 `docs/core.md`「光条」。

### 原厂组件已启用但未拉起时无人执行背光超时 [不修]
接管判据是改名对（只认「已知且被屏蔽」）。显示页打开「厂商色彩组件」后，改名对变成启用态，自研时钟立即让位；但厂商服务要等下次启动或会话切换才把 `UniwillConsole.exe` 拉进用户会话，这段空窗里键盘与光条都没有执行者。让位是用户显式开关的直接结果，不做进程在跑与否的第二判据（进程态会抖）。

## 已定取舍

### Whisper 三组功耗墙不接管 [不修]
Whisper 的 Quieter 15/60、Quiet 20/60、Balanced 30/60 是绕过 `UWPowerModeData` 缓存的硬编码对，不在 8 个写回点里。功耗墙只接管 CpuMode 1/2/3 与狂暴 Mode 4；Whisper 开启期间 Core 拒绝 `cpuPower` 写入、UI 整页锁灰，退出 Whisper 时厂商自己重套当前档位墙。

### Whisper 显卡墙不接管 [不修]
Whisper 三档用常量实参调用 `SetEcOCConfigureTGP(false,0)` 与 `SetEcOCDynamicBoost(false,0)`，没有 `ldfld`，19 点显卡 pass 够不到；Whisper 期间 Core 拒绝 `gpuPower` 写入、UI 整页锁灰，退出时厂商重套当前档位的 TGP/DB。

### GPU D-state 不接管 [不修]
`SetEcGPUDstate(byte)` 对 EC 1931 读改写 `(v & 248) + arg`，省电档置 2、其余档置 1。它是 GPU 低功耗状态开关，不是瓦数，与功耗墙不同轴；接管需要另立语义与 UI 表达。当前显卡 pass 只覆写 `CTGP`/`bEnalbeCTGP`/`DB`/`bEnableDB`，四处 `GPU_DState` 读原样保留。

### 显卡功耗墙的物理判据依赖 dGPU 醒着 [不修]
显卡功耗墙的物理判据取 `nvidia-smi` 的 Current Power Limit，必须在 dGPU 醒着时做；`metrics.dGpu`/`dGpu_basic` 没有功耗字段，不能替代。

### 色温滑条范围是产品决定 [不修]
厂商不夹取色温，3000–12000 全部原样保存；滑条定为 4000–10000、步长 100，覆盖厂商 5000/6500 默认。这是产品决定而非厂商契约。

### 暖色只显示请求色 [不修]
厂商 `R>230`、`B<20` 时绿色乘 0.7 并写回；Core 发请求色、不逆缩放，`desired`/状态文件保存请求色，快照与 `lastWrite.observed` 保留实际值；UI 按产品决定只显示请求色。

### 开关关闭时颜色/亮度仍写入 profile [不修]
真机探针确认关闭状态下写 profile/亮度不改变 `Power`，所以 UI 允许关闭时保存颜色/亮度并在开启时生效；空闲定时器的设置写入也不受开关门控，但到点熄灭只在开关已知为开时发 HID 亮度 0，不改 `Power`。若未来固件把 profile 写入重新点亮，UI 需改为锁灰或写入后重关；门禁的 `Power` 不变断言会暴露。

### 旧控制台会干扰灯光真值 [不修]
观察窗内 NSS 收到 profile/亮度回调后可能套用自己的保存 profile，真机颜色/亮度会与 Core 刚恢复的值不同。安装器禁用 NSS 自启并在安装时阻止旧控制台运行；p3 在写灯光前 `Stop-OldConsole`，门禁结果不代表 NSS 同时运行。

### 光条物理效果由人工确认，门禁只验证数据面 [不修]
p3 断言应答、快照 live、注册表、期望状态文件与「未写侧不被改动」「熄灭需 `Monocolor` + `0|0|0`」「开关记忆落状态文件」等数据不变量；光条是否点亮、变色、呼吸、到点熄灭由观察窗人工确认。整体开关与呼吸叠加的物理表现尚未单独目视复核；厂商换版本或换机型后需重新确认。

### 显示色彩的物理生效依赖厂商色彩组件 [不修]
`displaySettings` 是 umbrella 目录项，不是写项。数据面全通；apply 链最终走 console 端点回调，服务自带 gamma ramp 是零调用点死代码，物理生效取决于 `UniwillConsole.exe` 是否在位并被拉起。观察窗结论：厂商 gamma ramp 作用于所有输出并与 Windows 色彩管理冲突，默认屏蔽是保持色准的正确方式；`EnableDisplay` 不接管（语义是关屏），`displayModeRecover` 不回放（否则抹掉用户编辑）。

## 已定产品边界

### 窗口可见后的连接提示保持原样 [不修]
首屏三段文案（正在连接控制服务 → 正在加载监控数据 → 服务已连接）与约半秒等待按用户决定保留，它让用户看到连接在真实建立。不做连接提前、对账延后或首帧只刷可见页；启动优化只作用于窗口可见之前。

### 诊断 dump 模式全量构造页面 [不修]
`--dump-state` 需要 `lightingRowCount`/`fanCurveRowCount`/`profileConfigRows` 等结构键齐全，故 `Dump` 先构造全部页面。正常托盘拉起不带该参数，惰性生效；门不测启动延迟，接受该模式仍为全量。

### 键盘灯仍未接管逐键、速度/方向与机箱灯 [不修]
机箱灯、逐键颜色、键盘效果模式（波浪/呼吸等）、速度与方向不接管；光条已接管每侧 Monocolor/Rainbow、整体开关与两侧空闲熄灭。光条颜色写入保留该侧效果。

### 显示模式不进入默认值文件 [不修]
`console-defaults.json` 仍只含性能与电池 10 项。主页恢复按代码追加屏蔽厂商颜色服务（`vendorConsole=false`）、关色彩管理、活动模式置 `Video`、恢复 Gaming/Video/Reading/Custom 四模式色彩；`Video` 是代码固定值，不读默认值文件。显示设置页单改经 Core 回放不受影响。

### 空闲活动只计内置键盘 [不修]
原厂输入层任何键盘+鼠标都重置计时并唤醒；产品按用户决定只认内置键盘（设备名子串 `MSFT0001`），鼠标与外接键盘既不重置也不唤醒。同型号外接键盘理论上可碰撞同一硬件 ID，接受该风险。

### 内置键盘设备名跨固件稳定性未验证 [取证]
过滤匹配稳定硬件 ID 子串 `MSFT0001`（i8042 PS/2），不匹配尾部实例 hash；本机探针确认普通按键落在该设备。换固件/机型后内置键盘是否仍是 MSFT0001、是否出现多 collection 需重新探针确认；`BuiltInKeyboardPatterns` 是数组，改常量即可容纳多设备。
