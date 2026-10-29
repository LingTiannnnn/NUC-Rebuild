# NUC Rebuild 实施计划

## 目标

替换已停止维护的 Uniwill 驱动服务与 NucSoftwareStudio 控制台，交付一套可安装、可回滚、前端不卡顿的方案。

实现路径不是重写驱动，而是：

```
新控制台 UI (WPF)
    ↓ 命名管道 IPC
NUCFix.Core (Windows Service)
    ↓ WCF duplex client（单连接、单写者）
经过窄范围修补的 UniwillService
    ↓ 原生 DLL / ACPI / 性能驱动
设备
```

范围外的内容：重写 UniwillService、替换 Intel NUC Performance Driver / Watchdog Timer Driver、修改 WindowsApps 包内文件。

## 技术选型

| 层 | 选型 | 理由 |
|---|---|---|
| 运行时 | .NET Framework 4.8 | Windows 10 19045 自带；Core 需要作为 WCF 客户端 |
| UI | WPF | 原生、无额外运行时 |
| 后台 | Windows Service (SCM 注册) | 开机自启、生命周期可控 |
| IPC | 命名管道 | 同机、低开销、无网络暴露 |
| 反编译修补 | dnlib / Mono.Cecil + ILSpy | IL 级定点注入，可校验 |
| 安装器 | 独立 C# 控制台 + 状态机 | 事务化，任一步失败自动回滚 |
| 辅助脚本 | PowerShell 7，只做查询与导出 | 不承载安装逻辑 |

不引入 Electron、Python 或任何需要长期维护的脚本运行时。不使用批处理做文件覆盖。

## 目录结构

```
src/NUCFix.Patcher      控制台：snapshot / verify / patch / rewrite / restore
src/NUCFix.Core         Windows 服务：单连接、队列、状态缓存、崩溃收敛
src/NUCFix.Ui           WPF 前端，只发意图，不写硬件
src/NUCFix.Contracts    WCF 客户端契约克隆（IntelSDK DTO、WCFService 接口）
src/NUCFix.Installer    事务化安装 / 卸载状态机
patches/                声明式补丁规格
baseline/               快照产物：manifest、文件副本、注册表导出、驱动包导出
staging/                补丁工作区：产物与探针，可随时重建
tools/inspect           元数据、IL 与契约形状阅读器（Cecil）
tools/repro             崩溃探针、契约对拍、订阅压测客户端
tools/core-cli          管道命令行客户端
tools/p2                Core 提权验收脚本
tools/p3                UI 提权验收脚本
docs/                   取证报告、Core 与 UI 接口文档
tests/                  单元测试与还原一致性测试
build.cmd               csc 构建入口
```

## 阶段与验收门

任何阶段未通过验收门，不进入下一阶段。

| 阶段 | 目标 | 产出 | 验收门 |
|---|---|---|---|
| P0 取证 | 冻结事实，禁止靠猜测设计 | 驱动包导出、反编译报告、崩溃复现脚本、`docs/recon.md` | 能稳定复现崩溃并定位到具体回调边界；路径、哈希、服务配置、启动项全部写入 manifest |
| P1 补丁闭环 | 只修异常逃逸边界 | `NUCFix.Patcher` + `patches/` 补丁规格 | 修补后持续运行无崩溃、无静默丢命令；`restore` 后与原文件逐字节一致 |
| P2 Core | 稳定适配层 | 服务 + 管道 + 命令行测试客户端 | 全程单客户端连接；强杀 UniwillService 后 Core 收敛恢复；UI 不在时硬件策略不丢失 |
| P2.1 Core 加固 | 冻结 P3 依赖的 IPC 与队列语义 | 修好的 Core、`--selftest`、扩充后的 p2 验收 | `--selftest` 全绿；`watch` 可 `cancel` 且同连接继续请求；同管道第二个 Core 被拒；清停服务后 Core 自行拉起；p2 全 PASS |
| P2.2 Core 抗阻塞 | 写路径与停机有确定上界 | 有界写、停机预算、探测语义、`stale`、日志字节计数 | 不读管道的客户端不占死名额；新客户端 5 秒内可用；`sc stop` 5 秒内返回；`--selftest` 覆盖 Engine 层；p2 全 PASS |
| P2.3 Core 占名收尾 | 占名失败有确定结论，写路径区分忙与卡死 | 监听预检、互斥体命名隔离、应答等待、构建复制校验 | 实例占满时 5 秒内退出 5；`--pipe log` 可启动；卡死会话被关闭并释放名额；构建复制失败返回非零；`--selftest` 与 p2 全 PASS |
| P2.4 Core 收尾 | 最小修复文档与观测缺口，冻结 P3 首屏语义 | CLI 参数容错、accept 日志复位、`everConnected`、busy 预算、Core 崩溃断言 | 文档中的 `stall` 用法可用；`everConnected` 正确；验收窗口内无涉及 `NUCFix` 的 `.NET Runtime` 事件；`--selftest` 与 p2 全 PASS |
| P3.1 监控面板 | 二级页与 IPC 客户端 | 监控面板、首屏状态、busy 重试、状态转储 | UI 不引用 Contracts/WCF；实时数据可见；busy 可重试；强杀 UI 不影响 Core；优雅关闭由 P3.1.1 验收；`--selftest` 与 p3 全 PASS |
| P3.1.1 UI 契约收口 | 把 UI、文档与验收门对齐，修窄竞态 | `stale` 消费、`metrics` 形状断言、优雅关闭门、busy 兜底、请求错误隔离、未知值归一 | UI 自检与 p3 全 PASS；关闭窗口路径实测；实时 `firstMetricValue` 非空；无新增事件 |
| P3.1.2 新鲜度与错误闭环 | 统一设备读取时间与刷新错误，修 Core 遗留 | Core `lastReadUtc`、refresh 结果对象、异常类型保留；UI 上次读取、错误明细、写入释放、显示名；`--refresh-once` | 后端不可达时上次读取不前进；stale 提示持续；Core/UI 自检与 p3 全 PASS |
| P3.1.3 提示语义收口 | 修正读取口径、提示优先级与未读到时的显示 | stale 文案分叉、错误优先级/过期、`errorSource`、布尔格 gate、假管道 stale、去别名 | 探针主行给设备错误且 stale 锁存；UI 自检与 p3 全 PASS |
| P3.2 性能控制 | 一级页经 Core 单写者队列 | 性能控制面板、控制命令、确认与回读、持久化的期望状态 | 写命令只从 Core 发出；UI 只发意图；每项真机回读一致 |
| P3.3 启动恢复 | 开机后不依赖 UI 恢复已确认状态 | Core 的期望状态、稳定窗口检测、启动回放 | 无 UI 时服务稳定 30 秒后按上次确认状态回放；回读一致；失败不覆盖最后有效状态 |
| P4 安装 / 卸载 | 事务化 | 状态机安装器 | 每个阶段注入故障都能自动还原；卸载后哈希、服务配置、启动项全部回到基线 |
| P5 功能替换 | 逐功能接管 | 风扇曲线、LED、电源策略等模块 | 每项真机验证通过才上线；未完成功能在 UI 中显式标注不可用 |

