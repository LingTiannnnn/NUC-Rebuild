# NUCFix.Installer

P4 安装器是独立 C# 控制台，负责把当前控制台从仓库构建产物装到本机、注册后台服务、停用旧 NSS 自启，并在每个阶段失败或进程中断后用 T0 快照回滚。它不修改 WindowsApps 包内文件，不覆盖驱动存储，也不改动 `UniwillService` 之外的 Intel 服务。

## 安装布局

| 位置 | 内容 |
|---|---|
| `C:\Program Files\NUCFix` | `NUCFix.Core.exe`、`NUCFix.Ui.exe`、`NUCFix.Osd.exe`、`NUCFix.Contracts.dll`、`console-defaults.json`、Patcher 与补丁规格 |
| `%ProgramData%\NUCFix\installer-state.json` | 版本 1 安装状态：当前阶段与已达的最远安装阶段（`Stage`/`MaxStage`）、T0 路径、NSS 原值、补丁后哈希、受管 `.bak` 路径/哈希、降级标记、快捷方式 |
| `%ProgramData%\NUCFix\backups\install-<UTC>` | 安装时生成的 T0 快照（`manifest.json`、files、registry、drivers） |
| `%ProgramData%\NUCFix\logs` | Core 与 installer 日志；卸载保留 |
| `C:\ProgramData\Microsoft\Windows\Start Menu\Programs\NUC控制台.lnk` | 指向安装后的 UI |

安装器不把自身复制进安装目录；卸载使用同一份安装器包。UI 不设登录自启，Core 由 SCM 自动启动；用户从开始菜单打开 UI。`NUCFix.Osd.exe` 是**功能条件自启**而不是登录自启：只有屏显提示（`keyOsd`）开启时才由 UI 写 `HKCU\...\Run\NUCFixOsd` 并拉起，关闭时由 UI 删值并结束进程；安装器只负责卸载/回滚时清理这条值与进程。

安装器输出目录同时作为默认载荷目录：构建把 Core、Contracts、UI、Osd、默认值、Patcher、Mono.Cecil 与 `uniwillservice-1.0.3.11.json` 复制到 `src\NUCFix.Installer\bin`。`--payload` 可指向另一份同布局目录。

## 服务与启动项

- `NUCFixCore`：SCM 服务，`LocalSystem`，自动启动，ImagePath 带引号指向 `C:\Program Files\NUCFix\NUCFix.Core.exe`；服务模式使用默认管道 `NUCFix.Core.v1`、默认端点与 `%ProgramData%\NUCFix\desired.json`。
NSS 有两条自启链，安装器同时检测：

