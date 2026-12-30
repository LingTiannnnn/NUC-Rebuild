<p align="left"><img src="LOGO/exports/nuc-console-flat-256.png" width="120" height="120" alt="NUC控制台LOGO"></p>

# NUC Rebuild Project

Intel NUC X15 Laptop Kit 性能控制台（仅适用于搭载11代Intel处理器的产品）

修补已停止维护的 Uniwill Service 并替代 NucSoftwareStudio

本套件基于官方驱动进行扩展，安装前请确保您的**官方控制台与驱动**处于正常状态

如果您正在使用机械革命的控制台，请在安装前**卸载并回到官方驱动包**，确认官方控制台正常运转后再尝试本项目

##### 架构预览：

```
NUCFix.Ui   ──管道───┐
NUCFix.Osd  ──管道───┤
NUCFix.Tray ──管道───┴─ NUCFix.Core (Windows Service) ── WCF ── 修补后的 UniwillService ── 驱动/ACPI
```

旨在接管并扩展原厂能力，提供近似于 NucSoftwareStudio 的基础体验，并提供下列功能：

- **自定义** 各性能模式下 CPU PL1、PL2 功耗墙

- **自定义** 各性能模式下 GPU TGP 与 Dynamic Boost 功耗墙

- **可视化自定义** CPU、GPU 风扇的温度/速度曲线

- 设备状态 与 性能模式 提示**屏显（OSD）**

- 可自定义的 全局**性能切换热键**

- **修复** 原厂驱动组件异常崩溃的问题

- **屏蔽** 原厂错误的屏幕色彩管理，并为因此而不可用的功能提供替代方案

- **常驻托盘** 左键唤起控制台，右键查看硬件简报与后端服务状态

- **接管**（并计划在未来增强）键盘背光与LED灯条的灯光效果
  
  

**当前仅在设备 LAPKC71F (i7-11800H RTX3070Laptop) 上进行了有限测试**

*测试系统 Windows 10 IoT Enterprise LTSC 2021（22H2，19045.6456），Uniwill Service 版本 1.0.3.11*

*推荐先安装 PowerShell7 并将其设为您设备的默认终端*



**安装 / 覆盖更新 / 卸载**

> 图形安装器（推荐）：直接双击运行单文件 `NUCFix.Setup.exe`（已内嵌全部运行时载荷），按界面引导执行安装、覆盖更新或卸载。
> 检测到已安装时可选择**覆盖更新**（先按旧快照完整卸载还原，再重新安装）；默认勾选清除旧配置 `desired.json`，并提示「因不确定配置文件跨版本的兼容性，建议清除后安装」，可按需取消勾选保留。
> 安装后也会出现在 Windows「设置 → 应用 / 控制面板」列表中，可直接从中卸载。
>
> 命令行方式：管理员权限运行 `install.bat` / `uninstall.bat`，或在 PowerShell 里运行：
> - 安装：`.\NUCFix.Installer.exe install`
> - 覆盖更新：`.\NUCFix.Installer.exe upgrade`（默认清除 `desired.json`，加 `--keep-config` 可保留）
> - 卸载：`.\NUCFix.Installer.exe uninstall`
>
> （**原厂 NucSoftwareStudio 还在运行时，为避免冲突会拒绝安装或更新，请先手动退出它**）

**紧急抢修**

> 理论上所有核心更改卸载即还原，并会等待原版 Uniwill Service 成功重新启动
> 
> 如果安装中断可以使用 `.\NUCFix.Installer.exe rollback` 来回滚安装器产生的更改
> 
> 如果快照发生丢失，使用 `.\NUCFix.Patcher.exe restore --degraded` 将单独还原对Uniwill Service进行的反编译修改
> 
> 其余内容如注册表、服务配置和原生控制台自启链将不会被恢复
> 
> 安装与核心运行日志在 `%ProgramData%\NUCFix\logs` 如有必要请手工阅读日志并尝试还原修改



##### 软件界面与功能展示：

<p align="left"><img src="LOGO/exports/MainPage.png" title="主界面船新UI" alt="MainPage" width="750">

<p align="left"><img src="LOGO/exports/PerformancePage.png" title="性能控制页面" alt="ExtraFunctions I" width="750">

<p align="left"><img src="LOGO/exports/FanControlPage.png" title="风扇控制页面" alt="ExtraFunctions II" width="750">

<p align="left"><img src="LOGO/exports/ExtraFunctions.jpg" title="额外功能（截图中的UI待更新）" alt="ExtraFunctions II" width="750">

##### 修改项说明：

| 位置                                     | 行为内容        | 卸载后          |
|:-------------------------------------- | ----------- | ------------ |
| 创建 服务 NUCFixCore                       | 后台读写硬件，开机自启 | 删除           |
| 创建 C:\Program Files\NUCFix             | 程序文件与本地卸载入口  | 删除           |
| 注册 HKLM\...\Uninstall\NUCFix           | Windows 应用卸载入口 | 删除           |
| 修改 C:\Windows\System32\UniwillService\ | 打补丁并替换      | 还原成原厂        |
| 修改 NSS 自启链                             | 禁用原控制台自启动   | 按原值恢复        |
| 创建 %ProgramData%\NUCFix\               | 配置默认值、快照、日志 | 快照与配置清除，日志保留 |
| 创建 HKCU\Software\NUCFix                | 界面偏好等内容     | 保留           |

### 免责声明

- 本仓库含有对厂商驱动程序的二次分发，**未经任何修改**，仅作为设备基线对照。

- 本项目存在**直接操作系统驱动**的高风险行为，使用前请确保您有硬件故障排查与系统恢复的基础能力。

- 本项目可能含有**未被发现的严重缺陷**，不对可能存在的设备损坏情况负责。

- 下载、使用或运行本软件，即表示**您已充分理解并同意本声明**


