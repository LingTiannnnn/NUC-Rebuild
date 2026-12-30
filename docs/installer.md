# NUCFix.Installer

范围：安装布局、服务与启动项、安装/卸载/回滚流程、状态机、命令、验收边界。
权威：本文定义安装器的阶段顺序、回滚与 T0/T1 还原口径。
不在这里：Core/管道 → `docs/core.md`；UI → `docs/ui.md`；取证 → `docs/recon.md`；延后项 → `docs/review-deferred.md`。

## 关键不变量

- 事务化：每个阶段失败或进程中断都按 T0 快照回滚；回滚失败保留状态与备份并报告。
- T0 是权威还原源；T0 缺失或校验失败才走 `restore --degraded`，只还原受管 `.bak`，退出码 4，并明确报告未恢复注册表、服务配置与启动链。
- 绝不原地写厂商二进制：补丁/还原只替换目录项，DriverStore 副本保持原厂字节。
- 不修改 WindowsApps 包内文件，不覆盖驱动存储，不动 `UniwillService` 之外的 Intel 服务。
- 只有 `patcher verify` 通过才算完成；verify 非 0 安装器直接抛异常。
- 回滚顺序：先还原厂商二进制，再恢复 NSS 启动链；否则 NSS 恢复失败时状态文件会让预检永久拒装。
- UI 不设登录自启；Core 是开机后台入口；OSD 是功能条件自启，安装器只在卸载/回滚时清理。

## 布局

| 位置 | 内容 |
|---|---|
| `C:\Program Files\NUCFix` | `NUCFix.Core.exe`、`NUCFix.Ui.exe`、`NUCFix.Osd.exe`、`NUCFix.Tray.exe`、`NUCFix.Contracts.dll`、`console-defaults.json`、Patcher 与补丁规格、`NUCFix.Installer.exe`，以及由 `NUCFix.Setup.exe` 安装时部署的 `NUCFix.Uninstall.exe` |
| `%ProgramData%\NUCFix\installer-state.json` | 版本 1 状态：`Stage`/`MaxStage`、T0 路径、NSS 原值、补丁后哈希、受管 `.bak` 路径/哈希、降级标记、快捷方式、`InstalledVersion`、`ArpRegistered`、`UninstallerPath` |
| `%ProgramData%\NUCFix\backups\install-<UTC>` | T0 快照：`manifest.json`、files、registry、drivers |
| `%ProgramData%\NUCFix\logs` | Core、installer 与热键日志；卸载保留 |
| `C:\ProgramData\Microsoft\Windows\Start Menu\Programs\NUC控制台.lnk` | 指向安装后的 UI |
| `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NUCFix` | Windows「应用和功能」卸载项；`UninstallString` 指向 `NUCFix.Uninstall.exe --uninstall`（无 GUI 卸载器时指向 `NUCFix.Installer.exe uninstall`） |

- `NUCFix.Setup.exe` 是纯代码 WPF 单文件图形安装程序，编译期通过 `csc.exe /resource:` 内嵌 `src\NUCFix.Installer\bin` 的全部 10 个运行时载荷；执行时解压到 `%TEMP%\NUCFix.Setup.*`，调用 `NUCFix.Installer.exe` 完成事务，退出前清理临时目录。
- `NUCFix.Installer.exe` 的输出目录同时是默认载荷目录（构建把 Core、Contracts、UI、Osd、Tray、默认值、Patcher、Mono.Cecil、`uniwillservice-1.0.3.11.json` 复制到 `src\NUCFix.Installer\bin`）；`install` 会把 `NUCFix.Installer.exe` 一并复制到安装目录，传入 `--uninstaller` 时还会把 `NUCFix.Setup.exe` 复制为 `NUCFix.Uninstall.exe`；`--payload` 可指向同布局目录。
- 从安装目录触发卸载（含 Windows「应用和功能」点击卸载）时，`NUCFix.Uninstall.exe` 与 `NUCFix.Installer.exe` 都会先将自身迁至 `%TEMP%` 再退出原进程释放目录锁，结束后延迟清理临时目录。
- `NUCFix.Osd.exe` 不由安装器登录自启；`keyOsd` 或热键启用时由 UI 写 `HKCU\...\Run\NUCFixOsd` 并拉起，两者都关闭时由 UI 删值并结束进程。
- `NUCFix.Tray.exe` 不设登录自启；由 Core 服务在活动用户会话拉起，Core 停止或崩溃时随 Job 终止；卸载时安装器先结束该进程再删安装目录。

