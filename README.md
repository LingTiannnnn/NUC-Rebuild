<p align="left"><img src="LOGO/exports/nuc-console-flat-256.png" width="120" height="120" alt="NUC控制台"></p>

# NUC Rebuild

Intel NUC X15 Laptop Kit 性能控制台（仅适用于搭载11代Intel处理器的产品）

修补已停止维护的 Uniwill Service 并替代 NucSoftwareStudio

```
NUCFix.Ui   ──管道────┐
NUCFix.Osd  ──管道────┤
NUCFix.Tray ─状态管道──┴─ NUCFix.Core (Windows Service) ── WCF ── 修补后的 UniwillService ── 驱动/ACPI
```

旨在接管并扩展原厂能力，提供近似于 NucSoftwareStudio 的基础体验，并提供下列功能：

- 自定义各性能模式下 CPU PL1、PL2 功耗墙

- 自定义各性能模式下 GPU TGP 与 Dynamic Boost 功耗墙

- 自定义 CPU、GPU 风扇的温度/速度曲线

- 大写锁定、性能模式切换等状态提示的屏显（OSD）

- 可自定义的全局性能切换热键

- 修复原厂驱动组件异常崩溃的问题

- 屏蔽原厂错误的屏幕色彩管理，并为因此而不可用的功能提供替代方案

- 常驻托盘。左键唤起控制台，右键查看设备状态简报

- 接管（并计划在未来增强）键盘与光条的灯光效果
  
  

**当前仅在设备 LAPKC71F (i7-11800H RTX3070Laptop) 上进行了有限测试**
*测试系统 Windows 10 IoT Enterprise LTSC 2021（22H2，19045.6456），Uniwill Service 版本 1.0.3.11*



修改项说明：

| 位置                                     | 行为内容        | 卸载后          |
| -------------------------------------- | ----------- | ------------ |
| 创建 服务 NUCFixCore                       | 后台读写硬件，开机自启 | 删除           |
| 创建 C:\Program Files\NUCFix             | 程序文件        | 删除           |
| 修改 C:\Windows\System32\UniwillService\ | 打补丁并替换      | 还原成原厂        |
| 修改 NSS 自启链                             | 禁用原控制台自启动   | 按原值恢复        |
| 创建 %ProgramData%\NUCFix\               | 配置默认值、快照、日志 | 快照与配置清除，日志保留 |
| 创建 HKCU\Software\NUCFix                | 界面偏好等内容     | 保留           |



**安装 / 卸载**

> 安装：运行 `.\NUCFix.Installer.exe install`，非管理员时会自动弹出 UAC 请求提权
> （原厂 NucSoftwareStudio 还在运行时会被拒绝，请先手动退出它）
> 卸载：运行 `.\NUCFix.Installer.exe uninstall`
> （使用安装时创建的快照逐项还原。装到一半断了紧急抢修可以使用 `rollback` 参数运行）

**紧急抢修**

> 理论上卸载即还原。
> 如果快照发生丢失，运行 `.\NUCFix.Patcher restore --degraded` 将单独还原对Uniwill Service进行的反编译修改
> 其余内容如注册表、服务配置和原生控制台自启链将不会被恢复
> 安装日志在 `%ProgramData%\NUCFix\logs` 如有必要请手工阅读日志并尝试还原修改



### 免责声明

- 本仓库含有对厂商驱动程序的二次分发，未经任何修改，仅作为设备基线对照。

- 本项目存在【直接操作系统驱动】的高风险行为，使用前请确保您有硬件故障排查与系统恢复的基础能力。

- 本项目可能含有未被发现的严重缺陷，不对可能存在的设备损坏情况负责。

- 下载、使用或运行本软件，即表示您已充分理解并同意本声明
