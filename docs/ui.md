# NUCFix.Ui

三级控制台（一级六格、二级设置/监控、三级性能档位高级设置）：纯代码 WPF（无 XAML、无 MSBuild），通过命名管道消费 Core 快照，并向 Core 发送带整数 `id` 的 `set` 意图；工程不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，不直接接触硬件。

窗口标题为「NUC控制台」，页头副标题按页面切换：一级页「控制台总览」、监控页「监控面板」、设置/占位页「控制台 · 分组名」、性能档位高级设置页「控制台 · 性能档位高级设置」。`NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示它。

## 页面与导航

- 一级页为 3×2 六格：性能、风扇、灯效、快捷开关、显示设置、电池。每格显示标题、态徽标、一行范围摘要与进入/查看。状态来自快照 `catalog` 与 `features`：`ready`（已接管）、`pending`（未接管）、`unsupported`（设备不支持）、`unknown`（目录未知）。本机当前六格全部 `ready`，`pending`、不支持与未知均为 0。
- 只有 `ready` 格进入设置页：性能页提供基准模式、性能配置、被动散热与 NVIDIA Whisper Mode；灯效页提供整灯开关、单区颜色、外接/电池两侧亮度与两侧键盘空闲熄灭；快捷开关页提供 Windows 键锁定与 Fn 锁定；显示设置页提供已保存显示模式选择；电池页提供充电上限与自定义充电上限；风扇页提供三档 AC/DC 风扇模式、实时转速与厂商默认曲线只读表。`pending`/`unsupported`/`unknown` 格进入只读占位页，页面显示原因，不出现控件、不发写请求。
- 快捷开关页只展示已接管的两个键锁；数字键盘与 OSD 仍在目录中标记为未接管，页面显示「本组其余 2 项尚未接管」，不渲染控件。同一键在 Core 内两次写入至少间隔 1 秒。
- 显示设置页只展示「显示模式」一行，选项由快照 `displayModes` 过滤，只显示本机实际保存的模式，标签为中文（标准/游戏/视频/阅读/自定义）；页面显示「本组其余 1 项尚未接管」，亮度、对比度、色温和自定义颜色不渲染。当前模式未知或列表缺失时该行禁用。
- 灯效页只接管键盘灯：整灯开关、单区颜色（红/橙/黄/绿/蓝/紫/粉七个 NSS 标准请求色 + `#RRGGBB` 输入与预览）、外接电源/电池两侧亮度滑块（0–100）与两侧键盘空闲熄灭（不超时、5 秒、30 秒、1 分钟、5 分钟、30 分钟）。页面标出当前电源（插电/离电/未知），厂商服务在电源变化时自动切换对应侧亮度与空闲定时器；两侧可分别设置。颜色、亮度与空闲在键盘灯关闭时仍可暂存与应用，服务不会因此打开开关，页面提示「开启时生效」；空闲定时器不受开关门控，关闭状态下也会写入。颜色只显示用户的选择：优先取 Core 已保存的期望颜色，Core 重启后取启动恢复项，都没有时显示 `—`，不回退 live，也不显示厂商校准后的实际色；颜色行有静态提示「厂商会校准暖色，这里显示你的选择」。厂商服务对暖色 `R>230`、`B<20` 把绿色乘 0.7；Core 直接写请求色、不做逆缩放，回读接受请求色或投影色（如请求 `#FFA500` 时 live 为 `#FF7300`），live 仅用于诊断与门禁。空闲行的非预设值（如 10 秒）显示「10 秒（非预设）」，保持未暂存、不自动改写，用户选六档后应用。开关、颜色、亮度、空闲状态未知时对应行禁用；应用顺序为开启（如需要）→ 颜色 → AC 亮度 → DC 亮度 → AC 空闲 → DC 空闲 → 关闭（如需要）。灯条、机箱灯、逐键颜色、效果模式、速度与方向不在本页。
- 设置页采用暂存后应用：选项只改本地暂存，点「应用更改」才发送。性能页顺序为「关闭基准（如有）→ profile → 被动散热 → Whisper 风量 → Whisper 帧率 → 开启基准（如有）」；profile 确认后等待 3 秒再写后续项。Whisper 风量写入后必须再写目标帧率，因为后端设置风量会把帧率重置为该档默认值。电池页顺序为「充电上限 → 自定义上限」（仅自定义档位）；快捷开关页顺序为「Windows 键锁定 → Fn 锁定」；显示设置页只有一项「显示模式」；风扇页按性能→平衡→省电顺序，为每个有暂存的档位写一条 `profileConfig`。控制服务断连时所有行与应用按钮禁用，已暂存的批次保留，不因发送被拒而清空。
- 性能页的「性能配置」行保留快捷档位选择，并带「配置 ›」进入三级页；三级页标题为「性能档位高级设置」，只编辑各档在外接电源/电池下的电源模式与风扇模式，不切换活动档位，暂存后只写各档 `profileConfig`。三级页「返回性能」回到设置页。
- 基准模式与其他性能项互斥：基准开启时，性能配置、档位选择、被动散热、Whisper 风量与帧率全部锁灰；Whisper 或被动散热开启时不能打开基准，相应行会显示原因。电池页不受基准模式影响。
- 自定义充电上限只在「充电上限」为「自定义」时可用；切到 65%/100% 时该行锁灰、暂存值清除，且不向后端发送自定义上限。该行显示后端存档的自定义上限，不是当前 EC 生效阈值。
- 底栏三格：消息条、恢复默认值、监控面板。监控面板进入二级页；监控页页脚保留刷新，并增加「返回控制台」。
- 消息条显示最新一条状态；点击打开历史浮层，列出本次会话最近 100 条（最新在前、带时间与级别色）。点击浮层外部或离开控制台会关闭。消息只来自真实管道与快照：连接阶段、刷新终态、`lastWrite` 变化与 UI 写入结果；首个快照只记录写入基线，不回放旧写入；重复的 busy/connect 重试不刷屏。