P1 的补丁范围限定在单个客户端通知边界：捕获 `CommunicationException`、`WebSocketException`，移除失效会话。不把定时器或主循环包进宽泛的 `catch (Exception)`——那样只是不再崩溃，命令会静默丢失。

## P2.1 Core 边界

P3 直接消费 Core 的管道与队列语义，这些不变量先固定下来，实现细节见 `docs/core.md`。

启动拒绝的退出码：`3` 端点不是回环地址、`4` 同一管道名已有实例、`5` 管道名被其它进程占用或所有实例已满。

- **单实例。** 管道名派生 `Global\NUCFix.Core.instance.<pipe>` 互斥体；启动前再以客户端身份探测管道名，能连上即拒绝；探测放行后同步预建首个监听实例，建不出来直接退出 5。显式 `--pipe` 指定其它名字时互不影响。
- **会话化管道。** 读取线程处理请求，`watch` 在独立写线程推快照，写操作串行化；`cancel` 可在订阅期间停止快照流；有界流到期只发 `stopped`，连接保持可用，客户端断开即释放唯一名额。服务端句柄必须是 `PipeOptions.Asynchronous`：同步句柄的 I/O 在文件对象上串行，读阻塞会让写发不出去。
- **队列合并。** 同 key 的未执行请求替换 Body（后来者胜）；已取走的请求另起一项，不覆盖在途结果；队列关闭后拒绝新请求并清空未执行项。
- **刷新语义。** 未连接时直接返回缓存（不阻塞、不诱发超时），已连接时在工作线程真正重读；分项读取部分失败仍保持连接，但把 `refresh partial: ...` 写进 `lastError`；全部失败或通道失效才判连接失败。断连时 `connectedSinceUtc` 输出空串。
- **停机顺序。** 断管道 → 停 worker（服务拉起改为 500 ms 轮询，不再阻塞 15 秒）→ 断开通道并发送 `StopMonitoring` → 关队列；首次 Ctrl+C 优雅停止，第二次立即退出。
- **地址限制。** 只接受 `ws`/`http` 且回环主机。
- **日志与构建。** 日志 4 MB 轮转到 `core.log.1`；`build.cmd` 每段编译失败即返回非零。

### 验收门

`build.cmd` 返回 0；`NUCFix.Core.exe --selftest` 全绿；`tools/p2/p2.ps1` 覆盖下列场景且全 PASS：

- `--selftest`：队列合并与在途替换、`Close` 清理、断连时间戳、快照 JSON 往返。
- `CoreCli watch` 持续 6 秒后退出，随后 `status` 可用（名额释放）。
- `CoreCli watchcancel`：同一连接上 `watch` → `cancel` → `status` 全部应答。
- `watch` 中途强杀 CLI，Core 存活。
- 同管道名启动第二个 Core，退出码 4，原实例不受影响。
- 另一进程先占住管道名时 Core 退出码 5。
- 清停（非崩溃）`UniwillService` 后 Core 自行拉起并重连，日志出现 `requested UniwillService start`。
- 强杀前现取服务 PID；崩溃事件按 ID 1026 且消息含 `UniwillService` 统计。

结束时 `NUCFix.Patcher verify` 回到基线，`UniwillService` 处于运行状态，无新增 1026 事件。

## P2.2 Core 抗阻塞

写路径和停机都要有确定上界，不能把「客户端活着但不读」变成 Core 的死锁。

- **有界写。** `Session` 的写操作分档等待：快照帧 `TryEnter(_writeGate, 200)`，拿不到就丢帧并继续；请求应答等 3 秒，仍拿不到锁或写失败才结束会话。`Close()` 不再取写锁（只置 `_closed`），因此读线程退出时不会因为写线程卡死而走不到 `_activeClient = 0`。
- **卡死写线程的处理。** `StopWatch()` 返回是否在 1.5 秒内停住；`StartWatch` 与 `cancel` 遇到超时直接结束会话，而不是照常起新线程让两帧抢同一把锁。
- **探测语义。** `PipeNameInUse` 只有「连上」才算占用；`UnauthorizedAccessException` 记警告后照常启动——否则一个无关用户进程占住同名管道就能让服务版 Core 永久起不来。单实例仍由互斥体保证。
- **停机预算。** worker 的 `Join` 从 20 秒降到 5 秒：`TryStartService` 已是 500 ms 轮询并检查停止标志，WCF 调用在途时由 `TryConnect` 各阶段的 `_running` 检查尽快放弃。`OnStop` 总耗时目标 < 10 秒，远离 SCM 的 30 秒。
- **refresh 协议。** 未连接时不再入队，直接在管道线程返回缓存；应答增加顶层 `stale` 字段，UI 的「重新读取」可以区分「真的读了」与「给的是旧值」。
- **日志。** 按 UTF-8 字节数计大小；多进程写入用 `Global\NUCFix.Core.log` 互斥体串行化，避免计数失真与轮转互相踩。
- **构建。** `build.cmd` 末尾的 `ERR` 变量已是死代码（每段都自带 `exit /b 1`），删除。

### 验收门

`build.cmd` 返回 0；`--selftest` 全绿且新增 Engine 层用例；`tools/p2/p2.ps1` 在 P2.1 基础上补：

- `CoreCli stall`：连接后订阅 200 ms 流但完全不读，持续到服务端 64 KB 缓冲写满；该客户端退出后 5 秒内新客户端能拿到 `status`，Core 进程不变。
- `--selftest` 中的 Engine 用例：同管道第二个 Engine 退出码 4；无后端时 `refresh` 2 秒内返回且 `connected:false`；`Stop` 在 10 秒断言内返回。
- `sc stop NUCFixCore`（服务模式）在 10 秒内完成，`UniwillService` 无新增 1026 事件。

## P2.3 Core 占名与收尾

启动期占名失败必须是一次可诊断的拒绝，不能先报启动成功再无限刷 accept 错误；P3 的 UI 会同时消费 `watch` 与零星请求，应答等待从此与快照丢帧分开。

