# NUCFix.Ui

监控面板（当前只读）：纯代码 WPF（无 XAML、无 MSBuild），通过命名管道消费 Core 快照；工程不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，没有硬件写路径。

窗口标题为「NUC控制台」，当前页面为「监控面板」；性能控制面板作为一级页在 P3.2 接入，监控面板届时作为二级页。`NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示它。

## 启动

```
src\NUCFix.Ui\bin\NUCFix.Ui.exe
  --pipe <name>        Core 管道名（默认 NUCFix.Core.v1）
  --interval <ms>      快照间隔（200–10000，默认 1000）
  --dump-state <path>  每次快照或状态变化写一份 JSON，含 lastReadUtc、lastRefreshOutcome、lastRefreshUtc、errorSource、refreshCount、requestError 与 firstMetricValue，供验收脚本读取
  --refresh-once       测试参数（非生产轮询）：首个快照后发送一次 refresh，最多 3 次；之后仅在上一终态为 stale/error、当前快照 connected=true 且 lastError 为空时随下一快照补发，进入 fresh 或达到上限即停止
  --selftest [path]    状态分类、JSON 解析与请求错误自检，可把报告写入文件
```

## 连接语义

- 单连接订阅 `watch`（`seconds=0`），后台线程读快照；`refresh` 走同一连接的写锁，只请求 Core 重读，不直接接触硬件。
- Core 返回 `busy` 时退避 10 秒；断线按 1/2/4/8/10 秒重连；关闭窗口释放唯一客户端名额。
- 首屏：无快照且管道连接中为「正在连接控制服务」；管道已连但服务未连上且无错误为「正在读取设备状态」；`everConnected=false` 且有 `lastError` 时显示用户可读的故障原因；曾有连接后断开为「设备连接中断，重试中」；`busy` 状态与快照中的 `busy:` 错误均显示「控制服务正忙，稍后重试」，刷新请求在 busy 窗口的本地失败另记 `busy: local`。
- 页面显示连接状态、服务进程、重连次数、性能配置、性能模式、被动散热、电池、静音模式、灯效、功能项、最近问题与全部运行数据；性能配置、电池模式与静音模式显示中文名。页脚采用「上次读取 / 快照」口径，初始为「上次读取 — · 快照 0 条」；「上次读取」取 Core 的 `lastReadUtc`，`watch` 帧增加「快照 N 条」，后端不可达时上次读取不前进。刷新级错误与 stale 提示显示在「最近问题」，主行为用户可读文案，下方小字显示原始错误名；请求级错误不结束订阅、不触发重连。主行按 请求错误 > 设备错误 > 刷新注记 > 无 排序，dump 的 `errorSource`（`request` / `backend` / `stale` / `none`）用同一套分支，便于验收断言实际来源；`request` 表示 UI 请求级终态，包含未到达 Core 的本地失败。从未读到设备时 stale 文案说明没有可用的历史数据。
- dump 的 `lastRefreshOutcome`（`none` / `fresh` / `stale` / `error`）表示最近一次已到达终态的刷新尝试，`lastRefreshUtc` 是该终态的 ISO 时刻，尚未到达终态时为空串。刷新应答、请求错误与本地发送失败都会更新终态和时刻；刷新成功应答清空 `requestError`，请求错误保留原始错误。`requestError` 与刷新终态不会被 `watch` 快照或 `lastReadUtc` 推进清除。
- `refreshCount` 统计已到达终态的刷新尝试，包含本地发送失败。UI 处于 `busy` 阶段时 `RequestRefresh()` 不发送，记录 `lastRefreshOutcome=error`、`requestError=busy: local`、递增计数、更新 `lastRefreshUtc` 并立即 dump；主行显示「上次刷新失败（HH:mm:ss）：控制服务正忙，稍后重试」，页脚显示「控制服务正忙，刷新未发出」。只有非 busy 的发送失败（`CorePipeClient.Refresh()` 返回 false）记录 `send-failed`，主行显示「控制服务未连接」，页脚显示「控制服务未连接，暂时无法刷新」。两者都未到达 Core，`errorSource=request`。
- 请求错误与 stale 主行使用历史口径，分别带 `上次刷新失败（HH:mm:ss）：…` 与 `上次刷新未读取设备（HH:mm:ss），…` 的终态时刻，一律取 `lastRefreshUtc`，不存在无时刻的兜底文案；后端错误文案不变。只保留最近一次尝试的终态，不保留请求错误、后端错误与 stale 的组合历史，也不提供审计日志。
- 性能模式、被动散热、灯效分别按 `benchmarkModeKnown`、`passiveCoolingKnown`、`auroraEnabledKnown` 判断字段有效性；对应 known 标志为 false 时显示未知值 `—`，字段确认后按值显示 `开` 或 `关`。

## 构建与验收

```
build.cmd
src\NUCFix.Ui\bin\NUCFix.Ui.exe --selftest staging\ui-selftest.txt
tools\p3\launch.ps1     提权全流程：装补丁 → Core/UI 验收 → 还原
```

`p3.ps1` 共 31 项验收：装补丁前直接执行 Core 自检，要求退出码 0、输出含 `selftest: PASS` 且 PASS 数不少于 50，实际数量只打印、不做等值断言，失败只由外层 catch 记录一次；UI 自检覆盖初始页脚、带 `HH:mm:ss` 的历史主行、未连接发送失败的终态/计数/时刻，以及 dump 不含 `lastRefreshStale`。其余包括引用表无 `NUCFix.Contracts` 与 `System.ServiceModel`、实时指标且首值非空；真实后端 `--refresh-once`（测试参数，最多 3 次，`fresh` 即停）在 30 秒内等待 `lastRefreshOutcome=fresh`、`refreshCount>=1`、`lastReadUtc` 与 `lastRefreshUtc` 非空、`lastError` 为空且 `errorSource=none` 的健康样本，超时报告最后样本的健康字段，等待后的健康断言仍保留。不可达探针只发送一次刷新（快照未连接不补发），要求 `lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`errorSource=backend`、`lastReadUtc` 为空，等待 2 秒后终态与时刻仍存在、主行仍为 backend 且上次读取不前进；另含快照递增、第二个 UI 的 `busy` 重试、强杀首个 UI 后接管、探针 Core 的服务异常首屏、关闭窗口后 UI 3 秒内退出且 Core 仍可 `status`、还原基线与事件断言。

## 当前边界

- 监控面板是二级页，当前没有设置控件，没有写命令。
- 性能控制面板（一级页）在 P3.2 接入，硬件写仍由 Core 的单写者队列执行。