## 性能与电池控件

- 基准模式：开/关。后端不会自行保证互斥，Core 写入口拒绝基准开启时的其他性能写入，也拒绝 Whisper/被动散热开启时打开基准；UI 同步锁灰。
- 性能配置：三档快捷选择；三级页每档一块，按「外接电源 / 电池」两列展示电源模式（性能/平衡/省电）与风扇模式（性能/标准/噪声低）的分段按钮，不提供活动档位切换。dGPU 模式跟随 CPU 模式；电源模式为性能时风扇不能选噪声低，选择噪声低会被强制回到性能。
- 被动散热：开/关。
- NVIDIA Whisper Mode：风扇风量四选一（关闭/平衡/低噪声/更低噪声），目标最低帧率三选一（60/45/30 帧）。风量为关闭时帧率行锁灰；开启/切换风量时自动带默认或当前帧率一起应用。
- 充电上限：65%（`BestBattery`）/ 自定义（`Custom`）/ 100%（`AcMode`）。后端 `SetBatteryMode` 内部按模式写 EC（65/100/存档值），Core 只写模式；`GetBatteryChargingLevel` 返回存档的自定义上限，不是当前 EC 阈值。切到自定义时 UI 用记住的存档值下发 `batteryChargeLimit`，该行在自定义档才可操作。
- 自定义充电上限：70% / 80% / 90%。页面只提供三档；后端存档值不在三档内时只读显示，不自动改写。
- Windows 键锁定：开/关。开启表示屏蔽 Windows 键；写入经 Core 的 `keyWinLock` 白名单回读确认。状态未知或设备不支持时行禁用。
- Fn 锁定：开/关。写入经 Core 的 `keyFnLock` 白名单回读确认。同一键在 Core 内两次写入至少间隔 1 秒，避免厂商服务去抖丢弃第二次写。
- 显示模式：从本机已保存的模式中选择一个；写入经 Core 的 `displayMode` 白名单，Core 调用 `SetDisplayMode` 并通过 `DisplayModeCallback` 的 `Current=true` 回调回读。页面不编辑亮度、对比度、色温或自定义颜色。

## 风扇页

