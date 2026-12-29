# NUCFix.Core

范围：Core 服务、WCF 连接、主管道与状态/OSD 管道协议、写白名单、写执行、启动回放、快照形状。
权威：本文定义跨进程契约与状态语义；改实现先改这里。
不在这里：UI 页面与 dump → `docs/ui.md`；安装/回滚 → `docs/installer.md`；取证 → `docs/recon.md`；延后项 → `docs/review-deferred.md`。

## 关键不变量

- 单实例：同一管道名只允许一个 Core，由全局互斥体与管道占用探测共同约束。
- 单客户端：主管道只服务一个连接；第二个连接收到 `busy: one client already connected`。UI 进入驻留、暂停或重启重连时，旧连接先断开，名额随之释放。
- 单写者：所有 WCF 调用（含硬件写）都在一个工作线程上，命令合并、串行执行。
- 写确认：只有 getter 回读等于规范串才更新 `desired`；写失败不回滚已确认的硬件写入。
- 白名单：`set` 只接受白名单项（见「写白名单」），白名单外返回 `unknown item`。
- 回放：只回放状态文件中的可回放键（见「启动恢复」）；连接稳定 30 秒后执行一轮，完成项不重复。
- 未知语义：读取失败或断连不清除 known 标志，字段保留上次有效值；缺键按 unknown 处理。
- 网络：端点只接受回环地址；WCF 绑定 `Security=None`，控制流量不出本机。
- OSD：见「OSD 管道」；主管道仍是启动判据。
- 状态管道：见「状态管道」；绑定失败只记日志，不影响启动与退出码。

## 进程模型

| 组件 | 职责 |
|---|---|
| `Engine` | 连接状态机、重连退避、服务拉起、工作线程 |
| `UniwillClient` | WCF duplex 客户端与全部 19 个回调实现 |
| `WorkQueue` | 单消费者队列；同 key 请求合并，后来者胜，已取走的请求另起一项 |
| `StateCache` | 线程安全快照：连接、配置、指标、期望状态与回放状态 |
| `DesiredStateStore` | 版本化状态文件的加载、校验与原子保存 |
| `ReplayController` | 回放稳定窗口、顺序、重试与状态机 |
| `PipeServer` | 主管道监听，单客户端准入 |
| `StatusPipeServer` | 状态管道（两实例）：诊断管道只读 `ping`/`status`；托盘管道承载 `watch` 推送与瞬态 `idle` 意图 |
| `OsdPipeServer` | OSD 事件只推管道，单客户端准入 |
| `CoreService` | SCM 宿主，服务名 `NUCFixCore` |
| `TrayLauncher` | 托盘拉起：console 直接启动，服务经 WTS 进入活动用户会话；Job 绑定生命周期 |
| `NUCFix.Tray` | 用户会话托盘宿主：黑白图标、左键唤起 UI、右键状态面板 |

- 托盘宿主不在 session 0：图标由 `TrayLauncher` 拉起 `NUCFix.Tray.exe` 到活动用户会话；console 模式直接 `Process.Start`，服务模式走 `WTSQueryUserToken` + `CreateProcessAsUser`。
- 托盘主题在托盘进程内探测：启动时读该用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\SystemUsesLightTheme`（缺失按浅色）；浅色任务栏用黑底白标，深色用白底黑标。不跟随运行时切换，也不跟随 DPI 变化重取尺寸。
- 托盘生命周期由 Job 决定：Core 持有 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`，托盘进程在内；Core 停止或崩溃时托盘随之结束。登录/解锁/控制台或远程会话连接时 Core 补拉；拉起失败只记 `core.log`，不影响启停与退出码。
- 托盘命令行由 `TrayLauncher.BuildArguments` 单点生成，两条启动路径同源：`--tray-pipe "<托盘管道名>"`；托盘管道未绑定时传空串，托盘据此跳过设备探测。
- 托盘交互：
  - 左键单击 5 秒防抖；按进程名 `NUCFix.Ui` 在本会话找主窗口，找到即 `ShowWindow` + `SetForegroundWindow`（失败用 `AttachThreadInput` 兜底），没有才经 `explorer.exe` 拉起 UI——托盘在 Core 的 Job 内，直接 `Process.Start` 的子进程会随 Core 被杀。UI 本身无单实例锁，从开始菜单重复双击仍可能产生第二个实例（由 Core 主管道的 `busy` 拒绝）。
  - 右键单击弹出无边框、TopMost、不进任务栏/Alt+Tab 的状态面板，`Deactivate`、Esc、点面板外部均关闭，点面板内部不关；面板开着再右键只关闭。每次弹出只探测一次：设备四行经托盘的常驻状态连接发 `status` 取缓存快照（不 refresh；与 `watch`/`idle` 复用同一会话，按 `id` 关联应答），后端四行本地探测 SCM、厂商 console 改名对、OSD 进程与 `Run\NUCFixOsd`。
  - 面板随托盘启动时测得的任务栏深浅取浅/深两套配色：运行中=UI 绿、出错=UI 超时红 `#E74856`、已屏蔽/未启用/充电百分比=UI 次要字灰；性能/风扇四色深色用 OSD 原值（`#6AC7E5`/白/`#00B260`/`#E74856`），浅色用压暗同色系。已知态缺失一律显示 `—`。

- 工作线程独占所有 WCF 调用；硬件写命令也走该线程，因此不存在并发写。
- WCF 回调在 IO/线程池线程上只写 `StateCache`，不直接写管道。
- 管道读取线程处理请求；`watch` 在独立写线程推快照。
- 工作线程循环体有顶层护栏：逃逸异常只记日志、退避 250 ms 后继续，不吞 `item.Body()` 的业务失败，也不停线程。
- 后台线程上的未捕获异常会终止进程；连接发布路径会枚举可能中途退出的进程。

## 启动

| 参数 | 作用 |
|---|---|
| `--console` | 控制台模式；Ctrl+C 停止，第二次立即退出 |
| 无参数 | 服务模式，由 SCM 启动 |
| `--pipe <name>` | 覆盖主管道名（默认 `NUCFix.Core.v1`） |
| `--osd-pipe <name>` | 覆盖 OSD 管道名（默认 `NUCFix.Osd.v1`） |
| `--status-pipe <name>` | 覆盖诊断管道名（默认 `NUCFix.Status.v1`）；与主/OSD/托盘同名或绑定失败只记日志 |
| `--tray-pipe <name>` | 覆盖托盘管道名（默认 `NUCFix.Status.Watch.v1`）；`--status-pipe` 被显式覆盖时必须一并给出，否则用法错误退出 2 |
| `--address <ws-url>` | 覆盖端点（默认 `ws://127.0.0.1:58594/UniwillService`） |
| `--state <path>` | 覆盖状态文件（默认 `%ProgramData%\NUCFix\desired.json`） |
| `--no-service-start` | 禁止 Core 拉起 `UniwillService` |
| `--exit-after-ms <ms>` | 仅 console：到点优雅停止，供门禁恢复设置 |
| `--selftest` | 进程内自检，不接触硬件 |

- 环境变量：`NUCFIX_PIPE`、`NUCFIX_OSD_PIPE`、`NUCFIX_STATUS_PIPE`、`NUCFIX_ADDRESS`、`NUCFIX_AUTOSTART_SERVICE=0`。
- 托盘不参与启动判据：`--selftest` 以 `launchTray=false` 起 Engine，不拉起托盘；宿主缺失或拉起失败只记日志。
- 日志：`%ProgramData%\NUCFix\logs\core.log`；每次服务或 `--console` 启动时把现有日志轮转为 `core.log.bak1`（`bak1`→`bak2`→`bak3`，只保留 3 份）；单次运行内超过 4 MB 以同样方式轮转；`--selftest` 不轮转；console 模式同时写 stdout。
- 启动拒绝：退出码 `3` 端点非回环；`4` 管道名已有实例；`5` 管道名不可用（被占用或实例已满）。
- 互斥体：`Global\NUCFix.Core.instance.<pipe>`；无法创建全局对象时退化为会话内互斥，由管道占用探测兜底。
- 占用探测：Core 先以客户端身份连接管道名，连上即视为占用；探测被拒绝访问只记警告，互斥体才是实例判据。
- 监听：探测通过后同步创建首个监听实例；创建失败直接退出 5，不先写 `core started`。
- accept 循环：连续错误首条必记，之后每 10 秒最多一条；接受成功后重新计数。

