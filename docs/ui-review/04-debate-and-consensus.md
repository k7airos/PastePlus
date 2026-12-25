# PastePlus Phase 2 跨模型辩论纪要与最终裁决

> **裁决日期**：2026-12-25  
> **参与模型**：`gemini-neon`（首席视觉与系统架构师）、`gemini-carbon`（信息架构与设置/工具体验专家）、`opus-56`（交互规范与图形画布审查专家）  
> **立场全文**：[04a-debate-position-neon.md](04a-debate-position-neon.md) · [04b-debate-position-carbon.md](04b-debate-position-carbon.md) · [04c-debate-position-opus.md](04c-debate-position-opus.md)  
> **最终规范**：[DESIGN-SYSTEM-SPEC.md](DESIGN-SYSTEM-SPEC.md) · [IMPLEMENTATION-PLAN.md](IMPLEMENTATION-PLAN.md) · [design-tokens.json](../design-tokens.json)

---

## 一、10 项联合议题表决与最终共识矩阵

| # | 议题 | Neon 投票 | Carbon 投票 | Opus 投票 | 最终共识裁决（Lead 终审） |
| :---: | :--- | :--- | :--- | :--- | :--- |
| **1** | **字号阶梯与小数点** | 纯整数 `22/14/13/12/11/10`，说明 `12` | 放弃 `.5`，支持纯整数，行标题 `13/18`、说明 `12/16` | 支持纯整数，截图第二行 `11`，说明 `12/16` | **全票 3–0 通过**：严格纯整数 6 级 `22 / 14 / 13 / 12 / 11 / 10`（全局底线 `10`，清零一切 `<10` 与 `.5`）；设置行标题 `13/18`、说明与脚注 **`12/16 Regular TextMuted`**、截图二级条 `11`；废除 Brutal `Impact/Menlo` 与 Cyber `.italic()`；设置行内 `detail ≤ 1 行`。 |
| **2** | **9 套配色 WCAG AA 与语义令牌** | 9 色重校、`sakura #C73A6D`、`glassLight #006AD6`、`dangerFill` + `successFg`，不拆 `accentSolidFill` | 支持 Neon 9 色 + `dangerFill / dangerFg / successFg`，提醒 Win `ToggleSwitchKnobFillOn` | 支持 Neon 9 色 + 排雷暗色 `dangerFill` 容器对比度修正至 `#D6304F` | **全票 3–0 通过（经 Python 全量 90 项对比度验证 0 失败）**：不拆 `accentSolidFill`；统一名「绯樱和纸 / Sakura Paper」；新增 `dangerFill`（暗色 `#D6304F`、`pixelNight #DA3351`、`cyberNight #D62848`；浅色同 `danger`）、`dangerForeground (#FFFFFF)`、`successForeground`；全 9 套 `textMuted / bgHover ≥ 4.57:1`；`textDim` 严禁用于可读文字；选中胶囊文字用 `textPrimary SemiBold`。 |
| **3** | **同心圆角 + 选中描边分级 + Win DWM 8px** | 7 级圆角表；大卡 `1.5px Accent@0.80` + 左轨，小控件 `1.0`；Win 动态 DWM 8px | 支持圆角表 + 分级描边；新增 `WindowOuterCorner (8/0)` 与 DWM 硬件对齐 | 支持圆角表 + 实算排雷 `0.65` 违规，小控件 `1.0` / 大卡 `0.75+`；透明窗走 `ClipToClient` | **全票 3–0 通过**：锁定 Neon 7 级同心圆角表；选中描边分两级——**小控件/设置单选卡/无左轨晾衣架卡**用 `1.5px (Pixel/Brutal 2.0px) Accent@1.0`，**有 `3px` 左轨的标准大卡/托盘卡**保持 `BgElevated` 底色 + **`1.5px (2.0px) Accent@0.80`**（9 配色全部 ≥ `3.35:1`）；Windows 增 `SetCornerPreference` 动态切圆角/直角，非透明弹出窗外框齐平 `WindowOuterCorner (8/0)` 根治双角伪影。 |
| **4** | **控件高度阶梯与历史顶栏减负** | `28 / 30 / 32` + `≥24` 微热区；顶栏方案 B Ghost 化 | `24 / 28 / 30`（侧栏 `32`），反对 mac 28 vs win 30 分叉；顶栏方案 B | `24 / 28 / 30(32)`；顶栏方案 B + 激活实框/焦点环补丁 | **全票 3–0 通过**：严格收敛为 **`24`（微热区下限）/ `28`（双端 44 顶栏、托盘搜索行、分段外框、截图双行、确认框钮）/ `30`（设置表单 `124/168/220` 槽与拼图 52 顶栏）/ `32`（设置侧栏搜索与导航）**；历史顶栏统一 **方案 B（全 Ghost 图标 + 右侧 8 钮 `Star · Pin · Folder · ⋯ | Multi · Delete · Settings · Close`）**。 |
| **5** | **截图第二行套壳参数去留** | 倾向空闲态第二行复用 + 第一行弹窗 | **源码证伪空闲态**：双端默认自动激活矩形/上次工具；裁决套壳全移入第一行弹窗，Select 态隐藏第二行 | 倾向三态复用第二行 + 外观弹窗 | **事实裁决（采纳 Carbon 源码核查结论）**：核查 `ScreenshotModels.swift:248` 与 `ScreenshotWindow.cs:561` 证实双端框选后默认直接激活绘图工具（无默认空闲态）。因此**第一行第 5 组固定设 `[外观与边框]` 弹窗（Windows 补齐紧凑版 `260epx` 弹窗收纳现有圆角/留白/阴影）**，保证任何时候 1 击可达；**第二行纯粹作为工具/标注属性条（高 `28`、字号 `11`、热区 `20/24`）**，按 `Esc` 退回 `Select` 无选中态或打开录屏/OCR 子面板时**整条收起隐藏**释放画面视野。 |
| **6** | **菜单栏 / 托盘宽度与「收藏」页形态** | 扩至 `352/360`，保留精修 2 列收藏卡 | 扩至 **`360`**（`(360-16-8)/2=168` 整 8px 网格），**首选单列双行高密列表** | 扩至 `352`，**反对瀑布流，主推单列双行等高卡**（防破坏键盘盲操与切碎代码） | **2–1 多数 + 交互确定性裁决**：双端面板宽统一 **`360`**（macOS `320 → 360pt`，1:1 对齐 Windows `360epx`）；上半区保持 2 列高 `56` 收藏夹瓷砖；下半区「全部收藏」**双端统一为单列高密双行等高预览卡（高 `64–72`，`13pt Regular` + 颜色实块/右 `44×44` 缩略图 + 独立底栏 `⌘1` 与 `FolderDots`）**，保证键盘 `↑/↓` 线性确定性且一屏可扫 6–7 条完整语义；图片与二维码页双端统一 **1:1 双列 `168×168` 纯净方格**（修复 Windows 图片页塞入完整 `HistoryCard` 碰撞事故）。 |
| **7** | **窗口外壳契约与设置表单密度** | 全面赞同紧凑分组卡与两类外壳；Win `UtilitiesWindow` 务实单例+失焦隐藏 | 侧栏 `212`（零常态边框）/ 内容 `600` / 边距 `24·24·24·28` / **卡片内水平 `16`** / 行高 `44·56`；两类外壳 | 赞同方案 A；给 Win `UtilitiesWindow` 失焦收起补 **3 道防误收守卫** | **全票 3–0 通过**：锁定设置紧凑分组卡网格与两类外壳契约（`Settings / Collage` 严禁 `.premiumPanelBackground()` 顶角裁切）；Windows `UtilitiesWindow` 单例化 + 最小 `560×420` + 顶栏 `Pin 📌` + 失焦自动隐藏（带子浮层/对话框、拖拽、已钉住 **3 道豁免守卫**）。 |
| **8** | **5 主题自绘表单与统一焦点环** | 外壳自绘内核原生；双端 `1px BgBase + 2px Accent@1.0` 仅键盘焦点环 | 同上，落地 Win `InteractiveSurfaceButton` / `HotKeyRecorder`、mac `PanelTextField` / `PanelMenuPicker` | 同上，指出 Win `FocusVisualMargin(-3)` 与 macOS 双层环像素级 100% 同构 | **全票 3–0 通过**：「Themed Chrome, Native Engine」原则全面落地；全端统一键盘焦点外环 `1px BgBase 缝 + 2px Accent@1.0`（输入框采用内聚 `1.5px Accent@1.0` 描边，卡片流由 Selected 态独占）。 |
| **9** | **破坏性确认、10 层 Esc 栈与录屏保护** | 全量采纳；截图 Esc 建议 `2.5s` 浮条附 `[撤销退出]` 按钮 | 原地泛化 `PanelConfirmationDialog (320)` 清零 `NSAlert.runModal` / `MessageBox`；截图 Esc `2.8s` + `[恢复编辑]` | 合入 10 层 Esc 栈 Layer 2.5（默认焦点取消 + Focus Trap）；录屏全路径零删档 | **全票 3–0 通过**：两级确认（可逆含 Agent 清空走 `5s` 撤销条；不可逆统一 `PanelConfirmationDialog` 宽 `320` 按钮高 `28` `dangerFill+#FFF`）；10 层 Esc 栈（Layer 0 绝对放行 IME `hasMarkedText`；Layer 2.5 确认遮罩；Layer 5/6 退选中与工具；Layer 9 有标注双端原子写 `CaptureMemory` 秒退 + **`2.5s` 轻提示附 `[恢复编辑]` 按钮**）；录屏全路径防静默删档 + HUD 不抢焦 + 弹性宽。 |
| **10** | **Phase 3 实施边界与风险把控** | 5 波必落（含 `design-tokens.json` + 双端对比度单测），拆出 Win 长图画布/透明壳等 4 项 | Phase 3.1 必落全部 P0 + 网格/控件/弹窗 + Win 快速操作压缩为 2 行；3.2 延后 Win 长图画布与新业务 | 4 批 Must-Have + 剥离 Win 长图画布、Win 高级套壳渲染、跨端新业务逻辑 | **全票 3–0 通过**：划清 Phase 3.1（本分支全量落地并 100% 跑通双端构建/单测）与 Phase 3.2（需 Windows 真机渲染验真或新增业务管线的 3 项独立 PR），详见 [IMPLEMENTATION-PLAN.md](IMPLEMENTATION-PLAN.md)。 |

---

## 二、数学验证结论（Python 90 项全量对比度检查）

在落盘 [DESIGN-SYSTEM-SPEC.md](DESIGN-SYSTEM-SPEC.md) 前，Lead 对全部 9 套终版色板执行了 10 项指标 × 9 套配色 = **90 项 WCAG 2.1 数学断言**（含半透明玻璃层 sRGB 合成与 `Accent@0.80` Alpha 混合），结果如下：
- 发现 `pixelNight` 原本若沿用 `#D6304F` 作为 `dangerFill`，对较亮的复古靛蓝底卡 `#262A43` 容器对比度为 `2.94:1`（微弱低于 `3.0`）；遂为 `pixelNight` 精确校准 `dangerFill = #DA3351`（对 `#FFFFFF` 达 **`4.59:1` ✅**，对 `#262A43` 达 **`3.06:1` ✅**）。
- 最终 **90 / 90 项对比度指标 100% 达标**（全部文本与实底按钮 `≥ 4.51:1`，全部非文本边界与选中描边 `≥ 3.06:1`），并将固化为 `PastePlusCoreBehaviorTests` 与 `PastePlus.Tests` 自动化回归门禁。
