# NUCFix.Ui

范围：控制台页面、导航、控件、暂存与应用顺序、默认值、连接/消息语义、dump 字段。
权威：本文定义 UI 行为与验收字段；Core 协议、白名单、快照语义见 `docs/core.md`。
不在这里：安装/卸载 → `docs/installer.md`；取证 → `docs/recon.md`；延后项 → `docs/review-deferred.md`。

## 关键不变量

- UI 只发意图：通过命名管道向 Core 发带整数 `id` 的 `set`，不引用 `NUCFix.Contracts`/`System.ServiceModel`，不直接接触硬件。
- 六格全部 `ready`；只有 `ready` 进设置页，`pending`/`unsupported`/`unknown` 进只读占位页。
- 未知字段显示 `—`，不得回退成 `false` 或默认值。
- 设置页暂存后应用；控制服务断连时整页只读、暂存保留。
- 单连接 `watch(seconds=0)`；`set` 单飞行、10 秒超时；`busy` 退避 10 秒。
- 消息只来自真实管道与快照；历史最多 100 条；首个快照的 `lastWrite` 只作基线。
- OSD 是功能条件自启：`keyOsd=true` 或热键启用（`HKCU\Software\NUCFix\HotkeyEnabled`，缺失按开启）时写 `HKCU\...\Run\NUCFixOsd` 并拉起；两者都关闭时删值并结束进程。
- 默认值文件只含性能与电池 10 项；设置页「全部恢复默认值」在文件项之外另按代码追加功耗墙、风扇曲线、键锁/OSD、显示、键盘背光与光条，并收尾落本地偏好。详见「默认值」节。
- 配色只在 `src/NUCFix.Ui/Theme.cs` 与 `src/Shared/ThemePrefs.cs` 定义；深浅色与 Windows 取色靠就地改共享刷子的 `Color` 生效，不得把色值散落到页面。按钮状态色不得放进任何 `Setter`——裸值在模板 Seal 时冻结、DynamicResource 在触发器激活时冻结，都会让下一次切换抛异常；状态层只用 Opacity 触发器，颜色经绑定读按钮上的本地 attached 值。

## 配色与主题

- 调色板是 `Theme` 的 26 个共享 `SolidColorBrush`：`Paper` 窗底、`White` 卡面、`SurfaceSubtle` 浅子卡面、`Ink` 正文、`Muted` 次要字、`Line` 边框、`LineSubtle` 弱分隔线、`Green`/`Amber`/`Red` 状态、`Alert` 超时红 `#E74856`、`HeaderMuted` 页头副标题、`BarFill`/`BarHover`/`BarPressed` 条按钮、`TileHover`/`TilePressed` 格按钮、`PrimaryHover`/`PrimaryPressed` 强调按钮、`Header`/`HeaderInk` 页头栏与标题、`IconMark` 一级格图标（浅色 `#000000`、深色 `#FFFFFF`）、`Accent`/`AccentInk` 强调主色与前景、`StatusBadgeFill`/`StatusBadgeBorder` 页头状态徽章底色与边框。
- 三态模式：跟随系统（默认，读 `AppsUseLightTheme`）、浅色、深色；另设「跟随 Windows 取色」开关（默认关）。`Theme.Apply(bool dark, bool followAccent, RgbColor rawAccent)` 直接改这批实例的 `Color`；页面、按钮模板状态、曲线图持有的是同一实例，都会实时变色，不重建页面。切换后调用 `Theme.Changed`，曲线图据此重画，窗口监听 `WM_SETTINGCHANGE` 与 `WM_DWMCOLORIZATIONCOLORCHANGED` 实时响应系统切换。
- 中性深色锚 `#202B38` 一级（卡面 `White` 的深色值，见 `src/NUCFix.Ui/Theme.cs` 的调色板表），扁平无渐变/阴影，带克制圆角（主卡/子卡/瓷贴 `6px`、按钮/输入框 `4px`、徽标 `3px`、滑块轨 `2px`/把手 `3px`）。深色下窗底比卡面深、页头最深；深浅色 hover/pressed 均单调可辨；正文与状态色对卡面对比度均 ≥4.5:1。开启 Windows 取色时：浅色模式直接采用或压暗取色使强调色对卡面 ≥4.5:1；深色模式采用中性暗炭混入微弱取色底面（含 `SurfaceSubtle`/`LineSubtle`）并将取色提亮至对卡面 ≥4.5:1，`AccentInk` 自动选白或深字保证 ≥4.5:1；作用域为主按钮、选中态选项按钮、滑块把手与已滑轨道、焦点框、风扇曲线主线与灯效选中色块边框。
- **页头**：单行紧凑（`MinHeight=48`），背景用 `Header`、标题用 `HeaderInk`，与正文的 `Ink`/`White` 分开；左侧显示系统型号（15px Bold）与精简 Windows 版本（完整版放 `ToolTip`），右侧显示 6px 语义圆点 + 12px 状态字；深色与开启取色下页头均保持深沉底色配亮字；开启取色时右侧状态套中性底徽章（`StatusBadgeFill`/`StatusBadgeBorder`）防止状态色与取色页头撞色。
- **物理色不随主题变**：键盘 7 色调色板、灯条 AC/DC 预览、显示页 RGB 校准预览都代表真实硬件颜色，每次新建独立刷子，不持有调色板实例，`Apply` 天然不影响它们。这些色块的边框仍用 `Line`，可以跟着变。
- **入口**：主页底栏中间「设置 ›」按钮（`AutomationId=ConsoleSettingsButton`），点开进入控制台设置页（`appSettings`）管理控制台与托盘面板的外观、启动增强、退出与恢复默认值；页头右上角状态提示在超时态左侧出现「重试服务连接」按钮（`AutomationId=RetryConnection`）。
- **持久化**：`HKCU\Software\NUCFix\UiThemeMode`（String：`auto`/`light`/`dark`，缺失时兼容读取旧键 `UiDarkMode`：`1→dark`、`0→light`，皆缺失=`auto`）、`UiFollowAccent`（DWord：`0`/`1`，默认 `0`）、`TrayThemeMode`（String：`auto`/`light`/`dark`，默认 `auto`）、`TrayFollowAccent`（DWord：`0`/`1`，默认 `0`）。均为纯 UI/托盘偏好，不进 Core、不进 `desired.json`、不进默认值文件。
- **原生控件**：`Theme.Chrome(...)` 给 `ScrollViewer`/`Slider`/`TextBox` 套圆角扁平模板或本地配色，覆盖透明窄轨（10px）滚动条、滑块、输入框、热键框；模板由常量标记字符串运行时解析（不新增 `.xaml` 文件、不引入 XAML 构建），刷子一律走本地值 + `TemplateBinding`，避免 Seal 冻结。`ToolTip` 与系统标题栏（DWM 属性 20）一并转深色。

## 焦点与输入

- Tab/Shift+Tab 不移动焦点：`MainWindow` 与确认框都设 `KeyboardNavigation.TabNavigation=None`；方向键导航与滑块方向键不受影响，程序化 `Focus()`（如确认框默认落在取消）照旧。
- 界面不画焦点虚线框：窗口与 `Theme.Chrome(...)` 覆盖的 `TextBox`/`Slider`/`ScrollViewer` 都置空 `FocusVisualStyle`，Slider/ScrollBar 的 Thumb 与 ScrollBar 不可聚焦；按 Alt 进入键盘提示态时，窗口与页面都不再出现虚线框。
- 按键语义不变：Alt、Alt+F4、Alt+Space、Esc 都交给原来的处理；录键框自己处理按键，`Ctrl+Tab`、`Alt+F1` 等组合照常录入。
- 历史 Popup 是独立 HWND：其 `ScrollViewer` 设 `Focusable=false`，Popup 内没有可聚焦元素。

## 导航

