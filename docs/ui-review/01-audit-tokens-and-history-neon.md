# PastePlus 全局 Design Token、主题系统与历史/晾衣架/托盘/同步界面深度设计评审报告

> **评审角色**：首席视觉与系统架构师（Gemini Neon）  
> **评审分支**：`feat/ui-design-overhaul`（工作目录：`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`）  
> **评审日期**：2026-12-25  
> **评审范围**：macOS（SwiftUI / AppKit）+ Windows（WinUI 3 Native AOT）双端全局 Design Token、5 形态 × 9 配色主题架构、标准历史卡片栏、晾衣架面板、菜单栏下拉 / 托盘紧凑窗、收藏夹网格 / 编辑器 / 检查器 / 删除确认框、跨设备同步界面，以及 `docs/assets/preview-*.png` 实景截图对照。  
> **阶段纪律**：Phase 1 只读深度评审与量化规范落盘，未改动任何业务源码。

---

## 执行摘要（Executive Summary）

本次对 PastePlus 双端（macOS 20 个核心视图/Token 文件 + Windows 21 个核心视图/Token 文件 + 6 张高分辨率实景截图）进行了逐文件、逐像素、逐数学对比度的全量体检。PastePlus 已经建立起颇具辨识度的产品骨架——「标准卡片栏 / 晾衣架 / 跟随光标」三形态与「5 主题形态 × 9 配色方案」双层皮肤架构在独立桌面工具中非常少见，晾衣架物理悬链、macOS 26 Native Liquid Glass 分层策略与拖拽设备栏的工程完成度也很高。

但在对照 **Apple HIG（macOS 15 / macOS 26 Tahoe Liquid Glass）**、**Windows 11 Fluent 2 / WinUI 3**、**Linear** 与 **Raycast** 的量化设计体系后，我们发现了 **54 项明确缺陷（其中 P0 级阻断/可读性失效 14 项、P1 级显著视觉与双端漂移 25 项、P2 级细节打磨 15 项）**，集中暴露出四大系统性根因：

1. **WCAG 对比度与实心前景色令牌系统性缺口（最严重 P0）**：
   - 经 WCAG 2.1 数学公式对全部 9 套配色实算：**9 套配色中有 7 套在删除确认主按钮（白字压 `danger`）上未达 AA 4.5:1**（`ink` 仅 **2.49:1**、`glassDark` 仅 **2.72:1**）；`glassDark` 主按钮（白字压 `#38A3FF`）仅 **2.67:1**；**`sakura` 全部 10 个语义色在白底上无一达标 AA（3.03:1–4.26:1）**。
   - 多处复选框勾选（`HistoryDeleteConfirmationDialog.swift:212`、`ClotheslineCardView.swift:1913`）与设备栏交付完成对勾（`DeviceBarView.swift:355`、`DeviceChip.cs:66`）硬编码 `Color.white` 或误用 `AccentForeground`，在 `cyberNight`（黄底白勾 **1.21:1**）、`pixelNight`（**1.43:1**）与深色主题 `success` 亮绿底（**1.42:1–1.78:1**）上近乎不可见。
   - `textDim` 在 7 套非粗野主题中仅 **2.42:1–3.31:1**，却被直接用于 `IncomingCard` 时间/来源、收藏夹更新时间、删除框键盘提示等真实文本，直接导致实景图 `preview-sync.png` / `preview-sync-zh.png` 中的接收中卡片几近“黑底隐身”。
2. **顶栏高度碎片化、视觉噪声与跨屏溢出（P0 / P1）**：
   - macOS 卡片栏顶栏单行堆砌最多 **21 个交互控件**，且 10 个右侧图标全部套上实底描边方框（“方框栅栏”噪声），唯独 `ellipsis` 更多菜单按钮裸奔无框；同时 `panelCompactToolbar` 未穿透 `IconOnlyButtonStyle`，导致同一 44pt 顶栏内并存 **24 / 28 / 30 / 32pt 四种不同控件高度**（Windows 同理并存 26 / 28 / 30 / 32px）。
   - macOS 晾衣架悬浮工具条收起时固定 `220pt` 搜索框导致英文占位符截断为 `"Search content or source ap"`（实景图 `preview-clothesline-hero.png` / `preview-styles.png` 清晰可见）；展开后 9 个图标按钮按 `spacing: 12` 铺开总宽超过 **1,380pt**，在 13" MacBook Air（1280/1440pt）上直接溢出截断。
3. **几何同心度（Concentricity）断裂与中英混排字号失守（P1）**：
   - 全仓库多处出现 **8pt / 9pt / 9.5pt** 微型字号（文件头 9pt、格式徽标 9pt、收藏夹拼贴 9pt、收藏夹 `+N` 8pt、设备栏 9.5pt），击穿 Apple HIG 10pt 绝对底线与 Windows 10px 微软雅黑可读底线。
   - `Brutalism` 硬编码 `Font.custom("Impact")` / `Font.custom("Menlo")`（无中文字形，导致中英基线与字重割裂）；`Cyberpunk` 对 `monospaced` 施加 `.italic()`（中文无斜体，中英倾斜割裂）。
   - `HistoryInspectorPanel`、`HistoryDeleteConfirmationDialog`、`FolderGridPopover`、`MenuBarDropdownView` 大量写死 `RoundedRectangle` 或外圆角小于内圆角（如 `FolderGridPopover` 外壳 `9pt` 嵌套 `12pt` 瓷砖），同时破坏 `Pixel`/`Brutalism` 的 0px 锐利直角与 `Glass` 的同心曲线。
4. **双端设计与规范文档三方漂移（P1）**：
   - 主题系统已升级为 **5 形态 × 9 配色**，但 `windows/DESIGN.md` 仍停留在「6 套主题 + 粗野主义霓虹黄」；`sakura` 中英文命名分叉（macOS「绯樱粉 / Sakura Pink」vs Windows「绯樱和纸 / Sakura Paper」）；`glassLight`/`glassDark` 底色、透明度、圆角（22 vs 20）、`SelectionBorderWidth`（macOS 全局 2 vs Windows 1.5/2.0）全面分叉；Windows 卡片选中用 `SelectedFill` 替换 `BgElevated` 导致浅色模式下选中卡比未选中卡更暗、抬升层级倒置；Windows 托盘空状态/待办输入/二维码列表/图片卡与 macOS 体验差距显著。

---

## 一、外部大厂设计规范量化速查表（Benchmark Reference）

以下所有数值均经检索 2025–2026 官方最新规范文档核实，作为本次评审与重构方案的量化基准。

### 1.1 布局、间距与窗口尺寸刻度

| 规范体系 | 基础网格 | 窗口外边距 / 内容区 Inset | 卡片/组件内边距 | 控件/卡片间距 | 顶栏 / 工具栏高度 | 最小点击热区 | 出处 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Apple HIG (macOS 15 / 26 Tahoe)** | 4pt（主节奏 8pt） | 常规窗口 16–20pt；流式宽屏侧边留白 24–32pt | 卡片/气泡 12–16pt；表单行上下 8–10pt、左右 16pt | 紧密相关 4–8pt；同组控件 8pt；分组间隔 16–20pt | 标准统一工具栏 38–44pt（紧凑）；常规 52pt | 标准控件高 ≥ 24pt（推荐 28pt）；图标热区 ≥ 24×24pt | Apple HIG: Layout, Windows, Toolbars, Popovers |
| **Windows 11 Fluent 2 / WinUI 3** | 4epx（主节奏 8epx） | 页面内容 24–28epx；浮层/Flyout 12–16epx | 卡片 12–16epx；列表项上下 8–10epx、左右 12epx | 按钮组 8epx；表单行 4–8epx；分区 16–24epx | 标题/工具栏 40–48epx | 鼠标 ≥ 28×28epx（常规控件高 32epx） | Microsoft Learn: Fluent 2 Layout & Spacing |
| **Linear Desktop** | 严格 4px | 侧栏宽 ~200px，检查器 ~280px；面板边距 12–16px | 紧凑卡片 12px；列表行高 32–36px | 工具栏项 4–6px；分组间隔 12–16px | 顶栏 40–44px（单行克制，右区多为无框 Ghost 图标） | 图标按钮 26–28px（hover 才出底色） | Linear UI Redesign / Design System |
| **Raycast macOS** | 4pt / 8pt | 主面板水平内边距 8–12pt；底栏 8–12pt | 列表行高 36–40pt；按钮内边距 8×12pt | 列表项 2–4pt；分区 8–12pt | 顶部搜索栏 48–52pt（大号搜索聚焦为主角）；底栏 36–40pt | 图标热区 ≥ 28×28pt | Raycast macOS UI Metrics |

### 1.2 字体字号、字重、行高与中英混排阶梯

| 语义层级 | Apple HIG (macOS SF Pro) | Windows 11 (Fluent 2 Segoe UI) | Linear / Raycast 桌面实践 | 中英混排（SF Pro × PingFang SC / Segoe UI × 微软雅黑）铁律 |
| :--- | :--- | :--- | :--- | :--- |
| **页面大标题** | Title 1: `22pt / 26pt` Regular（强调 Bold）；Large Title `26/32pt` | Title: `28/36epx` SemiBold；Subtitle: `20/28epx` SemiBold | 20–24px SemiBold（负字距仅限纯拉丁） | **禁止对中文块施加负 tracking**（`-0.02em` 会致汉字粘连）；中文标题用 `Regular`/`Medium`/`SemiBold`，慎用 `Heavy` |
| **小节 / 卡片组标题** | Title 3: `15/20pt` 或 Headline `13/18pt` SemiBold | Body Large: `18/24epx`；Body Strong: `14/20epx` SemiBold | 13–14px Medium/SemiBold (510–590) | 微软雅黑无 Medium（回退 Regular）、SemiBold 回退 Bold；Windows 层级主靠颜色与字号差 |
| **正文 / 预览主文** | **Body: `13pt / 18pt` Regular**（macOS 核心基准） | **Body: `14epx / 20epx` Regular**（高密工具允许 13epx） | 13–14px Regular，行高 1.45–1.55 | 汉字墨框占 em 方框 ~82%（拉丁 x-height ~52%）；中文多行正文行高须 **1.40×–1.50×**（13pt 对应 18–20pt） |
| **控件标签 / 按钮** | Callout: `12pt / 16pt` Regular / SemiBold | Body / Caption Strong: `12–13epx` SemiBold | 12–13px Weight 500–590 | 严禁给 8 行多行预览正文套用 SemiBold（会产生“粗体墨墙”） |
| **辅助说明 / 脚注** | Subhead: `11pt / 14pt` Regular；Footnote `10/14pt` | **Caption: `12epx / 16epx` Regular** | 11–12px Regular/Medium | 严禁在 UI 中使用 `Ultralight` / `Thin` / `Light` 字重 |
| **绝对最小字号底线** | **10pt**（Apple HIG 明确规定关键 UI 数据不低于 11pt，绝对底线 10pt；Caption 2 9pt 仅用于极罕见非关键装饰） | **10epx**（WinUI 官方最小 12epx；中文字体在 Windows 9epx 必发糊） | **11px**（元数据/快捷键等宽 10–11px） | **PastePlus 全局绝对禁止 < 10pt/epx**；高对比关键元数据优先 11pt，次要时间/角标下限 10pt |