- **监听预检。** `PipeServer.Start` 同步创建第一个监听实例并交给 accept 循环；创建失败（名字被其它进程的实例占满、ACL 拒绝、句柄耗尽）返回错误，`Engine.Start` 记一条具体原因并退出 5，不再写 `core started`。accept 循环保留 500 ms 重试，但同一错误按 10 秒节流，避免日志被无限灌满。
- **互斥体命名。** 实例锁改为 `Global\NUCFix.Core.instance.<pipe>`，会话内回退同名 `Local\` 前缀；与日志互斥体 `Global\NUCFix.Core.log` 不再重叠，`--pipe log` 不会自撞退出 4。
- **应答等待。** 写锁等待分两档：快照帧 200 ms，拿不到就丢；请求应答 3 秒，仍拿不到或写失败才结束会话。写入开始时记录时刻，应答失败时日志带上在途毫秒数；写线程是否卡死仍由 `StopWatch` 的 1.5 秒 join 判定。
- **自检阈值。** `Stop` 断言为 10 秒，与 worker join 的 5 秒预算脱钩。最坏停机为 pipe 停止 0.3 秒 + join 5 秒 + `StopMonitoring` 受 `SendTimeout` 10 秒 + 通道关闭 2 秒，约 17 秒，仍低于 SCM 的 30 秒。
- **构建复制。** `build.cmd` 对 `Contracts.dll` 与 `Mono.Cecil.dll` 的副本写入检查 `errorlevel`；目标被占用或权限不足时构建非零退出，不再留到运行期 `FileNotFoundException`。
- **验收断言。** `p2.ps1` 的 stall 步骤改为硬断言：输出含 `eof=True` 或 `connection closed by core` 才算通过；两者都没有即失败。

### 验收门

`build.cmd` 返回 0；复制目标被锁定后返回非零；`--selftest` 全绿；`tools/p2/p2.ps1` 在 P2.2 基础上补：

- 外部进程以 `maxInstances=1` 占住唯一实例（已监听且已被客户端连接）时，Core 在 5 秒内退出 5，日志无 `core started`，无连续 accept 错误。
- 外部进程仅监听、实例空闲时，保留现有探测路径，Core 退出 5。
- `--pipe log`：控制台 Core 正常启动，`CoreCli status log` 可读，停止后进程退出。
- 卡死客户端：stall 断言会话被服务端关闭，名额在 5 秒内释放，Core 存活。
- 结束时与 P2.2 相同：`NUCFix.Patcher verify` 回基线、`UniwillService` 运行、无新增 1026。

## P2.4 Core 收尾与 P3 前置

只做最小修复：不动服务启动语义、不重构既有结构；P3 首屏需要的 snapshot 字段与 `busy` 契约在本阶段定稿。

- **CLI 参数。** `watch`/`stall` 的秒数改用 `TryParse`，非法或负数落默认（`watch` 5 秒、`stall` 20 秒），消除未捕获的 `FormatException`；`docs/core.md` 的 `stall` 示例补上管道名。
- **accept 日志复位。** 接受成功时同时把 `lastLogUtc` 清回 `DateTime.MinValue`；只改这一行，使「首个失败必记」与注释一致。该路径无端到端测试，由代码审查覆盖。
- **应答丢弃诊断。** 在途毫秒为 0 时改记 `gate released just before timeout`，不再输出误导性的 `0 ms in flight`；有在途毫秒时保持原文。
- **冷启动语义。** snapshot 增加 `everConnected`：`SetConnected(true)` 置位，断开不清零。UI 首屏用 `everConnected=false` 且 `lastError` 为空表示正在连接，其余 `connected=false` 表示服务异常；`connectedSinceUtc` 语义不变，`docs/core.md` 的 snapshot 字段表同步。
- **busy 预算。** 旧会话卡在 `refresh`（≤5 秒）或应答写（≤3 秒）时，新客户端会连续收到 `busy`，叠加写线程 join 与释放约 8–10 秒。该预算写入 `docs/core.md`，P3 的 UI 把 `busy` 当可重试错误、退避不少于 10 秒。
- **Core 崩溃断言。** p2 的 `.NET Runtime` 统计增加 `NUCFix` 过滤并以失败计。服务模式拒启的退出码断言不做：需要额外的占名与 SCM 场景，对现有门收益不足；`CoreService` 不动。

### 验收门

`build.cmd` 返回 0；`--selftest` 全绿（`SnapshotLifecycle` 新增 3 条 `everConnected` 断言）；`tools/p2/p2.ps1` 在 P2.3 基础上补：

- `CoreCli watch <pipe> abc` 不抛栈，按默认 5 秒推流并正常退出；`CoreCli stall <pipe> 5` 输出 `stalled 5s`。
- 不可达后端的 Core：snapshot `everConnected=false`；连上真实后端后为 `true`。
- 验收窗口内涉及 `NUCFix` 的 `.NET Runtime` 事件为 0，非零即失败。
- 其余 P2.3 项保持；结束时 `verify` 回基线、`UniwillService` 运行、无新增 `UniwillService` 的 1026 事件。

## P3.1 监控面板（二级页）

WPF 纯代码（无 XAML、无 MSBuild），只消费 Core 的管道快照；工程不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，UI 进程没有硬件写路径。窗口标题为「NUC控制台」，当前页面为「监控面板」；性能控制面板（一级页）在 P3.2 接入，届时监控面板作为二级页。`NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示。

- **窗口。** 连接状态、服务进程、重连次数、性能配置、性能模式、被动散热、电池、静音模式、灯效、功能项、最近问题与全部运行数据；刷新按钮只发 `refresh`。
- **管道客户端。** 单连接订阅 `watch`（默认 1 秒），后台读线程 + 写锁；`busy` 退避 10 秒，断线按 1/2/4/8/10 秒重连；关闭窗口释放唯一名额。
- **首屏。** 无快照且管道连接中为「正在连接控制服务」；管道已连但服务未连上且无错误为「正在读取设备状态」；`everConnected=false` 且有 `lastError` 时显示用户可读的故障原因；曾有连接后断开为「设备连接中断，重试中」；`busy` 为「控制服务正忙，稍后重试」。
- **可测性。** `--selftest` 覆盖状态分类与 JSON 解析；`--dump-state <path>` 每秒写当前状态；`--pipe` 指定管道用于探针 Core。

### 验收门

`build.cmd` 返回 0；UI `--selftest` 全绿；`Inspector.exe refs` 确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；`tools/p3/p3.ps1`（提权）：