| 一级格 | 进入页 | 内容 |
|---|---|---|
| 性能 | 设置页 `performance` | 狂暴、性能配置、功耗墙、被动散热、Whisper；`配置 ›` 进三级页 |
| 风扇 | `fan` | 电源/转速、档位风扇策略摘要（跳转高级设置）、风扇曲线编辑 |
| 灯效 | `lighting` | 键盘背光 6 行、灯条 7 行 |
| 快捷开关 | `shortcuts` | 左右两半：左 6 行（4 个 Core 写项 + 数字键盘 + 全屏吐司），右 3 行（全局快捷键开关 + 2 个快捷键录入框） |
| 显示设置 | `display` | 组件开关、色彩管理、模式选择、五模式色彩编辑、恢复默认 |
| 电池 | 设置页 `battery` | 充电上限、自定义上限 |

- 控制台设置页（`appSettings`，主页底栏「设置 ›」入口，返回控制台）：采用三张 `Theme.SubtleCard` 分组——外观（左右 2 栏对照控制台与托盘面板的深浅色、跟随 Windows 取色，仅跟随系统态显示解析结果，点击即生效）、控制台行为（控制台启动增强开关、`退出控制台` 危险描边按钮）、维护与重置（`全部恢复默认值` 危险描边按钮）。主页底栏高 38px，按 `1* : Auto : Auto` 排布：左侧加宽白卡风格 `消息条`（带 3px 状态条），右侧 `设置 ›` 与 `监控面板 ›`。
- 确认弹窗（`ConfirmDialog`）：`Theme.White` 底色 + `Theme.Muted` 1px 直角外框（保持 `AllowsTransparency=false`），单行宽 400px、多行清单自动展宽至 480px，正文置于 `SurfaceSubtle` 圆角容器 + `ScrollViewer(MaxHeight=300)`。
- 状态来自快照 `catalog` 与 `features`：`ready` 已接管、`pending` 未接管、`unsupported` 设备不支持、`unknown` 待读取。`unknown` 分两种成因：目录缺失显示「目录未知」，`featureCount<0`（特性读取失败）显示「特性未知」；两者都不渲染控件、不发写请求。本机 6/0/0/0。
- 一级格自上而下显示图标与右上角轻量化 `›`（非 `ready` 态右上角显示状态徽标）、标题（15px Bold）、一行范围摘要、以及底部 `SurfaceSubtle` 单行实况摘要条（实时反映快照运行态，断连或未知显示 `—`）。图标是 `LOGO/FinalV1/function icons` 路径数据的内联几何（44px 盒、EvenOdd 方瓷砖挖空字形，瓷砖占 viewBox 32..224；左/上各以 5.5px 负边距抵消安全边，让瓷砖贴齐内容左上角），填充用 `IconMark` 随主题黑/白，不随页面重建。占位页采用居中空状态 `SubtleCard`（`MaxWidth=420`），只显示原因，不出现控件、不发写请求；仅 `unknown`/`pending` 状态提示检查控制服务连接。
- 窗口标题（系统标题栏/任务栏）=「NUC控制台」；页头左侧同行显示 `Intel® NUC X15 Laptop Kit · <系统型号>`（型号取 WMI `Win32_ComputerSystem.Model`）与精简 Windows 版本（完整本地化版本 + DisplayVersion + 内部版本号放 `ToolTip`），不随导航变；页头无图标。
- 子页状态与留白：风扇页与灯效页把电源/转速状态右置到标题行；显示页标题下方设紧凑 `SurfaceSubtle` 生效状态条；设置页/功耗墙/性能配置与灯效页空提示行自动折叠（`Collapsed`），常态隐藏与高亮选项重复的 `当前：` 视觉行（保留逻辑 `RowCurrent()` 文本）。
- `NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示。
- 页面惰性构造：首屏只建控制页与占位页；监控、设置、性能配置、功耗墙、灯效、风扇、显示与控制台设置八页在首次进入时构造，构造即接事件并用最新快照补齐。历史消息 Popup 也在首次点开时才建，其 ScrollViewer 模板解析不进首屏。首屏渲染完成后按 `DispatcherPriority.ApplicationIdle` 逐页预加载（每轮空闲只建一页，写入进行中的轮次顺延），所以之后的首次点击不再承担构造成本，也不会插队抢在用户点击前。首屏成本主要是一次性 WPF/JIT 预热，不是逐项构造。

## 性能与电池

| 控件 | 选项 | 写入/规则 |
|---|---|---|
| 狂暴模式 | 开/关 | `benchmarkMode`；开启时其他性能项锁灰 |
| 性能配置 | `Performance`/`Balanced`/`BatterySaver` | `profile`；`配置 ›` 进三级页 |
| 功耗墙 | 四档 PL1/PL2 | `cpuPower`；`配置 ›` 进三级页 |
| 显卡功耗墙 | 四档 TGP/动态加速 | `gpuPower`；`配置 ›` 进同一三级页 |
| 被动散热 | 开/关 | `passiveCooling` |
| Whisper 风量 | 关闭/平衡/低噪声/更低噪声 | `whisperMode`；切风量会重置后端帧率 |
| Whisper 帧率 | 60/45/30 | `whisperFps`；风量关闭时锁灰；应用时先风量后帧率 |
| 充电上限 | 65%/自定义/100% | `batteryMode`：`BestBattery`/`Custom`/`AcMode` |
| 自定义充电上限 | 70%/80%/90% | `batteryChargeLimit`；仅自定义档可操作 |

- 性能页拆为两张 `SubtleCard`（`性能与功耗` 与 `NVIDIA Whisper`）；「功耗墙」行的标签与 `配置 ›`（`BarButton`）同处一条带，下行以单行 4 列自适应摘要条显示四档当前值，当前激活档位绿标。
- 电池页顶部展示 4 列实时电池状态 `SubtleCard`（电源/电量/循环次数/电池状态），中间「充电上限策略」`SubtleCard` 并在非自定义时为自定义上限行标注「选择「自定义」后可调」，底部附 3 列模式说明条。
- 狂暴互斥：UI 锁灰 + Core 写入口拒绝；Whisper 或被动散热开启时不能开狂暴；电池页不受影响。
- 三级页（性能档位高级设置）封装在 `SubtleCard` 内，只编辑各档在外接电源/电池下的电源模式与风扇模式，不切换活动档位；暂存后只写各档 `profileConfig`。支持从性能设置页或风扇页进入并原路返回；表头标注当前生效电源侧（`· 生效中`），当前活动档位旁标绿色 `· 当前`。
- 电源模式性能（CPU=1）时该侧风扇「静音」按钮置灰禁用，切换电源模式到性能时同侧已选静音自动复位到性能；dGPU 模式跟随 CPU。
- 自定义上限只显示后端存档值，不是 EC 生效阈值；切到 65%/100% 时该行锁灰、暂存清除、不发送自定义上限。
- 页面只提供 70/80/90；后端存档值不在三档内时只读显示，不自动改写。

## 功耗墙页

- 三级页，从性能组「功耗墙」或「显卡功耗墙」行的 `配置 ›` 进入（两个入口同一页）；副标题「控制台 · 功耗墙」，`page` 是 `powerWall`、`group` 是 `performance`；返回回性能组而不是总览。
- 四档（性能/平衡/省电/狂暴）按 **2×2 `SubtleCard` 网格**排布（上排性能/平衡，下排省电/狂暴），每张卡头单行展示档位名、绿色 `· 当前` / 琥珀色 `· 未应用` 标记与右侧原厂基线/锁灰短注；卡内竖排 4 根自适应滑条（PL1、PL2 + 弱分隔线 + 显卡 TGP、动态加速），共 16 个，数值使用等宽字体右对齐。PL1 范围 15–100、PL2 范围 15–110（瓦特）；TGP 范围 0–45、动态加速 0–20（相对显卡基座功耗的瓦数增量）。
- **GPU 旋钮 0 表示关闭**，值控件显示「关闭」而不是「0 W」；这与厂商自己的编码一致。
- 每条滑条行按 `Grid(68px | 1* | 56px)` 响应式拉伸，在 960×720 与 820×620 下均不裁切且无横向滚动条。
- 页内强制 PL2 ≥ PL1：抬高 PL1 会把 PL2 顶上去，Core 写入口再拒一次。GPU 两个旋钮之间没有大小约束。
- 值来自快照 `cpuPower` 与 `gpuPower`；进页时与本页写序列结束后各发一次 `refresh`，因为 watch 帧只服务缓存，可能落后于注册表里的墙值。
- 「恢复原厂默认」把四行暂存到 `cpuPowerDefaults`（65/90、45/65、30/60、100/110）与 `gpuPowerDefaults`（25/20、0/20、0/0、45/20）并标记未应用，仍要点「应用更改」才写硬件——与显示页「恢复该模式出厂色彩」同为暂存式；锁灰行跳过。
- 「应用推荐预设」位于底栏「恢复原厂默认」左侧，读取 `console-defaults.json` 的 `recommendedPowerWalls` 暂存四档 CPU/GPU 预设值（跳过锁灰行与厂商固定旋钮），仍要点「应用更改」提交；若未锁灰行已全部等于预设，提示「已是推荐预设」。配置缺失或非法时按钮置灰、非默认缺失场景在状态栏提示原因，不自动修正。
- 应用完成后滑条停在刚提交的配对，不复位到写入前的值。
- 锁灰：Whisper 开启、断连、任一 blob 未知时整页锁灰；狂暴开启时三档行锁灰、狂暴行可改。
- 拖动只改本地暂存，CPU 与 GPU 各自记未应用标记：只动 GPU 就只发 `gpuPower`，不会顺带重提交 CPU 对；两者都动才发两条。走与设置页相同的写序列。
- 摘要口径：墙跟随性能档位，AC/DC 共用同一组 EC 寄存器，Whisper 期间由厂商接管；应用确认表示注册表已提交，不是 EC 物理读数。
- AutomationId：`PowerWall.<档位>.Pl1`/`.Pl2`/`.Tgp`/`.Db`/`.Title`/`.Note`、`PowerWallBack`/`PowerWallStatus`/`PowerWallPreset`/`PowerWallReset`/`PowerWallApply`；设置页入口是 `Setting.cpuPower.Config` 与 `Setting.gpuPower.Config`。

## 风扇页

- 四块：标题栏（右置电源与转速状态）、紧凑 `SubtleCard` 档位风扇策略摘要条（含 `修改档位策略 ›` 跳转按钮）、风扇曲线编辑区、底栏；副标题「控制台 · 风扇」，`page`/`group` 都是 `fan`。
- 电源：外接电源/电池/未知，取 `powerPluggedIn` + `powerKnown`。
- 转速：`metrics.Fan.fields` 的 `CpuFanSpeed`/`GpuFanSpeed`（RPM），显示「风扇转速 CPU <值> / GPU <值> RPM · <年龄>」；两键缺失显示「风扇转速 —」，只有 CPU 有值不显示 GPU；占空字段不显示。
- 策略摘要条：只读展示三档在当前电源侧的风扇模式（电源未知时同时展示外接/电池），点击右侧 `修改档位策略 ›` 跳转到性能档位高级设置页，返回风扇页时保留已暂存的曲线修改；写入进行中或断连时按钮禁用。
- 曲线区：顶部单行工具栏左侧放行内「档位」（1/2/3）与「风扇」（CPU/GPU）选择器（没有 AC/DC 选择器，AC/DC 共用同一张表），右侧放「应用推荐预设」与「恢复该表默认」。工具栏与说明下方按 `1.35* : 1*` 左右并排：左侧自绘曲线图（高 260px，带 `SurfaceSubtle` 绘图框、内联图例与同点升/降温水平短虚线），右侧点表格（点/升温 °C/降温 °C/转速，数值等宽右对齐，选中行整行 `SurfaceSubtle` 高亮，尾部只读行次要色）；下方以 `SubtleCard` 承载单行选中点精确编辑（点位 + 升温/降温/转速三组水平「− 值 +」阶梯按钮，步长 1）。
- 推荐预设：从 `console-defaults.json` 的 `recommendedFanCurves` 读取，只涵盖性能档 CPU 与 GPU 两张表。点击「应用推荐预设」仅把这两张表暂存到对应编辑缓冲区并把「目标档位」切到「性能」，仍由底栏「应用更改」提交；若当前值已等于推荐预设则清空对应暂存并提示「已是推荐预设」。点击前对照本机原厂基线逐行校验（沿用 UI 钳制下限、第 0 行与尾部过渡/填充行不偏离基线），文件无效或与基线冲突时不自动修正，直接置灰并在曲线说明末尾追加原因。
- 曲线图横轴 40–100 °C，纵轴 0%–100%（EC duty 0–200 的显示换算）；虚线是原厂基线，实线是当前值；每点两个把手：实心圆点是升温阈值，空心圆点是降温阈值，纵向位置是该点风扇转速；粗体点是选中点，拖动与点击都会选中。
- 第 0 点（原厂零占空边界行）与纯填充行不显示：表格从第 1 点到最后一个带值行（up 或 down 非 255），曲线也不画第 0 点；尾部过渡行（up=255、down/duty 有值）照常显示，保持只读。数据仍按 16 行整表提交。
- 拖拽与阶梯按钮都先本地钳制：升温阈值只能提前（不小于 40，不晚于原厂与前后相邻点）、降温阈值不高于原厂且不递减、风扇转速 ≥ ceil(原厂×0.8)（原厂升温阈值 ≥ 80 °C 的行不低于原厂）、≤ 200，且不低于前一点、不高于后一点（允许相邻相等；这条跨点规则只在 UI 侧，Core 校验不含它）；「后一点」只比较可编辑行，最后一个可编辑点只受 200 上限约束，不受尾部过渡行 duty 限制；最终以 Core 的校验为准，拒绝信息显示在页内。
- 第 1 点的升温阈值不受隐藏的第 0 点（原厂 70 °C）限制，可降到 40 °C；第 1 点低于 70 °C 时隐藏的第 0 行跟随下调，整表保持有序。这条跟随只发生在编辑时，「恢复该表默认」把 16 行（含第 0 行）全部还原为原厂基线。
- `255` 渲染为 `—`（无温度阈值）；风扇转速按 `duty/2` 显示为 0%–100%，奇数原始值显示为 `.5%`；暂存串、注册表 blob 与快照仍是原始 0–200。
- 暂存：按（模式, CPU/GPU）记 16 行；每个有改动的表产生一条 `fanCurve`；应用完成后清空暂存。
- 曲线区锁灰：Whisper 开启、狂暴开启、断连、`fanCurveKnown=false` 或 `fanCurveDefaultsKnown=false` 时只读（该表仍可浏览）；Whisper/狂暴进入时清空曲线暂存。
- 进页时发一次 `refresh`：曲线 blob 只在刷新或曲线写入后重读，watch 帧只服务缓存。
- 提示：可编辑时「拖拽圆点或点选行编辑，纵向调节转速。AC/DC 共用同表，阈值仅可提前，转速不低于前点与原厂下限。」；`fanCurveDefaultsKnown=false`「厂商默认曲线不可用。」；`fanCurveKnown=false`「自定义曲线状态不可用。」；锁灰原因显示「Whisper 已开启，风扇曲线由厂商接管。」/「狂暴模式已开启，无法调整风扇曲线。」/「控制服务未连接。」。
- 曲线区没有 UIA 拖拽通道：门禁用行按钮与阶梯按钮驱动，拖拽算法由 UiSelfTest 直调 `DragCurve` 覆盖。
- AutomationId：`Fan.Power`、`Fan.Rpm`、`Fan.ProfileSummary`、`Fan.ProfileConfig`、`Fan.Curve.Mode.<1|2|3>`、`Fan.Curve.Type.<Cpu|Gpu>`、`Fan.Curve.Row.<可见行号，从 1 起>`、`Fan.Curve.Point`、`Fan.Curve.Up.Inc/.Dec/.Value`、`Fan.Curve.Down.Inc/.Dec/.Value`、`Fan.Curve.Duty.Inc/.Dec/.Value`、`Fan.Curve.Preset`、`Fan.Curve.Restore`、`Fan.Curve.Note`；底栏复用 `SettingsBack`/`SettingsStatus`/`SettingsApply`。

## 灯效页

### 键盘背光

| 行 | 选项 | 规则 |
|---|---|---|
| 整灯开关 | 开/关 | `keyboardLedsEnabled`；关闭时颜色/亮度仍可暂存与应用，但不打开开关 |
| 单区颜色 | 红/橙/黄/绿/蓝/紫/粉 + `#RRGGBB` | `keyboardColor`；只显示用户请求色，不显示厂商校准实际色 |
| 外接/电池亮度 | 0–100 滑块 | `keyboardBrightnessAc/Dc` |
| 外接/电池空闲熄灭 | 不超时/5 秒/30 秒/1 分钟/5 分钟/30 分钟 | `keyboardIdleTimerAc/Dc`；不受开关门控 |