### 1.3 同心圆角公式与形状几何规范

| 规范体系 | 核心公式 / 规则 | 窗口 / 大面板 | 浮层 / 气泡 / 卡片 | 控件 / 按钮 / 输入框 | 内部缩略图 / 徽章 | 出处 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Apple HIG (macOS 26 Liquid Glass)** | **同心公式**：$R_{\text{inner}} = \max(0, R_{\text{outer}} - \text{padding})$；统一 `.continuous` 连续曲率 | macOS 15: `10pt`；macOS 26 Tahoe: 简窗 `16pt` / 工具栏窗 `26pt`（macOS 27 收敛至 `20pt`） | 气泡/浮动面板 `10–16pt`；卡片按同心推算 | 小/中桌面控件保留圆角矩形（`6–10pt`）；大/主操作与搜索框用 Capsule | 同心推算，绝不可出现 $R_{\text{inner}} \ge R_{\text{outer}}$ | WWDC 2025 HIG: Layout, Concentricity (`ConcentricRectangle`) |
| **Windows 11 Fluent 2 / WinUI 3** | 嵌套减边距，且须兼容 Windows 11 DWM 系统 8px 窗口裁切 | `DWMWCP_ROUND` = `8epx` | `OverlayCornerRadius` = `8epx`（自定义面板可扩展至 12–16epx，但须避免被 8px DWM 二次裁切） | `ControlCornerRadius` = `4epx`（自定义跨端控件可统一至 6–8epx） | `4–6epx` | Microsoft Learn: Corner Radius |
| **Raycast / Linear** | 克制精密工具几何，不追求过度圆胖 | 面板 `12px` | 卡片/弹窗 `8–12px` | 按钮/输入框 `6–8px`；小芯片 `4–6px` | `4–6px` | Raycast / Linear Design Metrics |

### 1.4 材质、表面阶梯、边框透明度、对比度与动效基准

| 维度 | Apple HIG (macOS 26 Liquid Glass) | Fluent 2 / WinUI 3 | Linear / Raycast | 量化红线 |
| :--- | :--- | :--- | :--- | :--- |
| **材质层次** | Liquid Glass 仅用于**导航与控制层**，内容底板保持沉稳；**禁止“玻璃叠玻璃”** | 主窗用 Mica（稳重），瞬态浮层用 Acrylic（通透） | Surface Ladder（深色底 `#08090A` → 面板 `#0F1011` → 浮层 `#18191A`），靠明度台阶区分而非重阴影 | 卡片与画布须有清晰明度差或清晰轮廓；半透明叠字必配足够不透明度 scrim |
| **边框 & 分割线** | 动态 vibrancy 分割线；未选中列表/侧栏项**不画外框** | `CardStrokeColorDefault` ≈ 黑@6% / 白@7%；仅交互焦点和选中给强描边 | **Wireframe in Moonlight**：暗色 `rgba(255,255,255, 0.05–0.08)`，亮色 `rgba(0,0,0, 0.06–0.09)`；顶栏按钮默认无框，Hover 才显现 | 禁止工具栏/侧栏满屏“格子边框”；内部分割线 1px 实体低透明（避免 0.5pt 亚像素虚化） |
| **对比度 (WCAG 2.1)** | 标准文本（<18pt / <14pt bold）**≥ 4.5:1**；大文本 / 关键 UI 边界与图标 **≥ 3.0:1**；高对比模式 **7:1** | 同 WCAG 2.1 AA 标准（4.5:1 / 3.0:1） | 主文 12:1–18:1；次文 5:1–8:1；辅助元数据 ≥ 4.5:1 | **P0 红线**：正文、按钮字、选中态对勾、状态文本全部 **≥ 4.5:1**；非文本图标/禁用态以外装饰 ≥ 3.0:1 |
| **动效与弹簧** | 快速交互 100–150ms；选中切换 `.snappy(0.18)`；面板 200–250ms；严格尊重 `reduceMotion` | `Faster 83ms`（按下）/ `Fast 167ms`（悬停）/ `Normal 250ms`（浮层）；遵循 `UISettings.AnimationsEnabled` | Hover 120–150ms（仅变明度不位移）；退出比进入快 20–30% | 列表项悬停高频切换不做慢淡出，避免帧间闪烁；禁用动效时直达终态 |

---

## 二、实景截图视觉诊断（Visual QA of `docs/assets/preview-*.png`）

结合高分辨率实景图与对应源码，肉眼即可验证的六大真实痛点如下：

| 实景图 | 肉眼所见痛点 | 对应根因源码位置 |
| :--- | :--- | :--- |
| **`preview-history.png`** | ① 底部顶栏右侧连续排列 **10 个带框方钮** + 1 个无框 `...v`，形成密集“方框栅栏”，视觉噪音极高；② 卡片顶边收藏夹彩色横条紧贴顶部圆角边框，首卡选中蓝框（2pt）与其发生视觉打架；③ 第 6 张 `PDF 11 KB 4m ago` 头部 3 段小字挤成一团，主体只有一张极小的白纸缩略图，**完全看不出文件名**；④ 卡片与面板底角间隙不均（非同心）。 | `HistoryPanelView.swift:316-450`、`PanelDesign.swift:2989`、`HistoryCardContent.swift:93-128`、`FileRecordSupport.swift:150-199` |
| **`preview-clothesline-hero.png`** | ① 顶栏悬浮胶囊内英文占位符 **`"Search content or source ap"` 被生硬截断**；② 卡通自定义背景图在浅色卡片后方透出较深轮廓，直接压在正文 `"Launch week schedule..."` 背后削弱阅读对比度；③ 木夹底部与卡片顶边彩色收藏夹横条正中重叠。 | `ClotheslineHistoryPanelView.swift:420-430`、`PanelBackdropModels.swift:145-153`、`ClotheslineCardView.swift:1105-1109` |
| **`preview-themes.png`** | ① 左侧设置栏**所有未选中项 + 底部邮箱 + 版本号全都被套上了完整圆角边框**，与原生 macOS 设置侧栏格格不入；② 左侧栏 `"History & Stor..."` 文字在 178pt 宽度内被截断；③ 右侧暗色托盘面板中，`All Favorites` 卡片正文是 **大号粗体文字墙**（`labelFont` = 12pt Semibold），几乎顶满卡片左右边缘，且右上角红/蓝小圆点直接覆盖首行文字区，左下角序号 `1 / 2 / 3` 灰暗难辨；④ `Collections 3` 两列排布留出一个空洞，首张选中卡片 2pt 亮紫粗框过抢眼。 | `MenuBarDropdownView.swift:2040-2090`、`MenuBarDropdownView.swift:893-934`、`SettingsWindow` / `SettingsPanelView` 侧栏行样式 |
| **`preview-styles.png`** | ① 晾衣架悬浮搜索框同样截断 `"Search content or source ap"`；② 右下角浅色紧凑面板中，顶部未选中标签（`Text / Images / Todos / QR`）周边视觉权重不均，浅色卡片外框与浅紫底面分离度偏弱。 | `ClotheslineHistoryPanelView.swift:420`、`MenuBarDropdownView.swift:647-671`、`PanelDesign.swift:452-488` |
| **`preview-sync.png` & `preview-sync-zh.png`** | ① 右侧接收中卡片（`ZIP 86 MB Just now` / `launch-assets.zip` / `Finder 1 item` / `发布会素材.zip`）出现**灾难级低对比度**：深灰字压在 `#121722` 暗底上几乎完全不可读；② 左侧设备栏中离线设备 `Mac mini Offline` 在浅粉背景上对比度发灰；③ 右上角 `SyncHUD` 底部 4px 紫色进度条紧贴卡片底部圆角边缘，左下角显得略微生硬。 | `IncomingHistoryCards.swift:38-80`、`IncomingCard.cs:34-60`、`DeviceBarView.swift:283-294`、`SyncHudWindow.cs:190-198` |

---

## 三、PastePlus 现状全量盘点与问题清单

### 3.1 全部 9 套配色 WCAG 2.1 数学对比度审计总表

> 计算说明：半透明表面色均按 sRGB 线性混合合成到对应 `bgBase` 后计算 WCAG 2.1 相对亮度比。🔴 表示 **< 3.0（严重失效）**，🟡 表示 **3.0–4.49（未达正文 AA 4.5:1）**，🟢 表示 **≥ 4.5（达标 AA）**。

| 配色方案（端） | `textPrimary / elev` | `textSecondary / elev` | `textMuted / elev` | `textMuted / hi` | `textDim / elev` | `accentFg / accent`（主按钮） | 写死白字压 `accent`（复选框） | 写死白字压 `danger`（删除主钮） | 写死白字压 `success`（设备送达） | `border / elev` |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`ink`** (mac/win) | 🟢 15.96 | 🟢 11.54 | 🟢 5.53 | 🟢 4.93 | 🟡 3.31 | 🟢 7.81 | 🔴 **2.31** | 🔴 **2.49** | 🔴 **1.78** | 1.54 |
| **`paper`** (mac/win) | 🟢 15.65 | 🟢 9.59 | 🟡 **4.19** | 🟡 **3.57** | 🔴 **2.47** | 🟢 4.51 | 🟢 4.51 | 🟡 **4.48** | 🟢 4.51 | 1.53 |
| **`sakura`** (mac/win) | 🟢 14.99 | 🟢 7.93 | 🟡 **4.26** | 🟡 **3.73** | 🔴 **2.42** | 🟡 **3.17** | 🟡 **3.17** | 🟡 **4.07** | 🟡 **3.28** | 1.36 |
| **`glassLight`** (mac) | 🟢 17.40 | 🟢 10.31 | 🟢 4.94 | 🟡 **4.49** | 🔴 **2.98** | 🟡 **3.65** | 🟡 **3.65** | 🟢 4.71 | 🟢 4.68 | 1.26 |
| **`glassLight`** (win) | 🟢 15.86 | 🟢 9.10 | 🟡 **4.39** | 🟡 **4.12** | 🔴 **2.74** | 🟡 **3.65** | 🟡 **3.65** | 🟢 4.71 | 🟢 4.68 | 1.33 |
| **`glassDark`** (mac) | 🟢 15.29 | 🟢 10.52 | 🟢 5.48 | 🟢 5.03 | 🟡 3.02 | 🔴 **2.67** | 🔴 **2.67** | 🔴 **2.72** | 🔴 **1.72** | 1.46 |
| **`glassDark`** (win) | 🟢 15.91 | 🟢 10.89 | 🟢 5.71 | 🟢 5.01 | 🟡 3.28 | 🔴 **2.67** | 🔴 **2.67** | 🔴 **2.72** | 🔴 **1.72** | 2.19 |
| **`cyberNight`** (mac/win) | 🟢 17.06 | 🟢 11.87 | 🟢 5.75 | 🟢 5.08 | 🔴 **2.83** | 🟢 16.48 | 🔴 **1.21** | 🟡 **3.69** | 🔴 **1.42** | 4.58 |
| **`pixelNight`** (mac/win) | 🟢 12.62 | 🟢 8.99 | 🟢 4.98 | 🟡 **3.88** | 🔴 **2.44** | 🟢 12.24 | 🔴 **1.43** | 🟡 **3.78** | 🔴 **2.23** | 1.38 / 2.44 |
| **`brutalDark`** (mac/win) | 🟢 19.80 | 🟢 19.80 | 🟢 10.25 | 🟢 9.65 | 🟢 4.66 | 🟢 5.98 | 🟡 **3.31** | 🟡 **3.48** | 🔴 **1.64** | 4.05 |
| **`brutalLight`** (mac/win) | 🟢 19.80 | 🟢 16.48 | 🟢 7.81 | 🟢 6.27 | 🟡 4.29 | 🟢 4.63 | 🟢 4.63 | 🟢 5.67 | 🟢 5.34 | 19.80 |

