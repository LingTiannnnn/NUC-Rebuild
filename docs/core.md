# NUCFix.Core

Core 是 `UniwillService` 与前端之间的常驻适配层：维持唯一一条 WCF duplex 连接，把监控回调整理成缓存并通过命名管道对外提供；所有对服务的调用都经过一个工作线程。

## 进程与线程

| 组件 | 职责 |
|---|---|
| `Engine` | 连接状态机、重连退避、服务拉起、工作线程 |
| `UniwillClient` | WCF duplex 客户端与全部 19 个回调实现 |
| `WorkQueue` | 单消费者队列，同 key 请求合并（后来者胜；已取走的请求另起一项） |
| `StateCache` | 线程安全快照：连接、配置、指标、期望状态与回放状态 |
| `DesiredStateStore` | 版本化状态文件的加载、校验与原子保存 |
| `ReplayController` | 启动回放的稳定窗口、顺序、重试与状态机 |
| `PipeServer` | 命名管道监听，单客户端准入 |
| `CoreService` | SCM 宿主，服务名 `NUCFixCore` |

线程：工作线程独占所有 WCF 调用；WCF 回调在 IO/线程池线程上只写缓存；管道连接由读取线程处理请求，`watch` 在单独的写线程上推快照。硬件写命令（P3 起）也走同一个工作线程，因此不存在并发写。

## 启动方式

```
NUCFix.Core.exe --console            控制台模式，Ctrl+C 停止（第二次 Ctrl+C 立即退出）
NUCFix.Core.exe                      服务模式，由 SCM 启动
  --pipe <name>                      覆盖管道名（默认 NUCFix.Core.v1）
  --address <ws-url>                 覆盖端点（默认 ws://127.0.0.1:58594/UniwillService）
  --state <path>                     覆盖状态文件（默认 %ProgramData%\NUCFix\desired.json）
  --no-service-start                 禁止 Core 拉起 UniwillService
  --exit-after-ms <ms>               测试参数（仅 console）：到点优雅停止，供门禁在原版服务上恢复设置
  --selftest                         进程内自检（队列合并、停机清理、快照形状、写目录、回读确认、状态存储与回放状态机），不接触硬件
```

环境变量同名覆盖：`NUCFIX_PIPE`、`NUCFIX_ADDRESS`、`NUCFIX_AUTOSTART_SERVICE=0`。日志写到 `%ProgramData%\NUCFix\logs\core.log`，超过 4 MB 轮转到 `core.log.1`，控制台模式同时输出到 stdout。

启动拒绝的退出码：`3` 端点不是回环地址，`4` 同一管道名已有 Core 实例，`5` 管道名不可用（被其它进程占用，或所有实例已满、无法建立监听）。同一管道名由 `Global\NUCFix.Core.instance.<pipe>` 互斥体约束；无法创建全局对象时退化为会话内互斥，此时由管道占用探测兜底。启动前会以客户端身份探测管道名，连上才算被占用；随后同步创建首个监听实例，创建失败直接退出 5，不会先写 `core started`。探测被拒绝访问只记警告并照常启动——互斥体才是实例判据，拒绝访问可能来自无关进程或其它会话。accept 循环的连续错误首条必记，之后每 10 秒最多一条；接受成功后重新计数。

## 连接语义

- 端点只接受回环主机（`ws`/`http` + `Uri.IsLoopback`），其它地址直接拒绝启动：绑定是 `Security=None`，写命令接入后不能把控制流量放出本机。
- 连接成功后立即 `SysMonitorSubscribe` 全部 11 种 `SysMonType`，再读取一次特性、性能状态、电池、Whisper、Aurora 建立缓存。
- 通道 faulted 或关闭后，旧客户端整体丢弃，按 1s → 2s → 4s → 8s → 10s 退避重连。
- 通道接收超时 8 秒是**会话空闲**超时，订阅通知会重置它，因此不约束单次调用；单次请求/应答的上限是发送超时 10 秒，一轮刷新约 13 次调用，后端整体卡死时按调用数累积。停机不取消在途调用：`Stop` 用 `Join(5000)` 封顶，worker 是后台线程，超时后照常走完收尾；连接阶段另有 `OpenTimeout` 5 秒上限，最坏约 5.3 秒。
- 连续失败 ≥2 次时尝试 `ServiceController.Start()`；启动后轮询 Running（500 ms 间隔，最多 15 秒），成功即重置退避。健康连接会把启动节流清零，下一次中断可立即拉起服务。
- 重连成功后重新订阅；缓存保留旧值并带 `updatedUtc`/`ageMs`，`reconnectCount` 递增，`lastError` 记录异常类型名。
- 读取分项进行：任一项失败仍视为可用连接，但 `lastError` 保留 `refresh partial: ...`；全部读取项失败或通道失效才算连接失败并重连。
- `lastError` 只放异常类型名：WCF 的本地化消息在代码页转换中会损坏 JSON。刷新请求的异常保留内层类型，`error` 直接给出 `TimeoutException`、`EndpointNotFoundException` 等名称。

