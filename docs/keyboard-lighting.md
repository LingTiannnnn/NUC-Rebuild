# 键盘灯光

## 能力与设备

- 本机 `GetSupportedFeatures` 报告 `KeyboardLedIndividualKeyControl`（`OdmSdk`），没有 `KeyboardLedSingleColor`；`GetSupportedCapabilities` 为 `KEY85`（85 键型号）。
- 键盘灯光是 ITE USB HID 设备 `VID_048D / PID_6006`，本机有 `MI_00`、`MI_01` 两个接口，均可在 `UniwillService` 运行时以共享方式打开。
- 控制器按 126 个灯槽寻址：6 包 × 21 键。物理键盘 85 键，只使用其中一部分槽位。
- 槽号按 6 行 × 21 列行优先排列：列 = `slot % 21`，行 = `slot / 21`。列轴渐变在实物上呈左右横向滚动，行轴渐变呈上下纵向滚动，已目视确认。

## 产品现状

- 接管范围：整灯开关、单色、AC/DC 亮度、AC/DC 空闲熄灭；写入与回放口径见 `docs/core.md` 与 `docs/ui.md`。
- 空闲熄灭/唤醒由用户会话托盘驱动，全事件驱动、无轮询：活动只认内置键盘的 Raw Input（设备名子串 `MSFT0001`），鼠标/外接忽略；电源侧走 `SystemEvents.PowerModeChanged`；开关与阈值经状态管道 `watch` 推送；把空闲改为不超时或调大阈值会立即恢复亮度；UI 应用开关/颜色/效果/亮度后厂商重亮键盘，托盘据 watch 帧的灯光计数放弃熄灭所有权并重启计时，超时继续生效。开关或任一侧空闲档位发生变化、电源侧切换时同样重启计时——改设置或换电源的人在场，即使没敲内置键。键盘与光条共用这一套时钟，但各有独立阈值、所有权与失败处置。原厂色彩组件在位时（屏蔽判据未知或为启用）托盘不启动自研时钟，交还原厂 `UniwillConsole` 执行。检测模型与原厂偏离见 `docs/recon.md`。
- 颜色写入固定为 `Effect=Monocolor`、`ColorLength=1`、`Color[0]=目标色`、清空 `KeyColor`、`Speed=0`、`Direction=None`；效果模式、速度、方向、逐键颜色不接管。
- 键盘开关没有 WCF getter，回读 `HKLM\SOFTWARE\Uniwill\RGBKeyboard\Power`。
- 档案里的 `Brightness_AC/DC` 为 0 时，厂商应用后键盘会熄灭；做视觉验证要把亮度显式写成非 0（例如 100），并在结束时还原。

## 厂商动画机制

- 键盘效果动画在 `UniwillService` 进程内，是一个异步循环：遍历配置里的颜色块，每个色块发一条 9 字节 `0x14`「设区块颜色」feature report，随后 `Task.Delay(100)`。
- 循环随效果应用启动，NSS 退出后仍在服务内运行；每步 100ms 是硬编码，不随 `Speed` 改变。
- 循环的色块来自档案里的 `Color` 数组（注册表 `Color_0` 至 `Color_6` 是默认 7 色调色板）；`ColorLength=1` 时只有一个色块，循环在原地刷同一个颜色，看起来就是静态。
- `Speed` 与 `Direction` 不改变该循环的 100ms 节拍；方向只影响部分效果的空间走向。

各效果在本机的实际表现：

| 效果 | 表现 |
| --- | --- |
| `Monocolor` | 单色常亮 |
| `Breathing` | 单色明暗呼吸 |
| `Wave` | 配 7 色调色板时呈彩虹色流动；单色档案下不可见 |
| `Marquee` | 贪吃蛇式移动色块 |
| `Aurora` | 全黑，无可见效果 |
| `Ripple` | 未识别出明确效果 |
| `Rainbow` | 固定彩虹渐变，不流动 |
| `UserMode` | 使用档案里的 `KeyColor` 逐键显示，每次下发一帧 |

所以原厂"彩虹流动"是 `Wave` + 7 色调色板，由服务循环以 10 步/秒驱动色块跳变；它不是固件自发动画，也不是逐键推帧。

## HID 协议

直连 `MI_01` 接口，无需提权；`UniwillService` 在运行时可共享打开。所有报告首字节为 report ID 0。

