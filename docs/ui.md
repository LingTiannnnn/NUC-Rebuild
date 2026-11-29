# NUCFix.Ui

三级控制台（一级六格、二级设置/监控、三级性能档位高级设置）：纯代码 WPF（无 XAML、无 MSBuild），通过命名管道消费 Core 快照，并向 Core 发送带整数 `id` 的 `set` 意图；工程不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，不直接接触硬件。

窗口标题为「NUC控制台」，页头副标题按页面切换：一级页「控制台总览」、监控页「监控面板」、设置/占位页「控制台 · 分组名」、性能档位高级设置页「控制台 · 性能档位高级设置」。`NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示它。

## 页面与导航

- 一级页为 3×2 六格：性能、风扇、灯效、快捷开关、显示设置、电池。每格显示标题、态徽标、一行范围摘要与进入/查看。状态来自快照 `catalog` 与 `features`：`ready`（已接管）、`pending`（未接管）、`unsupported`（设备不支持）、`unknown`（目录未知）。本机当前六格全部 `ready`，`pending`、不支持与未知均为 0。
- 只有 `ready` 格进入设置页：性能页提供狂暴模式、性能配置、被动散热与 NVIDIA Whisper Mode；灯效页提供键盘灯整灯开关、单区颜色、外接/电池两侧亮度与两侧键盘空闲熄灭，以及光条 AC/DC 开关、三通道单色、全局呼吸与两侧空闲熄灭；快捷开关页提供 Windows 键开关、Fn 锁定、数字键盘、屏显提示（OSD）与全屏吐司偏好；显示设置页提供厂商色彩组件的屏蔽/启用、显示色彩管理开关、已保存显示模式选择与五个模式的全量色彩编辑；电池页提供充电上限与自定义充电上限；风扇页提供三档 AC/DC 风扇模式、实时转速与厂商默认曲线只读表。`pending`/`unsupported`/`unknown` 格进入只读占位页，页面显示原因，不出现控件、不发写请求。
- 快捷开关页共 8 行：Windows 键、Fn 锁定、屏显提示（OSD）、数字键盘、全屏时显示吐司、全局快捷键、切档快捷键、狂暴模式快捷键。前三行是 Core 写项，本组厂商项已全部接管，不再显示「本组其余 N 项尚未接管」；后五行是 UI 本地效果（数字键盘写系统 NumLock，其余四项写 `HKCU\Software\NUCFix` 的 `OsdShowInFullscreen`、`HotkeyEnabled`、`HotkeyProfileNext`、`HotkeyBenchmark`），随「应用更改」生效但不进 Core 写队列。`HotkeyEnabled` 缺失视为开，两个绑定缺失或非法时回退默认 `Ctrl+Shift+Alt+K` 与 `Ctrl+Shift+Alt+L`。绑定行是录入框而不是分段按钮：点击后按下组合键即录入，Esc 保留原值，Backspace 清空；录入时先查与另一个绑定的内部冲突，再查系统保留组合，最后用一次试注册探测外部占用，失败且等于本机当前绑定时视为自己的屏显进程占着、不算冲突。两个键锁在同一键的两次写入之间至少间隔 1 秒；OSD 标志不是 EC 键位，不受该去抖约束。数字键盘行开＝87 键改键区出数字，它写的是系统 NumLock toggle 而不是厂商标志，因此不依赖后端连接、也不进期望状态。充电速率不在能力目录内（厂商没有实现），因此既不渲染控件也不显示为待接管。
- 显示设置是独立页 `DisplayPage`（一级格「显示设置」直接进入，不再走设置页），六个分区：厂商色彩组件（屏蔽/启用）、显示色彩管理（开/关）、显示模式（活动模式选择）、编辑目标模式选择器（可与活动模式不同）、该模式的亮度 AC/DC、对比度、色温与 RGB 三通道滑条加数值与色块预览、恢复默认按钮。模式与编辑选择器的选项都由快照 `displayModes` 过滤，只显示本机实际保存的模式，标签为中文（标准/游戏/视频/阅读/自定义）。滑条范围：亮度/对比度 0–100、色温 4000–10000 步长 100、RGB 0–255；色温范围是产品决定而非厂商契约。恢复默认走 `ConfirmDialog`，确认后才暂存 `displayModeRecover` 并清掉该模式的字段暂存。厂商色彩组件行下文案按 `vendorConsoleRunning` 区分：屏蔽态「已屏蔽，厂商色彩管理不生效」，启用但无进程「已启用，下次登录后才会生效」，启用且有进程「已启用并运行中」。页面摘要明说编辑只改厂商存档、物理效果要等下次登录。断连时整页只读、暂存保留；管理开关未知或无 saved 模式时对应分区锁灰。页面顶部另有一行效果状态，按 locked（断连／无 saved 模式／管理未知）> unknown（组件未知）> blocked（组件屏蔽）> management-off（管理关闭）> enabled-idle（启用无进程）> active 的优先级取一个态，只说明编辑何时生效，不改变可用性：色彩编辑与恢复默认在屏蔽态与管理关闭态同样可用，只有断连、无 saved 模式或管理未知才锁。状态随每个快照更新，切换状态、导航离开再回来都不清空已暂存的配置与恢复标记。
- 显示页 AutomationId：`Display.EffectState`（效果状态行）、`Display.VendorConsole.true|false`、`Display.Management.true|false`、`Display.Mode.<模式>`、`Display.EditMode.<模式>`、`Display.BrightnessAc`、`Display.BrightnessDc`、`Display.Contrast`、`Display.ColorTemp`、`Display.Color.R|G|B`（滑条）、`Display.Recover`；底栏复用 `SettingsBack`、`SettingsStatus`、`SettingsApply`。分区键顺序为 `console`、`management`、`mode`、`edit`、`color`、`recover`，`displayRowCount` 即该顺序的长度。
- 灯效页分「键盘灯」与「光条」两个分区。键盘灯分区接管整灯开关、单区颜色（红/橙/黄/绿/蓝/紫/粉七个 NSS 标准请求色 + `#RRGGBB` 输入与预览）、外接电源/电池两侧亮度滑块（0–100）与两侧键盘空闲熄灭（不超时、5 秒、30 秒、1 分钟、5 分钟、30 分钟）。页面标出当前电源（插电/离电/未知），厂商服务在电源变化时自动切换对应侧亮度与空闲定时器；两侧可分别设置。颜色、亮度与空闲在键盘灯关闭时仍可暂存与应用，服务不会因此打开开关，页面提示「开启时生效」；空闲定时器不受开关门控，关闭状态下也会写入。颜色只显示用户的选择：优先取 Core 已保存的期望颜色，Core 重启后取启动恢复项，都没有时显示 `—`，不回退 live，也不显示厂商校准后的实际色；颜色行有静态提示「厂商会校准暖色，这里显示你的选择」。厂商服务对暖色 `R>230`、`B<20` 把绿色乘 0.7；Core 直接写请求色、不做逆缩放，回读接受请求色或投影色（如请求 `#FFA500` 时 live 为 `#FF7300`），live 仅用于诊断与门禁。空闲行的非预设值（如 10 秒）显示「10 秒（非预设）」，保持未暂存、不自动改写，用户选六档后应用。开关、颜色、亮度、空闲状态未知时对应行禁用；应用顺序为开启（如需要）→ 颜色 → AC 亮度 → DC 亮度 → AC 空闲 → DC 空闲 → 关闭（如需要）。机箱灯、逐键颜色、效果模式、速度与方向不在本页。
- 光条分区共 7 行：外接电源/电池各一个开关行、各一个颜色行（R/G/B 三个 0–100 滑条 + 数值 + 色块预览）、一个全局呼吸开关行、两侧空闲熄灭行（与键盘相同的六档）。光条档位是厂商 EC 的 `0`–`100` 三通道值，不是 `#RRGGBB`：厂商 NSS 的 hex 往返本身有损，本页直接暴露档位，回读逐值相等，色块只按 `档位×255/100` 做显示换算。开关行是派生控件而非独立写项——live 颜色非 `0|0|0` 即「开」，关闭暂存 `0|0|0`，开启暂存 Core 记忆的上次非零颜色（快照 `lightbarLastColorAc/Dc`），无记忆时用白色 `100|100|100`（与厂商 NSS 的还原默认一致）；开关行与颜色行共享同一侧暂存，所以同侧只发一条 `lightbarColorAc/Dc`。该记忆只存在于 Core 进程内，Core 重启后丢失并回退白色。颜色行显示 `R100 G0 B0 · Monocolor` 与生效侧标记；厂商 Effect 不是 `Monocolor` 时提示「厂商当前为彩虹效果，应用后改为单色」，不锁灰——写入即把该侧接管为单色，另一侧原样保留。光条行的可用性由目录项 `lightbarSingleColor` 单独判定（灯效格 `ready` 只要求键盘或光条之一被设备支持），不支持时只有光条 7 行锁灰并标注「本机不支持光条控制」，键盘 6 行不受影响。光条段应用顺序为 AC 颜色 → DC 颜色 → 呼吸 → AC 空闲 → DC 空闲，排在键盘段之后。AutomationId 为 `Setting.lightbarEnabledAc.true|false`、`Setting.lightbarEnabledDc.true|false`、`Setting.lightbarColorAc.R|G|B`（滑条）与 `.R.Value|.G.Value|.B.Value`、`.Preview`（DC 同形）、`Setting.lightbarBreathing.true|false`、`Setting.lightbarIdleTimerAc.<秒>`、`Setting.lightbarIdleTimerDc.<秒>`，分区标题为 `Lighting.Section.键盘灯` 与 `Lighting.Section.光条`。
- 设置页采用暂存后应用：选项只改本地暂存，点「应用更改」才发送。性能页顺序为「关闭狂暴（如有）→ profile → 被动散热 → Whisper 风量 → Whisper 帧率 → 开启狂暴（如有）」；profile 确认后等待 3 秒再写后续项。Whisper 风量写入后必须再写目标帧率，因为后端设置风量会把帧率重置为该档默认值。电池页顺序为「充电上限 → 自定义上限」（仅自定义档位）；快捷开关页顺序为「Windows 键 → Fn 锁定 → 屏显提示」（全屏偏好在写序列结束后落注册表，无 Core 更改时直接应用）；显示页顺序为「厂商色彩组件 → 色彩管理 → 显示模式 → 各暂存模式的 `displayModeConfig` → 恢复默认」；风扇页按性能→平衡→省电顺序，为每个有暂存的档位写一条 `profileConfig`；灯效页在键盘段之后按光条 AC 颜色 → DC 颜色 → 呼吸 → AC 空闲 → DC 空闲 追加。控制服务断连时所有行与应用按钮禁用，已暂存的批次保留，不因发送被拒而清空。
- 性能页的「性能配置」行保留快捷档位选择，并带「配置 ›」进入三级页；三级页标题为「性能档位高级设置」，只编辑各档在外接电源/电池下的电源模式与风扇模式，不切换活动档位，暂存后只写各档 `profileConfig`。三级页「返回性能」回到设置页。
- 狂暴模式与其他性能项互斥：狂暴开启时，性能配置、档位选择、被动散热、Whisper 风量与帧率全部锁灰；Whisper 或被动散热开启时不能打开狂暴，相应行会显示原因。电池页不受狂暴模式影响。
- 自定义充电上限只在「充电上限」为「自定义」时可用；切到 65%/100% 时该行锁灰、暂存值清除，且不向后端发送自定义上限。该行显示后端存档的自定义上限，不是当前 EC 生效阈值。
- 底栏三格：消息条、恢复默认值、监控面板。监控面板进入二级页；监控页页脚保留刷新，并增加「返回控制台」。
- 消息条显示最新一条状态；点击打开历史浮层，列出本次会话最近 100 条（最新在前、带时间与级别色）。点击浮层外部或离开控制台会关闭。消息只来自真实管道与快照：连接阶段、刷新终态、`lastWrite` 变化与 UI 写入结果；首个快照只记录写入基线，不回放旧写入；重复的 busy/connect 重试不刷屏。