## 管道协议

`\\.\pipe\NUCFix.Core.v1`，行分隔 JSON（UTF-8），一个客户端独占。第二个连接会收到：

```json
{"ok":false,"error":"busy: one client already connected"}
```

请求：

| op | 附加字段 | 响应 |
|---|---|---|
| `ping` | — | `{"ok":true,"pong":true}` |
| `status` | — | `{"ok":true,"snapshot":{...}}`，直接读缓存 |
| `refresh` | — | 已连接时排队到工作线程重读硬件后返回 snapshot；未连接时立即返回缓存快照；应答顶层带 `stale`（true 表示这次没读到硬件，给的是缓存）。合并请求的 `stale` 以实际执行的那次读取为准 |
| `set` | `item`、`value`、可选 `id` | 校验 item/value 后排队到工作线程；未连接直接返回 `not connected`；已连接时调用 setter 并轮询 getter 最多 2 秒，回读一致才 `confirmed:true`。应答含 `item`、`requested`、`observed`、`confirmed`、`elapsedMs`、失败时的 `error` 与 `snapshot`；`ok` 与 `confirmed` 同值 |
| `watch` | `intervalMs`（200–10000，默认 1000）、`seconds`（0 或负值为直到 `cancel` 或断开，负值按 0 夹取） | 先 `{"ok":true,"event":"start"}`，随后每周期一行 `{"event":"snapshot","snapshot":{...}}` |
| `cancel` | — | 停止当前快照流：`{"ok":true,"event":"stopped","reason":"cancel","watching":<bool>}` |

请求可带整数 `id`，所有请求应答原样回显；`watch` 的快照帧不带 id。`id` 只做请求关联，不做幂等键，Core 不缓存重复 id 的结果。

`watch` 在独立写线程上推快照，读取线程继续处理请求，因此同一连接可以在订阅期间发 `cancel`、`status`。`seconds` 到期时服务端发送 `{"event":"stopped","reason":"elapsed"}` 后停止推送，连接保持可用，由客户端决定何时关闭；关闭连接即释放唯一客户端名额。

写策略：快照帧最多等 200 ms 取写锁，取不到就丢帧（监控数据可丢弃）；请求应答等 3 秒，仍取不到或写失败才结束会话，日志带写入在途毫秒数（在途为 0 时说明写锁刚被释放）。`watch` 线程卡在写里超过 1.5 秒时，`cancel` 与新的 `watch` 直接结束会话，不会出现两个写者互相等锁；会话结束时唯一客户端名额在写线程收尾（最多等 500 ms 取写锁）后释放，不需要等卡住的写返回。写仍在途时不释放 `StreamWriter`（并发释放会让写线程抛出未捕获异常），留给进程回收；写线程整体兜底，任何异常都不会带崩进程。客户端不读管道导致的写阻塞只影响它自己的会话。旧会话卡在 `refresh`（最多 5 秒）或应答写（最多 3 秒）时，新客户端会连续收到 `busy`，最坏约 8–10 秒才释放名额；客户端应把 `busy` 当作可重试错误，退避不少于 10 秒。`set` 会占用管道读线程最多约 5 秒；watch 帧继续推送，但同一连接的 `status`/`cancel` 排在它后面。