- 页面自上而下四块：电源与转速行、三档风扇模式区、厂商默认曲线只读区、底栏（返回控制台 / 状态 / 应用更改）。副标题为「控制台 · 风扇」，`page` 与 `group` 都是 `fan`。
- 电源与转速行显示当前电源（外接电源/电池/未知，取 `powerPluggedIn` 与 `powerKnown`）与实时转速。转速读 `metrics.Fan.fields` 的 `CpuFanSpeed`/`GpuFanSpeed`（RPM），显示为「风扇转速 CPU <值> / GPU <值> RPM · <年龄>」；两个键都缺失时显示「风扇转速 —」，只有 CPU 有值时不显示 GPU 段。占空字段 `CpuFanDuty`/`GpuFanDuty` 不在本页显示。
- 模式区三行，按性能/平衡/省电排列，每行两个三档分段按钮（外接电源侧与电池侧），标签为性能/标准/噪声低。行值来自快照 `profiles[].ac.fanMode` 与 `profiles[].dc.fanMode`。电源模式为性能（CPU=1）时该侧「噪声低」锁灰，选择会被拒绝并回到当前值，与三级性能配置页同一规则。
- 暂存后应用：每行只暂存风扇列，应用时按性能→平衡→省电顺序为每个有暂存的档位产出一条 `profileConfig`，规范串 `<档位>|<acCpu>|<acFan>|<dcCpu>|<dcFan>` 的 CPU 段从 live `profiles[]` 原样保留，因此本页不会改写电源模式。风扇页没有独立写项，`fanPower` 只是目录 umbrella id。
- 锁灰规则：基准开启、控制服务断连、或 `profiles` 不可用时整页只读（模式行与应用按钮禁用）。断连时已暂存的批次保留；基准开启时暂存清空，因为 Core 写入口会拒绝 `profileConfig`。
- 曲线区三个分段选择器（模式 1/2/3、CPU/GPU、外接电源/电池）加一张 16 行只读表，列为「点 / 升温阈值 °C / 降温阈值 °C / Duty」。数据取快照 `fanCurveDefaults`（12 个表，每表 `up`/`down`/`duty` 各 16 点）。`255` 渲染为 `—`，表示该点无温度阈值；Duty 是 EC 原始值（真机 0–200），不按百分比显示或换算。表格不画曲线图，也不提供编辑。
- 曲线区提示文案：可用时为「曲线编辑受厂商接口限制未接管。Duty 是 EC 原始值，不是百分比；255 表示无温度阈值。」；`fanCurveDefaultsKnown` 为 false 或表数为 0 时为「厂商默认曲线不可用。」，此时不渲染表头与行；已知但所选组合没有数据时为「该组合没有默认曲线数据。」。
- AutomationId：`Fan.Power`、`Fan.Rpm`、`Fan.AcFan.<档位>.<1|2|3>`、`Fan.DcFan.<档位>.<1|2|3>`（档位为 `Performance`/`Balanced`/`BatterySaver`）、`Fan.Curve.Mode.<1|2|3>`、`Fan.Curve.Type.<Cpu|Gpu>`、`Fan.Curve.Side.<AC|DC>`、`Fan.Curve.Row.<0–15>`（行号单元格）、`Fan.Curve.Note`；底栏复用 `SettingsBack`、`SettingsStatus`、`SettingsApply`。
- dump 字段：`fanRowCount`（3）、`fanStaged`、`fanLocked`、`fanRpm`、`fanPower`、`fanCurveDefaultsKnown`、`fanCurveTableCount`（12）、`fanCurveRowCount`（16，不可用时 0）、`fanCurveMode`、`fanCurveType`、`fanCurveSide`、`fanCurveNote`，以及 `fanRows` 列表，每项 `{ label, index, values, changed }`，`values` 为「<acFan>/<dcFan>」。

## 恢复默认值

默认文件 `console-defaults.json`（构建时从 `config\console-defaults.json` 复制到 UI 输出目录）为版本 2，包含性能与电池的全部已接管项（键锁、显示模式与键盘灯不在默认值范围内，恢复默认值不重置用户的键位、显示与灯光偏好）：