## 连接

- 端点：`ws`/`http` + `Uri.IsLoopback`；其它地址直接拒绝启动。
- 首连：`SysMonitorSubscribe` 全部 11 种 `SysMonType`，再读取特性、性能状态、电池、Whisper、Aurora 建立缓存。
- 断连：通道 faulted 或关闭后旧客户端整体丢弃，按 1s → 2s → 4s → 8s → 10s 退避重连。
- 超时：接收超时 8 秒是会话空闲超时，订阅通知会重置；单次请求/应答上限为发送超时 10 秒。一轮刷新是 14 次请求/应答 + 1 次单向显示模式回读，首连另加 12 次默认曲线读；刷新总预算 15 秒，超预算或通道失效即放弃余下读取，错误记 `refresh budget`/`refresh channel`。
- 停机：`Stop` 用 `Join(5000)` 封顶，worker 是后台线程，超时后继续收尾；连接阶段另有 `OpenTimeout` 5 秒，最坏约 5.3 秒。
- 拉起：连续失败 ≥2 次时尝试 `ServiceController.Start()`；启动后每 500 ms 轮询 Running，最多 15 秒；成功即重置退避。
- 重连后重新订阅；缓存保留旧值并带 `updatedUtc`/`ageMs`；`reconnectCount` 递增，`lastError` 记录异常类型名。
- 监控看门狗：以 `notifications` 计数为唯一活性判据（`lastReadUtc` 会被每 5 秒的组件重读推进，不能代替）。已连接但 15 秒无新推送即在现有通道上重调 `SysMonitorSubscribe` 并记日志；再 15 秒仍静默才丢弃会话走重连。连接成功时看门狗状态复位。
- 为什么需要：`StopMonitoring()` 是厂商全局开关，别的客户端调它就把本 Core 的推送一起停掉，而通道仍健康、`connected` 仍 true。重订阅即可恢复，不必重连。
- 部分读取：任一项失败仍视为可用连接，`lastError` 保留 `refresh partial: ...`（超预算与通道失效按 `refresh budget`/`refresh channel` 记入同一串）；全部读取项失败或通道失效才重连。
- 错误：`lastError` 只放异常类型名，WCF 本地化消息在代码页转换中会损坏 JSON；刷新异常保留内层类型。

## 主管道

`\\.\pipe\NUCFix.Core.v1`，行分隔 JSON（UTF-8），一个客户端独占。

```json
{"ok":false,"error":"busy: one client already connected"}
```

| op | 附加字段 | 响应 |
|---|---|---|
| `ping` | — | `{"ok":true,"pong":true}` |
| `status` | — | `{"ok":true,"snapshot":{...}}`，直接读缓存 |
| `refresh` | — | 已连接时排队重读硬件后返回快照；未连接时立即返回缓存；顶层 `stale=true` 表示这次没读硬件 |
| `set` | `item`、`value`、可选 `id` | 校验后排到工作线程；回读一致才 `confirmed:true`；响应含 `item`、`requested`、`observed`、`confirmed`、`elapsedMs`、失败 `error` 与 `snapshot` |
| `watch` | `intervalMs` 200–10000（默认 1000）、`seconds` 0/负值表示直到 `cancel` 或断开 | 先 `{"ok":true,"event":"start"}`，随后每周期一行 `{"event":"snapshot","snapshot":{...}}` |
| `cancel` | — | 停止快照流：`{"ok":true,"event":"stopped","reason":"cancel","watching":<bool>}` |

- `id`：请求可带整数 `id`，所有应答原样回显；`watch` 快照帧不带 id；`id` 只做请求关联，不做幂等键。
- 并发：`watch` 在独立写线程推帧，读取线程继续处理 `cancel`/`status`，同一连接可在订阅期间发请求。
- 到期：`seconds` 到期后服务端发 `{"event":"stopped","reason":"elapsed"}` 并停止推送，连接保持可用。
- 快照帧：最多等 200 ms 取写锁，取不到就丢帧。
- 应答帧：最多等 3 秒；取不到或写失败才结束会话，日志带写入在途毫秒数。
- 卡死写：`watch` 写阻塞超过 1.5 秒时，`cancel` 与新的 `watch` 直接结束会话，避免两个写者互相等锁。
- 名额释放：会话结束时写线程收尾（最多等 500 ms 取锁）后释放唯一客户端名额；写仍在途时不释放 `StreamWriter`。
- 看门狗：每 500 ms 检查一次；单次帧写在途达到 3 秒即置 `_closed` 并 Dispose 该会话管道，让阻塞读写失败；名额仍由读线程释放。
- 空闲：连接后 10 秒内没有任何请求即结束会话；健康慢读者只要在预算内排空就不受影响。
- busy：旧会话卡在 `refresh`（最多 5 秒）或应答写（最多 3 秒）时，新客户端最坏约 8–10 秒才拿到名额；客户端按可重试错误处理，退避不少于 10 秒。
- `set` 占用管道读线程最多约 5 秒；watch 帧继续推送，同连接的 `status`/`cancel` 排在它后面。

## 写白名单

共 38 项：36 个数据写项 + 2 个热键命令项。白名单外返回 `unknown item`。

- 枚举名精确匹配。
- 布尔项接受 JSON bool 或 `"true"`/`"false"`。
- 数值项接受字符串或 JSON 整数。

### 性能

| item | 值 | 说明 |
|---|---|---|
| `profile` | `Performance`/`Balanced`/`BatterySaver` | 活动性能档 |
| `benchmarkMode` | `true`/`false` | 狂暴模式；瞬时状态，不进状态文件 |
| `passiveCooling` | `true`/`false` | 快照与 `desired` 都是「启用」语义；厂商参数是 `Disable`，取反只在 Core 内一处完成 |
| `whisperMode` | `Off`/`Quieter`/`Quiet`/`Balanced` | 设置类型会把后端 FPS 重置为该档默认值 |
| `whisperFps` | `60`/`45`/`30` | 只在 Whisper 已启用时接受 |
| `profileConfig` | 五段规范串，见下 | 三档性能配置 |
| `cpuPower` | 三段规范串，见下 | 四档功耗墙，按档覆盖 |
| `gpuPower` | 三段规范串，见下 | 四档显卡 TGP 与动态加速，按档覆盖 |
| `fanCurve` | 三段规范串，见下 | 单张风扇曲线表（模式 × Cpu/Gpu），按表覆盖 |

```text
profileConfig = <档位>|<acCpu>|<acFan>|<dcCpu>|<dcFan>
档位 = Performance|Balanced|BatterySaver
模式 = 1|2|3
```

- CPU 模式 1/2/3 = 性能/平衡/省电；风扇模式 1/2/3 = 性能/标准/静音；dGPU 模式跟随 CPU 模式。
- CPU 模式为 1 时风扇 3（静音）被拒绝。
- 写入后回读整套 profile 表；目标档位是当前活动档位时再调 `ApplyProfile`。
- 风扇模式没有独立写项：`fanPower` 只是目录 umbrella id，风扇页与三级性能页都经 `profileConfig` 写入。

```text
cpuPower = <档位>|<PL1>|<PL2>
档位 = Performance|Balanced|BatterySaver|Benchmark
PL1 ∈ [15,100]，PL2 ∈ [15,110]，且 PL2 ≥ PL1，单位瓦特
```

