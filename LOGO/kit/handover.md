# 交付说明 — NUC控制台标识

## 定稿结论

- 方向：**机枢 Console Set**（B 概念深化）——实心设备块 + 负形滑轨 + 偏右设定位的圆旋钮。
- 风格：**纯扁平三色**：主蓝 `#2D7CE8` + 轨白 `#F6FBFD` + 琥珀钮 `#F8A738`。
- 黑白双版：**黑底白标 / 白底黑标** 两张自包含瓷贴，控制件用「滑轨+旋钮凸包」轮廓。
- 单色/反白轮廓与黑白版、彩色版完全同形（凸包负形），兼作小尺寸切法。

## 文件清单

```
LOGO/kit/
  masters/
    symbol-color-flat.svg       扁平彩色主档（亦作 favicon/web 图标源）
    symbol-bw-black.svg         黑白版 · 黑底白标
    symbol-bw-white.svg         黑白版 · 白底黑标
    symbol-mono.svg             单色黑（真实负形，任意底色可用）
    symbol-white.svg            反白
  exports/
    nuc-console-black|white|mono-2d7ce8.svg(+png 256/512)   单色系变体
    nuc-console-square|favicon|app-icon.svg(+png)           彩色变体
    nuc-console-bw-black|bw-white-256/512/1024.png          黑白双版
    favicon.ico(16/32/48) + favicon-*.png + apple-touch-icon.png
    icon-192/512.png + maskable-512.png + site.webmanifest + head-snippet.html
    nuc-console-app.ico(16–256 七档)                        Windows 图标
    app/nuc-console-flat-16..256.png                        扁平全尺寸
  presentation/
    board.html + slides/slide-01..05.png                     演示板（含行业 mockups）
  guidelines.md   用法指南（一页）
  handover.md     本文件
```

## 测试结果

- `svg_audit`：白底黑标 100；黑底白标 92（白件为瓷贴上的有意图形，属豁免情形）；单色黑 / 反白 100；扁平彩色 92（同为有意嵌件，单色版以真实负形兜底）。
- 尺寸实测：16 / 24 / 32 / 64 px 均可辨（含深色任务栏模拟），favicon.ico 16 px 通过。
- 形态沿革：单色「环隙旋钮」与两版渐变融合（块面渐变 / 钮轨渐变）都做过渲染对比并否决，过程稿留在 `LOGO/concepts/color/` 供追溯。

## 未尽事项（诚实声明）

- **商标未检索**：无法保证注册性，建议查商标数据库与反向图搜。
- Pantone 为近似值，印刷专色前需核对。
- 字体许可不适用（纯符号无文字）；若后续做文字组合需另行确认字体许可。
- 黑白版白贴在纯白底上无边界，用于浅色场景时建议置于浅灰卡片或加安全间距。
