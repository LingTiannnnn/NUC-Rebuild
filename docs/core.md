# NUCFix.Core

Core 是 `UniwillService` 与前端之间的常驻适配层：维持唯一一条 WCF duplex 连接，把监控回调整理成缓存并通过命名管道对外提供；所有对服务的调用都经过一个工作线程。

## 进程与线程

| 组件 | 职责 |
|---|---|
| `Engine` | 连接状态机、重连退避、服务拉起、工作线程 |
| `UniwillClient` | WCF duplex 客户端与全部 19 个回调实现 |
| `WorkQueue` | 单消费者队列，同 key 请求合并（后来者胜；已取走的请求另起一项） |
| `StateCache` | 线程安全快照：连接、配置、指标与时间戳 |
| `PipeServer` | 命名管道监听，单客户端准入 |
| `CoreService` | SCM 宿主，服务名 `NUCFixCore` |

线程：工作线程独占所有 WCF 调用；WCF 回调在 IO/线程池线程上只写缓存；管道连接由读取线程处理请求，`watch` 在单独的写线程上推快照。硬件写命令（P3 起）也走同一个工作线程，因此不存在并发写。

## 启动方式

```
NUCFix.Core.exe --console            控制台模式，Ctrl+C 停止（第二次 Ctrl+C 立即退出）
NUCFix.Core.exe                      服务模式，由 SCM 启动
  --pipe <name>                      覆盖管道名（默认 NUCFix.Core.v1）
  --address <ws-url>                 覆盖端点（默认 ws://127.0.0.1:58594/UniwillService）
  --no-service-start                 禁止 Core 拉起 UniwillService
  --selftest                         进程内自检（队列合并、停机清理、快照形状），不接触硬件
```

环境变量同名覆盖：`NUCFIX_PIPE`、`NUCFIX_ADDRESS`、`NUCFIX_AUTOSTART_SERVICE=0`。日志写到 `%ProgramData%\NUCFix\logs\core.log`，超过 4 MB 轮转到 `core.log.1`，控制台模式同时输出到 stdout。

启动拒绝的退出码：`3` 端点不是回环地址，`4` 同一管道名已有 Core 实例，`5` 管道名不可用（被其它进程占用，或所有实例已满、无法建立监听）。同一管道名由 `Global\NUCFix.Core.instance.<pipe>` 互斥体约束；无法创建全局对象时退化为会话内互斥，此时由管道占用探测兜底。启动前会以客户端身份探测管道名，连上才算被占用；随后同步创建首个监听实例，创建失败直接退出 5，不会先写 `core started`。探测被拒绝访问只记警告并照常启动——互斥体才是实例判据，拒绝访问可能来自无关进程或其它会话。accept 循环的连续错误首条必记，之后每 10 秒最多一条；接受成功后重新计数。

## 连接语义

- 端点只接受回环主机（`ws`/`http` + `Uri.IsLoopback`），其它地址直接拒绝启动：绑定是 `Security=None`，写命令接入后不能把控制流量放出本机。
- 连接成功后立即 `SysMonitorSubscribe` 全部 11 种 `SysMonType`，再读取一次特性、性能状态、电池、Whisper、Aurora 建立缓存。
- 通道 faulted 或关闭后，旧客户端整体丢弃，按 1s → 2s → 4s → 8s → 10s 退避重连。
- 连续失败 ≥2 次时尝试 `ServiceController.Start()`；启动后轮询 Running（500 ms 间隔，最多 15 秒），成功即重置退避。健康连接会把启动节流清零，下一次中断可立即拉起服务。
- 重连成功后重新订阅；缓存保留旧值并带 `updatedUtc`/`ageMs`，`reconnectCount` 递增，`lastError` 记录异常类型名。
- 读取分项进行：任一项失败仍视为可用连接，但 `lastError` 保留 `refresh partial: ...`；五项全失败或通道失效才算连接失败并重连。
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
| `watch` | `intervalMs`（200–10000，默认 1000）、`seconds`（0 为直到 `cancel` 或断开） | 先 `{"ok":true,"event":"start"}`，随后每周期一行 `{"event":"snapshot","snapshot":{...}}` |
| `cancel` | — | 停止当前快照流：`{"ok":true,"event":"stopped","reason":"cancel","watching":<bool>}` |

`watch` 在独立写线程上推快照，读取线程继续处理请求，因此同一连接可以在订阅期间发 `cancel`、`status`。`seconds` 到期时服务端发送 `{"event":"stopped","reason":"elapsed"}` 后停止推送，连接保持可用，由客户端决定何时关闭；关闭连接即释放唯一客户端名额。