- 颜色优先取 Core `desired`，Core 重启后取启动恢复项，都没有显示 `—`；不回退 live；行提示「厂商会校准暖色，这里显示你的选择」。
- 厂商暖色 `R>230`、`B<20` 时绿色乘 0.7；Core 发请求色、回读接受请求色或投影色；live 只用于诊断与门禁。
- 空闲非预设值（如 10 秒）显示「10 秒（非预设）」，保持未暂存、不自动改写；用户选六档后应用。
- 空闲熄灭/唤醒只响应内置键盘按键；鼠标移动与外接键盘既不重置计时也不唤醒（设备名过滤，见 `docs/recon.md`）。键盘与光条共用同一套时钟，各自阈值、所有权与失败处置。
- 光条空闲熄灭期间设置页不跳变：Core 的投影继续报熄灭前的颜色与效果，侧开关仍为开；任一光条写落地后立即按真值刷新。
- 显示页「厂商色彩组件」开关同时决定背光空闲由谁执行：启用（改名回原厂）后自研时钟让位，屏蔽后恢复接管；页面上不额外提示这一耦合。
- 开关/颜色/亮度/空闲未知时对应行禁用。
- 应用顺序：开启（如需要）→ 颜色 → AC 亮度 → DC 亮度 → AC 空闲 → DC 空闲 → 关闭（如需要）。
- 开关为关时按物理 Fn 亮度键，Core 会先补写 `keyboardLedsEnabled=true`；页面随快照把开关行翻回开。
- 机箱灯、逐键颜色、效果模式、速度与方向不在本页。