```
profileConfig Performance|1|1|1|1
profileConfig Balanced|2|2|2|2
profileConfig BatterySaver|3|3|3|3
profile=Balanced
benchmarkMode=false
passiveCooling=false
whisperMode=Off
whisperFps=60
batteryMode=AcMode
batteryChargeLimit=80
```

确认弹窗列出全部目标值并标注不适用项；确认后逐项发送，失败项继续并汇报，超时或断连则停止并重新读取状态。Whisper 为关闭时跳过 `whisperFps`，充电上限非自定义时跳过 `batteryChargeLimit`，这两项仍保留在文件中供后续启用时使用。文件缺失、版本/条目/值非法或包含本机不支持项时不写硬件。

## 启动

```
src\NUCFix.Ui\bin\NUCFix.Ui.exe
  --pipe <name>        Core 管道名（默认 NUCFix.Core.v1）
  --interval <ms>      快照间隔（200–10000，默认 1000）
  --page <control|monitor>  初始页（默认 control，非法值落 control）
  --defaults <path>    覆盖默认配置文件路径（默认 exe 同目录 console-defaults.json）
  --dump-state <path>  每次快照、导航、消息、写入或状态变化写一份 JSON
  --refresh-once       测试参数（非生产轮询）：首个快照后发送一次 refresh，最多 3 次；之后仅在上一终态为 stale/error、当前快照 connected=true 且 lastError 为空时随下一快照补发，进入 fresh 或达到上限即停止
  --set-once <item>=<value>  测试参数，可重复；首个已连接快照后按参数顺序写入，UI 保持打开
  --selftest [path]    状态分类、消息、目录三态、导航、设置页、性能档位高级设置页、默认值、写请求关联与 JSON 解析自检，可把报告写入文件
```

dump 保留原有 `lastReadUtc`、`lastRefreshOutcome`、`lastRefreshUtc`、`errorSource`、`refreshCount`、`requestError`、`firstMetricValue` 与监控页字段，并包含：

- `page`（`control` / `monitor` / `settings` / `placeholder` / `profileConfig` / `fan`）、`group`（当前分组键，否则空串）、`groupState`（当前分组的态）。
- `tiles`、`tilePending`、`tileReady`、`tileUnsupported`、`tileUnknown`、`catalogItems`、`catalogTakenOver`：一级页计数与目录摘要；本机为 6/0/6/0/0、24/13。
- `keyWinLock`、`keyWinLockKnown`、`keyFnLock`、`keyFnLockKnown`：来自最新快照的键锁值与有效性，缺失时为 false。
- `displayMode`、`displayModeKnown`、`displayModeCount`：来自最新快照的显示模式、有效性与已保存模式数量。
- `keyboardLedsEnabled`、`keyboardLedsEnabledKnown`、`keyboardColor`、`keyboardColorKnown`、`keyboardColorRequested`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardBrightnessKnown`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`、`keyboardIdleTimerKnown`、`keyboardEffect`、`keyboardEffectKnown`、`powerPluggedIn`、`powerKnown`：来自最新快照的键盘灯开关、单区实际颜色（厂商回读）、用户请求色（来自期望状态或启动恢复项）、两侧亮度、两侧空闲秒数、当前效果与 AC 电源状态；`lightingRowCount`（6）、`lightingStaged`、`lightingStagedEnabled`、`lightingStagedColor`、`lightingSelectedColor`、`lightingStagedBrightnessAc`、`lightingStagedBrightnessDc`、`lightingStagedIdleTimerAc`、`lightingStagedIdleTimerDc` 是灯效页的选中值与暂存摘要。
- `profile`、`profiles`、`profileCount`、`whisperFps`、`batteryCharge`：当前档位与配置表。
- `profileConfigRows`、`profileConfigStaged`、`profileConfigLocked`：三级页行数、待应用项数与锁定状态。
- `fanRowCount`、`fanStaged`、`fanLocked`、`fanRpm`、`fanPower`、`fanCurveDefaultsKnown`、`fanCurveTableCount`、`fanCurveRowCount`、`fanCurveMode`、`fanCurveType`、`fanCurveSide`、`fanCurveNote`、`fanRows`：风扇页的模式行数、暂存项数、锁定状态、转速与电源文案、默认曲线有效性与表/行计数、曲线选择器当前值与提示文案，以及逐行 `{ label, index, values, changed }`。
- `desired`、`lastWriteItem`、`lastWriteRequested`、`lastWriteObserved`、`lastWriteConfirmed`、`lastWriteError`、`lastWriteAtUtc`：来自最新快照的期望状态与写终态。
- `messageCount`、`lastMessage`、`lastMessageLevel`（`Ok` / `Wait` / `Error`）：消息条当前状态。
- `defaultsState`（`ready` / `applying` / `done` / `partial` / `failed` / `stopped` / `missing` / `invalid`）、`defaultsEntries`、`defaultsConfirmations`、`lastDefaultsUtc`、`defaultsApplied`、`defaultsFailed`、`defaultsSkipped`、`defaultsLastError`、`defaultsPath`。
- `writeActive`、`writeSource`（`settings` / `defaults` / `set-once`）、`writeState`、`writeTotal`、`writeDone`、`writeConfirmed`、`writeFailed`、`writeLastError`、`writeCurrentItem`。
- `setOnceTotal`、`setOnceDone`、`setOnceConfirmed`、`setOnceFailed`、`setOnceLastError`、`setOnceResults`（逐项 `item`/`requested`/`observed`/`confirmed`/`error`/`timedOut`）。