- 装补丁 → Core 连真实服务 → UI 在 30 秒内显示运行中、指标数 > 0、快照计数递增；截图留档。
- 第二个 UI 在 15 秒内进入 `busy`；强杀第一个 UI 后，第二个在 25 秒内接管并显示运行中；Core 存活、`UniwillService` 的 PID 不变。
- 探针 Core（不可达端点）：UI 显示设备服务不可达，`everConnected=false`。
- 强杀 UI 后 Core 仍可回答 `status`；优雅关闭由 P3.1.1 补验。结束时还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.1 UI 契约收口

P3.1 的 UI 已能连接 Core 并显示快照，但 `stale`、`metrics` 形状与优雅关闭还没有被消费者或验收门钉住；`busy` 拒绝和请求级错误各有一处窄竞态与错误分类。只修这些边界，不改 Core 协议、不增加控制命令、不改页面结构。

- **refresh 的 stale。** UI 消费 refresh 应答顶层的 `stale`：stale 帧仍应用缓存数据，但不推进页脚「上次更新」、不增加快照计数，并明确显示这次没有读取设备。页脚文案由 `UiState` 生成，`--selftest` 覆盖 stale 与非 stale 两种结果；`docs/ui.md` 同步。
- **metrics 形状。** `docs/core.md` 明确 `metrics.<Type>` 是对象，`fields` 才是原始 `Data` 键值对，另带 `updatedUtc` 与 `ageMs`。Core `--selftest` 断言 `metrics.Fan.fields.fan0` 的值；UI `--selftest` 同时断言正确形状可渲染、缺少 `fields` 时 `firstMetricValue` 为空；`--dump-state` 增加 `firstMetricValue`，p3 在实时快照上断言非空。
- **优雅关闭。** p3 的最后一步改用 `CloseMainWindow()`，断言 UI 在 3 秒内退出、Core 在 10 秒内回答 `status`、服务 PID 不变；强杀只保留在「第二个 UI 接管」步骤。`docs/ui.md` 的「关闭 UI」由此成为已执行的断言。
- **busy 竞态。** watch 写入失败时先尝试读取首行；读到 `busy` 仍按 10 秒退避，读不到才按断连退避。Core 的拒绝路径不改，不为拒绝连接增加等待。
- **请求级错误。** 订阅期间收到 `ok:false` 只更新页脚提示，不结束会话、不触发重连；`stopped` 仍按订阅结束处理。`CorePipeClient` 用 `UiState.IsRequestError` 区分请求错误与连接错误，UI `--selftest` 覆盖该分类；`docs/ui.md` 写明两者的区别。
- **未知值。** `Unknown` 在 `UiState.Field` 归一为 `—`；电池与 Whisper 在模式未知时只显示数值。`ProfileIndex` 是枚举名（`Balanced` 等），不是数字索引；中文显示名在 P3.1.2 统一建立，P3.2 复用。
- **门的算术。** 第二个 UI 的接管等待从 25 秒放宽到 30 秒；`otherRuntime` 改为按消息排除 `UniwillService` 与 `NUCFix`，不再用 1026 数量与全部事件数相减。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1 基础上补：

- `metrics`：实时快照 `metrics > 0` 且 `firstMetricValue` 非空；Core 与 UI 自检对 `fields` 形状做正反断言。
- `stale`：UI 自检判定缓存应答不推进「上次更新」并显示缓存提示。
- 优雅关闭：`CloseMainWindow()` 后 UI 3 秒内退出，Core 10 秒内回答 `status`，服务 PID 不变；强杀接管步骤保留。
- `busy`：第二个 UI 仍在 15 秒内进入 `busy`；拒绝路径写入失败后的兜底读不做自动化，由代码审查覆盖。
- 请求级错误：UI 自检把 `ok:false` 归为请求错误，`snapshot` 与 `stopped` 不归入；会话保持由代码审查覆盖。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.2 新鲜度与错误闭环

`refresh` 的 `stale` 已接到 UI，但每秒 `watch` 帧仍只表示「收到快照」，不表示「读到了设备」：后端不可达时页脚仍按接收时刻推进；刷新缓存提示会被下一帧覆盖；请求错误只在页脚闪一下。Core 侧还有三处遗留：refresh 合并时调用方的 `read` 可能未被赋值、队列异常被包成 `InvalidOperationException` 丢失真实类型、快照没有最后一次设备读取时间。本阶段只修这些边界，不改 WCF 契约、不增加控制命令、不重排页面。

- **设备读取时间。** `StateCache` 增加 `lastReadUtc`，任一设备数据成功写入缓存时更新：特性、性能状态、电池、Whisper、Aurora 与 SysMonitor 通知。`Build()` 输出 ISO 时间，从未读取为空串；`timeUtc` 仍表示快照构建时刻。`docs/core.md` 写明两者区别。
- **refresh 合并。** `Engine.Refresh` 的队列 body 返回 `(snapshot, read)` 结果对象，`stale` 从结果对象取，不再捕获调用方栈上的 `read`；合并请求的所有调用方看到同一次实际执行的结果，不会把「读到了」报成「没读」。
- **异常类型。** `Engine.Refresh` 不再把队列里的 `AggregateException` 统一包成 `InvalidOperationException`，保留内层异常类型；管道应答的 `error` 恢复为 `TimeoutException`、`EndpointNotFoundException` 等精确名称，UI 的精确映射重新生效。
- **上次读取。** UI 页脚改为「上次读取 HH:mm:ss · 快照 N 条」，时间取快照 `lastReadUtc`，不再用本地接收时刻；后端不可达时 `watch` 帧只增加快照数，不推进上次读取。`UiState` 负责解析与格式化，自检覆盖空值与 UTC 转换。
- **刷新提示持久。** UI 记录 `lastRefreshStale` 与 `refreshCount`；刷新得到 stale 后在「最近问题」持续显示「本次刷新未读取设备，显示上次读取的数据」，直到下一次刷新应答；`watch` 帧不再覆盖。P3.1.3 再按设备数据前进清除并让设备错误优先。新增 `--refresh-once` 测试参数：首个快照后自动发一次 refresh，使 p3 走通按钮等价路径。
- **请求错误可观测。** 订阅期间 `ok:false` 只记为请求错误：更新「最近问题」与 dump 的 `requestError`、`refreshCount`，不改变连接阶段、不触发重连；下一次刷新应答清除。连接层面的 `lastError` 仍由快照提供，两者不混用。
- **错误名称小字。** 「最近问题」主行保持用户可读文案（设备服务异常/不可达/超时），主行下方增加一行灰色小字显示原始错误名称或 `lastError`（如 `TimeoutException`、`EndpointNotFoundException`、`InvalidOperationException`）；无错误时隐藏。正常用户看到中文句子，排障时能看到真实类型。
- **写入释放。** UI 的 `StreamWriter` 不再由 `using` 在循环线程无条件释放；退出时先清 `_writer`，再以 500 ms 的 `TryEnter` 尝试释放，取不到就留给进程回收，避免与 UI 线程的 `Refresh` 写并发。Core 侧的 `DisposeWriterIfIdle` 语义在 UI 侧对齐。
- **显示名。** `ProfileIndex`/`BatteryMode`/`WhisperModeType` 的显示名统一放在 `UiState`：高性能/均衡/省电；交流电/自定义/最佳续航；关闭/更安静/安静/均衡。P3.2 的控制集合复用同一张表；未知值仍为 `—`。
- **范围。** 不改 WCF 契约、不新增控制命令、不改变页面结构；新增 `lastReadUtc` 字段、错误明细行、`--refresh-once` 测试参数与对应断言。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.1 基础上补：