写策略：快照帧最多等 200 ms 取写锁，取不到就丢帧（监控数据可丢弃）；请求应答等 3 秒，仍取不到或写失败才结束会话，日志带写入在途毫秒数（在途为 0 时说明写锁刚被释放）。`watch` 线程卡在写里超过 1.5 秒时，`cancel` 与新的 `watch` 直接结束会话，不会出现两个写者互相等锁；会话结束时唯一客户端名额立刻释放，不需要等卡住的写返回。写仍在途时不释放 `StreamWriter`（并发释放会让写线程抛出未捕获异常），留给进程回收；写线程整体兜底，任何异常都不会带崩进程。客户端不读管道导致的写阻塞只影响它自己的会话。旧会话卡在 `refresh`（最多 5 秒）或应答写（最多 3 秒）时，新客户端会连续收到 `busy`，最坏约 8–10 秒才释放名额；客户端应把 `busy` 当作可重试错误，退避不少于 10 秒。

snapshot 字段：`schema`、`timeUtc`、`lastReadUtc`、`connected`、`everConnected`、`servicePid`、`connectedSinceUtc`、`reconnectCount`、`lastError`、`featureCount`、`features`、`profile`、`benchmarkMode`、`benchmarkModeKnown`、`passiveCooling`、`passiveCoolingKnown`、`batteryCharge`、`batteryMode`、`whisperMode`、`whisperFps`、`auroraEnabled`、`auroraEnabledKnown`、`notifications`、`metrics`。`timeUtc` 是快照构建时刻；`lastReadUtc` 是最后一次收到设备数据的时间（轮询读取或通知推送任一），从未收到为空串。`connected` 为 false 时 `connectedSinceUtc` 输出空串；`everConnected` 表示进程启动以来是否成功连接过后端，为 false 且 `lastError` 为空时表示首次连接尚未完成。

`benchmarkModeKnown`、`passiveCoolingKnown`、`auroraEnabledKnown` 分别表示对应布尔字段是否曾成功取得，初始均为 false。`benchmarkModeKnown` 可由轮询读取或 `BenchmarkMode` 通知确认，`auroraEnabledKnown` 可由轮询读取或 `ProjectAuroraStateNotification` 通知确认；`passiveCoolingKnown` 仅由 `SetState` 轮询确认，`PassiveCoolingMode` 推送尚未消费。确认后，后续读取失败或断连不会清除标志，对应布尔字段保留上次有效值。`ApplySysMon` 只推进 `lastReadUtc` 和指标，不确认这三个字段。

三个 known 键是必需的有效性契约：消费方遇到缺键必须按 unknown 处理，不得回退到 false 或全局 `lastReadUtc`；新 UI + 旧 Core 因缺少这些键而显示 `—` 是预期降级。

`metrics` 以 `SysMonType` 名为键（`Cpu`、`Memory`、`dGpu`、`Fan`、`Battery` 等），值为对象：`fields` 是原始 `SystemMonitorData.Data` 键值对，`updatedUtc` 是采集时间，`ageMs` 是快照生成时的年龄。数值不做单位换算，单位保留在值里（如 `1137`、`44`、`1290 Mhz`）。

管道 ACL：创建者与 `LocalSystem` 完全控制，`BuiltinUsers` 读写。WCF 端点本身没有认证，任何本地进程都能直接连服务，因此 ACL 不构成机密边界；收紧到安装用户由 P4 安装器完成。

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
tools\p2\launch.ps1                        提权全流程：装补丁 → Core 验收 → 还原
```

`build.cmd` 的每段编译与副本写入失败都会非零退出。

`p2.ps1` 验收项：进程内自检（含 Engine 层）、缓存与指标可读、`everConnected` 在连接后为真、无 UI 时通知持续、第二客户端被拒、`refresh` 快速返回、CLI 秒数非法时落默认、`watch` 有界结束、同连接 `cancel` 后仍可请求、强杀 watch 客户端后 Core 存活、卡死客户端会话被服务端关闭且不占名额、同管道第二个 Core 退出 4、管道名被占或实例占满时退出 5、`--pipe log` 可启动并回答 `status`、清停服务后 Core 自行拉起、强杀 `UniwillService` 后重连并恢复订阅、不可达端点只报错且 `everConnected` 保持为假、SCM 服务模式可注册并在 10 秒内停止、结束窗口内无涉及 `NUCFix` 的 `.NET Runtime` 事件、还原原文件且无新增 `UniwillService` 的 1026 事件。

## 当前边界

- 只读：不提供设置类命令，没有硬件写入路径。
- 只管理 `UniwillService`：不检测旧控制台（NSS）是否同时连接；P4 由安装器禁用其自启并做冲突检测。
- 不接管 NSS 的 `tray` 拉起；这段仍由 `NssStartupGuard` 负责，P3/P4 再迁移。
- 服务模式的注册与卸载目前由测试脚本用 `sc.exe` 完成，正式安装器在 P4。