- 选页（feature report，9 字节）：`[0, 0x16, 0, page, 0, 0, 0, 0, 0]`，`page` 取 0 至 5。
- 逐键帧（output report，65 字节）：`[0]=0`，`report[2+i]=B`、`report[23+i]=G`、`report[44+i]=R`，`i` 取 0 至 20。
- 槽号 = `i + (5 - page) * 21`；6 包覆盖 126 槽。
- 进入逐键显示前先发一条 user-mode 使能（feature report，9 字节）：`[0, 0x08, 2, 51, 0, light, 0, 0, 0]`，`light` 为亮度值，实测 100 可用。
- 一帧 = 6 组「选页 + 65 字节报告」。
- 选页命令同样用于厂商的色块循环：opcode `0x14`，9 字节 feature report，携带区块序号与 RGB；具体参数打包未逐一解码。

## 实测数据

直连 HID、按目标帧率节拍写整帧：

| 模式 | 帧率 | 每帧耗时 | 进程 CPU |
| --- | --- | --- | --- |
| 列轴彩虹（左右） | 60fps，1201 帧/20s，零掉帧 | 中位 6.33ms，p95 8.42ms，最大 8.86ms | 2.03% 单核 |
| 行轴彩虹（上下） | 60fps，1200 帧/20s，零掉帧 | 中位 6.32ms，p95 8.47ms，最大 12.40ms | 1.64% 单核 |
| 30fps 渐变 | 30fps，451 帧/15s | 中位 6.42ms，p95 8.50ms | 0.83% 单核 |

- 每帧 12 次 USB 传输、444 字节；60fps 约 720 次传输/秒、27 KB/s。
- 无间隔连续狂写会触发约 25ms 的周期性停顿；按帧率节拍写不会出现。
- WCF `ApplyKeyboardLedProfile` 是单向调用，返回约 0.3ms，但厂商服务按真实 HID 速度出队；高频提交会积压（实测回读屏障等待约 3 秒、还原调用超时）。经 WCF 连续推帧只适合约 2fps，不适合做流畅动画。
- 逐键动画不经过 EC；EC 只服务光条与风扇。

## 约束与风险

- `UniwillService` 在 AC/DC 切换、Fn 亮度、空闲熄灭等事件后会重新应用自己的档案；逐键动画需要在这些事件后重新接管或暂停。
- 应用带 `Brightness_AC/DC` 的档案会覆盖 Fn 亮度状态；亮度 0 会让键盘熄灭。
- 电池侧空闲熄灭档位可能在任何时刻让键盘变暗或熄灭；AC 侧当前空闲档为 0（不超时）。
- 60fps 每秒 60 次定时唤醒，会影响 CPU 深睡眠；插电与电池可采用不同帧率策略，或在空闲/关灯时停帧。
- 逐键槽号与物理按键标签的对应只确认到行列；单个槽位到具体键帽的映射未逐一标定。

## 方向

- 流畅逐键动画未产品化。需要时应放入 Core 常驻：开启时按帧推 6×65B，关闭/空闲/关灯时停帧并还原 `Monocolor`。
- 帧率按电源策略分档，并处理与厂商服务的事件冲突。
- 原厂 `Wave` + 调色板的 10 步/秒色块循环可作为零新增代码的退路，但达不到逐键 60fps 的平滑度。

## 复现

探针源码在 `staging/KeyboardEffectProbe.cs`，编译脚本 `staging/build-keyboardeffectprobe.cmd`；`staging` 是未跟踪工作区，协议细节以上文为准，探针丢失时可按本文重建。

内置键盘设备名用 `staging/RawInputProbe.cs`（编译脚本 `staging/build-rawinputprobe.cmd`，只引用 `System.dll`/`System.Windows.Forms.dll`，纯观察、不碰 HID/服务/开关）复现：运行 `staging\RawInputProbe.exe 90`，依次用内置键盘敲字、外接键盘敲字、移动鼠标、按内置 Fn/热键；日志 `staging/rawinput-probe.log` 按 `hDevice`/设备名区分各来源。`staging` 未跟踪，探针丢失时可按本文与 `docs/recon.md` 的设备名事实重建。

常用命令（在仓库根目录执行）：

```
staging\KeyboardEffectProbe.exe dump
staging\KeyboardEffectProbe.exe effect Wave 2 Right 20 --palette --brightness 100
staging\KeyboardEffectProbe.exe gradient 60 20 hid --axis column --brightness 100
staging\KeyboardEffectProbe.exe gradient 60 20 hid --axis row --brightness 100
staging\KeyboardEffectProbe.exe restore
```

每次会先把当前档案备份到 `staging\keyboard-profile-backup.txt`，结束还原为 `Monocolor` 原色；暖色还原时对绿通道做逆缩放，避免厂商每次应用把颜色压暗一档。