- 真实后端 UI 使用 `--refresh-once`：`refreshCount >= 1`、`lastRefreshStale=false`、`lastReadUtc` 非空，指标与快照继续。
- 不可达后端探针 UI 使用 `--refresh-once`：`refreshCount >= 1`、`lastRefreshStale=true`、`lastReadUtc` 为空；等待 2 秒后提示仍在，证明 `watch` 帧不再覆盖。
- 同一探针等待 2 秒：`lastReadUtc` 与页脚「上次读取」保持不变；快照计数可以增加，但不再冒充设备读取。
- Core 自检覆盖 refresh 结果对象的合并取值与异常解包类型。
- UI 自检覆盖：`lastReadUtc` 空值与 UTC 解析、错误主文案与原始名称层级、stale/请求错误优先级、三种枚举显示名；同进程假管道在 watch 后返回一次 `ok:false`，断言 request-error 被记录且会话继续收到 snapshot。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.3 提示语义收口

P3.1.2 的 `lastReadUtc` 已贯穿 Core，但 UI 的提示语义还有三处未闭环：从未读到时仍说「显示上次读取的数据」；stale 注记压住真实设备错误且可能无限期挂起；三个布尔格在从未读取时显示 `关`。另外 `lastReadUtc` 的文档口径只写“读取”，实际包含通知推送；stale 成功应答尚未进本地自检，dump 里 `stale` 与 `lastRefreshStale` 重复。只修这些显示与测试边界，不改 WCF、schema 与页面结构。

- **stale 文案分叉。** `UiState.ErrorPrimary` 增加 `hasRead`；stale 且已有读取历史时说「本次刷新未读取设备，显示上次读取的数据」，从未读到时说「本次刷新未读取设备，也没有可用的历史数据」。调用侧用 `lastReadUtc != DateTime.MinValue`。
- **优先级与过期。** 「最近问题」主行顺序改为 请求错误 > 设备错误（`lastError`） > 刷新注记 > 无；设备数据再次前进时（watch 帧的 `lastReadUtc` 比当前值新）清除 `_lastRefreshStale` 与 `_requestError`，避免健康页面长期挂着旧刷新注记。`UiState` 提供 `ReadAdvanced` 判定，自检覆盖。
- **错误来源可断言。** dump 增加 `errorSource`：`request` / `backend` / `stale` / `none`，由与 `ErrorPrimary` 相同的分支判定；p3 探针段断言 `lastRefreshStale=true` 且 `errorSource=backend`，证明注记字段仍锁存但主行让位给真实设备错误。
- **布尔格 gate。** 性能模式、被动散热、灯效改用 `UiState.BoolText(value, hasRead)`；从未读取时显示 `—`，不再把默认 false 显示成 `关`。自检用 `lastReadUtc` 为空 + `benchmarkMode=true` 的 fixture 钉住。
- **读取口径。** `docs/core.md` 将 `lastReadUtc` 改为「最后一次收到设备数据的时间（轮询读取或通知推送任一）」，保留与 `timeUtc` 的区别；Core 自检补两件事实：新建缓存为空串，仅 `ApplySysMon` 也能产生可解析的 ISO 时间。
- **stale 自检。** UI 假管道在 watch 后先回一次 `{ok:true,stale:true,snapshot}`，再回 `ok:false`，使 `CorePipeClient` 的 `isRefresh=true/stale=true` 分发与请求错误后的继续读取在秒级自检中覆盖；`MainWindow` 的锁存/过期由 `UiState` 自检与 p3 覆盖，随后仍能收到 snapshot。
- **去别名。** dump 只保留 `lastRefreshStale`，删除 `stale`；`docs/ui.md` 的 dump 键名同步。
- **范围。** 不改 Core 的 WCF 契约、schema 字段类型与页面布局；不把三个 bool 改成可空。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.2 基础上补：

- 探针 Core + `--refresh-once`：`lastRefreshStale=true`、`lastReadUtc` 为空、`errorSource=backend`、`errorDetail` 为 `EndpointNotFoundException`；等待 2 秒后锁存仍在，主行仍给设备错误。
- 真实后端 `--refresh-once`：`lastReadUtc` 非空、`lastRefreshStale=false`；`lastError` 为空时 `errorSource=none`。
- UI 自检覆盖：stale 有/无历史两种文案、优先级与 `ErrorSource`、`ReadAdvanced` 过期、`BoolText` 的未读 gate、假管道 stale 成功应答后仍能收到 snapshot。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.3 启动状态恢复

原版 NSS 的托盘启动不完成状态同步：`tray` 分支发布 `SubscribeEvent(false)` 后跳过主窗口显示，监控客户端因此执行 `StopMonitoringAsync`；性能、键盘灯等模块为 OnDemand，仅以 `tray` 启动且未打开窗口的进程中没有 `MobilePerformanceSettingsMgr` 或 `KeyboardProfileManager`；主窗口打开后才构造，键盘配置此时才应用，性能状态此时才读取。新实现不复刻这条依赖：恢复由 Core 在服务稳定后完成，UI 是否打开不影响结果。

- **期望状态来源。** 只记录用户通过新控制台确认过的项：P3.2 的写命令在回读一致后更新 Core 的持久化期望状态；没有记录的项不写。写入失败或回读不一致不覆盖上一条有效状态。状态文件版本化、原子替换，损坏或版本未知时按空状态处理并记录。
- **稳定窗口。** Core 启动并连上 `UniwillService` 后（开机自启由 P4 固化），连接连续 30 秒无重连、服务可响应且特性枚举完成，才进入恢复；任何断连重置计时。恢复每个 Core 进程只执行一轮；一轮中断后在下一个稳定窗口继续剩余项，已确认项不重复。UI 的打开、关闭、刷新都不触发恢复。
- **执行方式。** 恢复项经 Core 单写者队列逐项发送，每项写后回读；瞬时状态（Benchmark、OSD、临时显示模式等）不恢复；风扇表等未在 P5 验证的写操作不进入恢复范围。单项失败按有界退避重试，超过上限记录并继续其余项，整轮标记为部分失败，不无限循环。旧控制台主窗口打开或服务不稳定时不写；P4 负责禁用旧控制台自启，P3.3 验收时临时停用该自启。
- **可观测性。** Core 快照增加恢复状态（等待稳定 / 正在恢复 / 已完成 / 部分失败）与最后错误；UI 只展示，不作为触发方。P3.3 的验收范围是 P3.2 的性能配置；P5 每接管一个功能，必须同时补齐保存、恢复和回读断言后才能纳入。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 覆盖期望状态的保存、版本与损坏处理、恢复状态机；`tools/p3/p3.ps1`（提权）在 P3.2 基础上补：

