# NUC Rebuild 实施计划

## 目标

替换已停止维护的 Uniwill 驱动服务与 NucSoftwareStudio 控制台，交付一套可安装、可回滚、前端不卡顿的方案。

实现路径不是重写驱动，而是：

```
新控制台 UI (WPF)
    ↓ 命名管道 IPC
NUCFix.Core (Windows Service)
    ↓ WCF duplex client（单连接、单写者）
经过窄范围修补的 UniwillService
    ↓ 原生 DLL / ACPI / 性能驱动
设备
```

范围外的内容：重写 UniwillService、替换 Intel NUC Performance Driver / Watchdog Timer Driver、修改 WindowsApps 包内文件。

## 技术选型

| 层 | 选型 | 理由 |
|---|---|---|
| 运行时 | .NET Framework 4.8 | Windows 10 19045 自带；Core 需要作为 WCF 客户端 |
| UI | WPF | 原生、无额外运行时 |
| 后台 | Windows Service (SCM 注册) | 开机自启、生命周期可控 |
| IPC | 命名管道 | 同机、低开销、无网络暴露 |
| 反编译修补 | dnlib / Mono.Cecil + ILSpy | IL 级定点注入，可校验 |
| 安装器 | 独立 C# 控制台 + 状态机 | 事务化，任一步失败自动回滚 |
| 辅助脚本 | PowerShell 7，只做查询与导出 | 不承载安装逻辑 |

不引入 Electron、Python 或任何需要长期维护的脚本运行时。不使用批处理做文件覆盖。

## 目录结构

```
src/NUCFix.Patcher      控制台：snapshot / verify / patch / rewrite / restore
src/NUCFix.Core         Windows 服务：单连接、队列、状态缓存、崩溃收敛
src/NUCFix.Ui           WPF 前端，只发意图，不写硬件
src/NUCFix.Contracts    WCF 客户端契约克隆（IntelSDK DTO、WCFService 接口）
src/NUCFix.Installer    事务化安装 / 卸载状态机
patches/                声明式补丁规格
baseline/               快照产物：manifest、文件副本、注册表导出、驱动包导出；启动项只记 Uniwill/NSS 相关值
staging/                补丁工作区：产物与探针，可随时重建
tools/inspect           元数据、IL 与契约形状阅读器（Cecil）；Inspector.exe 由 build.cmd 产出
tools/repro             崩溃探针、契约对拍、订阅压测客户端；ReproClient.exe 由 build.cmd 产出
tools/core-cli          管道命令行客户端
tools/p2                Core 提权验收脚本
tools/p3                UI 提权验收脚本
tools/p4                安装器提权验收脚本
tools/e2e               真机端到端验收脚本
tools/p*/launch.ps1     提权入口：要求 pwsh 7，以管理员运行同目录脚本并回传退出码
tools/gate              验收串联入口：按 PLAN 顺序跑 build.cmd 与指定阶段门，结果追加到 docs/gate-runs.md
--selftest              进程内检查：Core、UI、安装器三个 exe 内置
docs/                   取证报告、Core 与 UI 接口文档、阶段验收记录
build.cmd               csc 构建入口
```

## 阶段与验收门

任何阶段未通过验收门，不进入下一阶段。执行方式：`tools/gate/launch.ps1 -Phase <阶段> -Gate <p2|p3|p4|e2e>`，它先跑 `build.cmd`，失败即停且不执行阶段门，通过后运行该阶段的门脚本并把结果追加到 `docs/gate-runs.md`。

| 阶段 | 目标 | 产出 | 验收门 |
|---|---|---|---|
| P0 取证 | 冻结事实，禁止靠猜测设计 | 驱动包导出、反编译报告、崩溃复现脚本、`docs/recon.md` | 能稳定复现崩溃并定位到具体回调边界；路径、哈希、服务配置、启动项全部写入 manifest |
| P1 补丁闭环 | 只修异常逃逸边界 | `NUCFix.Patcher` + `patches/` 补丁规格 | 修补后持续运行无崩溃、无静默丢命令；`restore` 后与原文件逐字节一致 |
| P2 Core | 稳定适配层 | 服务 + 管道 + 命令行测试客户端 | 全程单客户端连接；强杀 UniwillService 后 Core 收敛恢复；UI 不在时硬件策略不丢失 |
| P2.1 Core 加固 | 冻结 P3 依赖的 IPC 与队列语义 | 修好的 Core、`--selftest`、扩充后的 p2 验收 | `--selftest` 全绿；`watch` 可 `cancel` 且同连接继续请求；同管道第二个 Core 被拒；清停服务后 Core 自行拉起；p2 全 PASS |
| P2.2 Core 抗阻塞 | 写路径与停机有确定上界 | 有界写、停机预算、探测语义、`stale`、日志字节计数 | 不读管道的客户端不占死名额；新客户端 5 秒内可用；`sc stop` 5 秒内返回；`--selftest` 覆盖 Engine 层；p2 全 PASS |
| P2.3 Core 占名收尾 | 占名失败有确定结论，写路径区分忙与卡死 | 监听预检、互斥体命名隔离、应答等待、构建复制校验 | 实例占满时 5 秒内退出 5；`--pipe log` 可启动；卡死会话被关闭并释放名额；构建复制失败返回非零；`--selftest` 与 p2 全 PASS |
| P2.4 Core 收尾 | 最小修复文档与观测缺口，冻结 P3 首屏语义 | CLI 参数容错、accept 日志复位、`everConnected`、busy 预算、Core 崩溃断言 | 文档中的 `stall` 用法可用；`everConnected` 正确；验收窗口内无涉及 `NUCFix` 的 `.NET Runtime` 事件；`--selftest` 与 p2 全 PASS |
| P3.1 监控面板 | 二级页与 IPC 客户端 | 监控面板、首屏状态、busy 重试、状态转储 | UI 不引用 Contracts/WCF；实时数据可见；busy 可重试；强杀 UI 不影响 Core；优雅关闭由 P3.1.1 验收；`--selftest` 与 p3 全 PASS |
| P3.1.1 UI 契约收口 | 把 UI、文档与验收门对齐，修窄竞态 | `stale` 消费、`metrics` 形状断言、优雅关闭门、busy 兜底、请求错误隔离、未知值归一 | UI 自检与 p3 全 PASS；关闭窗口路径实测；实时 `firstMetricValue` 非空；无新增事件 |
| P3.1.2 新鲜度与错误闭环 | 统一设备读取时间与刷新错误，修 Core 遗留 | Core `lastReadUtc`、refresh 结果对象、异常类型保留；UI 上次读取、错误明细、写入释放、显示名；`--refresh-once` | 后端不可达时上次读取不前进；stale 提示持续；Core/UI 自检与 p3 全 PASS |
| P3.1.3 提示语义收口 | 修正读取口径、提示优先级与未读到时的显示 | stale 文案分叉、错误优先级/过期、`errorSource`、布尔格 gate、假管道 stale、去别名 | 探针主行给设备错误且 stale 锁存；UI 自检与 p3 全 PASS |
| P3.1.4 刷新结果与字段有效性 | 阻断 watch 清除请求结果，补齐布尔未知态与门断言 | `lastRefreshOutcome`、三个字段有效位、MainWindow 时间推进回归、busy 文案 | 推送推进 `lastReadUtc` 后刷新结果仍保留；真实/探针门无条件断言；Core/UI 自检与 p3 全 PASS |
| P3.1.5 刷新尝试收口 | 让持久终态可判断新旧，并让未发出的刷新可观测 | `lastRefreshUtc`、历史口径、无连接刷新记账、健康样本等待、Core 自检门 | 时间与发送失败均有断言；真实门等到健康样本；Core 50 项与 p3 31 项全 PASS |
| P3.1.6 仓库字节与门禁收口 | 保证干净克隆可还原，并消除门禁与文案误报 | `.gitattributes`、baseline 重新入库、Core 项数下限、`--refresh-once` 有界重试、busy 文案、死分支与门禁文档 | 克隆哈希一致且 `restore --dry-run` 为 0；p3 31 项；验收后提交且工作树干净 |
| P3.1.7 重试与基线哨兵 | 只修两条 P1：partial fresh 可重试、仓库 baseline 持续校验 | 未健康才补发、装补丁前 `restore --dry-run --stop-service` | `fresh + lastError` 能补发且健康后停止；p3 32 项全 PASS |
| P3.2.1 Core 写路径 | 五项白名单命令经 Core 单写者队列 | `set` 协议、按项回读、内存期望状态、`CoreCli set` | 写只从 Core 发出；五项真机回读一致；p3 写段 PASS |
| P3.2.2 控制台一级页外壳 | 页面宿主、六格占位与三底栏 | 页面宿主与导航、六格占位、消息条与历史、恢复默认值骨架、监控二级页返回、dump/自检 | UI 不引用 Contracts/WCF；六格进入只读占位；无设置控件与写路径；p3 全 PASS |
| P3.2.3 能力目录与分组控件 | 按能力分组的模块网格，性能/电池转可用 | 能力目录消费、四态占位、五项控件、请求关联与超时、真实默认值、UI 写段 | UI 不引用 Contracts/WCF；五项经 UI 写入并回读一致；未接管与设备不支持的格子不可操作；p3 52 项全 PASS |
| P3.2.4 性能语义修正与性能配置页 | 基准互斥、Whisper 双控制、三档性能配置、充电上限 | 基准锁灰与 Core 守卫、Whisper 风量/帧率、三级性能档位高级设置页、自定义充电上限、默认值 v2、目录 22/8 | 后端接受冲突写入但互斥由 UI/Core 双层拒绝；非自定义档位不发送自定义上限；p3 58 项全 PASS |
| P3.2.5 电池模式与上限语义修正 | 按厂商后端修正 Core/UI/门禁对电池模式与上限关系的理解 | 去掉 Core 预设联动与二次校验、UI 存档值显示与记忆、p3 恢复与断言、文档口径、P3.3 范围收窄 | 模式写入只改 Mode 并保留存档上限；自定义只在 Custom 下写入；门禁结束恢复 AcMode + 存档原值 |
| P3.3 启动恢复 | 开机后不依赖 UI 恢复已确认状态 | Core 的期望状态、稳定窗口检测、启动回放 | 无 UI 时服务稳定 30 秒后按上次确认状态回放；回读一致；失败不覆盖最后有效状态 |
| P4 安装 / 卸载 | 事务化 | 状态机安装器 | 每个阶段注入故障都能自动还原；卸载后哈希、服务配置、启动项全部回到基线；p4 73 项全 PASS |
| P5 功能替换 | 逐功能接管 | 风扇曲线、LED、电源策略等模块 | 每项真机验证通过才上线；接管只把对应格子由占位转为可用，不改一级页版式；未接管格子显式标注不可用 |
| P5.1 快捷开关 | 接管 Windows 键与 Fn 锁定，建立 P5 的取证与回放模板 | 两项白名单写命令、键状态缓存、1 秒同键间隔、期望状态文件与回放、快捷开关设置页 | 两项经真机写入/回读/还原；同键快速回写被间隔保护；状态文件与启动回放可见；p3 77 项全 PASS |
| P5.2 显示模式 | 接管已保存显示模式的选择，建立回调式回读模板 | `displayMode` 白名单写命令、5 个保存模式、回调回读、期望状态与回放、显示页 | 模式写入/回调回读/还原一致；状态文件与回放可见；一级页 4 ready/2 pending、目录 23/11；p3 78 项全 PASS |
| P5.3 键盘灯光 | 接管整灯开关、单区单色与两侧亮度，建立注册表回读与关闭态回放门 | 四项白名单写命令、AC/DC 亮度、暖色归一、关闭态回放跳过、灯效页 | 开关/颜色/亮度写入回读一致；关闭状态下写灯效不改 `Power`；关闭态回放不点亮；一级页 5 ready/1 pending、目录 24/12；p3 88 项、p4 73 项全 PASS |
| P5.4 暖色与空闲熄灭 | 尊重厂商暖色缩放，补键盘空闲熄灭两套档位 | 颜色请求/实际分离、重复写入跳过、状态文件 v2 迁移；AC/DC 空闲定时器六档、快照/回放/灯效页两行 | 暖色请求与 profile 实际分离且不重复变暗；空闲 AC/DC 分侧回读；关闭态回放只跳过颜色/亮度；p3 90 项、p4 73 项全 PASS |
| P5.5 审查修复 | 修掉第三方扫描中确认且可达的逻辑漏洞 | `patcher` 规格契约拒绝与 manifest 原子写、安装器回滚阶段门与厂商重启、Core 发布守卫、管道探测有界读与负数夹取、UI 断连只读与显示模式去兜底 | 合规规格仍生成逐字节相同的 IL，坏规格退出 2；`snapshot` 原子写不留 temp；回滚在 `snapshot` 阶段跳过基线校验；自检与 p2/p3/p4/e2e 全 PASS |
| P5.6 风扇 | 接管三档 AC/DC 风扇模式与厂商默认曲线只读展示，曲线编辑记入延后 | 目录 `fanPower` 转已接管、默认曲线进程内只读缓存、风扇页（模式三行 + 实时转速 + 16 点只读表） | 风扇模式经 `profileConfig` 写入回读一致且不改活动档位；默认曲线 12 表 × 16 点且读取前后转速连续；一级页 6 ready/0 pending、目录 24/13；p3 97 项、p4 73 项全 PASS |

| P5.7 光条 | 接管光条 AC/DC 单色、全局呼吸与两侧空闲熄灭，彩虹与真开关记入延后 | 五项白名单写命令、`lightbarSingleColor` 转已接管、进程内开关记忆、灯效页光条分区七行 | 两侧颜色/呼吸/空闲写入回读逐值相等且未写侧不变；`0|0|0` 熄灭保留记忆；目录 24/14、灯效页 13 行；p3 105 项、p4 73 项全 PASS |

| P5.8 屏显 | 接管 OSD：不只是翻厂商标志，本项目自带屏显渲染；两个死项移出目录 | `keyOsd` 白名单写命令与注册表回读、`OsdNotification` 进缓存、第二条只推管道 `NUCFix.Osd.v1`、独立屏显进程 `NUCFix.Osd.exe`（置顶不抢焦点、1.5 秒自动隐藏）、UI 管条件自启键与进程、目录移除 `batteryChargeRate`/`keyNumPad` | 开关写入回读与注册表 `Enable` 逐值相等；开启态写键锁 `osdSeq` 递增、关闭态不递增；自启键与进程随开关增删并回到起点；目录 22/15、快捷开关页 3 行 |

| P5.9 厂商色彩组件 | 提供屏蔽/恢复厂商色彩组件的能力，恢复组件本身 | `src/Shared/ConsoleComponent.cs` 落位知识、Core `vendorConsole` 布尔写项（只改名不写字节、按映像路径 bounded kill）、Patcher 识别改名对（verify 豁免、restore 归一、prune 保留） | 屏蔽后目标名在位、原名不存在、无该进程、哈希等于原厂；启用后名字互换且进程不立刻出现；任意开关态下卸载/回滚后 verify 回 match |

| P5.10 显示色彩 | 接管 5 个已保存模式的全量色彩编辑、恢复默认与色彩管理总开关 | `displayModeConfig` 复合串、`displayModeRecover`（瞬时项、先校验索引）、`displayModeManagement`、`DisplayColorState` 注册表回读、独立显示页 | 逐模式写入后 `GetSavedDisplayModes` 与注册表逐字段相等且未写模式不变；恢复默认回到出厂值；非法索引被拒不触硬件；目录 23/17 |

| P5.11 观察窗反馈 | 首轮人工观察窗九条反馈：开关语义、吐司形态、极性补测、性能键响应 | Win 键行反转为启用开关、吐司面板减半与状态重弹、亮度三档与 Caps 系统态映射、全屏抑制偏好（UI 本地注册表 + OSD 前景检测）、性能键事件触发 profile 重读、PowerAdapter/NumPad 取证结论落文档 | 反转后写值与显示自洽；偏好不进 Core 写队列且应用落注册表；全屏下默认不画；热键改档 UI 无需 refresh 跟随；复测窗人工确认麦克风方向与观感 |

| P5.12 审查修复 | 收前三条确认缺陷：显示色彩应用路径、屏显生命周期、会话名额 | `displayModeConfig` 本地校验与 MainWindow 集成门、显示页效果状态文本与 dump、OSD 帧 `known` 与推帧判据、UI 屏显进程监督与冷却、会话帧写看门狗与首请求握手超时 | 色彩编辑经 UI 应用到达 Core 并回读一致；未知帧不退出、进程被杀后重拉；不读或静默的会话在预算内释放名额；p2、p3 全 PASS |

| P5.13 审查修复（续） | 收剩下两条：改名对双向、worker 顶层护栏 | `IsRenamePair`/`CounterpartPath` 双向且目录限定、verify 双向豁免、restore 双向归一、prune 严格豁免、worker 循环体护栏与三处枚举/日志边界 | 两个 T0 方向的安装/屏蔽/卸载/回滚都通过且 verify 回 match；prune 不删仅存的组件目录项；worker 异常不带崩进程；p2、p4 全 PASS |

| P5.14 狂暴改名与吐司着色 | 产品面改名与吐司句内分段着色 | `OsdText.Segment`/`Join` 纯函数与颜色常量、`OsdOverlay.Present` 填 Inlines、`Label` 读实际 Run、UI 与文档中文字面改名 | 三档整串加粗上色、开关类与电源只染状态词；内部标识符与错误串不变；OSD 自检覆盖分段与渲染等价；p2、p3 全 PASS |

| P5.15 基准吐司与记忆 | 基准没有厂商上报点，Core 合成帧 | `SetOsd(type,status,origin)` 共用序号轴、`SetBenchmark` 变化时合成、自动退基准抑制双弹、`benchmarkPrevProfile`/`whisperPreProfile` 进程内记忆 | 开启弹狂暴模式、关闭回放前一个档位；记忆未知降级；重复值不重弹；p2、p3 全 PASS |

| P5.16 屏显常驻与全局热键 | 热键由屏显进程承载并常驻 | 屏显管道改双向收意图、`profileNext`/`benchmarkToggle` 命令写项、message-only 窗口注册热键、`DecideFrame` 与 `OsdSyncAction` 含热键 | 轮切完全对齐厂商键；关屏显不杀热键、两者都关才退出；白名单 29；p2、p3、p4 全 PASS |

| P5.17 热键录入与冲突检测 | 设置页可自定义绑定并查冲突 | `HotkeyBox` 录入控件、`HotkeySpec` 解析/保留/内部互撞/试注册分类、快捷开关页 7 行 | 冲突分 self/external/invalid；本地偏好不进 Core 写队列；p2、p3 全 PASS |

| P5.18 扫描核查与最小修复 | 消掉回滚锁死、热键静默失效、手动降级还原留停服务 | 回滚先还原厂商二进制再恢复 NSS、热键只重试失败项且日志去重、降级还原停服务前预校验并在失败出口拉起、断连意图弹「控制服务已断开」 | 全屏取屏与 prune 异内容 `.bak` 两条经核查为误报，不改代码只写不变量；p4 新增中断残留回滚用例；p2、p3、p4 全 PASS |

| P5.19 小键盘 | 厂商 NumPad 写项实测无硬件效果，改由 UI 在用户会话控制系统 NumLock | `SystemNumLock` 读 toggle 与模拟一次 `VK_NUMLOCK`、数字键盘行改为 UI 本地效果、屏显 `NumPad` 取系统 toggle、厂商写项不进白名单与目录 | UIA 往返真的翻转系统 toggle（脚本侧独立读取）并还原；改键区出数字经人工确认；目录仍 23/17、白名单仍 29；p2、p3、p4 全 PASS |

P1 的补丁范围限定在单个客户端通知边界：捕获 `CommunicationException`、`WebSocketException`，移除失效会话。不把定时器或主循环包进宽泛的 `catch (Exception)`——那样只是不再崩溃，命令会静默丢失。

## P2.1 Core 边界

P3 直接消费 Core 的管道与队列语义，这些不变量先固定下来，实现细节见 `docs/core.md`。

启动拒绝的退出码：`3` 端点不是回环地址、`4` 同一管道名已有实例、`5` 管道名被其它进程占用或所有实例已满。

- **单实例。** 管道名派生 `Global\NUCFix.Core.instance.<pipe>` 互斥体；启动前再以客户端身份探测管道名，能连上即拒绝；探测放行后同步预建首个监听实例，建不出来直接退出 5。显式 `--pipe` 指定其它名字时互不影响。
- **会话化管道。** 读取线程处理请求，`watch` 在独立写线程推快照，写操作串行化；`cancel` 可在订阅期间停止快照流；有界流到期只发 `stopped`，连接保持可用，客户端断开即释放唯一名额。服务端句柄必须是 `PipeOptions.Asynchronous`：同步句柄的 I/O 在文件对象上串行，读阻塞会让写发不出去。
- **队列合并。** 同 key 的未执行请求替换 Body（后来者胜）；已取走的请求另起一项，不覆盖在途结果；队列关闭后拒绝新请求并清空未执行项。
- **刷新语义。** 未连接时直接返回缓存（不阻塞、不诱发超时），已连接时在工作线程真正重读；分项读取部分失败仍保持连接，但把 `refresh partial: ...` 写进 `lastError`；全部失败或通道失效才判连接失败。断连时 `connectedSinceUtc` 输出空串。
- **停机顺序。** 断管道 → 停 worker（服务拉起改为 500 ms 轮询，不再阻塞 15 秒）→ 断开通道并发送 `StopMonitoring` → 关队列；首次 Ctrl+C 优雅停止，第二次立即退出。
- **地址限制。** 只接受 `ws`/`http` 且回环主机。
- **日志与构建。** 日志 4 MB 轮转到 `core.log.1`；`build.cmd` 每段编译失败即返回非零。

### 验收门

`build.cmd` 返回 0；`NUCFix.Core.exe --selftest` 全绿；`tools/p2/p2.ps1` 覆盖下列场景且全 PASS：

- `--selftest`：队列合并与在途替换、`Close` 清理、断连时间戳、快照 JSON 往返。
- `CoreCli watch` 持续 6 秒后退出，随后 `status` 可用（名额释放）。
- `CoreCli watchcancel`：同一连接上 `watch` → `cancel` → `status` 全部应答。
- `watch` 中途强杀 CLI，Core 存活。
- 同管道名启动第二个 Core，退出码 4，原实例不受影响。
- 另一进程先占住管道名时 Core 退出码 5。
- 清停（非崩溃）`UniwillService` 后 Core 自行拉起并重连，日志出现 `requested UniwillService start`。
- 强杀前现取服务 PID；崩溃事件按 ID 1026 且消息含 `UniwillService` 统计。

结束时 `NUCFix.Patcher verify` 回到基线，`UniwillService` 处于运行状态，无新增 1026 事件。

## P2.2 Core 抗阻塞

写路径和停机都要有确定上界，不能把「客户端活着但不读」变成 Core 的死锁。

- **有界写。** `Session` 的写操作分档等待：快照帧 `TryEnter(_writeGate, 200)`，拿不到就丢帧并继续；请求应答等 3 秒，仍拿不到锁或写失败才结束会话。`Close()` 不再取写锁（只置 `_closed`），因此读线程退出时不会因为写线程卡死而走不到 `_activeClient = 0`。读线程本身也可能永远醒不来（客户端不读也不发请求），所以另有会话看门狗：每 500 ms 检查，帧写在途达到 3 秒或连接后 10 秒无任何请求即结束该会话并释放名额。
- **卡死写线程的处理。** `StopWatch()` 返回是否在 1.5 秒内停住；`StartWatch` 与 `cancel` 遇到超时直接结束会话，而不是照常起新线程让两帧抢同一把锁。
- **探测语义。** `PipeNameInUse` 只有「连上」才算占用；`UnauthorizedAccessException` 记警告后照常启动——否则一个无关用户进程占住同名管道就能让服务版 Core 永久起不来。单实例仍由互斥体保证。
- **停机预算。** worker 的 `Join` 从 20 秒降到 5 秒：`TryStartService` 已是 500 ms 轮询并检查停止标志，WCF 调用在途时由 `TryConnect` 各阶段的 `_running` 检查尽快放弃。`OnStop` 总耗时目标 < 10 秒，远离 SCM 的 30 秒。
- **refresh 协议。** 未连接时不再入队，直接在管道线程返回缓存；应答增加顶层 `stale` 字段，UI 的「重新读取」可以区分「真的读了」与「给的是旧值」。
- **日志。** 按 UTF-8 字节数计大小；多进程写入用 `Global\NUCFix.Core.log` 互斥体串行化，避免计数失真与轮转互相踩。
- **构建。** `build.cmd` 末尾的 `ERR` 变量已是死代码（每段都自带 `exit /b 1`），删除。

### 验收门

`build.cmd` 返回 0；`--selftest` 全绿且新增 Engine 层用例；`tools/p2/p2.ps1` 在 P2.1 基础上补：

- `CoreCli stall`：连接后订阅 200 ms 流但完全不读，持续到服务端 64 KB 缓冲写满；看门狗在帧写预算内结束该会话，客户端仍连着且未发 `cancel` 时新客户端就能拿到 `status`，Core 进程不变。连上后一个请求都不发的客户端在握手预算内被结束。
- `--selftest` 中的 Engine 用例：同管道第二个 Engine 退出码 4；无后端时 `refresh` 2 秒内返回且 `connected:false`；`Stop` 在 10 秒断言内返回。
- `sc stop NUCFixCore`（服务模式）在 10 秒内完成，`UniwillService` 无新增 1026 事件。

## P2.3 Core 占名与收尾

启动期占名失败必须是一次可诊断的拒绝，不能先报启动成功再无限刷 accept 错误；P3 的 UI 会同时消费 `watch` 与零星请求，应答等待从此与快照丢帧分开。

