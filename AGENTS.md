# AGENTS.md

只收「翻仓库翻不出来、且不会随阶段过期」的约束。其余看权威文件，不在这里复制：
`PLAN.md` 定目标、阶段与验收门；`docs/core.md`、`docs/ui.md`、`docs/installer.md` 定接口与进程口径；
`docs/recon.md` 定取证事实；`docs/review-deferred.md` 收暂不实施的审查项。

## 真机风险

- 这台开发机就是被改造的 NUC 本体，没有沙箱：探针、脚本、门都直接作用在真实服务、`System32` 里的厂商二进制、注册表与硬件设置上。
- 提权门的入口是 `tools/gate/launch.ps1 -Phase P4 -Gate p4`（`-Gate` 取 `p2`、`p3`、`p4`、`e2e`，`-Phase` 用 `PLAN.md` 里的阶段标签）：先跑 `build.cmd`，失败即停。它另起一个提权窗口，调用方只拿得到退出码；逐项结论在 `staging\<门>.log`，摘要会追加进 `docs\gate-runs.md`。`tools\<门>\launch.ps1` 也能提权跑同一道门，但不先 `build.cmd`、不写验收记录，验收只走 `tools/gate/launch.ps1`。
- 门跑完即动过设备：默认收尾判据是 `NUCFix.Patcher verify` 回到基线、厂商服务在运行。手工探针同样要把碰过的项恢复回起点。

## 构建

- 构建入口只有根目录 `build.cmd`（.NET Framework 自带的 `csc` 逐段编译）：项目产物落 `src\<项目>\bin`，工具产物落 `tools\core-cli\bin` 与 `tools\inspect`、`tools\repro`，安装载荷复制进 `src\NUCFix.Installer\bin`。
- UI 与屏显是 WPF 纯代码：不新增 `.xaml` 文件、不走 XAML 构建；UI 的原生控件模板是运行时 `XamlReader.Parse` 解析的内联标记字符串。
- 不要新增 `.sln` / `.csproj`，不要用 `dotnet` 或 MSBuild 构建，不要引入 Python 等第二套脚本运行时。

## 本机调用习惯

- PowerShell 使用 PowerShell7：只认 `pwsh`，不用 `powershell`（5.1）。仓库内 `.ps1` 都是无 BOM 的 UTF-8，5.1 会把中文串码；门不检查调用方自身的版本，只在 PATH 上找不到 `pwsh.exe` 时以 101 退出。管道取输出前先设 UTF-8。
- 仓库根目录 `E:\S.H.I.T\NUC Rebuild` 同时含点号与空格，命令行里的路径一律加引号。

## 改动流程

- 动手前先交影响清单：改什么、涉及哪些文件、明确不改什么；等到「开始实施」再改代码。小改动优先最小侵入方案；布尔极性以源码为准（如 `vendorConsole=false` 为屏蔽、`keyWinLock=true` 为锁定），不凭名称猜测。
- 审查/扫描类请求全程只读：不跑构建、门、安装器与补丁器，不写项目与系统目录；`docs/review-deferred.md` 已覆盖项不重复报，文档审计按「不成立 / 过头 / 不完整」分级取证。
- 删除本机文件一律走回收站（`Microsoft.VisualBasic.FileIO.FileSystem`），删前确认 `DriveType=3` 且 `$Recycle.Bin` 存在、删后核对，不用 `Remove-Item` / `rm -f` / `rd /s` 直删；外来 `TrustedInstaller` ACL 需先提权 `takeown` / `icacls`。
- 阶段门一旦开始就整条跑完（含 UAC、强杀进程、临时装卸服务），不在门中间逐项停下确认。
- 提交用 Conventional Commits（`<type>(<scope>): <中文祈使 summary>`），按关注点拆分、不带 `Co-Authored-By`；文档除非重大更改不单独提交（随配套代码并入）。提交不等于推送；没有明确要求不推远端。

## 维护

- 只有当某条约束真的导致过错误、或本机环境变了才改本文件。阶段结论、验收项数、能力状态一律不写进来——那些在 `PLAN.md` 里会变。
- **项目内文档只写「现在是什么、该怎么做、方向在哪」**：不写日期、版本取代关系、「已删除 / 已废弃 / 曾经如何」、历史轮次与事故复盘。规则的适用条件本身要写清，但不要靠叙述历史来解释。