- 预置已确认的性能配置，启动 Core 但不打开 UI：30 秒内无恢复写；连续稳定 30 秒后配置被应用且回读一致。
- 第 10/20 秒断开服务连接：计时重置，恢复前不写；重新稳定后只应用剩余项。
- 恢复中强杀服务：重连稳定后继续，不重复已确认项，不循环。
- 写入失败或回读不一致：期望状态保留上一条有效值，快照报告部分失败；写入次数有上界。
- 打开/关闭 UI 不触发重复恢复；关闭 UI 后状态不回退。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## 补丁规格

补丁以声明式规格描述，不写死在代码里：

- 目标程序集版本与原始文件 SHA-256
- 目标方法标识与预期原始 IL 哈希
- 注入点与注入内容
- 应用后的期望 IL 哈希

`patch` 执行前校验版本与原始哈希，不匹配即拒绝；执行后校验产物哈希并可在离线环境复核。补丁必须幂等，重复执行结果一致。厂商更新导致版本变化时，安装器直接退出，不做兼容性猜测。

落位方式：目标文件与驱动存储中的副本是同一份数据（硬链接），因此不原地写。先写暂存文件，校验后替换目录项，驱动存储副本保持原厂字节，充当权威还原源。

覆盖面：崩溃模式覆盖整个 WCF 回调转发层（19 个 IntelSDK 事件 + 9 个控制台转发点），不是单点缺陷。补丁作用于所有回调调用点，只修监控一处等于把崩溃点挪到下一个事件。

IL 注入的四条硬约束（全部来自实测，违反任意一条 JIT 直接拒绝）：

1. try 入口求值栈必须为空。转发方法里回调接收者通常已经在栈上（`dup` 判空后残留），所以先把接收者与参数存入局部变量，再在 try 内重新压栈。
2. `leave` 必须落在 try 区间内部。把 `leave` 写在保护区外等于从保护区直接掉出，IL 非法。
3. 指向该调用的分支必须重定向。部分方法里 `brtrue` 直接跳到 `callvirt`，若插入代码挡在中间，分支会落进 try 内部。
4. 多个 catch 的处理区间必须首尾相接，不能重叠。

catch 类型限定为 `WebSocketException`、`CommunicationException`、`TimeoutException`、`ObjectDisposedException`，不吞其它异常。补丁后每个方法都要过 JIT 编译检查，确认 96 个方法全部可编译。

## 备份与还原

备份分三层，`.bak` 不是主备份。

| 层 | 内容 | 用途 |
|---|---|---|
| T0 完整快照 | 文件目录、SHA-256、服务配置、注册表导出、启动任务导出、`pnputil /export-driver` 导出的原始驱动包、`manifest.json` | 权威还原来源 |
| T1 `.bak` | 被修改文件的同名副本 | 单文件点对点还原 |
| T2 驱动存储 | Windows 驱动存储中的原包 | 驱动重装路径 |

还原顺序：优先 T0 完整快照；T0 失效时只允许用 T1 做单文件还原，并明确报告"服务配置与设备状态未完整恢复"。

`restore` 的可靠性约束：

- 动手前逐个校验备份文件的 SHA-256，任何一个损坏就整体拒绝，不做部分还原。
- 只有确实要覆盖服务目录或服务注册表项时才要求服务停止，避免无谓中断。
- 落位走「替换目录项」（`File.Replace`），否则写入会顺着硬链接改掉驱动存储里的副本。
- 还原后重新哈希复核，不匹配即非零退出。
- 多出的文件默认只报告不删除，`--prune` 才删除；`--dry-run` 完全只读。
- 注册表只导入服务项与 `HKLM\SOFTWARE\Uniwill`。Run 与 StartupApproved 整键导入会被系统拒绝，也可能把刻意关闭的自启项一并恢复，因此交由安装器逐值管理。

T0 必须包含带阶段记录的还原清单，安装器的每一步写入阶段标记，进程中断后可续跑或回滚。

## 事务流程

安装：

1. 预检：Windows 版本、设备硬件 ID、驱动包版本、服务路径、Secure Boot 状态、待处理更新、旧控制台是否在运行。
2. 完整快照，生成 `manifest.json`。
3. 停止：旧 UI → 新 UI/Core → SCM 停止 `UniwillService` → 轮询 PID 消失 → 检查 ACPI 设备状态。
4. 修补文件先进暂存目录，完成 IL 与依赖校验后再落位；新 Core 用标准 SCM 注册；禁用原 NSS 自启通过启动任务实现。注册服务时 `ImagePath` 必须带引号：安装路径含空格，SCM 会在第一个空格处截断并报 193；PowerShell 把带引号参数直接传给 `sc.exe` 会吃掉引号，用 `New-Service -BinaryPathName`。
5. 顺序拉起：修补后的 UniwillService → 确认 PID 稳定 → NUCFix.Core → 确认连接建立 → 新 UI。
6. 验证：PID 稳定、监控可读、至少一项安全控制可用、事件日志无新崩溃、无重复客户端连接。

卸载：

1. 停新 UI 与 Core。
2. 注销新服务、启动项、快捷方式。
3. 停修补后的 UniwillService。
4. 校验 T0：文件数量、路径、大小、SHA-256、服务配置、INF/CAT 与目标设备一致性。
5. T0 有效则整体还原；无效则退化为 T1 单文件还原并报告降级。
6. 重启服务并检查事件日志。
7. 重新启用原 NSS 启动任务，拉起原服务。
8. 写最终状态日志，清理临时文件。

## 设计约束