### 灯条

| 行 | 选项 | 规则 |
|---|---|---|
| AC/DC 开关 | 开/关 | 派生控件：该侧 `Monocolor` 且颜色全 0 才算关，`Rainbow` 配 `0|0|0` 仍亮、显示开；关闭暂存颜色 `0|0|0` 与该侧效果 `Monocolor`（已熄灭侧不重复写），呼吸不动；已点亮侧选开不产生暂存 |
| AC/DC 颜色 | R/G/B 三个 0–100 滑条 + 数值 + 色块；单色/彩虹分段按钮 | 颜色 `lightbarColorAc/Dc`；效果 `lightbarEffectAc/Dc` |
| 睡眠时应用呼吸效果 | 开/关 | `lightbarBreathing` |
| AC/DC 空闲熄灭 | 与键盘相同的六档 | `lightbarIdleTimerAc/Dc` |

- 分侧开：暂存 Core 记忆的上次非零颜色与上次效果（`lightbarLastColorAc/Dc`、`lightbarLastEffectAc/Dc`），无记忆用白色 `100|100|100` + `Monocolor`；开关行与颜色行共享同侧暂存，同侧颜色只发一条写。
- 记忆随状态文件 `memory` 段跨 Core 重启保留。灯条无独立总开关：厂商只有 AC/DC 两套配置，「任一侧未熄灭」（该侧 `Monocolor` 且颜色全 0 才算熄灭）仅作 dump 派生字段 `lightbarSwitchEnabled`，不渲染控件。
- 色块按 `档位×255/100` 显示换算；厂商 hex 往返有损，本页直接暴露档位。
- 颜色行显示 `R100 G0 B0 · Monocolor` 与生效侧；当前为 Rainbow 时提示「彩虹效果下颜色值保留，切回单色后生效」，颜色或效果写入互不覆盖。
- 灯条行可用性由目录项 `lightbarSingleColor` 单独判定；不支持时 7 行灯条全部锁灰并标注「本机不支持灯条控制」，键盘 6 行不受影响。
- 生效侧后缀「· 生效中」用绿色（与页头「服务已连接」同色），其余当前值文字保持次要色；键盘背光关闭时提示「键盘背光已关闭」。
- 布局：标题栏右置当前电源；键盘背光与灯条各封装在一张 `SubtleCard` 中，内部外接电源与电池采用左右并排双白底子卡（当前生效侧子卡头显示绿色 `· 生效中` 标记）：键盘区上半紧凑排整灯开关与单区 7 色块+`#RRGGBB` 输入框，下半并排 AC/DC 亮度自适应滑条与 3×2 空闲熄灭网格；灯条区上半并排 AC/DC 子卡（卡头含开关，中段含单色/彩虹与物理色块预览及 R/G/B 三行自适应纵排滑条，底段 3×2 空闲熄灭网格），底部一行放睡眠呼吸开关。空提示自动折叠；逻辑上保留 13 行 `RowCount`/`RowCurrent`/`RowNote` 接口。
- 应用顺序：AC 颜色 → DC 颜色 → AC 效果 → DC 效果 → 呼吸 → AC 空闲 → DC 空闲；灯条段不发 `lightbarEnabled`，关闭由该侧颜色 `0|0|0` + `Monocolor` 表达。
- AutomationId：`Setting.lightbarEnabledAc.true|false`、`Setting.lightbarEnabledDc.true|false`、`Setting.lightbarEffectAc.Monocolor|Rainbow`、`Setting.lightbarEffectDc.Monocolor|Rainbow`、`Setting.lightbarBreathing.true|false`、`Setting.lightbarIdleTimerAc.<秒>`、`Setting.lightbarIdleTimerDc.<秒>`。
- 颜色 AutomationId：`Setting.lightbarColorAc.R|G|B`（及 `.R.Value`/`.G.Value`/`.B.Value`/`.Preview`，DC 同形）；分区标题 `Lighting.Section.键盘灯`/`Lighting.Section.光条`（标题文字改后 AutomationId 仍沿用旧词）。

## 显示页

六个分区：

| 分区 | 控件 | 规则 |
|---|---|---|
| 厂商色彩组件 | 屏蔽/启用 | `vendorConsole`；文案按 `vendorConsoleRunning` 区分 |
| 显示色彩管理 | 开/关 | `displayModeManagement`；关闭时厂商用 `StdMode` |
| 显示模式 | 活动模式选择 | `displayMode`；只列 `displayModes` 中本机实际保存的模式 |
| 编辑目标模式 | 可与活动模式不同 | 只改选中模式的暂存，不切换活动模式 |
| 色彩字段 | 亮度 AC/DC、对比度、色温、RGB、色块预览 | `displayModeConfig`；亮度/对比度 0–100、色温 4000–10000 步长 100、RGB 0–255 |
| 恢复默认 | `ConfirmDialog` | `displayModeRecover`；确认后暂存并清掉该模式字段暂存 |

- 页面容器与其他页一致：白色圆角卡片 + 1px 线框，标题与紧凑 `SurfaceSubtle` 生效状态条在卡片内，下方为 `42% : 58%` 左右双 `SubtleCard`——左卡串联「厂商色彩组件 → 显示色彩管理 → 活动显示模式」生效链，右卡为「模式色彩编辑台」（卡头右置 `DangerOutlinedButton` 恢复默认、紧接编辑目标模式切换、7 条响应式 `Grid(84|1*|48)` 滑条与等宽右对齐数值、底行 RGB 预览），空提示自动折叠；底栏在卡片外。
- 模式标签：标准/游戏/视频/阅读/自定义；选项由 `displayModes` 过滤。
- 组件文案：屏蔽「已屏蔽，厂商色彩管理不生效」；启用无进程「已启用，下次登录后才会生效」；启用有进程「已启用并运行中」。
- 效果状态优先级：`locked`（断连/无 saved/管理未知）> `unknown`（组件未知）> `blocked`（组件屏蔽）> `management-off`（管理关闭）> `enabled-idle`（启用无进程）> `active`。只说明编辑何时生效，不改变可用性。
- 锁灰：断连、无 saved 模式、管理未知时整页只读；组件屏蔽或管理关闭不锁，色彩编辑与恢复默认同样可用。
- 切换状态、导航离开再回来都不清空已暂存配置与恢复标记。
- 页面摘要明说编辑只改厂商存档、物理效果要等下次登录；启用后需一次会话切换由厂商服务拉起 console。
- AutomationId：`Display.EffectState`、`Display.VendorConsole.true|false`、`Display.Management.true|false`、`Display.Mode.<模式>`、`Display.EditMode.<模式>`。
- 字段 AutomationId：`Display.BrightnessAc`、`Display.BrightnessDc`、`Display.Contrast`、`Display.ColorTemp`、`Display.Color.R|G|B`、`Display.Recover`；底栏复用 `SettingsBack`/`SettingsStatus`/`SettingsApply`。
- 分区键顺序 `console`/`management`/`mode`/`edit`/`color`/`recover`；`displayRowCount` 即长度 6。