> **补充灾难点**：`sakura` 的全部类型色在白底上亦全线不达标——`kindText`（3.82）、`kindLink`（3.99）、`kindImage`（3.28）、`warning`（3.31）、`success`（3.28）、`accentSecondary`（3.03）；Windows `glassLight` 的表面层级对比度 `bgHighlight/bgElevated = 1.02`、`bgHover/bgHighlight = 1.03`，悬停与常态肉眼几乎无法分辨。

### 3.2 macOS vs Windows 双端 Token 与架构漂移矩阵

| 对齐维度 | macOS 现状 | Windows 现状 | `windows/DESIGN.md` 现状 | 漂移诊断 |
| :--- | :--- | :--- | :--- | :--- |
| **主题体系规模** | 5 形态 × 9 配色（支持跟随系统） | 5 形态 × 9 配色（`Palette.cs:19-460`） | 仍写「6 套主题」且描述粗野主义为「霓虹黄强调」（`DESIGN.md:72-82`） | 文档严重滞后，易误导后续 Windows 开发 |
| **`sakura` 命名** | 「绯樱粉 / Sakura Pink」（`PanelDesign.swift:417-418`） | 「绯樱和纸 / Sakura Paper」（`Palette.cs:192-193`） | 未收录 `sakura` | 同产品双端名称不统一 |
| **`glassLight` 表面色** | `bgBase #F7F8FA`、`bgElevated white@0.90`、`border #1D2430@0.12` | `BgBase #EAF3FD`、`BgElevated white@0.58`、`Border #C4D9F0@0.90` | 仅描述旧版浅蓝 `glass` | macOS 为纯净冷白玻璃，Windows 偏淡蓝且 `hi/el` 仅 1.02 对比度 |
| **`glassDark` 表面色** | `bgBase #0F1218`、`bgElevated #1A1F29@0.78`、`border #DCE8FF@0.14` | `BgBase #0D1420`、`BgElevated #182336@0.62`、`Border white@0.24` | 未收录 `glassDark` | 两端深色玻璃色温、明度与描边强度差异明显 |
| **核心圆角阶梯** | `standard: 18/12/9`、`glass: 22/16/12`、`cyber: 16/10/7`、`clothesline: min(card,14)=12/14/10` | `standard: 18/12/9 (hang 10)`、`glass: 20/16/12 (hang 14)`、`cyber: 14/8/6 (hang 6)` | 与 `Palette.cs` 一致但与 macOS 源码失步 | 3 套形态的 `panelCorner / cardCorner / controlCorner / hangingCardCorner` 两端各写一套 |
| **选中边框线宽** | 全局恒定 `2pt`（`PanelDesign.swift:1463`） | 常规/玻璃/赛博 `1.5px`，像素/粗野 `2.0px`（`Palette.cs:144,369`） | 写 1.5 / 2.0（`DESIGN.md:140`） | macOS 2pt 在细腻现代主题中偏粗重 |
| **历史顶栏控件数** | 右侧 10 个图标（含 Todo/Star/Pin/QR/Folder/More + Multi/Del/Set/Close），搜索宽 280pt | 右侧 5 个图标（Folder \| Multi/Del/Set/Close），搜索宽 180px | 写「卡片栏宽 220、晾衣架 180」（`DESIGN.md:276`） | macOS 过度拥挤，Windows 更克制但三处数值互不一致 |
| **标准卡片选中背景** | 保持 `bgElevated` 不变，靠边框 + 竖条 + 阴影区分 | `Palette.CardSurfaceBrush` 整张替换为 `SelectedFill`（`Accent@0.14` 叠在 `BgBase` 上） | 写 `SelectedFill` 叠在底色上 | Windows 浅色 `Paper` 下选中卡反而比白色常态卡更暗，违背抬升直觉 |
| **晾衣架收起态工具条** | 常驻 `220pt` 搜索框 + 条数（占位符被截断） | `28px` 纯胶囊「🔍 N 条」，悬停/点击/`Ctrl+F` 才展开搜索框 | 与 Windows 一致 | 两者交互心智与视觉占地完全不同 |
| **托盘/菜单栏内容布局** | 全部/文本/链接为平铺细线行；收藏为 2 列瀑布流卡片；图片/二维码为 2 列纯净方块网格 | 全部/文本/链接/收藏均为带框 `ItemButton` 卡片行；图片塞入 164px 完整 `HistoryCard`；二维码为单列列表 | 部分提及 | 双端紧凑面板视觉密度、信息层级与美观度割裂巨大 |
| **文件卡片主体** | 仅显示 QuickLook 缩略图，**无文件名** | 缩略图 + 底部 2 行文件名（`HistoryCard.cs:316`） | 第 10 节提及 | macOS 用户无法分辨同名类型文件（PDF/ZIP 等） |

---

### 3.3 分模块详细问题清单（精确至 `文件:行号`）

#### A. 全局 Design Token、对比度与主题系统

| ID | 严重度 | 文件:行号 | 现状数值 | 违背规范 / 体验伤害 |
| :--- | :---: | :--- | :--- | :--- |
| **T-01** | **P0** | `Sources/PastePlus/PanelDesign.swift:508-510`<br>`windows/src/PastePlus.App/Views/Palette.cs:295-297` | `glassDark`：`accent = #38A3FF`、`accentForeground = #FFFFFF` | 实算对比度 **2.67:1**，严重违反 WCAG AA（4.5:1），甚至不及大字门槛（3.0:1）；主操作按钮文字发白难读。 |
| **T-02** | **P0** | `Sources/PastePlus/PanelDesign.swift:415-448`<br>`windows/src/PastePlus.App/Views/Palette.cs:186-223` | `sakura` 全部 10 个语义色（`accent #EE5E8F`、`textMuted #877680`、`kindText/Link/Image`、`warning`、`success`、`danger`、`accentSecondary`） | 在白底 `#FFFFFF` 上对比度仅 **3.03:1–4.26:1**，无一通过 WCAG AA 4.5:1；`textDim` 仅 **2.42:1**。整套绯樱主题处于全线低对比状态。 |
| **T-03** | **P0** | `Sources/PastePlus/PanelDesign.swift:452-488`<br>`windows/src/PastePlus.App/Views/Palette.cs:225-268` | `glassLight`：`accent = #0A84FF` + `accentForeground = #FFFFFF` | 对比度 **3.65:1**，低于 WCAG AA 4.5:1（Apple 浅色系统蓝在可读按钮上使用 `#0066CC`/`#0071E3` ≥ 4.5:1）。 |
| **T-04** | **P0** | `Sources/PastePlus/PanelDesign.swift:26-59`<br>`windows/src/PastePlus.App/Views/Palette.cs:48-77` | `ThemePalette` / `Palette` 仅有 `accentForeground`，缺少 `dangerForeground`、`successForeground`（或 `dangerFill`） | 导致删除确认框（`HistoryDeleteConfirmationDialog.swift:184`、`DeleteConfirmationView.cs:204`）硬编码白字压 `danger`，7/9 配色不达标（`ink` 2.49:1、`glassDark` 2.72:1）；设备栏送达徽标（`DeviceBarView.swift:355`）白字压 `success`，5 套深色主题仅 **1.42:1–2.23:1**。 |
| **T-05** | **P0** | `Sources/PastePlus/PanelDesign.swift:1505-1565` | `Brutalism` 硬编码 `Font.custom("Impact", size: 24/16)`、`Font.custom("Menlo", size: 13/12/11)`；`Cyberpunk` 对 `monospaced` 加 `.italic()` | `Impact` 与 `Menlo` **不含任何中文字形**，中英混排时汉字强制回退至 PingFang SC Regular，造成粗细突兀、基线错位、视觉断层；`Cyberpunk` 英文倾斜而中文直立，违背 Apple HIG 混排规范。 |
| **T-06** | **P1** | `Sources/PastePlus/PanelDesign.swift:387-388,430-431,596-597`<br>`windows/src/PastePlus.App/Views/Palette.cs:158-159,203-204` | `paper` `textMuted` `#6F7D90`（白底 4.19 / 高亮底 3.57）；`pixelNight` `textMuted` 高亮底 3.88；7 套主题 `textDim` 2.42–3.31 | 违反 WCAG AA 4.5:1；搜索占位符、设置说明、卡片底部与接收中卡片均依赖 `textMuted`/`textDim`，小字号下阅读吃力。 |
| **T-07** | **P1** | `Sources/PastePlus/PanelDesign.swift:174-243`<br>`windows/src/PastePlus.App/Views/Palette.cs:139-145,259-265,332-338` | `standard: 18/12/9`、`glass: 22/16/12`、`cyber: 16/10/7`；Windows 写为 `glass: 20/16/12`、`cyber: 14/8/6`、`standard hang: 10` | ① 未遵循同心公式 $R_{\text{inner}} = R_{\text{outer}} - \text{padding}$：如标准卡片栏面板外圆角 18pt、内边距 12pt/20pt，但卡片圆角 12pt（$18-12=6 \ne 12$）；② macOS 与 Windows 圆角数值双端失步。 |
| **T-08** | **P1** | `Sources/PastePlus/PanelDesign.swift:1463-1465` | `selectionBorderWidth` 写死为 `2`（全形态无差别） | Windows 常规/玻璃/赛博采用更细腻的 `1.5`；macOS 在现代与流光玻璃上用 2pt 粗框显得笨重，与相邻 1pt 卡片在布局对齐上视觉膨胀。 |
| **T-09** | **P1** | `Sources/PastePlus/PanelDesign.swift:2989-3004`<br>`Sources/PastePlus/PanelComponents.swift:37-46` | `IconOnlyButtonBody` 忽略 `panelCompactToolbar`，固定 `frame(width: toolbarIconSize, height: toolbarIconSize)`（30 或 32pt），而 `PanelFilterButton` 缩小到 `24pt`、`PanelSearchField` 缩小到 `28pt` | 同一顶栏并存 24 / 28 / 30 / 32pt 四种高度，横向基线失调；且所有图标按钮默认带 `bgHighlight` 填充 + `hairline` 描边，形成高噪声“方框栅栏”。 |
| **T-10** | **P1** | `windows/src/PastePlus.App/Views/Palette.cs:233-248`<br>`windows/src/PastePlus.App/Views/Palette.cs:275-290` | Windows `GlassLight` `BgElevated white@0.58` / `BgHighlight white@0.42` / `BgHover white@0.68` 叠在 `#EAF3FD` | 合成后 `hi/el = 1.02`、`hv/hi = 1.03`，控件与悬停层级几乎肉眼不可见；且与 macOS `glassLight`（`#F7F8FA` + `white@0.90`）视觉气质脱节。 |
| **T-11** | **P1** | `Sources/PastePlus/PanelComponents.swift:417-420` | `SettingsThemeStylePicker` 内 `ThemeStyleOptionButton` 副标题用 `10pt`，标题 `12.5pt`，Brutal 标题仍用 `Impact 14pt`；卡片内微缩图圆角写 `cardCorner - 3`，实际外 padding 为 `8pt` | 嵌套圆角应为 `cardCorner - 8`，`12 - 3 = 9` 破坏同心；`Impact 14pt` 中文无法渲染。 |
| **T-12** | **P2** | `Sources/PastePlus/PanelComponents.swift:936` | `SettingsGroupHeader` 使用字号 `11.5pt` + `.tracking(0.2)`，而 `SettingsRow` 用 `bodyFont` 13pt、`SettingsSliderControl` 用 `11.5pt`；未纳入 `PanelDesign` 语义字体令牌 | 出现 `11.5`、`12.5`、`10.5`、`9.5` 等半像素碎片字号，违背 Apple HIG / Fluent 整数类型阶梯原则。 |
| **T-13** | **P2** | `Sources/PastePlus/AppIcon.swift:324-354` | `AppIconStyle.solid` 描边写死 `Color.white.opacity(0.18)`，且 `lineWidth: 0.5 / 0.8` 亚像素线宽 | 违背 `PanelDesign.swift:1366` 自己注明的“避免 0.5pt 亚像素虚化”原则；在 1× 屏与浅色主题下发虚或隐形。 |
| **T-14** | **P2** | `windows/DESIGN.md:72-82,140,276` | 文档仍记录 6 套旧主题、粗野主义霓虹黄、搜索框宽 220（实际代码为 180） | 规范文档与双端代码脱节，必须与新 Token 2.0 同步刷新。 |