- 旁加载守卫链：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NssStartupGuard`。安装时记录该值类型/数据与 `StartupApproved\Run` 二进制值，然后删除 Run 值；不修改守卫程序本身。卸载按原值类型、数据和 Approved 字节恢复；原值不存在时保持不存在。
- 原 NSS 启动任务：包清单声明 `windows.startupTask`，TaskId 为 `NucSoftwareStudioStartupTask`，执行 `NssOnStartupLauncher`。用户状态在 `HKCU\Software\Classes\Local Settings\...\AppModel\SystemAppData\<包族名>\NucSoftwareStudioStartupTask\State`：0/1/3 为禁用，2/4 为启用。安装器检测包是否安装、任务键是否存在及状态；已启用（2）时写为 1，状态缺失时创建禁用状态，启用但被策略锁定（4）时拒绝安装；卸载恢复原 State 值和键存在性。本机是守卫链 + 原任务 `State=1` 的例外状态，其他设备通常没有守卫链、原任务为启用。

`detect` 命令只读输出两条链的当前状态，安装预检也会记录 `nssRun` 与 `nssTask`。安装时停止旧控制台 `NucSoftwareStudio`、旧守卫进程与新 UI/Osd/Core，只操作这些白名单进程和 `UniwillService`。卸载与回滚在 `startup` 阶段额外删除 `NUCFixOsd` Run 值（这是本项目自己新增的值，没有原值可恢复，删掉即归零），删除后仍在位则报错。p4 在卸载前预置该值与一个屏显进程（`--pipe` 指向不存在的管道，使其停在重连退避里而不是收到 `enabled=false` 自行退出），断言卸载后值与进程都清零。

## 流程

安装：

1. 预检：提权、x64、Windows 构建号、`ACPI\INOU0000\0` 状态、`UniwillService` 路径与原始 SHA-256、扩展驱动 INF 版本 1.0.3.11、待重启、旧控制台、已有安装、Secure Boot 状态。旧控制台运行时拒绝安装。
2. T0 快照：`NUCFix.Patcher snapshot` 写入独立备份目录，清单必须完整；目标目录已有 `manifest.json` 时拒绝（退出 2）并提示 `--out`，不会覆盖既有基线。
3. 停旧 UI/新 UI/Core，停 `UniwillService`，轮询 PID 消失并复查设备。
4. Patcher 从原文件生成暂存补丁，校验后把原厂字节复制为 `UniwillService.exe.bak`（暂存名 + 原子改名），再以 `File.Replace` 落位；驱动存储副本保持原厂字节。已存在的受管 `.bak` 原样复用，哈希不符则拒绝覆盖。
5. 复制载荷、建开始菜单快捷方式、注册 `NUCFixCore`。
6. 删除 NSS 守卫 Run 值；原生任务已启用时写为禁用（状态缺失时创建禁用状态）。启动修补后的 `UniwillService`，确认 PID 稳定，再启动 Core 并探测管道连接与设备状态。
7. 用安装后的 UI 读取一次控制页，检查事件日志，标记 installed；默认最后通过 shell 拉起 UI，门禁用 `--no-start-ui`。

卸载：

1. 停 UI/Core、停止并删除 `NUCFixCore`、停 `UniwillService`。
2. 用 T0 快照还原文件与服务注册表；T0 缺失或校验失败时改用 `restore --degraded`，只把受管 `.bak` 换目录项还原厂商二进制并输出 DEGRADED 报告（注册表、服务配置与启动链不恢复），状态记 `Degraded` 与 `uninstalled-degraded`，保留状态与备份目录。删除安装目录与开始菜单快捷方式。
3. 恢复 NSS 守卫 Run/Approved 原值与原生任务 `State`/键存在性，启动服务，Patcher verify（降级时核对原厂哈希）、启动项逐值比对、无残留服务/进程，删除受管 `.bak`。
4. 完整卸载删除安装状态、T0 备份、`desired.json` 与 staging，保留日志；降级卸载保留状态与 T0 备份。

## 状态与回滚

状态文件原子替换，阶段顺序为 `preflight`、`snapshot`、`vendor-stopped`、`patched`、`files`、`service`、`startup`、`vendor-started`、`core-started`、`verified`、`installed`。每个动作前先写阶段标记，动作后写回字段。`Stage` 只记当前步骤，`MaxStage` 记已达的最远安装阶段，因此卸载中断（`uninstalling`/`uninstall-failed`）或回滚失败（`rollback-failed`）后重试时，`rollback` 仍按最远安装阶段还原：停服务/进程、删服务与安装目录、按 T0 还原厂商侧、恢复 NSS、启动服务，最后用 Patcher verify 与启动项比对复核。**厂商二进制先于 NSS 启动链还原**，与卸载同序：NSS 恢复失败时若二进制还停在补丁版，留存的状态文件加上非原厂哈希会让预检永久拒装；先还原二进制则失败后设备仍在基线上，只需手工清状态文件。缺失 `MaxStage` 的旧状态回落到 `Stage`。成功回滚删除状态与备份；失败保留两者并报告。

T0 缺失或校验失败时，回滚与卸载改走 `restore --degraded`：只消费受管 `.bak` 还原厂商二进制，状态记 `Degraded=true`、`DegradedReason` 与阶段 `uninstalled-degraded`/`rollback-degraded`，保留状态与备份目录供检查；只有降级也失败才维持原异常语义。

`NUCFix.Patcher restore` 只整键导入服务键与 `HKLM\SOFTWARE\Uniwill`；Run/StartupApproved 四份导出始终 deferred，由安装器按状态记录逐值恢复，避免把已关闭的启动项重新打开。可整键导入的 `.reg` 缺失（apply 前置校验）或 `reg import` 非 0 都使 restore 以非 0 退出，安装器据此不删除受管 `.bak`；`--dry-run` 只报告缺失项并保持退出 0。

卸载按同一套还原逻辑执行，完整卸载完成后删除安装状态、T0 备份与 `%ProgramData%\NUCFix\desired.json`，保留日志；降级卸载保留状态与备份。

## 命令

```
NUCFix.Installer.exe install   [--payload <dir>] [--install-dir <dir>] [--state <path>]
                               [--backup-root <dir>] [--spec <path>] [--no-start-ui] [--dry-run]