## 连接与写入

- 单连接订阅 `watch`（`seconds=0`），后台线程读快照；`refresh` 走同一连接的写锁，只请求 Core 重读，不直接接触硬件。
- Core 返回 `busy` 时退避 10 秒；断线按 1/2/4/8/10 秒重连；关闭窗口释放唯一客户端名额。
- 一级页、设置页、性能档位高级设置页与占位页显示期间仍持续消费快照；监控页即使不可见也更新摘要、错误面板、页脚与 dump，切换页面不会暂停订阅。
- `set` 请求带单调递增整数 `id`，客户端维护单飞行的 pending map，超时 10 秒；读线程先按 `id` 路由，再按 `event`/`refresh` 分发，写应答不会被当成 fresh 刷新。超时后清除 pending、重新发送 `refresh`，迟到的同 id 应答忽略；断连立即以 `disconnected` 完成 pending。快照与 `lastWrite` 是最终事实。
- Core 的互斥/依赖错误按中文显示：`benchmark mode is on`、`whisper mode is on`、`passive cooling is on`、`battery mode is not custom`、`whisper mode is off`。这些错误计入写入失败与消息条，不结束订阅。
- 首屏：无快照且管道连接中为「正在连接控制服务」；管道已连但服务未连上且无错误为「正在读取设备状态」；`everConnected=false` 且有 `lastError` 时显示用户可读的故障原因；曾有连接后断开为「设备连接中断，重试中」；`busy` 状态与快照中的 `busy:` 错误均显示「控制服务正忙，稍后重试」，刷新请求在 busy 窗口的本地失败另记 `busy: local`。
- 监控页显示连接状态、服务进程、重连次数、性能配置、基准模式、被动散热、充电上限、NVIDIA Whisper Mode、灯效、功能项、启动恢复、最近问题与全部运行数据；启动恢复只读快照 `restore`，显示无需恢复/等待稳定/等待旧控制台退出/正在恢复 n/m/已完成/部分失败 n/m（带最后错误）；页脚采用「上次读取 / 快照」口径，初始为「上次读取 — · 快照 0 条」；「上次读取」取 Core 的 `lastReadUtc`，`watch` 帧增加「快照 N 条」，后端不可达时上次读取不前进。刷新级错误与 stale 提示显示在「最近问题」，主行为用户可读文案，下方小字显示原始错误名；请求级错误不结束订阅、不触发重连。主行按 请求错误 > 设备错误 > 刷新注记 > 无 排序，dump 的 `errorSource`（`request` / `backend` / `stale` / `none`）用同一套分支，便于验收断言实际来源；`request` 表示 UI 请求级终态，包含未到达 Core 的本地失败。从未读到设备时 stale 文案说明没有可用的历史数据。
- dump 的 `lastRefreshOutcome`（`none` / `fresh` / `stale` / `error`）表示最近一次已到达终态的刷新尝试，`lastRefreshUtc` 是该终态的 ISO 时刻，尚未到达终态时为空串。刷新应答、请求错误与本地发送失败都会更新终态和时刻；刷新成功应答清空 `requestError`，请求错误保留原始错误。`requestError` 与刷新终态不会被 `watch` 快照或 `lastReadUtc` 推进清除。
- `refreshCount` 统计已到达终态的刷新尝试，包含本地发送失败。UI 处于 `busy` 阶段时 `RequestRefresh()` 不发送，记录 `lastRefreshOutcome=error`、`requestError=busy: local`、递增计数、更新 `lastRefreshUtc` 并立即 dump；主行显示「上次刷新失败（HH:mm:ss）：控制服务正忙，稍后重试」，页脚显示「控制服务正忙，刷新未发出」。只有非 busy 的发送失败（`CorePipeClient.Refresh()` 返回 false）记录 `send-failed`，主行显示「控制服务未连接」，页脚显示「控制服务未连接，暂时无法刷新」。两者都未到达 Core，`errorSource=request`。
- 请求错误与 stale 主行使用历史口径，分别带 `上次刷新失败（HH:mm:ss）：…` 与 `上次刷新未读取设备（HH:mm:ss），…` 的终态时刻，一律取 `lastRefreshUtc`，不存在无时刻的兜底文案；后端错误文案不变。只保留最近一次尝试的终态，不保留请求错误、后端错误与 stale 的组合历史，也不提供审计日志。
- 基准模式、被动散热、灯效分别按 `benchmarkModeKnown`、`passiveCoolingKnown`、`auroraEnabledKnown` 判断字段有效性；对应 known 标志为 false 时显示未知值 `—`，字段确认后按值显示 `开` 或 `关`。
- dump 的 `restoreState`、`restoreError`、`restoreTotal`、`restoreDone`、`restoreFailed`、`restorePending`、`restoreAttempts`、`restoreSavedUtc`、`restoreStartedUtc`、`restoreFinishedUtc` 与 `restoreItems` 直接来自快照 `restore`；UI 只展示，不触发回放。

