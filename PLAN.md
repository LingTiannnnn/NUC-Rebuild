# NUC Rebuild

替换已停止维护的 Uniwill 驱动服务与 NucSoftwareStudio 控制台。不重写驱动：只修补厂商服务的客户端异常边界，上层提供自己的后台服务、控制台、屏显与安装器。

```
NUCFix.Ui  ──管道──┐
NUCFix.Osd ──管道──┴─ NUCFix.Core (Windows Service) ──WCF── 修补后的 UniwillService ── 驱动/ACPI
```

范围外：重写 `UniwillService`、替换 Intel NUC Performance Driver / Watchdog Timer Driver、修改 WindowsApps 包内文件、原地写驱动存储。

## 技术选型

| 层 | 选型 |
|---|---|
| 运行时 | .NET Framework 4.8（系统自带，Core 需要 WCF 客户端） |
| UI / 屏显 | WPF，纯代码（无 `.xaml` 文件、无 XAML 构建、无 MSBuild） |
| 后台 | Windows Service（SCM 注册），服务名 `NUCFixCore` |
| 托盘 | WinForms 通知区图标，由 Core 拉入活动用户会话并随 Job 终止 |
| IPC | 命名管道，本机、单客户端、行分隔 JSON |
| 反编译修补 | dnlib / Mono.Cecil + ILSpy，IL 级定点注入 |
| 安装器 | 独立 C# 控制台 + 阶段状态机，失败自动回滚 |
| 辅助脚本 | PowerShell 7，只做查询、验收与导出 |

不引入 Electron、Python、`.sln`/`.csproj` 或 `dotnet` 构建；不用批处理做文件覆盖。

## 目录结构

```
src/NUCFix.Contracts    WCF 客户端契约克隆（IntelSDK DTO、WCFService 接口）
src/NUCFix.Core         Windows 服务：单连接、单写者队列、状态缓存、启动回放
src/NUCFix.Ui           WPF 控制台：只发意图，不碰硬件
src/NUCFix.Osd          屏显与全局热键进程（用户会话）
src/NUCFix.Tray         用户会话托盘宿主：深浅色黑白图标，由 Core 拉起
src/NUCFix.Installer    事务化安装 / 卸载 / 回滚
src/NUCFix.Patcher      snapshot / verify / patch / rewrite / restore
src/Shared              补丁落位、受管 .bak 与厂商色彩组件的共用知识
patches/                声明式补丁规格（版本与哈希锁定）
baseline/               T0 基线：文件、注册表、驱动包、manifest（含 NSS 包身份）
staging/                构建/探针工作区，未跟踪、可重建
tools/inspect           Cecil 元数据、IL 与契约形状阅读器
tools/repro             崩溃探针、契约对拍、订阅压测、stopmon 全局停推送夹具
tools/core-cli          管道命令行客户端
tools/p2|p3|p4|e2e      阶段验收脚本
tools/gate              验收串联：build.cmd + 指定阶段门，结果追加 docs/gate-runs.md
docs/                   取证、Core/UI/安装器口径、延后项与验收记录
build.cmd               csc 分段构建入口，产物落 src/<项目>/bin 与 tools/
```

## 当前状态