## 快捷开关

| 行 | 选项 | 写入 |
|---|---|---|
| Windows 键 | 开/关 | Core `keyWinLock`，显示与写值反转（开→`false`） |
| Fn 锁定 | 开/关 | Core `keyFnLock` |
| 触控板切换键 | 开/关 | Core `keyTouchpadLock`，显示与写值反转（开→`false`） |
| 屏显提示 | 开/关 | Core `keyOsd` |
| 数字键盘 | 开/关 | UI 本地：系统 NumLock toggle |
| 全屏时显示吐司 | 开/关 | `HKCU\Software\NUCFix\OsdShowInFullscreen` |
| 全局快捷键 | 开/关 | `HKCU\Software\NUCFix\HotkeyEnabled` |
| 切档快捷键 | 录入框 | `HKCU\Software\NUCFix\HotkeyProfileNext` |
| 狂暴快捷键 | 录入框 | `HKCU\Software\NUCFix\HotkeyBenchmark` |

- 快捷开关页采用左右双栏 `SubtleCard`：左栏「按键与开关」（4 行：Windows 键、Fn 锁定、数字键盘、触控板切换键），右栏叠放「屏显提示（OSD）」（2 行）与「全局快捷键」（3 行 + 组底统一录键说明），双栏标签列 120px、录键框响应式拉伸。
- 前四行是 Core 写项，本组厂商项已全部接管；后五行是 UI 本地效果，随「应用更改」生效但不进 Core 写队列。
- 「控制台启动增强」与「退出控制台」在主页底栏「设置 ›」页内（见「控制台驻留」）。
- `HotkeyEnabled` 缺失视为开；两个绑定缺失或非法回退 `Ctrl+Shift+Alt+K`/`Ctrl+Shift+Alt+L`；值存在但为空表示该条停止监听，另一条不受影响。
- 绑定录入：点击后按组合键即录入；Esc 保留原值，Backspace 清空（该条不监听）；录入框内不参与 Tab 焦点屏蔽，`Ctrl+Tab` 与带 Alt 的组合照常录入；先查两个绑定内部冲突，再查系统保留组合，最后用一次试注册探测外部占用；失败且等于本机当前绑定时视为自己的屏显进程占着，不算冲突。
- 两个键锁同键两次写入至少间隔 1 秒；`keyOsd` 不是 EC 键位，不受去抖约束。
- 数字键盘开＝87 键改键区出数字；写系统 NumLock toggle，不依赖后端、不进期望状态；屏显由本进程 Raw Input 直接触发。注入按键是异步的，同一帧读不到新态，所以应用后该行先停在用户选的值上，待某次刷新读到 toggle 与请求一致，再由通用的「staged 与实测相等才清」规则交还实测值——与其他开关同一条渲染链。
- 触控板切换键＝触控板左上角双击切换键的启用/禁用（键盘 Fn 组合键不受它控制）；写厂商 `EnableKey(DisableTouchPadToggle)`，EC 禁用位与锁语义同向，显示与写值按启用开关反转；同键两次写入间隔 1 秒。应用不合成吐司，厂商 type-10 回调弹「触控板切换键 开/关」（禁用位反极性）；触控板本体开关在固件层、无软件写点，不接管，本体状态吐司走 `TouchpadOn`。
- 充电速率不在能力目录内（厂商没有实现），不渲染控件也不显示为待接管。

## 屏显与热键

- 进程：`NUCFix.Osd.exe` 置顶、不抢焦点、不接收点击；工作区底部居中、任务栏之上，当前行的底边位置固定，历史行只在它上方出现。
- 吐司栈：每条淡入 200ms，从出现起约 1.5 秒后原位淡出 200ms，各条独立计时，新事件不给旧条续命。新条淡入时，屏上的每一条上移一格（行距 44，200ms）：当前行成为历史行、整体不透明度降到 30%；历史行再上移一格并淡出移除；已在淡出的条只上移、按原节奏淡完。
- 条件自启：`keyOsd=true` 或热键启用（`HKCU\Software\NUCFix\HotkeyEnabled`，缺失按开启）时写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NUCFixOsd` 并拉起；两者都关闭时删值并结束进程。每次快照按观察到的 `keyOsd` 与热键开关对账，同时看进程：需要屏显而进程不在时重拉（10 秒冷却），关而进程/Run 值仍在时清理，未知不动作；按映像路径匹配，不只按进程名。
- 管道：经 `NUCFix.Osd.v1` 取事件，回送 `{"event":"intent","item":"profileNext"|"benchmarkToggle"}`；不连厂商服务；退避预算内管道始终不可达即自行退出，由 UI 冷却后重拉。
- 热键：message-only 窗口注册，不建可见窗口、不抢焦点；绑定每秒轮询 `HKCU\Software\NUCFix`，变化即重注册；空绑定跳过注册，也不算注册失败（不重试）；注册失败每秒只重试失败的那个绑定，已持有的键不重注册；常态全成功不写日志，仅在注册失败（含 Win32 错误码与 `raw=` 状态，连续相同失败不重复写）及后续恢复全成功时写入 `%ProgramData%\NUCFix\logs\hotkeys.log`（单文件 256 KB 按体积轮转，保留 `.bak1`–`.bak3` 共 3 份备份）。默认 `Ctrl+Shift+Alt+K`/`Ctrl+Shift+Alt+L`。热键关闭只注销绑定，窗口与 Raw Input 常驻。
- CapsLock/NumPad：屏显进程用 Raw Input（INPUTSINK、**不按设备名过滤**，覆盖外接键盘）检测裸按，文案取系统 `GetKeyState`（读前 `PeekMessage` 同步）；Core 不再转发这两类的厂商码（不推进 `osdSeq`）。裸按、物理 Fn 组合与 UI 改数字键盘都会弹；厂商回调本身约晚 200ms，本地检测消除了这段。
- 全屏抑制：读 `HKCU\Software\NUCFix\OsdShowInFullscreen`；为 0 且前景窗口覆盖吐司所在屏的整个显示器矩形（排除桌面与 shell 窗口）时跳过。默认关；主显示器恒含 (0,0)，按 (0,0) 取屏与按主屏工作区定位是同一块。
- 分段着色：三档性能（性能/平衡/省电）整串加粗，色 `#6AC7E5`/白/`#00B260`；「狂暴模式」整串 `#E74856` 加粗；开关类与电源只染尾部状态词，开/已开启/已解锁/已连接 `#6AC7E5`，关/已关闭/已锁定/已断开 `#E74856`，其余白色；键盘亮度三档与未知文案白色。由 `OsdText.Segment` 决定，文案由 `OsdCodes` 拥有；面板底色 `0x22,0x26,0x2E`、alpha `0xCE`。
- 断连：意图发不到 Core 时渲染器弹「控制服务已断开」（前缀白、尾词「已断开」红）；屏显关时不弹，与「关屏显只关渲染」一致。

## 托盘