## 消息语义

- 启动后先记录「正在连接控制服务…」；管道进入 `watching` 记「已连接控制服务」，`busy` 记「控制服务正忙，稍后重试」，`disconnected` 记「控制服务断开：原因」，`request-error` 记「刷新请求失败：原因」。busy 后的自动 connecting 重试不重复记录。
- 刷新终态 `fresh` 记「刷新完成」（若后端仍有 `lastError` 则记「刷新完成，部分状态读取失败」），`stale` 记「刷新未读取设备」；本地未发出的刷新按 busy/未连接分别记「控制服务正忙，刷新未发出」与「控制服务未连接，刷新未发出」。
- 快照 `lastWrite.atUtc` 变化时，confirmed 记「写入<项目> 已确认（<值>）」，失败记「写入<项目> 失败：<原因>」；项目与值复用性能配置、Whisper、充电上限与自定义上限的显示名，读回错误显示为回读不一致/回读超时/写入超时等中文。UI 启动后的首个 `lastWrite` 只作为基线，不把启动前的旧写入当成新消息。
- UI 发起的写入按应答记「写入<项目> 已确认」「失败」「超时，正在重新读取状态」或「控制服务未连接」；应用/默认恢复/测试写入结束时再记一条成功/失败汇总。写入应答的快照会同步更新设置页当前值，后续 watch 仍以最新 live 为准。
- 消息历史容量 100；连接阶段的重复心跳与同一 `lastWrite.atUtc` 不重复入列。

## 构建与验收

```
build.cmd
src\NUCFix.Ui\bin\NUCFix.Ui.exe --selftest staging\ui-selftest.txt
tools\p3\launch.ps1     提权全流程：装补丁 → Core/UI 验收 → 还原
```