- 门最近一轮：p3 P15 203 项通过、2 项未通过——风扇负载旁证在本机电池供电下 `20 → 20`；restore 后多出的 `System32` 临时文件已删除，`NUCFix.Patcher verify` 回到 match。p2 51 项 PASS（P14）、e2e 退出码 0、p4 127 项 PASS（P14）。托盘交互、载荷与卸载清理已经 p2/p4；UI 的 Tab/Alt 焦点键行为尚未经门。明细见 `docs/gate-runs.md`。
- 光条动态彩虹与 Monocolor 熄灭已目视确认，恢复默认与呼吸叠加未单独目视复核。
- 补丁与基线：规格锁 `UniwillService` 1.0.3.11 与原始 SHA-256，四类补丁各自计数——29 个 WCF 转发点异常边界 + 8 个 CPU 功耗墙写回点 + 19 个显卡功耗墙写回点 + 3 个风扇曲线推送点功能注入，重复执行幂等；`baseline/` 含文件副本、注册表导出、驱动包导出与 manifest。`restore` 正常、`--degraded`、`--prune` 三条路径都验证过。
- Core：单实例、单客户端、单写者；37 项白名单（35 个数据写项 + 2 个热键命令项）；版本 4 状态文件、44 键启动回放与光条记忆段；强杀客户端/服务后自行收敛。
- UI：三级控制台，六格全部可用（能力目录 23 项、20 项已接管）；监控（含硬件遥测与折叠的原始运行数据）、性能/电池、功耗墙（CPU 与显卡）、风扇（含六张曲线表编辑）、灯效（键盘 + 光条每侧颜色/效果/分侧恢复默认）、快捷开关、显示设置、恢复默认值与启动恢复状态都已接入。
- 深色模式：页头右上角两态切换，整窗实时换色不重建页面；`HKCU\Software\NUCFix\UiDarkMode` 记忆；原生滚动条/滑块/输入框/tooltip/系统标题栏一并转深；物理色（键盘调色板、光条、RGB 预览）不随主题变。页头标题为产品族+系统型号、副标题为 Windows 版本+内部版本号；日志面板开合切换、倒序置底。构建、UI 自测与 p3 门均通过。
- 屏显：`NUCFix.Osd.exe` 置顶不抢焦点，承载 OSD 渲染与全局热键，支持全屏抑制、分段着色与断连提示；由 UI 按开关条件自启并监督。
- 托盘：`NUCFix.Tray.exe` 显示黑/白图标 `NUC控制服务`，按该用户任务栏深浅取图；左键单击（5 秒防抖）把已运行的 `NUCFix.Ui.exe` 切到前台，未运行时经 `explorer.exe` 拉起（脱离 Core 的 kill-on-close Job）；右键弹出失焦即关的状态面板：上半性能模式/风扇调度/被动散热/充电上限取自 Core 只读状态管道 `NUCFix.Status.v1` 的缓存快照，下半 Uniwill Service / Uniwill Console / Core Service / OSD Service 在弹出时本地探测一次。console 模式直接启动，服务模式经用户令牌进活动会话并绑定 Core 的 Job，Core 停止或崩溃即随 Job 结束；不参与启动判据，`--selftest` 不拉起托盘。
- 安装器：事务化 `install` / `uninstall` / `rollback`；九个阶段逐一注入失败均能回滚；NSS 守卫 Run 链与原生启动任务两条链按原值恢复；T0 缺失时走受管 `.bak` 降级；载荷含 `NUCFix.Tray.exe`，卸载先结束托盘进程再删安装目录。
- 未接管：Whisper 的 CPU 与显卡功耗墙、GPU D-state、键盘逐键/效果模式、机箱灯、充电速率、厂商 NumPad 写项、`HidLightbar` 与 console 端点光条开关、NSS 的 14 档光条空闲。原因与后续方向见 `docs/review-deferred.md` 和能力目录。
- 已知边界：NSS 包本体不备份；Core 管道 ACL 仍允许 `BuiltinUsers`；Core 服务未配置 SCM 失败恢复；不做 MSI/MSIX、签名、自动更新。
- 下一步：外接电源复跑 p3，覆盖风扇负载旁证与 UI 焦点键行为；功能收口从 `docs/review-deferred.md` 的「收口方向」和能力目录的未接管项出发。

## 构建与验收

```
build.cmd
src\NUCFix.Core\bin\NUCFix.Core.exe --selftest
src\NUCFix.Ui\bin\NUCFix.Ui.exe --selftest
src\NUCFix.Osd\bin\NUCFix.Osd.exe --selftest
src\NUCFix.Tray\bin\NUCFix.Tray.exe --selftest
src\NUCFix.Installer\bin\NUCFix.Installer.exe selftest
tools\gate\launch.ps1 -Phase <阶段标签> -Gate <p2|p3|p4|e2e>
```

| 阶段 | 范围 | 门 |
|---|---|---|
| P0–P1 | 取证、崩溃收敛、补丁与基线 | `tools/repro`、`tools/e2e` |
| P2 | Core 管道、队列、重连、停机预算 | `tools/p2` |
| P3 | UI、写路径、启动恢复 | `tools/p3` |
| P4 | 安装 / 卸载 / 回滚 | `tools/p4` |
| P5 | 功能接管（P5.1–P5.19） | `tools/p3`，安装相关另跑 p4 |
| P6 | 各档位功耗墙：功能补丁 + Core 写项 + 独立页 + 注册表清理 | `tools/p3`、`tools/p4`，另跑 p2 与 e2e |
| P7 | 各档位显卡功耗墙（TGP + 动态加速）：取证 + 功能补丁 + Core 写项 + 功耗墙页扩展 | `tools/p3`、`tools/p4`，另跑 p2 与 e2e |
| P8 | 自定义风扇曲线（3 模式 × CPU/GPU，AC/DC 共用）：取证 + 功能补丁 + Core 写项与安全下限 + 曲线图编辑 + 注册表清理 | `tools/p3`、`tools/p4`，另跑 p2 与 e2e |
| P9 | 风扇曲线页打磨：UI 跨点非递减钳制、风扇转速百分比、隐藏第 0 点与填充行、左右布局；显示页白卡统一 | `tools/p3` |
| P10 | 复核修复：曲线末点不受过渡行封顶、灯效断连禁用应用、充电上限保留非预设存档、特性未知与不支持分开渲染、风扇页进页刷新、曲线恢复默认清掩码、刷新总预算 | `tools/p3`、`tools/p2` |
| P11 | 光条补齐：NSS 语义矩阵探测、每侧彩虹、整体开关、分侧恢复默认、开关记忆跨重启持久化 | `tools/p3`、`tools/p2`、`tools/e2e` |
| P12 | 深色模式：全局配色就地切换、页头独立配色、原生控件与系统标题栏转深、页头切换键与注册表持久化；页头设备/系统信息、日志面板开合与倒序置底、占位页文案；重连 10 次上限与超时重试、状态色统一、快捷开关两半、光条去总开关、Popup 失焦关闭 | `tools/p3` |
| P13 | 托盘宿主：Core 拉入活动用户会话与 kill-on-close Job、深浅色黑白图标、安装载荷与卸载清理 | `tools/p4`、`tools/p2` |
| P14 | 托盘交互：只读状态管道 `NUCFix.Status.v1`（ping/status）、左键前台化/拉起 UI（5 秒防抖、explorer 脱离 Job）、右键状态面板（设备四行取快照、后端四行本地探测、深浅配色）、托盘自检 | `tools/p2`、`tools/p4`，视觉项人工确认 |
| P15 | 复核修复：托盘 TickCount 回绕后的防抖自锁；光条熄灭判据统一（UI 分侧开关与派生字段、Core `lightbarEnabled` 回读、整灯写路径） | `tools/p3`、托盘自检 |
| e2e | 补丁 → 订阅压测 → 还原 | `tools/e2e` |