#### B. 主历史面板（标准卡片栏 & 卡片内容）

| ID | 严重度 | 文件:行号 | 现状数值 | 违背规范 / 体验伤害 |
| :--- | :---: | :--- | :--- | :--- |
| **H-01** | **P0** | `Sources/PastePlus/HistoryPanelView.swift:316-450` | 顶栏单行横向塞入最多 **21 个交互元素**（回到最新 + 280pt 搜索 + 7 筛选 + 收集胶囊 + 条数 + 拼图 + 6 单卡操作 + 分隔线 + 4 面板操作），且 10 个图标全部为重描边方框 | 严重违背 Linear/Raycast/Apple HIG 工具栏克制原则；13" 屏极易横向挤压或溢出；满排方框喧宾夺主，夺走下方剪贴板卡片的视觉焦点。 |
| **H-02** | **P0** | `Sources/PastePlus/HistoryCardContent.swift:93-128`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:446` | 格式徽标 `9pt`、文件大小 `9pt`、文件时间 `9pt`；Windows 格式徽标也用了 `9px` + `CornerRadius(999)` | 直接击穿 Apple HIG 10pt 底线与 `windows/DESIGN.md` 10px 铁律（Windows 微软雅黑 9px 必然糊字）；Windows `CornerRadius(999)` 破坏 Pixel/Brutalism 0px 规则。 |
| **H-03** | **P1** | `Sources/PastePlus/HistoryItemCardContent.swift:387,396,404,422` | `GroupMosaicTile` 文本/链接/文件名全部使用 `9pt`；`GroupMembershipStripe` 超出计数 `+N` 使用 **`8pt`** | 8pt–9pt 汉字在常规 1080p/2K 屏上完全失真不可辨认。 |
| **H-04** | **P1** | `Sources/PastePlus/HistoryPanelView.swift:415-425` | `ellipsis`「更多操作」菜单按钮用 `.menuStyle(.borderlessButton)` 无底框，左右相邻 9 个按钮却全是 `IconOnlyButtonStyle` 实底方框 | 同一工具栏内视觉语法断裂，中间像缺了一颗牙（在 `preview-history.png` 中清晰可见）。 |
| **H-05** | **P1** | `Sources/PastePlus/FileRecordSupport.swift:150-199` | macOS `FileRecordPreview` 仅展示 QuickLook 缩略图，无任何文件名文字 | 实景图 `preview-history.png` 第 6 卡仅为模糊白纸，用户无法辨认是哪份 PDF/ZIP；Windows `HistoryCard.cs:316` 已补充 2 行文件名，macOS 反向落后。 |
| **H-06** | **P1** | `windows/src/PastePlus.App/Views/HistoryCard.cs:204`<br>`windows/src/PastePlus.App/Views/Palette.cs:622-625` | Windows 卡片选中时 `CardSurfaceBrush(palette, selected: true)` 直接返回 `SelectedFill`（`Accent @0.14` 半透明）替代 `BgElevated` | 浅色 `Paper` 模式下，常态卡片是纯白 `#FFFFFF`，选中后变成 `#586FD6@14%` 叠在灰底 `#F2F4F8` 上（约 `#DCE1F3`），**选中卡比常态卡更暗沉、视觉下陷而非抬升**。 |
| **H-07** | **P1** | `Sources/PastePlus/HistoryPanelView.swift:879-883`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:111-116` | `GroupMembershipStripe` 覆于卡片顶部 `padding(.top, 3)`，与 `2pt` 选中粗框、顶部圆角紧贴 | 选中态粗框（2pt）紧贴 3pt 处色带，间隙仅 1pt，形成视觉“双顶线”粘连；且在卡片内边距（top 10pt）中被挤压。 |
| **H-08** | **P1** | `windows/src/PastePlus.App/Views/HistoryWindow.cs:737,759-793` | Windows 卡片栏 `BuildSearch(180)` 高 32px、`IconButton` 30px、`FilterPill` / `StatusChip` 28px、`GroupCollectingChip` 26px | 单行 44px 顶栏混排 4 种高度（26/28/30/32）；且 180px 搜索框在长中文/英文关键词输入时过窄。 |
| **H-09** | **P2** | `Sources/PastePlus/HistoryCardContent.swift:176-179`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:381` | 卡片内文本预览未设置 `.lineSpacing`（macOS）或 `LineHeight`（Windows），多行中文 13pt 行距过紧 | 违反中英混排 1.40×–1.45× 行高规范（13pt 正文建议 lineSpacing 2.5–3pt / LineHeight 19px），5 行中文挤在一起降低扫读速度。 |
| **H-10** | **P2** | `windows/src/PastePlus.App/Views/HistoryWindow.cs:962-1017`<br>`Sources/PastePlus/PanelComponents.swift:241-265` | Windows `BuildEmptyState` 左对齐图标/标题/说明且徽章圆角直接用 `CardCorner`（Glass 下 16px）；macOS `PanelEmptyState` 居中对齐且徽章圆角固定 12pt | 双端空状态构图不一致，且 Windows 空状态卡片左贴边重心偏移。 |

#### C. 晾衣架面板（Clothesline）

| ID | 严重度 | 文件:行号 | 现状数值 | 违背规范 / 体验伤害 |
| :--- | :---: | :--- | :--- | :--- |
| **C-01** | **P0** | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:420-430,451-525` | ① 收起态 `PanelSearchField(width: 220)` 装不下英文占位符 `"Search content or source app"`；② 展开态 `expandedActions` 将 7 筛选 + 条数 + 9 图标按钮以 `spacing: 12` 横向平铺且未设 `panelCompactToolbar = true` | 实景图 `preview-clothesline-hero.png` 占位符被截成 `"Search content or source ap"`；展开态总宽超过 **1,380pt**，13" 屏两端直接裁切溢出！ |
| **C-02** | **P0** | `Sources/PastePlus/ClotheslineCardView.swift:1906-1919` | `MultiSelectCheckmark` 勾选对勾硬编码 `.foregroundStyle(Color.white)` 叠加在 `PanelDesign.accent` 上 | 在 `cyberNight`（黄底 `#FCEE0A`）对比度 **1.21:1**、`pixelNight`（`#FFD35A`）**1.43:1**、`ink`（`#BB9AF7`）**2.31:1**，多选状态勾选对勾几乎完全隐形！（Windows `PanelControls.cs:544` 已正确使用 `palette.AccentForeground`，macOS 漏改） |
| **C-03** | **P1** | `Sources/PastePlus/ClotheslineCardView.swift:1417` | `ClotheslineEmptyCard` 使用 `Image(appSymbol: symbol).font(.system(size: 24, weight: .light))` | **渲染 Bug**：`Image(appSymbol:)` 返回固定 `pointSize = 13` 的 `NSImage`，`.font()` 修饰符完全无效！空状态图标实际仅渲染为 13pt 而非预期的 24pt。 |
| **C-04** | **P1** | `Sources/PastePlus/ClotheslineCardView.swift:1105-1109`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:111-116` | 晾衣架卡片顶部 `GroupMembershipStripe` 位于 `padding(.top, 3)` 贯穿顶部中间，而 4 套物理挂件（绳结鸡眼孔 `cardTop+7.5`、战术工牌孔 `cardTop+6.5`、像素铆孔 `cardTop+2..12`、工业图钉方片 `cardTop+0..12`）全部落在卡片顶部中央 | 物理悬挂件直接遮挡/压断收藏夹色带正中，视觉打架。 |
| **C-05** | **P1** | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:415` | 晾衣架“回到最新记录”使用 `arrow.clockwise`（刷新图标），而标准卡片栏（`HistoryPanelView.swift:318`）和 Windows 用 `arrow.left.to.line` / `BackToStart` | 同产品同功能使用不同图标隐喻，造成认知不一致。 |
| **C-06** | **P1** | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:610-625` | `inspectorLayer` 硬编码 `RoundedRectangle(cornerRadius: PanelDesign.radius, style: .continuous)` | Pixel / Brutalism 失去直角、Cyberpunk 失去切角；且 `radius`（控制圆角 9pt）用于浮层面板外框，比内部 `.pasteCardSurface()`（12pt）还小，出现**外方内圆倒挂**。 |
| **C-07** | **P1** | `Sources/PastePlusCore/PanelBackdropModels.swift:145-153` | 自定义背景图在晾衣架浅色卡片上的 scrim 最低降至 `0.90 - 1.0 * 0.42 = 0.48`（默认 0.45 强度时 `0.71`） | 实景图 `preview-clothesline-hero.png` 中高对比插画线条穿透 0.71 浅色 scrim 干扰 13pt 正文与 10pt 元数据阅读；浅色卡片高可读性安全底线应 ≥ 0.76（默认 ≥ 0.80）。 |
| **C-08** | **P2** | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:448`<br>`windows/src/PastePlus.App/Views/HistoryWindow.Clothesline.cs:544` | 收起态非默认筛选胶囊文字 `10.5pt` | 碎片小数号，且未封装为共享组件令牌。 |

#### D. 菜单栏下拉 / 托盘紧凑面板（MenuBarDropdown / TrayWindow）

