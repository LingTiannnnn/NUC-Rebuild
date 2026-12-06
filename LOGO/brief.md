# Design brief — NUC控制台（NUC Rebuild 控制台）

**Summary**: 为 NUC Rebuild 的 Windows 控制台设计纯符号标识——替换已停更的 NucSoftwareStudio，面向本机 NUC 用户，在任务栏/开始菜单/窗口标题处被看见；差异点是「精确可控、单写者、带安全钳制」的工程内核。

**Audience**: 主：本机 NUC 使用者（16–32 px 任务栏图标是第一现场）；次：仓库文档、README、安装器界面。

**Brand adjectives**: 精确 · 可控 · 克制 · 工程感 · 可靠
**Avoid feeling**: 卡通、花哨、渐变炫技、厂商工具的陈旧感

**Promise / big idea**: 可以放心把硬件控制权交出来——所有写入有边界、有钳制、单通道。

**Competitive landscape**: 同类系统工具图标以「齿轮 + 蓝方块 + 线稿设备」为主（原版 NSS 即此类）；dev-tools 品类俗套是蓝色科技风、containment 容器、首字母图形。库里滑杆/表盘/光圈类母题几乎空白，是可差异化的地带。

**Mark type hypothesis**: 抽象几何纯符号（不做字母、不做文字组合）——用户已定「纯符号不带字」；抽象几何在 16 px 下比线稿具象更稳。

**Must work on**: Windows 任务栏/开始菜单 app icon（16/24/32/48 px）、窗口图标、README 徽标、深浅色背景、单色反白、favicon。

**Constraints**: 全新方向，只继承原版精神（精密、可控），不沿用蓝底白线稿形态；黑稿先行，颜色后定；纯几何路径、无文字无栅格。

**Success criteria**: 16 px 下仍可辨形；单色/反白成立；一眼是「控制」而不是「设置齿轮」；三案之间不撞车、不撞库。

**Decision-maker**: 用户本人   **Deliverables**: 概念三案（本轮）→ 选定后出完整套件（色板、变体、favicon/app icon、演示板、用法指南）。

**Assumptions I made**:
- 标识以图形符号为核心，不做任何文字/字母组合（用户已确认纯符号）。
- 首要使用场景是 Windows 桌面程序图标，小尺寸表现优先于大画幅细节。
- 产品对外名称以窗口标题「NUC控制台」为准，但不进入标识本身。
- 颜色暂不定（黑稿阶段），后续套件再配。