- **单写者。** 所有硬件写经 Core 的一个队列，命令合并与节流；状态回读走事件推送并批量刷新。UI 只发意图。
- **UI 不碰设备。** 滑块拖动期间只更新本地预览，松手后提交；UI 退出不触发状态丢失。
- **结束进程用白名单。** 只操作 `UniwillService`、旧 UI、新 UI/Core，按 PID 轮询确认退出，不使用通配 `taskkill`。
- **不改 WindowsApps 包内文件。** 原 NSS 自启通过启动任务与配置层禁用。
- **版本守卫。** 安装器与补丁工具都校验锁定的版本与哈希。
- **冲突检测。** 检测到旧控制台在运行即阻止安装与启动。
- **降级路径。** 若 P0 判定原地替换不可行（驱动包完整性或校验问题），改为保留原文件、只做 Core 守护：检测服务进程退出后延迟拉起。影响从"服务死掉"降为"短暂中断"。

## P0 必须确认的事实

- `UniwillService.exe` 是否为托管程序、有无强名称、ServiceBinary 实际路径，`PnpLockDown` 是否覆盖该路径。
- WCF 端点地址、绑定、回调接口定义——从原 NSS 客户端反编译获得，不靠推测。
- 崩溃是否只来自客户端断开一处，是否存在第二条异常逃逸路径。
- NSS 包身份（Appx/MSIX）、自启的真实机制、是否有独立常驻后台进程。
- 修补后哪些操作会触发签名或目录校验：驱动重装、SFC、Windows Update。
- 硬件写命令的安全边界：哪些调用绝不能发出。
- Secure Boot 与驱动签名状态是否影响任何一步。

## 禁止操作清单

- 不终止 Intel NUC Performance Driver、Watchdog Timer Driver 及任何未在清单内的 Intel 服务。
- 不覆盖或删除驱动存储中的原包。
- 不对未匹配补丁规格版本的二进制执行修补。
- 不再分发修改后的二进制或复制的厂商组件；产物仅用于本机。

## 当前状态