写命令有十七个白名单 item：`profile`（`Performance`/`Balanced`/`BatterySaver`）、`benchmarkMode`（`true`/`false`）、`passiveCooling`（`true`/`false`，快照与 `desired` 都是「启用」语义）、`whisperMode`（`Off`/`Quieter`/`Quiet`/`Balanced`）、`whisperFps`（`60`/`45`/`30`）、`profileConfig`（`<档位>|<acCpu>|<acFan>|<dcCpu>|<dcFan>`，档位为 `Performance`/`Balanced`/`BatterySaver`，模式为 1–3）、`keyWinLock`（`true`/`false`，Windows 键锁定启用语义）、`keyFnLock`（`true`/`false`，Fn 锁定启用语义）、`displayMode`（`Standard`/`Gaming`/`Video`/`Reading`/`Custom`）、`batteryMode`（`AcMode`/`Custom`/`BestBattery`）、`batteryChargeLimit`（`50`–`100`，步长 10）、`keyboardLedsEnabled`（`true`/`false`，整灯开关）、`keyboardColor`（`RRGGBB`，可带 `#`，规范为大写六位十六进制）、`keyboardBrightnessAc` 与 `keyboardBrightnessDc`（`0`–`100`）、`keyboardIdleTimerAc` 与 `keyboardIdleTimerDc`（`0`–`86400` 秒；UI 只提供不超时/5 秒/30 秒/1 分钟/5 分钟/30 分钟六档）。白名单外返回 `unknown item`；枚举名精确匹配，布尔项接受 JSON bool 或 `"true"`/`"false"`，数值项接受字符串或 JSON 整数。

`profileConfig` 的 CPU 模式 1/2/3 对应性能/平衡/省电，风扇模式 1/2/3 对应性能/标准/噪声低；写入时 dGPU 模式跟随 CPU 模式。CPU 模式为 1 时风扇 3（噪声低）被拒绝。写入后回读整套 profile 表；若目标档位是当前活动档位，Core 再调用 `ApplyProfile` 让硬件立即生效。风扇模式没有独立写项：`fanPower` 只是目录 umbrella id，不在白名单内，风扇页与三级性能配置页都经 `profileConfig` 写入，因此风扇模式同样进启动回放与默认值文件。

`batteryMode` 的预设档位与充电上限的绑定发生在厂商服务 `SetBatteryMode` 内：`AcMode` 写 EC 100、`BestBattery` 写 EC 65、`Custom` 应用存档值。Core 只调用 `SetBatteryMode`，不额外写上限；写入确认只要求 `GetBatteryMode` 回读等于目标枚举名。`GetBatteryChargingLevel` 返回存档的自定义上限字段，不是 EC 生效阈值，经现有契约无法读回 EC 阈值；厂商服务启动时从注册表读取 Mode/ChargeLimit 并调用 `ApplyCurrentSetting()` 按 Mode 重放。`batteryChargeLimit` 只在当前模式为 `Custom` 时接受，否则返回 `battery mode is not custom`；非自定义档位不发送自定义上限。`whisperMode` 设置类型会把后端 FPS 重置为该档默认值，因此需要固定目标帧率时应在类型写入之后再写 `whisperFps`；`whisperFps` 只在 Whisper 已启用时接受。

基准模式互斥由 Core 写入口强制：基准开启时拒绝 `profile`、`passiveCooling`、`whisperMode`、`whisperFps` 与 `profileConfig`（返回 `benchmark mode is on`）；开启基准要求 Whisper 已关闭且被动散热已关闭（分别返回 `whisper mode is on` / `passive cooling is on`）。`benchmarkMode=false` 始终允许。被动散热的厂商参数是 `Disable`，取反只在 Core 内一处完成。

写执行在 worker 线程上：调用 one-way setter 后每 100 ms 读一次对应 getter，最多 2 秒；只有规范串相等才更新 `desired` 并确认写入。setter 或 getter 的异常保留类型名；读到过值但不相等返回 `readback mismatch`，从未读到值返回 `readback timeout`。调用方等待上限 5 秒，worker body 截止 4.5 秒，剩余不足 500 ms 时返回 `write abandoned` 且不调用 setter。调用方超时返回 `write timeout`；worker 之后仍可能落定并在 `lastWrite` 中留下结果，快照是最终事实。`keyWinLock` 与 `keyFnLock` 在同一 item 的两次 apply 之间强制 1 秒间隔（真机 WinKey 去抖约 800 ms），等待会越过 body 截止时同样返回 `write abandoned`；回读列表缺少对应键时返回 `KeyStateNotFoundException`。`displayMode` 的回读走 `GetCurrentDisplayMode` + `DisplayModeCallback`（要求 `Current=true`），回调最多等 2 秒；设备没有目标模式时写入口返回 `display mode not found`。