门必须整条跑完（含 UAC、强杀进程、临时装卸服务），结束判据是 `NUCFix.Patcher verify` 回到基线、`UniwillService` 在运行。逐项日志在 `staging/<门>.log`，摘要由 `tools/gate/gate.ps1` 追加到 `docs/gate-runs.md`。

## 设计约束

- **单写者。** 所有硬件写经 Core 的一个工作线程，命令合并与节流；UI 只发意图，状态回读走事件推送与批量刷新。
- **UI 不碰设备。** UI 不引用 `NUCFix.Contracts` / `System.ServiceModel`，滑块拖动只改本地预览，应用时才提交；UI 退出不丢状态。
- **结束进程用白名单。** 只操作 `UniwillService`、旧控制台、新 UI/Osd/Core，按 PID/映像路径确认，不用通配 `taskkill`。
- **不改 WindowsApps 包内文件。** 原 NSS 自启通过启动任务与配置层禁用。
- **版本守卫。** 安装器与补丁工具校验锁定版本与原厂哈希，不匹配直接拒绝，不做兼容猜测。
- **冲突检测。** 旧控制台在运行即阻止安装与启动。
- **四类补丁，各自计数各自幂等。** 异常边界 pass 只捕获 `WebSocketException`、`CommunicationException`、`TimeoutException`、`ObjectDisposedException`，29 点，不把主循环包进宽泛 `catch`；CPU 功耗墙功能 pass 8 点、显卡功耗墙功能 pass 19 点、风扇曲线功能 pass 3 点，纯插入或栈净变化 0 的替换，helper 只引 BCL 且异常时返回原值。功能 pass 的 helper 各自独立类型，因为它们改的是同一批 apply 方法。四个期望计数分开校验，任一不符即拒绝出件。
- **硬链接。** 服务二进制与驱动存储副本共享数据块，补丁/还原只替换目录项，绝不原地写字节。

## 补丁与还原

补丁规格声明目标版本、原始 SHA-256、目标方法、注入内容与期望产物哈希；`patch` 前后都校验，失败不产生输出。异常边界 IL 注入受四条实测约束：try 入口求值栈为空、`leave` 落在 try 内、指向站点的分支重定向、多 catch 区间首尾相接不重叠；该 pass 覆盖整个 WCF 回调转发层，不只修单个事件。两个功耗墙 pass 按指令形态选点（`ldfld UWPowerModeData::PL1/PL2` 与 `::CTGP/bEnalbeCTGP/DB/bEnableDB`），保留原指令再插 helper 调用，注册表 blob 是值通道，厂商仍是唯一 EC 写者。风扇曲线 pass 按「`ldfld {performance|standard|quiet}_table` 后紧跟 `callvirt PerfMode::SetEcRamFanModeAsync`」选点，在 `ldfld` 后插入 `call Resolve(FanModeTable)`，helper 新建并深拷贝表对象，注册表 blob 同样是值通道。

备份分三层：

- **T0 快照**：文件、SHA-256、服务配置、注册表、启动任务、驱动包、manifest。权威还原源。
- **T1 受管 `.bak`**：与目标同目录、字节等于规格原厂哈希。只用于点对点降级还原；`verify` 与 `restore --prune` 按「基名 + 原厂哈希」识别并豁免。
- **T2 驱动存储**：原厂包，保持不动。

还原优先 T0；T0 缺失或校验失败时用 `restore --degraded`，只还原受管 `.bak` 并明确报告未恢复注册表、服务配置与启动链（退出码 4）。`restore` 动手前逐项校验备份哈希，任何损坏整体拒绝；`--dry-run` 完全只读。安装/卸载/回滚的流程与阶段见 `docs/installer.md`。

## 禁止操作清单

- 不终止 Intel NUC Performance Driver、Watchdog Timer Driver 及任何未在清单内的 Intel 服务。
- 不覆盖或删除驱动存储中的原包。
- 不对未匹配补丁规格版本的二进制执行修补。
- 不再分发修改后的二进制或复制的厂商组件；产物仅用于本机。