- P0 完成：`docs/recon.md` 记录服务、驱动包、硬链接、WCF 契约、端点、崩溃点与自启链；复现由 `tools/repro/CrashProbe.exe` 闭环，原版输出 `escaped`。
- P1 快照与补丁完成：`NUCFix.Patcher` 提供 `snapshot` / `verify` / `patch` / `rewrite`，基线落在 `baseline/`（14MB，含文件副本、注册表导出、两个驱动包导出）。
- 补丁产物：29 个转发点全部注入，96 个 WCF 方法 JIT 通过，探针输出 `contained`；规格锁版本 1.0.3.11 与原始 SHA-256，重复执行幂等。
- `restore` 完成：基线完整性校验 → 提权检查 → 按需停服务 → 替换目录项还原文件 → 导入服务注册表项 → 复核哈希 → 按需起服务；拒绝路径与退出码已验证。
- 真机端到端通过（`tools/e2e/e2e.ps1`）：基线复核 → 停服务 → 装补丁 → 起服务 → 读取探针 → 8 轮订阅压测 → 漂移检测 → 还原 → 复核归零，全程服务 PID 不变、无新增崩溃事件。
- 已知副作用：替换后 `System32` 中的服务二进制不再与驱动存储副本共享数据块（链接数变为 1），内容哈希一致；驱动存储原包未被触碰。
- P2 完成：`src/NUCFix.Contracts` 克隆 WCF 契约，`ContractDump` 对拍与厂商类型序列化一致，`ContractProbe` 在真实服务上收到 10 类指标。
- `src/NUCFix.Core` 提供单连接、单写者队列、状态缓存、命名管道（`NUCFix.Core.v1`，单客户端准入）、退避重连与服务拉起；`--console` 与 SCM 服务两种形态均验证。
- P2 验收通过（`tools/p2/p2.ps1`，提权）：装补丁 → 无 UI 时通知持续 → 第二客户端被拒 → 强杀 `UniwillService` 后 21 秒内重连并恢复订阅（`reconnectCount=1`）→ 不可达端点只报错不退出 → 服务模式注册/启动/查询/删除 → 还原原文件、基线复核一致、无新增崩溃事件。
- 未修补的原版在相同条件下被强杀客户端会崩溃，已写入 `docs/recon.md`；修补后同一操作无事件。
- 未做：控制类命令（P3 起）、NSS 自启接管、正式安装器（P4）。
- P2.1 完成：单实例互斥（按管道名派生，冲突退出 4）与管道占用探测（退出 5）；管道改为会话模型，`watch` 走独立写线程、支持 `cancel`、订阅期间同连接仍可请求，有界流到期只发 `stopped` 不关连接；队列合并改为后来者胜且能清理未执行项；`refresh` 未连接时直接返回缓存、已连接时真正重读，部分失败写入 `lastError`；断连时 `connectedSinceUtc` 为空；停机顺序为断管道 → 停 worker → 发 `StopMonitoring` → 关队列，并支持二次 Ctrl+C；`--address` 仅接受回环；日志 4 MB 轮转；`build.cmd` 不再吞 Patcher 编译错误。
- P2.1 验收通过（`tools/p2/p2.ps1`，提权）：自检 21 项 → 装补丁 → 无 UI 时通知持续 → 第二客户端被拒 → `refresh` 171 ms 返回 → `watch` 有界结束、同连接 `cancel` 后 `status` 正常、强杀 watch 客户端后 Core 存活 → 同管道第二 Core 退出 4 → 管道名被占退出 5 → 清停服务后 Core 自行拉起并重连 → 强杀服务后重连恢复订阅 → 不可达端点只报错 → 服务模式注册/启动/删除 → 还原原文件、基线复核一致、无新增 `UniwillService` 的 1026 事件。
- P2.2 完成：写路径有界（快照 200 ms 丢帧，应答等待 3 秒后断会话），`Close` 不取写锁，卡死的写线程不再拖住唯一名额；`WatchLoop` 整体兜底，写被取消时的 `OperationCanceledException` 不再逃逸杀进程；写仍在途时不释放 `StreamWriter`。管道占用探测只在「连上」时判占用，拒绝访问改为记警告后启动。worker `Join` 降到 5 秒、服务启动等待改 500 ms 轮询，`sc stop` 实测 1 秒内完成。`refresh` 未连接时不入队，应答带顶层 `stale`。日志按 UTF-8 字节计大小并跨进程串行。`build.cmd` 删除死变量。
- P2.2 验收通过（`tools/p2/p2.ps1`，提权，29 项全 PASS）：`--selftest` 27 项（含 Engine 层：同管道退出 4、无后端 `refresh` < 2 秒、`Stop` < 10 秒）→ 装补丁 → 卡死客户端（25 秒不读管道）后名额释放、Core 存活、日志走到 wedged 路径 → 清停服务后 Core 自行拉起（7916→23280）→ 强杀后重连（23280→22972，`reconnectCount=2`）→ 服务模式注册（`ImagePath` 带引号）/启动/1 秒内停止/删除 → 还原原文件、基线复核一致、无新增 `UniwillService` 的 1026 事件。
- P2.3 完成：`PipeServer.Start` 预建首个监听实例，实例占满时 `Engine.Start` 直接退出 5 且不写 `core started`，accept 重复错误按 10 秒节流；实例锁改为 `Global\NUCFix.Core.instance.<pipe>`，`--pipe log` 不再与日志互斥体相撞；请求应答等待 3 秒并记录在途毫秒，快照帧仍 200 ms 丢帧；`Stop` 自检阈值改为 10 秒；`build.cmd` 的 Contracts 与 Mono.Cecil 副本写入失败即非零。
- P2.3 验收通过（`tools/p2/p2.ps1`，提权，35 项全 PASS）：实例占满时 1 秒内退出 5、无 `core started`、无 accept 错误；`--pipe log` 可启动并回答 `status`；卡死客户端会话被服务端关闭、名额 5 秒内释放、Core 存活；复制目标被锁定时构建返回 1；其余 P2.2 项保持；还原后哈希回基线、`UniwillService` 运行、无新增 `UniwillService` 的 1026 事件。
- P2.4 完成：CoreCli 的 `watch`/`stall` 秒数改为 `TryParse`（非法或负数落默认 5/20），`docs/core.md` 的 `stall` 示例补上管道名；accept 成功时同时复位日志节流；应答丢弃在途为 0 时改记 `gate released just before timeout`；snapshot 增加 `everConnected`，首屏可区分首次连接与服务异常；`docs/core.md` 写明 busy 最坏 8–10 秒及客户端退避要求。
- P2.4 验收通过（`tools/p2/p2.ps1`，提权，40 项全 PASS）：自检 30 项（新增 3 条 `everConnected`）→ 非法秒数落默认、`stall 5` 生效 → 连接后 `everConnected=true`、不可达端点保持 false → 其余 P2.3 项保持 → 还原后哈希回基线、`UniwillService` 运行、无涉及 `NUCFix` 的 `.NET Runtime` 事件、无新增 `UniwillService` 的 1026 事件。
- P3.1 完成：`src/NUCFix.Ui` 纯代码 WPF 监控面板（二级页，无 XAML/MSBuild），窗口标题「NUC控制台」、副标题「监控面板」，不显示管道名；单连接订阅 Core 快照，`busy` 退避 10 秒、断线按 1/2/4/8/10 秒重连；首屏与故障原因使用用户可读文案；`--selftest` 覆盖状态分类与 JSON，`--dump-state` 供验收读取；工程不引用 Contracts/ServiceModel。
- P3.1 验收通过（`tools/p3/p3.ps1`，提权，24 项全 PASS）：UI 自检与引用表 → 装补丁 → Core 连真实服务 → UI 显示 10 类指标且快照递增 → 第二个 UI 进入 busy、强杀首个 UI 后 25 秒内接管、服务 PID 不变 → 探针 Core 显示设备服务不可达且 `everConnected=false` → 强杀 UI 后 Core 仍可 `status` → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.1 完成：UI 消费 `refresh` 的 `stale`，缓存应答不推进「上次更新」与快照计数，页脚提示本次未读取设备；`docs/core.md` 补 `fields`，Core 自检断言 `metrics.Fan.fields.fan0`，UI 自检覆盖正反形状、`firstMetricValue`、请求错误分类与 `Unknown` 归一；p3 实时快照要求首值非空，最终关闭改为 `CloseMainWindow` 并断言 3 秒退出/10 秒 `status`/服务 PID 不变；watch 写入失败后先读一行以保留 busy；`ok:false` 只更新页脚、不结束订阅；接管等待 30 秒，事件统计口径修正。
- P3.1.1 验收通过（`tools/p3/p3.ps1`，提权，25 项全 PASS）：UI 自检 28 项、Core 自检 32 项 → 装补丁 → UI 显示 10 类指标且 `firstMetricValue` 非空 → 第二个 UI 进入 busy → 强杀首个 UI 后 30 秒内接管、服务 PID 不变 → 探针 Core 显示设备服务不可达 → `CloseMainWindow` 98 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。另以不可达后端探针 Core 在 UI 中触发刷新：dump `stale=true`，页脚提示未读取设备，快照计数未推进。
- P3.1.2 完成：Core 快照增加 `lastReadUtc`，设备数据成功读取时更新；`Engine.Refresh` 用 `RefreshOutcome` 返回实际读取结果，合并请求不再误报 stale；队列异常保留内层类型；UI 页脚改为「上次读取 · 快照 N 条」，stale 提示与请求错误留在「最近问题」，主行显示中文文案、下方小字显示原始错误名；`dump` 增加 `lastReadUtc`、`refreshCount`、`lastRefreshStale`、`requestError`、`errorPrimary`、`errorDetail`；`StreamWriter` 释放改为 500 ms `TryEnter`；三种枚举显示中文名；新增 `--refresh-once`。
- P3.1.2 验收通过（`tools/p3/p3.ps1`，提权，28 项全 PASS）：Core 自检 39 项、UI 自检 43 项（含假管道 request-error）→ 真实服务 UI `read` 非空、`refresh=1`、`lastRefreshStale=false` → 探针 Core 刷新后 `lastReadUtc` 为空、stale 持续超过 watch 帧、明细为 `EndpointNotFoundException` → `CloseMainWindow` 87 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.3 完成：stale 文案按 `hasRead` 分叉；「最近问题」优先级改为请求错误 > 设备错误 > 刷新注记，watch 的 `lastReadUtc` 前进时清除 `_lastRefreshStale` 与 `_requestError`；dump 增加 `errorSource`、删除 `stale` 别名；性能模式/被动散热/灯效未读时显示 `—`；`docs/core.md` 的 `lastReadUtc` 口径改为收到设备数据（轮询或推送）；假管道覆盖 stale 成功应答后再请求错误。
- P3.1.3 验收通过（`tools/p3/p3.ps1`，提权，30 项全 PASS）：Core 自检 40、UI 自检 60 → 真实服务 `read` 非空、`refresh=1`、`lastRefreshStale=false`、`errorSource=none` → 探针 Core `errorSource=backend`、`lastRefreshStale=true`、`lastReadUtc` 为空，2 秒后锁存仍在且主行仍为 backend，`errorDetail=EndpointNotFoundException` → `CloseMainWindow` 92 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- 下一步：P3.2——性能控制面板（一级页）经 Core 单写者队列接入，监控面板作为二级页；先定控制集合与确认/回读语义，写成功项同时更新期望状态，供 P3.3 的启动恢复使用。