NUCFix.Installer.exe uninstall [--payload <dir>] [--state <path>]
NUCFix.Installer.exe rollback  [--payload <dir>] [--state <path>]
NUCFix.Installer.exe status    [--state <path>]
NUCFix.Installer.exe detect
NUCFix.Installer.exe selftest
```

`detect` 只读输出 `nssGuardPresent`、`nssTaskPackageInstalled`、`nssTaskFound`、`nssTaskState`/`nssTaskStateText`、`nssTaskDisabled`，以及 `nssPackageName`、`nssPackageInstalled`、`nssPackageFullName`、`nssPackageVersion`、`nssPackageHealthy`、`nssBinaryBackedUp`（恒为 `false`）与 `nssPackageBoundary` 的 JSON，不需要提权。预检把同一包状态写入日志；包缺失按普通状态记录：NSS 本体不在备份范围，但没有 NSS 不影响驱动侧还原。

`--fail-at <stage>` 仅用于 P4 门禁，需要同时设置 `NUCFIX_INSTALL_TEST=1`；阶段为 `snapshot`、`vendor-stopped`、`patched`、`files`、`service`、`startup`、`vendor-started`、`core-started`、`verified`。注入异常与真实失败走同一回滚路径。

退出码：`0` 成功；`1` 失败（已尝试回滚，预检失败时未写入）；`2` 用法、预检拒绝或无可回滚状态。

## 验收

- `NUCFix.Installer.exe selftest`：50 项，覆盖选项默认值、状态文件往返/损坏/版本（含 `Stage`/`MaxStage`、`.bak` 路径与降级标记）、保存失败时保留主文件与 temp 并可从 temp 回落、启动项字节格式、NSS 任务状态判定、回滚按最远安装阶段取源、旧状态回落 `Stage`、`snapshot` 阶段不跑基线校验、落位规则（创建/复用/拒绝外来 `.bak`/降级消费）、改名对双向识别与目录限定、NSS 边界文案与载荷完整性。
- `tools/p4/p4.ps1`（提权，103 项）：先恢复残留安装并生成独立门禁 T0；对 `snapshot`、`vendor-stopped`、`patched`、`files`、`service`、`startup`、`vendor-started`、`core-started`、`verified` 九个阶段逐一注入失败，断言回滚后 Patcher verify 回到门禁 T0、无 `NUCFixCore`/安装目录/状态/快捷方式、NSS Run/Approved 不变、`UniwillService` 运行且二进制为原厂哈希、无受管 `.bak` 残留；落位夹具验证 `.bak` 创建、重复落位不覆盖、拒绝覆盖外来备份；完整安装并检查服务自动启动、ImagePath 引号、管道连接与 vendor PID、文件/快捷方式/状态、UI 控制页、Core 服务重启后重连、`.bak` 与原厂哈希、状态中的备份记录、安装 T0 不含受管 `.bak`、驱动存储未变、`restore --prune --dry-run` 保留受管 `.bak` 与 `1UniwillConsole.bak`；常规卸载后复核门禁 T0、原厂哈希、`.bak` 清理、无服务/文件/进程/启动项残留；再模拟 T0 损坏：完整 restore 仍退出 2，卸载降级还原二进制、输出 DEGRADED、状态记 `Degraded`/`uninstalled-degraded`、`.bak` 被消费；事件日志无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。门禁另模拟无 `NssStartupGuard`、原生任务 `State=2` 的设备：安装把任务写为 1，卸载恢复到 2，守卫值保持不存在；随后恢复本机的守卫链与 `State=1`。门禁还覆盖**启用态 T0**：snapshot 前把组件翻到启用名，安装 → Core 屏蔽 → 卸载与回滚各一次，断言 T0 记录的是启用名、屏蔽后 `verify` 对改名对走 counterpart 豁免（`console   : blocked (rename pair)`，该项无 `missing`/`extra`/`size`/`hash`）、归一回启用名、字节仍为原厂、无残留；安装态本身有合法 drift（二进制已打补丁、NSS 守卫已删），全量 `verify` 回 match 放在卸载/回滚之后对保存的 T0 复核，保存时 `drivers` 子树随清单一起搬（`verify` 按清单所在目录找导出备份）。夹具 `finally` 无条件把组件恢复成门禁开始的方向，收尾单独断言方向——`Test-Clean` 不看改名对。
- 默认安装路径（不带 `--no-start-ui`）另行验证通过 shell 拉起 `NUCFix.Ui`；门禁使用 `--no-start-ui` 并由门禁自身启动/关闭 UI 做读取验证。

## 边界

- 不做 MSI/MSIX 打包、代码签名、自动更新或静默升级；安装器包需保留到卸载。
- 不改驱动存储、不重装驱动、不修改 `UniwillService` 的失败恢复策略。
- 卸载只恢复 T0 记录的 NSS 启动链（守卫 Run/Approved 与原生任务 State）；安装期间由其他程序新增的 Run 值不在处理范围内。
- 受管 `.bak` 是 T1 降级源：与目标同目录、字节等于补丁规格的原厂哈希，只读不写；`verify` 与 `restore --prune` 按「基名 + 原厂哈希」识别并豁免，卸载成功或降级消费后清理。`1UniwillConsole.bak` 是 T0 内的既有文件，不参与该约定；它与 `UniwillConsole.exe` 构成**受管改名对**（厂商色彩组件的屏蔽/启用态，由 Core 的 `vendorConsole` 写项切换）。T0 采集到哪个名字取决于现场开关态，所以判定对两个方向对称，且**限定同一 `System32\UniwillService` 目录**——厂商包目录下也有同名 `UniwillConsole.exe`，那不是改名对。`verify` 在清单记录的名字缺失但 counterpart 在位且 size+hash 相符时报 `console   : enabled (rename pair)` 或 `console   : blocked (rename pair)` 且不计 drift，`ReportExtraFiles` 对同一对豁免；`restore` 还原后若两个名字同时在位，就删除**不属于清单路径**的那个、归一到清单名并报 `console   : normalized`（dry-run 报 `would normalize`），字节不符则保留并交 `verify` 报偏差；**清单名没落位时不删 counterpart**，报 `console   : kept … (baseline name not in place)`，否则目录里会一个组件名都不剩。`restore --prune` 只在清单名不在位时把 counterpart 当仅存的组件名保留；清单名在位时它是重复项，交给 prune 清掉才能让 `verify` 回 match。这是卸载与回滚能在任意开关态、任意 T0 方向下通过 `verify` 的关键——安装器在 `verify` 非 0 时直接抛异常。改名对只替换目录项名，绝不原地写字节，也不碰 DriverStore 副本（两者共享硬链接，删目录项不毁字节）。
- NSS 主程序的二进制不在备份范围内：`AppUp.IntelNUCSoftwareStudio` 是 WindowsApps MSIX 包，包目录 ACL 受限，安装器不复制、不修改包内文件。「一键备份」的实义是驱动侧文件与服务注册表完整、NSS 身份与启动链可查；NSS 是否安装不影响驱动侧还原，没有 NSS 就是没有，不作异常上报，也不承诺恢复它。
- 受管 `.bak` 的认定只有一处口径：基名命中清单路径，且字节等于该条目的清单哈希。`verify` 的豁免、`restore --prune` 的豁免、`restore --degraded` 的消费三处共用它，所以异内容 `.bak` 既不是降级源（降级还原逐项 skip），也不被 `verify` 豁免（记 `extra` 计 drift）。`--prune` 只在 T0 已通过完整性校验、且已按 T0 还原之后执行，此时 T0 本身就是已验证的退路，删掉一个降级还原本来就不消费的 `.bak` 不减少可用退路。落位层拒绝覆盖异内容 `.bak` 是另一回事：那是不毁别人可能唯一的副本，不是声明我方能消费它。
- 基线的启动项范围由 `Patcher` 的 `StartupScope.IsTrackedName` 单点决定：只跟踪值名命中 `Nss` 前缀、`Uniwill` 或 `NucSoftwareStudio` 的开机自启值；`SnapshotCommand` 写清单、`VerifyCommand` 比现状、`.reg` 导出过滤三处共用这一个判定。安装器若开始管理别的 Run 值名，必须在同一次改动里扩这个名单——否则快照、校验与还原会一致地看不见它，回滚也无从恢复该值。名单之外的第三方自启项既不进基线，也不会被 `restore` 写入或删除。`NUCFixOsd` 刻意留在这个名单之外：它是本项目自己的功能条件自启，随用户开关增删，若纳入基线会让 `verify` 在每次开关屏显时报 drift；它由安装器的卸载/回滚单独删除，不经快照与还原。
- `patcher verify` 不比对 `registry/*.reg` 的内容，这些导出只服务于 `restore`；因此 `HKLM\SOFTWARE\Uniwill` 下随使用与调参变化的值（`Mode`、性能档 `CpuMode_AC`/`CpuMode_DC`、`WhisperMode`、`Custom_ChargeLimit` 等）会被冻进基线，并在每次 `restore` 时整体写回采集当时的值。
- 补丁规格的 `CatchTypes` 必须与生成器支持的集合逐项同序相等（`WebSocketException`、`CommunicationException`、`TimeoutException`、`ObjectDisposedException`），否则 `patcher patch` 拒绝（退出 2），不产生输出文件；生成器不按规格改写 catch 集合。换厂商版本需要不同集合时，必须同时改生成器与规格。
- 回滚只在已经动过厂商侧之后才比对基线：`snapshot` 及更早的阶段直接跳过 `patcher verify`。否则一个读不出的 T0 会让回滚必然失败，状态文件留存后预检永久拒绝安装。
- UI 不设登录自启；Core 服务是开机后台入口。屏显进程是功能条件自启，只在 `keyOsd` 开启时存在，由 UI 增删 `NUCFixOsd` 值并管理进程，安装器只在卸载/回滚时清理。