- `NUCFix.Tray.exe` 在用户会话显示黑白通知区图标，监听 `WM_SETTINGCHANGE` 实时跟随任务栏深浅（`SystemUsesLightTheme`）；Core 停止或崩溃时随 Job 结束。
- 左键（5 秒防抖）把同会话的 `NUCFix.Ui` 切到前台，未运行时经 `explorer.exe` 拉起；驻留中的控制台没有窗口，先发一次唤醒事件（`Local\NUCFix.Ui.Wake`）并在原地等待窗口出现，仍在建窗的进程不会被重复拉起。右键面板失焦即关，每次打开现读 `TrayThemeMode`（`auto` 跟随任务栏深浅）与 `TrayFollowAccent` 构建调色板（取色仅作用于面板标题栏、边框与深色底面，状态词保留语义色）。
- 面板上半在打开时经托盘的常驻 `watch` 连接现发一次 `status` 取缓存快照（性能/风扇/充电上限），下半本地探测 Uniwill Service、Uniwill Console、Core、OSD；进程与管道细节见 `docs/core.md`。

## 控制台驻留

- 设置页「控制台启动增强」（`HKCU\Software\NUCFix\UiResident`，默认关）开：关闭窗口不结束进程，只销毁窗口与页面，断开本进程到 Core 的管道连接，释放单客户端槽位；进程后台等唤醒事件，工作集被裁剪，并置 `ProcessPowerThrottling` 效率模式（CPU≈0）。
- 唤醒（托盘左键、直接再启动 `NUCFix.Ui.exe`）走完整启动流程：重建窗口与会话、重新连接后端、重新按快照补页面，所以不是热加载；省掉的只是进程与 WPF 运行时的一次性预热。本机实测从事件置位到窗口句柄可见约 0.13 秒，新进程冷启动同样口径约 1.77 秒（探针 `staging/ui-wake-probe.ps1`）。
- 驻留只由关窗触发。唤醒事件在首次进入驻留时创建并保留到进程结束：此后窗口开着时再次启动 exe 也只发信号并退出，由已有进程激活窗口，不再起第二个控制台；进程从未进入过驻留时没有事件，重复启动仍是两个独立窗口。
- 设置页「退出控制台」（`AutomationId=ExitConsoleButton`）触发 `Application.Shutdown`，`Exit` 让后台等待线程结束；事件句柄随进程关闭释放。写入进行中点击提示等待而不立即退出。
- 关（默认）：关闭窗口即结束进程，与普通应用一致。

## 暂存与应用

| 页 | 应用顺序 |
|---|---|
| 性能 | 关闭狂暴（如有）→ `profile` → 被动散热 → Whisper 风量 → Whisper 帧率 → 开启狂暴（如有） |
| 电池 | `batteryChargeLimit`（仅自定义）→ 自定义上限 |
| 快捷开关 | Windows 键 → 触控板切换键 → Fn 锁定 → 屏显提示；全屏偏好与热键在写序列结束后落注册表 |
| 显示 | 厂商色彩组件 → 色彩管理 → 显示模式 → 各暂存模式 `displayModeConfig` → 恢复默认 |
| 风扇 | 曲线（每个有改动的表一条 `fanCurve`） |
| 功耗墙 | 性能→平衡→省电→狂暴，每个有暂存的档位按改动的旋钮各发一条 `cpuPower`/`gpuPower`；写序列结束后发一次 `refresh` |
| 灯效 | 键盘段（开关开→颜色→AC/DC 亮度→AC/DC 空闲→开关关）→ 灯条段（AC/DC 颜色→AC/DC 效果→呼吸→AC/DC 空闲） |

- 性能页 `profile` 确认后等待 3 秒再写后续项。
- Whisper 风量写入后必须再写目标帧率，否则后端重置为档位默认值。
- 断连时所有行与应用按钮禁用；暂存批次保留，不因发送被拒而清空。
- 其他拒绝路径（已有写入在进行、canonical 校验失败）会清空暂存。

## 默认值

`console-defaults.json` 版本 2，构建时从 `config\console-defaults.json` 复制到 UI 输出目录：

