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

### 回放轮内已确认项不重复 [候选]
服务在回放轮内重启可能重置已确认项；按「已完成项不重复」的设计，轮内不会补写，下一次 Core 启动才按状态文件重放。是否轮内重新校验并补写，延后决定。

### 狂暴开启时回放直接部分失败 [候选]
狂暴开启时回放被 Core 守卫拒绝，每项尝试 3 次后整轮 `partial`，不会等狂暴关闭后自动继续；继续需要下一次 Core 启动。是否把守卫拒绝视为暂停而非失败，延后决定。

### 状态保存失败只进日志 [候选]
状态文件保存失败只写 `core.log`，快照 `restore.error` 不体现；已确认的硬件写入不回滚。是否需要 UI 可见或重试保存，延后决定。

### 旧 Core 读到新回放键会丢弃整份状态 [候选]
`DesiredStateStore.Load` 对不可回放键抛异常并丢弃整份 `desired.json`，不是只丢那一项。`cpuPower.*` 与 `gpuPower.*` 都会触发：降级安装旧版本前必须先手工删该文件。方向是按键跳过未知项而不是整份拒绝，但那会改变「状态文件要么全有效要么不用」的现有契约，需要单独定夺。

### 键锁不进入默认值文件 [不修]
`console-defaults.json` 只含性能与电池 10 项；键锁没有跨机型默认值，恢复默认值不重置键位偏好；键锁仍可单改并经 Core 回放。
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
已接管 `keyOsd`、`OsdNotification` 与第二条管道；status 极性按类型不同，已确定的 `WindowsKeyLock`/`FnLock`/`CapsLock`/`TouchpadOn`/`DisableTouchpadToggle`/`AirplaneMode`/`PerformanceMode`/`RGBKeyboardBrightness`/`MicrophoneMute`/`NumPad` 见 `docs/recon.md`；`PowerAdapter` 无厂商上报点，由屏显进程自研检测；未确定类型继续忽略。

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
注册失败只写 `%LOCALAPPDATA%\NUCFix\hotkeys.log`，UI 没有读取渲染进程注册状态的通道。录入侧已有试注册探测与 self/external/invalid 分类；缺口在「注册成功后被别的程序占住」与「登录时被占住」。方向是管道加注册状态上报，或 UI 读日志尾行。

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
厂商三个端点绑定 `http://+:58594`（所有接口），双向回调意味着任何能连上的进程都可订阅硬件通知；本机防火墙是否拦截未实测。Core 侧绑定是 `Security=None` 且三个 `int.MaxValue`，仓库里没有任何防火墙规则代码；厂商服务未监听时还存在本地端口被抢绑的可能。新 Core 只连 `127.0.0.1`，不改绑定；不可信网络使用前需要实测可达性，再定防火墙规则、绑定上限或对端校验。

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
AC/DC 曲线表后备字段只出现在自身 getter/setter，两个 setter 零调用，`GetRamFanTable`/`SetRamFanTable` 取恒 null 表后不判空，必然 NullReferenceException；12 组探针在健康通道上全部 `FaultException Code=Receiver`，线形对拍一致。不通过追加 IL 补丁「修好」这两张表；曲线编辑改由补丁在三个 `SetEcRamFanModeAsync` 推送点接管（见 `docs/recon.md` 与 `docs/core.md` 的 `fanCurve`）。

### `RestoreFanCurve` 的只读性依赖厂商版本 [取证]
本版本 `RestoreRamFanDefaultTable` 只读 `Default_Curve_Table`，方法内无 `PerfMode`/`ACPICtrl` 调用；Core 未加运行时二进制哈希守卫（Core 无该机制，安装器状态在 console/p3 下不存在）。约束是每进程只取一次、失败只置 `fanCurveDefaultsKnown=false`，p3 断言读取后转速仍上报、窗口内无新增事件。