| ID | 严重度 | 文件:行号 | 现状数值 | 违背规范 / 体验伤害 |
| :--- | :---: | :--- | :--- | :--- |
| **M-01** | **P0** | `Sources/PastePlus/MenuBarDropdownView.swift:2040-2090` | `FavoriteHistoryCard` 8 行正文使用 `PanelDesign.labelFont`（**12pt Semibold**；Brutal 下为 `Menlo-Bold`），无行距，仅 8pt 内边距；`FolderDots` 通过 `.overlay(alignment: .topTrailing)` 直接叠压文本首行 | 实景图 `preview-themes.png` 最明显视觉缺陷：密密麻麻粗体字墙压迫感极强，右上角圆点与正文直接冲突碰撞；同时不支持颜色值卡片实色预览。 |
| **M-02** | **P0** | `windows/src/PastePlus.App/Views/TrayWindow.cs:882-897` | Windows 托盘图片标签页把 `176×176` 的完整 `HistoryCard` 强行缩成 `164×164`（保留头部类型/时间/星标 + 底部来源/字数 + 左侧竖条），再在右上角叠加 `FolderDots` | 极端拥挤，且 `FolderDots`（`Margin(0,6,6,0)`）与 `HistoryCard` 右上角星标/类型图标**正面重叠**！与 macOS 干净 1:1 `mediaTile` 差距巨大。 |
| **M-03** | **P1** | `Sources/PastePlus/MenuBarDropdownView.swift:920-929,2078-2089,2119-2128` | `FavoriteHistoryCard` 与 `folderTile` 常态底色为 `PanelDesign.bgHighlight`，再叠加 `.compactHover(cornerRadius: 8)`（Hover 时也填 `PanelDesign.bgHighlight`！） | **零背景悬停反馈**（同色叠同色）；同时选中态叠加了 `PanelChromeBorder` + 额外 `stroke(lineWidth: 2)` 双重描边。 |
| **M-04** | **P1** | `Sources/PastePlus/MenuBarDropdownView.swift:180-191` | 下拉面板外框写死 `corner: 10`，而内部搜索框为胶囊、收藏卡片 `corner: 8` + `padding: 8` | ① `Glass` 形态被迫 10pt（失去流光感），`Standard` 被迫 10pt；② 内边距 8pt + 内圆角 8pt → 严格同心要求外圆角 16pt，当前 `10 - 8 = 2` 视觉挤压。 |
| **M-05** | **P1** | `Sources/PastePlus/MenuBarDropdownView.swift:300-368`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:544-550,658` | macOS `searchField` 高 `28pt` 旁接 `30/32pt` `IconOnlyButtonStyle`；Windows `BuildSearch` 高 `32px` 旁接 `30px` `IconButton` | 同一搜索行按钮与搜索框上下错位不齐。 |
| **M-06** | **P1** | `Sources/PastePlus/MenuBarDropdownView.swift:1330,1357,1505` | ① `textRow` 普通列表项用 `PanelDesign.labelFont`（Semibold）而非 `bodyFont`（Regular）；② `allRow` 用 `PanelDesign.divider`、`textRow` 用 `hairline.opacity(0.6)`、`todoList` 用独立 `Divider()`（导致悬停行间闪烁） | 同面板内 3 种行分割线方案互相打架，列表字重过重缺乏扫读呼吸感。 |
| **M-07** | **P1** | `windows/src/PastePlus.App/Views/TrayWindow.cs:718-724,966-995` | ① 空状态仅塞入裸 `Label` 贴左上角，无图标无居中；② 待办/二维码页插入原生未美化 `Button` / `TextBox`；③ 二维码为单列 100×100 列表而非 2 列网格 | Windows 托盘与 macOS 视觉完整度落差大，破坏 `DESIGN.md` 第 0 节“不用 WinUI 默认外观”铁律。 |
| **M-08** | **P1** | `windows/src/PastePlus.App/Views/TrayWindow.cs:1040,1897,1903` | 硬编码纯中文报错串 `"无法删除二维码"` / `"无法修改收藏夹"` / `"无法删除收藏夹"` 未包 `L(zh, en)` | 违反双语本地化强制规范（英文界面下弹出中文提示）。 |
| **M-09** | **P2** | `windows/src/PastePlus.App/Views/TrayWindow.cs:1661-1681` | `FolderTileButton` 左侧 3px 彩色竖条放在 `ItemButton(padding: 0)` 内，直角竖条顶点与 `ControlCorner`（9/12px）圆角冲突 | 需为内部裁剪容器或改用内缩胶囊竖条（与 macOS `PanelAccentRail` 统一）。 |
| **M-10** | **P2** | `windows/src/PastePlus.App/Views/TrayWindow.cs:1521,1929` | 3 行 Grid 设置了 `Grid.SetRowSpan(..., 4)` | 代码卫生隐患，易在未来增行时造成遮罩层级错位。 |

#### E. 收藏夹网格、编辑器、检查器与删除确认框

| ID | 严重度 | 文件:行号 | 现状数值 | 违背规范 / 体验伤害 |
| :--- | :---: | :--- | :--- | :--- |
| **D-01** | **P0** | `Sources/PastePlus/HistoryDeleteConfirmationDialog.swift:184,212`<br>`windows/src/PastePlus.App/Views/DeleteConfirmationView.cs:204` | ① macOS/Windows 删除主按钮白字压 `danger`（7/9 配色 < 4.5:1，`ink` 2.49:1、`glassDark` 2.72:1）；② macOS `DeleteOptionCheckbox` 白勾压 `accent`（`cyberNight` 1.21:1、`pixelNight` 1.43:1） | 破坏性二次确认是高风险关键路径，文字与勾选状态不可见属严重可用性事故。 |
| **D-02** | **P1** | `Sources/PastePlus/HistoryDeleteConfirmationDialog.swift:124,178,207` | 对话框外框硬编码 `RoundedRectangle(cornerRadius: PanelDesign.radius + 4)` | 在 `Pixel`/`Brutalism`（`radius = 0`）下变成 **4pt 圆角弹窗**，彻底破功；且未用 `PanelChromeShape`（Cyberpunk 丢失切角）。同时按钮高度 macOS `26pt` vs Windows `30px`、宽 `68pt` vs `64px`，双端不齐。 |
| **D-03** | **P1** | `Sources/PastePlus/FolderGridPopover.swift:66,88-127,208,215,250,261` | ① 气泡背景圆角 `PanelDesign.radius`（9/12pt）**小于**内部 `FolderTile` 的 `card` 圆角（12/16pt）——**内外圆角倒挂**；② 顶部 4 个图标按钮裸 `.buttonStyle(.plain)` 仅 `11–12pt` 点击热区且无 hover 态；③ 瓷砖内大量 `8pt / 9pt` 字号与图标 | 违反 Apple HIG 同心圆角、≥24pt 最小点击热区与 ≥10pt 字号底线（Windows `FolderGridWindow.cs:544` 已正确做 24×24 热区 + hover 底色，macOS 反向欠缺）。 |
| **D-04** | **P1** | `windows/src/PastePlus.App/Views/FolderGridWindow.cs:76,341-348` | `FolderGridWindow` 构造函数调用 `UseRoundedCorners(Hwnd)`（Win11 DWM 强制 8px 窗口圆角），内部 `container` 却画 `CardCorner`（12/16px）描边 | Windows 11 DWM 8px 裁切与内部 12/16px 边框产生**四角双圆角/漏角伪影**。 |
| **D-05** | **P1** | `Sources/PastePlus/HistoryInspectorPanel.swift:26,94,104,132,152`<br>`Sources/PastePlus/GroupEditorPanel.swift:59-72` | 检查器内部 `TextEditor` / `ScrollView` 用 `PanelDesign.cardRadius`（与外层 `.pasteCardSurface()` 圆角相等，违反同心公式），且混合原生 `.roundedBorder` / `.segmented` / `.checkbox` | 在 Cyberpunk / Pixel / Brutalism / Glass 主题中，原生 AppKit 控件样式与主题外框严重割裂，缺少统一输入槽与主题外形。 |

#### F. 跨设备同步界面（DeviceBar / Incoming / Outgoing / SyncHUD）

| ID | 严重度 | 文件:行号 | 现状数值 | 违背规范 / 体验伤害 |
| :--- | :---: | :--- | :--- | :--- |
| **S-01** | **P0** | `Sources/PastePlus/DeviceBarView.swift:355`<br>`windows/src/PastePlus.App/Views/DeviceChip.cs:66,204-213` | macOS 设备栏发送成功/失败使用 `.solid(fill: color)` 默认白色前景色；Windows 用 `palette.AccentForeground` | 实算 macOS 全部 5 套深色主题送达绿底白勾对比度仅 **1.42:1–2.23:1**；Windows `glassDark` 绿底白勾仅 **1.72:1**，`sakura` 3.28:1；发送结果反馈符号发糊。 |
| **S-02** | **P0** | `Sources/PastePlus/IncomingHistoryCards.swift:41-80`<br>`windows/src/PastePlus.App/Views/IncomingCard.cs:34-61` | 接收中卡片标题用 `textMuted`，时间与来源用 `textDim`（实算 2.42–3.31:1），顶部锁与进度文本对比弱 | 实景图 `preview-sync.png` / `preview-sync-zh.png` 直观印证：接收中卡片暗淡发灰、难以分辨正在传什么文件和来自哪台设备。 |
| **S-03** | **P1** | `Sources/PastePlus/DeviceBarView.swift:235,268`<br>`windows/src/PastePlus.App/Views/DeviceChip.cs:76` | 托盘 3 台以上设备（`.tiles` 布局）提示文字使用 **`9.5pt`** | 低于 10pt/epx 绝对底线，且半像素小数号在 1×/1.5× 屏锯齿模糊。 |
| **S-04** | **P1** | `Sources/PastePlus/OutgoingDeliveries.swift:256-258`<br>`Sources/PastePlus/DeviceBarView.swift:127,282` | `OutgoingBadgeContent` 硬编码 `Capsule()`；`DeviceBarView` 底板与芯片未接入 `PanelSurfaceFill`（Glass 下无液态玻璃质感），且 `DeviceBarChipSurface` 在 Pixel/Brutal 下保留柔阴影 `radius: 7` | 违背 Pixel（硬阴影/0 圆角）与 Brutalism（0 阴影/0 圆角）与 Liquid Glass 的形态一致性规则。 |
| **S-05** | **P2** | `windows/src/PastePlus.App/Views/SyncHudWindow.cs:190-198` | `SyncHudWindow` 进度条位于底部 `Margin(0,0,0,12)`，但 `preview-sync.png` 示意中贴底紧挨圆角易产生裁剪感；且 `TitleText 12.5` / `DetailText 11.5` 使用半像素字号 | 统一改用整数令牌字号（`13 SemiBold` / `11 Medium`），进度条左右内边距与正文 `12px` 严格对齐。 |

---

## 四、面向 PastePlus 的量化设计优化方案（Design System 2.0）

### 4.1 统一 Design Token 2.0 量化规范

#### A. 间距与尺寸阶梯（严格 4pt / 4epx 基准网格）

| Token 名 | 数值 | 适用场景 |
| :--- | ---: | :--- |
| `space-1` (`XS`) | `4` | 图标与紧凑文字、徽标内边距、列表紧凑行间距、控件组内微距 |
| `space-2` (`S`) | `8` | 顶栏控件之间、标签胶囊间距、卡片头部元素间距、双列网格间距 |
| `space-3` (`M`) | `12` | 卡片内边距（统一 12）、卡片之间间距、面板上下留白、气泡内边距 |
| `space-4` (`L`) | `16` | 面板左右边距、对话框内边距、设置行左右内边距与左右列间距 |
| `space-5` (`XL`) | `20` | 历史卡片行首尾水平留白、设置分组间距 |
| `space-6` (`2XL`) | `24` | 设置页面外边距（上/左/右 24，下 28） |

#### B. 字体阶梯（消灭全部 <10pt 及 .5 半像素字号，中英混排友好）

| Token 名 | 字号 | 行高 / 行距 | 字重（macOS / Win） | 用途与中英混排规则 |
| :--- | ---: | :--- | :--- | :--- |
| `font-page-title` | `22` | `28` (+6) | SemiBold / SemiBold | 设置页分区大标题（`Brutalism` 改用 **系统 Heavy/Black + 全大写英文/中文粗黑**，彻底废除无中文字形的 `Impact`！） |
| `font-section-title` | `14` | `20` (+6) | SemiBold / SemiBold | 品牌名、空状态标题、卡片/对话框强调标题 |
| `font-body` | `13` | `19` (`lineSpacing: 2.5`) | Regular / Regular | **所有卡片预览正文、搜索输入、托盘列表行、设置行主标题（Medium）**。多行中文必给 `lineSpacing: 2.5`（Win `LineHeight = 19`） |
| `font-label` | `12` | `16` (+4) | SemiBold / SemiBold | 按钮文字、筛选胶囊、状态胶囊、卡片头部类型名、提示条、收藏夹名 |
| `font-caption` | `11` | `16` (+5) | Medium / Regular | 链接域名、设置说明/脚注、分组标题、接收中卡片文件名、分段选择器 |
| `font-mono` | `11` | `15` (+4) | Medium Monospaced | 快捷键、版本号、色值（13 SemiBold Mono）、进度数字（一律 `.monospacedDigit()` / `Tabular`） |
| `font-micro` | **`10`** | `14` (+4) | Medium / Medium | **全局绝对下限**：卡片时间、卡片底部来源与长度、格式徽标、收藏夹拼贴文本、`+N` 计数、设备栏小提示 |

> **关键形态字体修正**：
> - `Brutalism`：彻底移除 `Font.custom("Impact")` 与 `Font.custom("Menlo")`；改为 `pageTitle`: `.system(size: 22, weight: .black, design: .default)`（中文自动匹配 PingFang SC Heavy / 微软雅黑 Bold，基线 100% 对齐），正文/标签用 `.system(..., design: .default)` 搭配等宽数字与强对比边框表达粗野工业气质，仅纯数字/技术徽标使用 `.monospaced`。
> - `Cyberpunk`：移除 `pageTitleFont` 的 `.italic()`（避免英文斜中文直），保留 `.monospaced` 与精准切角/信号线作为特征。

#### C. 同心圆角与边框几何矩阵（严格满足 $R_{\text{inner}} = \max(0, R_{\text{outer}} - \text{inset})$）

| 几何 Token | `Standard` | `Liquid Glass` | `Cyberpunk`（切角） | `Pixel` | `Brutalism` | 同心验证逻辑 |
| :--- | ---: | ---: | ---: | ---: | ---: | :--- |
| **`panelCorner`**（大面板/抽屉/弹窗外框） | **`20`** | **`24`** | **`14`** | **`0`** | **`0`** | 卡片栏内边距 12 → 卡片理想同心 $20-12=8$ / $24-12=12$（若卡片用 12/14，外框提升至 20/24 显著缓解四角视觉夹角） |
| **`popoverCorner`**（托盘/气泡/确认框/浮层） | **`16`** | **`20`** | **`12`** | **`0`** | **`0`** | 气泡内边距 12 / 托盘内边距 8 → 内部卡片圆角 ≤ $R_{\text{popover}} - 8$ |
| **`cardCorner`**（标准卡片/设置分组/提示条） | **`12`** | **`14`** | **`8`** | **`0`** | **`0`** | 卡片内边距 12，内嵌图片/拼贴圆角取 `6`（视觉舒适下限） |
| **`hangingCardCorner`**（晾衣架挂卡） | **`12`** | **`14`** | **`8`** | **`0`** | **`0`** | **双端统一**：与 `cardCorner` 保持一致（取消无意义的 12 vs 10 差异） |
| **`tileCorner`**（托盘小卡 / 收藏夹网格格） | **`8`** | **`10`** | **`6`** | **`0`** | **`0`** | 严格满足 `tileCorner = popoverCorner - 8`（16-8=8，20-8=12→取10，12-6=6）！彻底消除外方内圆倒挂 |
| **`controlCorner`**（按钮/输入框/分段外框） | **`8`** | **`10`** | **`6`** | **`0`** | **`0`** | 紧凑一致（对齐 Raycast 8px）；分段滑块 `inner = max(0, controlCorner - 2)`（6/8/4/0） |
| **`mediaCorner`**（卡片内图/拼贴格/徽标） | **`6`** | **`6`** | **`4`** | **`0`** | **`0`** | 统一所有内部媒体元素圆角，0px 形态严格归零 |
| **`pillCorner`**（搜索框/筛选胶囊/状态胶囊） | **`Capsule`** | **`Capsule`** | **`6`** | **`0`** | **`0`** | 仅现代/玻璃为全胶囊，赛博切角 6，像素/粗野 0 |
| **`selectionBorderWidth`** | **`1.5`** | **`1.5`** | **`1.5`** | **`2.0`** | **`2.0`** | **macOS 与 Windows 统一**：细腻主题 1.5pt/epx，硬核主题 2.0pt/epx |

> **Windows 11 DWM 圆角特判**：凡 `FolderGridWindow`、`TrayWindow` 等自定义边框无标题栏窗口，当窗口外圆角为 `16/20` 时，若依赖 DWM `DWMWCP_ROUND`（强制 8px 裁切），必须在 Windows 端将无透明层系统窗外框与 DWM 8px 协调（容器 `CornerRadius = 8` + 内部 `tileCorner = 4` 或改用透明分层圆角宿主），绝不允许 16px 描边被 8px 系统窗裁切出双角！

#### D. 全部 9 套配色 WCAG AA 达标修订色板（全部经 Python 实算验证 ≥ 4.5:1）

核心机制升级：**在 `ThemePalette` / `Palette` 中新增 `dangerForeground`、`successForeground` 两个前景色令牌**（与现有 `accentForeground` 对称），彻底禁止任何视图硬编码 `Color.white` 压语义色！同时微调不达标的 `textMuted`、`textDim`、`accent`、`sakura` 全语义色与 Windows `GlassLight` 表面阶梯：

| 配色 ID（统一中英文名） | 关键修订 Token（其余高对比色保留） | 修订后实算对比度 |
| :--- | :--- | :--- |
| **`ink`** 暗夜墨色 / Midnight Ink | `bgElevated #131924`、`bgHighlight #1C2434`、`textMuted #8A97AB`、`textDim #738096`；新增 `dangerForeground #101624`（压 `#FF7A90`）、`successForeground #0A1C14`（压 `#73D5A2`） | `tM/el 5.95`、`tM/hi 5.25`、`tD/el 4.41`、`dngFg/dng 7.26`、`succFg/succ 9.90` |
| **`paper`** 晨雾微光 / Morning Paper | `bgBase #F0F3F7`、`textMuted #5B697C`、`textDim #768396`、`accent #4C62CC`、`danger #C53B59`、`dangerForeground #FFFFFF`、`success #1F7A54`、`successForeground #FFFFFF` | `tM/el 5.59`、`tM/hi 4.75`、`acFg/ac 5.35`、`dngFg/dng 5.07`、`succFg/succ 5.29` |
| **`sakura`** 绯樱和纸 / Sakura Paper（**双端统一命名**） | `bgBase #FDF2F6`、`textMuted #71616A`、`textDim #8A7882`、`accent #C73A6D`、`accentSecondary #BD425B`、`danger #C42F47`、`success #1D7E5A`、`warning #965E08`、`kindText #2F66B0`、`kindLink #6A4CB8`、`kindImage #1B7B6F`；`dangerFg/successFg #FFFFFF` | **全部 10 个语义色从 3.0–4.2 全面跃升至 4.86–6.29（100% 达标 AA！）** |
| **`glassLight`** 冰蓝流光 / Frosted Ice（**双端色系收敛**） | 双端统一低饱和冷雾白基调：`bgBase #F3F6FA`、`bgElevated white@0.88`（Win 同步提升自 0.58 → 0.86）、`bgHighlight #E8EEF5@0.76`、`bgHover #DCE4F0@0.88`、`textMuted #566476`、`textDim #738092`、`accent #006CE0`、`danger #C9264B`、`success #147A54`；`accentFg/dangerFg/successFg #FFFFFF` | `tM/el 6.03`、`tM/hi 5.18`、`acFg/ac 4.97`（原 3.65）、`dngFg/dng 5.44`、Windows `hi/el` 阶梯清晰可辨 |
| **`glassDark`** 曜石流光 / Obsidian Glass（**双端色系收敛**） | 双端统一：`bgBase #0E1218`、`bgElevated #1A202B@0.78`、`bgHighlight #242C3A@0.72`、`textMuted #8D99AB`、`textDim #748094`、`accent #3EA6FF`、**`accentForeground #081320`**（修复白字 2.67 事故！）、`dangerForeground #0E1218`、`successForeground #081D14` | `acFg/ac 7.21`（原 **2.67**！）、`dngFg/dng 6.91`（原 **2.72**！）、`succFg/succ 10.21`（原 **1.72**！） |
| **`cyberNight`** 夜城霓虹 / Night City | `textMuted #8799A1`、`textDim #6D7E86`、`danger #FF4769`、`dangerForeground #08090B`、`successForeground #061912`（复选框全面改用 `accentForeground #08090B`） | 复选框从 **1.21** 跃升至 **16.48**；`dngFg/dng 6.03`；`succFg/succ 12.76` |
| **`pixelNight`** 暗夜地牢 / Retro RPG | `textMuted #9BAAC2`、`textDim #7C8CA8`、`danger #F06575`、`dangerForeground #17182B`、`successForeground #101F12`（复选框改用 `accentForeground #17182B`） | `tM/hi 4.65`（原 3.88）；复选框 **12.24**（原 **1.43**）；`dngFg/dng 5.68` |
| **`brutalDark`** 暗黑工业 / Carbon Signal | `bgElevated #121212`（与 `#0A0A0A` 底板拉出微台阶，弹窗浮层不再融成一片）、`textMuted #B8B8B8`、`textDim #8F8F8F`、`danger #FF4D6A`、`dangerForeground #0A0A0A`、`successForeground #061A12` | `tM/el 9.44`、`dngFg/dng 6.15`、`succFg/succ 10.98` |
| **`brutalLight`** 报刊白纸 / Newsprint | `textDim #707070`、`accent #C93218`、`danger #C01C37`、`dangerForeground #FFFFFF`、`successForeground #FFFFFF` | `tD/el 4.95`、`acFg/ac 5.31`、`dngFg/dng 6.06` |