## 性能与电池控件

- 狂暴模式：开/关。后端不会自行保证互斥，Core 写入口拒绝狂暴开启时的其他性能写入，也拒绝 Whisper/被动散热开启时打开狂暴；UI 同步锁灰。
- 性能配置：三档快捷选择；三级页每档一块，按「外接电源 / 电池」两列展示电源模式（性能/平衡/省电）与风扇模式（性能/标准/噪声低）的分段按钮，不提供活动档位切换。dGPU 模式跟随 CPU 模式；电源模式为性能时风扇不能选噪声低，选择噪声低会被强制回到性能。
- 被动散热：开/关。
- NVIDIA Whisper Mode：风扇风量四选一（关闭/平衡/低噪声/更低噪声），目标最低帧率三选一（60/45/30 帧）。风量为关闭时帧率行锁灰；开启/切换风量时自动带默认或当前帧率一起应用。
- 充电上限：65%（`BestBattery`）/ 自定义（`Custom`）/ 100%（`AcMode`）。后端 `SetBatteryMode` 内部按模式写 EC（65/100/存档值），Core 只写模式；`GetBatteryChargingLevel` 返回存档的自定义上限，不是当前 EC 阈值。切到自定义时 UI 用记住的存档值下发 `batteryChargeLimit`，该行在自定义档才可操作。
- 自定义充电上限：70% / 80% / 90%。页面只提供三档；后端存档值不在三档内时只读显示，不自动改写。
- Windows 键：开/关。开表示 Windows 键可正常触发，关表示屏蔽；vendor 写项是 `keyWinLock`，显示与写值反转（开→`keyWinLock=false`），写入经 Core 白名单回读确认。状态未知或设备不支持时行禁用。吐司文案仍描述锁定态（「Win 键已锁定/已解锁」）。
- 全屏时显示吐司：开/关。UI 本地偏好，写 `HKCU\Software\NUCFix\OsdShowInFullscreen`；屏显进程每次渲染前读该值，为 0 且前景窗口覆盖整个显示器矩形（排除桌面与 shell 窗口）时跳过吐司。默认关。判定取的是**吐司所在那块屏**：Win32 的主显示器恒包含原点 (0,0)、显示器之间不重叠，所以按 (0,0) 取屏与按主屏工作区定位吐司永远是同一块屏，副屏在左上时虚拟屏幕出现负坐标也不改变这一点。
- Fn 锁定：开/关。写入经 Core 的 `keyFnLock` 白名单回读确认。同一键在 Core 内两次写入至少间隔 1 秒，避免厂商服务去抖丢弃第二次写。
- 数字键盘：开/关。开＝87 键改键区出数字。这一行是 UI 本地效果：读系统 `GetKeyState(VK_NUMLOCK)` 的 toggle，应用时若当前态与目标态不同就模拟一次 `VK_NUMLOCK` 按键（toggle 键没有「设为某值」的 API）。厂商的 `EnableKey(NumPad)` 在本机不改硬件键态——服务接受并由回调确认，原厂控制台自己的开关同样无效——所以不走 Core 写项，也不进期望状态与启动回放；系统 toggle 本身就是持久态。Core 是 LocalSystem 服务、跑在 session 0，读不到也改不了用户会话的键态，这是该行必须由 UI 承担的原因。吐司只在按物理 Fn+NumLock 组合时出现，文案「数字键盘 开/关」同样取系统 toggle（厂商上报的 status 恒 0 不可信，厂商事件仅作触发）；从 UI 写该行不弹吐司，因为厂商对 WCF 写不上报。
- 屏显提示（OSD）：开/关。写入经 Core 的 `keyOsd` 白名单，回读厂商注册表 `OSD\Enable`。这是一个贯穿两层的开关：开＝厂商上报 EC 码＝本项目渲染屏显，关＝不上报＝不渲染。厂商服务端只上报不渲染（原本由 NSS 画面，本安装已禁用 NSS 自启），所以屏显由独立进程 `NUCFix.Osd.exe` 承担：置顶、不抢焦点、不接收点击的无边框小面板，工作区底部居中、任务栏之上，约 1.5 秒自动隐藏，新事件重置计时。它同时承载全局热键，所以自启条件是「屏显开 或 热键开」，热键默认开因而实际常驻；关掉屏显只关渲染，不结束进程，只有两者都关才退出。它经 Core 的第二条管道 `NUCFix.Osd.v1` 取事件并回送热键意图（`{"event":"intent","item":"profileNext"|"benchmarkToggle"}`），不连厂商服务；管道在退避预算内始终不可达即自行退出，由 UI 的监督在冷却后重拉。热键用 message-only 窗口注册，不建可见窗口、不抢焦点；绑定每秒轮询注册表，变化即重注册，注册失败则每秒只重试失败的那个绑定（已持有的键不重注册，否则每秒给它开一个丢按键窗口），结果变化才写 `%LOCALAPPDATA%\NUCFix\hotkeys.log`。吐司文案按段着色：三档性能（高性能/均衡/省电）整串加粗，色分别为 `#6AC7E5`/白/`#00B260`；「狂暴模式」整串 `#E74856` 加粗；开关类与电源只染尾部状态词，开/已开启/已解锁/已连接用 `#6AC7E5`，关/已关闭/已锁定/已断开用 `#E74856`，其余字符白色；键盘亮度三档与未知文案保持白色。着色由 `OsdText.Segment` 决定，文案仍由 `OsdCodes` 拥有，面板尺寸与字号不变。面板底色 `0x22,0x26,0x2E`、alpha `0xCE`。开启该标志同时打开厂商侧 OSD：厂商的 NSS 仍在运行时，它会为自己的 OSD 弹一个浮层，与本项目渲染器各自独立、互不干扰，因此同一次按键会看到两个浮层。热键是系统级消费，意图发不到 Core 时渲染器自己弹「控制服务已断开」（前缀白、尾词「已断开」红），否则按键被吃掉却没有任何反馈；屏显关时不弹这条，与「关屏显只关渲染」一致。
- 屏显进程的自启键由 UI 管理，不是登录自启：观察到 `keyOsd` 为 true 时写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NUCFixOsd`（指向安装目录的 `NUCFix.Osd.exe`）并立刻拉起，为 false 时删该值并结束进程。值名固定、只操作自己的 hive，不碰其它自启项；进程按映像路径匹配，不只按进程名，避免结束无关进程。标志可能不经 UI 写入而变化（启动回放、厂商自己的控制台），所以每次快照都按观察到的标志对账，而不是只按最后一次点击。渲染器也可能自行退出（Core 重启后推来未知帧、退避预算耗尽），所以对账同时看进程：标志为开而进程不在时重新拉起，带 10 秒冷却避免每个快照都抢进程；标志为关而进程或 Run 值仍在时清理；标志未知时不动作。安装器只负责卸载时清理这条值与进程。
- 显示模式：从本机已保存的模式中选择一个；写入经 Core 的 `displayMode` 白名单，Core 调用 `SetDisplayMode` 并通过 `DisplayModeCallback` 的 `Current=true` 回调回读。该行在显示页，与色彩编辑同页但互不影响：编辑非活动模式不会切换活动模式。
- 显示色彩编辑：`displayModeConfig` 的规范串是 `<模式>|<亮度AC>|<亮度DC>|<对比度>|<色温>|<R>|<G>|<B>`，Core 按类型在厂商已保存表里找到真实 `Index` 后读改写，回读比对整条七字段而不依赖回调（编辑非活动模式时 `Current=false`）。回放键按模式分开（`displayModeConfig.<模式>`）。`displayModeRecover` 值为模式名，Core 先校验索引存在再调厂商恢复（厂商对不存在的索引不判空会崩），回读要求厂商表与注册表 `Color<index>` 逐值一致；它是瞬时项，不进期望状态也不回放，否则每次启动都会抹掉用户编辑。
- 显示色彩管理：`displayModeManagement` 布尔，Core 调 `EnableDisplayModeManagement`，回读注册表 `Display\DisplayColor\ModeEnable`（无 WCF getter）。关闭时厂商改用 `StdMode` 套用。该项进期望状态与回放，排在各模式配置之前。
- 厂商色彩组件：`vendorConsole` 布尔，`true`＝`UniwillConsole.exe` 在位（启用），`false`＝改名为 `1UniwillConsole.bak`（屏蔽）。入参只有布尔，目录与名字全部来自共用落位知识，改名前后都校验原厂哈希。屏蔽是改名后立即按映像路径结束该进程（预算 2 秒，未退出则写失败）；启用只改名，本次会话不会有进程，要等厂商服务下次启动或会话切换才拉起。该项不进期望状态也不回放：文件名本身就是持久态。

## 风扇页

- 页面自上而下四块：电源与转速行、三档风扇模式区、厂商默认曲线只读区、底栏（返回控制台 / 状态 / 应用更改）。副标题为「控制台 · 风扇」，`page` 与 `group` 都是 `fan`。
- 电源与转速行显示当前电源（外接电源/电池/未知，取 `powerPluggedIn` 与 `powerKnown`）与实时转速。转速读 `metrics.Fan.fields` 的 `CpuFanSpeed`/`GpuFanSpeed`（RPM），显示为「风扇转速 CPU <值> / GPU <值> RPM · <年龄>」；两个键都缺失时显示「风扇转速 —」，只有 CPU 有值时不显示 GPU 段。占空字段 `CpuFanDuty`/`GpuFanDuty` 不在本页显示。
- 模式区三行，按性能/平衡/省电排列，每行两个三档分段按钮（外接电源侧与电池侧），标签为性能/标准/噪声低。行值来自快照 `profiles[].ac.fanMode` 与 `profiles[].dc.fanMode`。电源模式为性能（CPU=1）时该侧「噪声低」锁灰，选择会被拒绝并回到当前值，与三级性能配置页同一规则。
- 暂存后应用：每行只暂存风扇列，应用时按性能→平衡→省电顺序为每个有暂存的档位产出一条 `profileConfig`，规范串 `<档位>|<acCpu>|<acFan>|<dcCpu>|<dcFan>` 的 CPU 段从 live `profiles[]` 原样保留，因此本页不会改写电源模式。风扇页没有独立写项，`fanPower` 只是目录 umbrella id。
- 锁灰规则：狂暴开启、控制服务断连、或 `profiles` 不可用时整页只读（模式行与应用按钮禁用）。断连时已暂存的批次保留；狂暴开启时暂存清空，因为 Core 写入口会拒绝 `profileConfig`。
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

- `page`（`control` / `monitor` / `settings` / `placeholder` / `profileConfig` / `lighting` / `fan` / `display`）、`group`（当前分组键，否则空串）、`groupState`（当前分组的态）。
- `tiles`、`tilePending`、`tileReady`、`tileUnsupported`、`tileUnknown`、`catalogItems`、`catalogTakenOver`：一级页计数与目录摘要；本机为 6/0/6/0/0、23/17。
- `keyWinLock`、`keyWinLockKnown`、`keyFnLock`、`keyFnLockKnown`：来自最新快照的键锁值与有效性，缺失时为 false。
- `keyOsd`、`keyOsdKnown`、`osdSeq`、`osdType`、`osdStatus`：来自最新快照的屏显开关、有效性、事件序号与最后一个 EC 码的类型/原始 status。`osdRunKeyPresent`、`osdProcessRunning`、`osdSyncError` 是 UI 自己管理的条件自启键与屏显进程状态，以及最近一次对账失败的原因（成功为空串）。`shortcutRowCount` 是快捷开关页当前渲染的行数（8），不在该页时为 0。`osdShowInFullscreen` 是全屏吐司偏好的当前注册表值（缺失为 false）。`vendorConsoleEnabled`、`vendorConsoleKnown`、`vendorConsoleRunning` 来自最新快照的厂商色彩组件开关、有效性与进程态；`displayRowCount` 是显示页当前渲染的分区数（6），不在该页时为 0。
- `displayMode`、`displayModeKnown`、`displayModeCount`：来自最新快照的显示模式、有效性与已保存模式数量。
- `displayStaged`、`displayStagedFields`、`displayLocked`、`displayEditMode`：显示页的暂存项数、逐字段暂存摘要（按应用顺序的 `{ item, value }` 列表，`value` 是规范串）、整页锁定状态与当前编辑目标模式。`displayManagement`、`displayManagementKnown`、`displayVendorConsole`、`displayVendorConsoleRunning` 是色彩管理开关与有效性、厂商色彩组件开关与进程态在显示页的映射。`displayEffectState`（`locked`/`unknown`/`blocked`/`management-off`/`enabled-idle`/`active`）与 `displayEffectText` 是效果状态行的枚举与文案。
- `keyboardLedsEnabled`、`keyboardLedsEnabledKnown`、`keyboardColor`、`keyboardColorKnown`、`keyboardColorRequested`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardBrightnessKnown`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`、`keyboardIdleTimerKnown`、`keyboardEffect`、`keyboardEffectKnown`、`powerPluggedIn`、`powerKnown`：来自最新快照的键盘灯开关、单区实际颜色（厂商回读）、用户请求色（来自期望状态或启动恢复项）、两侧亮度、两侧空闲秒数、当前效果与 AC 电源状态；`lightingRowCount`（13）、`lightingStaged`、`lightingStagedEnabled`、`lightingStagedColor`、`lightingSelectedColor`、`lightingStagedBrightnessAc`、`lightingStagedBrightnessDc`、`lightingStagedIdleTimerAc`、`lightingStagedIdleTimerDc` 是灯效页键盘分区的选中值与暂存摘要。
- `lightbarColorAc`、`lightbarColorDc`、`lightbarEffectAc`、`lightbarEffectDc`、`lightbarBreathing`、`lightbarProfileKnown`、`lightbarIdleTimerAc`、`lightbarIdleTimerDc`、`lightbarIdleTimerKnown`、`lightbarLastColorAc`、`lightbarLastColorDc`：来自最新快照的光条两侧档位串、两侧效果名、呼吸开关、profile 与空闲有效性，以及开关行的还原记忆；`lightbarSwitchAc`、`lightbarSwitchDc` 是 UI 由 live 颜色派生的开关态（`true`/`false`/空串），`lightingStagedLightbarColorAc`、`lightingStagedLightbarColorDc`、`lightingStagedLightbarBreathing`、`lightingStagedLightbarIdleTimerAc`、`lightingStagedLightbarIdleTimerDc` 是光条分区的暂存摘要。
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
- 监控页显示连接状态、服务进程、重连次数、性能配置、狂暴模式、被动散热、充电上限、NVIDIA Whisper Mode、灯效、功能项、启动恢复、最近问题与全部运行数据；启动恢复只读快照 `restore`，显示无需恢复/等待稳定/等待旧控制台退出/正在恢复 n/m/已完成/部分失败 n/m（带最后错误）；页脚采用「上次读取 / 快照」口径，初始为「上次读取 — · 快照 0 条」；「上次读取」取 Core 的 `lastReadUtc`，`watch` 帧增加「快照 N 条」，后端不可达时上次读取不前进。刷新级错误与 stale 提示显示在「最近问题」，主行为用户可读文案，下方小字显示原始错误名；请求级错误不结束订阅、不触发重连。主行按 请求错误 > 设备错误 > 刷新注记 > 无 排序，dump 的 `errorSource`（`request` / `backend` / `stale` / `none`）用同一套分支，便于验收断言实际来源；`request` 表示 UI 请求级终态，包含未到达 Core 的本地失败。从未读到设备时 stale 文案说明没有可用的历史数据。
- dump 的 `lastRefreshOutcome`（`none` / `fresh` / `stale` / `error`）表示最近一次已到达终态的刷新尝试，`lastRefreshUtc` 是该终态的 ISO 时刻，尚未到达终态时为空串。刷新应答、请求错误与本地发送失败都会更新终态和时刻；刷新成功应答清空 `requestError`，请求错误保留原始错误。`requestError` 与刷新终态不会被 `watch` 快照或 `lastReadUtc` 推进清除。
- `refreshCount` 统计已到达终态的刷新尝试，包含本地发送失败。UI 处于 `busy` 阶段时 `RequestRefresh()` 不发送，记录 `lastRefreshOutcome=error`、`requestError=busy: local`、递增计数、更新 `lastRefreshUtc` 并立即 dump；主行显示「上次刷新失败（HH:mm:ss）：控制服务正忙，稍后重试」，页脚显示「控制服务正忙，刷新未发出」。只有非 busy 的发送失败（`CorePipeClient.Refresh()` 返回 false）记录 `send-failed`，主行显示「控制服务未连接」，页脚显示「控制服务未连接，暂时无法刷新」。两者都未到达 Core，`errorSource=request`。
- 请求错误与 stale 主行使用历史口径，分别带 `上次刷新失败（HH:mm:ss）：…` 与 `上次刷新未读取设备（HH:mm:ss），…` 的终态时刻，一律取 `lastRefreshUtc`，不存在无时刻的兜底文案；后端错误文案不变。只保留最近一次尝试的终态，不保留请求错误、后端错误与 stale 的组合历史，也不提供审计日志。
- 狂暴模式、被动散热、灯效分别按 `benchmarkModeKnown`、`passiveCoolingKnown`、`auroraEnabledKnown` 判断字段有效性；对应 known 标志为 false 时显示未知值 `—`，字段确认后按值显示 `开` 或 `关`。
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

`p3.ps1` 共 136 项验收：装补丁前校验仓库 baseline/manifest 哈希（`restore --dry-run --stop-service`，不写盘），并直接执行 Core 自检，要求退出码 0、输出含 `selftest: PASS` 且 PASS 数不少于 50（当前 368）；屏显进程是 GUI 子系统，其自检经 `Start-Process` 重定向 stdout 执行，要求退出码 0、输出含 `osd selftest: PASS` 且 PASS 数不少于 20（当前 87）。所有 Core 启动都带独立 `--state`，不读写生产状态文件。Core 连接后先停止旧控制台，执行新写项与互斥守卫：`profile`、`profileConfig`、Whisper 类型 + 帧率、Whisper/被动散热开启时拒绝狂暴、狂暴开启时拒绝 profile/被动散热/Whisper/性能配置、`batteryChargeLimit` 非自定义拒绝、`Custom` + 90% 写入、`AcMode` 只写模式并保留存档上限，随后按安全顺序恢复原值。风扇段在非活动档位上改 AC 风扇模式，断言回读一致且活动档位不变，随后恢复原表；再断言默认曲线 12 表 × 16 点，且转速在风扇写入与曲线读取前后连续（无停转）。键锁段写入 `keyWinLock`/`keyFnLock` 到相反值，断言应答、live 与状态文件；立即写回 `keyWinLock` 验证 1 秒同键间隔，再恢复 `keyFnLock`。屏显段写入 `keyOsd=true`，断言 live、注册表 `OSD\Enable=1` 与状态文件；在开启态写一次相反的 `keyFnLock`，断言 `osdSeq` 递增且 `osdType=FnLock`，再写回；随后 `keyOsd=false`，断言 `Enable=0`，同样写一次 `keyFnLock` 断言 `osdSeq` 不递增；最后恢复 `keyOsd` 原值并断言注册表逐值相等。厂商色彩组件段先断言改名对字节等于基线原厂哈希且处于确定态，写 `vendorConsole=false` 断言只有屏蔽名在位、无该进程、哈希不变；写 `true` 断言名字互换、哈希不变、**本次会话仍无进程**（启用只改名，厂商服务等下次登录才拉起）、快照 known 且 running=false、状态文件不含 `vendorConsole`；再写回 `false` 并断言回到门禁开始的改名态；随后在 Core 背后把屏蔽名改成启用名再改回，仅凭 watch 帧断言快照两次在 12 秒内跟随（无 set、无 refresh）。显示段写入与当前不同的已保存模式，断言回调回读、快照 live 与状态文件，再写回原模式。色彩编辑段对每个已保存模式写同一组范围内参数（`<模式>|40|55|60|6000|120|130|140`），断言应答、`GetSavedDisplayModes` 整条七字段与注册表 `Color<index>` 逐值相等，并断言其余模式保持各自上一次确认后的值（隔离期望表随写入推进，不是循环前的原值）、编辑非活动模式时活动模式不变；随后逐模式 `displayModeRecover`，断言回到取证记录的出厂值；再翻 `displayModeManagement`，断言注册表 `ModeEnable` 与快照 live 跟随；未知模式名 `NoSuchMode` 在规范化阶段即被拒（`invalid value`，`display mode not found` 是名字合法但厂商表里没有时的后置守卫），不触厂商服务；结束把五个模式与 `ModeEnable` 全部还原到门禁开始值。键盘灯段先关闭整灯并断言注册表 `Power=0`，在关闭状态下写入颜色、两侧亮度与两侧空闲并断言 `Power` 仍为 0；再开启并断言 profile/亮度/空闲存活；随后写暖色（默认 `FFA500`，与原始色冲突时取 `FFA600`），断言 live 为投影色、`desired` 仍为请求色，立即重写不再变暗；状态文件记录六项，最后恢复开关、颜色、两侧亮度与两侧空闲。光条段先写 AC 颜色并断言回读逐值相等、`Effect=Monocolor`、未写的 DC 侧不变，再写 DC 颜色断言 AC 侧不变、写呼吸断言两侧颜色不变、写两侧空闲定时器并分侧回读；随后把 AC 侧写成 `0|0|0` 熄灭，断言 `lightbarLastColorAc` 保留上次非零颜色，再按记忆重新点亮；最后断言五项进期望状态文件而记忆键不在其中，并恢复五项原值。UI `--set-once` 按兼容顺序写 26 项（`profileConfig`、`profile`、`benchmarkMode=false`、`whisperMode`、`whisperFps`、`batteryMode=Custom`、`batteryChargeLimit=90`、`keyWinLock`、`keyFnLock`、`keyOsd=true`、`displayMode`、`displayModeManagement`、`displayModeConfig`、`keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`、`keyboardIdleTimerAc`、`keyboardIdleTimerDc`、`lightbarColorAc`、`lightbarColorDc`、`lightbarBreathing`、`lightbarIdleTimerAc`、`lightbarIdleTimerDc`），断言逐项结果、`desired`、live、profile 表、自定义上限、键锁、显示模式、色彩管理、键盘灯与两侧空闲、光条两侧颜色/呼吸/空闲；同时断言灯效页只显示请求色（`keyboardColorRequested`、`lightingSelectedColor`）且为十三行，并断言 `keyOsd=true` 真的落成了条件自启键与常驻屏显进程（dump 的 `osdRunKeyPresent`/`osdProcessRunning`/`osdSyncError` 与注册表、进程列表双向核对），并在标志保持为开时强杀屏显进程、断言 UI 在冷却预算内重新拉起且自启键仍在；关闭 UI 后恢复，屏显自启键与进程也回到门禁开始时的状态。二进制还原重启服务后会再恢复一次原值并断言服务 PID 不变。全局热键在门运行期间钉在 `HotkeyEnabled=0`（热键开着会让屏显进程常驻，打断屏显生命周期断言），收尾无条件还原到门禁开始值并断言相等；这条还原独立于性能项还原，性能项已在中途还原成功也不跳过它。启动回放段预置独立状态文件：Core 启动后 20 秒内不写、稳定 30 秒后应用并回读；第 10 秒与重连后第 10 秒各断开一次服务，计时重置且恢复前不写；回放中强杀服务后只继续剩余项且已完成项 attempts 不增加；`state3` 追加两个键锁、屏显开关、显示模式、色彩管理、该模式的一条 `displayModeConfig.<模式>` 与六项键盘灯并随回放应用（含两侧空闲）；另预置 `keyboardLedsEnabled=false` 与不同颜色/亮度/空闲，断言只应用开关与两侧空闲、颜色/亮度三项 `skipped` 且注册表 `Power=0`，回放结束后恢复空闲原值；狂暴开启时每项尝试 3 次后整轮 `partial` 且不再重试；打开/关闭 UI 不重复恢复。UI 自检 308 项覆盖初始页脚、历史主行、未连接发送失败的终态/计数/时刻、消息日志与级别、目录三态、设置页暂存/顺序/狂暴锁/Whisper 依赖/自定义上限灰置与存档值记忆/断连只读与暂存保留、快捷开关页八行（Windows 键/Fn 锁定/屏显/数字键盘/全屏偏好/全局快捷键/两个绑定）/暂存顺序与 Windows 键写值反转/全屏偏好暂存不进 Core 更改、应用写注册表并自清理/未知与不支持与断连锁灰、屏显条件自启键的增删与进程拉起/结束（临时注册表键，结束清理）、屏显 dump 映射与开关对账、显示页六分区（厂商色彩组件/色彩管理/活动模式/编辑目标/七字段滑条/滑条 AutomationId 契约（RGB 为 `Display.Color.*`）/恢复默认）/暂存顺序为组件→管理→模式→各模式配置→恢复/滑条拒绝越界与非步长值/恢复默认替换该模式的字段暂存且经确认按钮才触发/切换编辑目标保留另一模式的恢复暂存/屏蔽与启用与运行中的三态文案/未暂存的组件开关跟随后续快照不锁存/断连只读且暂存保留/管理未知与无 saved 模式时锁灰/显示格导航与逐字段暂存摘要 dump、效果状态六态与状态切换不清空暂存、`displayModeConfig` 经 `StartDisplayApply` 到达写客户端（含色彩与组件开关的混合批）与非法值本地拒绝、屏显进程监督与 10 秒冷却的判定边界、灯效页开关/颜色/两侧亮度/两侧空闲/应用顺序/电源标记/只显示请求色/未知与不支持状态、光条分区七行/0–100 三通道滑条/开关派生与记忆还原/无记忆回退白色/熄灭暂存/彩虹提示/两侧空闲/应用顺序追加在键盘段之后/光条不支持时只锁灰光条行、键锁/显示模式/键盘灯 dump 映射、性能档位高级设置页、风扇页三行模式/CPU=1 锁噪声低/暂存保留 live CPU 段/狂暴锁与断连保留暂存/转速缺失降级/默认曲线 12 表 × 16 点与不可用文案/曲线选择器/风扇格导航、启动恢复文案、默认值 v2 解析/确认/应用/失败、狂暴优先的恢复顺序与狂暴开启时一轮全成功、发送被拒时的序列收尾与下一次写入可用、六格导航与隐藏页快照、set 请求体/id 路由/confirmed/mismatch/timeout/断连/单飞行/迟到应答、dump 不含 `lastRefreshStale`。UI 结构断言要求 `page=control`、六格 0 pending/6 ready/0 unsupported/0 unknown、目录 23/17、灯效页 13 行、风扇页 3 行且逐行 AC/DC 等于门禁开始值、默认曲线 known 且 12 表 × 16 点、转速非空、键锁/屏显/显示模式/键盘灯与空闲 known 且值等于门禁开始值、屏显自启键与进程等于门禁开始值、profile 表 3 行、性能档位高级设置页 3 块、消息条有真实后端消息、默认值文件 ready 且 10 条、未发生确认；第二个 UI 的 busy 与接管后仍保持 `page=control`。从一级格进入快捷开关页、显示设置页、灯效页与风扇页并截图；快捷开关页断言 8 行且三个键项 known、值等于门禁开始值，全屏偏好经 UIA 往返写注册表 1 再回 0，数字键盘行经 UIA 往返翻转**系统 NumLock toggle**（判据是脚本侧独立 `GetKeyState` 读取，不是 UI 自报）再还原；显示页断言 6 个分区、组件开关与进程态等于文件系统实测、色彩管理与模式 known、编辑目标非空、效果状态等于按实测组件与管理推导的态；灯效页另在最大化并滚动到底后补一张光条分区截图，保证七行控件可见；显示页同样在滚动到底后补一张恢复默认分区截图，并断言 `Display.Recover` 不在屏外。其余包括引用表无 `NUCFix.Contracts` 与 `System.ServiceModel`、实时指标且首值非空；真实后端 `--refresh-once` 在 30 秒内等待健康样本，探针 Core 验证 stale/backend、上次读取不前进；另含快照递增、busy 重试、强杀首个 UI 后接管、关闭窗口后 UI 3 秒内退出且 Core 仍可 `status`、还原基线与事件断言。

## 当前边界

- UI 只发送意图：写请求经 Core 的二十七项白名单 `set` 执行并回读确认；UI 不引用 Contracts/ServiceModel，不直接接触硬件。
- 六格全部已可用。设备不支持与目录未知的格子不渲染控件，也不发写请求。
- 风扇只接管三档 AC/DC 风扇模式、实时转速与厂商默认曲线只读展示。风扇模式经 `profileConfig` 写入，因此随该键进入 Core 期望状态、启动回放与默认值文件，没有独立写项。曲线编辑、逐点占空写入与自定义曲线仍未接管：厂商 `GetFanCurve`/`SetFanTable` 解引用从未赋值的 AC/DC 曲线表，必然故障；`RestoreFanCurve` 是纯读，Core 每进程只取一次，失败只让曲线区降级为提示文案。风扇页不画曲线图，Duty 按 EC 原始值显示，`255` 显示为 `—`。
- 快捷开关接管 Windows 键开关、Fn 锁定与屏显提示；三项进入 Core 期望状态与启动回放（Windows 键行的显示与写值相对 `keyWinLock` 反转），但不进入默认值文件。数字键盘与全屏吐司偏好、热键绑定都是 UI 本地效果，不进期望状态：数字键盘写系统 NumLock toggle，其余写 HKCU 偏好键。厂商的 NumPad 写项不接管——服务接受并回调确认，但硬件键态不变，原厂控制台自己的开关同样无效；改键区实际由系统 NumLock 决定，而该 toggle 只能在用户会话里读写。本机键盘能力仍声明 `KEY85`，87 键经 NumLock 改键实现。充电速率不在能力目录内，厂商根本没有实现。
- 显示设置接管厂商色彩组件的屏蔽/启用、显示色彩管理开关、已保存模式选择，以及五个模式各自的亮度 AC/DC、对比度、色温与 RGB 三通道编辑与恢复默认。`displayMode`、`displayModeManagement` 与按模式分开的 `displayModeConfig.<模式>` 进入 Core 期望状态与启动回放；`displayModeRecover` 与 `vendorConsole` 不进期望状态也不回放（前者每次启动都会抹掉用户编辑，后者的文件名本身就是持久态）。这些项都不进入默认值文件。物理生效仍依赖厂商色彩组件：屏蔽态下编辑只改厂商存档与注册表；启用后须经一次会话切换（锁屏解锁或重新登录）由厂商服务拉起 console 进程才生效。`EnableDisplay` 不接管——厂商忽略入参、语义是关屏。
- 灯效接管键盘灯的整灯开关、单区单色、两侧亮度与两侧键盘空闲熄灭（六项），以及光条的 AC/DC 单色、全局呼吸与两侧空闲熄灭（五项）；十一项进入 Core 期望状态与启动回放，但不进入默认值文件。机箱灯、逐键颜色、键盘效果模式、速度与方向仍未接管；光条彩虹（`lightbarMultiColor`）也未接管——厂商能力清单只声明 `LightbarSingleColor`。键盘开关为关闭时，启动回放只应用关闭与空闲，不应用颜色/亮度，避免原版 NSS 的重启回开问题；空闲定时器不会被开关门控。光条没有独立开关量，`0|0|0` 即熄灭，回放不需要关闭态跳过；开关行的还原记忆不持久化，Core 重启后回退白色。厂商校准暖色时，页面只显示用户请求色，实际 live 只出现在快照与 dump；物理空闲熄灭由厂商 console/EC 执行，门禁只验证设置、profile 与注册表回读。
- 狂暴模式互斥由 UI 锁灰与 Core 写入口双层保证；Whisper 风量切换会重置后端帧率，UI 按「先风量、后帧率」发送。
- 充电上限预设与自定义上限已接入；跨进程期望状态由 Core 的版本化文件保存并在连接稳定 30 秒后回放，UI 只显示监控页的启动恢复状态，不触发回放。
- `desired` 会保留最后确认的 `whisperFps` 与 `batteryChargeLimit`，即使当前 Whisper 关闭或充电上限不是自定义；跨进程回放集由 Core 状态文件保存，电池项由厂商服务按注册表重放，不进入 Core 启动回放，其余恢复逻辑必须按当前模式判断是否适用。
- P4 安装器创建开始菜单快捷方式，并在安装结束时通过 shell 拉起 UI；UI 不设登录自启，后台由 `NUCFixCore` 服务承担。