```text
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

- 范围：文件项（性能与电池全部已接管项）之外，主页恢复另按代码追加：功耗墙四档 CPU/GPU 原厂值（快照 `cpuPowerDefaults`/`gpuPowerDefaults`）、风扇曲线六表原厂基线（快照 `fanCurveBaseline`，写回基线即清自定义标记并移除期望键）、`keyWinLock=false`/`keyFnLock=true`/`keyTouchpadLock=false`/`keyOsd=false`、`vendorConsole=false`（屏蔽）、`displayModeManagement=false`、`displayMode=Video`、`displayModeRecover` 对 Gaming/Video/Reading/Custom（Standard 厂商不支持）、键盘背光六项（开、`FF0000`、外接/电池亮度 50、两侧空闲 0）、光条（`lightbarResetAc` + DC 显式写 `100|100|100`/Rainbow/空闲 0，呼吸关）。追加项按能力目录/特性/快照已知逐项跳过，不整批拒绝。
- 顺序：`benchmarkMode`、`whisperMode` 先解锁守卫，墙与曲线 blob 先于任何 profile 写，再文件其余项，再键锁/显示/键盘/光条。收尾落本地偏好：全屏屏显关、全局快捷键关、控制台增强关、数字键盘关（仅在开时注入一次），并重读状态。
- 不重置：两条热键绑定；触控板本体状态（固件层，无软件写点）。
- 确认弹窗列出文件项目标值与按域分组的追加摘要，并标注不适用项；确认后逐项发送，失败项继续并汇报，超时或断连停止并重读状态。
- Whisper 关闭时跳过 `whisperFps`，充电上限非自定义时跳过 `batteryChargeLimit`；两项仍保留在文件中。
- 文件缺失、版本/条目/值非法或含本机不支持项时不写硬件。
- 可选顶层键 `recommendedFanCurves`（数组，仅含两条 `Performance|Cpu|...` 与 `Performance|Gpu|...` 规范串）仅供风扇页「应用推荐预设」使用，不影响主页恢复默认值；该段缺失或格式非法只禁用预设按钮，不影响 `IsValid`。
- 可选顶层键 `recommendedPowerWalls`（对象，含 `cpu`/`gpu` 两个四档数组，固定旋钮 `Balanced` TGP 与 `BatterySaver` TGP/DB 必须为 0）仅供功耗墙页「应用推荐预设」使用，不影响主页恢复默认值；该段缺失或格式非法只禁用预设按钮，不影响 `IsValid`。

## 启动参数

| 参数 | 作用 |
|---|---|
| `--pipe <name>` | Core 管道名（默认 `NUCFix.Core.v1`） |
| `--interval <ms>` | 快照间隔 200–10000（默认 1000） |
| `--page <control 或 monitor>` | 初始页（默认 `control`，非法值落 `control`） |
| `--defaults <path>` | 默认配置文件路径（默认 exe 同目录） |
| `--dump-state <path>` | 每次快照/导航/消息/写入/状态变化写 JSON；该模式会构造全部页面以保证结构键齐全，正常拉起路径先惰性、空闲预加载 |
| `--refresh-once` | 测试：首个快照后 refresh 最多 3 次；之后仅在上一终态 stale/error、当前 connected 且无 lastError 时补发 |
| `--set-once <item>=<value>` | 测试，可重复；首个已连接快照后按顺序写入，UI 保持打开 |
| `--selftest [path]` | 状态分类、消息、目录三态、导航、设置页、三级页、默认值、写关联与 JSON 解析自检 |

## 连接与写入

- 单连接订阅 `watch`（`seconds=0`），后台线程读快照；`refresh` 走同一连接写锁，只请求 Core 重读。
- `busy` 退避 10 秒；断线按 1/2/4/8/10 秒重连，**连续 10 次失败即停**进入 `timeout` 态（不计 busy）；点页头「重试服务连接」重置计数并重试，成功 watching 再重置；关闭窗口或进入驻留都释放唯一客户端名额，唤醒后重新连接。
- 已构造的页持续消费快照；未构造的页跳过，首次进入时用最新快照补齐。摘要、错误面板、页脚与 dump 需要的状态由 `MainWindow` 持有，不依赖监控页是否已构造。
- `set` 带单调递增 `id`，单飞行 pending map，超时 10 秒；读线程先按 `id` 路由，再按 `event`/`refresh` 分发。超时清 pending 并重发 `refresh`，迟到的同 id 应答忽略，断连以 `disconnected` 完成 pending；快照与 `lastWrite` 是最终事实。
- Core 互斥/依赖错误按中文显示：`benchmark mode is on`、`whisper mode is on`、`passive cooling is on`、`battery mode is not custom`、`whisper mode is off`；计入失败与消息条，不结束订阅。
- 首屏：无快照且连接中「正在连接控制服务」；已连管道但服务未连且无错误「正在读取设备状态」；`everConnected=false` 且有 `lastError` 显示故障原因；曾连接后断开「设备连接中断，重试中」；busy 与 `busy:` 错误「控制服务正忙，稍后重试」；已连接「服务已连接」（绿）；`timeout`「服务连接超时」（红 `#E74856`，与 OSD 关态红同色）。
- 监控页：顶部 2×5 圆角摘要卡首行展示日常运行态（性能配置、狂暴模式、被动散热、充电上限、Whisper 模式），次行展示诊断态（服务进程、重连次数、启动恢复、占末两列的最近问题），异常态配语义色；中区为硬件遥测与默认折叠的原始运行数据。
- 硬件遥测按 **2×2 宽幅 `SubtleCard` 网格**排布（处理器与内存、显卡 dGPU/iGPU、风扇与电池、网络与存储，卡内双子列以 `LineSubtle` 竖线分隔，网络与存储顶部跨列整行展示存储型号防截断），32 项遥测值统一采用等宽字体右对齐。值取 `metrics` 各通道原始字段，厂商字符串已带单位（GB/MHz/mWh/Kbps 等）的直接沿用，缺单位的按实测单位补齐（见 `docs/recon.md`）；缺失、空串或 `Unknown` 显示 `—`。风扇 duty 不显示；电池剩余时间插电时为 -1，不显示；处理器取 `Cpu` 通道，Core 已忽略与真实样本交替出现的空帧。
- 硬件遥测 AutomationId：`MonCpuUsage`/`MonCpuTemp`/`MonCpuClock`/`MonCpuTurbo`，`MonMemUsage`/`MonMemUsable`/`MonMemTotal`/`MonMemClock`，`MonGpuUsage`/`MonGpuTemp`/`MonGpuClock`/`MonGpuMemClock`/`MonGpuMemory`/`MonGpuPState`，`MonIgpuUsage`/`MonIgpuTemp`/`MonIgpuClock`，`MonFanCpu`/`MonFanGpu`，`MonBatPower`/`MonBatPercent`/`MonBatVoltage`/`MonBatCurrent`/`MonBatCycles`/`MonBatState`，`MonNetUp`/`MonNetDown`，`MonStorageModel`/`MonStorageType`/`MonStorageUsage`/`MonStorageTemp`/`MonStorageHours`；数据年龄 `MonAge`。
- 原始运行数据默认折叠，`MonitorRawToggle` 展开/收起（展开时取消内层纵向嵌套滚动并自动滚动至可见区），展开状态写入 dump；文本内容仍是 `MetricsText` 的全通道原始键值。
- 停滞横幅 `MetricsStale` 位于硬件遥测卡顶部：厂商监控开关是全局的，别的客户端停掉推送后通道仍健康、页脚"上次读取"仍在推进，只有通道年龄能暴露这件事。取各通道**最小**年龄，避免只推一次的 `SystemInfo` 造成误报；折叠原始数据时横幅仍可见。
- 启动恢复只读快照 `restore`：无需恢复/等待稳定/等待旧控制台退出/正在恢复 n/m/已完成/部分失败 n/m（带最后错误）。
- 页脚「上次读取 — · 快照 0 条」；`lastReadUtc` 来自 Core；watch 帧增「快照 N 条」；后端不可达时上次读取不前进。已连接时追加「· 已连接 N」（取 `connectedSinceUtc`，按秒/分钟/小时/天取整），断连或缺失不显示。
- 错误主行排序：请求错误 > 设备错误 > 刷新注记 > 无；dump `errorSource` 为 `request`/`backend`/`stale`/`none`。
- 请求级错误不结束订阅、不触发重连；`request` 包含未到达 Core 的本地失败。
- `lastRefreshOutcome`（`none`/`fresh`/`stale`/`error`）与 `lastRefreshUtc` 表示最近一次已到终态的刷新；刷新应答、请求错误、本地发送失败都更新。
- `refreshCount` 统计已到终态的刷新尝试（含本地失败）；busy 阶段 `RequestRefresh()` 不发送，记 `error`、`requestError=busy: local`、递增计数并立即 dump。
- 本地发送失败记 `send-failed`，主行「控制服务未连接」、页脚「控制服务未连接，暂时无法刷新」，两者 `errorSource=request`。
- 请求错误与 stale 主行带 `lastRefreshUtc` 时刻；只保留最近一次终态，不保留组合历史，不提供审计日志。
- `benchmarkMode`/`passiveCooling` 分别按 `benchmarkModeKnown`/`passiveCoolingKnown` 判断有效性；false 显示 `—`，确认后显示开/关。

## 消息

| 事件 | 文案 |
|---|---|
| 启动 | 正在连接控制服务… |
| 管道 `watching` | 已连接控制服务 |
| `busy` | 控制服务正忙，稍后重试 |
| `disconnected` | 控制服务断开：原因 |
| `timeout` | 连续 10 次连接失败，停止重试 |
| `request-error` | 刷新请求失败：原因 |
| 刷新 `fresh` | 刷新完成（后端仍有 `lastError` 时「刷新完成，部分状态读取失败」） |
| 刷新 `stale` | 刷新未读取设备 |
| 本地 busy | 控制服务正忙，刷新未发出 |
| 本地未连接 | 控制服务未连接，刷新未发出 |
| `lastWrite` 成功 | 写入<项目> 已确认（<值>） |
| `lastWrite` 失败 | 写入<项目> 失败：<原因> |
| UI 写入 | 已确认/失败/超时，正在重新读取状态/控制服务未连接 |
| 结束 | 成功/失败汇总 |

- 项目与值复用性能配置、Whisper、充电上限、自定义上限的显示名；读回错误显示回读不一致/回读超时/写入超时等中文。
- UI 启动后的首个 `lastWrite` 只作基线，不把启动前旧写入当新消息。
- busy 后的自动 connecting 重试不重复记录；重复心跳与同一 `lastWrite.atUtc` 不重复入列。
- 历史容量 100；浮层内最旧在上、最新在末，打开与新日志到达都滚动置底；点消息条开合切换（已展开再点收起），点页面其它位置、离开控制台或主窗口失焦都关闭（浮层是置顶 HWND，失焦不关会悬浮在别的窗口上）。

## dump