## 服务与启动链

- `NUCFixCore`：SCM 服务，`LocalSystem`，自动启动，ImagePath 带引号指向 `C:\Program Files\NUCFix\NUCFix.Core.exe`；使用默认管道、默认端点与 `%ProgramData%\NUCFix\desired.json`。

NSS 有两条自启链：

| 链 | 位置 | 安装 | 卸载 |
|---|---|---|---|
| 旁加载守卫 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NssStartupGuard` | 记录值类型/数据与 `StartupApproved\Run` 二进制值，删除 Run 值；不改守卫程序 | 按原类型、数据与 Approved 字节恢复；原值不存在则保持不存在 |
| 原生启动任务 | 包清单 `windows.startupTask`，TaskId `NucSoftwareStudioStartupTask`，执行 `NssOnStartupLauncher` | 检测包、任务键与 State；启用（2）写 1；缺失创建禁用；策略锁定（4）拒绝安装 | 恢复原 State 与键存在性 |

- State 位置：`HKCU\Software\Classes\Local Settings\...\AppModel\SystemAppData\<包族名>\NucSoftwareStudioStartupTask\State`；0/1/3 禁用，2/4 启用。
- 两条链相互独立，可分别存在。
- `detect` 只读输出两条链状态，不需要提权。
- 安装时停止旧控制台 `NucSoftwareStudio`、旧守卫进程与新 UI/Osd/Core/Tray，只操作白名单进程和 `UniwillService`。
- 卸载/回滚在 `startup` 阶段删除 `NUCFixOsd` Run 值；`NUCFixOsd` 不在追踪名单，无原值可恢复。删除后仍在位则报错；p4 会预置该值与一个屏显进程并断言清零。

## 流程

安装：

1. 预检：管理员（非管理员在预检前已用 `runas` 自提权）、x64、Windows 构建号、`ACPI\INOU0000\0` 状态、`UniwillService` 路径与原始 SHA-256、扩展驱动 INF 版本 1.0.3.11、待重启、旧控制台、已有安装、Secure Boot；旧控制台运行则拒绝。
2. T0 快照：`NUCFix.Patcher snapshot` 写独立备份目录，清单必须完整；目标目录已有 `manifest.json` 时拒绝（退出 2）并提示 `--out`，不覆盖既有基线。
3. 停旧 UI/新 UI/Core，停 `UniwillService`，轮询 PID 消失并复查设备。
4. 生成暂存补丁并校验；把原厂字节复制为 `UniwillService.exe.bak`（暂存名 + 原子改名），再 `File.Replace` 落位；DriverStore 副本保持原厂。已存在的受管 `.bak` 原样复用，哈希不符拒绝覆盖。
5. 复制载荷、建开始菜单快捷方式、注册 `NUCFixCore`。
6. 删除 NSS 守卫 Run 值；原生任务已启用时写禁用（缺失创建禁用）；启动修补后的 `UniwillService`，确认 PID 稳定，再启动 Core 并探测管道与设备。
7. 用安装后的 UI 读取一次控制页，检查事件日志，标记 `installed`；默认最后通过 shell 拉起 UI，门禁用 `--no-start-ui`。

卸载：

1. 停 UI/Core、停止并删除 `NUCFixCore`、停 `UniwillService`。
2. 用 T0 还原文件与服务注册表；T0 缺失/校验失败改 `restore --degraded`，只换受管 `.bak` 目录项并输出 DEGRADED 报告，状态记 `Degraded` 与 `uninstalled-degraded`，保留状态与备份；删除安装目录与快捷方式。
3. 恢复 NSS Run/Approved 原值与原生任务 `State`/键存在性；启动服务；`patcher verify`（降级时核对原厂哈希）、启动项逐值比对、无残留服务/进程；删除受管 `.bak`。
4. 完整卸载删除安装状态、T0、`desired.json` 与 staging，保留日志；降级卸载保留状态与 T0。
5. 厂商二进制还原成功后立刻删 `HKLM\SOFTWARE\NUCFix\PowerWall`（卸载与回滚共用一处，降级路径同样执行）；删的是整键，`Walls` 与 `GpuWalls` 两个值一并清掉；删键失败只记日志，不阻断还原。随后删 `HKLM\SOFTWARE\NUCFix\FanCurve` 的 `Curves` 值并保留键与 `Baseline`：自定义曲线随卸载清掉，原厂基线留给下一次安装做安全下限的锚。

## 状态与回滚

阶段顺序：`preflight`、`snapshot`、`vendor-stopped`、`patched`、`files`、`service`、`startup`、`vendor-started`、`core-started`、`verified`、`installed`。

- 每个动作前写阶段标记，动作后写回字段；状态文件原子替换。
- `Stage` 只记当前步骤；`MaxStage` 记已达的最远安装阶段；中断后重试 `rollback` 按 `MaxStage` 还原，缺失时回落到 `Stage`。
- 回滚顺序：停服务/进程、删服务与安装目录、按 T0 还原厂商侧、恢复 NSS、启动服务、`patcher verify` 与启动项比对复核。
- 成功回滚删除状态与备份；失败保留两者并报告。NSS 恢复失败时设备仍在基线，只需手工清状态文件。
- 降级：T0 缺失/校验失败时回滚与卸载改走 `restore --degraded`，只消费受管 `.bak` 还原厂商二进制；状态记 `Degraded=true`、`DegradedReason`、阶段 `uninstalled-degraded`/`rollback-degraded`，保留状态与备份；只有降级也失败才维持原异常语义。
- `restore` 只整键导入服务键与 `HKLM\SOFTWARE\Uniwill`；Run/StartupApproved 四份导出始终 deferred，由安装器按状态逐值恢复。功耗墙键与风扇曲线键不在 `SOFTWARE\Uniwill` 下，restore 不会碰它们，必须显式清理。
- **降级风险**：回滚不删 `desired.json`。不认识新回放键的 Core 加载时会丢弃**整份**状态，不是只丢该项；降级安装前先手工删除该文件。
- 可整键导入的 `.reg` 缺失（apply 前置校验）或 `reg import` 非 0 都使 restore 非 0 退出，安装器据此不删除受管 `.bak`；`--dry-run` 只报告缺失项并保持退出 0。
- 回滚只在动过厂商侧之后比对基线：`snapshot` 及更早阶段跳过 `patcher verify`，避免读不出的 T0 让回滚必然失败。

覆盖更新（`upgrade`）：

1. 未安装且无目录/服务残留时直接转入 `install`；有不受管残留或处于未完成状态时拒绝覆盖（退出 2）。
2. 先做卸载前只读预检（管理员、x64、Windows 构建号、路径、待重启、设备、载荷、旧控制台未运行、服务路径、扩展驱动 1.0.3.11 与 T0 清单存在；不校验原厂哈希，因为现场二进制处于已打补丁态）。
3. 默认清除 `desired.json`（`--clear-config`）；传入 `--keep-config` 时先将 `desired.json` 耐久备份到临时文件，完整卸载并确认未降级后再原子写回，随后执行 `install`；若卸载失败或降级则中止更新并尽可能写回备份配置。
4. `NUCFix.Setup.exe` 在覆盖更新页提供「更新时清除旧配置（推荐）」复选框（默认勾选），并提示「因不确定配置文件跨版本的兼容性，建议清除后安装」。

## 命令

```text
NUCFix.Setup.exe     [--uninstall] [--selftest]
NUCFix.Installer.exe install   [--payload <dir>] [--install-dir <dir>] [--state <path>]
                               [--backup-root <dir>] [--spec <path>] [--uninstaller <path>]
                               [--no-start-ui] [--dry-run]