- 值通道是注册表 `HKLM\SOFTWARE\NUCFix\PowerWall` 的 REG_BINARY `Walls`，8 字节，布局 `[M1PL1,M1PL2,M2PL1,M2PL2,M3PL1,M3PL2,M4PL1,M4PL2]`；补丁后的厂商服务每次写 EC 1923/1924 时读它。UI 绝不碰注册表。
- 读改写只动目标档位两位，其余三对逐字节保留；键缺失时以实测原厂默认铺底。
- 提交成功后立刻把新 blob 回写缓存（`UniwillClient.ReadPowerWalls`），所以 `set` 回复快照与后续 watch 帧都带新值；墙没有厂商通知，不回写就会让 UI 停在写入前的配对。
- 提交后立即重套当前生效路径（狂暴开着走 `ApplyBenchmark(true)`，否则 `ApplyProfile(当前档)`），使新墙当场到 EC。
- **回读确认的是注册表提交值，不是 EC 物理值**；EC 物理生效由门禁探针与人工观察窗证明。
- 无覆盖 blob 时厂商写自己的原厂对，快照把原厂默认当作生效值上报。

```text
gpuPower = <档位>|<TGP>|<DB>
档位 = Performance|Balanced|BatterySaver|Benchmark
TGP ∈ [0,45]，DB ∈ [0,20]，单位是相对显卡基座功耗的瓦数增量
```

- **0 表示关闭该旋钮**，与厂商自己的编码同构（原厂表里值 0 的行启用位就是 false）。补丁 helper 由值推导启用位，所以 blob 仍只需值。
- 值通道是同一个键 `HKLM\SOFTWARE\NUCFix\PowerWall` 下的第二个 REG_BINARY 值 `GpuWalls`，8 字节，布局 `[M1TGP,M1DB,M2TGP,M2DB,M3TGP,M3DB,M4TGP,M4DB]`。同键意味着卸载/回滚删整键时两个 blob 一并清掉。
- 读改写、提交后回写缓存、立即重套当前生效路径、回读确认注册表提交值而非 EC 物理值——四条口径与 `cpuPower` 完全一致。
- 原厂默认按 GPU 模块类型取值：25/20、0/20、0/0、45/20。
- Whisper 期间厂商用常量实参把 TGP 与 DB 强制清零，补丁够不到，Core 拒绝写入；狂暴期间只接受 `Benchmark` 行。

```text
fanCurve = <模式>|<Cpu|Gpu>|<16 组 u/d/f 以 ; 分隔>
模式 = Performance|Standard|Quiet
u/d ∈ 0–255（255 是无阈值哨兵），f ∈ 0–200（EC 原始 Duty）
```

- 值通道是注册表 `HKLM\SOFTWARE\NUCFix\FanCurve` 的 REG_BINARY `Curves`，290 字节：`[0]=version 1`、`[1]=mask`（bit=(mode-1)*2+type，type 0=Cpu/1=Gpu，置位=该表自定义）、`off=2+bit*48+row*3`，每行 `{up,down,duty}`。同键 `Baseline`（288 字节，只有表体）是首次接管时从厂商默认表持久化的原厂基线，卸载只删 `Curves`、保留 `Baseline`。
- 补丁 helper 在三个 `SetEcRamFanModeAsync` 推送点接管：mask 未置位、blob 缺失或版本不符、任何异常都回退原表。回读确认的是注册表提交值，不是 EC 物理读数；异步推送按时间窗口做物理旁证。
- 安全规则是「不低于原厂攻击性」，不是严格递增：哨兵行（原厂 up=255）升温阈值锁定；非哨兵行 up ∈ [40, 原厂值] 且非递减；down ≤ 原厂值且非递减；duty ≥ ceil(原厂 duty×0.8)，原厂 up ≥ 80 °C 的行 duty ≥ 原厂 duty。原厂表本身非严格递增且存在 down>up，严格规则会拒绝原厂表自己。
- 提交流程：读改写 blob → `ReadFanCurves()` 回写缓存 → 重套当前档。提交值与基线 16 行 up/down/duty 全等时清该表掩码位（blob 保留，mask 可为 0），不视为自定义。写入非活动模式后，物理生效发生在下次切到该模式。Whisper 开启或狂暴开启时拒绝写入；基线未知时也拒绝。
- 快照：`fanCurve`/`fanCurveBaseline` 各固定 6 项，`fanCurveDefaults` 保持 12 表；字段形状见「快照」。
- desired 键 `fanCurve.<模式>.<Cpu|Gpu>` 共 6 个，排在 `gpuPower.*` 之后、`profileConfig.*` 之前：先落 blob，`profileConfig` 重套时厂商读到新值。提交值与基线全等时该键从期望状态移除；回放确认同样移除。

### 显示

| item | 值 | 说明 |
|---|---|---|
| `displayMode` | `Standard`/`Gaming`/`Video`/`Reading`/`Custom` | 写入已保存模式，回读依赖 `Current=true` 回调 |
| `vendorConsole` | `true`/`false` | `true`＝厂商色彩组件在位；`false`＝改名屏蔽；入参只有布尔 |
| `displayModeConfig` | 八段规范串，见下 | 按模式读改写七字段 |
| `displayModeRecover` | 模式名 | 瞬时项，不进状态文件、不回放；确认后移除该模式已持久化的 `displayModeConfig.<模式>` 期望键，避免下次启动回放覆盖恢复结果 |
| `displayModeManagement` | `true`/`false` | 色彩管理总开关；进回放，排在模式配置之前 |

```text
displayModeConfig = <模式>|<brightnessAc>|<brightnessDc>|<contrast>|<colorTemp>|<R>|<G>|<B>
亮度/对比度 = 0–100；色温 = 4000–10000 步长 100；RGB = 0–255
```

- 色温范围是产品决定，不是厂商契约；厂商对 3000–12000 全部原样保存。
- 对比度线上是 `Single`，Core 发 `(float)值`，注册表落盘为 DWord 且无精度损失。

### 电池

| item | 值 | 说明 |
|---|---|---|
| `batteryMode` | `AcMode`/`Custom`/`BestBattery` | 预设与上限绑定发生在厂商 `SetBatteryMode` 内 |
| `batteryChargeLimit` | `50`–`100`，步长 10 | 只在当前模式为 `Custom` 时接受，否则返回 `battery mode is not custom` |

- `AcMode` 写 EC 100、`BestBattery` 写 EC 65、`Custom` 应用存档值；Core 只调 `SetBatteryMode`，不额外写上限；确认只要求 `GetBatteryMode` 回读枚举名。
- `GetBatteryChargingLevel` 返回存档上限，不是 EC 阈值；厂商启动时从注册表读 Mode/ChargeLimit 并 `ApplyCurrentSetting()` 重放。

### 键盘

| item | 值 | 说明 |
|---|---|---|
| `keyWinLock` | `true`/`false` | Windows 键锁定启用语义；厂商 `EnableWinKey` 入参是启用标志，Core 在写入边界取反 |
| `keyFnLock` | `true`/`false` | Fn 锁定启用语义 |
| `keyTouchpadLock` | `true`/`false` | 触控板切换键锁定启用语义；厂商 `EnableKey(DisableTouchPadToggle)` 入参是禁用标志，与锁语义同向、不取反 |
| `keyOsd` | `true`/`false` | 屏显提示启用语义；事件源开关 |
| `keyboardLedsEnabled` | `true`/`false` | 整灯开关；无 WCF getter，回读注册表 `Power` |
| `keyboardColor` | `RRGGBB` 或 `#RRGGBB` | 规范为大写六位十六进制；`desired` 保留用户请求色 |
| `keyboardBrightnessAc` / `keyboardBrightnessDc` | `0`–`100` | 两侧亮度 |
| `keyboardIdleTimerAc` / `keyboardIdleTimerDc` | `0`–`86400` 秒 | UI 只提供不超时/5 秒/30 秒/1 分钟/5 分钟/30 分钟六档 |