- **监听预检。** `PipeServer.Start` 同步创建第一个监听实例并交给 accept 循环；创建失败（名字被其它进程的实例占满、ACL 拒绝、句柄耗尽）返回错误，`Engine.Start` 记一条具体原因并退出 5，不再写 `core started`。accept 循环保留 500 ms 重试，但同一错误按 10 秒节流，避免日志被无限灌满。
- **互斥体命名。** 实例锁改为 `Global\NUCFix.Core.instance.<pipe>`，会话内回退同名 `Local\` 前缀；与日志互斥体 `Global\NUCFix.Core.log` 不再重叠，`--pipe log` 不会自撞退出 4。
- **应答等待。** 写锁等待分两档：快照帧 200 ms，拿不到就丢；请求应答 3 秒，仍拿不到或写失败才结束会话。写入开始时记录时刻，应答失败时日志带上在途毫秒数；写线程是否卡死仍由 `StopWatch` 的 1.5 秒 join 判定。
- **自检阈值。** `Stop` 断言为 10 秒，与 worker join 的 5 秒预算脱钩。最坏停机为 pipe 停止 0.3 秒 + join 5 秒 + `StopMonitoring` 受 `SendTimeout` 10 秒 + 通道关闭 2 秒，约 17 秒，仍低于 SCM 的 30 秒。
- **构建复制。** `build.cmd` 对 `Contracts.dll` 与 `Mono.Cecil.dll` 的副本写入检查 `errorlevel`；目标被占用或权限不足时构建非零退出，不再留到运行期 `FileNotFoundException`。
- **验收断言。** `p2.ps1` 的 stall 步骤改为硬断言：输出含 `eof=True` 或 `connection closed by core` 才算通过；两者都没有即失败。

### 验收门

`build.cmd` 返回 0；复制目标被锁定后返回非零；`--selftest` 全绿；`tools/p2/p2.ps1` 在 P2.2 基础上补：

- 外部进程以 `maxInstances=1` 占住唯一实例（已监听且已被客户端连接）时，Core 在 5 秒内退出 5，日志无 `core started`，无连续 accept 错误。
- 外部进程仅监听、实例空闲时，保留现有探测路径，Core 退出 5。
- `--pipe log`：控制台 Core 正常启动，`CoreCli status log` 可读，停止后进程退出。
- 卡死客户端：stall 断言会话被服务端关闭，名额在 5 秒内释放，Core 存活。
- 结束时与 P2.2 相同：`NUCFix.Patcher verify` 回基线、`UniwillService` 运行、无新增 1026。

## P2.4 Core 收尾与 P3 前置

只做最小修复：不动服务启动语义、不重构既有结构；P3 首屏需要的 snapshot 字段与 `busy` 契约在本阶段定稿。

- **CLI 参数。** `watch`/`stall` 的秒数改用 `TryParse`，非法或负数落默认（`watch` 5 秒、`stall` 20 秒），消除未捕获的 `FormatException`；`docs/core.md` 的 `stall` 示例补上管道名。
- **accept 日志复位。** 接受成功时同时把 `lastLogUtc` 清回 `DateTime.MinValue`；只改这一行，使「首个失败必记」与注释一致。该路径无端到端测试，由代码审查覆盖。
- **应答丢弃诊断。** 在途毫秒为 0 时改记 `gate released just before timeout`，不再输出误导性的 `0 ms in flight`；有在途毫秒时保持原文。
- **冷启动语义。** snapshot 增加 `everConnected`：`SetConnected(true)` 置位，断开不清零。UI 首屏用 `everConnected=false` 且 `lastError` 为空表示正在连接，其余 `connected=false` 表示服务异常；`connectedSinceUtc` 语义不变，`docs/core.md` 的 snapshot 字段表同步。
- **busy 预算。** 旧会话卡在 `refresh`（≤5 秒）或应答写（≤3 秒）时，新客户端会连续收到 `busy`，叠加写线程 join 与释放约 8–10 秒。该预算写入 `docs/core.md`，P3 的 UI 把 `busy` 当可重试错误、退避不少于 10 秒。
- **Core 崩溃断言。** p2 的 `.NET Runtime` 统计增加 `NUCFix` 过滤并以失败计。服务模式拒启的退出码断言不做：需要额外的占名与 SCM 场景，对现有门收益不足；`CoreService` 不动。

### 验收门

`build.cmd` 返回 0；`--selftest` 全绿（`SnapshotLifecycle` 新增 3 条 `everConnected` 断言）；`tools/p2/p2.ps1` 在 P2.3 基础上补：

- `CoreCli watch <pipe> abc` 不抛栈，按默认 5 秒推流并正常退出；`CoreCli stall <pipe> 5` 输出 `stalled 5s`。
- 不可达后端的 Core：snapshot `everConnected=false`；连上真实后端后为 `true`。
- 验收窗口内涉及 `NUCFix` 的 `.NET Runtime` 事件为 0，非零即失败。
- 其余 P2.3 项保持；结束时 `verify` 回基线、`UniwillService` 运行、无新增 `UniwillService` 的 1026 事件。

## P3.1 监控面板（二级页）

WPF 纯代码（无 XAML、无 MSBuild），只消费 Core 的管道快照；工程不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，UI 进程没有硬件写路径。窗口标题为「NUC控制台」，当前一级页为六格控制台，监控面板作为二级页保留；分组控件与能力目录在 P3.2.3 接入。`NUCFix.Core.v1` 是默认管道名，不是 Core 版本，界面不显示。

- **窗口。** 连接状态、服务进程、重连次数、性能配置、基准模式、被动散热、充电上限、NVIDIA Whisper Mode、灯效、功能项、最近问题与全部运行数据；刷新按钮只发 `refresh`。
- **管道客户端。** 单连接订阅 `watch`（默认 1 秒），后台读线程 + 写锁；`busy` 退避 10 秒，断线按 1/2/4/8/10 秒重连；关闭窗口释放唯一名额。
- **首屏。** 无快照且管道连接中为「正在连接控制服务」；管道已连但服务未连上且无错误为「正在读取设备状态」；`everConnected=false` 且有 `lastError` 时显示用户可读的故障原因；曾有连接后断开为「设备连接中断，重试中」；`busy` 为「控制服务正忙，稍后重试」。
- **可测性。** `--selftest` 覆盖状态分类与 JSON 解析；`--dump-state <path>` 每秒写当前状态；`--pipe` 指定管道用于探针 Core。

### 验收门

`build.cmd` 返回 0；UI `--selftest` 全绿；`Inspector.exe refs` 确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；`tools/p3/p3.ps1`（提权）：

- 装补丁 → Core 连真实服务 → UI 在 30 秒内显示运行中、指标数 > 0、快照计数递增；截图留档。
- 第二个 UI 在 15 秒内进入 `busy`；强杀第一个 UI 后，第二个在 25 秒内接管并显示运行中；Core 存活、`UniwillService` 的 PID 不变。
- 探针 Core（不可达端点）：UI 显示设备服务不可达，`everConnected=false`。
- 强杀 UI 后 Core 仍可回答 `status`；优雅关闭由 P3.1.1 补验。结束时还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.1 UI 契约收口

P3.1 的 UI 已能连接 Core 并显示快照，但 `stale`、`metrics` 形状与优雅关闭还没有被消费者或验收门钉住；`busy` 拒绝和请求级错误各有一处窄竞态与错误分类。只修这些边界，不改 Core 协议、不增加控制命令、不改页面结构。

- **refresh 的 stale。** UI 消费 refresh 应答顶层的 `stale`：stale 帧仍应用缓存数据，但不推进页脚「上次更新」、不增加快照计数，并明确显示这次没有读取设备。页脚文案由 `UiState` 生成，`--selftest` 覆盖 stale 与非 stale 两种结果；`docs/ui.md` 同步。
- **metrics 形状。** `docs/core.md` 明确 `metrics.<Type>` 是对象，`fields` 才是原始 `Data` 键值对，另带 `updatedUtc` 与 `ageMs`。Core `--selftest` 断言 `metrics.Fan.fields.fan0` 的值；UI `--selftest` 同时断言正确形状可渲染、缺少 `fields` 时 `firstMetricValue` 为空；`--dump-state` 增加 `firstMetricValue`，p3 在实时快照上断言非空。
- **优雅关闭。** p3 的最后一步改用 `CloseMainWindow()`，断言 UI 在 3 秒内退出、Core 在 10 秒内回答 `status`、服务 PID 不变；强杀只保留在「第二个 UI 接管」步骤。`docs/ui.md` 的「关闭 UI」由此成为已执行的断言。
- **busy 竞态。** watch 写入失败时先尝试读取首行；读到 `busy` 仍按 10 秒退避，读不到才按断连退避。Core 的拒绝路径不改，不为拒绝连接增加等待。
- **请求级错误。** 订阅期间收到 `ok:false` 只更新页脚提示，不结束会话、不触发重连；`stopped` 仍按订阅结束处理。`CorePipeClient` 用 `UiState.IsRequestError` 区分请求错误与连接错误，UI `--selftest` 覆盖该分类；`docs/ui.md` 写明两者的区别。
- **未知值。** `Unknown` 在 `UiState.Field` 归一为 `—`；电池与 Whisper 在模式未知时只显示数值。`ProfileIndex` 是枚举名（`Balanced` 等），不是数字索引；中文显示名在 P3.1.2 统一建立，P3.2.3 的控制集合复用。
- **门的算术。** 第二个 UI 的接管等待从 25 秒放宽到 30 秒；`otherRuntime` 改为按消息排除 `UniwillService` 与 `NUCFix`，不再用 1026 数量与全部事件数相减。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1 基础上补：

- `metrics`：实时快照 `metrics > 0` 且 `firstMetricValue` 非空；Core 与 UI 自检对 `fields` 形状做正反断言。
- `stale`：UI 自检判定缓存应答不推进「上次更新」并显示缓存提示。
- 优雅关闭：`CloseMainWindow()` 后 UI 3 秒内退出，Core 10 秒内回答 `status`，服务 PID 不变；强杀接管步骤保留。
- `busy`：第二个 UI 仍在 15 秒内进入 `busy`；拒绝路径写入失败后的兜底读不做自动化，由代码审查覆盖。
- 请求级错误：UI 自检把 `ok:false` 归为请求错误，`snapshot` 与 `stopped` 不归入；会话保持由代码审查覆盖。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.2 新鲜度与错误闭环

`refresh` 的 `stale` 已接到 UI，但每秒 `watch` 帧仍只表示「收到快照」，不表示「读到了设备」：后端不可达时页脚仍按接收时刻推进；刷新缓存提示会被下一帧覆盖；请求错误只在页脚闪一下。Core 侧还有三处遗留：refresh 合并时调用方的 `read` 可能未被赋值、队列异常被包成 `InvalidOperationException` 丢失真实类型、快照没有最后一次设备读取时间。本阶段只修这些边界，不改 WCF 契约、不增加控制命令、不重排页面。

- **设备读取时间。** `StateCache` 增加 `lastReadUtc`，任一设备数据成功写入缓存时更新：特性、性能状态、电池、Whisper、Aurora 与 SysMonitor 通知。`Build()` 输出 ISO 时间，从未读取为空串；`timeUtc` 仍表示快照构建时刻。`docs/core.md` 写明两者区别。
- **refresh 合并。** `Engine.Refresh` 的队列 body 返回 `(snapshot, read)` 结果对象，`stale` 从结果对象取，不再捕获调用方栈上的 `read`；合并请求的所有调用方看到同一次实际执行的结果，不会把「读到了」报成「没读」。
- **异常类型。** `Engine.Refresh` 不再把队列里的 `AggregateException` 统一包成 `InvalidOperationException`，保留内层异常类型；管道应答的 `error` 恢复为 `TimeoutException`、`EndpointNotFoundException` 等精确名称，UI 的精确映射重新生效。
- **上次读取。** UI 页脚改为「上次读取 HH:mm:ss · 快照 N 条」，时间取快照 `lastReadUtc`，不再用本地接收时刻；后端不可达时 `watch` 帧只增加快照数，不推进上次读取。`UiState` 负责解析与格式化，自检覆盖空值与 UTC 转换。
- **刷新提示持久。** UI 记录 `lastRefreshStale` 与 `refreshCount`；刷新得到 stale 后在「最近问题」持续显示「本次刷新未读取设备，显示上次读取的数据」，直到下一次刷新应答；`watch` 帧不再覆盖。P3.1.3 再按设备数据前进清除并让设备错误优先。新增 `--refresh-once` 测试参数：首个快照后自动发一次 refresh，使 p3 走通按钮等价路径。
- **请求错误可观测。** 订阅期间 `ok:false` 只记为请求错误：更新「最近问题」与 dump 的 `requestError`、`refreshCount`，不改变连接阶段、不触发重连；下一次刷新应答清除。连接层面的 `lastError` 仍由快照提供，两者不混用。
- **错误名称小字。** 「最近问题」主行保持用户可读文案（设备服务异常/不可达/超时），主行下方增加一行灰色小字显示原始错误名称或 `lastError`（如 `TimeoutException`、`EndpointNotFoundException`、`InvalidOperationException`）；无错误时隐藏。正常用户看到中文句子，排障时能看到真实类型。
- **写入释放。** UI 的 `StreamWriter` 不再由 `using` 在循环线程无条件释放；退出时先清 `_writer`，再以 500 ms 的 `TryEnter` 尝试释放，取不到就留给进程回收，避免与 UI 线程的 `Refresh` 写并发。Core 侧的 `DisposeWriterIfIdle` 语义在 UI 侧对齐。
- **显示名。** `ProfileIndex`/`BatteryMode`/`WhisperModeType` 的显示名统一放在 `UiState`：高性能/均衡/省电；65%/自定义/100%；关闭/更低噪声/低噪声/平衡。控制集合、监控页与消息条复用同一张表；未知值仍为 `—`。
- **范围。** 不改 WCF 契约、不新增控制命令、不改变页面结构；新增 `lastReadUtc` 字段、错误明细行、`--refresh-once` 测试参数与对应断言。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.1 基础上补：

- 真实后端 UI 使用 `--refresh-once`：`refreshCount >= 1`、`lastRefreshOutcome=fresh`、`lastRefreshUtc` 非空、`lastReadUtc` 非空，指标与快照继续。
- 不可达后端探针 UI 使用 `--refresh-once`：`refreshCount >= 1`、`lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`lastReadUtc` 为空；等待 2 秒后终态与提示仍在，证明 `watch` 帧不再覆盖。
- 同一探针等待 2 秒：`lastReadUtc` 与页脚「上次读取」保持不变；快照计数可以增加，但不再冒充设备读取。
- Core 自检覆盖 refresh 结果对象的合并取值与异常解包类型。
- UI 自检覆盖：`lastReadUtc` 空值与 UTC 解析、错误主文案与原始名称层级、stale/请求错误优先级、三种枚举显示名；同进程假管道在 watch 后返回一次 `ok:false`，断言 request-error 被记录且会话继续收到 snapshot。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.3 提示语义收口

P3.1.2 的 `lastReadUtc` 已贯穿 Core，但 UI 的提示语义还有三处未闭环：从未读到时仍说「显示上次读取的数据」；stale 注记压住真实设备错误且可能无限期挂起；三个布尔格在从未读取时显示 `关`。另外 `lastReadUtc` 的文档口径只写“读取”，实际包含通知推送；stale 成功应答尚未进本地自检，dump 里 `stale` 与 `lastRefreshStale` 重复。只修这些显示与测试边界，不改 WCF、schema 与页面结构。

- **stale 文案分叉。** `UiState.ErrorPrimary` 增加 `hasRead`；stale 且已有读取历史时说「本次刷新未读取设备，显示上次读取的数据」，从未读到时说「本次刷新未读取设备，也没有可用的历史数据」。调用侧用 `lastReadUtc != DateTime.MinValue`。
- **优先级与持久性。** 「最近问题」主行顺序为 请求错误 > 设备错误（`lastError`） > 刷新注记 > 无；刷新终态与请求错误不被 watch 帧或 `lastReadUtc` 推进清除，只由下一次刷新尝试覆盖。
- **错误来源可断言。** dump 增加 `errorSource`：`request` / `backend` / `stale` / `none`，由与 `ErrorPrimary` 相同的分支判定；p3 探针段断言 `lastRefreshOutcome=stale` 且 `errorSource=backend`，证明注记终态仍保留但主行让位给真实设备错误。
- **布尔格 gate。** 基准模式、被动散热、灯效改用 `UiState.BoolText(value, hasRead)`；从未读取时显示 `—`，不再把默认 false 显示成 `关`。自检用 `lastReadUtc` 为空 + `benchmarkMode=true` 的 fixture 钉住。
- **读取口径。** `docs/core.md` 将 `lastReadUtc` 改为「最后一次收到设备数据的时间（轮询读取或通知推送任一）」，保留与 `timeUtc` 的区别；Core 自检补两件事实：新建缓存为空串，仅 `ApplySysMon` 也能产生可解析的 ISO 时间。
- **stale 自检。** UI 假管道在 watch 后先回一次 `{ok:true,stale:true,snapshot}`，再回 `ok:false`，使 `CorePipeClient` 的 `isRefresh=true/stale=true` 分发与请求错误后的继续读取在秒级自检中覆盖；`MainWindow` 的锁存/过期由 `UiState` 自检与 p3 覆盖，随后仍能收到 snapshot。
- **去别名。** dump 只保留 `lastRefreshStale`，删除 `stale`；`docs/ui.md` 的 dump 键名同步。
- **范围。** 不改 Core 的 WCF 契约、schema 字段类型与页面布局；不把三个 bool 改成可空。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.2 基础上补：

- 探针 Core + `--refresh-once`：`lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`lastReadUtc` 为空、`errorSource=backend`、`errorDetail` 为 `EndpointNotFoundException`；等待 2 秒后终态仍在，主行仍给设备错误。
- 真实后端 `--refresh-once`：`lastReadUtc` 非空、`lastRefreshOutcome=fresh`、`lastRefreshUtc` 非空；`lastError` 为空且 `errorSource=none`。
- UI 自检覆盖：stale 有/无历史两种文案、优先级与 `ErrorSource`、刷新终态不被 watch 清除、`BoolText` 的字段有效性 gate、假管道 stale 成功应答后仍能收到 snapshot。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.4 刷新结果与字段有效性

P3.1.3 以 watch 帧的 `lastReadUtc` 前进作为刷新提示过期条件，但通知推送同样推进该时间，stale 与请求错误因此会被普通推送帧清除。真实后端门又只采样可清除的 `lastRefreshStale`，并在 `lastError` 非空时静默跳过；三个布尔格则把「收到过任意设备数据」误当成「该字段读取成功」。本阶段只修这些状态与断言，不新增 `lastCallReadUtc`，不改 WCF、schema 字段类型与页面结构。

- **刷新结果单源。** UI 用 `lastRefreshOutcome`（`none` / `fresh` / `stale` / `error`）记录最近一次刷新尝试的终态，仅刷新应答、请求错误或本地发送失败改写；成功应答清空 `requestError`，失败保留原始错误。watch 只应用快照，绝不清除结果或请求错误。dump 使用 `lastRefreshOutcome` 与 `lastRefreshUtc` 表示终态和时刻；「请求错误 > 设备错误 > 刷新注记」的优先级不变。
- **字段级布尔有效性。** Core 快照增加 `benchmarkModeKnown`、`passiveCoolingKnown`、`auroraEnabledKnown`：`SetState` 确认前两项，`SetBenchmark`、`SetAurora` 分别确认对应项；benchmark 与 aurora 可由轮询或对应通知确认，passiveCooling 仅由 `SetState` 轮询确认。后续失败或断连不清空已知值。三格按各自 known 标志显示 `—` / `开` / `关`，不再使用全局 `hasRead`；`schema` 仍为 1，不把 bool 改为可空。
- **真实后端门。** `--refresh-once` 必须得到 `lastRefreshOutcome=fresh`、`refreshCount >= 1` 且 `lastReadUtc` 非空，不再以可被 watch 清除的锁存位证明刷新成功；无条件断言 `lastError` 为空且 `errorSource=none`，部分读取失败直接让门失败。
- **有效回归场景。** UI 自检直接驱动 `MainWindow` 的现有状态应用逻辑，按「普通快照 → stale 应答 → `lastReadUtc` 前进的 watch → 请求错误 → 时间再次前进的 watch → fresh 应答」执行：stale 与请求错误不得被 watch 清除，`lastReadUtc` 与页脚仍可前进，fresh 应答才清空请求错误。现有假管道继续覆盖 CorePipeClient 的应答分发；死后端探针不再被当作这条回归的覆盖。
- **探针门。** 不可达后端继续断言 `lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`lastReadUtc` 为空、`errorSource=backend`，2 秒后终态与时刻仍在；该场景只验证不可达时的优先级与持久性。
- **busy 文案。** `UiState.FriendlyError` 识别 `busy:` 前缀，映射为「控制服务正忙，稍后重试」；这是拒绝路径的防御性兜底，不为当前不可达的 refresh-busy 组合新增管道分支。
- **自检与文档。** Core 自检覆盖 known 标志的初始值、SysMon 不确认布尔字段、各 setter 只确认对应字段且断连不清位；UI 自检覆盖「有 `lastReadUtc` 但字段 unknown」与 busy 映射。`docs/core.md` 补三个标志，`docs/ui.md` 写明刷新结果只被下一次请求应答覆盖及新的 dump 键。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.3 基础上补：