> **使用铁律**：`textDim` 只允许用于**纯装饰图标与禁用占位**，**严禁用于承载信息的可读文本**（时间、来源、键盘提示一律使用 `textMuted`，达标 ≥ 4.65:1）。

#### E. 5 套主题形态「统一结构底盘 vs 差异化边界」规则

| 维度 | 必须全局统一（不可被主题破坏的底盘） | 允许各形态差异化表达（品牌性格边界） |
| :--- | :--- | :--- |
| **空间与布局** | 面板高度、卡片 176×176、顶栏高度 44、控件统一高度 28、间距 4/8/12/16/20、点击热区 ≥ 24×24 | —（绝不因皮肤改变排版几何或造成溢出） |
| **字号与可读性** | 7 级字号阶梯（10–22）、多行正文行高 1.45×、WCAG AA ≥ 4.5:1、中英字形匹配不缺失 | `Standard` 标题 `.rounded`、`Glass` 系统 SF Pro、`Cyberpunk` 等宽数字与技术标签、`Pixel` 复古等宽、`Brutalism` Heavy 标题 |
| **几何外形** | 同心圆角层级关系（外 > 内）、控件对齐基线 | `Standard/Glass` 连续圆角；`Cyberpunk` 45° 切角 + 局部角标；`Pixel` 0px 直角 + 2px 斜面边；`Brutalism` 0px 直角 + 粗实框 |
| **材质与阴影** | 禁止 Glass-on-Glass 双层轮廓；文字图标永不半透明 | `Glass` 透光折射 + 顶沿高光；`Pixel` 0 模糊硬偏移阴影；`Brutalism` 0 阴影纯平面；`Cyberpunk` 极淡静态工程网格 |
| **晾衣架硬件** | 横杆中线 `y=13pt`、悬链物理方程、收藏夹色带避让区 | 5 套物理横杆 + 5 套独立物理挂件（绳结 / 双吊线 / 战术织带 / 像素挂钩 / 工业图钉） |