### 曲线安全下限与高温锁定 [已实施]
实施口径（Core `FanCurveState.Validate`）：每点 duty ≥ ceil(原厂×0.8)、原厂升温阈值 ≥80 °C 的行 duty ≥ 原厂、升温阈值只能提前（下限 40 °C，不晚于原厂）、降温阈值不高于原厂且不递减、哨兵行锁定、越界在 Core 写入口拒绝。原厂表非严格递增且存在 `down > up`，严格递增会拒绝原厂表自己，所以规则按「不低于原厂攻击性」写，而不是按单调性。曲线页在 UI 侧另行钳制跨点非递减：后一点风扇转速不低于前一点、也不高于后一点，允许相邻相等（原厂表本身就存在相等的相邻点）；Core 校验不含这条规则，CLI 与启动回放路径不受它约束。残余风险：把阈值整体前移到 40 °C 会让风扇提前满转，这是用户显式选择；高温段 duty 地板按原厂行计算，改到更低温度触发的行没有额外上限。

### 狂暴模式与曲线写入的互斥 [已实施]
`SetRamFanTable` 只写 EC RAM 索引，IL 看不到狂暴分支，但 `ApplyProfileIndex`/`ApplyCurrentSetting` 会重套风扇模式；接管后按最严互斥实施：Whisper 开启或狂暴开启时 Core 拒绝曲线写入、UI 曲线区锁灰，退出后由厂商重套当前档。

### 光条彩虹不接管，尽管服务接受写入 [不修]
能力清单只声明 `LightbarSingleColor`，不含 `LightbarMultiColor`；NSS 默认把 AC 设为 Rainbow，真机写 `Effect=Rainbow` 被服务接受并落注册表 `Effect_AC=1`。无法判断完整支持还是未声明残留；当前只接管单色，UI 不暴露彩虹，厂商为彩虹时提示应用后改单色。

### `HidLightbar` 注册表子树未取证 [取证]
`HKLM\SYSTEM\CurrentControlSet\Services\UniwillService\SOFTWARE\Uniwill\HidLightbar` 是另一套指示器配置（Audio/BatteryChargeState/CpuFrequency/Rainbow/Solid/VoiceAssistant），本机走 `RGBLightbar` + EC。当前不触碰；后续 HID 机型需重新取证再决定接管面。

### console 端点的光条开关未使用 [不修]
`IUniwillConsoleService.SwitchLightBarLED(bool)` 是厂商唯一的光条开关，但该端点客户端是服务拉起的 `UniwillConsole.exe`（本机默认改名屏蔽，端点无客户端），Core 只连主端点。当前用全 `0|0|0` 表达关闭；真正开关语义需先取证多客户端、`ReportUniwillConsoleReady` 前置与 OSD/热键干扰。

## 已定取舍

### Whisper 三组功耗墙不接管 [不修]
Whisper 的 Quieter 15/60、Quiet 20/60、Balanced 30/60 是绕过 `UWPowerModeData` 缓存的硬编码对，不在 8 个写回点里。功耗墙只接管 CpuMode 1/2/3 与狂暴 Mode 4；Whisper 开启期间 Core 拒绝 `cpuPower` 写入、UI 整页锁灰，退出 Whisper 时厂商自己重套当前档位墙。

### Whisper 显卡墙不接管 [不修]
Whisper 三档都用常量实参调 `SetEcOCConfigureTGP(false,0)` 与 `SetEcOCDynamicBoost(false,0)`，方法里没有 `ldfld`，19 点显卡 pass 够不到。实测三档都把 1859 压到 0x01、1860/1861/1862 全 0。Whisper 开启期间 Core 同样拒绝 `gpuPower` 写入、UI 整页锁灰，退出时厂商自己重套当前档位的 TGP/DB。

### GPU D-state 不接管 [不修]
`SetEcGPUDstate(byte)` 对 EC 1931 读改写 `(v & 248) + arg`，省电档置 2、其余档置 1。它是 GPU 低功耗状态开关，不是瓦数，与功耗墙不同轴；接管需要另立语义与 UI 表达。当前显卡 pass 只覆写 `CTGP`/`bEnalbeCTGP`/`DB`/`bEnableDB`，四处 `GPU_DState` 读原样保留。