- MainWindow 回归序列中，推进时间的 watch 后 `lastRefreshOutcome=stale/error` 与对应提示仍保留，fresh 后变为 `fresh` 且请求错误清空；覆盖必须实际驱动 MainWindow 的状态入口。
- 三个布尔格在全局已有读取、单字段 unknown 时显示 `—`，字段确认后才显示实际值；Core 的 known 标志断言全绿。
- 真实后端 `--refresh-once`：`lastRefreshOutcome=fresh`、`lastReadUtc` 非空、`lastError` 为空、`errorSource=none`，所有条件都必检。
- 不可达探针：`lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`errorSource=backend`；等待 2 秒后仍保持，页脚不伪推进。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.5 刷新尝试收口

P3.1.4 把刷新结果固定为持久终态后，一条历史失败会在没有时刻的情况下长期占据「最近问题」；本地无法发送的刷新点击又完全不记账，dump 仍显示上一次 `fresh`。真实后端门先等到 `fresh` 再单独检查健康，可能撞上瞬时 `lastError`；而 p3 从未执行 Core 自检，P3.1.4 的 known 断言只由开发侧单独运行过。本阶段只补这些可观测性与门禁边界，不改变 watch 不清结果、错误优先级和 Core 写路径。

- **终态时刻。** UI 增加 `lastRefreshUtc`，在 refresh 应答、request-error 和本地发送失败三个终态写点更新；dump 输出 ISO 时间或空串。`UiState.ErrorPrimary` 对请求错误与 stale 使用历史口径：`上次刷新失败（HH:mm:ss）：…`、`上次刷新未读取设备（HH:mm:ss），…`，后端错误文案不变。watch 仍只推进 `lastReadUtc` 与页脚，不清终态。
- **未发出的刷新。** 按钮与 `--refresh-once` 统一走 `RequestRefresh()`；`CorePipeClient.Refresh()` 返回 false 时记录 `lastRefreshOutcome=error`、`requestError=send-failed`、`refreshCount++`、`lastRefreshUtc=now` 并立即 dump。`FriendlyError("send-failed")` 显示「控制服务未连接」；`errorSource` 仍为 `request`。`refreshCount` 的含义改为已到达终态的刷新尝试数，包含本地发送失败。
- **健康样本。** 真实后端 `Wait-Dump` 把 `lastError` 为空和 `errorSource=none` 折入等待条件，30 秒内等到健康样本才算通过；超时失败信息读取最后一份 dump，带出 `lastError`、`errorSource` 和终态。`Wait-Dump` 之后的现有健康断言保留。探针段本来就等待后端错误，不加入健康谓词。
- **字段口径。** `passiveCooling` 只有 `SetState` 轮询确认，`PassiveCoolingMode` 推送尚未消费，且厂商参数为 `Disabled`、与快照的启用语义相反；本阶段只修正 `docs/core.md` 和 PLAN 的过度声明，并在空回调留一行反转提醒，不接推送。文档同时注明三个 known 键缺失时必须按未知处理，新 UI + 旧 Core 显示 `—` 属预期降级。
- **清理。** dump 删除派生别名 `lastRefreshStale`，只保留 `lastRefreshOutcome`；p3、UI 自检与 `docs/ui.md` 同步。首次页脚占位改为 `UiState.FooterText(DateTime.MinValue, 0)`，不再出现「上次更新 · 更新 N 次」。
- **回归。** MainWindow 自检改用 `OnSnapshot` 驱动，覆盖 Dispatcher 跳转；在现有时间推进序列上断言 `lastRefreshUtc` 随终态更新、历史文案带时刻、stale/error 仍不被 watch 清除。另在未连接窗口调用 `RequestRefresh()`，断言本地发送失败也落终态、计数和 dump。`--refresh-once` 的 false 分支由同一方法覆盖。
- **门禁。** `p3.ps1` 在装补丁前执行 `NUCFix.Core.exe --selftest`，失败直接终止；p3 增加一项固定 PASS，总项由 30 变为 31。P3.1.4 状态记录中的 Core 数由 47 校准为实测 50。
- **明确不做。** 不增加 `staleCount`、`lastStaleUtc` 或组合历史；`lastRefreshOutcome` 只表示最近一次尝试，不是审计日志。不解决“已发出但始终无应答”的请求关联/超时；P3.2.1 已让 Core 回显可选整数 id，UI 的 pending map 与超时在 P3.2.3 接入；不为 refresh-busy 增加管道分支。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 50 项与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.4 基础上补：

- UI 自检：初始页脚为「上次读取 — · 快照 0 条」；`OnSnapshot` 路径下 stale/error 经受时间推进的 watch 仍保留；请求错误和 stale 主行带 `HH:mm:ss`；未连接调用 `RequestRefresh()` 记录 `error/send-failed`、递增计数和时刻；dump 不再含 `lastRefreshStale`。
- Core 自检在 p3 门内于装补丁前执行并 PASS，输出实测 50 项；p3 总 PASS 为 31。
- 真实后端 `--refresh-once`：等到 `lastRefreshOutcome=fresh`、`lastRefreshUtc` 非空、`lastError` 为空、`errorSource=none` 的健康样本；超时信息包含最后样本的健康字段。
- 不可达探针：`lastRefreshOutcome=stale`、`errorSource=backend`、`lastReadUtc` 为空，2 秒后终态与主行仍保持，页脚不伪推进。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.6 仓库字节与门禁收口

`core.autocrlf=true` 且仓库没有 `.gitattributes`，干净克隆把 baseline 中两个混合换行的 INF 全部转成 CRLF：`restore --dry-run` 报 `corrupt` 并以 2 拒绝，紧急回滚也不可用。p3 同时把 Core 自检项数钉成 50，失败时先 `Fail` 再 `throw` 会被外层再记一次；`--refresh-once` 只发一次，瞬时 stale 会让健康门超时；busy 窗口把未发出的刷新误报成「控制服务未连接」。本阶段优先恢复仓库可复现性，再修这些门禁与文案边界，不改 Core 协议和页面结构。

- **基线字节保真。** 新增 `.gitattributes`，至少固定 `/baseline/** -text` 与 `/patches/** -text`；对 `baseline`、`patches` 执行 `git add --renormalize`，保留当前工作树原始字节，不改 live 服务或驱动存储。全部验收通过后提交 P3.1.4、P3.1.5 与本阶段改动；提交前检查暂存差异，不推送远端。
- **克隆验收。** 从新提交做一次全新克隆并构建，两个受影响 INF 的 SHA-256 必须恢复为 `f241efaf…`，克隆内 `NUCFix.Patcher restore --dry-run` 返回 0；当前工作树文件和 manifest 预期哈希保持不变。
- **Core 项数。** p3 的 Core 自检只要求退出码 0、输出 `selftest: PASS` 且 PASS 数不少于 50，实际数量仅打印，供后续阶段继续增加测试；失败只 `throw` 一次，由外层 catch 记录，避免重复 Fail 抬高计数。p3 总 PASS 仍为 31。
- **单次刷新重试。** `--refresh-once` 改为有界尝试：首个快照后发送，最多 3 次；后续只在上一终态为 `stale` 或 `error`、当前快照 `connected=true` 且 `lastError` 为空时随下一快照补发；`fresh` 或达到上限即停止。不可达探针因快照未连接只发送一次并保持 stale。自检覆盖上限与停止条件，文档写明这是测试参数而非生产轮询。
- **busy 文案。** `RequestRefresh()` 在 `_phase=busy` 时记录 `busy: local` 并使用「控制服务正忙，刷新未发出」，仅在非 busy 的发送失败使用 `send-failed` / 「控制服务未连接」。`errorSource=request` 保持，但文档明确它表示 UI 请求级终态，包含未到达 Core 的本地失败。
- **死分支与命名。** `ErrorPrimary` 的请求错误与 stale 时刻改为必填，删除无时刻兜底文案及对应自检；`BoolText` 的第二个参数改名 `known`，`ErrorPrimary` 的历史参数改名 `hasReadHistory`。后端错误优先级与文案不变。
- **门禁文档。** 将 PLAN 中 P3.1.2–P3.1.4 的验收清单与 P3.1.4 状态记录更新到当前口径：使用 `lastRefreshOutcome`、`lastRefreshUtc` 与终态持久性，不再保留已不存在的 `lastRefreshStale`、`ReadAdvanced` 条件；`docs/ui.md` 同步重试和 busy 语义。
- **明确不做。** 不把 `* -text` 扩展到全部源码，不重写历史提交，不推送远端；不改变 `errorSource` 枚举值，不扩大请求关联/超时设计到 P3.2 之前。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）在 P3.1.5 基础上保持 31 项全 PASS：

- 全新克隆构建后，两个 INF 哈希一致，`restore --dry-run` 退出 0；当前工作树仍与 manifest 一致。
- p3 的 Core 自检要求 `>= 50` 且只记录一次失败；后续临时增加测试不会因等值断言阻断。
- UI 自检：`--refresh-once` 最多补发 3 次、健康 stale/error 会重试且 fresh 停止；busy 刷新显示「控制服务正忙，刷新未发出」；无时刻兜底分支已删除；现有终态持久性与发送失败断言保持。
- 提交后 `git status` 干净，HEAD 包含 `.gitattributes`、renormalize 后的 baseline 和 P3.1.4–P3.1.6 改动。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.1.7 重试与基线哨兵

只处理两条 P1，保持现有终态、错误优先级与页面结构不变。其余 P2/P3 统一记录在 `docs/review-deferred.md`，本阶段不实施；`.gitattributes` 与 baseline 内容由侧边任务负责。

- **partial fresh 可重试。** `RefreshOnceDue` 改为按是否健康判断：pending 或 `connected=false` 不补发；`fresh + lastError` 为空停止；其余 `fresh + lastError` 非空、stale、error 在 `connected=true` 时均可随下一 watch 补发，总尝试数仍最多 3 次。UI 自检补 `fresh + refresh partial` 后补发并递增计数的回归。
- **baseline 回归哨兵。** p3 在装补丁前执行 `restore --manifest <manifest> --dry-run --stop-service`，退出 0 才继续，否则抛出一次错误。该步骤校验仓库 baseline 与 manifest 哈希，不写盘、不停服务；p3 总数由 31 增为 32，`docs/ui.md` 同步。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 与 UI `--selftest` 全绿；`tools/p3/p3.ps1`（提权）32 项全 PASS：

- UI 自检复现 `fresh + lastError` 后能在健康快照上补发，达到 fresh 健康终态后停止；三次上限、pending 不补发、未连接只发一次保持。
- p3 在装补丁前出现 baseline dry-run PASS；损坏仓库 baseline 会阻止后续写路径。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.2.1 Core 写路径

只做 Core 的五项白名单写命令与回读确认，不改 UI。控制集合固定为 `profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`、`batteryMode`；风扇表、DGpu 温度、显示模式、键鼠/灯条、充电上限与 Aurora 不在本阶段，白名单外一律返回 `unknown item`。

- **协议。** 新增 `set` op，字段 `item`、`value`、可选整数 `id`；所有请求应答回显 id，watch 快照帧不回显。`ok` 与 `confirmed` 同值；应答带 `item`、`requested`、`observed`、`elapsedMs` 与 `snapshot`，失败带 `error`。校验顺序为 item → value → 连接状态。
- **确认。** worker 线程调用 one-way setter，每 100 ms 读一次对应 getter，最多 2 秒；规范串相等才确认。调用方等待 5 秒，body 截止 4.5 秒，剩余不足 500 ms 返回 `write abandoned` 且不写硬件。异常保留类型名；读到过值但不相等为 `readback mismatch`，从未读成功为 `readback timeout`。
- **期望状态。** 只有 confirmed 写更新内存 `desired`；所有通过校验的终态更新 `lastWrite`。快照新增 `desired`（item → 规范串）与 `lastWrite`（item/requested/observed/confirmed/error/atUtc）。外部改动或重启造成的 live 与 desired 差异不视为错误；状态文件、版本、原子替换、损坏处理与启动回放见 P3.3。
- **安全边界。** 未连接不入队、不写硬件；写命令用 null key 入队，不与其它写合并；被动散热的 `Disable` 取反只在 `PerformanceControls` 一处完成。p3 写段前停止旧控制台进程 `NucSoftwareStudio`，写段结束后按原值恢复，再启动 UI。二进制还原会重启服务并按注册表存档值重放设置（`batteryMode` 回到注册表里上次写入的 Mode，不是复位），p3 在最终服务重启后用 `--exit-after-ms` 的临时 Core 再恢复一次并断言服务 PID 不变。
- **命令与观测。** `CoreCli set <item> <value> [pipe]` 打印原始应答，仅 `ok && confirmed` 退出 0；`--exit-after-ms` 是仅 console 的测试参数，让临时 Core 到点优雅停止。Core 自检覆盖目录/规范化、被动散热取反、回读六种终态、desired/lastWrite、null-key 队列与私有管道 id 回声。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（实测 88 项，门禁只要求 ≥50）；`tools/p3/p3.ps1`（提权）在 P3.1.7 基础上新增写段并全 PASS：

- Core 连接真实后端后停止旧控制台，读取五项原值；原值未知即拒绝写入。
- 五项逐项写入并断言应答 `confirmed`、`observed`、快照 live、`desired`、fresh `status` 与 `lastWrite`；服务 PID 不变。
- 不论写入是否确认，按 profile → whisper → battery → benchmark → passive 恢复原值，恢复后五项 live 与 `desired` 全等。
- 二进制还原重启服务后，用临时 Core 再恢复一次五项原值并断言服务 PID 不变。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件；p3 总 PASS 为 43。

## P3.2.2 控制台一级页外壳

一级页落地为页面宿主 + 六格占位 + 三底栏；监控面板作为二级页保留。各分组内容、能力目录与真实写入在 P3.2.3 接入。UI 仍只读，不改 Core、WCF 契约或管道协议。

- **页面宿主。** `MainWindow` 增加页头与内容宿主；现有监控内容抽成 `MonitorPage`，新增 `ControlPage` 与共享 `PlaceholderPage`。一级页和占位页显示期间监控页仍消费快照并更新 dump，切换页面不暂停订阅。
- **六格占位。** 性能、风扇、灯效、快捷开关、显示设置、电池六格全部为「未接管」；每格是标题 + 态徽标 + 一行摘要 + 进入，六格都进入同一个只读占位页，占位页不出现设置控件、不发请求。设备不支持与已接管三态真值在 P3.2.3 由能力目录与 `features` 决定。
- **底栏。** 左侧消息条显示最新真实状态，点击展开最近 100 条历史；消息来自连接阶段、刷新终态与 `lastWrite` 变化，首个快照只记写入基线。中间恢复默认值只弹确认窗并提示尚未接入，不建默认文件、不发写请求。右侧进入监控面板；监控页页脚增加「返回控制台」。
- **观测与门禁。** dump 增加 `page`、`group`、`tiles`、`tilePending`、`tileReady`、`tileUnsupported`、`messageCount`、`lastMessage`、`lastMessageLevel`、`defaultsState`、`defaultsConfirmations`、`lastDefaultsUtc`；新增 `--page control|monitor`。UI 自检 115 项覆盖消息、导航、隐藏监控页快照、默认值确认/取消与控件页接线；p3 共 48 项，增加一级页结构、消息条、默认值占位与 busy/接管页断言。
- **范围。** UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`，没有硬件写路径；原有 `id`/pending map/超时、`--set-once`、五项控件、真实默认文件与 p3 UI 写段移入 P3.2.3。

### 验收门

`build.cmd` 返回 0；UI `--selftest` 全绿（115 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（48 项）且包含一级页结构、消息条与默认值占位断言；六格进入只读占位且无设置控件与写路径；结束时还原基线、服务运行、无 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.2.3 能力目录与分组控件

一级页已有页面宿主、六格占位、消息条、默认值骨架与监控二级页；本阶段把性能与电池两格转为可用，其余四格由目录驱动占位。UI 只发意图，写仍由 Core 的白名单 `set` 执行。

- **能力目录。** 快照新增 `catalog`，不读硬件：六组 `performance`、`fan`、`lighting`、`shortcuts`、`display`、`battery`，共 20 项；每项带 `id`、`feature`（`FeatureType` 名或空串）与 `takenOver`。当前接管的五项为 `profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`、`batteryMode`；`cpuPower`/`dGpuPower`、`fanPower`、键盘灯/灯条/机箱灯、按键锁定、显示、`batteryChargeLimit`/`batteryChargeRate` 仍是 P5 规划项。目录改动不改动 P3.2.1 的写路径与协议。
- **四态渲染。** 格子状态由目录与 `features` 计算：`ready`（已接管）、`pending`（未接管）、`unsupported`（设备不支持）、`unknown`（目录未知）。只有 `ready` 进设置页；其余进入只读占位页并显示原因，不出现控件。目录必须区分「设备不支持」与「目录未知」，两者都不渲染成可用。
- **转可用判据。** 三项同时成立才把格子转为可用：能力目录标记已接管、`features` 支持该项、保存/恢复/回读断言齐。P5 接管一个功能只改目录状态与控件，不改一级页版式。
- **分组控件。** 性能页接入 `profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`，电池页接入 `batteryMode`；复用 `UiState` 的显示名，采用暂存后页面级应用，顺序 profile → benchmark → passive → whisper → battery。profile 确认后等待 3 秒稳定窗再写其余项，给其重置 benchmark/passive 的副作用留出空间。未知当前值、设备不支持和目录未知的行禁用；应用期间控件禁用并逐项显示进度。其余分组仍进入占位页。
- **请求关联。** `CorePipeClient` 的 `set` 带单调 id、pending map、单飞行与 10 秒超时；读线程先按 id 路由，再按 event/refresh 分发，避免把写应答当成 fresh 刷新。超时后清除 pending 并重新读状态，迟到应答忽略；断连立即完成 pending；快照与 `lastWrite` 是最终事实。
- **真实默认值。** 新增 `config\console-defaults.json`，构建复制到 UI 输出目录：版本 1，五项有序条目 `profile=Balanced`、`benchmarkMode=false`、`passiveCooling=false`、`whisperMode=Off`、`batteryMode=AcMode`。确认弹窗列出目标值；确认后逐项写入并逐项报消息，单项失败继续、超时或断连停止并重读；文件缺失/非法或不支持项不写硬件。默认文件与恢复流程属于 UI 侧配置与调用，不改动 P3.2.1 的 Core 写路径与协议。
- **观测。** dump 增加 `page`、`group`、`groupState`、目录与格子计数、`desired`/`lastWrite*`、`message*`、默认值状态、`write*` 与 `setOnce*`；新增 `--defaults` 与可重复的 `--set-once <item>=<value>`，让 p3 无需 UI 自动化即可验证「UI 只发意图」。
- **profile 副作用。** `profile` 应用后真机可能把 `benchmarkMode` 从刚确认的 `true` 回落为 `false`，`passiveCooling` 也可能被之后的 profile 重新应用改写；`desired` 仍保留写入意图。UI 后续快照显示实际 live，门禁把逐项确认与 desired 作为判据、把 live 回落记录在通过项中，并在末尾按记录原值恢复。恢复之后由服务/旧控制台再次应用 profile 造成的漂移不在门禁范围内。
- **门禁。** UI 自检 145 项覆盖三态、设置页暂存/顺序、默认值、set 请求体/id/confirmed/mismatch/timeout/断连/单飞行/迟到应答；p3 共 52 项，增加 UI 五项写段、目录状态、默认值文件与 benchmark 回落记录。P3.2.4 完成前 P3.2 整体不关闭。

### 验收门

`build.cmd` 返回 0；UI `--selftest` 全绿（145 项）；Core `--selftest` 全绿（92 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（52 项）：UI 经 `--set-once` 写入五项并逐项回读，desired 全等、其余四项 live 全等，benchmark live 回落被记录；一级页 2 ready/4 pending/0 unsupported/0 unknown、目录 20/5；默认值文件 ready 且 5 条；未接管与设备不支持的格子不出现控件；结束时还原基线、服务运行、无 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.2.4 性能语义修正与性能配置页

用户校准性能控制台语义：基准模式与所有其他性能项互斥；Whisper 拆成风量与目标帧率两个控制；性能配置增加三级页；电池档位改为充电上限并增加自定义上限。后端探针确认：基准开启后后端仍接受 profile、`UpdateProfile` 与被动散热写入且不关闭基准；只有写 Whisper 会关闭基准。互斥因此不能依赖后端。

- **基准模式。** 改名并作为性能页唯一保留可操作项；开启时锁灰性能配置、档位选择、被动散热与 Whisper 风量/帧率。Whisper 或被动散热开启时不能打开基准。Core 写入口同步拒绝：基准开启时 `profile`、`passiveCooling`、`whisperMode`、`whisperFps`、`profileConfig` 返回 `benchmark mode is on`；`benchmarkMode=true` 在 Whisper/被动散热开启时分别返回 `whisper mode is on` / `passive cooling is on`。
- **NVIDIA Whisper Mode。** 风扇风量四选一（关闭/平衡/低噪声/更低噪声，`Balanced`/`Quiet`/`Quieter`），目标最低帧率三选一（60/45/30）。后端 `Get/SetWhisperModeFps` 存在且接受任意整数，UI 限制三档；后端设置模式类型会把 FPS 重置为默认值（平衡 60、低噪声 40、更低噪声 30），所以 UI 固定按「先类型、后帧率」发送，关闭时不发送帧率。`whisperFps` 只在 Whisper 已启用时由 Core 接受。
- **性能档位高级设置页。** 三档（性能/平衡/省电）各一块，右侧分「外接电源」「电池」两列，用与设置页一致的分段按钮编辑电源模式（1/2/3 = 性能/平衡/省电）与风扇模式（1/2/3 = 性能/标准/噪声低）；不提供活动档位切换，活动档位仍由性能页「性能配置」行选择。dGPU 模式跟随 CPU；电源为性能时风扇不能选噪声低。暂存后只写各档 `profileConfig`；返回性能页。基准开启时整页只读。
- **充电上限。** 电池页改为「充电上限」：65%（`BestBattery`）/ 自定义（`Custom`）/ 100%（`AcMode`）。厂商后端在 `SetBatteryMode` 内按模式写 EC（`AcMode`→100、`BestBattery`→65、`Custom`→存档上限），Core 只写模式；`GetBatteryChargingLevel` 是存档的自定义上限字段，不是 EC 阈值。自定义上限页面提供 70/80/90 三档，只在自定义档位可操作；切到预设或非自定义时 UI 灰置、清除暂存且不发送自定义值，Core 对非自定义档位的 `batteryChargeLimit` 返回 `battery mode is not custom`。
- **目录与协议。** 目录扩为 22 项/8 项已接管（新增 `whisperFps`、`profileConfig`，`batteryChargeLimit` 转已接管）；快照增加 `profiles` 三档配置表。`profileConfig` 规范串为 `<档位>|<acCpu>|<acFan>|<dcCpu>|<dcFan>`，写入后回读整套表；目标档位为活动档位时再 `ApplyProfile`。
- **默认值 v2。** 默认文件改为版本 2、10 项：三档 `profileConfig`、`profile=Balanced`、`benchmarkMode=false`、`passiveCooling=false`、`whisperMode=Off`、`whisperFps=60`、`batteryMode=AcMode`、`batteryChargeLimit=80`。Whisper 关闭时跳过 FPS，充电上限非自定义时跳过自定义上限；确认弹窗列出全部目标并标注不适用项。
- **观测。** dump 增加 `profiles`/`profileCount`、`whisperFps`、`batteryCharge`、`profileConfigRows`/`Staged`/`Locked`、`defaultsSkipped`；`page` 增加 `profileConfig`。UI 自检 165 项、Core 自检 104 项、p3 58 项。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（104 项）；UI `--selftest` 全绿（165 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（58 项）：新写项 `whisperFps`/`profileConfig`/`batteryChargeLimit` 经 Core 回读确认，Whisper/被动散热开启时拒绝基准，基准开启时拒绝其他性能项，非自定义档位拒绝自定义上限，`AcMode` 只写模式并保留存档上限，UI `--set-once` 按兼容顺序写入 7 项并回读；一级页 4 pending/2 ready/0 unsupported/0 unknown、目录 22/8、profile 表 3 行、默认文件 10 条；结束时按原值恢复 profile 表与五项状态、还原基线、服务运行、无 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P3.2.5 电池模式与上限语义修正

厂商服务 `UWBatteryCharging` 的 IL 已用 `Inspector.exe` 复核，baseline 与安装版一致：`SetBatteryMode` 内部按模式写 EC，`AcMode`→100、`BestBattery`→65、`Custom`→`_data.ChargeLimit`；`GetBatteryChargingLevel` 返回存档字段，不是 EC 生效阈值；服务 `Init()` 读取注册表 Mode/ChargeLimit 后调用 `ApplyCurrentSetting()` 按 Mode 重放。WCF 链 `UWManager.SetBatteryMode` 固定 `Saved=true`，模式写入会落注册表。

- **Core。** `batteryMode` 只调用 `SetBatteryMode`，删除预设档额外 `SetBatteryCharge`；删除 `BatteryPresetLevel`、`VerifyExpected`、`ReadSecondary`、`WriteRunner` 的二次校验重载与 Engine 对应分支，确认口径改为 `GetBatteryMode` 回读等于目标枚举名。保留 `batteryChargeLimit` 的 Custom 档守卫：非 Custom 写入 level 会立即改写 EC、解除预设档绑定。`desired`/`lastWrite` 语义不变；快照 `batteryCharge` 明确为存档的自定义上限。
- **UI。** 预设档只发 `batteryMode`，自定义档才发 `batteryChargeLimit`；自定义行显示「存档：N%」而不是「当前：N%」；`_lastCustomLimit` 从存档值初始化/更新，不依赖当前档位。70/80/90 三档与锁定行为保持不变；存档值不在三档内时只读显示，不自动改写。
- **门禁。** `batteryMode` 写入后只断言 Mode 回读，存档上限保持不变；Custom 下写 90 断言存档值 90；非 Custom 拒绝。恢复顺序改为「需要时先切 Custom → 写回原存档上限 → 恢复原 Mode」，`Test-PerfRestored` 始终校验 `batteryCharge` 等于门禁开始时的存档值；原始存档值不在 Core 允许范围时拒绝写入。门禁不得把用户存档的 80 留成 90。
- **文档。** 实施时改写 `docs/core.md` 的电池耦合、二次校验与 `batteryCharge` 口径，`docs/ui.md` 的充电上限说明与 p3 描述，删除 `docs/review-deferred.md` 中基于错误前提的两条；`PLAN.md` 的电池口径已按本节修正。补充「EC 生效阈值不可经现有契约读回，门禁只验证 Mode 与存档字段」。
- **P3.3。** 电池项不进入 Core 启动回放：服务 `Init()` + `ApplyCurrentSetting()` 已按注册表重放 Mode，且在非 Custom 档写 level 会覆盖存档值。P3.3 范围收窄为三档 `profileConfig`、活动档位、被动散热、Whisper 风量与帧率；电池保持厂商自管。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（104 项）；UI `--selftest` 全绿（165 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（58 项）：模式写入只回读 Mode、切换预设保留存档上限、Custom 下上限写入与拒绝规则通过；结束时 `batteryMode` 与 `batteryCharge` 均回到门禁开始时的原值（当前机器为 AcMode/80），还原基线、服务运行、无 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件；UI 冒烟检查电池页「存档」文案与 70/80/90 三档。

## P3.3 启动状态恢复

原版 NSS 的托盘启动不完成状态同步：`tray` 分支发布 `SubscribeEvent(false)` 后跳过主窗口显示，监控客户端因此执行 `StopMonitoringAsync`；性能、键盘灯等模块为 OnDemand，仅以 `tray` 启动且未打开窗口的进程中没有 `MobilePerformanceSettingsMgr` 或 `KeyboardProfileManager`；主窗口打开后才构造，键盘配置此时才应用，性能状态此时才读取。新实现不复刻这条依赖：恢复由 Core 在服务稳定后完成，UI 是否打开不影响结果。

- **期望状态来源。** 只记录用户通过新控制台确认过的项：P3.2.1 的写命令在回读一致后更新 Core 的内存期望状态并同步保存到状态文件；没有记录的项不写。写入失败或回读不一致不覆盖上一条有效状态。文件默认 `%ProgramData%\NUCFix\desired.json`，`--state <path>` 可覆盖；版本 1，条目为 `{key,value}`，含三档 `profileConfig.<档位>`、`profile`、`passiveCooling`、`whisperMode`、`whisperFps` 以及 P5.1 起的 `keyWinLock`、`keyFnLock`。保存先写同目录临时文件并刷盘，再原子替换；损坏、版本未知或任一条目非法时按空状态处理并记录。`benchmarkMode` 与电池项不进入文件。
- **稳定窗口。** Core 启动并连上 `UniwillService` 后（开机自启由 P4 固化），连接连续 30 秒无重连、服务可响应且首轮刷新完成，才进入恢复；任何断连重置计时。恢复每个 Core 进程只执行一轮；回放项在进程启动时固定，回放开始前由控制台新确认的写从本轮移除并保存给下一次进程。一轮中断后在下一个稳定窗口继续剩余项，已确认项不重复。UI 的打开、关闭、刷新都不触发恢复。旧控制台 `NucSoftwareStudio` 运行时不写，等它退出。
- **执行方式。** 恢复项经 Core 单写者队列逐项发送，每项先读 live，相等即完成，否则走与 `set` 相同的守卫与回读确认。顺序固定为三档 `profileConfig`、`profile`、`passiveCooling`、`whisperMode`、`whisperFps`；存档 Whisper 为 `Off` 或缺失时跳过帧率。瞬时状态（Benchmark、OSD、临时显示模式等）不恢复；风扇表等未在 P5 验证的写操作不进入恢复范围。单项失败按 1 秒、3 秒退避最多尝试 3 次，超过上限记录并继续其余项，整轮标记为部分失败，不无限循环；断连与 `not connected` 不消耗尝试，等下一个稳定窗口继续。P4 安装器负责禁用旧控制台自启；P3.3 验收时停止旧控制台进程。
- **可观测性。** Core 快照增加 `restore`：`state`（`none`/`waiting`/`replaying`/`complete`/`partial`）、`error`、`savedUtc`、`startedUtc`、`finishedUtc`、`total`、`done`、`failed`、`pending`、`attempts` 与逐项 `items`（`key`、`value`、`state`、`attempts`）。UI 监控页只展示，不作为触发方。P3.3 的验收范围是 P3.2.5 收窄后的可回放项（三档性能配置、活动档位、被动散热、Whisper 风量与帧率）；电池模式与存档上限由厂商服务按注册表重放，不进入 Core 回放；Benchmark 属瞬时状态不恢复；P5 每接管一个功能，必须同时补齐保存、恢复和回读断言后才能纳入。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 覆盖状态文件的往返、版本与损坏处理、原子替换、回放顺序、稳定窗口、重试上限、断连续跑与部分失败；UI `--selftest` 覆盖启动恢复文案与 dump 映射；`tools/p3/p3.ps1`（提权）在 P3.2.4 基础上补：

- 所有 Core 启动带独立 `--state`，不读写生产状态文件。
- 预置已确认的 `profile`，启动 Core 但不打开 UI：10/20 秒时仍为等待稳定且 live 未变；连续稳定 30 秒后配置被应用且回读一致，attempts 为 1。
- 第 10 秒与重连后第 10 秒各断开一次服务：每次断开后 Core 先报告断连，重连后计时重置，恢复前不写；最终稳定后只应用剩余项。
- 恢复中强杀服务：断连时记录已完成项，重连稳定后继续剩余项；已完成项的 attempts 不增加，最终 done 等于 total、failed 为 0，完成后不再重试。
- 基准开启时回放被守卫拒绝：每项尝试 3 次后整轮为 `partial`，错误含 `benchmark mode is on`；再等 8 秒 attempts 不变。
- 打开/关闭 UI 不触发重复恢复；关闭 UI 后 live 与 restore 计数不回退。
- 结束时还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P4 安装 / 卸载状态机

安装器是独立 C# 控制台 `src/NUCFix.Installer`，默认安装到 `C:\Program Files\NUCFix`，Core 以标准 SCM 服务 `NUCFixCore`（自动启动、LocalSystem、带引号 ImagePath）运行；UI 不设开机自启，只创建开始菜单快捷方式。原 NSS 自启有两条链：`HKCU\...\Run\NssStartupGuard` 与包清单声明的 `NucSoftwareStudioStartupTask`。安装时逐值备份并删除守卫 Run 值；同时读取任务 `State`（2/4 启用，0/1/3 禁用），启用时写为 1，状态缺失时创建禁用状态，策略启用（4）则拒绝。卸载恢复守卫原值与任务 `State`/键存在性。本机是守卫链 + 原生 `State=1` 的例外，其他设备通常没有守卫链、原生任务为启用。不改 WindowsApps 包内文件。

- **载荷。** 构建把 Core、Contracts、UI、默认值、Patcher、Mono.Cecil 与补丁规格复制到安装器输出目录；安装器从 `--payload`（默认自身目录）取件。装到安装目录的文件逐项核对来源存在与目标哈希。安装器不安装自身；卸载使用同一份安装器包。
- **预检。** 提权、x64、Windows 构建号、`ACPI\INOU0000\0` 设备状态、`UniwillService` 路径与原始 SHA-256（补丁规格）、驱动版本、待重启、旧控制台是否运行、`NUCFixCore`/安装目录/安装状态是否存在、Secure Boot 状态记录。旧控制台运行时阻止安装；已有安装时拒绝覆盖，要求先卸载。
- **状态与备份。** 状态文件 `%ProgramData%\NUCFix\installer-state.json` 版本 1，原子替换；记录阶段、安装目录、T0 备份目录、NSS Run/Approved 原值、快捷方式、补丁后哈希、受管 `.bak` 路径与哈希、降级标记与错误。T0 用 `NUCFix.Patcher snapshot` 生成到 `%ProgramData%\NUCFix\backups\<UTC>`，要求清单完整。每个阶段写入状态后再继续；进程中断后可用 `rollback` 按状态回滚。
- **安装顺序。** 预检 → T0 快照 → 停旧 UI/新 UI/Core → 停 `UniwillService` 并轮询 PID 消失、复查设备 → Patcher 生成暂存补丁并校验 → 复制原厂字节到 `UniwillService.exe.bak`、`File.Replace` 落位 → 复制载荷、建快捷方式 → 注册并启动 `NUCFixCore` → 备份并删除 NSS Run 值 → 启动修补后的 `UniwillService` 并确认 PID 稳定 → 探测 Core 管道连接与设备状态 → 临时启动 UI 读取一次 → 检查事件日志 → 标记 installed；默认最后拉起 UI，门禁用 `--no-start-ui`。
- **回滚。** 任一阶段失败自动：停新 UI/Core、停并删除 `NUCFixCore`、停 `UniwillService`、删安装目录/快捷方式、按 T0 用 Patcher 还原文件与服务注册表、恢复 NSS Run/Approved 与原生任务、启动服务、复核 Patcher verify 与启动项；T0 还原失败时改用 `restore --degraded`，成功则记 `Degraded` 并保留状态与备份。成功回滚删除备份与状态，失败保留状态与备份并报告。**厂商二进制必须先于 NSS 启动链还原**（与卸载同序）：NSS 恢复失败时若二进制还停在补丁版，留存的状态文件加上非原厂哈希会让预检永久拒装。
- **卸载。** 停新 UI/Core/服务并注销 → 停 `UniwillService` → 按 T0 还原；T0 缺失或校验失败时走 `restore --degraded`，只还原厂商二进制并输出 DEGRADED 报告 → 删除安装目录/快捷方式 → 恢复 NSS 启动项 → 启动服务 → Patcher verify（降级时改为直接核对原厂哈希）、启动项逐值比对、无残留服务/进程 → 删除受管 `.bak`；完整卸载删除安装状态、T0 备份与 `%ProgramData%\NUCFix\desired.json`，降级卸载保留状态与备份，保留日志。
- **故障注入。** `--fail-at <stage>` 仅在 `NUCFIX_INSTALL_TEST=1` 时生效，阶段为 `snapshot`、`vendor-stopped`、`patched`、`files`、`service`、`startup`、`vendor-started`、`core-started`、`verified`；注入与真实异常走同一回滚路径。
- **验收门。** `build.cmd` 返回 0；安装器 `--selftest` 覆盖状态文件、版本/损坏、启动项备份、回滚计划与落位/`.bak` 规则；`tools/p4/p4.ps1`（提权）先恢复任何残留安装，再对每个阶段注入失败并断言 Patcher verify 回到基线、无 `NUCFixCore`/安装目录/启动项变化；随后校验落位夹具（创建、复用、拒绝覆盖外来 `.bak`）、完整安装并断言服务自动启动、管道连接、UI 可读、文件/快捷方式/NSS 禁用正确、受管 `.bak` 与原厂哈希、驱动存储未变、`--prune` 保留受管 `.bak` 与 `1UniwillConsole.bak`；卸载后断言 baseline 哈希、服务配置、Run/Approved 全部回到起点、`.bak` 已清理；再模拟 T0 损坏：完整 restore 仍退出 2，卸载降级还原并记录 `Degraded`；事件日志无新增 1026 与涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.1 快捷开关

P5 的首个切片只接管快捷开关组里的两个键锁，先把「取证 → 写路径 → 期望状态 → 回放 → 门禁」这条 P5 模板走通；风扇、灯效、显示与数字键盘/OSD 仍不接管。

- **真机取证。** 本机 `GetSupportedFeatures` 报告 `KeyWinLock`、`KeyFnLock`、`KeyNumPad`、`KeyOSD`；`GetCurrentKeyStates` 返回 `WinKey`、`FnKey`、`NumPad` 与 `DisableTouchPadToggle` 的布尔状态。写入探针确认 WinKey/FnKey 可写、可回读、可还原；WinKey 同一键连续写入存在约 800 ms 去抖，间隔不足时第二次写被丢弃。`keyNumPad` 的写入在 KEY85 键盘上始终不生效（无数字键盘），不满足「写入/回读断言齐」；`keyOSD` 只有返回布尔结果的 `EnableOnScreenDisplay`，没有 getter，不进入接管。
- **Core 写路径。** 白名单增加 `keyWinLock`、`keyFnLock`（布尔，规范串 `true`/`false`），写入 `EnableKey` 后按 100 ms 轮询 `GetCurrentKeyStates` 回读，最多 2 秒。两个键在单写者队列内按 item 强制 1 秒 apply 间隔；间隔不足时等待，等待会越过 body 截止时间则返回 `write abandoned` 且不写硬件。键状态随 `refresh` 与 `KeyStateNotification` 更新；快照增加 `keyWinLock`、`keyWinLockKnown`、`keyFnLock`、`keyFnLockKnown`。读取列表缺少对应键时返回 `KeyStateNotFoundException`。
- **期望状态。** 只有回读确认的键锁写更新 `desired` 并进入状态文件；回放顺序在 `whisperFps` 之后追加 `keyWinLock`、`keyFnLock`。键锁与性能项一样受稳定窗口、重试上限与断连续跑约束；厂商服务重启后若 live 与存档不同，由 Core 回放回用户确认值。`benchmarkMode` 仍是瞬时状态，电池项仍由厂商服务按注册表重放。
- **UI。** 能力目录 shortcuts 组的两项改为已接管，目录仍为 22 项/10 项已接管；一级页变更为 3 个 `ready`（性能、快捷开关、电池）与 3 个 `pending`（风扇、灯效、显示）。快捷开关设置页提供「Windows 键锁定」与「Fn 锁定」两行开关，暂存后按固定顺序应用；键状态未知或特性不支持时行禁用。键锁不进入 `console-defaults.json`：默认文件仍为性能与电池的 10 项，恢复默认值不重置用户的键位偏好。
- **门禁。** Core 自检覆盖规范串、目录计数、状态缓存与回放键映射；UI 自检覆盖快捷开关页、暂存顺序、未知/不支持状态与 dump 字段；p3 增加真实写入、状态文件落盘、同键快速回写、UI `--set-once`、一级页 3/3 结构与启动回放追加项断言。`keyNumPad` 与 `keyOSD` 继续由目录标记为未接管，UI 只显示「本组其余 2 项尚未接管」。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（172 项）；UI `--selftest` 全绿（180 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（77 项）：

- 启动 Core 后键状态 known，写 `keyWinLock`/`keyFnLock` 到相反值后应答 `confirmed`、快照 live 与 `desired` 一致。
- confirmed 键锁出现在 `--state` 状态文件的 `items` 中。
- 立即写回 `keyWinLock` 时调用耗时体现 1 秒同键间隔，且回读确认。
- UI 经 `--set-once` 写入两键并回读；一级页 3 ready/3 pending，目录 22/10。
- 启动回放的 `state3` 追加两键，杀服务后继续剩余项，最终 `done=total`。
- 结束时两键回到门禁开始值，还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.2 显示模式

P5 的第二个切片接管「显示」组里的已保存模式选择；亮度、对比度、色温、自定义颜色与模式编辑仍不接管。真机取证：`GetSavedDisplayModes` 返回 5 个模式（Standard/Gaming/Video/Reading/Custom，含亮度、对比度、色温与 RGB），当前为 Video；`SetDisplayMode(index)` 写入后 `DisplayModeCallback` 以 `Current=true` 回报新模式，Standard → Video 的写入与还原均成功。`UpdateDisplayMode`、`RecoverDisplayMode`、`EnableDisplay` 与 `EnableDisplayModeManagement` 不在本阶段范围。

- **Core 写路径。** 白名单增加 `displayMode`（值 `Standard`/`Gaming`/`Video`/`Reading`/`Custom`），写入时从 `GetSavedDisplayModes` 按类型找到索引并调用 `SetDisplayMode`，设备没有该模式返回 `display mode not found`。回读调用 one-way 的 `GetCurrentDisplayMode`，等待 `DisplayModeCallback` 的 `Current=true` 回调（最多 2 秒），回调同时更新缓存；超时返回 `TimeoutException`，其余读取项仍可继续。`displayMode` 不参与基准互斥，也不受性能锁影响。
- **目录。** 新增 `displayMode` 目录项（feature `DisplaySettings`，已接管），原 `displaySettings` 保留为未接管，表示亮度/对比度/自定义颜色/模式编辑仍未接管；目录变为 23 项/11 项已接管。显示组因 `displayMode` 受支持转为 `ready`，设置页只渲染「显示模式」一行，并显示「本组其余 1 项尚未接管」。
- **快照与回放。** 快照增加 `displayMode`、`displayModeKnown` 与 `displayModes`（每项 `index`/`type`/`brightnessAc`/`brightnessDc`/`contrast`/`colorTemp`/`red`/`green`/`blue`）。confirmed 的 `displayMode` 进入 `desired` 与状态文件，回放顺序在 `keyFnLock` 之后追加；先读 live，相等跳过，否则走同一写入口。模式由厂商服务持久化，Core 回放用于把用户确认值带回；`displaySettings` 不进入文件。
- **UI。** 显示页一行「显示模式」，选项由快照 `displayModes` 过滤，只显示本机实际保存的模式，标签为中文（标准/游戏/视频/阅读/自定义）；当前模式未知或列表缺失时行禁用。暂存后点「应用更改」写入，收到 confirmed 后以新快照为准。`displayMode` 不进入 `console-defaults.json`：默认文件仍为性能与电池的 10 项，恢复默认值不改显示模式。
- **门禁。** Core 自检覆盖规范串、目录 23/11、缓存与回放映射；UI 自检覆盖显示页、选项过滤、未知状态与 dump 字段；p3 增加真实写入、回调回读、状态文件落盘、UI `--set-once`、一级页 4 ready/2 pending 与启动回放追加项断言；另以真实 UI 进入显示页并截图。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（188 项）；UI `--selftest` 全绿（187 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（78 项）：

- 启动 Core 后 `displayModeKnown=true`，写入与当前不同的已保存模式后应答 `confirmed`、回调回读、快照 live 与 `desired` 一致。
- confirmed `displayMode` 出现在状态文件；写回原模式后 live 与 `desired` 回到原值。
- UI 经 `--set-once` 写入显示模式并回读；一级页 4 ready/2 pending、目录 23/11，显示页只显示本机 5 个模式。
- 启动回放 `state3` 追加显示模式，杀服务后继续剩余项，最终 `done=total`。
- 结束时显示模式回到门禁开始值，还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.3 键盘灯光

P5 的第三个切片接管键盘灯的整灯开关、单区单色与亮度。灯条、机箱灯、逐键颜色、灯效模式、速度、方向与空闲熄灭仍不接管；不改变灯条与机箱灯的既有状态。

- **真机取证。** 本机 `GetSupportedFeatures` 报告 `KeyboardLedIndividualKeyControl`（没有 `KeyboardLedSingleColor`），`GetSupportedCapabilities` 为 `KEY85`，当前 profile 为 `Monocolor`、`ColorLength=1`、单元素 `Color`、空 `KeyColor`、AC/DC 亮度 `0/0`，厂商注册表 `RGBKeyboard\Power=1`。
- **原版 NSS。** NSS 用 `Infrastructure.Utilities.PowerUtil.IsPluggedIn()` 判断插电/离电，实现是 `SystemInformation.PowerStatus.PowerLineStatus == Online`；`KeyboardProfileManager.OnBrightnessChange` 按该判断只更新当前电源侧的亮度。开关默认值来自 `KeyboardPatternManager` 的字段初始值 `true`，`KeyboardProfileManager` 构造时调用 `ApplyProfile`，而 `ApplyProfile` 在没有从设备读取真实开关状态的前提下调用 `ApplySelectedPattern`；`set_SelectedLedControl` 在选中「Enable LEDs」时也会无条件 `set_On(true)`。这就是重启后把灯效开关重置回开的原因，Core 不复制这条路径。
- **厂商服务。** `EnableKeyboardLeds` 映射到 `UWLedKeyboard.SetPower`，把 `bPowerOn` 持久化到 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power`，并触发 `EnableKeyboardLedsNotification`。`SetKeyboardBrightness(value, ac)` 写 profile 的 `Brightness_AC`/`Brightness_DC`；`GetAcDcLight` 用同一 `PowerLineStatus` 在应用时选择当前侧的亮度；服务收到 `PowerStatusChange` 后经 `UM_SYSTEM_EVENT.AcDc_Changed` 调用 `UWLedKeyboard.ApplyCurrentSetting` 重应用当前侧。真机探针确认：关闭后 `Power=0` 且回调为 `false`；关闭状态下写 profile/亮度不改变 `Power`；开启后服务回读 profile 并触发 `CurrentKeyboardLedProfileNotification`。
- **Core 写路径。** 白名单增加 `keyboardLedsEnabled`（`true`/`false`）、`keyboardColor`（`RRGGBB`，可带 `#`）、`keyboardBrightnessAc`/`keyboardBrightnessDc`（`0`–`100`）。开关写调用 `EnableKeyboardLeds` 并轮询厂商注册表 `Power` 回读；颜色写先读当前 profile，只替换为 `Effect=Monocolor`、`ColorLength=1`、`Color[0]=目标色`、空 `KeyColor`、`Speed=0`、`Direction=None`，保留两侧亮度，再 `ApplyKeyboardLedProfile` 并用 `GetCurrentKeyboardLedProfile` 回读；亮度写调用 `SetKeyboardBrightness(value, ac)` 并用 `GetKeyboardBrightness` 回读对应侧。注册表缺失或不可读时开关状态为未知，不默认成开。厂商服务在应用暖色（`R>230` 且 `B<20`）时会把绿色乘 0.7，且会把缩放后的值写回 profile，直接重复写入会逐次变暗；Core 把可到达的暖色归一为原值、只把 `G>178` 的超范围颜色投影到 0–178，并在发送前用逆值抵消一次厂商缩放，使 profile 回读与用户选择一致且重复写入幂等（代价是暖色比原版 NSS 直接发送时更亮）。
- **电源状态。** Core 用 `GetSystemPowerStatus`（与 NSS 的 `SystemInformation` 同一数据源）在快照里输出 `powerPluggedIn` 与 `powerKnown`；插拔的实际切换由厂商服务完成，Core 不因电源变化写硬件。AC/DC 亮度在快照里分别输出。
- **快照与回放。** 快照增加 `keyboardLedsEnabled`/`keyboardLedsEnabledKnown`、`keyboardColor`/`keyboardColorKnown`、`keyboardBrightnessAc`/`keyboardBrightnessDc`/`keyboardBrightnessKnown`、`keyboardEffect`/`keyboardEffectKnown`、`powerPluggedIn`/`powerKnown`。confirmed 写入进入 `desired` 与状态文件；回放顺序在 `displayMode` 之后追加 `keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`。若存档的 `keyboardLedsEnabled` 不是 `true`，颜色与两侧亮度三项在回放中标为 `skipped` 且不触碰硬件；没有存档开关时也不回放灯效。这是对原版 NSS 重启回开的直接防线。
- **UI。** 灯效组由占位转可用：开关、单区颜色（7 个标准色 + `#RRGGBB` 输入与预览；黄色标准色取硬件暖色上限 `#FFB200`）、外接电源亮度与电池亮度两个滑块（0–100，标出当前电源）。颜色与亮度在关闭状态下仍可暂存与应用（真机确认不改变 `Power`），开启后由服务重应用；页面提示这一点。应用顺序为开启（如需要）→ 颜色 → 两侧亮度 → 关闭（如需要）；未连接、不支持或状态未知时相应控件禁用。默认值文件仍为性能与电池的 10 项，恢复默认值不改灯光。
- **目录与门禁。** 新增目录项 `keyboardLed`（feature `KeyboardLedIndividualKeyControl`，已接管），灯效组转为 `ready`；目录 24 项/12 项已接管，一级页 5 ready/1 pending。Core 自检覆盖规范串、目录计数、快照字段、回放跳过；UI 自检覆盖灯效页、颜色解析、亮度滑块、未知/不支持、dump；p3 增加真实开关/颜色/两侧亮度写入、关闭状态下写灯效后 `Power` 不变、状态文件落盘、UI `--set-once` 14 项、关闭状态回放只应用开关、结束时恢复原值。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（229 项）；UI `--selftest` 全绿（206 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（88 项）；p4 全 PASS（73 项）：

- Core 连接后四项灯效状态 known；写入关闭后应答 `confirmed`、快照 `keyboardLedsEnabled=false`、厂商注册表 `Power=0`。
- 关闭状态下写颜色与两侧亮度，应答 `confirmed`，快照与状态文件更新，厂商注册表 `Power` 保持 0（不得因写灯效重新点亮）。
- 开启后用 `GetCurrentKeyboardLedProfile`/`GetKeyboardBrightness` 回读颜色与两侧亮度；结束时颜色、两侧亮度与开关回到门禁开始值。
- UI `--set-once` 按顺序写入 14 项并回读；一级页 5 ready/1 pending、目录 24/12，灯效页显示当前开关、颜色、两侧亮度与当前电源。
- 启动回放：预置 `keyboardLedsEnabled=false` 与不同颜色/亮度，稳定窗口后只应用开关，颜色与亮度为 `skipped` 且厂商注册表 `Power=0`；预置 `keyboardLedsEnabled=true` 时四项按顺序回放。
- 结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.4 暖色校准与键盘空闲熄灭

P5.3 的暖色写入会用 `ceil(G/0.7)` 逆缩放，使厂商校准后的实际色等于用户输入。本阶段改为尊重厂商缩放：用户请求色原样交给厂商，profile/live 保留厂商实际值；UI 只显示用户请求色，不显示实际色。同时补键盘空闲熄灭控制，按 AC/DC 分开、六档（不超时、5 秒、30 秒、1 分钟、5 分钟、30 分钟）。

- **暖色语义。** `keyboardColor` 的规范值仍是用户请求色（大写六位，可带 `#`）；厂商按 `R>230 && B<20` 把绿色乘 0.7 写到 profile。`desired`/状态文件保存请求色，`lastWrite.observed` 与快照 `keyboardColor` 保留实际色。回读接受 `observed == requested` 或 `observed == Project(requested)`；live 已满足时不再调用 setter，避免重复缩放变暗。UI 从 `desired` 或 `restore.items` 显示请求色，绝不回退 live；消息也只显示请求色。
- **状态迁移。** 状态文件版本升到 2。加载 v1 时保留其它项与冷色；暖色请求因 P5.3 的预补偿语义已等于旧 live，直接重放会再暗 30%，所以丢弃该项（硬件保留当前颜色，UI 显示 `—` 直到用户重新选择）。未知版本仍拒绝整份文件。
- **空闲定时器。** 白名单增加 `keyboardIdleTimerAc`/`keyboardIdleTimerDc`（0–86400 秒；UI 六档）。Core 读 `GetIdleTimerValue()`、回调 `IdleTimerNotification`、写 `SetIdleTimerValue(value, ac)` 并按侧回读；快照增加两值与 `keyboardIdleTimerKnown`。confirmed 值进入 `desired` 与状态文件；回放顺序在两侧亮度之后，**不受 `keyboardLedsEnabled` 门控**（不会点亮键盘）。UI 灯效页增加两行六档按钮，非预设 live 显示“N 秒（非预设）”。
- **门禁。** p3 在关闭态写颜色/亮度/空闲并断言 `Power` 仍为 0；开启后断言 profile/亮度/空闲存活；写 `FFA500` 断言 live/observed 为 `FF7300`、desired 仍为 `FFA500`，重复写不再变暗；恢复原始 live 用门禁专用 pre-image。UI set-once 写 16 项并断言灯效页显示请求色与 6 行。启动回放 `state3` 16 项；关闭态回放只应用开关与空闲、颜色/亮度 skipped。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（247 项）；UI `--selftest` 全绿（209 项）；`Inspector.exe refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`；p3 全 PASS（90 项）；p4 全 PASS（73 项）：

- 暖色写入 `FFA500` 后 profile/live 为 `FF7300`、`desired` 仍为 `FFA500`，重复写入不再变暗；UI 只显示 `#FFA500`。
- 空闲 AC/DC 分侧写入（如 300/60）回读一致，状态文件与注册表 `Timer_AC/Timer_DC` 一致；关闭开关后写空闲项仍不改 `Power`。
- 关闭态回放只应用开关与空闲项，颜色/亮度 `skipped`；`state3` 的 16 项回放正常。
- UI 灯效页 6 行、颜色显示请求色、一级页仍 5 ready/1 pending、目录 24/12。
- 结束恢复灯光、空闲与开关原值，还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.5 审查修复

第三方逻辑漏洞扫描列了 17 项。逐条核实后只修确认且可达的部分：Patcher 的规格契约拒绝与 manifest 原子写、安装器的回滚阶段门与厂商重启、Core 连接发布守卫、管道探测有界读与 `watch` 负数夹取、UI 断连只读与显示模式去兜底。潜伏项、不可达项与超出最小面的项记入 `docs/review-deferred.md`，与实现不符的文档口径同批更正。

- **规格契约。** `patcher patch` 在哈希校验之后比对 `CatchTypes` 与生成器支持的集合逐项同序；不等即拒绝（退出 2），不产生输出文件。生成器不按规格改写 catch 集合，合规规格产出的 IL 与不带 `CatchTypes` 的规格逐字节相同。
- **manifest 原子写。** `snapshot` 的 `manifest.json` 先写同目录 `.tmp` 并 `Flush(true)`，再改名落位，避免半截文件。
- **回滚阶段门。** 回滚只在 `vendor-stopped` 及之后阶段比对基线；`snapshot` 阶段什么都没改，跳过校验。回滚失败时若厂商服务未运行则立即拉起，避免失去风扇与热保护。
- **连接发布守卫。** `TryConnect` 在 Refresh 之后、发布 `_client` 之前再检查一次停机，防止停机期间落定的刷新把连接写回已停止的 Engine。
- **有界探测。** 安装器的管道探测改用工作线程 + 有界 `Join` 读取 `ReadLine`，超时按失败处理；`watch` 的 `seconds` 负值按 0 夹取。
- **断连只读。** 设置页在控制服务断连时禁用所有行与应用按钮，已暂存批次保留；显示模式行只从快照 `displayModes` 取按钮，列表缺失时锁定，不再回退白名单。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（247 项）；Installer `selftest` 全绿（44 项）；UI `--selftest` 全绿（212 项）；合规规格 `patch` 退出 0 且 IL 与不带 `CatchTypes` 的规格逐字节相同；乱序 `CatchTypes` 退出 2 且无输出文件；`snapshot` 产物无 `.tmp` 残留且 `verify` 回 match；p2、p3、p4、e2e 全 PASS：

- 安装器自检断言 `snapshot` 阶段不跑基线校验、`vendor-stopped` 及之后才需要。
- 设置页断连后行与应用按钮禁用，点击应用不清空暂存；显示模式已知但列表缺失时该行锁定且拒绝选择。
- 结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.6 风扇

风扇曲线在厂商 1.0.3.11 实现里不可写，取证后把切片定为「风扇模式接管 + 默认曲线只读展示」，曲线编辑记入延后。一级页风扇格由占位转可用，六格全 ready。

- **取证。** `UWPerformanceData` 的 AC/DC 曲线表后备字段只出现在自己的 getter/setter，`set_AC_Curve_Table`/`set_DC_Curve_Table` 零调用，`.ctor` 只初始化 `Default_Curve_Table`；`GetRamFanTable`/`SetRamFanTable` 取这两张恒为 null 的表后解引用 `performance_table`，必然 NullReferenceException。12 组（3 模式 × Cpu/Gpu × AC/DC）各新建通道、先 `GetCurrentState()` 证明健康再调 `GetFanCurve`，全部 `FaultException Code=Receiver`，厂商 PID 不变、无新增 1026；`ContractDump` 对拍 `FanCurveSetting`/`FanTable` 线形与厂商一致，排除契约不匹配。`RestoreRamFanDefaultTable` 是纯读：只组装 `Default_Curve_Table` 的 performance/standard/quiet 三张表，无 PerfMode/ACPICtrl/EC 调用。
- **接管面。** 目录 `fanPower`（feature `FanPowerMode`）转已接管，24 项/13 项已接管。`fanPower` 是 umbrella id，不进白名单：风扇模式经既有 `profileConfig` 写入，因此自动进入期望状态、启动回放与默认值文件。本切片不新增写项，不改 `PerformanceControls`/`Engine`/`DesiredStateStore`/`ReplayController`。
- **默认曲线只读。** Core 在首次 `Refresh` 时惰性调 `RestoreFanCurve` 取 12 表，进程内只尝试一次；成功后缓存并随每个快照全量输出 `fanCurveDefaults`（每表 `{mode,type,ac,up[16],down[16],duty[16]}`）与 `fanCurveDefaultsKnown`。任何异常只置 known=false 并记日志，不影响同次 refresh 的其它读取项，也不判定连接失败。`duty` 是 EC 原始值（真机 0–200），`255` 是无温度阈值哨兵，UI 不按百分比显示或换算。
- **风扇页。** 新建 `FanPage`：电源与转速行（`metrics.Fan` 的 `CpuFanSpeed`/`GpuFanSpeed`）、三档 AC/DC 风扇模式分段按钮（CPU=1 时该侧噪声低锁灰）、曲线三选择器加 16 行只读表、复用设置页底栏。暂存只产 `profileConfig`，CPU 段从 live 原样保留；基准开启整页只读并清暂存，断连禁用但保留暂存。
- **安全边界。** 本切片不写曲线，热风险面为零；不给厂商二进制追加 IL 补丁去修 null 曲线表，不直接读写 EC 端口。`RestoreFanCurve` 的只读性依赖厂商版本，未加运行时哈希守卫；版本依赖与曲线可写时的硬下限/高温锁定策略记入 `docs/review-deferred.md`。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（257 项）；UI `--selftest` 全绿（228 项）；Installer `selftest` 全绿（44 项）；p3 97 项全 PASS：非活动档位风扇模式写入回读一致且活动档位不变、随后恢复原表；默认曲线 12 表 × 16 点；转速在风扇写入与曲线读取前后连续；风扇页三行等于门禁开始值、曲线 known、转速非空并截图。p4、p2、e2e 全 PASS；结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.7 光条

「光条」是厂商契约里的 lightbar（`IntelSDK.LightbarProfile`），不是 `ChassisLed`。取证确认这条路径是真实 EC 写入且回读精确，与风扇曲线的恒 null 表缺陷不同，因此切片定为接管单色、呼吸与两侧空闲熄灭；彩虹与真正的开关语义记入延后。灯效格保持 ready，只在页内新增分区。

- **取证。** `SetLightbarProfile` → `UWManager.SetLightbarProfile` → `UWLedLightBar.SetCurrentProfile`：存静态字段 → 10 次注册表写 → `RGBLightbar_EC.ApplySetting`/`ApplyOnOff` 经 `ACPICtrl` 写 1864/2018/2020 端口，档位乘 2 落字节。`GetCurrentLightbarProfile` 返回该静态字段。`CurrentLightbarProfileNotification` 全程序集零调用点，真机 12 次写入期间回调计数为 0，只能主动回读；`LightBarIdleTimerNotification` 可达，写 5 秒后约 123 ms 收到回调。注册表 `HKLM\SOFTWARE\Uniwill\RGBLightbar` 有 11 值，本机取证前全 0、`Timer_DC=30`，与 NSS `.cctor` 默认一致。NSS `RgbMax=100` 且 hex 往返有损，服务对档位不做夹取（真机存下 127 与 255），Core 按厂商声明面固定上限 100。写→回读 0–4 ms，`ApplyGapMs` 为 0。判别方法与 IL 位置见 `docs/recon.md`。
- **接管面。** 目录 `lightbarSingleColor`（feature `LightbarSingleColor`）转已接管，24 项/14 项已接管。白名单新增五项：`lightbarColorAc`、`lightbarColorDc`、`lightbarBreathing`、`lightbarIdleTimerAc`、`lightbarIdleTimerDc`，共二十二项。颜色规范串是 `R|G|B`，每段 0–100，`0|0|0` 即熄灭；空闲范围 `0`–`18000`（NSS `IDLE_MAX_INT` 为 5 小时），比键盘窄。五项进入期望状态与启动回放，回放集 21 项，不进默认值文件，`DesiredStateStore.Version` 保持 2。
- **读改写与厂商缺陷防护。** `SetCurrentProfile` 不判空即解引用两侧，任一侧为 null 会让厂商服务 NullReferenceException。Core 每次写入先读当前 profile，两侧任一缺失即抛 `LightbarProfileNotFoundException`；写入只替换被写侧为 `Monocolor`，未写侧与呼吸原样拷贝，因此写 DC 不动 AC、写呼吸不动颜色。回读逐值相等，无请求/实际分离，也不需要暖色那类投影。
- **开关行是派生控件。** 主端点没有光条开关操作，`SwitchLightBarLED` 只在 console 端点，而该端点的客户端 `UniwillConsole.exe` 在本机已被改名屏蔽。按厂商自己的模型（`isEnabled(Color)=Color!=Black`）用全 0 表达关闭：开关行与颜色行共享同一侧暂存，同侧只发一条颜色写项。开启时还原 Core 记忆的上次非零颜色（快照 `lightbarLastColorAc/Dc`），无记忆用白色 `100|100|100`，与 NSS `SetPreviousProfile` 兜底一致。记忆只存在 `StateCache`，不进状态文件——`DesiredStateStore.Load` 拒绝非回放键，塞记忆键要改存储契约，代价大于收益。
- **灯效页。** 扩展现有页面为「键盘灯」「光条」两个分区，键盘 6 行不变，光条 7 行（AC/DC 各一个开关行与颜色行、一个全局呼吸行、两侧空闲行），共 13 行。颜色行是 R/G/B 三个 0–100 滑条加数值与色块，色块只按 `档位×255/100` 做显示换算；厂商当前 Effect 不是 `Monocolor` 时提示「应用后改为单色」，不锁灰。光条可用性由 `lightbarSingleColor` 单独判定，不支持时只有这 7 行锁灰。应用顺序排在键盘段之后：AC 颜色 → DC 颜色 → 呼吸 → AC 空闲 → DC 空闲。一级页版式与六格状态不变。
- **安全边界。** 不连 console 端点、不调 `SwitchLightBarLED`，不直接读写 EC 端口，不碰 `HidLightbar` 注册表子树。两个光条回调转发点已在 29 点补丁规格内，不改规格、不给厂商二进制追加 IL。不接管 `lightbarMultiColor` 与 `chassisLed`：厂商能力清单是硬编码的 3,4,6,8,9,10,11,12,13,14,17,22，只声明 `LightbarSingleColor`，而 NSS 默认 profile 却是 Rainbow、真机写彩虹也被接受，能力声明与行为不一致，事实记入延后。光条是否真的点亮/变色/呼吸/到点熄灭由取证观察窗人工确认，门禁只验证数据面。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（283 项）；UI `--selftest` 全绿（241 项）；Installer `selftest` 全绿（44 项）；p3 105 项全 PASS：两侧颜色、呼吸与空闲写入回读逐值相等，未写侧不被改动，`0|0|0` 熄灭后记忆保留并可重新点亮，五项进期望状态而记忆键不进；UI `--set-once` 21 项逐项确认；灯效页 13 行、目录 24/14，键盘分区与滚动后的光条分区各截图一张；启动回放与关闭态键盘回放保持。p4、p2、e2e 全 PASS；结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.8 屏显

OSD 不是「没有回读」，而是回读在注册表而不在 WCF 面：`EnableOnScreenDisplay` 置静态标志并写 `HKLM\SOFTWARE\Uniwill\OSD\Enable`，与键盘整灯开关 `Power` 同一模式。更关键的是厂商服务端只上报不渲染——`UWOSD::Osd_Event` 全是 EC 码分派，画面原本是 NSS 的事，而本安装已禁用 NSS 自启。所以只翻厂商标志等于空壳，接管必须自带屏显。

- **取证。** 装箱 Boolean + `RegistryValueKind.DWord` 实测确实落盘为 1/0；同一标志门控 `OsdCodeReportHandler`，开启态写 FnKey 收到 1 条 `OsdNotification`、关闭态收到 0 条，且 WCF 写键锁同样触发屏显事件。status 极性按类型不同：`WindowsKeyLock` 同向、`FnLock` 与 `CapsLock` 反向、`TouchpadOn`/`DisableTouchpadToggle` 同向、`AirplaneMode` 同向、`PerformanceMode` 的 status 是 `ProfileIndex`；`MicrophoneMute`/`RGBKeyboardBrightness`/`NumPad`/`PowerAdapter` 尚未实测，渲染器忽略而不猜方向。逐项记录见 `docs/recon.md` 与 `staging/p58-recon.txt`。
- **接管面。** 白名单新增 `keyOsd`（布尔），共二十三项；目录 `keyOSD` 改 id 为 `keyOsd` 并转已接管。`batteryChargeRate` 与 `keyNumPad` 从目录移除而不是标记延后：前者厂商根本没有实现（特性清单不声明 21、三个端点无对应操作、`DischargeRate` 只写不读），后者走 console 端点而本机该端点无客户端。目录收口到 22 项/15 项已接管，快捷开关组与电池组都不再有「本组其余 N 项尚未接管」。
- **事件通道。** `OsdNotification` 写缓存并递增序号，快照下发 `keyOsd`/`keyOsdKnown`/`osdSeq`/`osdType`/`osdStatus`/`osdAtUtc`。第二条管道 `NUCFix.Osd.v1` 只推不读、单客户端独占，事件到达即推一帧，开关态变化也推一帧（序号不变）。不复用主管道：那条被控制台 UI 独占，而 Core 仍是唯一 WCF 客户端，屏显进程不连厂商服务。这条管道绑定失败只记警告，主管道才是启动判据。
- **屏显进程。** 新增 `src/NUCFix.Osd`（纯代码 WPF，无 XAML）：无边框、透明、置顶、`ShowActivated=false`、`Focusable=false`、`IsHitTestVisible=false`，`SourceInitialized` 里加 `WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT`，绝不调 `Activate()`；工作区底部居中、任务栏之上，约 1.5 秒自动隐藏，新事件重置计时。只在功能开启时后台常驻，`enabled=false` 或退避预算（1/2/4/8/10 秒）内管道始终不可达即退出。`--selftest` 覆盖映射表、极性、隐藏计时、窗口样式常量与管道读取，不建窗口句柄也能跑。
- **自启与生命周期。** UI 管 `HKCU\...\Run\NUCFixOsd`：观察到 true 就写值并拉起，false 就删值并结束进程；进程按映像路径匹配而不只按进程名。标志可能不经 UI 写入而变化（启动回放、厂商自己的控制台），所以每次快照按观察到的标志对账。这是功能条件自启而不是登录自启，安装器只负责卸载/回滚清理；该值刻意不进 Patcher 的基线启动项名单，否则每次开关屏显都会让 verify 报 drift。
- **安全边界。** 不改厂商二进制、不连 console 端点、不直接读写 EC。`keyOsd` 不参与键锁的 1 秒去抖。真实屏显外观（置顶、不抢焦点、自动隐藏）由观察窗人工确认，门禁只断言窗口样式常量、事件映射与自启键/进程的对账。

### 验收门

`build.cmd` 返回 0；Core `--selftest` 全绿（310 项）；`NUCFix.Osd --selftest` 全绿（26 项）；UI `--selftest` 全绿（255 项）；Installer `selftest` 全绿；p3 113 项全 PASS：`keyOsd` 写入回读与注册表 `Enable` 逐值相等、进状态文件，开启态写键锁 `osdSeq` 递增且 `osdType=FnLock`、关闭态不递增，UI `--set-once` 22 项逐项确认且屏显自启键与进程真的出现、结束后回到起点，快捷开关页 3 行、目录 22/15 并截图；结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。观察窗另以机器断言覆盖屏显外观：写键锁触发吐司后前景窗口不变、窗口带 topmost ex-style、4 秒内自动隐藏、FnLock 写回原值，并留屏幕区域截图供人工复核；极性链端到端自洽（锁定写→status=0→吐司「Fn 键已锁定」，与取证解锁→status=1 互反）。自启键与进程的增删、UIA 关闭路径、卸载清理（p4）均真机验证。四个未实测热键极性与 Windows ICC 冲突仍待人工。

## P5.9 厂商色彩组件

显示色彩的物理生效链断在被改名的 `UniwillConsole.exe` 上：apply 链最终走 console 端点回调，服务自带的 gamma ramp 实现是零调用点的死代码。本切片恢复该组件以保留厂商功能，同时让本项目自带「屏蔽其错误色彩管理」的能力。

- **共用落位知识。** 新增 `src/Shared/ConsoleComponent.cs`：固定目录（`Environment.SystemDirectory` 拼 `UniwillService`）、两个名字（`UniwillConsole.exe` / `1UniwillConsole.bak`）、原厂 SHA-256（取自 `baseline/manifest.json`）、当前态判定与改名，复用 `FilePlacement.Sha256`/`SameHash`。`build.cmd` 的 Core 编译段加入 `src\Shared\*.cs`。**只改名，绝不写字节**，不碰 DriverStore；改名前后都校验哈希等于原厂值，不符即拒绝。
- **Core 写项。** `vendorConsole` 布尔（true=组件在位/启用，false=改名屏蔽），入参只有布尔、不接受任何路径，目录与名字全部来自 `ConsoleComponent`。屏蔽先改名再按映像路径 bounded kill（预算 2 秒，不越过 worker body 的 4.5 秒截止）；恢复只改名。确认判据是目标名在位、另一名不存在、且无该进程；改名成功但进程未退出返回 `console process did not exit`，重试幂等。快照加 `vendorConsoleEnabled`/`vendorConsoleKnown`/`vendorConsoleRunning`。**不进状态文件、不参与回放**：文件名本身就是持久态。
- **启用不是即时生效。** 服务在 OnStart 与 OnSessionChange 里拉起 console 进程，OnStop 结束它们。所以改名是持久屏蔽（跨重启与会话切换都成立），改回原名不会立刻有进程。本切片不重启厂商服务、不自建 `CreateProcessAsUser`；UI 靠 `vendorConsoleRunning` 区分「已启用，等待下次登录」与「已启用并运行中」，文案必须说清。
- **Patcher 识别改名对。** `VerifyFiles` 在清单记录的屏蔽名缺失但启用名存在且 size+hash 相符时报 `console: enabled` 且不计 drift，`ReportExtraFiles` 对同一对豁免；`RestoreFiles` 还原后若两名同时在位就删除启用名、归一到清单记录的屏蔽名（dry-run 报 `would normalize`）；`PruneExtras` 把启用名识别为已知替代名并保留。这是卸载/回滚能在任意开关态下通过 verify 的关键——`Installer` 在 verify 非 0 时直接抛异常。
- **安全边界。** 不接管 `EnableDisplay(bool)`：厂商忽略入参、无条件调 `OffDisplay()`，语义是关屏而不是开关显示管理。不给厂商二进制追加 IL，不碰 WindowsApps 包内文件。

### 验收门

Core 自检覆盖改名对判定、哈希守卫拒绝、布尔规范串、目录 23/16（新增 `vendorConsole`，`displaySettings` 仍未接管）与 `vendorConsole` 不在回放键集合；Installer 自检覆盖 restore 归一与 prune 保留启用名。p3：屏蔽后断言屏蔽名在位、启用名不存在、无该进程、哈希等于原厂；启用后断言名字互换、哈希不变、进程仍未出现；再屏蔽还原，门禁用例结束时必须是屏蔽态。p4：在启用态下各跑一次完整卸载与回滚，断言 restore 归一后 verify 回 match，`restore --prune --dry-run` 在两种态下都保留改名对。进程结束路径由取证观察窗覆盖。

`build.cmd` 返回 0；p3 118 项全 PASS：改名对字节等于基线原厂哈希，屏蔽后只有 `1UniwillConsole.bak` 在位且无该进程，启用后名字互换、哈希不变、本次会话仍无进程、快照 known 且 running=false、状态文件不含 `vendorConsole`，再屏蔽回到门禁开始的改名态；显示页的组件开关与进程态与文件系统实测一致并截图。组件态另由 Core 工作线程每 5 秒重读（`Engine.TickVendorConsole`），外部改名或厂商服务在会话切换拉起进程后快照无需 refresh 即跟随——这是色彩观察窗发现的「开关停旧值」缺陷的修复，p3 以 Core 背后改名、仅 watch 帧跟随作回归。p4 85 项全 PASS：启用态下完整卸载与回滚各跑一次，restore 归一到屏蔽名后 verify 回 match，`restore --prune --dry-run` 在两种态下都保留改名对；卸载前预置的 `NUCFixOsd` 值与屏显进程被卸载清零；安装后 UiProbe 断言目录 23/17。结束还原基线、`UniwillService` 运行、厂商色彩组件处于屏蔽态、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.10 显示色彩

数据面已实测全通：5 个模式逐值保真、厂商 clamp 对范围内值无投影、`Contrast` 的 float→DWord 无损、未写模式不受影响、恢复默认回到出厂值、色彩管理总开关跟随写入。本切片把这些能力接到 UI。

- **Core 写项。** `displayModeConfig` 复合串 `<模式>|<brightnessAc>|<brightnessDc>|<contrast>|<colorTemp>|<R>|<G>|<B>`，照 `profileConfig` 的模式：亮度 0–100、对比度 0–100（线上是 `Single`）、RGB 各 0–255（中性 128）、色温 4000–10000 步长 100。写入是读改写——按类型从 `GetSavedDisplayModes` 找真实 `Index`（不是类型序号），保留 Index/Type 后替换 7 个字段；模式不存在复用 `DisplayModeNotFoundException`。回读比对整条 7 字段，**不依赖回调**（编辑非活动模式时 `Current=false`）。回放键 `displayModeConfig.<模式>`，排在 `displayMode` 之后。
- **瞬时项与总开关。** `displayModeRecover` 值为模式名，写入口先校验索引存在——厂商 `RecoverDisplayMode` 对 `Table.Find` 与 `DefalutTable.Find` 都不判空直接解引用，非法索引必然 NullReferenceException。**不进状态文件、不回放**，否则每次启动都会抹掉用户编辑。`displayModeManagement` 布尔，回读注册表 `Display\DisplayColor\ModeEnable`，进回放且排在 `displayModeConfig` 之前（先决定套用 saved 还是 StdMode）。
- **色温范围是产品决定。** 厂商不夹取（3000–12000 全部原样保存），所以 4000–10000 步长 100 是产品选择而非厂商契约，覆盖厂商 5000/6500 默认，文档写明这一点。
- **显示页。** 新增 `src/NUCFix.Ui/DisplayPage.cs`，结构照 `FanPage`（选择器 + 单块）与 `LightingPage`（滑条 + 色块预览）：厂商色彩组件（从设置页移入）、显示色彩管理开关、显示模式选择、编辑目标模式选择器（可与活动模式不同）、该模式的亮度 AC/DC/对比度/色温/RGB 滑条与预览、恢复默认按钮（走 `ConfirmDialog`）。`MainWindow` 加 `display` 路由，设置页的 display 组随之移除。页面必须明说厂商组件刚启用时本次会话不生效、色彩编辑只改厂商存档。
- **目录与快照。** `displaySettings` 转已接管，作为「色彩编辑 + 色彩管理总开关 + 厂商组件开关」的 umbrella id（与 `fanPower`/`keyboardLed` 同性质，本身不是写项），目录 23 项/17 项已接管，白名单到 27 项。快照加 `displayModeManagement`/`displayModeManagementKnown`；`displayModes` 已含全部 7 个字段，无需改动。注册表读取新增 `DisplayColorState.cs`，注意值名是 `Temperature` 而不是 `ColorTemp`。`config/console-defaults.json` 不变（仍 10 项）：显示偏好没有跨机型默认值。

### 验收门

Core 自检覆盖 27 项白名单、复合串规范与拒绝、按模式回放键、`displayModeRecover`/`vendorConsole` 不在回放集、目录 23/17、注册表读取降级为未知。UI 自检覆盖显示页行数与选择器、暂存与应用顺序、恢复默认确认、未知/不支持/断连锁灰与暂存保留、厂商组件等待文案、dump 映射与六格导航。p3：逐模式写一组与当前不同的参数，断言 confirmed、`GetSavedDisplayModes` 逐字段相等、注册表 `Color<index>` 一致、未写模式不变；写活动模式断言回调 `Current=true`、写非活动模式断言 `Current=false` 且 live 活动模式不变；恢复默认回到取证记录的出厂值；色彩管理开关断言注册表 `ModeEnable`；索引不存在时拒绝且不触硬件；结束逐模式还原原值。内置屏的物理效果由观察窗人工确认，门禁只验证数据面。

`build.cmd` 返回 0；Core `--selftest` 全绿（341 项）；UI `--selftest` 全绿（265 项）；Installer `selftest` 全绿（48 项）；`NUCFix.Osd --selftest` 全绿（26 项）；p3 129 项全 PASS：五个已保存模式逐组写入后厂商表与注册表 `Color<index>` 逐字段相等、其余模式保持上一次确认值、编辑非活动模式不改动活动模式，逐模式恢复默认回到取证出厂值，`ModeEnable` 跟随写入，未知模式名在规范化阶段被拒不触服务，结束五模式与 `ModeEnable` 全部还原；在 Core 背后把组件改名再改回，仅凭 watch 帧断言快照两次跟随；UI `--set-once` 23 项逐项确认；显示页六分区导航、组件开关与进程态等于文件系统实测，整页与滚动后的恢复默认分区各截图一张；启动回放 `state3` 含色彩管理与按模式配置并随回放应用。结束还原基线、`UniwillService` 运行、厂商色彩组件处于屏蔽态、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

## P5.11 观察窗反馈修复

首轮人工观察窗九条反馈：Win 键开关语义反了（vendor 项是锁，产品语义是启用开关）；吐司过大且状态变化不重弹；亮度三档无吐司；CapsLock vendor status 不可靠；需要全屏抑制开关；性能键需要响应；麦克风方向待复测；NumPad 因 BIOS 延后；插拔电源无事件。

- **Win 键行**：标签「Windows 键」，开=可用；反转只落 LiveValue 与暂存转写值两处，dump 与 Core 写项保持 `keyWinLock` 原值。物理屏蔽的根因是 vendor 语义反转：`EnableWinKey(State)` 的入参是启用标志（true＝可用），Core 在写入、回读与 `KeyStateNotification` 入缓存三处边界取反；真机两段验证锁定态 Win/Win+D 无反应、解锁态可用。吐司文案仍描述锁定态，`WindowsKeyLock` 的 vendor status 即启用标志（写锁定上报 0、写解锁上报 1，实测事件时刻同步），渲染按反向文案。
- **吐司形态**：面板 360×76→180×38、内边距 20→10、字号 17 不变；Present 已可见时先隐藏再显示（状态变化重弹）。
- **极性映射**：`RGBKeyboardBrightness` status 0/1/2 → 键盘亮度 0/50/100%；CapsLock 改取系统 `GetKeyState(VK_CAPITAL)`（新增 `OsdKeyState`），vendor 事件只作触发；`MicrophoneMute` 复测定标 status0=静音开后接入。
- **电源吐司自研**：vendor 无 PowerAdapter 上报点，屏显进程监听 `WM_POWERBROADCAST` 电源状态变化自画「电源已连接/已断开」（`OsdPower`），与其余吐司同生命周期与全屏抑制。
- **benchmark 首按自动退**：vendor 热键在 benchmark 下只改存档且继续覆盖、不会自退 benchmark；Core 在首个性能键事件且 benchmark 开启时经单写者路径写 `benchmarkMode=false` 再重读 profile（`ShouldExitBenchmark`）；UI 发起写入的互斥守卫不变。
- **全屏抑制**：快捷开关页第 4 行「全屏时显示吐司」（UI 本地偏好，`HKCU\Software\NUCFix\OsdShowInFullscreen`，缺失=0=抑制），随应用落注册表但不进 Core 写队列；OSD 每次渲染前读值，前景窗口覆盖**吐司所在显示器（主屏）的完整范围**（排除 Progman/WorkerW）时跳过吐司（`FullscreenDetector`，纯函数 `CoversMonitor` 供自检）。按显示器边界而非工作区比较，也使普通最大化窗口自然不算全屏（其底边停在任务栏之上）；Chrome F11 全屏仍带最大化标志，不能按 `IsZoomed` 排除。真机 A/B：全屏下默认全部抑制，开关置 1 后同一按键正常出吐司。
- **性能键**：Engine worker 见 `PerformanceMode` 事件新序号调一次 `ReadProfiles()`（`ShouldRefreshProfiles` 纯函数），UI 档行跟随热键；vendor `SwitchNextProfileIndex` 在 Whisper 下先解除覆盖再返回保留的 `Current_index`、benchmark 走 `OSD_ToggleBenchmarkMode`，记入 `docs/core.md`。
- **取证结论**：vendor OSD 上报 helper 16 个调用点无 type 7 → PowerAdapter 厂商无实现，移出待实测；NumPad 根因补 BIOS 关闭 + 87 键 NumLock 改键，延后。

### 验收门

`build.cmd` 返回 0；Core 自检 345、UI 自检 269、OSD 自检 37、Installer 自检 48 全绿；p3 131 项全 PASS（快捷开关页 4 行、Windows 键写值反转、全屏偏好 UIA 往返写注册表 1 再回 0 并自清理，其余写项/回放/set-once 保持）；p4 85 项全 PASS（载荷含新 UI/OSD 二进制，卸载清理不变）。结束还原基线、`UniwillService` 运行、无偏好键残留、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。复测窗（人工在场）完成：麦克风方向、亮度三档、Caps 系统态、性能键档位、电源插拔吐司与减半尺寸观感确认；Win 键两段物理验证（锁定态按 Win 无反应、解锁态可用）配合吐司「已锁定/已解锁」一致；全屏抑制真机 A/B 通过（全屏下默认不画，开关置 1 后正常显示）。

## P5.12 审查修复

第三方只读审查确认五条缺陷，本轮收前三条：显示色彩在 UI 应用路径上被本地校验整批拒绝、屏显渲染器把「未知」当「关闭」退出后无人重拉、单客户端名额可被不读管道的会话永久占住。改名对双向与 worker 顶层护栏留下一轮，SCM 失败恢复记入延后。

- **显示色彩本地校验。** `ControlSpec.CanonicalValue` 补 `displayModeConfig` 分支，与 Core 的 `TryParseDisplayModeConfig` 同口径：8 段、模式名精确匹配、亮度 AC/DC 与对比度 0–100、色温 4000–10000 步长 100、RGB 各 0–255，规范串用 invariant 整数去前导零，非法返回 null。Core 仍是最终权威，UI 只做提前拒绝，两处规则必须同步。缺口是整批拒绝：暂存色彩字段后，同一次 Apply 里的组件开关、色彩管理、模式选择与恢复默认一起被拒，不是只丢色彩项。
- **集成路径必须有门。** 页面自检只断言 `PendingChanges()` 形状与 dump，`StartWriteSequence` 用例只用 `profile`，p3 的色彩段走 `CoreCli set`，`--set-once` 列表不含该项——四处都绕开了 MainWindow。新增 UI 自检经 fake `IWriteClient` 驱动完整应用路径（正例、四类非法值负例、色彩与组件开关混合批），并把 `displayModeConfig` 加入 p3 的 `--set-once`（24 项，排在 `displayModeManagement` 之后），还原沿用既有 `Restore-Perf` 的逐模式原值。此后新增任何写项都要有一条真正驱动 `StartWriteSequence` 或 `--set-once` 的用例，不能只测页面暂存。
- **显示页效果状态。** 编辑本来就始终可用：滑条与恢复只看已连接与编辑目标，屏蔽态与管理关闭态不锁，暂存跨快照、导航与断连都保留。本轮只补一行状态文案与可测状态：`DisplayPage` 暴露 `EffectState`/`EffectText`，按 locked（断连／无 saved 模式／管理未知）> unknown（组件未知）> blocked（组件屏蔽）> management-off（管理关闭）> enabled-idle（启用无进程）> active 的优先级取一个态，页面顶部渲染文案（`Display.EffectState`），dump 加 `displayEffectState`/`displayEffectText`。不做跳转按钮，不改六个分区、`displayRowCount`、Apply 顺序与锁定规则。
- **消息条项目名。** `UiState.ItemText`/`ItemValueText` 补 `displayModeConfig`、`displayModeRecover`、`displayModeManagement` 三项，避免应用路径打通后消息条显示英文 item 名与裸规范串。光条的同类缺口不在本轮。
- **屏显帧带 known。** `OsdFrame` 增加 `known`（来自 `_keyOsdKnown`），渲染器只在 `known && !enabled` 时退出，`!known` 或缺键忽略该帧并保持运行。**推帧判据必须同时加 `known`**：`PushLoop` 现在只比 `seq` 与 `enabled`，`known` 由 false 翻 true 而 `enabled` 恒 false 时不会推帧，渲染器会永远停在未知态空转。判定抽成可测纯函数，OSD 自检覆盖三态与缺键，Core 自检覆盖「known 翻转、enabled 不变」也推帧。
- **UI 监督屏显进程。** `SyncOsdAutostart` 除标志外还看进程：`keyOsdKnown && keyOsd && !osdProcessRunning` 时重新 `Enable`，带 10 秒冷却；`keyOsdKnown && !keyOsd && (osdProcessRunning || RunKeyPresent)` 时 `Disable`；未知不动作。动作与冷却判定抽成纯函数供自检断言边界，避免自检等待真实冷却。`Enable`/`Disable` 的幂等与按映像路径匹配不变。管道命名空间不改：p3 四处 Core 启动都已传独立 `--osd-pipe`，p4 只用安装后的服务。
- **会话名额看门狗。** 每个会话一个 500 ms 检查：单次帧写在途超过 3 秒，或连接后 10 秒内没收到任何请求，即强制结束该会话——置 `_closed`、由检查线程 Dispose 该会话的 `NamedPipeServerStream`，让阻塞的 `WriteLine` 与 `ReadLine` 都失败，名额仍由 `HandleClient` 的 finally 释放。不从检查线程 Dispose 正在写的 `StreamWriter`，`DisposeWriterIfIdle` 的模式保留。这条 Dispose 路径与现有 `cancel` 收尾是同一套（`reader.Dispose()` 本来就会在写在途时释放底层管道），p2 已证明 Core 存活。判定抽成纯函数供自检覆盖健康慢读与卡死的边界。看门狗日志含 `wedged in a write`，p2 对该行的硬断言保持为真。
- **看门狗不改现有语义。** 帧仍可丢，请求应答仍是 3 秒等待后结束会话，`watch`/`cancel`/`busy` 与同连接继续请求都不变。p2 现有 `stall 5`、`stall 25`、`eof/connection closed`、`wedged in a write` 四条断言全部保持；新增两条：卡死客户端仍连着且未发 `cancel` 时新客户端能拿到 `status`，以及连上后一个请求都不发的客户端在握手预算内被结束。
- **留下一轮的两条与一处更正。** 改名对只支持 T0 为屏蔽名的方向，启用态 T0 会让 verify 报 drift 并卡住卸载/回滚；对称化时 `IsRenamePair` 必须保持目录限定（清单里还有 package 目录下的同名 `UniwillConsole.exe`），`PruneExtras` 必须豁免原厂字节的 counterpart（否则启用态 T0 下屏蔽名会被删除，而那可能是厂商组件的唯一副本），Installer 自检里 `!IsRenamePair(EnabledPath)` 的断言要反转。worker 顶层护栏、`ServicePid` 与进程枚举防御、Logger 的 console 写入加固同留下一轮；审查声称的「`GetProcessesByName` 返回后取 `.Id` 抛 `InvalidOperationException`」未证实——PID 在枚举时已缓存，真正的残余风险是枚举本身抛，且 `VendorConsole.Matches` 已捕获 `MainModule` 的两种异常，下一轮不要把该机制写成取证事实。

### 验收门

`build.cmd` 返回 0；Core、UI、OSD、Installer 自检全绿且新增用例含失败路径：UI 覆盖 `displayModeConfig` 经 `StartWriteSequence` 到达 fake client、四类非法值本地拒绝、混合批不被整批拒、效果状态六态与暂存保留、屏显重拉与冷却边界；OSD 覆盖 `known` 三态与缺键；Core 覆盖看门狗判定边界与 known 翻转推帧。p2 全 PASS（现有 stall/cancel/watch/强杀保持，新增卡死与静默两条）。p3 全 PASS（`--set-once` 24 项逐项确认并还原、显示页状态字段与文件系统实测一致、强杀屏显进程后 UI 在冷却预算内重拉且自启键仍在，其余写项/回放/截图保持）。本轮不动安装器与 Patcher，p4 不在验收面内。结束还原基线：`Patcher verify` 回 match、`UniwillService` 运行、厂商色彩组件处于屏蔽态、屏显自启键与进程回到门禁开始值、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。Core 停机超过退避预算后渲染器自行退出、Core 重启后 UI 在冷却后重拉屏显，以及显示页色彩编辑的物理生效，均已人工确认。

`build.cmd` 返回 0；Core 自检 350、UI 自检 291、OSD 自检 43、Installer 自检 48 全绿；`Inspector refs` 仍确认 UI 不引用 `NUCFix.Contracts` 或 `System.ServiceModel`。p2 42 项全 PASS：卡死客户端仍连着且未发 `cancel` 时名额在 4464 ms 释放，连上不发请求的客户端在 10367 ms 被握手预算结束，现有 `stall 5`/`stall 25`/`eof 或 connection closed by core`/`wedged in a write` 四条断言保持。p3 133 项全 PASS：UI `--set-once` 24 项逐项确认（含 `displayModeConfig` 经 MainWindow 本地校验）并按逐模式原值还原，显示页效果状态等于按实测组件与管理推导的态（本机屏蔽态为 `blocked`），标志保持为开时强杀屏显进程后 UI 重新拉起且自启键仍在，其余写项/回放/截图保持。结束 `Patcher verify` 回 match、`UniwillService` 运行、厂商色彩组件处于屏蔽态、`NUCFixOsd` 值与屏显进程均回到门禁开始值、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。本轮未动安装器与 Patcher，p4 不在验收面内。

## P5.13 审查修复（续）

收审查剩下的两条：厂商色彩组件改名对只支持 T0 为屏蔽名的方向、Core 工作线程没有顶层异常护栏。SCM 失败恢复仍延后。

- **改名对双向。** `ConsoleComponent.IsRenamePair` 对启用名与屏蔽名都返回 true，**保持同一 `InstallDirectory` 限定**——清单里还有 package 目录下的同名 `UniwillConsole.exe`，放开目录会把厂商包副本误判成改名对。新增 `CounterpartPath(path)` 返回另一个名字，`IsOriginal` 仍按原厂 SHA-256 判定。
- **verify 双向豁免。** 清单文件缺失时，若 counterpart 在位且 size+hash 等于清单值，报 `console   : enabled/blocked (rename pair)` 并登记进 known，不计 drift；两个方向共用一套判定。
- **restore 双向归一。** `RestoreFiles` 之后若两个名字同时存在，删除**不属于清单路径**的那个，前提是它是原厂字节；非清单名不是原厂就保留并交 verify 报偏差。`--dry-run` 报 `would normalize`。
- **prune 严格豁免。** counterpart 是原厂字节、**且清单记录的名字也已在位且字节相符**时才豁免不删。比现有「启用名是原厂就保留」多一个条件，保证 `RestoreFiles` 某个条目还原失败时 prune 不会删掉 System32 里仅存的组件目录项。删目录项不毁字节（与 DriverStore 副本共享硬链接），但会让厂商色彩管理失效直到手工修复。
- **worker 顶层护栏。** `WorkerLoop` 整个循环体进 try/catch，记录异常类型与消息后退避 250 ms 继续；不吞 `item.Body()` 的业务失败（`_queue.Complete(item, null, ex)` 语义不变），不因异常自行停线程。
- **三处裸奔点。** `ServicePid()` 的进程枚举、`VendorConsole.CountMatching()` 的进程枚举、`Logger.Write` 的 console 写入各加边界。`ServicePid` 读不到返回 0，不让连接发布路径抛；`TickVendorConsole` 捕获并记日志，不改 `Matches` 的「读不到映像路径就不算匹配」语义。审查声称的「`GetProcessesByName` 返回后取 `.Id` 抛 `InvalidOperationException`」未证实——PID 在枚举时已缓存，真正的残余风险是枚举本身抛，不写成取证事实。`OldConsoleRunning`、`WriteRunner.Run`、`VendorConsole.Matches` 已有边界，不重复加。

### 验收门

`build.cmd` 返回 0；Core、UI、OSD、Installer 自检全绿：Installer 自检反转 `!IsRenamePair(EnabledPath)` 并补双向纯函数与目录限定用例，Core 自检覆盖护栏不改业务失败语义。p2 保持（强杀/重连/卡死/静默/事件断言）。p4 新增启用态 T0 夹具：snapshot 前把屏蔽名改回启用名，安装 → Core 屏蔽 → 卸载与回滚各一次，断言 T0 记录的是启用名、无 `uninstall-failed`/`rollback-failed`、归一回启用名、改名对字节仍为原厂、无残留进程。安装态本身就有合法 drift（厂商二进制已打补丁、NSS 守卫已删），所以屏蔽后只隔离断言改名对这一项：`verify` 走 counterpart 豁免且不报 `missing`/`extra`/`size`/`hash`；全量 `verify` 回 match 放在卸载/回滚之后，对事先保存的 T0 复核（`verify` 的 drivers 段按清单所在目录找导出备份，保存时 `drivers` 子树必须一起搬）。屏蔽态 T0 的现有用例保持；`finally` 无条件把本机恢复成门禁开始的方向，收尾单独断言方向——`Test-Clean` 不看改名对，安装中途两个方向都合法。结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

`build.cmd` 返回 0；Core 自检 353、UI 自检 291、OSD 自检 43、Installer 自检 50 全绿。p2 42 项全 PASS（卡死、静默、强杀、事件断言保持）。p4 103 项全 PASS：启用态 T0 下安装采集到的是启用名，Core 屏蔽后 `verify` 输出 `console   : blocked (rename pair)` 且改名对无 drift，卸载与回滚各一次都归一回启用名、字节仍为原厂哈希、对保存的 T0 全量 `verify` 回 match、环境无残留；屏蔽态 T0 的 `restore --prune --dry-run` 输出 `prune --  : kept console rename pair`，证明清单名不在位时不删仅存的目录项；九阶段故障注入、降级还原、NSS 任务链夹具保持。结束 `Patcher verify` 回 match、`UniwillService` 运行、厂商色彩组件回到门禁开始的屏蔽态、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。人工观察项（屏显重拉、色彩物理生效）与 P5.12 合并观察并已确认。

## P5.14 狂暴改名与吐司着色

「基准模式」在产品面改名「狂暴模式」，内部标识符不动。吐司从单色单串改为句内分段着色：三档整串加粗上色，开关类与电源只染状态词。

- **改名面。** 用户可见文案改 `UiState`、`SettingsPage`、`ControlPage`、`MonitorPage`、`FanPage`、`ProfileConfigPage` 与 UI 自检的中文字面，`docs/ui.md`、`docs/core.md`、`docs/review-deferred.md` 同步。**不改**写项键名 `benchmarkMode`、快照字段、WCF 操作与回调名、错误串 `benchmark mode is on`、`config/console-defaults.json`、`tools/lib/contracts.txt`。门脚本不含中文字面断言，不受影响。`review-deferred.md` 里「以厂商默认表为基准」是基线义，保留原词。
- **分段着色。** 新增 `src/NUCFix.Osd/OsdText.cs`：`OsdSeg{Text,Color,Bold}` 与纯函数 `Segment(text)`/`Join(segments)`。颜色常量 `On=#0099BC`、`Off=#E74856`、`Eco=#00B294`、`Plain=#FFFFFF`。三档（高性能/均衡/省电）单段整串加粗，色分别为 On/Plain/Eco；开关类与电源切成「前缀白 + 状态词染色」两段，状态词不加粗；最长后缀优先，避免「已锁定」被拆成「已锁」+「定」。亮度三档与未知文案单段白色。文案仍由 `OsdCodes` 拥有，着色只在渲染层。
- **渲染。** `OsdOverlay.Present` 改填 `_label.Inlines`，逐段 `Run` 设 `Foreground` 与 `FontWeight`（加粗段 Bold，其余保持 SemiBold）。面板 180×38、字号 17、`TextTrimming` 与不抢焦点的扩展样式不变。
- **`Label` 读实际 Run。** `TextBlock.Text` 是依赖属性，程序化改 Inlines 后要到布局才同步，首次 `Present` 读回为空。`Label` 改为遍历 `_label.Inlines` 拼接 `Run.Text`，自检因此断言的是真正渲染的内容。
- **安全边界。** 本切片零硬件写，不改 Core、契约、补丁规格与安装器。

### 验收门

`build.cmd` 返回 0；Core、UI、OSD、Installer 自检全绿；OSD 自检新增分段用例（三档色与加粗、只染状态词、电源、亮度单段白、未知文案、空串→空数组、Join 往返、最长后缀、`Label` 与 Inlines 等价、Run 的颜色与字重）。p2、p3 全 PASS。人工确认最长文案不裁剪与配色观感。结束还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。

`build.cmd` 返回 0；Core 自检 353、UI 自检 291、OSD 自检 56、Installer 自检 50 全绿。p3 133 项全 PASS、p2 42 项全 PASS。改名只动用户可见文案与文档，门脚本无中文字面断言因此不受影响；`review-deferred.md` 的「以厂商默认表为基准」保留基线义。屏显 `Label` 改读实际 Run 后，首次 `Present` 的文本断言才成立——`TextBlock.Text` 依赖属性在程序化改 Inlines 后要到布局才同步。配色观感与裁剪待人工观察窗确认。

## P5.15 基准吐司与进程内记忆

基准走独立 EC 码 `OSD_ToggleBenchmarkMode`，不经 `OsdNotification`，所以基准吐司必须由 Core 合成。

- **合成帧。** `StateCache.SetOsd(type,status,origin)` 与厂商帧共用 `osdSeq` 单轴，`OsdFrame()` 增加 `origin`。`SetBenchmark` 只在值变化时合成：开启推 `BenchmarkMode/1`，关闭优先用记住的档位推 `PerformanceMode/<index>`（复用三档吐司与配色），记忆未知才推 `BenchmarkMode/0`。`Engine.ApplyWriteOutcome` 在 `benchmarkMode` 确认后也 note 一次，覆盖厂商不发回调的情形；变化检测保证不重复弹。
- **抑制双弹。** 厂商性能键触发的自动退基准先置 `SuppressNextBenchmarkOffToast`，因为厂商自己的性能吐司已经报告了落点档位。
- **两个记忆。** `benchmarkPrevProfile` 在基准开启时抓当前档位；`whisperPreProfile` 在 Whisper 开启时抓当前档位、关闭时消费清空，首次读到 `Unknown`→非 Off 也抓（Core 启动时 Whisper 已开的情形）。两者只存进程内并进快照，不进写项、状态文件与回放。
- **渲染。** `OsdCodes` 增加 `BenchmarkMode` 两态；`OsdText` 把「狂暴模式」切成「狂暴」`#E74856` 加粗 + 「模式」白色。

### 验收门

`build.cmd` 返回 0；Core、UI、OSD、Installer 自检全绿，Core 覆盖合成帧与 origin、记忆抓取与消费、重复值不重弹、关闭回放档位、抑制生效、未知降级；OSD 覆盖基准两态与分段。p2、p3 全 PASS。人工按厂商基准键与性能键确认不双弹。结束还原基线。

`build.cmd` 返回 0；Core 自检 368、UI 自检 306、OSD 自检 76、Installer 自检 50 全绿。p3 133 项、p2 42 项全 PASS。合成帧与厂商帧共用序号轴，`--set-once` 的 26 项里 `benchmarkToggle` 紧跟 `benchmarkMode=false`，净变化为零。基准吐司的物理观感与不双弹待人工观察窗确认。

## P5.16 屏显常驻与全局热键

Core 是 Session 0 服务收不到用户键盘，屏显进程是唯一常驻用户会话的自有进程，因此热键由它承载，自启条件改为「屏显开 或 热键开」。

- **双向管道。** `OsdPipeServer` 改 `PipeDirection.InOut`，每会话另起读线程收 `{"event":"intent","item":...}`，交给 `Engine.Set` 走既有单写者队列与守卫；`OsdClient` 同步改 `InOut` 并加 `SendIntent`。1500 ms 写看门狗保留，静默会话仍由它收口。
- **两个命令写项。** `profileNext` 与 `benchmarkToggle` 入参只接受触发值，目标在 apply 时按 live 状态算，回读比对算出的目标。`profileNext` 完全对齐厂商键：基准开先退基准，Whisper 开则解除覆盖并回到保留档位、不前进，否则轮切。两项是瞬时项，不进期望状态/回放/默认值文件。白名单 27→29。
- **热键承载。** 新增 `src/NUCFix.Osd/Hotkeys.cs`：message-only `HwndSource` 承载 `RegisterHotKey`，`WM_HOTKEY` 映射到意图；绑定解析是纯函数。`HotkeyPrefs` 读 `HKCU\Software\NUCFix`，`HotkeyEnabled` 缺失=1，绑定缺失或非法回退默认。每秒轮询，变化即重注册。
- **生命周期。** `DecideFrame` 加 `hotkeyEnabled`，只有屏显与热键都关才 Stop。`Exhausted` 仍退出，由 UI 既有的 10 秒冷却监督重拉。`MainWindow.OsdSyncAction` 加 `hotkeyEnabled`，want＝`keyOsd || hotkey`。
- **门。** p3 把 `HotkeyEnabled` 钉为 0 并在 finally 还原，否则热键默认开会让「关屏显即无进程」的断言失效；`--set-once` 增加两个命令项，`benchmarkToggle` 紧跟 `benchmarkMode=false` 使净变化为零。

### 验收门

`build.cmd` 返回 0；四个自检全绿，OSD 覆盖生命周期真值表与绑定解析，Core 覆盖命令项规范化与意图解析，UI 覆盖对账的热键分支。p2、p3、p4 全 PASS。人工在场确认轮切三档、Whisper 第一按只回档、狂暴开关吐司、全屏不夺焦点、关屏显后热键仍生效、两者都关后进程退出。结束 Run 值/进程/注册表逐值回门禁开始值。

`build.cmd` 返回 0；Core 自检 368、UI 自检 306、OSD 自检 76、Installer 自检 50 全绿。p3 133 项、p4 103 项、p2 42 项全 PASS，`--set-once` 26 项逐项确认。命令项虽在 `KnownItems` 里，但不在 `ReplayItems.TryKeyFor` 的回放白名单内，自检断言其不进状态文件。屏显管道改双向后暴露一个真缺陷：读线程阻塞在 `Read` 时同步 `Write` 会排在其后，`AsyncWaitHandle` 与完成回调在该流上均不可靠（字节已到而通知超时），最终改为重叠写只确认发起，交付由 Core 端读取断言，OSD 自检覆盖发起、到达与载荷形状。p3 把 `HotkeyEnabled` 钉为 0 并在收尾单独断言还原，避免热键默认开让「关屏显即无进程」的断言失效、也避免钉住值残留。热键手感与不夺焦点待人工观察窗确认。

## P5.17 设置页热键录入与冲突检测

- **录入控件。** 新增 `src/NUCFix.Ui/HotkeyBox.cs`：只读 TextBox 拦 `PreviewKeyDown`，Esc 保留原值、Backspace 清空、纯修饰键忽略。控件实例存在 RowView 上复用，避免每次渲染重建导致录入中途丢焦点。
- **冲突检测。** 新增 `src/NUCFix.Ui/HotkeySpec.cs`，与 OSD 侧解析同口径（UI 不编译 OSD 源码，沿用 ControlSpec 镜像 Core 规则的既有做法）。顺序为内部互撞 → 系统保留组合 → 试注册探测外部占用；失败且等于本机当前绑定时判为 self 而非 external。
- **接入。** 快捷开关页 4 行→7 行，三个新项都是 UI 本地偏好，随应用落注册表、不进 Core 写队列；无 Core 更改时也能直接应用。`ControlSpec.CanonicalValue` 认两个命令项，`--set-once` 才能驱动它们。

### 验收门

`build.cmd` 返回 0；UI 自检覆盖解析往返与归一、非法拒绝、内部互撞、保留组合、self/external/invalid 分类。p2、p3 全 PASS，快捷开关页断言 7 行。人工确认录入冲突提示与改绑后热键真的换。

`build.cmd` 返回 0；UI 自检 306 项全绿，快捷开关页 7 行在设备不支持与断连两个用例里同步断言，本地偏好不依赖设备特性、断连时与全屏偏好一样锁灰。p3 133 项、p2 42 项全 PASS。`ControlSpec.CanonicalValue` 必须认两个命令项，否则 `--set-once` 会在启动前整批拒绝——这是本轮门实测暴露并修掉的缺口。录入冲突提示与改绑生效待人工观察窗确认。

## P5.18 扫描核查与最小修复

外部扫描报告提六条主要项，逐条对代码与权威口径核查后三条成立并修、一条只修可见性部分、两条为误报。误报不改代码，只把不变量写进文档，避免下一轮重复误报。

- **回滚顺序。** 回滚与卸载同序：停服务 → 还原厂商二进制 → 恢复 NSS 启动链 → 起服务。厂商二进制必须先于 NSS 还原：NSS 恢复失败（任务键被外部改动，或「动作已落注册表、状态未存」的中断残留）时若二进制还停在补丁版，留存的状态文件加上非原厂哈希会让预检永久拒装。提出来的起服务保留 `Reached(failedStage, "vendor-stopped")` 阶段门，早期阶段不做设备检查。这是缓解不是根治，`NssStartupTask.Restore` 对中断残留的自愈见 `docs/review-deferred.md`。
- **热键重试。** `_registered` 表示「已应用过这份文本」，不表示「两个键都持有」；纯谓词 `TickAction` 判 apply/retry/空，`Hotkeys.RetryFailed` 只重注册失败项。重注册会先 Unregister，所以重试不能碰已持有的键，否则每秒给它开一个丢按键窗口。日志按不含时间戳的组成行去重，每秒重试才不会撑爆 `hotkeys.log`。
- **降级还原。** `restore --degraded --stop-service` 在停服务前预校验可用 `.bak`，判据与还原循环严格一致（`.bak` 存在且哈希相符；live 已原厂但 `.bak` 缺失/异内容仍计 skip，不算可用）。命令自己停的服务在两条失败出口前拉起。安装器编排不传这两个开关，行为不变。
- **断连反馈。** 热键是系统级消费，意图发不到 Core 时渲染器自己弹「控制服务已断开」；`OsdText` 已把「已断开」列为红色尾部状态词，着色零改动。纯谓词 `RenderFlag` 按已确定的 `enabled` 门控，屏显关时不弹，守住「关屏显只关渲染」。
- **两条误报。** 全屏抑制取 (0,0) 所在屏不是缺陷：Win32 主显示器恒包含原点、显示器不重叠，与按主屏工作区定位吐司永远同一块屏。`restore --prune` 删异内容 `.bak` 不构成「回不了原厂」：降级还原只消费哈希等于清单值的 `.bak`，异内容一律 skip，且 prune 只在 T0 已校验通过并已按 T0 还原之后执行；prune 豁免、降级消费、`verify` 认定共用同一清单哈希，放宽 prune 而不动 `verify` 会破掉「prune 后 verify 回 match」契约。

### 验收门

`build.cmd` 返回 0；四个自检全绿，OSD 覆盖 `TickAction` 四态、`RenderFlag` 的已知/未知/null 分支与断连文案的分段着色。p4 新增「中断残留回滚」用例：真实安装后把状态的 `NssTaskFound`/`NssTaskCreated`/`NssTaskStatePresent` 置 false、`MaxStage` 置 `startup`，NSS 恢复必然失败，断言退出 1 但厂商二进制已回原厂哈希、受管 `.bak` 已清、`UniwillService` 在跑、`LastError` 记的是 NSS 失败。该用例在改代码前先跑一次确认它失败，否则证明不了修复。p2、p3、p4 全 PASS。人工在场确认断连按键出吐司、屏显关时不出、热键被占后放开能在 1 秒内恢复。

`build.cmd` 返回 0；Core 自检 368、UI 自检 306、OSD 自检 85、Installer 自检 50 全绿。p4 110 项、p3 133 项、p2 42 项全 PASS，收尾 `verify` 对仓库基线回 match。中断残留用例先在未改回滚顺序的产物上跑出 FAIL(2)（二进制停在补丁版、受管 `.bak` 残留），改后同一用例全 PASS——判别力来自这两条哈希/残留断言，其余 108 项在改前也全绿。降级还原另有真机探针：无 `.bak` 时 `restore --degraded --stop-service` 在停服务之前拒绝（退出 2），厂商服务全程 Running、二进制未变。观察窗人工确认：断连按键弹「控制服务已断开」，文案与配色正确、按一次弹一次；吐司不抢焦点、打字不中断、任务栏不闪；探针占住组合键时渲染进程只重试失败项（`ok=False` 只记一行，8 秒约 8 次轮询不刷日志），放开后 1 秒内恢复并正常轮切三档与开关狂暴。观察窗另暴露两条本轮不修的既有问题（新起渲染进程首帧前静默、强杀渲染进程后屏显管道会话卡占用），见 `docs/review-deferred.md`。

## P5.19 小键盘：厂商写项无硬件效果，改由 UI 控制系统 NumLock

取证原本记为「写入对硬件生效、只是确认源要退一档」，本轮人工观察窗推翻了它：经 UI 三次开关数字键盘，Core 日志每次 `confirmed=True`、`observed` 等于请求值、耗时约 110 ms，但 87 键改键区始终是字母；打开原厂 NSS 用它自己的数字键盘开关同样无效。所以 `EnableKey(NumPad)` 在本机只被接受并回调确认，不改硬件键态，厂商写项不具备接管前提。真正决定改键区的是系统 NumLock toggle：物理 Fn+NumLock 与模拟一次 `VK_NUMLOCK` 按键都能翻转它并让改键区出数字（人工确认）。

- **为什么必须由 UI 承担。** Core 是 LocalSystem 服务、跑在 session 0，读不到也改不了用户会话的键态；UI 与屏显进程都在用户会话里。因此数字键盘与全屏吐司偏好、热键绑定同类，是 UI 本地效果：不进 Core 白名单、不进厂商能力目录、不进期望状态与启动回放。系统 toggle 本身就是持久态，不需要回放，也不另写注册表偏好去与用户的物理按键互相覆盖。
- **实现。** 新增 `src/NUCFix.Ui/SystemNumLock.cs`：`IsOn()` 读 toggle，`Set(on)` 在当前态与目标态不同时模拟一次 `VK_NUMLOCK` 按键——toggle 键没有「设为某值」的 API；纯函数 `NeedsPress` 供自检。快捷开关页仍 8 行，「数字键盘」排在屏显提示之后、四个注册表偏好之前，`TryCurrent` 直接读系统态，应用走本地偏好路径（无 Core 更改时直接应用）。
- **屏显。** `OsdCodes` 加 `case "NumPad"` 显式不信任 vendor status（实测物理按键恒报 0），文案由纯函数 `DescribeNumPad` 给出「数字键盘 开/关」，取系统 `GetKeyState(VK_NUMLOCK)`，厂商事件仅作触发——与 CapsLock 同一范式。尾部「开/关」已在着色词表里，`OsdText` 零改动。厂商对 WCF 写不上报，所以从 UI 开关该行不弹吐司。
- **探针与读取坑。** `NumPadProbe` 的还原判据原本用不跟随写入的 getter，因此恒 FAIL；改走 `KeyStateNotification` 回调，getter 只作并列报告。新增 `staging/NumLockProbe.exe` 验证模拟按键能否翻转 toggle 并留人工观察窗，`finally` 还原原态。键态读取有三个坑：`GetKeyState` 的 toggle 位是「调用线程最后处理输入消息时」的状态，不泵消息的进程会读到旧值；`GetAsyncKeyState` 的最低位是「自上次查询以来是否按过」，不是 toggle；同步用的 `PeekMessage` 若取 `PM_NOREMOVE` 就**只能调用一次**，套 `while` 会因消息不被移除、恒返回 true 而死循环。UI 与屏显读前各做一次非消费式 peek（不抢 WPF 输入），探针与门脚本用 `PM_REMOVE` 排空。写入后也不能用 `Thread.Sleep` 等生效——阻塞 UI 线程恰好让它处理不了注入的按键，读到的仍是旧值，本轮门就是这样暴露出「系统 toggle 已翻、UI 自报仍旧值」的。
- **厂商路径记为延后。** 白名单仍 29 项、目录仍 23/17、回放仍 28 项；`CapabilityCatalog` 与 `docs/review-deferred.md` 写明该项不进目录的原因是厂商写入无硬件效果，而不是「尚未做」。

### 验收门

`build.cmd` 返回 0；四个自检全绿。Core 与安装器计数回到白名单 29、目录 23/17、回放 28，并断言目录不含 `keyNumPad`。UI 覆盖 8 行与逐行标签/状态、三个 Core 项的暂存顺序与 Windows 键反转、数字键盘作为本地偏好暂存不进 Core 队列、`NeedsPress` 纯函数、未知/不支持态下本地行仍可用而断连时全部锁灰、文案与规范化。OSD 覆盖 `NumPad` 不信任 vendor status、`DescribeNumPad` 文案、分段着色与回环。p3 新增数字键盘行的 UIA 往返：点到相反值→应用→**由脚本侧独立 `GetKeyState` 读取**断言系统 toggle 真的翻转且 dump 跟随→再点回原值并断言还原；判据不取 UI 自报，否则只是自己与自己一致。p2、p3、p4 全 PASS，收尾 `verify` 回基线、厂商服务在运行。人工在场确认：写开后改键区出数字、写关后回到字母；按物理 Fn+NumLock 弹「数字键盘 开/关」且方向正确；从 UI 写不弹吐司；吐司不抢焦点。

实测：`build.cmd` 返回 0，四个自检全绿（Core 368 / UI 308 / OSD 87 / 安装器 50）。p2 PASS 42 项、p3 PASS 136 项、p4 PASS 110 项。数字键盘往返由脚本侧独立 `GetKeyState` 判定，读到 `False -> true` 的真翻转、dump 跟随，再点回原值并断言还原回 `False`；人工在 p3 打开该行的窗口里按 87 键改键区确认真的出数字，吐司方向与不抢焦点在观察窗确认。收尾 `verify` 回基线 match、`UniwillService` Running、无新增厂商崩溃事件与涉及 NUCFix 的 .NET Runtime 事件。

## 补丁规格

补丁以声明式规格描述，不写死在代码里：

- 目标程序集版本与原始文件 SHA-256
- 目标方法标识与预期原始 IL 哈希
- 注入点与注入内容
- 应用后的期望 IL 哈希

`patch` 执行前校验版本与原始哈希，不匹配即拒绝；执行后校验产物哈希并可在离线环境复核。补丁必须幂等，重复执行结果一致。厂商更新导致版本变化时，安装器直接退出，不做兼容性猜测。

落位方式：目标文件与驱动存储中的副本是同一份数据（硬链接），因此不原地写。先写暂存文件，校验后替换目录项，驱动存储副本保持原厂字节，充当权威还原源。

覆盖面：崩溃模式覆盖整个 WCF 回调转发层（19 个 IntelSDK 事件 + 9 个控制台转发点），不是单点缺陷。补丁作用于所有回调调用点，只修监控一处等于把崩溃点挪到下一个事件。

IL 注入的四条硬约束（全部来自实测，违反任意一条 JIT 直接拒绝）：

1. try 入口求值栈必须为空。转发方法里回调接收者通常已经在栈上（`dup` 判空后残留），所以先把接收者与参数存入局部变量，再在 try 内重新压栈。
2. `leave` 必须落在 try 区间内部。把 `leave` 写在保护区外等于从保护区直接掉出，IL 非法。
3. 指向该调用的分支必须重定向。部分方法里 `brtrue` 直接跳到 `callvirt`，若插入代码挡在中间，分支会落进 try 内部。
4. 多个 catch 的处理区间必须首尾相接，不能重叠。

catch 类型限定为 `WebSocketException`、`CommunicationException`、`TimeoutException`、`ObjectDisposedException`，不吞其它异常。补丁后每个方法都要过 JIT 编译检查，确认 96 个方法全部可编译。

## 备份与还原

备份分三层，`.bak` 不是主备份。

| 层 | 内容 | 用途 |
|---|---|---|
| T0 完整快照 | 文件目录、SHA-256、服务配置、注册表导出、启动任务导出、`pnputil /export-driver` 导出的原始驱动包、`manifest.json`、NSS 包身份块 | 权威还原来源 |
| T1 `.bak` | 被修改文件的同目录同名副本，例如 `System32\UniwillService\UniwillService.exe.bak`，字节等于补丁规格的 `OriginalSha256` | 单文件点对点还原；`verify` 与 `restore --prune` 按「基名 + 原厂哈希」识别并豁免 |
| T2 驱动存储 | Windows 驱动存储中的原包 | 驱动重装路径 |

还原顺序：优先 T0 完整快照；T0 缺失或校验失败时，用 `restore --degraded` 只做 T1 单文件还原，并明确报告"服务配置与设备状态未完整恢复"。

T1 的创建与消费：

- 落位（`patch`、`place`、`rewrite --original-sha256`、安装器）只在目标当前字节等于 `OriginalSha256` 时创建 `.bak`：先复制到暂存名并核对哈希，再原子改名为 `<目标>.bak`，最后替换目录项。已存在的受管 `.bak` 原样复用；已存在但哈希不符的 `.bak` 拒绝覆盖并报告。
- 备份用复制而不是 `File.Replace` 的第三参数：后者保留原文件的受保护 DACL（属主 `TrustedInstaller`，不含 Administrators），管理员在卸载时无法删除该文件。
- `restore --degraded` 只消费受管 `.bak`：哈希等于基线哈希才换目录项落位，`.bak` 随之消失；无可用 `.bak` 或哈希不符则逐项报告。注册表、服务配置与启动链不在覆盖范围内，退出码 `4` 表示降级成功。
- 正常 `restore` 在复制复核阶段只对不匹配的文件再尝试一次受管 `.bak`，仍不匹配才以 `1` 退出；默认的「校验失败即整体拒绝」防线不变。
- 卸载与回滚成功后删除受管 `.bak`；降级成功时保留安装状态与备份目录，状态记为 `Degraded`，供事后检查。

`restore` 的可靠性约束：

- 动手前逐个校验备份文件的 SHA-256，任何一个损坏就整体拒绝，不做部分还原。
- 只有确实要覆盖服务目录或服务注册表项时才要求服务停止，避免无谓中断。
- 落位走「替换目录项」（`File.Replace`），否则写入会顺着硬链接改掉驱动存储里的副本。
- 还原后重新哈希复核，不匹配即非零退出。
- 多出的文件默认只报告不删除，`--prune` 才删除；受管 `.bak` 与 `1UniwillConsole.bak` 都不在删除范围；`--dry-run` 完全只读。
- 注册表只导入服务项与 `HKLM\SOFTWARE\Uniwill`。Run 与 StartupApproved 整键导入会被系统拒绝，也可能把刻意关闭的自启项一并恢复，因此交由安装器逐值管理。

T0 必须包含带阶段记录的还原清单，安装器的每一步写入阶段标记，进程中断后可续跑或回滚。

## 事务流程

安装：

1. 预检：Windows 版本、设备硬件 ID、驱动包版本、服务路径、Secure Boot 状态、待处理更新、旧控制台是否在运行。
2. 完整快照，生成 `manifest.json`。
3. 停止：旧 UI → 新 UI/Core → SCM 停止 `UniwillService` → 轮询 PID 消失 → 检查 ACPI 设备状态。
4. 修补文件先进暂存目录，完成 IL 与依赖校验后再落位；新 Core 用标准 SCM 注册；禁用原 NSS 自启通过启动任务实现。注册服务时 `ImagePath` 必须带引号：安装路径含空格，SCM 会在第一个空格处截断并报 193；PowerShell 把带引号参数直接传给 `sc.exe` 会吃掉引号，用 `New-Service -BinaryPathName`。
5. 顺序拉起：修补后的 UniwillService → 确认 PID 稳定 → NUCFix.Core → 确认连接建立 → 新 UI。
6. 验证：PID 稳定、监控可读、至少一项安全控制可用、事件日志无新崩溃、无重复客户端连接。

卸载：

1. 停新 UI 与 Core。
2. 注销新服务、启动项、快捷方式。
3. 停修补后的 UniwillService。
4. 校验 T0：文件数量、路径、大小、SHA-256、服务配置、INF/CAT 与目标设备一致性。
5. T0 有效则整体还原；T0 缺失或校验失败时调用 `restore --degraded`，用受管 `.bak` 还原厂商二进制并输出 `restored: DEGRADED — 服务配置与设备状态未完整恢复（仅还原 N 个二进制；注册表/服务配置/启动链未恢复）`；安装状态记 `Degraded` 与 `uninstalled-degraded`，保留状态与备份目录供检查。
6. 恢复原 NSS 启动链（守卫 Run/Approved 与原生任务 State）。
7. 启动原服务并检查事件日志。
8. 写最终状态日志，清理临时文件。

## 设计约束

- **单写者。** 所有硬件写经 Core 的一个队列，命令合并与节流；状态回读走事件推送并批量刷新。UI 只发意图。
- **UI 不碰设备。** 滑块拖动期间只更新本地预览，松手后提交；UI 退出不触发状态丢失。
- **结束进程用白名单。** 只操作 `UniwillService`、旧 UI、新 UI/Core，按 PID 轮询确认退出，不使用通配 `taskkill`。
- **不改 WindowsApps 包内文件。** 原 NSS 自启通过启动任务与配置层禁用。
- **版本守卫。** 安装器与补丁工具都校验锁定的版本与哈希。
- **冲突检测。** 检测到旧控制台在运行即阻止安装与启动。
- **降级路径。** 若 P0 判定原地替换不可行（驱动包完整性或校验问题），改为保留原文件、只做 Core 守护：检测服务进程退出后延迟拉起。影响从"服务死掉"降为"短暂中断"。

## P0 必须确认的事实

- `UniwillService.exe` 是否为托管程序、有无强名称、ServiceBinary 实际路径，`PnpLockDown` 是否覆盖该路径。
- WCF 端点地址、绑定、回调接口定义——从原 NSS 客户端反编译获得，不靠推测。
- 崩溃是否只来自客户端断开一处，是否存在第二条异常逃逸路径。
- NSS 包身份（Appx/MSIX）、自启的真实机制、是否有独立常驻后台进程。
- 修补后哪些操作会触发签名或目录校验：驱动重装、SFC、Windows Update。
- 硬件写命令的安全边界：哪些调用绝不能发出。
- Secure Boot 与驱动签名状态是否影响任何一步。

## 禁止操作清单

- 不终止 Intel NUC Performance Driver、Watchdog Timer Driver 及任何未在清单内的 Intel 服务。
- 不覆盖或删除驱动存储中的原包。
- 不对未匹配补丁规格版本的二进制执行修补。
- 不再分发修改后的二进制或复制的厂商组件；产物仅用于本机。

## 当前状态

- P0 完成：`docs/recon.md` 记录服务、驱动包、硬链接、WCF 契约、端点、崩溃点与自启链；复现由 `tools/repro/CrashProbe.exe` 闭环，原版输出 `escaped`。
- P1 快照与补丁完成：`NUCFix.Patcher` 提供 `snapshot` / `verify` / `patch` / `rewrite`，基线落在 `baseline/`（14MB，含文件副本、注册表导出、两个驱动包导出）。
- 补丁产物：29 个转发点全部注入，96 个 WCF 方法 JIT 通过，探针输出 `contained`；规格锁版本 1.0.3.11 与原始 SHA-256，重复执行幂等。
- `restore` 完成：基线完整性校验 → 提权检查 → 按需停服务 → 替换目录项还原文件 → 导入服务注册表项 → 复核哈希 → 按需起服务；拒绝路径与退出码已验证。
- 真机端到端通过（`tools/e2e/e2e.ps1`）：基线复核 → 停服务 → 装补丁 → 起服务 → 读取探针 → 8 轮订阅压测 → 漂移检测 → 还原 → 复核归零，全程服务 PID 不变、无新增崩溃事件。
- 已知副作用：替换后 `System32` 中的服务二进制不再与驱动存储副本共享数据块（链接数变为 1），内容哈希一致；驱动存储原包未被触碰。
- P2 完成：`src/NUCFix.Contracts` 克隆 WCF 契约，`ContractDump` 对拍与厂商类型序列化一致，`ContractProbe` 在真实服务上收到 10 类指标。
- `src/NUCFix.Core` 提供单连接、单写者队列、状态缓存、命名管道（`NUCFix.Core.v1`，单客户端准入）、退避重连与服务拉起；`--console` 与 SCM 服务两种形态均验证。
- P2 验收通过（`tools/p2/p2.ps1`，提权）：装补丁 → 无 UI 时通知持续 → 第二客户端被拒 → 强杀 `UniwillService` 后 21 秒内重连并恢复订阅（`reconnectCount=1`）→ 不可达端点只报错不退出 → 服务模式注册/启动/查询/删除 → 还原原文件、基线复核一致、无新增崩溃事件。
- 未修补的原版在相同条件下被强杀客户端会崩溃，已写入 `docs/recon.md`；修补后同一操作无事件。
- 未做：控制类命令（P3 起）、NSS 自启接管、正式安装器（P4）。
- P2.1 完成：单实例互斥（按管道名派生，冲突退出 4）与管道占用探测（退出 5）；管道改为会话模型，`watch` 走独立写线程、支持 `cancel`、订阅期间同连接仍可请求，有界流到期只发 `stopped` 不关连接；队列合并改为后来者胜且能清理未执行项；`refresh` 未连接时直接返回缓存、已连接时真正重读，部分失败写入 `lastError`；断连时 `connectedSinceUtc` 为空；停机顺序为断管道 → 停 worker → 发 `StopMonitoring` → 关队列，并支持二次 Ctrl+C；`--address` 仅接受回环；日志 4 MB 轮转；`build.cmd` 不再吞 Patcher 编译错误。
- P2.1 验收通过（`tools/p2/p2.ps1`，提权）：自检 21 项 → 装补丁 → 无 UI 时通知持续 → 第二客户端被拒 → `refresh` 171 ms 返回 → `watch` 有界结束、同连接 `cancel` 后 `status` 正常、强杀 watch 客户端后 Core 存活 → 同管道第二 Core 退出 4 → 管道名被占退出 5 → 清停服务后 Core 自行拉起并重连 → 强杀服务后重连恢复订阅 → 不可达端点只报错 → 服务模式注册/启动/删除 → 还原原文件、基线复核一致、无新增 `UniwillService` 的 1026 事件。
- P2.2 完成：写路径有界（快照 200 ms 丢帧，应答等待 3 秒后断会话），`Close` 不取写锁，卡死的写线程不再拖住唯一名额；`WatchLoop` 整体兜底，写被取消时的 `OperationCanceledException` 不再逃逸杀进程；写仍在途时不释放 `StreamWriter`。管道占用探测只在「连上」时判占用，拒绝访问改为记警告后启动。worker `Join` 降到 5 秒、服务启动等待改 500 ms 轮询，`sc stop` 实测 1 秒内完成。`refresh` 未连接时不入队，应答带顶层 `stale`。日志按 UTF-8 字节计大小并跨进程串行。`build.cmd` 删除死变量。
- P2.2 验收通过（`tools/p2/p2.ps1`，提权，29 项全 PASS）：`--selftest` 27 项（含 Engine 层：同管道退出 4、无后端 `refresh` < 2 秒、`Stop` < 10 秒）→ 装补丁 → 卡死客户端（25 秒不读管道）后名额释放、Core 存活、日志走到 wedged 路径 → 清停服务后 Core 自行拉起（7916→23280）→ 强杀后重连（23280→22972，`reconnectCount=2`）→ 服务模式注册（`ImagePath` 带引号）/启动/1 秒内停止/删除 → 还原原文件、基线复核一致、无新增 `UniwillService` 的 1026 事件。
- P2.3 完成：`PipeServer.Start` 预建首个监听实例，实例占满时 `Engine.Start` 直接退出 5 且不写 `core started`，accept 重复错误按 10 秒节流；实例锁改为 `Global\NUCFix.Core.instance.<pipe>`，`--pipe log` 不再与日志互斥体相撞；请求应答等待 3 秒并记录在途毫秒，快照帧仍 200 ms 丢帧；`Stop` 自检阈值改为 10 秒；`build.cmd` 的 Contracts 与 Mono.Cecil 副本写入失败即非零。
- P2.3 验收通过（`tools/p2/p2.ps1`，提权，35 项全 PASS）：实例占满时 1 秒内退出 5、无 `core started`、无 accept 错误；`--pipe log` 可启动并回答 `status`；卡死客户端会话被服务端关闭、名额 5 秒内释放、Core 存活；复制目标被锁定时构建返回 1；其余 P2.2 项保持；还原后哈希回基线、`UniwillService` 运行、无新增 `UniwillService` 的 1026 事件。
- P2.4 完成：CoreCli 的 `watch`/`stall` 秒数改为 `TryParse`（非法或负数落默认 5/20），`docs/core.md` 的 `stall` 示例补上管道名；accept 成功时同时复位日志节流；应答丢弃在途为 0 时改记 `gate released just before timeout`；snapshot 增加 `everConnected`，首屏可区分首次连接与服务异常；`docs/core.md` 写明 busy 最坏 8–10 秒及客户端退避要求。
- P2.4 验收通过（`tools/p2/p2.ps1`，提权，40 项全 PASS）：自检 30 项（新增 3 条 `everConnected`）→ 非法秒数落默认、`stall 5` 生效 → 连接后 `everConnected=true`、不可达端点保持 false → 其余 P2.3 项保持 → 还原后哈希回基线、`UniwillService` 运行、无涉及 `NUCFix` 的 `.NET Runtime` 事件、无新增 `UniwillService` 的 1026 事件。
- P3.1 完成：`src/NUCFix.Ui` 纯代码 WPF 监控面板（二级页，无 XAML/MSBuild），窗口标题「NUC控制台」、副标题「监控面板」，不显示管道名；单连接订阅 Core 快照，`busy` 退避 10 秒、断线按 1/2/4/8/10 秒重连；首屏与故障原因使用用户可读文案；`--selftest` 覆盖状态分类与 JSON，`--dump-state` 供验收读取；工程不引用 Contracts/ServiceModel。
- P3.1 验收通过（`tools/p3/p3.ps1`，提权，24 项全 PASS）：UI 自检与引用表 → 装补丁 → Core 连真实服务 → UI 显示 10 类指标且快照递增 → 第二个 UI 进入 busy、强杀首个 UI 后 25 秒内接管、服务 PID 不变 → 探针 Core 显示设备服务不可达且 `everConnected=false` → 强杀 UI 后 Core 仍可 `status` → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.1 完成：UI 消费 `refresh` 的 `stale`，缓存应答不推进「上次更新」与快照计数，页脚提示本次未读取设备；`docs/core.md` 补 `fields`，Core 自检断言 `metrics.Fan.fields.fan0`，UI 自检覆盖正反形状、`firstMetricValue`、请求错误分类与 `Unknown` 归一；p3 实时快照要求首值非空，最终关闭改为 `CloseMainWindow` 并断言 3 秒退出/10 秒 `status`/服务 PID 不变；watch 写入失败后先读一行以保留 busy；`ok:false` 只更新页脚、不结束订阅；接管等待 30 秒，事件统计口径修正。
- P3.1.1 验收通过（`tools/p3/p3.ps1`，提权，25 项全 PASS）：UI 自检 28 项、Core 自检 32 项 → 装补丁 → UI 显示 10 类指标且 `firstMetricValue` 非空 → 第二个 UI 进入 busy → 强杀首个 UI 后 30 秒内接管、服务 PID 不变 → 探针 Core 显示设备服务不可达 → `CloseMainWindow` 98 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。另以不可达后端探针 Core 在 UI 中触发刷新：dump `stale=true`，页脚提示未读取设备，快照计数未推进。
- P3.1.2 完成：Core 快照增加 `lastReadUtc`，设备数据成功读取时更新；`Engine.Refresh` 用 `RefreshOutcome` 返回实际读取结果，合并请求不再误报 stale；队列异常保留内层类型；UI 页脚改为「上次读取 · 快照 N 条」，stale 提示与请求错误留在「最近问题」，主行显示中文文案、下方小字显示原始错误名；`dump` 增加 `lastReadUtc`、`refreshCount`、`lastRefreshStale`、`requestError`、`errorPrimary`、`errorDetail`；`StreamWriter` 释放改为 500 ms `TryEnter`；三种枚举显示中文名；新增 `--refresh-once`。
- P3.1.2 验收通过（`tools/p3/p3.ps1`，提权，28 项全 PASS）：Core 自检 39 项、UI 自检 43 项（含假管道 request-error）→ 真实服务 UI `read` 非空、`refresh=1`、`lastRefreshStale=false` → 探针 Core 刷新后 `lastReadUtc` 为空、stale 持续超过 watch 帧、明细为 `EndpointNotFoundException` → `CloseMainWindow` 87 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.3 完成：stale 文案按 `hasRead` 分叉；「最近问题」优先级改为请求错误 > 设备错误 > 刷新注记，watch 的 `lastReadUtc` 前进时清除 `_lastRefreshStale` 与 `_requestError`；dump 增加 `errorSource`、删除 `stale` 别名；基准模式/被动散热/灯效未读时显示 `—`；`docs/core.md` 的 `lastReadUtc` 口径改为收到设备数据（轮询或推送）；假管道覆盖 stale 成功应答后再请求错误。
- P3.1.3 验收通过（`tools/p3/p3.ps1`，提权，30 项全 PASS）：Core 自检 40、UI 自检 60 → 真实服务 `read` 非空、`refresh=1`、`lastRefreshStale=false`、`errorSource=none` → 探针 Core `errorSource=backend`、`lastRefreshStale=true`、`lastReadUtc` 为空，2 秒后锁存仍在且主行仍为 backend，`errorDetail=EndpointNotFoundException` → `CloseMainWindow` 92 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.4 完成：UI 以 `lastRefreshOutcome`（`none/fresh/stale/error`）记录最近一次刷新终态，watch 与 `lastReadUtc` 推进不再清除 stale 或请求错误；dump 使用 `lastRefreshOutcome` 表示终态，终态时刻由 P3.1.5 的 `lastRefreshUtc` 提供。Core 增加 `benchmarkModeKnown`、`passiveCoolingKnown`、`auroraEnabledKnown`，三格按字段有效性显示；`busy:` 映射为可重试文案。MainWindow 自检覆盖推进时间的 watch 后 stale/error 仍保留、fresh 才清除；真实后端门要求 `lastError` 为空且 `errorSource=none`。
- P3.1.4 验收通过（`tools/p3/p3.ps1`，提权，30 项全 PASS）：Core 自检 50、UI 自检 66（含 8 项 MainWindow 状态序列）→ 真实服务 `lastRefreshOutcome=fresh`、`refresh=1`、`lastReadUtc` 非空、`lastError` 为空、`errorSource=none` → 探针 Core `lastRefreshOutcome=stale`、`errorSource=backend`，2 秒后终态仍在，`errorDetail=EndpointNotFoundException` → `CloseMainWindow` 92 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.5 完成：UI 增加 `lastRefreshUtc`，请求错误与 stale 使用带时刻的历史措辞；按钮与 `--refresh-once` 统一走 `RequestRefresh()`，本地发送失败记录 `error/send-failed`、计数和时刻。dump 删除 `lastRefreshStale`，初始页脚统一为「上次读取 / 快照」。MainWindow 自检改走 `OnSnapshot` 的 Dispatcher 路径并覆盖未连接发送失败。真实门等待 `lastError` 为空且 `errorSource=none` 的健康样本，p3 在装补丁前执行 Core 自检；`passiveCoolingKnown` 的轮询口径与 known 缺键降级已写入文档。
- P3.1.5 验收通过（`tools/p3/p3.ps1`，提权，31 项全 PASS）：Core 自检 50、UI 自检 71（含 10 项 MainWindow 状态序列）→ 真实服务 `lastRefreshOutcome=fresh`、`lastRefreshUtc` 非空、`lastError` 为空、`errorSource=none` → 探针 Core `lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`errorSource=backend`，2 秒后终态与时刻仍在，dump 无 `lastRefreshStale`，`errorDetail=EndpointNotFoundException` → `CloseMainWindow` 99 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.6 完成：新增 `.gitattributes` 固定 `baseline` 与 `patches` 的 `-text` 字节表示，重新入库后干净克隆的两个 INF 恢复为 `f241efaf…`，克隆构建成功且 `restore --dry-run --stop-service` 返回 0。p3 的 Core 自检改为至少 50 项且失败只记录一次；`--refresh-once` 增加最多 3 次的有界重试，只在终态 stale/error 且快照健康时补发；busy 本地刷新记录 `busy: local` 并显示正确主行与页脚；无时刻兜底分支和旧参数名已移除，P3.1.2–P3.1.4 的现行门禁口径已同步。
- P3.1.6 验收通过（`tools/p3/p3.ps1`，提权，31 项全 PASS）：Core 自检 50、UI 自检 77（含重试上限、stale/error 补发、fresh 停止、busy 本地失败）→ 真实服务 `lastRefreshOutcome=fresh`、`lastRefreshUtc` 非空、`lastError` 为空、`errorSource=none` → 探针 Core `lastRefreshOutcome=stale`、`lastRefreshUtc` 非空、`errorSource=backend`，2 秒后终态与时刻仍在，`errorDetail=EndpointNotFoundException` → `CloseMainWindow` 81 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.1.7 完成：`RefreshOnceDue` 改为未达健康状态才补发，`fresh + lastError` 非空时也能重试，fresh 且错误清空后停止；最多 3 次、pending 与未连接不补发的边界不变。p3 在装补丁前新增 `restore --dry-run --stop-service` 哨兵，持续校验仓库 baseline 与 manifest 哈希；其余 P2/P3 统一记录在 `docs/review-deferred.md`，未修改 `.gitattributes` 或 baseline。
- P3.1.7 验收通过（`tools/p3/p3.ps1`，提权，32 项全 PASS）：Core 自检 50、UI 自检 79（新增 fresh partial 后补发断言）→ baseline dry-run PASS → 真实服务 `lastRefreshOutcome=fresh`、`lastRefreshUtc` 非空、`lastError` 为空、`errorSource=none` → 探针 Core `lastRefreshOutcome=stale`、`errorSource=backend`，2 秒后终态与时刻仍在，`errorDetail=EndpointNotFoundException` → `CloseMainWindow` 115 ms 退出、Core 仍可 `status`、服务 PID 不变 → 还原基线、`UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P3.2.1 完成：Core 增加五项白名单 `set`（`profile`、`benchmarkMode`、`passiveCooling`、`whisperMode`、`batteryMode`），`PerformanceControls` 固定目录、规范串与被动散热取反；worker 调用 one-way setter 后每 100 ms 回读、最多 2 秒，confirmed 才更新内存 `desired`；快照增加 `desired` 与 `lastWrite`，所有请求应答回显可选整数 id；`CoreCli` 增加 `set`；Core 自检 88 项。
- P3.2.1 验收通过（`tools/p3/p3.ps1`，提权，43 项全 PASS）：Core 自检 88 → 装补丁 → 真实后端逐项写入 `profile=Balanced`、`benchmarkMode=true`、`passiveCooling=true`、`whisperMode=Quieter`、`batteryMode=BestBattery`（87–848 ms）→ 应答 `confirmed/observed`、快照 live、`desired`、fresh `status` 与 `lastWrite` 全等 → 服务 PID 不变 → 按 profile → whisper → battery → benchmark → passive 恢复原值且 live/`desired` 全等 → UI 监控与既有断言保持 → 还原基线 → 最终服务重启后再恢复一次五项原值、临时 Core 优雅退出且服务 PID 不变 → `UniwillService` 运行、无新增 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件；独立只读回读为 `Performance/false/false/Off/AcMode`。
- P3.2.2 完成：页面宿主、六格占位、消息条/历史、恢复默认值骨架、监控二级页返回；UI 自检 115、p3 48 全 PASS。
- P3.2.3 完成：Core 能力目录 20 项/5 项已接管；性能与电池设置页（暂存应用，profile 后 3 秒稳定窗）；set 请求带 id、pending map、单飞行与 10 秒超时；默认值文件五项；UI 自检 145、Core 自检 92、p3 52 全 PASS；benchmark 真机回落按风险记录。
- P3.2.4 完成：目录 22 项/8 项已接管；基准模式改名并由 UI 锁灰 + Core 写入口双层拒绝其他性能写入；Whisper 拆为风量/目标帧率并固定先类型后帧率；新增三档性能档位高级设置页（每档一块，AC/DC 两列电源与风扇模式、不切换活动档位、dGPU 跟随 CPU、性能电源禁用噪声低风扇）；电池页改为 65%/自定义/100% 充电上限，厂商后端在模式写入内联动 EC，Core 只写 Mode，非自定义档位拒绝自定义值，自定义上限页面提供 70/80/90；默认值 v2 覆盖 10 项并跳过不适用项；快照增加 `profiles`；UI 自检 165、Core 自检 104、p3 58 全 PASS。
- P3.2.5 完成：`batteryMode` 只写模式并保留存档上限；Core 删除预设档额外写与二次校验；电池页显示「存档」值并保留自定义记忆；p3 恢复顺序为 Custom → 原存档上限 → 原模式；门禁 58 项全 PASS。
- P3.3 完成：新增版本化状态文件（`%ProgramData%\NUCFix\desired.json`，`--state` 可覆盖，原子替换、损坏/未知版本按空状态）与回放状态机；只保存三档 `profileConfig`、`profile`、`passiveCooling`、`whisperMode`、`whisperFps`，电池与基准不进入；连接稳定 30 秒且旧控制台退出后经单写者队列回放，先读 live、相等跳过，失败按 1/3 秒退避最多 3 次，断连续跑且已完成项不重复；快照增加 `restore`，监控页只展示；Core 自检 156、UI 自检 173、p3 73 全 PASS。
- P3.3 验收通过（`tools/p3/p3.ps1`，提权，73 项全 PASS）：所有 Core 带独立 `--state`；预置 `profile` 后 20 秒内无写、稳定 30 秒后应用且 attempts=1；两次服务断开重置计时，恢复前不写；回放中强杀服务后只继续剩余项、已完成项 attempts 不变且不循环；基准开启时每项 3 次后 `partial`；UI 开关不重复恢复；结束还原基线、`UniwillService` 运行、无 1026、无涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P4 完成：新增 `src/NUCFix.Installer` 事务化安装器；预检检查 Windows 构建、ACPI 设备、`UniwillService` 路径/扩展驱动 1.0.3.11/原始哈希、待重启与旧控制台；T0 快照、阶段状态文件、复制受管 `.bak` 后 `File.Replace` 落位补丁、安装载荷与开始菜单快捷方式、注册 `NUCFixCore`（LocalSystem/自动/带引号 ImagePath）、备份并删除 `NssStartupGuard` Run 值、检测原 NSS `NucSoftwareStudioStartupTask`（启用时写为 1，卸载恢复原 State）、启动修补服务与 Core、UI/管道/事件日志验证；失败按阶段自动回滚，T0 失效时降级到受管 `.bak`。卸载按 T0 还原并恢复两条 NSS 启动链。安装器自检 32 项，p4 门禁 73 项全 PASS。
- P4 验收通过（`tools/p4/p4.ps1`，提权，73 项全 PASS）：九个阶段逐一注入失败均回到门禁 T0，无服务/目录/状态/启动项残留；落位夹具验证受管 `.bak` 的创建、复用与拒绝覆盖外来备份；模拟无 `NssStartupGuard`、原生任务 `State=2` 的设备时安装写为 1、卸载恢复 2；完整安装后服务自动启动、Core 管道绑定厂商 PID、UI 可读、`NUCFixCore` 重启后自行重连、`UniwillService.exe.bak` 等于原厂哈希、安装状态记录备份路径与哈希、驱动存储未变、`restore --prune --dry-run` 保留受管 `.bak` 与 `1UniwillConsole.bak`；卸载后门禁 T0 verify match、原厂哈希、NSS Run/Approved 与原生任务状态恢复、无服务/文件/进程/`.bak` 残留；T0 注入损坏后完整 restore 仍退出 2，卸载走降级路径还原二进制、输出 DEGRADED、状态记 `Degraded` 与 `uninstalled-degraded`、`.bak` 被消费；全程无新增 `UniwillService` 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P4 备份闭环修复完成：补丁落位（Patcher `patch`/`place`、安装器 `PatchVendor`）在目标为原厂字节时创建同目录 `<名>.bak`，受管备份按「基名 + 原厂哈希」被 verify/`--prune` 识别并豁免；`restore --degraded` 只消费受管 `.bak` 做点对点还原并返回退出码 4，正常 restore 复核不匹配时只对这些文件再尝试一次 `.bak`；安装器卸载/回滚在 T0 缺失或损坏时自动走降级路径并记录 `Degraded`；快照 manifest 增加 NSS 包身份块（`Installed`/`PackageFullName`/`Version`/`Publisher`/`PackageRoot`/`EntryPoint`/`Healthy`/`BinaryBackedUp=false`/`BackupScope`），`detect` 与预检输出包状态，restore/卸载报告 NSS 边界声明。`tools/e2e/e2e.ps1` 断言 `.bak` 创建、驱动存储不变、verify/prune 豁免与还原后清理。
- P5.1 完成：白名单新增 `keyWinLock`、`keyFnLock`，键状态随 `refresh` 与 `KeyStateNotification` 写入快照（`keyWinLock`/`keyWinLockKnown`/`keyFnLock`/`keyFnLockKnown`）；同一 item 的两次 apply 间隔 1 秒，回读缺失返回 `KeyStateNotFoundException`；confirmed 键锁进入 `desired` 与状态文件，启动回放顺序在 `whisperFps` 之后追加两键。能力目录 22 项/10 项已接管，快捷键组转为可用；快捷开关设置页提供两行开关，默认值文件仍为性能与电池的 10 项。真机探针确认 WinKey 去抖约 800 ms、FnKey 无去抖、`keyNumPad` 在 KEY85 上写入不生效、`keyOSD` 无 getter，后两者未接管。Core 自检 172、UI 自检 180、p3 77 全 PASS。
- P5.1 验收通过（`tools/p3/p3.ps1`，提权，77 项全 PASS）：键状态 known 后写入两键到相反值并回读确认；confirmed 键锁出现在状态文件；立即写回 `keyWinLock` 的调用耗时 962 ms，证明同键间隔生效；UI `--set-once` 写入 9 项并回读，一级页 3 ready/3 pending、目录 22/10；启动回放 `state3` 追加两键，杀服务后继续剩余项并以 9/9 完成；结束还原两键原值、还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件；另以真实 UI 从一级格进入快捷开关页并截图确认。
- P5.2 完成：白名单新增 `displayMode`（Standard/Gaming/Video/Reading/Custom），写入按已保存模式的类型找到索引后调用 `SetDisplayMode`；回读走 one-way `GetCurrentDisplayMode` + `DisplayModeCallback(Current=true)`，最多 2 秒，回调同步更新缓存。快照增加 `displayMode`、`displayModeKnown` 与 `displayModes`（5 个保存模式的索引、类型、亮度、对比度、色温与 RGB）；confirmed 显示模式进入 `desired` 与状态文件，回放顺序在 `keyFnLock` 之后追加。目录新增 `displayMode` 已接管、`displaySettings` 保持未接管，目录 23 项/11 项，一级页 4 ready/2 pending；显示页只提供已保存模式选择，默认值文件仍为性能与电池的 10 项。Core 自检 188、UI 自检 187、p3 78 全 PASS。
- P5.2 验收通过（`tools/p3/p3.ps1`，提权，78 项全 PASS）：`displayModeKnown=true` 后写入 Standard，应答 confirmed、回调回读、快照 live 与状态文件一致，随后还原 Video；UI `--set-once` 写入 10 项并回读，一级页 2 pending/4 ready、目录 23/11；启动回放 `state3` 追加显示模式，杀服务后继续剩余项并以 10/10 完成；结束显示模式回到 Video、还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件；另以真实 UI 从一级格进入显示页并截图确认五个模式与当前值。
- P5.3 完成：白名单新增 `keyboardLedsEnabled`、`keyboardColor`、`keyboardBrightnessAc`、`keyboardBrightnessDc`；开关回读厂商注册表 `Power`，颜色按当前 profile 归一到 `Monocolor`/单色并保留两侧亮度，亮度按 AC/DC 侧写入并回读。厂商服务对暖色（`R>230`、`B<20`）把绿色乘 0.7 并写回 profile，Core 对可到达暖色归一、对超范围颜色投影并在发送前逆缩放，使回读一致且重复写入幂等。快照增加键盘灯开关/颜色/两侧亮度/效果与 `powerPluggedIn`/`powerKnown`（`GetSystemPowerStatus`）；confirmed 四项进入 `desired` 与状态文件，回放顺序在 `displayMode` 之后追加。存档开关不是 `true` 时颜色/亮度三项在回放中标为 `skipped`，不回放灯效——直接避免原版 NSS 的重启回开。UI 灯效页提供开关、7 色 + `#RRGGBB` 输入与预览、外接/电池两侧亮度滑块，关闭状态下仍可保存颜色/亮度并提示开启后生效；目录新增 `keyboardLed`，24 项/12 项已接管，一级页 5 ready/1 pending；默认值文件仍为 10 项。Core 自检 229、UI 自检 206、p3 88 全 PASS。
- P5.3 验收通过（`tools/p3/p3.ps1`，提权，88 项全 PASS）：Core 连接后四项灯效 known；关闭后应答 confirmed、注册表 `Power=0`；关闭状态下写颜色与两侧亮度后 `Power` 仍为 0；开启后颜色/亮度存活；状态文件记录四项；UI `--set-once` 写入 14 项并回读，一级页 5 ready/1 pending、目录 24/12；启动回放 `state3` 追加四项并以 14/14 完成；另预置关闭开关与不同颜色/亮度，回放只应用开关、其余 `skipped` 且 `Power=0`；结束恢复开关/颜色/亮度、还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件；另以真实 UI 从一级格进入灯效页并截图确认开关、颜色、两侧亮度与当前电源。
- P5.3 p4 验收通过（`tools/p4/p4.ps1`，提权，73 项全 PASS）：安装器与 `UiProbe` 的目录计数对齐 24/12，完整安装/卸载/故障注入/降级路径保持；结束后基线、服务与启动项回到起点，无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.4 完成：暖色写入不再逆缩放；`desired`/状态文件保存用户请求色，`lastWrite.observed` 与快照保留厂商实际色，回读同时接受请求值与 `Project(requested)`，live 已满足时跳过 setter；UI 只从 `desired`/`restore.items` 显示请求色，消息也不显示实际色。状态文件升级为版本 2，加载 v1 时丢弃暖色颜色并保留冷色和其它项。白名单增加 `keyboardIdleTimerAc`/`keyboardIdleTimerDc`（0–86400 秒，UI 六档：不超时/5 秒/30 秒/1 分钟/5 分钟/30 分钟），快照/回调/刷新/状态文件/回放同步，回放不受键盘开关门控。灯效页从 4 行变 6 行；目录与一级页计数保持 24/12、5 ready/1 pending。Core 自检 247、UI 自检 209、p3 90 全 PASS。
- P5.4 验收通过（`tools/p3/p3.ps1`，提权，90 项全 PASS）：关闭态写颜色/亮度/空闲后 `Power=0`；开启后 profile/亮度/空闲存活；`FFA500` 写入 live=`FF7300`、desired=`FFA500`，重复写不再变暗；空闲 AC/DC 与注册表 `Timer_AC/Timer_DC` 一致；UI set-once 16 项、灯效页 6 行且显示请求色；`state3` 16 项回放、关闭态回放只应用开关与空闲；结束时恢复原值、还原基线、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.4 p4 验收通过（`tools/p4/p4.ps1`，提权，73 项全 PASS）：安装器与 `UiProbe` 的目录计数保持 24/12，完整安装/卸载/故障注入/降级路径保持；结束后基线、服务与启动项回到起点，无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.5 完成：`patcher patch` 在哈希校验后比对 `CatchTypes` 与生成器集合逐项同序，不等退出 2 且不产生输出；合规规格与不带 `CatchTypes` 的规格产出的 IL 哈希相同（`fc9d7522…`）。`snapshot` 的 manifest 改为同目录 `.tmp` + `Flush(true)` + 改名，探针产物无 `.tmp` 残留、`verify` 回 match。回滚只在 `vendor-stopped` 及之后阶段比对基线，失败时若厂商服务未运行立即拉起。`TryConnect` 在 Refresh 之后补停机检查。安装器管道探测改为工作线程 + 有界 `Join`，`watch` 的 `seconds` 负值按 0 夹取。设置页断连时行与应用按钮禁用、暂存保留；显示模式只从 `displayModes` 取按钮，列表缺失时锁定。Core 自检 247、Installer 自检 44、UI 自检 212 全 PASS。
- P5.5 p2 验收通过（`tools/p2/p2.ps1`，提权，40 项全 PASS）：SCM 服务模式注册、启动、查询与删除，服务停止用时 0 秒；有界 `watch`、`cancel` 后同连接继续请求、强杀客户端后 Core 存活；结束还原原厂二进制、基线 match、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.5 p3 验收通过（`tools/p3/p3.ps1`，提权，90 项全 PASS）：Core 自检 247、UI 自检 212 均纳入门禁；写项、互斥守卫、键锁、显示模式、键盘灯、空闲定时器、启动回放与 UI set-once 全部保持；结束恢复原值、还原基线、`UniwillService` 运行、无新增事件。
- P5.5 p4 验收通过（`tools/p4/p4.ps1`，提权，RESULT PASS）：九阶段注入回滚、落位夹具、完整安装/卸载与 T0 损坏降级全部保持；`snapshot` 阶段回滚跳过基线校验后，门禁自身的门基线校验仍通过；结束基线、服务与启动项回到起点。
- P5.5 e2e 验收通过（`tools/e2e/e2e.ps1`，提权，RESULT PASS）：基线 verify → 打补丁 → 订阅压力 → drift → restore → 基线 verify match，`final: service=Running`。
- P5.6 完成：取证确认厂商 1.0.3.11 的 `GetFanCurve`/`SetFanTable` 解引用从未赋值的 AC/DC 曲线表（12 组新通道探针全 `FaultException Code=Receiver`，`FanCurveSetting`/`FanTable` 线形对拍一致），`RestoreFanCurve` 为纯读。目录 `fanPower` 转已接管（24/13），一级页六格全 ready；风扇模式经 `profileConfig` 写入，不新增写项。Core 首次 refresh 惰性取 12 表默认曲线并进程内缓存，快照新增 `fanCurveDefaults`/`fanCurveDefaultsKnown`，失败只置 known=false。新建风扇页：三档 AC/DC 风扇模式（CPU=1 锁噪声低）、实时转速（`CpuFanSpeed`/`GpuFanSpeed`）、曲线三选择器加 16 行只读表（Duty 为 EC 原始值、255 显示 `—`）；暂存只产 `profileConfig` 且保留 live CPU 段。Core 自检 257、UI 自检 228、Installer 自检 44 全 PASS。
- P5.6 p3 验收通过（`tools/p3/p3.ps1`，提权，97 项全 PASS）：非活动档位风扇模式写入回读一致且活动档位不变、恢复原表；默认曲线 12 表 × 16 点；转速在风扇写入与曲线读取前后连续（1207 → 1207）；风扇页三行等于门禁开始值、曲线 known、转速非空并截图；其余写项、互斥守卫、启动回放与 UI set-once 保持；结束恢复原值、还原基线、`UniwillService` 运行、无新增事件。
- P5.6 p4 验收通过（`tools/p4/p4.ps1`，提权，73 项全 PASS）：安装器与 `UiProbe` 的目录计数对齐 24/13，完整安装/卸载/故障注入/降级路径保持；结束后基线、服务与启动项回到起点，无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.6 p2 验收通过（`tools/p2/p2.ps1`，提权，40 项全 PASS）：SCM 服务模式注册、启动、查询与删除，有界 `watch`、`cancel` 后同连接继续请求、强杀客户端后 Core 存活；结束还原原厂二进制、基线 match、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.6 e2e 验收通过（`tools/e2e/e2e.ps1`，提权，RESULT PASS）：基线 verify → 打补丁 → 订阅压力 → drift → restore → 基线 verify match，`final: service=Running`。
- P5.7 完成：取证确认光条（厂商契约 lightbar，非 `ChassisLed`）四个主端点操作可达且是真实 EC 写入，`CurrentLightbarProfileNotification` 零调用点、`LightBarIdleTimerNotification` 可达（约 123 ms）；档位 0–100、服务不夹取、RGB 全 0 即熄灭、`SetCurrentProfile` 任一侧 null 会崩服务。目录 `lightbarSingleColor` 转已接管（24/14），白名单新增五项共二十二项，回放集 21 项、状态文件版本仍 2。灯效页扩为键盘灯 6 行 + 光条 7 行共 13 行：两侧开关行是派生控件（关写 `0|0|0`、开还原进程内记忆、无记忆回退白色），颜色行是 0–100 三通道滑条，另有全局呼吸与两侧空闲熄灭；光条不支持时只锁灰这 7 行。Core 自检 283、UI 自检 241、Installer 自检 44 全 PASS；`Inspector refs` 确认 UI 仍不引用 Contracts/ServiceModel。
- P5.7 p3 验收通过（`tools/p3/p3.ps1`，提权，105 项全 PASS）：光条 AC/DC 颜色、呼吸与两侧空闲经 CoreCli 写入回读逐值相等、未写侧不被改动、`Effect=Monocolor`；`0|0|0` 熄灭后 `lightbarLastColorAc` 保留并可重新点亮；五项进期望状态文件而记忆键不在其中；UI `--set-once` 21 项逐项确认；灯效页 13 行、目录 24/14，键盘分区与最大化滚动后的光条分区各截图一张；启动回放、断连重置、强杀续跑与关闭态键盘回放保持；结束恢复原值、还原基线、`UniwillService` 运行、无新增事件。
- P5.7 p4 验收通过（`tools/p4/p4.ps1`，提权，73 项全 PASS）：安装器与 `UiProbe` 的目录计数对齐 24/14，完整安装/卸载/故障注入/降级路径保持；结束后基线、服务与启动项回到起点，无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.7 p2 验收通过（`tools/p2/p2.ps1`，提权，40 项全 PASS）：SCM 服务模式注册、启动、查询与删除，有界 `watch`、`cancel` 后同连接继续请求、强杀客户端后 Core 存活；结束还原原厂二进制、基线 match、`UniwillService` 运行、无新增 1026 或涉及 `NUCFix` 的 `.NET Runtime` 事件。
- P5.7 e2e 验收通过（`tools/e2e/e2e.ps1`，提权，RESULT PASS）：基线 verify → 打补丁 → 订阅压力 → drift → restore → 基线 verify match，`final: service=Running`。收尾核对 `Patcher verify` match、`UniwillService` Running、无残留 NUCFix 进程、门窗口无新增 1026。