---

### 4.2 核心视图逐像素重构规格

#### 1. 标准历史面板顶栏 & 卡片重构（`HistoryPanelView` / `HistoryWindow`）
- **顶栏控件高度大一统（44pt 顶栏内全部控件严丝合缝居中对齐）**：
  - 所有顶栏控件统一为 **`28pt/epx` 单一基准高度**（搜索框 `28`、筛选胶囊 `28`、状态胶囊 `28`、收集提示胶囊 `28`、图标按钮 `28×28`、胶囊操作按钮在紧凑顶栏内 `28`），消除 24/26/28/30/32 五种高度混排！
- **引入 Ghost（无框）工具栏图标范式，终结“方框栅栏”噪声**：
  - 新增 `ToolbarGhostIconButtonStyle`：常态 **透明底 + 0 描边**，图标色 `textSecondary`；Hover 显现 `bgHover` 底色（无重边框或仅 `borderSubtle`）；Pressed 显现 `pressedFill` + `scale 0.94`；Active（如已收藏星标、开启多选）显现 `selectedFill` + `accent` 图标。
  - `ellipsis`「更多操作」菜单按钮套用完全相同的 `28×28` Ghost 样式，彻底消除中间孤岛。
- **macOS 顶栏减负（收敛交互密度，向 Linear/Raycast 与 Windows 克制度看齐）**：
  - 左区：`[回到最新 28×28]` + `SearchField`（自适应宽 `min: 180, ideal: 220, max: 260`，英文短占位 `"Search history or app"` 永不截断）+ 筛选胶囊组（`spacing: 4`）。
  - 右区：仅保留最高频全局/单卡核心入口——`[收藏夹 28×28]` + `[更多单卡操作 ⋯ 28×28]`（内置转待办/星标/贴图/转二维码/文本处理，或保留星标+贴图 2 键见争议点 #4）`| 分隔线 1×16` + `[多选]` `[批量删除]` `[设置]` `[关闭]`，右侧总控件数从 **10–12 个缩减至 6–7 个**，13" 屏从容留白。
- **卡片内部布局优化（176×176）**：
  - **收藏夹色带位移**：从卡片顶边 `top: 3` 移至 **底边内嵌 2pt 色点或头部左侧 3×12pt 垂直色条（与 `PanelAccentRail` 整合）**，或在标准卡保留顶边但将顶部留白增至 `top: 12`、色带缩进 `horizontal: 14` 且 `top: 4`；晾衣架卡片见下文专门避让方案。
  - **卡片文字可读性**：正文字号 `13pt Regular` + `lineSpacing: 2.5`（Win `LineHeight: 19`），最大 4–5 行；头部次要信息（文件大小、时间、格式徽标）统一 **`10pt Medium`**，取消一切 9pt/8pt。
  - **macOS 文件卡片补齐文件名**：`FileRecordPreview` 对齐 Windows，在缩略图下方保留 **1–2 行 `11pt Medium` 文件名**（多文件显示 `文件名 等 N 项`），`PDF`/`ZIP` 等文件一眼可辨。
  - **Windows 卡片选中底色修复**：`HistoryCard.Paint()` 选中态保持 `BgElevated` 表面底色（可叠加极轻 `Accent @0.06` 柔光），靠 `1.5px Accent` 描边 + 左侧亮色强调竖条 + 抬升阴影表达选中，彻底修复浅色模式选中卡变暗倒置问题。

#### 2. 晾衣架面板重构（`ClotheslineHistoryPanelView` / `HistoryWindow.Clothesline`）
- **统一收起态悬浮胶囊（双端对齐 + 永不截断）**：
  - 默认收起态采用紧凑胶囊（高 `32pt`，内边距 `12×0`，`pillCorner`）：`[🔍 图标] + [当前筛选点(非默认时)] + [N 条]` + 若在收集则附紧凑色点；鼠标悬停、点击胶囊或按 `⌘F / Ctrl+F` 平滑展开搜索框与操作条（或保留宽 `240pt` 搜索框配合短占位符 `"Search history…"`）。
- **展开态工具条防溢出**：
  - 启用 `panelCompactToolbar = true`（全控件统一 `28pt` 高），图标按钮全部改用 Ghost 风格且 `spacing: 4` 分组，加 `1×16` 分隔线；`Back to Latest` 图标统一为 `arrow.left.to.line`；工具条最大宽度受视口约束 `maxWidth: viewportWidth - 32`，在 1280pt 窄屏上自动将次要操作折叠进 `⋯` 菜单，绝不溢出屏幕边缘！
- **物理挂件与收藏夹色带零冲突**：
  - 晾衣架卡片顶部中央被 5 套物理挂件占用（宽约 20–36pt，高 `0–14pt`），将晾衣架形态下的 `GroupMembershipStripe` 改为 **左下/右下或双侧肩部色点（距顶 6pt、距左右各 12pt，避开中央 44pt 挂件区）**，或放在卡片底部边框上方 2pt 水平细条——彻底消除挂件压断色带。
- **自定义背景图可读性保底**：
  - 调整 `PanelBackdropPolicy.scrimOpacity` 浅色公式从 `0.90 - t * 0.42`（下限 0.48）收紧为 **`0.94 - t * 0.24`（默认 0.45 强度时 0.83，最透下限 0.70）**，暗色从 `0.88 - t * 0.44` 收紧为 **`0.92 - t * 0.26`（默认 0.80，下限 0.66）**，让用户欣赏自定义壁纸的同时绝不牺牲 13pt 正文可读性。
- **修复两个显性 Bug**：
  - `MultiSelectCheckmark` 对勾改为 `PanelDesign.accentForeground`。
  - `ClotheslineEmptyCard` 改为 `Image(appSymbol: symbol, pointSize: 24)`（或 `AppIcon(..., size: .xl, style: .badge(PanelDesign.accent))`）。
  - `inspectorLayer` 改为 `PanelChromeShape(role: .panel)`。

#### 3. 菜单栏下拉 / 托盘紧凑面板重构（`MenuBarDropdownView` / `TrayWindow`）
- **统一外框几何与顶栏对齐**：
  - macOS 外框改用 `PanelChromeShape(role: .panel, corner: PanelDesign.popoverCorner)`（Standard 16 / Glass 20 / Cyber 12 / Pixel·Brutal 0）；内部卡片圆角严格 `tileCorner = popoverCorner - 8`（8 / 10 / 6 / 0）。
  - 搜索行统一高度：**搜索框 `28pt/epx` + 图标按钮 `28×28` Ghost 风格**，垂直中心严格对齐。
- **彻底重做 `FavoriteHistoryCard`（解决实景图 `preview-themes.png` 粗体墙痛点）**：
  - 正文字体由 `labelFont`（12pt Semibold）改为 **`font-body`（13pt Regular，`lineSpacing: 2.5`，`lineLimit(6)`）**，内边距由 `8pt` 提升至 **`10pt`**。
  - 若存在 `FolderDots`，放入卡片底部右侧与序号同行（`[1]  [⌘1]  [● ●]`），彻底消除右上角圆点盖字！
  - 卡片底色在面板底 `bgBase` 上用 `bgElevated`（而非 `bgHighlight`），Hover 切换 `bgHover`（彻底修复同色叠同色零反馈），选中用 `1.5pt Accent` 单层描边（移除双描边）。
  - 接入 `HistoryRecordColorInfo`，让收藏的颜色记录也呈现精美实色色块！
- **列表行去噪与双端收敛**：
  - macOS `textRow` / `allRow` 改用 `bodyFont`（13pt Regular）+ 统一内嵌 `1pt PanelDesign.divider`（含 `todoList` 移除外部 `Divider()` 防闪烁）。
  - Windows `TrayWindow` 图片页废除塞入 `164×164 HistoryCard` 的做法，对齐 macOS 改为纯净 **1:1 圆角缩略图格 + 右上角独立半透明胶囊底 `FolderDots`**；补齐空状态图标居中构图、自定义胶囊待办输入框、2 列二维码网格，以及补全 3 处缺失的 `L(zh, en)` 双语包装。

#### 4. 收藏夹气泡、编辑器、检查器与删除确认框
- **删除确认框（`HistoryDeleteConfirmationDialog` / `DeleteConfirmationView`）**：
  - macOS 外框改用 `PanelChromeShape(role: .panel, corner: PanelDesign.popoverCorner)`，按钮改用 `PanelChromeShape(role: .control)`，尺寸双端统一为 **宽 `68` × 高 `28`**；主删除按钮用 `danger` 底 + **`dangerForeground`** 文字，复选框对勾用 **`accentForeground`**，底部键盘提示改用 `textMuted`（`10pt`）。
