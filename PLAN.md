# NUC Rebuild

替换已停止维护的 Uniwill 驱动服务与 NucSoftwareStudio 控制台。不重写驱动：只修补厂商服务的客户端异常边界，上层提供自己的后台服务、控制台、屏显与安装器。

```
NUCFix.Ui   ──管道────┐
NUCFix.Osd  ──管道────┤
NUCFix.Tray ─托盘管道──┴─ NUCFix.Core (Windows Service) ──WCF── 修补后的 UniwillService ── 驱动/ACPI
```

状态侧有两条管道：诊断管道 `NUCFix.Status.v1`（只读 `ping`/`status`，工具与验收用）和托盘管道 `NUCFix.Status.Watch.v1`（托盘常驻 `watch`、`status`、`idle`）。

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
| 安装器 | 独立单文件 WPF 安装壳（`NUCFix.Setup`）+ C# 事务引擎（`NUCFix.Installer`），支持安装、覆盖更新、卸载与回滚 |
| 辅助脚本 | PowerShell 7，只做查询、验收与导出 |

不引入 Electron、Python、`.sln`/`.csproj` 或 `dotnet` 构建；不用批处理做文件覆盖。

## 目录结构

```
src/NUCFix.Contracts    WCF 客户端契约克隆（IntelSDK DTO、WCFService 接口）
src/NUCFix.Core         Windows 服务：单连接、单写者队列、状态缓存、启动回放
src/NUCFix.Ui           WPF 控制台：只发意图，不碰硬件
src/NUCFix.Osd          屏显与全局热键进程（用户会话）
src/NUCFix.Tray         用户会话托盘宿主：深浅色黑白图标，由 Core 拉起
src/NUCFix.Installer    事务化安装 / 覆盖更新 / 卸载 / 回滚
src/NUCFix.Setup        单文件纯代码 WPF 图形安装程序（内嵌全部载荷）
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
docs/                   取证、Core/UI/安装器口径、键盘灯光、延后项与验收记录
build.cmd               csc 分段构建入口，产物落 src/<项目>/bin 与 tools/
```

## 当前状态

- 门：p2/p3/p4/e2e 最近一轮均 PASS（p2 51、p3 219、p4 135 项），明细与项数以 `docs/gate-runs.md` 为准。UI 的 Tab/Alt 焦点键行为尚未经门。
- 已接管：CPU/GPU 功耗墙、风扇曲线、键盘与光条灯光、托盘、显示设置与快捷开关；能力目录 24 项、21 项已接管。未接管项与收口方向见 `docs/review-deferred.md`。
- 固化口径：Core 38 写项与 45 个回放键；四类补丁 29/8/19/3，各自幂等；安装器九阶段事务回滚与三层备份；`restore` 正常/`--degraded`/`--prune` 三条路径可用。细节见 `docs/core.md` 与 `docs/installer.md`。
- 已知边界：NSS 包本体不备份；Core 管道 ACL 仍允许 `BuiltinUsers`；Core 服务未配置 SCM 失败恢复；不做 MSI/MSIX、签名、自动更新。
- UI 首屏只构造控制页与占位页，首帧渲染后按 `DispatcherPriority.ApplicationIdle` 逐页预加载其余八页（写入进行中顺延），首次点击不再付构造成本；`--dump-state` 诊断模式仍全量构造以保结构键齐全。窗口可见后的连接提示保持原样。
- 控制台设置页（主页底栏「设置 ›」入口，取代原页头深浅色开关）：整合控制台深浅色（跟随系统/浅色/深色）与 Windows 取色跟随、托盘面板独立深浅色（跟随系统/浅色/深色）与 Windows 取色跟随、控制台启动增强（`HKCU\Software\NUCFix\UiResident`，默认关）与「退出控制台」、以及「全部恢复默认值」。托盘通知区图标监听任务栏深浅实时切换；托盘面板右键打开时现读偏好。
- 控制台启动增强开启时关窗只销毁窗口、断开后端并驻留进程，唤醒走完整启动流程但不付 WPF 运行时预热；托盘左键与再次启动 exe 都发 `Local\NUCFix.Ui.Wake` 唤醒，设置页「退出控制台」按钮真正结束进程。
- 屏显 CapsLock/NumPad 改由渲染进程 Raw Input 本地检测（裸按即弹，UI 改数字键盘同样弹），文案取系统键态；Core 丢弃这两类厂商码。实测厂商回调约 190–210ms；性能/狂暴吐司仍走写+回读确认，实测确认耗时约 280–550ms，缩短回读节拍无可辨收益；core 合成帧不再触发 `ReadProfiles`。
- 下一步：补 UI Tab/Alt 焦点键门；`benchmarkToggle` 复用 Guard 状态（W3）待定夺；按 `docs/review-deferred.md` 的收口方向推进未接管能力。

