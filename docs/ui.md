# NUCFix.Ui

监控面板（当前只读）：纯代码 WPF（无 XAML、无 MSBuild），通过命名管道消费 Core 快照；工程不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，没有硬件写路径。

窗口标题为「NUC控制台」，当前页面为「监控面板」；性能控制面板作为一级页在 P3.2 接入，监控面板届时作为二级页。`NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示它。

## 启动

```
src\NUCFix.Ui\bin\NUCFix.Ui.exe
  --pipe <name>        Core 管道名（默认 NUCFix.Core.v1）
  --interval <ms>      快照间隔（200–10000，默认 1000）
  --dump-state <path>  每次快照或状态变化写一份 JSON，含 lastReadUtc、lastRefreshStale、errorSource、refreshCount、requestError 与 firstMetricValue，供验收脚本读取
  --refresh-once       测试用：首个快照后发送一次 refresh
  --selftest [path]    状态分类、JSON 解析与请求错误自检，可把报告写入文件
```

## 连接语义

- 单连接订阅 `watch`（`seconds=0`），后台线程读快照；`refresh` 走同一连接的写锁，只请求 Core 重读，不直接接触硬件。
- Core 返回 `busy` 时退避 10 秒；断线按 1/2/4/8/10 秒重连；关闭窗口释放唯一客户端名额。
- 首屏：无快照且管道连接中为「正在连接控制服务」；管道已连但服务未连上且无错误为「正在读取设备状态」；`everConnected=false` 且有 `lastError` 时显示用户可读的故障原因；曾有连接后断开为「设备连接中断，重试中」；`busy` 为「控制服务正忙，稍后重试」。
- 页面显示连接状态、服务进程、重连次数、性能配置、性能模式、被动散热、电池、静音模式、灯效、功能项、最近问题与全部运行数据；性能配置、电池模式与静音模式显示中文名。页脚「上次读取」取 Core 的 `lastReadUtc`，`watch` 帧只增加「快照 N 条」；后端不可达时上次读取不前进。刷新级错误与 stale 提示显示在「最近问题」，主行为用户可读文案，下方小字显示原始错误名；请求级错误不结束订阅、不触发重连。主行按 请求错误 > 设备错误 > 刷新注记 > 无 排序，dump 的 `errorSource`（`request` / `backend` / `stale` / `none`）用同一套分支，便于验收断言实际来源；刷新注记在设备数据再次前进（`lastReadUtc` 变新）时过期清除，从未读到设备时 stale 文案说明没有可用的历史数据。

## 构建与验收

```
build.cmd
src\NUCFix.Ui\bin\NUCFix.Ui.exe --selftest staging\ui-selftest.txt
tools\p3\launch.ps1     提权全流程：装补丁 → Core/UI 验收 → 还原
```

`p3.ps1` 验收项：UI 自检（含假管道请求错误）、引用表无 `NUCFix.Contracts` 与 `System.ServiceModel`、实时指标且首值非空、`lastReadUtc` 非空、`--refresh-once` 非 stale（`lastError` 为空时 `errorSource=none`）、探针 Core 的 `errorSource=backend`（`lastRefreshStale` 仍锁存）、等待后 stale 锁存仍存在且 `errorSource` 仍为 `backend`、上次读取不前进、快照递增、第二个 UI 的 `busy` 重试、强杀首个 UI 后接管、探针 Core 的服务异常首屏、关闭窗口后 UI 3 秒内退出且 Core 仍可 `status`、还原基线与事件断言。

## 当前边界

- 监控面板是二级页，当前没有设置控件，没有写命令。
- 性能控制面板（一级页）在 P3.2 接入，硬件写仍由 Core 的单写者队列执行。