- **收藏夹网格气泡（`FolderGridPopover` / `FolderGridWindow`）**：
  - 气泡外圆角 `popoverCorner`（16/20/12/0）> 内部 `FolderTile` 圆角 `tileCorner`（8/10/6/0），满足同心嵌套！
  - macOS 气泡顶栏 4 个操作按钮升级为 `24×24` Ghost 图标按钮（补足点击热区与 Hover 态，与 Windows `SmallHeaderIcon` 对齐）。
  - 瓷砖内文字全部提至 `10pt` 以上（正文 11pt、时间/域名 10pt）。
- **检查器与收藏夹编辑器（`HistoryInspectorPanel` / `GroupEditorPanel`）**：
  - 内部输入槽统一封装为 `PanelTextInputChrome`（`PanelChromeShape(role: .control)` + `fieldFill` + 聚焦 `accent@0.75` 描边），取代原生 `.roundedBorder`，并使内圆角严格小于外层卡片圆角。

#### 5. 跨设备同步界面（`DeviceBar` / `Incoming` / `Outgoing` / `SyncHUD`）
- **修复 `IncomingCard` 可读性（解决 `preview-sync.png` 暗淡失效）**：
  - 头部状态（`正在接收`）改用 `textSecondary`（12pt SemiBold）或 `accent` 弱强调；时间改用 `textMuted`（10pt）；中间文件名保持 `textPrimary`（12pt Medium）；底部来源改用 `textMuted`（10pt，彻底弃用 `textDim`）；锁图标用 `textSecondary`。
- **修复 `DeviceBar` 送达/失败图标前景色**：
  - 成功实心底色采用 `success` + `successForeground`（或统一采用深语义色配白勾），失败采用 `danger` + `dangerForeground`，确保所有 9 套配色对比度 ≥ 5.0:1！
  - `.tiles` 提示字号由 `9.5pt` 统一为 `10pt`。
  - `DeviceBarView` 底板与 `OutgoingBadge` 改用 `PanelChromeShape` 与 `PanelSurfaceFill`，让 Pixel / Brutalism / Glass 保持全链路形态一致。

---

### 4.3 macOS 与 Windows 双端协同策略

1. **单一事实来源（Design Token SSOT）**：
   - 建议在仓库根（如 `docs/design-tokens.json` 或由 `PastePlusCore` 共享常量）维护一套机器可读的 Token 真源（9 套配色 Hex、圆角表、字号表、间距表、动效时长表），双端单元测试自动校验 `PanelDesign.swift` 与 `Palette.cs` 无色值/圆角/命名漂移，并同步刷新 `windows/DESIGN.md`。
2. **「强一致层」vs「原生适配层」明确切分**：
   - **强一致（1:1 对齐）**：5 形态 × 9 配色命名与色板（WCAG AA 达标）、字号语义阶梯（≥10pt）、4pt 间距网格、卡片 176×176 与晾衣架几何常量、顶栏统一 28pt 控件高度与 Ghost 图标语汇、选中框线宽（1.5 / 2.0）、双语文案与空状态构图。
   - **原生适配（尊重 OS 基因）**：
     - 材质层：macOS 26 走 `NSGlassEffectView` / `.glassEffect`（macOS 14/15 降级 `NSVisualEffectView`）；Windows 11 走 `DesktopAcrylicBackdrop`（无原生亚克力时降级校准磨砂渐变），但两者在 `bgBase/bgElevated/bgHighlight` 静态明度台阶上保持视觉一致。
     - 窗口圆角：macOS 无边框面板使用完整连续曲率 `panelCorner / popoverCorner`；Windows 普通窗口与 DWM `8px` 协同，不画大于系统裁切的冲突外描边。
     - 字体与交互：macOS `SF Pro + PingFang SC`、⌘ 符号与菜单栏习惯；Windows `Segoe UI Variable + 微软雅黑`、Ctrl/Alt/Shift 与托盘/右键习惯；中文字重在 Windows 上重点靠色彩明度区分而非 Medium/Regular 差异。

---

## 五、提交给 Carbon 与 Opus 共同讨论的 6 个核心开放争议点

以下 6 个架构级设计权衡没有单一绝对答案，建议三方（Neon / Carbon / Opus）共同辩论并由 Lead 拍板定案，作为 Phase 2 实施的统一宪章：

### 争议点 1：全局最小字号底线设为 `10pt` 还是硬切 `11pt`？
- **选项 A（10pt 底线，仅限非主文元数据）**：卡片时间、底部来源/字数、格式徽标、收藏夹拼贴文本维持 `10pt`，正文 `13pt`、标题 `12pt`、说明 `11pt`。优点：在 176×176 小方卡和 108×112 收藏夹瓷砖内无需大改卡片宽度就能放下「来源应用 + 字符数」和「文件类型 + 大小 + 时间」。
- **选项 B（激进 11pt 底线，对齐 Apple HIG 关键数据建议 & Windows 中文清晰度）**：所有可见文字不低于 `11pt`，卡片尺寸微扩至 `192×184` 或精简底部元数据。优点：1080p 非 Retina Windows 屏中文清晰度质变；缺点：同屏可见卡片数减少约 8%–10%。
- **Neon 初步倾向**：**选项 A**（10pt 绝对底线 + 全面消灭 8/9/9.5pt + 提亮 `textMuted` 对比度至 ≥ 5.5:1），兼顾高密度工具效率与清晰度。

### 争议点 2：同心圆角严格公式化 vs 现有 176×176 面板紧凑高度的权衡
- 按 Apple HIG 同心公式 $R_{\text{inner}} = R_{\text{outer}} - \text{padding}$：标准卡片栏内部垂直留白 `12pt`、卡片圆角 `12pt`，严格同心需要 `panelCorner = 24pt`（Glass 卡片 `14pt` → 面板 `26pt`，恰好吻合 macOS 26 Tahoe 工具栏窗口 26pt！）。
- **分歧点**：
  - 方案 1：抬高面板外圆角至 `Standard 20 / Glass 24`，卡片统一 `12 / 14`，气泡 `16 / 20` 匹配内瓷砖 `8 / 10`（近似同心，视觉圆润现代）。
  - 方案 2：把卡片栏垂直留白收紧到 `8pt`，面板外圆角 `18 / 22`、卡片 `10 / 14`（严格数学同心，面板更矮 8pt，但底部阴影余量变小）。
- **Neon 初步倾向**：**方案 1**（大面板外框放宽至 20/24 顺应 macOS 26 Tahoe 审美，气泡与小瓷砖严格执行 $R_{\text{inner}} = R_{\text{outer}} - 8$）。

### 争议点 3：5 套主题形态中，个性主题（Brutalism / Pixel / Cyberpunk）的「差异化边界 vs 实用性底盘」
- 目前 `Brutalism` 为了追求激进海报风格，硬编码 `Impact` 与 `Menlo`，导致中文界面字体割裂；`Cyberpunk` 标题 `.italic()` 导致中英斜直不一；`Pixel` 按钮按下做 `2px` 垂直位移且全部等宽字体占用宽度更大。
- **需要共同拍板**：个性主题是否必须受制于「统一可读性宪章」——即 **100% 强制 WCAG AA ≥ 4.5:1、禁止使用无中文字形的西文字体、禁止破坏统一控件高度与点击热区**，只在几何轮廓、边框语言、色彩氛围与晾衣架物理挂件上释放极致个性？
- **Neon 初步倾向**：**强烈主张「可读性底盘不可妥协，个性全量释放于几何/材质/色彩/物理挂件」**。

### 争议点 4：标准历史面板 & 晾衣架顶栏减负幅度——macOS 向 Windows 收敛到什么程度？
- 当前 macOS 卡片栏顶栏右侧有 10 个按钮（`Todo / Star / Pin / QR / Folder / ⋯ | Multi / Delete / Settings / Close`），Windows 仅有 5 个（`Folder | Multi / Delete / Settings / Close`）。
- **三种收敛方案**：
  - **方案 A（极致精简，对齐 Windows）**：顶栏只放面板级操作 + `Folder` + `⋯`（转待办/星标/贴图/二维码全走快捷键、右键或 `⋯` 菜单）。视觉最干净，但降低了鼠标党发现「贴图/转待办」功能的可见度。
  - **方案 B（高频 2 键保留 + Ghost 无框化）**：保留最高频的 `Star`、`Pin`、`Folder` + `⋯`（将低频 `Todo`/`QR` 收进 `⋯`），全部改用无框 Ghost 图标，视觉噪声骤降 70% 且不牺牲核心功能曝光。
  - **方案 C（悬浮单卡微操作）**：顶栏彻底精简，将 `Star / Pin` 改为卡片右上角 Hover 浮现的轻量快捷按钮。
- **Neon 初步倾向**：**方案 B**（Ghost 化后视觉极轻，同时保留 PastePlus 招牌“贴图/收藏”的一键触达，并同步推广至 Windows 保持双端功能发现一致）。

### 争议点 5：菜单栏下拉 / 托盘紧凑面板「收藏」页形态——统一瀑布流还是统一列表？
- macOS `MenuBarDropdownView` 的「收藏」页采用 **2 列瀑布流卡片**（视觉生动，但修复字重后单卡高度仍参差不齐，且 320pt 宽下每列仅 ~148pt，中文每行仅 10–11 字）；Windows `TrayWindow` 采用 **全宽单列卡片行**（每行可展示完整两行预览，阅读效率高但视觉较平淡）。
- **需要共同拍板**：双端是统一采用「精修后的 2 列瀑布流（适度加宽面板至 340–360pt，改 13pt Regular 正文）」还是「统一采用高密度 2 行预览列表（类似 Raycast Clipboard History）」或允许按卡片内容自动切换？
- **Neon 初步倾向**：建议将 macOS 下拉面板微扩至 **`348pt`**（向 Windows 360px 靠拢），精修 2 列收藏卡（Regular 12.5/13pt 正文 + 底部元数据不重叠），或提供列表/网格一致规范——期待 Carbon 和 Opus 从交互效率与工程成本角度补充意见。

### 争议点 6：深色模式删除确认主按钮——`dangerForeground` 深字压亮红 vs 新增 `dangerFill` 深红压白字？
- 数学证明在深色背景（`#131924`）上，单一红色无法同时对深底和白字都 ≥ 4.5:1。
- **方案 A（新增 `dangerForeground` / `successForeground`）**：保留各主题现有鲜活的暗色 `danger`（如 `#FF7A90`）与 `success`（`#73D5A2`），在实心按钮/徽标上配深色文字 `#101624`（实算 6.0–12.7:1）。优点：Token 最少、与 `accentForeground` 机制完全一致；缺点：部分用户习惯“危险红按钮一定是红底白字”。
- **方案 B（新增 `dangerFill` 实心按钮专用深红 `#C92A47` + 白字，`danger` 专供文字/图标）**：符合 Apple HIG / Linear 深色模式危险按钮惯例（深红底 + 纯白字 5.4:1，错误文字用亮红 `#FF7A90` 7.0:1）。
- **Neon 初步倾向**：**删除确认主按钮采用方案 B（`dangerFill` 深红 + 白字，最符合桌面肌肉记忆），同时保留 `successForeground` 给设备栏绿底对勾**；或统一由 Token 层抽象 `SemanticButtonTone(fill, foreground)` 一次解决全部实心语义按钮对比度问题。