## 构建与验收

```
build.cmd
src\NUCFix.Core\bin\NUCFix.Core.exe --selftest
src\NUCFix.Ui\bin\NUCFix.Ui.exe --selftest
src\NUCFix.Osd\bin\NUCFix.Osd.exe --selftest
src\NUCFix.Tray\bin\NUCFix.Tray.exe --selftest
src\NUCFix.Installer\bin\NUCFix.Installer.exe selftest
src\NUCFix.Setup\bin\NUCFix.Setup.exe --selftest
tools\gate\launch.ps1 -Phase <阶段标签> -Gate <p2|p3|p4|e2e>
```

| 阶段 | 范围 | 门 |
|---|---|---|
| P0–P1 | 取证、崩溃收敛、补丁与基线 | `tools/repro`、`tools/e2e` |
| P2 | Core 管道、队列、重连、停机预算 | `tools/p2` |
| P3 | UI、写路径、启动恢复 | `tools/p3` |
| P4 | 安装 / 卸载 / 回滚 | `tools/p4` |
| P5 | 功能接管（P5.1–P5.19） | `tools/p3`，安装相关另跑 p4 |
| P6 | CPU 功耗墙：补丁 + 写项 + 独立页 + 注册表清理 | `tools/p3`、`tools/p4`，另跑 p2 与 e2e |
| P7 | GPU 功耗墙（TGP + 动态加速） | `tools/p3`、`tools/p4`，另跑 p2 与 e2e |
| P8 | 风扇曲线（3 模式 × CPU/GPU，AC/DC 共用） | `tools/p3`、`tools/p4`，另跑 p2 与 e2e |
| P9 | 风扇曲线页打磨与显示页白卡统一 | `tools/p3` |
| P10 | 复核修复：曲线末点、灯效断连、充电上限、特性未知、刷新预算 | `tools/p3`、`tools/p2` |
| P11 | 光条补齐：每侧彩虹、整体开关、分侧恢复默认、记忆 | `tools/p3`、`tools/p2`、`tools/e2e` |
| P12 | 深色模式、页头与日志面板、重连与快捷开关 | `tools/p3` |
| P13 | 托盘宿主：用户会话、Job、图标、载荷与卸载清理 | `tools/p4`、`tools/p2` |
| P14 | 托盘交互：诊断状态管道、唤起 UI、状态面板、自检 | `tools/p2`、`tools/p4`，视觉项人工确认 |
| P15 | 复核修复：托盘防抖回绕、光条熄灭判据、彩虹零色整灯关闭边界 | `tools/p3`、托盘自检 |
| P16 | 事件驱动空闲监控、托盘常驻 watch 会话、OSD 电源真切换判据 | `tools/p3` |
| P17 | 复核修复：空闲熄灭所有权对账、OSD 启动电源基线、状态客户端可靠性、状态管道拆分为诊断/托盘两条 | `tools/p2`、`tools/p3`、`tools/p4` |
| P18 | 背光空闲接管：光条空闲熄灭、原厂组件互斥、空闲日志收敛 | `tools/p3`、`tools/p4` |
| e2e | 补丁 → 订阅压测 → 还原 | `tools/e2e` |

门必须整条跑完（含 UAC、强杀进程、临时装卸服务），结束判据是 `NUCFix.Patcher verify` 回到基线、`UniwillService` 在运行。逐项日志在 `staging/<门>.log`，摘要由 `tools/gate/gate.ps1` 追加到 `docs/gate-runs.md`，并保持每道门最新一轮。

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
- 不随产物分发修改后的二进制；`baseline/` 的未修改厂商文件仅作版本锁定与还原对照，产物仅用于本机。