| 组 | 字段 |
|---|---|
| 页面 | `page`（`control`/`monitor`/`settings`/`placeholder`/`profileConfig`/`powerWall`/`lighting`/`fan`/`display`/`appSettings`）、`group`、`groupState` |
| 主题 | `uiThemeMode`（`auto`/`light`/`dark`）、`uiDark`、`uiFollowAccent`、`trayThemeMode`（`auto`/`light`/`dark`）、`trayFollowAccent` |
| 一级页 | `tiles`、`tilePending`、`tileReady`、`tileUnsupported`、`tileUnknown`、`featuresKnown`、`catalogItems`、`catalogTakenOver`；本机 6/0/6/0/0、24/21 |
| 键锁/OSD | `keyWinLock`/`keyWinLockKnown`、`keyFnLock`/`keyFnLockKnown`、`keyOsd`/`keyOsdKnown`、`osdSeq`、`osdType`、`osdStatus`、`osdRunKeyPresent`、`osdProcessRunning`、`osdSyncError`、`shortcutRowCount`、`osdShowInFullscreen` |
| 显示 | `displayMode`、`displayModeKnown`、`displayModeCount`、`displayStaged`、`displayStagedFields`、`displayLocked`、`displayEditMode`、`displayRowCount` |
| 显示开关 | `displayManagement`、`displayManagementKnown`、`displayVendorConsole`、`displayVendorConsoleRunning`、`displayEffectState`、`displayEffectText`、`vendorConsoleEnabled`、`vendorConsoleKnown`、`vendorConsoleRunning` |
| 键盘背光 | `keyboardLedsEnabled`/`Known`、`keyboardColor`/`Known`、`keyboardColorRequested`、`keyboardBrightnessAc`/`Dc`/`Known`、`keyboardIdleTimerAc`/`Dc`/`Known`、`keyboardEffect`/`Known`、`powerPluggedIn`、`powerKnown` |
| 键盘暂存 | `lightingRowCount`（13）、`lightingStaged`、`lightingStagedEnabled`、`lightingStagedColor`、`lightingSelectedColor`、`lightingStagedBrightnessAc`、`lightingStagedBrightnessDc`、`lightingStagedIdleTimerAc`、`lightingStagedIdleTimerDc` |
| 灯条 | `lightbarColorAc`/`Dc`、`lightbarEffectAc`/`Dc`、`lightbarBreathing`、`lightbarProfileKnown`、`lightbarIdleTimerAc`/`Dc`/`Known`、`lightbarLastColorAc`/`Dc`、`lightbarLastEffectAc`/`Dc`、`lightbarSwitchAc`/`Dc`、`lightbarSwitchEnabled`（任一侧未熄灭的派生值：该侧 `Monocolor` 且颜色全 0 才算熄灭；无对应控件） |
| 灯条暂存 | `lightingStagedLightbarColorAc`、`lightingStagedLightbarColorDc`、`lightingStagedLightbarEffectAc`、`lightingStagedLightbarEffectDc`、`lightingStagedLightbarBreathing`、`lightingStagedLightbarIdleTimerAc`、`lightingStagedLightbarIdleTimerDc` |
| 性能 | `profile`、`profiles`、`profileCount`、`whisperFps`、`batteryCharge`、`profileConfigRows`、`profileConfigStaged`、`profileConfigLocked` |
| 功耗墙 | `powerWallRows`（4）、`powerWallStaged`、`powerWallLocked`、`powerWallRowDetail`（逐行 `label`/`values`/`gpuValues`/`changed`/`cpuChanged`/`gpuChanged`/`locked`，`values` 为 `PL1/PL2`、`gpuValues` 为 `TGP/DB`） |
| 风扇 | `fanStaged`、`fanLocked`、`fanRpm`、`fanPower`、`fanProfileSummary`、`fanCurveDefaultsKnown`、`fanCurveTableCount`、`fanCurveRowCount`、`fanCurveMode`、`fanCurveType`、`fanCurveKnown`、`fanCurveCustomized`、`fanCurveSelectedRow`、`fanCurveRowText`、`fanCurveStaged`、`fanCurveLocked`、`fanCurveNote` |
| 写/默认值 | `desired`、`lastWriteItem`、`lastWriteRequested`、`lastWriteObserved`、`lastWriteConfirmed`、`lastWriteError`、`lastWriteAtUtc`、`defaultsState`、`defaultsEntries`、`defaultsConfirmations`、`lastDefaultsUtc`、`defaultsApplied`、`defaultsFailed`、`defaultsSkipped`、`defaultsLastError`、`defaultsPath` |
| 写进度 | `writeActive`、`writeSource`（`settings`/`defaults`/`set-once`）、`writeState`、`writeTotal`、`writeDone`、`writeConfirmed`、`writeFailed`、`writeLastError`、`writeCurrentItem` |
| 测试写入 | `setOnceTotal`、`setOnceDone`、`setOnceConfirmed`、`setOnceFailed`、`setOnceLastError`、`setOnceResults`（逐项 `item`/`requested`/`observed`/`confirmed`/`error`/`timedOut`） |
| 消息 | `messageCount`、`lastMessage`、`lastMessageLevel`（`Ok`/`Wait`/`Error`） |
| 刷新/监控 | `lastReadUtc`、`lastRefreshOutcome`、`lastRefreshUtc`、`errorSource`、`refreshCount`、`requestError`、`firstMetricValue`、`metricsStaleNote` |
| 硬件遥测 | `monitorCpuUsage`、`monitorCpuTemp`、`monitorMemUsage`、`monitorMemTotal`、`monitorGpuUsage`、`monitorGpuTemp`、`monitorFanCpu`、`monitorBatteryPercent`、`monitorNetDownload`、`monitorStorageUsage`（显示文本）、`monitorCells`、`monitorFilled`、`monitorRawExpanded` |
| 启动恢复 | `restoreState`、`restoreError`、`restoreTotal`、`restoreDone`、`restoreFailed`、`restorePending`、`restoreAttempts`、`restoreSavedUtc`、`restoreStartedUtc`、`restoreFinishedUtc`、`restoreItems` |

- dump 字段直接来自最新快照或 UI 本地状态；`restore*` 只展示，不触发回放。
- 缺失字段按 `—` 或空串，不得回退默认值。
- 风扇页：`fanCurveRowCount` 是曲线表的可见点数（不含第 0 点与填充行）；`fanCurveRowText` 是选中行的显示文本，风扇转速按百分比输出。

## 构建与验收

- `build.cmd`。
- `NUCFix.Ui.exe --selftest staging\ui-selftest.txt`。
- `tools/gate/launch.ps1 -Phase <阶段标签> -Gate p3`：先跑 `build.cmd`，失败即停；提权整条跑完，装补丁 → Core/UI 验收 → 还原。逐项日志在 `staging\p3.log`，摘要追加 `docs\gate-runs.md`。
- p3 覆盖：Core/UI/OSD 自检、真实后端写项往返与还原、CPU 与显卡功耗墙、互斥/键锁/屏显、显示模式与五模式色彩、键盘背光/灯条（含每侧效果、`lightbarEnabled` 捕获与恢复、`Rainbow`+`0|0|0` 仍亮的整灯关闭边界、记忆跨 Core 进程恢复）、风扇模式与曲线（含负载下的物理旁证）、`--set-once` 30 项、启动回放七组状态文件、OSD 条件自启与监督、热键钉住与还原、控制台驻留（关窗留进程、释放单客户端、再次启动唤醒、退出按钮结束进程）、引用表、指标、busy/接管/优雅关闭、基线与事件；项数以 `docs/gate-runs.md` 最新行为准。
- 人工观察：OSD 外观与不抢焦点、全屏抑制、淡入淡出与历史行（1.5 秒内连按 CapsLock：上一条上移变淡、第三条让最早一条退场、各条按自己的时限消失）；裸按 CapsLock/NumLock、Fn+NumLock、UI 改数字键盘与外接键盘均即时弹且不重；Tab/Shift+Tab 焦点不动、按 Alt 无虚线框、热键录入框仍能录 `Ctrl+Shift+Alt+K`。

## 边界

- UI 只发意图：写请求经 Core 36 个数据写项白名单 `set` 执行并回读；`profileNext`/`benchmarkToggle` 两个命令项供 OSD 热键和测试使用。
- 六格全部可用；设备不支持、目录未知与特性未知不渲染控件、不发写请求。
- 风扇接管实时转速、默认曲线只读与六张曲线表的编辑（补丁在缺口接管，`GetFanCurve`/`SetFanTable` 本身仍是厂商缺陷，不修），顶部摘要三档当前风扇策略并提供性能档位高级设置跳转。
- 快捷开关接管 Windows 键、Fn 锁定、触控板切换键、屏显提示；数字键盘与全屏吐司/热键是 UI 本地效果，不进期望状态；厂商 NumPad 写项不接管。
- 显示设置接管组件开关、色彩管理、模式选择、五模式色彩编辑与恢复默认；物理生效依赖厂商色彩组件，屏蔽态只改存档与注册表。
- 灯效接管键盘整灯/单色/两侧亮度/两侧空闲与灯条每侧颜色/效果、全局呼吸、两侧空闲、分侧开关；分侧开关行只暂存该侧颜色与效果，`lightbarEnabled` 是 Core 写项、UI 不渲染也不发；键盘开关关闭时回放只应用关闭与空闲；灯条熄灭以 `Monocolor` + `0|0|0` 回放。
- 狂暴互斥由 UI 锁灰与 Core 写入口双层保证；Whisper 先风量后帧率。
- 安装器创建开始菜单快捷方式并在安装结束拉起 UI；UI 不设登录自启，后台由 `NUCFixCore` 承担。
