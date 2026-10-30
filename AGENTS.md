# AGENTS.md

只收「翻仓库翻不出来、且不会随阶段过期」的约束。其余看权威文件，不在这里复制：
`PLAN.md` 定目标、阶段与验收门；`docs/core.md`、`docs/ui.md`、`docs/installer.md` 定接口与进程口径；
`docs/recon.md` 定取证事实；`docs/review-deferred.md` 收暂不实施的审查项。

## 真机风险

- 这台开发机就是被改造的 NUC 本体，没有沙箱：探针、脚本、门都直接作用在真实服务、`System32` 里的厂商二进制、注册表与硬件设置上。
- 提权门的入口是 `tools/gate/launch.ps1 -Phase P4 -Gate p4`（`-Gate` 取 `p2`、`p3`、`p4`、`e2e`，`-Phase` 用 `PLAN.md` 里的阶段标签）：先跑 `build.cmd`，失败即停。它另起一个提权窗口，调用方只拿得到退出码；逐项结论在 `staging\<门>.log`，摘要会追加进 `docs\gate-runs.md`。
- 门跑完即动过设备：默认收尾判据是 `NUCFix.Patcher verify` 回到基线、厂商服务在运行。手工探针同样要把碰过的项恢复回起点。

## 构建

- 构建入口只有根目录 `build.cmd`（.NET Framework 自带的 `csc` 逐段编译，UI 是纯代码 WPF、无 XAML，产物落 `src\<项目>\bin`）。
- 不要新增 `.sln` / `.csproj`，不要用 `dotnet` 或 MSBuild 构建，不要引入 Python 等第二套脚本运行时。

## 本机调用习惯

- PowerShell 只认 `pwsh`；`powershell` 是 5.1，本仓库的门会主动拒绝它。管道取输出前先设 UTF-8。
- 仓库根目录 `E:\S.H.I.T\NUC Rebuild` 同时含点号与空格，命令行里的路径一律加引号。

## 改动流程

- 动手前先交影响清单：改什么、涉及哪些文件、明确不改什么；等到「开始实施」再改代码。
- 阶段门一旦开始就整条跑完（含 UAC、强杀进程、临时装卸服务），不在门中间逐项停下确认。
- 提交不等于推送；没有明确要求不推远端。

## 维护

- 只有当某条约束真的导致过错误、或本机环境变了才改本文件。阶段结论、验收项数、能力状态一律不写进来——那些在 `PLAN.md` 里会变。