- 颜色读改写：保留两侧亮度，`Effect=Monocolor`、`ColorLength=1`、`Color[0]` 目标色、清空 `KeyColor`、`Speed=0`、`Direction=None`。
- 暖色：厂商 `R>230` 且 `B<20` 时把绿色乘 0.7 并写回；Core 不逆缩放，回读接受请求色或投影色，live 已满足时跳过 setter。
- 开关/颜色/亮度写入不会打开键盘；空闲定时器用秒，`IdleTimerNotification` 同步；AC/DC 用 `ACLineStatus==1`，其余含未知为电池。
- 厂商服务只保存空闲定时器，不写硬件；原版 `UniwillConsole.TimerCloseLed` 在到点后经 console 端点把 HID 0x09 亮度写 0、输入时写回当前侧 profile 亮度，不碰 `Power`/开关。该执行者被屏蔽后，由用户会话托盘用一个 message-only 窗口注册键盘 Raw Input（`RIDEV_INPUTSINK`，UsagePage/Usage=1/6）检测活动：只有内置键盘（设备名子串 `MSFT0001`，探针确认）算活动，鼠标与外接键盘忽略——这是对原厂 any-input 唤醒的刻意偏离。一次性 deadline 计时器到当前电源侧阈值发一次 `idle off=true`；内置按键即时恢复 owned cut（`off=false`）并重武装。托盘三路输入全为事件驱动、无轮询：活动来自 Raw Input；电源侧来自 `SystemEvents.PowerModeChanged`（框架托管的隐藏窗口；状态变化/恢复时重读 `GetSystemPowerStatus`，与 OSD 同源）；开关与空闲阈值来自状态管道 `watch` 推送，Core 在键盘开关/空闲定时器确认变化时推 config 帧，重连即重推当前值。手动关、开关/亮度/电源未知、定时 0 都不熄灭。配置推送把空闲改为不超时、或把阈值抬到剩余时间大于 0 时，托盘释放 owned cut 并发一次 `off=false`，不按键也立即重亮。UI 应用新的开关/颜色/效果/亮度时，厂商在写入中重应用档案、键盘重新亮起；watch 帧的 `keyboardLightSeq` 变化让托盘放弃 owned cut、发一次幂等 `off=false` 并重启空闲时钟，超时随即继续生效（厂商已重亮时这次恢复只是把 profile 亮度再写一遍，同时闭合「灯光写先落地、熄灭意图后执行」的顺序盲区）。开关或任一侧空闲档位在两帧已知的配置之间发生变化时，托盘同样重启空闲时钟：改设置的人在场，即使没敲内置键，剩余时间也不能按上一次按键算。AC/DC 切换时厂商重新应用 profile 亮度，托盘在电源侧真正变化时同样重启空闲时钟，并释放 owned cut、发一次幂等 `off=false`。托盘启动首个状态会话对账一次 `off=false`，覆盖 Core 与托盘一起重启后硬件仍停在 0；Core 记录自己最后一次写成过的 `off`，在服务停机、或托盘管道无会话超过 2s 宽限时补一次恢复，恢复因前提未知被跳过时在连上厂商后按 1s 补发。该写不进 `desired`/回放，也不改 `keyboardLedsEnabled`。

### 光条

| item | 值 | 说明 |
|---|---|---|
| `lightbarColorAc` / `lightbarColorDc` | 三段竖线串，各 `0`–`100` | 规范串去前导零；读改写只替换该侧颜色，保留该侧 Effect |
| `lightbarEffectAc` / `lightbarEffectDc` | `Monocolor`/`Rainbow` | 每侧效果；读改写只替换该侧 Effect，发整 profile |
| `lightbarEnabled` | `true`/`false` | 整体开关；回读为「任一侧不是 `Monocolor`+`0|0|0` 即 true」；关只在任一侧未熄灭时写：捕获完整 profile 到记忆 → 两侧 `0|0|0`/`Monocolor`、呼吸 false；开只在两侧都已熄灭时恢复记忆，无记忆用默认（AC Rainbow `100|100|100`、DC Monocolor `0|0|0`、呼吸 false）；瞬时项，不进回放 |
| `lightbarResetAc` / `lightbarResetDc` | `true` | 分侧恢复默认；AC 回 Rainbow `100|100|100`、呼吸 false、AC 定时 0；DC 回 Monocolor `0|0|0`、DC 定时 30、呼吸不动；瞬时项，不进回放 |
| `lightbarBreathing` | `true`/`false` | 睡眠时应用呼吸效果；写入不动两侧颜色与效果 |
| `lightbarIdleTimerAc` / `lightbarIdleTimerDc` | `0`–`18000` 秒 | 上限是厂商 NSS 的 `IDLE_MAX_INT`＝5 小时；UI 提供与键盘相同的六档 |

```text
lightbarColor = R|G|B    # 三个 0–100 整数
```

- 光条是 lightbar 不是 `ChassisLed`；读改写先 `GetCurrentLightbarProfile`，任一侧 null 抛 `LightbarProfileNotFoundException`。
- 颜色写入保留该侧效果；效果写入保留两侧颜色；未写侧整组原样复制。档位是 EC 0–100，不是 255。
- 熄灭必须 `Effect=Monocolor` 配 `0|0|0`：厂商 `Rainbow` 会覆盖全 0 颜色。分侧开关是 UI 复合写（颜色 0 + 效果 Monocolor，呼吸不动）；整体开关关时两侧都清并把呼吸置 false。`lightbarEnabled` 的回读与整体开关的写判据沿用同一熄灭定义。
- 分侧恢复默认同时回读 profile 与对应定时器；`lightbarEnabled`/`lightbarReset*` 确认后把实际落地的子项写入 `desired`，命令本身不回放。
- 主端点无开关：`SwitchLightBarLED` 只在 `IUniwillConsoleService`；该端点的客户端 `UniwillConsole.exe` 被改名屏蔽，Core 不连。
- 记忆：每侧 last color/effect 只在该侧颜色非全 0 时更新；整体开关关时捕获 master 记忆（两侧颜色/效果/呼吸）。两者随状态文件的 `memory` 段持久化，跨 Core 重启保留；master 记忆不暴露给快照。
- `CurrentLightbarProfileNotification` 零调用，Core 不消费；profile 持久化在 `HKLM\SOFTWARE\Uniwill\RGBLightbar`，Core 只经 WCF 读写。
- 空闲熄灭：原厂倒计时与关灯执行者在被屏蔽的 console 里，主端点只有持久 profile 写，所以由 Core 执行——取当前电源侧，捕获该侧颜色/效果 → 只把该侧写成 `Monocolor`+`0|0|0`（另一侧与呼吸原样）→ 回读确认。cut 期间快照与 `watch` 帧都报捕获值（UI 不跳变）；所有读改写经去 cut 基底，用户任一光条写都会把捕获值带回并清掉 cut。cut 捕获经状态文件 `memory` 段（`lightbarIdleCutSide/Color/Effect`）持久化，重启后写回，不进 `desired` items、不参与回放。恢复写比用户写用更短的确认窗口（100 ms 轮询、600 ms 窗口），避免把排在后面的键盘恢复拖过 2 秒。

### 热键命令

- `profileNext`：只接受 `true`；狂暴开启先写 `benchmarkMode=false`；Whisper 开启时类型置 `Off`、重应用保留档位、补读 Whisper，这一按不前进；否则轮切 Performance→Balanced→BatterySaver→Performance。
- Whisper 硬件覆盖解除不到：厂商性能键内部调用双参 `SetWhisperModeType(0,false)`，克隆契约只有单参；对齐需给厂商二进制加 IL。
- `benchmarkToggle`：取狂暴反值；开启沿用 `benchmarkMode=true` 的前置检查。
- 两项确认写都合成屏显帧；`SetBenchmark` 只在值变化时推，写路径再比 `osdSeq`，没推过强制补一帧。
- 物理亮度键事件：`RGBKeyboardBrightness` 序号变化且注册表 `Power=0` 时，worker 直接写 `keyboardLedsEnabled=true` 并保存 `desired`；开关已知为开或未知时不写。事件受 `keyOsd` 门控，屏显关闭时不触发。