### 显卡功耗墙的物理判据依赖 dGPU 醒着 [不修]
`nvidia-smi` 的 Current Power Limit 直接报告生效上限，但显示器待机、dGPU 不工作时该读数不更新（停在旧值或 N/A）。门禁与探针取数必须在 dGPU 醒着时做；`metrics.dGpu`/`dGpu_basic` 没有功耗字段，不能替代。

### 色温滑条范围是产品决定 [不修]
厂商不夹取色温，3000–12000 全部原样保存；滑条定为 4000–10000、步长 100，覆盖厂商 5000/6500 默认。这是产品决定而非厂商契约。

### 暖色只显示请求色与旧状态迁移 [不修]
厂商 `R>230`、`B<20` 时绿色乘 0.7 并写回；Core 发请求色、不逆缩放，`desired`/状态文件保存请求色，快照与 `lastWrite.observed` 保留实际值；UI 按产品决定只显示请求色。状态文件 v1 的暖色 `keyboardColor` 迁移时丢弃，冷色与其它项保留。

### 开关关闭时颜色/亮度仍写入 profile [不修]
真机探针确认关闭状态下写 profile/亮度不改变 `Power`，所以 UI 允许关闭时保存颜色/亮度并在开启时生效；空闲定时器不点亮键盘，关闭时也直接写入并回放。若未来固件把 profile 写入重新点亮，UI 需改为锁灰或写入后重关；门禁的 `Power` 不变断言会暴露。

### 空闲熄灭只验证设置与回读 [不修]
`GetIdleTimerValue`/`SetIdleTimerValue` 与注册表 `Timer_AC`/`Timer_DC` 已确认；门禁写非原值、分侧回读、断言另一侧不变并恢复；物理 5 秒熄灭由厂商 console/EC，门禁不等待。非预设值只在 UI 显示「非预设」，不自动改写。

### 旧控制台会干扰灯光真值 [不修]
观察窗内 NSS 收到 profile/亮度回调后可能套用自己的保存 profile，真机颜色/亮度会与 Core 刚恢复的值不同。安装器禁用 NSS 自启并在安装时阻止旧控制台运行；p3 在写灯光前 `Stop-OldConsole`，门禁结果不代表 NSS 同时运行。

### 光条开关记忆不持久化 [不修]
`lightbarLastColorAc/Dc` 只在 Core 进程内，不进状态文件：`DesiredStateStore.Load` 会拒绝非回放键，塞记忆键需要改存储契约与版本。Core 重启后 UI 开启回退白色 `100|100|100`，与厂商 NSS 的兜底一致。

### 光条物理效果由人工确认，门禁只验证数据面 [不修]
p3 断言应答、快照 live、注册表、期望状态文件与「未写侧不被改动」「熄灭保留记忆」等数据不变量；光条是否点亮、变色、呼吸、到点熄灭由观察窗人工确认。厂商换版本或换机型后需重新确认。

### 显示色彩的物理生效依赖厂商色彩组件 [不修]
`displaySettings` 是 umbrella 目录项，不是写项。数据面全通；apply 链最终走 console 端点回调，服务自带 gamma ramp 是零调用点死代码，物理生效取决于 `UniwillConsole.exe` 是否在位并被拉起。观察窗结论：厂商 gamma ramp 作用于所有输出并与 Windows 色彩管理冲突，默认屏蔽是保持色准的正确方式；`EnableDisplay` 不接管（语义是关屏），`displayModeRecover` 不回放（否则抹掉用户编辑）。

## 已定产品边界

### 键盘灯仍未接管灯条、逐键与效果模式 [不修]
灯条、机箱灯、逐键颜色、效果模式（呼吸/波浪/彩虹等）、速度与方向不接管；两侧空闲熄灭已接管。单区颜色写入会把 profile 归一为 `Monocolor`，覆盖上次非单色效果；这台 KEY85 只提供单色语义。

### 显示模式不进入默认值文件 [不修]
`console-defaults.json` 仍只含性能与电池 10 项；显示模式没有跨机型默认值，恢复默认值不改显示偏好；仍可通过显示设置页单改并经 Core 回放。