键盘灯与空闲定时器的写入走 `EnableKeyboardLeds`、`ApplyKeyboardLedProfile`、`SetKeyboardBrightness` 与 `SetIdleTimerValue`：开关没有 WCF getter，回读厂商服务持久化的 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power`（DWORD，缺失或不可读为未知，绝不默认成 `true`）；颜色先读当前 profile，只把 `Effect` 改为 `Monocolor`、`ColorLength=1`、`Color[0]` 设为目标色、清空 `KeyColor`、`Speed=0`、`Direction=None`，保留 `Brightness_AC`/`Brightness_DC` 后调用 `ApplyKeyboardLedProfile`，再用 `GetCurrentKeyboardLedProfile` 回读；亮度调用 `SetKeyboardBrightness(value, ac)` 并用 `GetKeyboardBrightness` 回读对应侧。颜色或亮度写入不会创建/打开键盘（真机验证关闭状态下写 profile 后 `Power` 仍为 0），开关只在明确请求时写入。厂商服务在 `R>230` 且 `B<20` 时把绿色乘 0.7 并写回 profile。Core 尊重该缩放：`keyboardColor` 的规范值保持用户请求（不对暖色做投影或逆缩放），`desired` 与状态文件保存请求色，`lastWrite.observed` 与快照 `keyboardColor` 是厂商实际值；回读接受 `observed == requested` 或 `observed == Project(requested)`，live 已满足时跳过 setter，避免重复写入把暖色继续变暗。空闲定时器调用 `SetIdleTimerValue(value, ac)` 并用 `GetIdleTimerValue()` 按侧回读，值单位是秒；`IdleTimerNotification` 同步两侧缓存。AC/DC 的判断源与 NSS 和厂商服务一致：`GetSystemPowerStatus` 的 `ACLineStatus==1` 为外接电源，其余（含未知）为电池；厂商服务在 `PowerStatusChange` 时自行按当前电源重应用对应侧亮度，Core 不因电源变化写硬件。

## 启动恢复

Core 启动时从状态文件加载回放集：默认 `%ProgramData%\NUCFix\desired.json`，`--state <path>` 覆盖。只保存通过 Core 回读确认的可回放项：三档 `profileConfig`（键 `profileConfig.<档位>`）、`profile`、`passiveCooling`、`whisperMode`、`whisperFps`、`keyWinLock`、`keyFnLock`、`displayMode`、`keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardIdleTimerAc` 与 `keyboardIdleTimerDc`。`benchmarkMode` 是瞬时状态；电池模式与存档上限由厂商服务按注册表重放，都不进入文件。

文件是版本 2 的 JSON：`{"version":2,"savedUtc":"...","items":[{"key":"profile","value":"Balanced"}]}`。保存先写同目录临时文件并刷盘，再原子替换。加载 v1 时保留其它项与冷色 `keyboardColor`；暖色 `keyboardColor` 在 P5.3 中是预补偿值，直接重放会再暗 30%，因此迁移时丢弃该项（硬件保留当前颜色，UI 显示 `—` 直到用户重新选择）。缺失文件按空状态处理；JSON 损坏、版本未知或任一条目非法（未知键、值不合法、`profileConfig` 键与档位不符）都丢弃整份状态并记录，不删除原文件。写入确认后同步保存；保存失败只记日志，不回滚已确认的硬件写入。

稳定窗口：连接成功、订阅完成且首轮刷新收到设备数据后开始计时，连接连续 30 秒无断连才回放；任何断连或重连重置计时。旧控制台 `NucSoftwareStudio` 在运行时暂不写入，等它退出。每个 Core 进程只执行一轮；回放开始前由控制台新确认的写会从本轮移除，并保存给下一次进程。

回放顺序固定为三档 `profileConfig`、`profile`、`passiveCooling`、`whisperMode`、`whisperFps`、`keyWinLock`、`keyFnLock`、`displayMode`、`keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`。`whisperFps` 在存档的 Whisper 模式为 `Off` 或缺失时标记跳过。键盘灯的颜色与两侧亮度只有在存档的 `keyboardLedsEnabled` 为 `true` 时才参与回放；存档为 `false` 或缺失时三项标记 `skipped` 且不触碰硬件，避免启动回放把用户关闭的灯重新点亮（原版 NSS 的缺陷）。两个空闲定时器不点亮键盘，不受开关门控，始终在亮度项之后按 live 差异回放。每项先读 live，相等即完成；否则走与 `set` 相同的守卫与回读确认。失败按 1 秒、3 秒退避最多尝试 3 次，仍失败则记录并继续其余项，整轮以 `partial` 结束；`not connected` 与断连不消耗尝试，等下一个稳定窗口继续剩余项。已完成项在重连后不重复。回放通过工作线程的单写者队列执行，与 UI 写入串行。

快照 `restore` 为 `{ state, error, savedUtc, startedUtc, finishedUtc, total, done, failed, pending, attempts, items }`；`state` 为 `none`/`waiting`/`replaying`/`complete`/`partial`，`items` 每项含 `key`、`value`、`state`（`pending`/`writing`/`done`/`skipped`/`failed`）与 `attempts`。UI 只显示，不触发回放。

snapshot 字段：`schema`、`timeUtc`、`lastReadUtc`、`connected`、`everConnected`、`servicePid`、`connectedSinceUtc`、`reconnectCount`、`lastError`、`featureCount`、`features`、`catalog`、`profile`、`profiles`、`benchmarkMode`、`benchmarkModeKnown`、`passiveCooling`、`passiveCoolingKnown`、`keyWinLock`、`keyWinLockKnown`、`keyFnLock`、`keyFnLockKnown`、`displayMode`、`displayModeKnown`、`displayModes`、`keyboardLedsEnabled`、`keyboardLedsEnabledKnown`、`keyboardColor`、`keyboardColorKnown`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardBrightnessKnown`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`、`keyboardIdleTimerKnown`、`keyboardEffect`、`keyboardEffectKnown`、`fanCurveDefaults`、`fanCurveDefaultsKnown`、`powerPluggedIn`、`powerKnown`、`batteryCharge`、`batteryMode`、`whisperMode`、`whisperFps`、`auroraEnabled`、`auroraEnabledKnown`、`notifications`、`desired`、`lastWrite`、`restore`、`metrics`。`timeUtc` 是快照构建时刻；`lastReadUtc` 是最后一次收到设备数据的时间（轮询读取或通知推送任一），从未收到为空串。`connected` 为 false 时 `connectedSinceUtc` 输出空串；`everConnected` 表示进程启动以来是否成功连接过后端，为 false 且 `lastError` 为空时表示首次连接尚未完成。

`profiles` 是三档性能配置的当前值，每项为 `{ index, ac: { cpuMode, dGpuMode, fanMode }, dc: { ... } }`；连接和 refresh 时从 `GetCurrentProfiles` 读取，`ProfileSetting` 通知按档位更新。`batteryCharge` 是 `GetBatteryChargingLevel` 返回的存档自定义上限，不是电池当前电量，也不是 EC 生效阈值；预设档位下该字段保持不变。`displayModes` 是 `GetSavedDisplayModes` 返回的已保存模式，每项为 `{ index, type, brightnessAc, brightnessDc, contrast, colorTemp, red, green, blue }`；`displayMode` 是最近一次 `Current=true` 的 `DisplayModeCallback` 或 refresh 回读得到的类型名，`displayModeKnown` 表示它是否曾成功取得。`keyboardLedsEnabled` 是厂商注册表 `Power` 的整灯开关，`keyboardLedsEnabledKnown` 表示是否读到；`keyboardColor` 是从当前 profile 的 `Color[0]` 得到的大写 `RRGGBB`（profile 没有颜色时为空），`keyboardEffect` 是当前效果名；`keyboardBrightnessAc`/`keyboardBrightnessDc` 是 profile 的两侧亮度（0–100），`keyboardBrightnessKnown` 表示是否读到；`keyboardIdleTimerAc`/`keyboardIdleTimerDc` 是 `GetIdleTimerValue()` 的两侧秒数，`keyboardIdleTimerKnown` 表示是否读到。`powerPluggedIn` 为 `GetSystemPowerStatus` 的 `ACLineStatus==1`，`powerKnown` 表示该值不是 255；两者在每次构建快照时重新读取，不推进 `lastReadUtc`。

`fanCurveDefaults` 是厂商默认风扇曲线，固定 12 个表（3 档模式 × `Cpu`/`Gpu` × AC/DC），每项为 `{ mode, type, ac, up, down, duty }`，三个数组各 16 点，取自 `FanTable` 的 `UpT`/`DownT`/`Duty`。`up`/`down` 是温度阈值，`255` 表示该点无阈值（厂商把不满 16 行的表尾部填 255）；`duty` 是 EC 原始占空值，真机观察到 0–200，不是百分比，消费方不得按 % 显示或换算。曲线经 `RestoreFanCurve` 读取：该操作在 1.0.3.11 是纯读，只组装 `Default_Curve_Table` 的 performance/standard/quiet 三张表，不调用 PerfMode/ACPICtrl/EC。Core 每个进程只尝试一次（首次 `Refresh` 时惰性取 12 表），成功后缓存并随每个快照全量输出；任何异常只让 `fanCurveDefaultsKnown` 保持 false 并记日志，不影响同一次 refresh 的其它读取项，也不判定连接失败。`GetFanCurve` 与 `SetFanTable` 在厂商实现里解引用从未赋值的 AC/DC 曲线表，必然故障，不是可用的读写入口；`UpdateFanCurveNotification` 厂商从不触发，Core 不消费。

`benchmarkModeKnown`、`passiveCoolingKnown`、`keyWinLockKnown`、`keyFnLockKnown`、`displayModeKnown`、`auroraEnabledKnown`、`keyboardLedsEnabledKnown`、`keyboardColorKnown`、`keyboardBrightnessKnown`、`keyboardIdleTimerKnown`、`keyboardEffectKnown`、`fanCurveDefaultsKnown` 分别表示对应字段是否曾成功取得，初始均为 false。`benchmarkModeKnown` 可由轮询读取或 `BenchmarkMode` 通知确认，`auroraEnabledKnown` 可由轮询读取或 `ProjectAuroraStateNotification` 通知确认；`passiveCoolingKnown` 仅由 `SetState` 轮询确认，`PassiveCoolingMode` 推送尚未消费。两个键锁的 known 可由 `refresh` 的键列表读取、写入回读或 `KeyStateNotification` 确认；`displayModeKnown` 由 `refresh` 的 `GetCurrentDisplayMode` 回调或 `DisplayModeCallback` 确认。键盘开关的 known 可由 `refresh`/写入回读读注册表或 `EnableKeyboardLedsNotification` 确认；颜色/亮度/效果的 known 由 `refresh` 的 profile 读取、写入回读或 `CurrentKeyboardLedProfileNotification`/`KeyboardBrightnessNotification` 确认；空闲定时器的 known 由 `refresh`、写入回读或 `IdleTimerNotification` 确认；默认曲线的 known 只由那一次 `RestoreFanCurve` 读取确认，没有通知来源。确认后，后续读取失败或断连不会清除标志，对应字段保留上次有效值。`ApplySysMon` 只推进 `lastReadUtc` 和指标，不确认这些字段。

十二个 known 键是必需的有效性契约：消费方遇到缺键必须按 unknown 处理，不得回退到 false 或全局 `lastReadUtc`；新 UI + 旧 Core 因缺少这些键而显示 `—` 是预期降级。

`catalog` 是随快照下发的静态能力目录，不读硬件：`groups` 为 `performance`、`fan`、`lighting`、`shortcuts`、`display`、`battery` 六组，每组 `items` 条目含 `id`、`feature`（`FeatureType` 名，空串表示无特性门）与 `takenOver`。当前 24 项、13 项已接管（`profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`、`whisperFps`、`profileConfig`、`fanPower`、`keyboardLed`、`keyWinLock`、`keyFnLock`、`displayMode`、`batteryMode`、`batteryChargeLimit`），其余为 P5 规划项；`fanPower` 由 `FanPowerMode` 门控，是 umbrella id 而非写项，表示三档 AC/DC 风扇模式（经 `profileConfig` 写入）、实时转速与厂商默认曲线只读展示已接管，曲线编辑与逐点占空写入仍未接管；`keyboardLed` 由 `KeyboardLedIndividualKeyControl` 门控，表示整灯开关/单区单色/亮度已接管，灯条、机箱灯与逐键控制仍未接管；显示组保留 `displaySettings` 为未接管，表示亮度/对比度/自定义颜色与模式编辑尚未接管。UI 用快照 `features` 判断设备支持并把目录映射到六格；Core 不用目录拒绝写入，白名单 `set` 与互斥守卫仍是唯一写入口。

`desired` 是当前进程内通过 `set` 回读确认过的项，值为规范串；`passiveCooling` 使用启用语义。`profileConfig` 按档位覆盖，最后确认的一档保留；`whisperFps` 与 `batteryChargeLimit` 即使随后切到 `Off` 或预设档位也会保留最后确认值，消费方必须按当前 Whisper/电池模式判断是否适用。两个键锁、`displayMode` 与六个键盘灯/空闲项按最近一次确认值保留；开关为 `false` 时颜色/亮度仍可单独确认保存，但启动回放会跳过它们，两个空闲项不受开关门控。`keyboardColor` 的 `desired` 是用户请求色，快照 `keyboardColor`/`lastWrite.observed` 才是厂商实际值；消费方不得把实际色当作请求色回写。跨进程的期望状态是「启动恢复」的版本化文件与快照 `restore`；`desired` 不因重启自动恢复。`lastWrite` 是最近一次通过 item/value 校验的写尝试终态，字段 `item`、`requested`、`observed`、`confirmed`、`error`、`atUtc`，失败也会更新；未写过时 `item` 与 `atUtc` 为空串、`confirmed` 为 false。外部改动或服务重启会让 live 值与 `desired` 不同，Core 不视为错误。

`metrics` 以 `SysMonType` 名为键（`Cpu`、`Memory`、`dGpu`、`Fan`、`Battery` 等），值为对象：`fields` 是原始 `SystemMonitorData.Data` 键值对，`updatedUtc` 是采集时间，`ageMs` 是快照生成时的年龄。数值不做单位换算，单位保留在值里（如 `1137`、`44`、`1290 Mhz`）。`Fan` 的字段名是 `CpuFanSpeed`/`GpuFanSpeed`（RPM）与 `CpuFanDuty`/`GpuFanDuty`（百分比），由厂商 `SystemMonitorData.Data` 决定；风扇页的转速读前两个键。

管道 ACL：创建者与 `LocalSystem` 完全控制，`BuiltinUsers` 读写。WCF 端点本身没有认证，任何本地进程都能直接连服务，因此 ACL 不构成机密边界；按安装用户收紧仍延后。

## 契约层

`src/NUCFix.Contracts` 是厂商契约的克隆，不引用 `UniwillService.exe`。要点：

- DTO 与枚举放在 `IntelSDK`、接口放在 `WCFService`，与厂商 CLR 命名空间一致。
- 这些类型没有序列化特性，`DataContractSerializer` 用 CLR 命名空间生成线上命名空间；换命名空间即破约。
- 数据形状已用 `tools/repro/ContractDump.exe` 对拍：同一组实例在厂商类型与克隆类型上序列化结果完全一致。
- `OperationContract` 的 `IsOneWay` 必须与线上一致，否则回调消息无回复、客户端会挂起。

## 构建与验证

```
build.cmd                                   生成 Contracts、Core、Patcher、CoreCli
src\NUCFix.Core\bin\NUCFix.Core.exe --selftest
src\NUCFix.Core\bin\NUCFix.Core.exe --console
tools\core-cli\bin\CoreCli.exe status
tools\core-cli\bin\CoreCli.exe watch NUCFix.Core.v1 10
tools\core-cli\bin\CoreCli.exe watchcancel 同一连接上 watch → cancel → status
tools\core-cli\bin\CoreCli.exe stall NUCFix.Core.v1 25   订阅后不读管道，验证卡死写不占名额
tools\core-cli\bin\CoreCli.exe busy        验证第二客户端被拒绝
tools\core-cli\bin\CoreCli.exe set profile Balanced NUCFix.Core.v1   写入并回读确认，退出 0 表示 confirmed
tools\core-cli\bin\CoreCli.exe set profileConfig "Balanced|2|2|2|2" NUCFix.Core.v1   写入三档配置中的一档并回读
tools\core-cli\bin\CoreCli.exe set batteryMode Custom NUCFix.Core.v1
tools\core-cli\bin\CoreCli.exe set batteryChargeLimit 80 NUCFix.Core.v1   仅 Custom 档位接受
tools\core-cli\bin\CoreCli.exe set keyWinLock true NUCFix.Core.v1   写入键锁并回读确认；同键连续写至少间隔 1 秒
tools\core-cli\bin\CoreCli.exe set keyFnLock false NUCFix.Core.v1
tools\core-cli\bin\CoreCli.exe set displayMode Standard NUCFix.Core.v1   写入已保存显示模式并等待 Current=true 回调
tools\core-cli\bin\CoreCli.exe set keyboardLedsEnabled false NUCFix.Core.v1   整灯开关，回读厂商注册表 Power
tools\core-cli\bin\CoreCli.exe set keyboardColor "#00FF00" NUCFix.Core.v1     单区单色，保留当前两侧亮度
tools\core-cli\bin\CoreCli.exe set keyboardBrightnessAc 40 NUCFix.Core.v1    外接电源侧亮度
tools\core-cli\bin\CoreCli.exe set keyboardBrightnessDc 60 NUCFix.Core.v1    电池侧亮度
tools\core-cli\bin\CoreCli.exe set keyboardIdleTimerAc 300 NUCFix.Core.v1    外接电源空闲熄灭（5 分钟）
tools\core-cli\bin\CoreCli.exe set keyboardIdleTimerDc 60 NUCFix.Core.v1     电池空闲熄灭（1 分钟）
tools\p2\launch.ps1                        提权全流程：装补丁 → Core 验收 → 还原
```

`build.cmd` 的每段编译与副本写入失败都会非零退出。

`p2.ps1` 验收项：进程内自检（含 Engine 层）、缓存与指标可读、`everConnected` 在连接后为真、无 UI 时通知持续、第二客户端被拒、`refresh` 快速返回、CLI 秒数非法时落默认、`watch` 有界结束、同连接 `cancel` 后仍可请求、强杀 watch 客户端后 Core 存活、卡死客户端会话被服务端关闭且不占名额、同管道第二个 Core 退出 4、管道名被占或实例占满时退出 5、`--pipe log` 可启动并回答 `status`、清停服务后 Core 自行拉起、强杀 `UniwillService` 后重连并恢复订阅、不可达端点只报错且 `everConnected` 保持为假、SCM 服务模式可注册并在 10 秒内停止、结束窗口内无涉及 `NUCFix` 的 `.NET Runtime` 事件、还原原文件且无新增 `UniwillService` 的 1026 事件。

## 当前边界

- 写：提供十七项白名单写命令（`profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`、`whisperFps`、`profileConfig`、`keyWinLock`、`keyFnLock`、`displayMode`、`batteryMode`、`batteryChargeLimit`、`keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`），经同一工作线程执行并回读确认；基准模式互斥、自定义充电上限规则、键锁 1 秒同键间隔、显示模式回调回读、键盘灯注册表/Profile 回读与空闲定时器元组回读在 Core 写入口强制；UI 只发带 `id` 的 `set` 意图，不直接接触硬件。
- 期望状态：确认写同步保存到版本化状态文件（版本 2，加载 v1 时迁移并丢弃旧暖色）；Core 在连接稳定 30 秒后按固定顺序回放，电池与基准不进入回放；键锁、显示模式、键盘灯与空闲定时器在 `whisperFps`/`displayMode` 之后回放，键盘灯在存档开关非 `true` 时跳过颜色与亮度，空闲定时器始终回放。启动回放期间检测旧控制台 `NucSoftwareStudio`。
- P4 安装器在安装前检测旧控制台，备份并删除 `NssStartupGuard` 的 HKCU Run 值，同时检测 NSS 包声明的 `NucSoftwareStudioStartupTask`，启用时写为禁用并恢复原 State；卸载恢复两条链。不接管 NSS 的 `tray` 拉起，也不改 WindowsApps 包内文件。
- 服务模式由 `NUCFix.Installer` 注册为 `NUCFixCore`（LocalSystem、自动启动、ImagePath 带引号），卸载时注销；测试脚本仍可用 `sc.exe` 建临时实例。
