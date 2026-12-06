<p align="center"><img src="LOGO/kit/exports/nuc-console-bw-white-256.png" width="120" alt="NUC控制台"></p>

# NUC Rebuild

Intel NUC X15 Laptop Kit 性能控制台（仅适用于搭载11代Intel处理器的产品）

修补已停止维护的 Uniwill Service 并替代 NucSoftwareStudio

```
NUCFix.Ui  ──管道──┐
NUCFix.Osd ──管道──┴─ NUCFix.Core (Windows Service) ──WCF── 修补后的 UniwillService ── 驱动/ACPI
```

旨在接管并扩展原厂能力，提供近似于 NucSoftwareStudio 的基础功能，并额外加入：

- 自定义各性能模式下 CPU PL1、PL2 功耗墙

- 自定义各性能模式下 GPU TGP 与 Dynamic Boost 功耗墙

- 自定义 CPU、GPU 风扇的温度/速度曲线

- 大写锁定、性能模式切换等状态提示的屏显（OSD）

- 可自定义的全局性能切换热键

- 修复原厂驱动组件异常崩溃的问题

- 屏蔽原厂错误的屏幕色彩管理，并为因此而不可用的功能提供替代方案
  
  

**当前仅在设备 LAPKC71F (i7-11800H RTX3070Laptop) 上进行了有限测试**



### 免责声明

- 本仓库含有对厂商驱动程序的二次分发，未经任何修改，仅作为设备基线对照。

- 本项目存在【直接操作系统驱动】的高风险行为，使用前请确保您有硬件故障排查与系统恢复的基础能力。

- 本项目可能含有未被发现的严重缺陷，不对可能存在的设备损坏情况负责。

- 下载、使用或运行本软件，即表示您已充分理解并同意本声明