## 写执行

- 回读：setter 后每 100 ms 读 getter，最多 2 秒；规范串相等才更新 `desired`。
- 错误：异常保留类型名；有值不等 `readback mismatch`；从未读到 `readback timeout`。
- 预算：调用方等 5 秒；body 截止 4.5 秒；剩余不足 500 ms 返回 `write abandoned` 且不调 setter；调用方超时 `write timeout`，worker 仍可能落定。
- 键锁：`keyWinLock`/`keyFnLock` 同 item 两次 apply 间隔 1 秒（WinKey 去抖约 800 ms）；越过截止 `write abandoned`；缺键 `KeyStateNotFoundException`。
- displayMode：调用 `SetDisplayMode`；回读 `GetCurrentDisplayMode` + `DisplayModeCallback(Current=true)`，最多 2 秒；无目标返回 `display mode not found`。
- 狂暴：开启时拒绝 `profile`/`passiveCooling`/`whisperMode`/`whisperFps`/`profileConfig` 与三档 `cpuPower`，返回 `benchmark mode is on`；开狂暴要求 Whisper/被动散热关闭（`whisper mode is on`/`passive cooling is on`）；`benchmarkMode=false` 始终允许。
- 功耗墙：Whisper 开启时拒绝全部 `cpuPower`（`whisper mode is on`），因为 Whisper 硬编码对绕过缓存；狂暴开启时只接受 `Benchmark` 行。
- 依赖：`batteryChargeLimit` 非 Custom 返回 `battery mode is not custom`；`whisperFps` 在 Whisper 关闭返回 `whisper mode is off`。
- 键盘开关：回读 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power`；缺失/不可读为未知，不默认 `true`。
- 光条：`SetLightbarProfile` 一次替换整个 profile；任一侧为 null 先抛 `LightbarProfileNotFoundException`；定时器用 `GetLightBarIdleTimerValue()` 按侧回读。
- 组件：只改目录项名；路径/名字/哈希来自 `src/Shared/ConsoleComponent.cs`；改名前后校验原厂哈希，不符 `VendorConsoleRenameException`；屏蔽后按映像路径 bounded kill（只结束 `MainModule.FileName` 等于启用名的进程，2 秒预算），未退出 `ConsoleProcessDidNotExitException`；不进状态文件/回放。
- 组件确认：目标名在位、另一名不存在；`vendorConsoleKnown` 由两名恰好一个在位判定；工作线程每 5 秒重读，不走 WCF、不推进 `lastReadUtc`。
- 屏显：`EnableOnScreenDisplay` 回读 `HKLM\SOFTWARE\Uniwill\OSD\Enable`；`OsdNotification` 写缓存；缺失/不可读为未知，不默认 `true`。
- 显示色彩：按类型找真实 `Index`，替换七字段后 `UpdateDisplayMode`，不存在 `DisplayModeNotFoundException`；回读七字段不依赖回调；`displayModeRecover` 先校验索引；`displayModeManagement` 回读 `Display\DisplayColor\ModeEnable`（值名 `Temperature`）；注册表读取在 `src/NUCFix.Core/DisplayColorState.cs`，与 `OsdState`/`KeyboardLighting` 同形。
- 性能热键：`osdType==PerformanceMode` 且序号变化时 `ReadProfiles()`；core-origin 帧不重读（Core 自己的确认写已更新 `profiles` 缓存），失败忽略；vendor 不退出 benchmark，Core 在首个性能键事件且 benchmark 开启时先写 `benchmarkMode=false` 再重读。
- 屏显合成：`SetOsd` 与厂商帧共用 `osdSeq`，`origin` 为 `vendor`/`core`；狂暴开 `BenchmarkMode/1`，关优先 `PerformanceMode/<index>`，未知才 `BenchmarkMode/0`；只在值变化时合成。
- 记忆：`benchmarkPrevProfile`/`whisperPreProfile` 只在进程内并进快照。

## 启动恢复

- 状态文件：默认 `%ProgramData%\NUCFix\desired.json`，`--state <path>` 覆盖；只保存回读确认过的可回放项，共 45 个键；另有不参与回放的 `memory` 段。
- 文件版本 4：`{"version":4,"savedUtc":"...","items":[{"key":"profile","value":"Balanced"}],"memory":{"lightbarLastColorAc":"100|0|0"}}`；加载接受 1/2/3/4，保存统一写 4。
- 保存：先写同目录临时文件并刷盘，再原子替换；写入确认后同步保存；保存失败只记日志，不回滚硬件。
- 加载：缺失文件按空状态；JSON 损坏、版本未知或任一条目非法（未知键、值不合法、`profileConfig` 键与档位不符）都丢弃整份状态并记录，不删除原文件。
- 迁移：加载 v1 时丢弃暖色 `keyboardColor`（v1 存的是预补偿值，重放会再暗 30%；硬件保留当前颜色，UI 显示 `—`）；加载 v1–v3 时为已有 `lightbarColorAc/Dc` 补对应 `lightbarEffect=Monocolor`。
- 不认识版本 4 的 Core 会丢弃整份状态；降级安装前先备份或删除 `desired.json`（见 `docs/installer.md`）。

45 个回放键分组：

| 组 | 键 |
|---|---|
| 功耗墙 | `cpuPower.Performance`、`cpuPower.Balanced`、`cpuPower.BatterySaver`、`cpuPower.Benchmark` |
| 显卡功耗墙 | `gpuPower.Performance`、`gpuPower.Balanced`、`gpuPower.BatterySaver`、`gpuPower.Benchmark` |
| 风扇曲线 | `fanCurve.Performance.Cpu`、`fanCurve.Performance.Gpu`、`fanCurve.Standard.Cpu`、`fanCurve.Standard.Gpu`、`fanCurve.Quiet.Cpu`、`fanCurve.Quiet.Gpu` |
| 性能 | `profileConfig.Performance`、`profileConfig.Balanced`、`profileConfig.BatterySaver`、`profile`、`passiveCooling`、`whisperMode`、`whisperFps` |
| 键锁/屏显 | `keyWinLock`、`keyFnLock`、`keyTouchpadLock`、`keyOsd` |
| 显示 | `displayMode`、`displayModeManagement`、`displayModeConfig.Standard`、`displayModeConfig.Gaming`、`displayModeConfig.Video`、`displayModeConfig.Reading`、`displayModeConfig.Custom` |
| 键盘 | `keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc` |
| 光条 | `lightbarColorAc`、`lightbarColorDc`、`lightbarEffectAc`、`lightbarEffectDc`、`lightbarBreathing`、`lightbarIdleTimerAc`、`lightbarIdleTimerDc` |

- 不回放：`benchmarkMode` 是瞬时状态；电池模式与存档上限由厂商服务按注册表重放；`vendorConsole` 与 `displayModeRecover` 刻意不在集合内。
- 稳定窗口：连接成功、订阅完成且首轮刷新收到设备数据后开始计时；连续 30 秒无断连才回放；断连或重连重置。
- 轮次：每个 Core 进程只执行一轮；回放开始前由控制台新确认的写会从本轮移除，并保存给下一次进程；旧控制台 `NucSoftwareStudio` 运行时暂停写入。
- 顺序（前）：四档 `cpuPower` → 四档 `gpuPower` → 六档 `fanCurve` → 三档 `profileConfig` → `profile` → `passiveCooling` → `whisperMode` → `whisperFps` → `keyWinLock` → `keyFnLock` → `keyOsd` → `displayMode` → `displayModeManagement` → 五个 `displayModeConfig.<模式>`。
- `cpuPower`、`gpuPower` 与 `fanCurve` 必须排在 `profileConfig` 之前：`profileConfig` 命中活动档位时会重套 profile，补丁后的服务在那次写入里读三个 blob，覆盖值要先就位。
- 顺序（后）：`keyboardLedsEnabled` → `keyboardColor` → 键盘 AC/DC 亮度 → 键盘 AC/DC 空闲 → 光条 AC/DC 颜色 → 光条 AC/DC 效果 → 光条呼吸 → 光条 AC/DC 空闲。颜色先于效果，保证旧存档或关闭前的颜色记忆不在效果切换时丢失。
- 跳过：`whisperFps` 在存档 Whisper 为 `Off`/缺失时跳过；键盘颜色与亮度只在 `keyboardLedsEnabled=true` 时回放，否则三项标 `skipped` 且不碰硬件；键盘空闲设置不受开关门控（到点熄灭只在开关已知为开时执行）；光条七项排在键盘之后，熄灭态以 `Monocolor` + `0|0|0` 回放，无关闭态跳过。
- 每项先读 live，相等即完成；否则走与 `set` 相同的守卫与回读确认。
- 失败按 1 秒、3 秒退避最多 3 次，仍失败则记录并继续其余项，整轮以 `partial` 结束；`not connected` 与断连不消耗尝试，等下一个稳定窗口继续；已完成项重连后不重复。
- 回放通过单写者队列执行，与 UI 写入串行。
- 空闲 cut 恢复：启动读到状态文件 `memory` 段的 `lightbarIdleCut*` 时，先入队一次该侧写回并清键，不等回放；键盘的 HID 瞬态不进状态文件，仍靠托盘启动对账与停机/失主补恢复。
- 唤醒复核：`CoreService` 开启 `CanHandlePowerEvent` 并在 `OnPowerEvent` 收到 `ResumeSuspend`/`ResumeAutomatic` 时通知 `Engine`；短时间多次唤醒合并为一轮并从最新唤醒起算 5 秒稳定窗。稳定窗满且已连接、启动回放已完成、旧控制台未运行时，经单写者队列仅复核 `passiveCooling`：从当前期望状态取已确认值（缺键或与 live 一致即跳过），走与 `set` 相同的守卫和回读确认；失败按 1 秒、3 秒退避最多 3 次，断连不消耗尝试，手动确认写入 `passiveCooling` 会取消挂起轮次；不改写 `lastWrite`、状态文件与 `restore` 快照。
- 快照 `restore`：`{ state, error, savedUtc, startedUtc, finishedUtc, total, done, failed, pending, attempts, items }`；`state` 为 `none`/`waiting`/`replaying`/`complete`/`partial`；`items` 每项含 `key`、`value`、`state`、`attempts`，`state` 为 `pending`/`writing`/`done`/`skipped`/`failed`；UI 只显示，不触发回放。

## 快照

快照字段按组：

| 组 | 字段 |
|---|---|
| 连接 | `schema`、`timeUtc`、`lastReadUtc`、`connected`、`everConnected`、`servicePid`、`connectedSinceUtc`、`reconnectCount`、`lastError`、`featureCount`、`features` |
| 性能 | `profile`、`profiles`、`benchmarkMode`、`benchmarkModeKnown`、`passiveCooling`、`passiveCoolingKnown`、`whisperMode`、`whisperFps`、`fanCurveDefaults`、`fanCurveDefaultsKnown`、`fanCurve`、`fanCurveKnown`、`fanCurveBaseline`、`fanCurveBaselineKnown` |
| 键锁/OSD | `keyWinLock`、`keyWinLockKnown`、`keyFnLock`、`keyFnLockKnown`、`keyTouchpadLock`、`keyTouchpadLockKnown`、`keyOsd`、`keyOsdKnown`、`osdSeq`、`osdType`、`osdStatus`、`osdAtUtc` |
| 显示 | `displayMode`、`displayModeKnown`、`displayModes`、`vendorConsoleEnabled`、`vendorConsoleKnown`、`vendorConsoleRunning`、`displayModeManagement`、`displayModeManagementKnown` |
| 键盘 | `keyboardLedsEnabled`、`keyboardLedsEnabledKnown`、`keyboardColor`、`keyboardColorKnown`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardBrightnessKnown`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`、`keyboardIdleTimerKnown`、`keyboardEffect`、`keyboardEffectKnown` |
| 光条 | `lightbarColorAc`、`lightbarColorDc`、`lightbarEffectAc`、`lightbarEffectDc`、`lightbarBreathing`、`lightbarProfileKnown`、`lightbarIdleTimerAc`、`lightbarIdleTimerDc`、`lightbarIdleTimerKnown`、`lightbarLastColorAc`、`lightbarLastColorDc`、`lightbarLastEffectAc`、`lightbarLastEffectDc` |
| 电源/电池 | `powerPluggedIn`、`powerKnown`、`batteryCharge`、`batteryMode` |
| 其他 | `auroraEnabled`、`auroraEnabledKnown`、`notifications`、`catalog`、`desired`、`lastWrite`、`restore`、`metrics` |

- `timeUtc` 构建时刻；`lastReadUtc` 最后一次设备数据（轮询或通知），从未收到为空串。
- `connected=false` 时 `connectedSinceUtc` 为空；`everConnected=false` 且 `lastError` 为空表示首连未完成。
- `profiles` 三档 `{ index, ac:{cpuMode,dGpuMode,fanMode}, dc:{...} }`；refresh 从 `GetCurrentProfiles` 读，`ProfileSetting` 按档位更新。
- `batteryCharge` 是存档自定义上限，不是电量或 EC 阈值；预设档位下不变。
- `displayModes` 每项 `{ index, type, brightnessAc, brightnessDc, contrast, colorTemp, red, green, blue }`；`displayMode` 是最近 `Current=true` 回调或 refresh 的类型名。
- `keyboardColor` 是 profile `Color[0]` 的大写 `RRGGBB`（无颜色为空）；`keyboardEffect` 是效果名；`keyboardLedsEnabled` 是注册表 `Power`；`keyboardBrightnessAc/Dc` 是 profile 两侧亮度。
- `lightbarColorAc/Dc` 是 `R|G|B` 档位串（0–100，未知为空串）；`lightbarEffectAc/Dc` 是 `Monocolor`/`Rainbow`，未知 `Unknown`。
- `lightbarBreathing` 是睡眠时应用呼吸效果；`lightbarProfileKnown` 表示整次 profile 读取是否成功（覆盖颜色、效果、呼吸）。
- `lightbarIdleTimerAc/Dc` 是两侧秒数（未知 -1）；`lightbarIdleTimerKnown` 表示是否读到。
- `lightbarLastColorAc/Dc` 与 `lightbarLastEffectAc/Dc` 是开关行记忆，更新与持久化规则见「光条」；整体开关的 master 记忆只供命令内部使用，不进快照。
- `powerPluggedIn` 为 `ACLineStatus==1`；`powerKnown` 表示值不是 255；每次构建快照重读，不推进 `lastReadUtc`。
- `fanCurveDefaults` 固定 12 表（3 档 × Cpu/Gpu × AC/DC），每项 `{ mode,type,ac,up,down,duty }`，三数组各 16 点；`duty` 是 EC 原始值 0–200，不是百分比；`255` 表示无温度阈值。
- 曲线：`RestoreFanCurve` 在 1.0.3.11 是纯读，只组装 `Default_Curve_Table` 的 performance/standard/quiet；每个客户端实例一次，重连即重试，成功缓存全量输出，异常只置 `fanCurveDefaultsKnown=false`；被预算中断的尝试不置已试标志。
- `fanCurve` 固定 6 项 `{ mode,type,custom,up,down,duty }`：blob 有该表 mask 时取 blob 行并 `custom=true`，否则取 `fanCurveBaseline` 行；`fanCurveKnown` 要求读到 6 张生效表与 6 张基线表，两者都缺 `Baseline` 时按本次 `fanCurveDefaults` 生成并持久化一次。
- `fanCurveBaseline` 固定 6 项 `{ mode,type,up,down,duty }`，来自注册表 `Baseline`，不从 EC 读回；它既是安全下限的锚，也是「恢复默认」的基准。
- 不可用：`GetFanCurve`/`SetFanTable` 解引用未赋值表，`UpdateFanCurveNotification` 零调用，Core 不消费。
- `cpuPower` 固定四行 `{ mode,pl1,pl2 }`（Performance/Balanced/BatterySaver/Benchmark），取注册表 blob，缺失时铺原厂默认；`cpuPowerDefaults` 恒为 65/90、45/65、30/60、100/110。
- `cpuPowerKnown` 不是「曾成功取得」标志：原厂默认始终已知，所以它恒 true，断连由 `connected` 表达。
- `gpuPower` 固定四行 `{ mode,tgp,db }`，取 `GpuWalls` blob，缺失时铺原厂默认；`gpuPowerDefaults` 恒为 25/20、0/20、0/0、45/20，`gpuPowerKnown` 同样恒 true。0 表示该旋钮关闭。
- blob 在 refresh 请求与每次 `cpuPower`/`gpuPower` 提交后重读；`status` 与 watch 帧只服务缓存快照，不触发重读——CLI 查墙要先 `refresh`。
- 23 个 known 标志表示对应字段是否曾成功取得，初始 false；确认后读失败/断连不清除，字段保留上次有效值。
- 确认来源（一）：`benchmarkMode`/`auroraEnabled` 可由轮询或通知；`passiveCooling` 仅由 `SetState` 轮询确认，`PassiveCoolingMode` 推送未消费；键锁可由 refresh/回读/`KeyStateNotification`。
- 确认来源（二）：`keyOsd` 只由注册表 `OSD\Enable` 确认；`displayMode` 由 refresh 回调；键盘/光条由 refresh/回读/对应通知；`fanCurveDefaults` 只由那一次 `RestoreFanCurve` 确认。`ApplySysMon` 只推进 `lastReadUtc` 与指标，不确认字段。
- known 是有效性契约：缺键按 unknown，不得回退 false 或全局 `lastReadUtc`；缺键显示 `—` 是预期降级。
- `catalog`：静态目录，不读硬件；六组 `performance`/`fan`/`lighting`/`shortcuts`/`display`/`battery`，`items` 含 `id`、`feature`（空串无特性门）、`takenOver`；当前 24 项、21 项已接管。
- 已接管：`profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`、`whisperFps`、`profileConfig`、`cpuPower`、`gpuPower`、`fanPower`、`keyboardLed`、`lightbarSingleColor`、`lightbarMultiColor`、`keyWinLock`、`keyFnLock`、`keyTouchpadLock`、`keyOsd`、`displayMode`、`displaySettings`、`vendorConsole`、`batteryMode`、`batteryChargeLimit`。
- 能力项：`fanPower`（`FanPowerMode`）= 三档风扇模式 + 转速 + 默认曲线只读；`keyboardLed`（`KeyboardLedIndividualKeyControl`）= 整灯/单色/亮度；`lightbarSingleColor`（`LightbarSingleColor`）= 光条单色/呼吸/空闲/整体开关/分侧默认；`lightbarMultiColor`（`LightbarMultiColor`）= 每侧效果（含 Rainbow），厂商 feature 仍不声明，UI 门控继续用 `LightbarSingleColor`；`displaySettings` = 色彩编辑 + 管理开关 + 组件开关。
- 未接管：`chassisLed`、逐键颜色/效果、厂商 `GetFanCurve`/`SetFanTable` 表接口；`keyNumPad`/`batteryChargeRate` 不在目录内（原因见 `docs/review-deferred.md`）。
- `desired`：`set` 回读确认的项，值为规范串；`passiveCooling` 用启用语义；`profileConfig` 按档位覆盖，最后确认的一档保留；`lightbarEnabled`/`lightbarReset*` 不入 `desired`，确认后写入其实际子项。
- 保留：`whisperFps`/`batteryChargeLimit` 在切到 `Off`/预设后仍保留最后值；两个键锁、`displayMode`、键盘六项、光条七项按最近确认值保留；开关为 false 时颜色/亮度仍保存但回放跳过。
- `keyboardColor`：`desired` 是请求色，快照/`lastWrite.observed` 是厂商实际值；不得把实际色当请求色回写。
- 跨进程：状态文件与快照 `restore`；`desired` 不因重启自动恢复；`lastWrite` 字段 `item`/`requested`/`observed`/`confirmed`/`error`/`atUtc`，失败也更新；live 与 `desired` 不同不视为错误。
- `metrics`：以 `SysMonType` 名为键，值 `{ fields, updatedUtc, ageMs }`；`fields` 是原始 `SystemMonitorData.Data`，数值不换算；`Fan` 字段是 `CpuFanSpeed`/`GpuFanSpeed` + `CpuFanDuty`/`GpuFanDuty`。同通道的空 `Data` 帧不覆盖已有字段：厂商对 `Cpu` 交替推送空帧与真实帧，空帧只计入通知活性，不更新 `fields`/`updatedUtc`。

管道 ACL：创建者与 `LocalSystem` 完全控制，`BuiltinUsers` 读写；WCF 端点本身无认证，ACL 不构成机密边界。

## OSD 管道

`\\.\pipe\NUCFix.Osd.v1`，只推不读，行分隔 JSON（UTF-8），单客户端独占。

```json
{"event":"osd","seq":4,"type":"FnLock","status":0,"atUtc":"2026-01-01T00:00:00.0000000Z","enabled":true,"known":true}
```

- 连接即推一帧当前状态，之后每个事件推一帧；第二个连接直接丢弃。
- `CapsLock`(5) 与 `NumPad`(4) 的厂商码在 `SetOsdEvent` 入口丢弃：不写帧、不推进 `seq`。这两项由屏显进程 Raw Input 本地检测并从系统键态取文案（厂商 status 不可靠、回调约晚 200ms）。
- `seq` 是事件序号，渲染器靠它区分「新按键」与「同一事件重复帧」；开关态或 `known` 变化也推帧，此时 `seq` 不变。
- `known` 表示 `keyOsd` 是否已读到；`enabled = known && keyOsd`；首次刷新前 Core 也会推 `enabled=false`。
- 渲染器只在 `known=true && enabled=false` 时退出；`known=false` 或缺键时忽略该帧并保持运行。
- 推帧判据同时比较 `seq`、`enabled`、`known`；写等待上限 1.5 秒，超时丢弃该会话。
- 空闲轮询 1 秒，只用于发现开关态变化；事件本身到达即推。
- 绑定失败只记警告、不影响启动：主管道才是启动判据。

## 状态管道

两条命名管道，行分隔 JSON（UTF-8），各自单客户端、单实例；读取答案全部来自缓存快照，不排队刷新。

**诊断管道 `\\.\pipe\NUCFix.Status.v1`** 只接受 `ping`/`status`；`watch`/`idle` 与其它写意图一律回 `{"ok":false,"error":"unsupported op: <op>"}`（`core.log` 每实例记一行）；连上 5 秒不发请求释放名额，发过请求后空闲 10 秒释放。**托盘管道 `\\.\pipe\NUCFix.Status.Watch.v1`** 给托盘常驻会话：`watch` 推空闲配置帧（键盘/光条/接管态），另收瞬态 `idle`，`status`/`ping` 同诊断管道。

| op | 响应 |
|---|---|
| `ping` | `{"ok":true,"pong":true,"id":<回显>}` |
| `status` | `{"ok":true,"snapshot":{...},"id":...}`，同主管道 `status` 的快照 |
| `watch` | 先回 `{"ok":true,"event":"start"}`，随即推一帧当前配置，之后只在任一字段变化时推 `{"event":"config","keyboardLedsEnabled":…,"keyboardLedsEnabledKnown":…,"keyboardIdleTimerAc":…,"keyboardIdleTimerDc":…,"keyboardIdleTimerKnown":…,"keyboardLightSeq":…,"lightbarSwitchEnabled":…,"lightbarProfileKnown":…,"lightbarIdleTimerAc":…,"lightbarIdleTimerDc":…,"lightbarIdleTimerKnown":…,"lightbarLightSeq":…,"vendorConsoleEnabled":…,"vendorConsoleKnown":…}`；连接断开即结束订阅 |
| `idle` | `{"op":"idle","target":"keyboard"\|"lightbar","off":true\|false}` → `{"ok":true}`（请求带 `id` 时原样回显）；缺 target 或未知 target 拒绝。`keyboard` 转成瞬态 HID 亮度写，`lightbar` 转成一次瞬态 profile cut/restore；都不写 `desired` |
| 其它（含 `refresh`/`set`） | `{"ok":false,"error":"unsupported op: <op>"}` |

- 为什么需要：主管道单客户端且被 UI 的 `watch(seconds=0)` 长期占用；狂暴是瞬时 bool、风扇模式只存在于 `profiles` 缓存，托盘不能直读注册表或厂商服务；键盘空闲检测在用户会话托盘（session 0 读不到输入），HID 亮度写由 Core 执行。托盘用一个常驻连接同时完成 `watch` 订阅、面板 `status` 查询与 `idle` 意图，请求与应答按 `id` 关联。两条管道分开是因为常驻 `watch` 会话豁免死线，若与诊断通道共用一条，会永久占满它唯一的客户端名额。
- `watch`：每会话一个订阅，重复请求只再回一帧 `start`；推送由 `StateCache.KeyboardChanged`（键盘/光条开关、配置档、亮度、空闲定时器与接管态确认写入；以及每次真正到达厂商的开关/颜色/效果/亮度写）唤醒，另以 1 秒兜底只检查不写；帧按整份 JSON 去重。`keyboardLightSeq`/`lightbarLightSeq` 每发生一次到达厂商的对应写自增（空闲定时器写与回读不自增），托盘据此在厂商重亮后放弃自己持有的熄灭并发一次幂等 `off=false`。订阅会话豁免握手/空闲死线（长连接），连接断开、写等待超 1.5 秒或推送线程异常即结束会话。
- `idle` 的 `target` 必填；解析在 `Respond` 之前完成，不改变快照语义。键盘：Core 由 worker 按当前电源侧取 profile 亮度，发 HID 0x09（`off` 时亮度 0，恢复时当前亮度），不进入 `desired`、不参与回放，也不改 `keyboardLedsEnabled`。光条：见「光条」的空闲熄灭，没有 cut 记录时的恢复是无害 no-op。开关/亮度/电源未知时跳过并仍回 `ok:true`（`ok` 只表示请求被接受）；恢复方向的跳过由 Core 记为待补，连上厂商后按 1s 重试，且被一次新的熄灭取代。
- 接管：Core 每 5 秒读一次改名对（纯文件存在性，不需要后端连接），结果进帧与快照。只有「已知且被屏蔽」时托盘才启动自研时钟；原厂组件在位时托盘不 arm，Core 若仍持有熄灭会立即恢复。判据变化时 `core.log` 写一行 `idle clock tray=… takeover=… vendorConsole=… keyboardIdle=… lightbarIdle=…`，不随 tick 重复。
- 非法 JSON 回 `malformed request`，空行不回帧，快照委托异常回 `snapshot unavailable`，异常不逃出连接线程。
- 预算：连上 5 秒不发请求释放名额；发过请求后空闲 10 秒释放（`watch` 订阅会话两者都不适用）；写等待 1.5 秒；accept 失败退避 500 ms；缓冲 64 KB（快照含 catalog 与曲线表）。`Stop()` 主动 Dispose 活动连接，等待上限 1 秒。
- ACL 与主管道一致（创建者与 `LocalSystem` 全权、`BuiltinUsers` 读写）；`idle` 只发 HID 亮度 0/当前亮度，不改 `desired`、`Power` 或键盘开关。
- 启动日志：`core started pipe=… osdPipe=… statusPipe=… trayPipe=… address=…`；任一条绑定失败写 `status pipe unavailable` / `tray pipe unavailable (<name>): …`，不影响另一条、主管道、退出码与托盘拉起（托盘管道不可用时托盘收到空名字，跳过设备探测）。

## 契约层

- `src/NUCFix.Contracts` 是厂商契约的克隆，不引用 `UniwillService.exe`。
- DTO 与枚举放 `IntelSDK`，接口放 `WCFService`，与厂商 CLR 命名空间一致。
- 类型没有序列化特性，`DataContractSerializer` 用 CLR 命名空间生成线上命名空间；换命名空间即破约。
- `OperationContract` 的 `IsOneWay` 必须与线上一致，否则回调消息无回复、客户端挂起。
- 数据形状已用 `tools/repro/ContractDump.exe` 对拍：同一组实例在厂商类型与克隆类型上序列化结果完全一致。

## 构建与验收

| 命令 | 用途 |
|---|---|
| `build.cmd` | 全仓唯一构建入口：生成 Contracts、Patcher、Core、Tray、Ui、Osd、Installer 与 CoreCli、Inspector、ReproClient；Core 输出目录另含 `NUCFix.Tray.exe` 与 `NUCFix.Contracts.dll` 副本 |
| `NUCFix.Core.exe --selftest` | 队列合并、停机清理、快照形状、写目录、回读确认、状态存储与回放状态机；状态管道帧、单客户端、诊断角色拒绝 `watch`/`idle`、四名字守卫与托盘命令行 |
| `NUCFix.Tray.exe --selftest` | 图标尺寸、5 秒防抖、浅/深调色板、设备/后端文案与未知兜底、快照解析、键盘配置帧解析、「不超时/阈值增大重亮」与「开关/档位变化重启计时」判据、UI 路径解析 |
| `NUCFix.Core.exe --console` | 控制台模式 |
| `CoreCli.exe status` / `watch` / `watchcancel` / `stall` / `busy` | 读快照、订阅、同连接取消、卡死写不占名额、第二客户端被拒 |
| `CoreCli.exe set <item> <value> NUCFix.Core.v1` | 写入并回读确认，退出 0 表示 confirmed |
| `tools/gate/launch.ps1 -Phase <阶段标签> -Gate p2` | 先跑 `build.cmd`；提权整条跑完：装补丁 → Core 验收 → 还原，逐项日志在 `staging\p2.log` |

- 常用写命令：`set profile Balanced`、`set profileConfig "Balanced|2|2|2|2"`、`set cpuPower "Balanced|50|70"`、`set gpuPower "Balanced|20|10"`、`set batteryMode Custom`、`set batteryChargeLimit 80`、`set keyWinLock true`、`set displayMode Standard`、`set keyboardColor "#00FF00"`、`set lightbarColorAc "100|0|0"`。
- `build.cmd` 的每段编译与副本写入失败都会非零退出。
- `p2.ps1` 覆盖启动拒绝（退出码 3/4/5）、单客户端、`watch`/`cancel`/`stall`、服务拉起与重连、刷新手势、写路径与停机预算、SCM 服务模式、诊断状态管道（含托盘常驻时仍可读）、事件日志与收尾还原；`p4.ps1` 覆盖安装后的诊断状态管道、托盘进程与 Job 生命周期、托盘常驻时诊断管道仍可读、托盘自检。项数与最近结果见 `docs/gate-runs.md`，p4 细节见 `docs/installer.md`。

## 边界

- 已知缺口：管道 ACL 仍允许 `BuiltinUsers`；Core 未配置 SCM 失败恢复；不做 MSI/MSIX、签名、自动更新；UI 无单实例锁。