NUCFix.Installer.exe upgrade   [--payload <dir>] [--install-dir <dir>] [--state <path>]
                               [--backup-root <dir>] [--spec <path>] [--uninstaller <path>]
                               [--clear-config | --keep-config] [--no-start-ui] [--dry-run]
NUCFix.Installer.exe uninstall [--payload <dir>] [--state <path>]
NUCFix.Installer.exe rollback  [--payload <dir>] [--state <path>]
NUCFix.Installer.exe status    [--state <path>]
NUCFix.Installer.exe detect
NUCFix.Installer.exe selftest
```

| 项 | 说明 |
|---|---|
| 退出码 | `0` 成功；`1` 失败（已尝试回滚，预检失败时未写入）；`2` 用法/预检拒绝/UAC 取消/无可回滚状态 |
| `--fail-at <stage>` | 仅门禁；需 `NUCFIX_INSTALL_TEST=1`；阶段 `snapshot`、`vendor-stopped`、`patched`、`files`、`service`、`startup`、`vendor-started`、`core-started`、`verified`；异常与真实失败走同一回滚 |
| `detect` 字段 | `nssGuardPresent`、`nssTaskPackageInstalled`、`nssTaskFound`、`nssTaskState`/`nssTaskStateText`、`nssTaskDisabled`、`nssPackageName`、`nssPackageInstalled`、`nssPackageFullName`、`nssPackageVersion`、`nssPackageHealthy`、`nssBinaryBackedUp`（恒 `false`）、`nssPackageBoundary` |

- `detect` 不需要提权；预检把同一包状态写入日志。
- `install`/`upgrade`/`uninstall`/`rollback` 在非管理员进程中运行时以 `runas` 重启自身、等待子进程并返回其退出码；UAC 取消不写状态、退出 2。`status`/`detect`/`selftest` 不提权。
- `NUCFix.Setup.exe` 首页探测只读不提权；用户点击操作后才按需以 `runas` 拉起自身执行；`--selftest` 不提权、不取单实例锁。
- 包缺失按普通状态记录：NSS 本体不在备份范围，但没有 NSS 不影响驱动侧还原。

## 验收

- `NUCFix.Setup.exe --selftest`：覆盖 10 份内嵌载荷校验与解压清理、安装态分类、进度映射、参数拼接、路径自迁移判据及深浅色窗口 `Measure`/`Arrange`。
- `NUCFix.Installer.exe selftest`：覆盖选项默认值、状态文件往返/旧格式兼容/损坏/版本、ARP 卸载命令构造、路径包含判据、启动项字节格式、NSS 任务状态判定、按最远阶段回滚、落位与受管 `.bak` 规则、改名对双向识别、NSS 边界文案与载荷完整性。
- `tools/p4/p4.ps1`（提权）：九个阶段注入失败均回滚到门禁 T0；安装/卸载与降级、ARP 注册与清理、`upgrade` 清除配置与保留配置、NSS 两条链模拟、功耗墙与风扇曲线清理、状态管道与托盘生命周期、`NUCFix.Setup.exe --selftest`、事件日志与基线复核；项数与最近结果见 `docs/gate-runs.md`。
- 默认安装路径（不带 `--no-start-ui`）另行验证 shell 拉起 UI；门禁用 `--no-start-ui` 并由门禁自身启动/关闭 UI 做读取验证。

## 不变量

- 受管 `.bak`：同目录、字节等于规格原厂哈希、只读；认定唯一口径是「基名命中清单路径 + 字节等于清单哈希」；`verify` 豁免、`restore --prune` 豁免、`restore --degraded` 消费三处共用。异内容 `.bak` 既不是降级源，也不被 verify 豁免（记 `extra` 计 drift）；`--prune` 只在 T0 完整校验并还原后执行；落位层拒绝覆盖异内容 `.bak`。
- 改名对：`UniwillConsole.exe`/`1UniwillConsole.bak`，限定同一 `System32\UniwillService` 目录；厂商包目录下同名文件不是改名对。
- 改名对 verify：清单名缺失、counterpart 在位且 size+hash 相符时，报 `console   : enabled (rename pair)` 或 `console   : blocked (rename pair)`，不计 drift；`ReportExtraFiles` 对同一对豁免。
- 改名对 restore：两名同时在位时删非清单路径、归一清单名并报 `console   : normalized`（dry-run `would normalize`）；字节不符保留交 verify；清单名没落位时不删 counterpart，报 `console   : kept … (baseline name not in place)`。
- `restore --prune`：清单名不在位时保留 counterpart；清单名在位时它是重复项，删掉才能让 verify 回 match。
- 启动项范围单点：`StartupScope.IsTrackedName` 只跟踪值名含 `Nss` 前缀、`Uniwill` 或 `NucSoftwareStudio` 的开机自启；Snapshot/Verify/.reg 过滤三处共用；管理别的 Run 值必须扩名单；名单外第三方不进基线、不被 restore；`NUCFixOsd` 刻意不在名单内。
- `patcher verify` 不比对 `registry/*.reg`；这些导出只服务 restore；`HKLM\SOFTWARE\Uniwill` 下随使用变化的值（`Mode`、`CpuMode_AC`/`CpuMode_DC`、`WhisperMode`、`Custom_ChargeLimit` 等）冻进基线，restore 时整体写回。
- `CatchTypes` 必须与生成器支持集合逐项同序相等（`WebSocketException`、`CommunicationException`、`TimeoutException`、`ObjectDisposedException`），否则 `patcher patch` 退出 2、不产生输出。
- 规格四类补丁各自计数、各自幂等：`ExpectedSites: 29` 是异常边界 catch pass，`PowerWall.ExpectedSites: 8` 是 CPU 功耗墙功能 pass，`GpuPowerWall.ExpectedSites: 19` 是显卡功耗墙功能 pass，`FanCurve.ExpectedSites: 3` 是风扇曲线功能 pass；`patch` 日志分别输出 `sites`、`wallSites`、`gpuSites` 与 `fanSites`，任一计数不符即退出 2、不产生输出。
- `PowerWall` 段字段：`Field`（`UniwillManager.UWPowerModeData`）、`ExpectedSites`、`HelperType`（`UniwillManager.NucFixPowerWall`）、`RegistryKey`（`HKEY_LOCAL_MACHINE\SOFTWARE\NUCFix\PowerWall`，`Registry.GetValue` 要全路径）、`RegistryValue`（`Walls`）。
- `GpuPowerWall` 段同形，`HelperType` 是 `UniwillManager.NucFixGpuPowerWall`、`RegistryValue` 是 `GpuWalls`，键与 CPU 相同。**helper 必须是独立类型**：两个 pass 改的是同两个 apply 方法，而幂等判定按「方法名 + 声明类型」，共用类型会让两个 pass 互相把对方改过的方法当成已处理。
- 功耗墙 pass 是纯插入：保留原 `ldfld`，其后插 `ldloc.X; ldfld Mode; ldc.i4.<0|1>; call Resolve`，所以 `data` 为 null 时仍在原位抛 NRE，不会把 0 写进 EC。helper 只引 BCL，任何异常/缺失/长度不符都返回原值。
- 显卡 pass 覆写值与启用位两组字段（`CTGP`/`bEnalbeCTGP`/`DB`/`bEnableDB`），启用位由 `ResolveEnable` 按「值 != 0」推导。19 个站点里有两处是计算读（`CTGP > 10` 守卫与 `CTGP - 10`），不是 setter 实参；只匹配 setter 旁的读会漏掉派生出的第三条写回路径。
- `FanCurve` 段字段：`TableType`（`UniwillManager.UWFanCurveTable`）、`ExpectedSites`、`HelperType`（`UniwillManager.NucFixFanCurve`）、`RegistryKey`（`HKEY_LOCAL_MACHINE\SOFTWARE\NUCFix\FanCurve`）、`RegistryValue`（`Curves`）。找点是 `ldfld {performance|standard|quiet}_table` 且下一指令为 `callvirt PerfMode::SetEcRamFanModeAsync`；在 `ldfld` 后插 `call Resolve(FanModeTable)→FanModeTable`（栈净变化 0），helper 新建 `FanModeTable` 深拷贝并按 blob mask 覆盖行，任何异常、缺失或长度不符都返回原表；Whisper 推送点（另一方法、`whisper_table`）不命中。
- NSS 主程序不备份：`AppUp.IntelNUCSoftwareStudio` 是 WindowsApps MSIX、ACL 受限；NSS 是否安装不影响驱动侧还原。
- 不做 MSI/MSIX、签名、自动更新或静默升级；安装器包保留到卸载；不重装驱动、不改 `UniwillService` 失败恢复策略；卸载只恢复 T0 记录的 NSS 启动链。