`p3.ps1` 共 97 项验收：装补丁前校验仓库 baseline/manifest 哈希（`restore --dry-run --stop-service`，不写盘），并直接执行 Core 自检，要求退出码 0、输出含 `selftest: PASS` 且 PASS 数不少于 50（当前 257）。所有 Core 启动都带独立 `--state`，不读写生产状态文件。Core 连接后先停止旧控制台，执行新写项与互斥守卫：`profile`、`profileConfig`、Whisper 类型 + 帧率、Whisper/被动散热开启时拒绝基准、基准开启时拒绝 profile/被动散热/Whisper/性能配置、`batteryChargeLimit` 非自定义拒绝、`Custom` + 90% 写入、`AcMode` 只写模式并保留存档上限，随后按安全顺序恢复原值。风扇段在非活动档位上改 AC 风扇模式，断言回读一致且活动档位不变，随后恢复原表；再断言默认曲线 12 表 × 16 点，且转速在风扇写入与曲线读取前后连续（无停转）。键锁段写入 `keyWinLock`/`keyFnLock` 到相反值，断言应答、live 与状态文件；立即写回 `keyWinLock` 验证 1 秒同键间隔，再恢复 `keyFnLock`。显示段写入与当前不同的已保存模式，断言回调回读、快照 live 与状态文件，再写回原模式。键盘灯段先关闭整灯并断言注册表 `Power=0`，在关闭状态下写入颜色、两侧亮度与两侧空闲并断言 `Power` 仍为 0；再开启并断言 profile/亮度/空闲存活；随后写暖色（默认 `FFA500`，与原始色冲突时取 `FFA600`），断言 live 为投影色、`desired` 仍为请求色，立即重写不再变暗；状态文件记录六项，最后恢复开关、颜色、两侧亮度与两侧空闲。UI `--set-once` 按兼容顺序写 16 项（`profileConfig`、`profile`、`benchmarkMode=false`、`whisperMode`、`whisperFps`、`batteryMode=Custom`、`batteryChargeLimit=90`、`keyWinLock`、`keyFnLock`、`displayMode`、`keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`），断言逐项结果、`desired`、live、profile 表、自定义上限、键锁、显示模式、键盘灯与两侧空闲；同时断言灯效页只显示请求色（`keyboardColorRequested`、`lightingSelectedColor`）且为六行；关闭 UI 后恢复。二进制还原重启服务后会再恢复一次原值并断言服务 PID 不变。启动回放段预置独立状态文件：Core 启动后 20 秒内不写、稳定 30 秒后应用并回读；第 10 秒与重连后第 10 秒各断开一次服务，计时重置且恢复前不写；回放中强杀服务后只继续剩余项且已完成项 attempts 不增加；`state3` 追加两个键锁、显示模式与六项键盘灯并随回放应用（含两侧空闲）；另预置 `keyboardLedsEnabled=false` 与不同颜色/亮度/空闲，断言只应用开关与两侧空闲、颜色/亮度三项 `skipped` 且注册表 `Power=0`，回放结束后恢复空闲原值；基准开启时每项尝试 3 次后整轮 `partial` 且不再重试；打开/关闭 UI 不重复恢复。UI 自检 228 项覆盖初始页脚、历史主行、未连接发送失败的终态/计数/时刻、消息日志与级别、目录三态、设置页暂存/顺序/基准锁/Whisper 依赖/自定义上限灰置与存档值记忆/断连只读与暂存保留、快捷开关页两行键锁/暂存顺序/未知与不支持状态、显示页模式行/暂存/未知、不支持与列表缺失状态、灯效页开关/颜色/两侧亮度/两侧空闲/应用顺序/电源标记/只显示请求色/未知与不支持状态、键锁/显示模式/键盘灯 dump 映射、性能档位高级设置页、风扇页三行模式/CPU=1 锁噪声低/暂存保留 live CPU 段/基准锁与断连保留暂存/转速缺失降级/默认曲线 12 表 × 16 点与不可用文案/曲线选择器/风扇格导航、启动恢复文案、默认值 v2 解析/确认/应用/失败、基准优先的恢复顺序与基准开启时一轮全成功、发送被拒时的序列收尾与下一次写入可用、六格导航与隐藏页快照、set 请求体/id 路由/confirmed/mismatch/timeout/断连/单飞行/迟到应答、dump 不含 `lastRefreshStale`。UI 结构断言要求 `page=control`、六格 0 pending/6 ready/0 unsupported/0 unknown、目录 24/13、灯效页 6 行、风扇页 3 行且逐行 AC/DC 等于门禁开始值、默认曲线 known 且 12 表 × 16 点、转速非空、键锁/显示模式/键盘灯与空闲 known 且值等于门禁开始值、profile 表 3 行、性能档位高级设置页 3 块、消息条有真实后端消息、默认值文件 ready 且 10 条、未发生确认；第二个 UI 的 busy 与接管后仍保持 `page=control`。从一级格进入灯效页与风扇页并截图。其余包括引用表无 `NUCFix.Contracts` 与 `System.ServiceModel`、实时指标且首值非空；真实后端 `--refresh-once` 在 30 秒内等待健康样本，探针 Core 验证 stale/backend、上次读取不前进；另含快照递增、busy 重试、强杀首个 UI 后接管、关闭窗口后 UI 3 秒内退出且 Core 仍可 `status`、还原基线与事件断言。

## 当前边界

- UI 只发送意图：写请求经 Core 的十七项白名单 `set` 执行并回读确认；UI 不引用 Contracts/ServiceModel，不直接接触硬件。
- 六格全部已可用。设备不支持与目录未知的格子不渲染控件，也不发写请求。
- 风扇只接管三档 AC/DC 风扇模式、实时转速与厂商默认曲线只读展示。风扇模式经 `profileConfig` 写入，因此随该键进入 Core 期望状态、启动回放与默认值文件，没有独立写项。曲线编辑、逐点占空写入与自定义曲线仍未接管：厂商 `GetFanCurve`/`SetFanTable` 解引用从未赋值的 AC/DC 曲线表，必然故障；`RestoreFanCurve` 是纯读，Core 每进程只取一次，失败只让曲线区降级为提示文案。风扇页不画曲线图，Duty 按 EC 原始值显示，`255` 显示为 `—`。
- 快捷开关只接管 Windows 键与 Fn 锁定；两键进入 Core 期望状态与启动回放，但不进入默认值文件。数字键盘（KEY85 无数字键盘，写入不生效）与 OSD（无 getter）仍未接管。
- 显示设置只接管已保存模式选择；`displayMode` 进入 Core 期望状态与启动回放，但不进入默认值文件。亮度、对比度、色温、自定义颜色与模式编辑仍未接管。
- 灯效只接管整灯开关、单区单色、两侧亮度与两侧键盘空闲熄灭；六项进入 Core 期望状态与启动回放，但不进入默认值文件。灯条、机箱灯、逐键颜色、效果模式、速度与方向仍未接管。开关为关闭时，启动回放只应用关闭与空闲，不应用颜色/亮度，避免原版 NSS 的重启回开问题；空闲定时器不会被开关门控。厂商校准暖色时，页面只显示用户请求色，实际 live 只出现在快照与 dump；物理空闲熄灭由厂商 console/EC 执行，门禁只验证设置、profile 与注册表回读。
- 基准模式互斥由 UI 锁灰与 Core 写入口双层保证；Whisper 风量切换会重置后端帧率，UI 按「先风量、后帧率」发送。
- 充电上限预设与自定义上限已接入；跨进程期望状态由 Core 的版本化文件保存并在连接稳定 30 秒后回放，UI 只显示监控页的启动恢复状态，不触发回放。
- `desired` 会保留最后确认的 `whisperFps` 与 `batteryChargeLimit`，即使当前 Whisper 关闭或充电上限不是自定义；跨进程回放集由 Core 状态文件保存，电池项由厂商服务按注册表重放，不进入 Core 启动回放，其余恢复逻辑必须按当前模式判断是否适用。
- P4 安装器创建开始菜单快捷方式，并在安装结束时通过 shell 拉起 UI；UI 不设登录自启，后台由 `NUCFixCore` 服务承担。
