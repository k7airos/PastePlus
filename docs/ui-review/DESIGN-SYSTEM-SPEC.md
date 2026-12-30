# PastePlus Design System 2.0 — 量化视觉与交互总规范（SSOT）

> **状态**：已达成三模型共识（Gemini Neon xhigh / Gemini Carbon high / Opus 5.6 high）  
> **适用范围**：macOS（Swift 6 / SwiftUI / AppKit）与 Windows（C# / .NET 10 / WinUI 3 Native AOT）全量界面  
> **机读真源**：[`docs/design-tokens.json`](../design-tokens.json)（双端单元测试强校验，禁止手动漂移）  
> **基准换算**：`1 pt (macOS) = 1 epx (Windows)`，除非规范显式标注平台硬件适配例外（如 Win11 DWM `8epx` 系统裁切）。

---

## 1. 空间网格与布局体系（Spacing & Layout Grid）

### 1.1 基础间距刻度（严格 `4 pt/epx` 基准网格）

| Token | 数值 | 适用场景 |
| :--- | ---: | :--- |
| `space.xs` (`space-1`) | `4` | 图标与紧凑文字、徽标内边距、列表微距、筛选胶囊间距 |
| `space.sm` (`space-2`) | `8` | 顶栏控件之间、卡片头部元素间距、双列网格列距、`GroupHeader ↔ Card ↔ Footnote` 间距 |
| `space.md` (`space-3`) | `12` | 卡片内边距、卡片间距、面板垂直留白、气泡与弹窗内边距 |
| `space.lg` (`space-4`) | `16` | **设置分组卡片内全量行/分隔线水平内边距（零例外）**、对话框内边距、面板水平安全边距 |
| `space.xl` (`space-5`) | `20` | 历史卡片行首尾水平留白、设置分组间距、设置页大标题下边距 |
| `space.2xl` (`space-6`) | `24` | 设置页面内容区上/左/右外边距（底边距 `28`） |

### 1.2 全应用统一控件高度阶梯（消灭 24/26/29/34 等杂散值）

| 高度档位 Token | 数值 | 适用控件与宿主容器 |
| :--- | ---: | :--- |
| **`hitTargetMicro`** | **`≥ 24 × 24`** | **全仓最小独立点击热区硬底线**：搜索清空 `×`、横幅关闭 `✕`、AI 徽章停止 `✕`、设置 `?` 帮助钮、收藏夹气泡头小图标、步进器 `−/+`、长截图取消 `✕`、截图第二行滑块/胶囊/Win色板热区（mac 色板热区 `≥ 20×20`，中心距 `≥ 24`） |
| **`controlHeightCompact`** | **`28`** | 双端 `44` 高面板顶栏全元素（搜索框、筛选胶囊、状态胶囊、收集胶囊、Ghost 图标 `28×28`）、托盘搜索行与图标、分段选择器外框（内滑块 `24`）、截图主工具栏（`28×28`）与第二行属性栏（`28`）、`PanelConfirmationDialog` 按钮（`minWidth: 68, height: 28`） |
| **`controlHeightStandard`** | **`30`** | 设置表单右侧全部控件槽（`PanelTextField`、`PanelMenuPicker`、`HotKeyRecorder`、`SettingsNumericControl`、滑块行按钮）及拼图 `52` 高顶栏主按钮 |
| **`controlHeightProminent`** | **`32`** | 设置侧栏置顶搜索框、侧栏导航项 `MinHeight`、页面主 CTA 按钮、Windows 晾衣架收起态胶囊外高 |

---

## 2. 排版与字号体系（Pure-Integer Typography）

**绝对红线**：
1. 全仓禁止一切 `< 10` 字号与 `.5` 半像素字号（彻底清除 `7.5 / 8 / 8.5 / 9 / 9.5 / 10.5 / 11.5 / 12.5 / 13.5`）。
2. **`Brutalism` 严禁硬编码 `Impact` / `Menlo`**（无中文字形），改用系统 `.black`（macOS）/ `Bold`（Windows）标题 + 系统正文字体；**`Cyberpunk` 严禁对标题施加 `.italic()`**（避免英斜中直）。
3. 禁止对中文文本施加负字距（negative tracking）；所有计数器、滑块读数、快捷键、尺寸、计时器强制开启 **`monospacedDigit()` / `Tabular`**。

| Token | 字号 | 行高 / 行距 | 字重（macOS / Windows） | 精确职责范围 |
| :--- | ---: | :--- | :--- | :--- |
| `font.pageTitle` | **`22`** | `28` | `SemiBold` / `SemiBold`（Brutal: `Black` / `Bold`） | 设置页顶部一级大标题 |
| `font.sectionTitle` | **`14`** | `20` | `SemiBold` / `SemiBold` | 确认框/弹窗主标题、空状态标题、引导卡主标题、概览数字 |
| `font.body` | **`13`** | 正文 `19`（mac `lineSpacing: 2.5`）；行标题 `18` | 正文 `Regular`；设置行主标题 mac `Medium` / Win `Regular + TextPrimary` | 历史/晾衣架/托盘多行预览正文、搜索输入、侧栏导航项（选中 `SemiBold`）、设置行主标题 |
| `font.label` | **`12`** | `16` | 控件/组头 `SemiBold`；**说明 `Regular`** | 按钮文字、筛选胶囊、状态胶囊、卡片类型头、设置分组头（`TextSecondary`）；**设置行说明 `detail` 与组底 `Footnote` 统一 `12 / 16 Regular TextMuted`** |
| `font.caption` | **`11`** | `15`（表单 `16`） | `Medium` / `Regular` | 截图第二行参数标签与数值、分段选择器选项、弹窗字段标签、文件卡文件名、链接域名、`SyncHUD` 详情 |
| `font.mono` | **`11`** | `15` | `Medium Monospaced` | 快捷键标签、版本号、滑块读数、录屏/长截图计时与像素尺寸 |
| `font.micro` | **`10`** | `14` | `Medium` / `Medium` | **全局绝对下限**：`BETA` / `NEW` / `⌘1` 微徽章、卡片时间、卡片底部来源与长度、格式角标、`+N` 计数、设备栏小提示（**必须用 `TextMuted`，严禁 `TextDim`**） |

---

## 3. 色彩系统与 9 套配色 WCAG AA 终版（Color Tokens）

### 3.1 语义前景色与实底色铁律
- **新增 3 个强制语义令牌**：`dangerFill`、`dangerForeground`（恒为 `#FFFFFF`）、`successForeground`（与现有 `accentForeground` 对称）。
- **零硬编码白字铁律**：禁止任何视图写死 `Color.white` 压 `accent` / `danger` / `success`（复选框对勾用 `accentForeground`、删除主按钮用 `dangerFill + dangerForeground`、送达成功徽标用 `success + successForeground`、Windows 开启态 `ToggleSwitchKnobFillOn` 绑定 `AccentForeground`）。
- **`textDim` 使用禁令**：仅允许用于纯装饰图标与禁用占位，**严禁用于承载信息的可读文字**（时间、来源、键盘提示一律用 `textMuted`）。
- **选中态胶囊文字铁律**：凡底色为 `Accent@0.12–0.14` 的选中态胶囊/选项，图标用 `accent`，**文字一律用 `textPrimary SemiBold`**（避免浅色主题下彩字压彩底回落至 `3.7–4.0:1`）。
- **语义色胶囊底铁律**：承载 `danger` / `success` / `warning` 文字的胶囊底采用 `该语义色 @ 0.10` 叠于 `bgElevated`，文字对合成底必须 `≥ 4.5:1`；`accent` 胶囊不论底色透明度，文字一律用 `textPrimary`（`sakura` / `glassLight` 的 `accent` 文字在 `@0.10` 底上只有 `4.28` / `4.48`）。
- **实底按钮叠色铁律**：Hover / Pressed 叠「前景反色」——浅色前景叠黑、深色前景叠白，保证交互时文字对比度只升不降（禁止叠前景色本身）。
- **液态玻璃主按钮（macOS 26+）**：窗口不是键盘焦点窗口时，系统会抽掉玻璃染色，主按钮必须改用 `accent` 实色填充；只有焦点窗口才用带染色的玻璃。验收时聚焦与失焦两种状态都要看。

### 3.2 全 9 套配色终版 Hex 矩阵（90/90 项 Python WCAG 2.1 验证 100% 达标）

| 配色 ID | 统一双语名 | `bgBase` / `bgElevated` / `bgHighlight` / `bgHover` | `textPrimary` / `textSecondary` / `textMuted` / `textDim` | `accent` (`accentFg`) · `danger` · `dangerFill` (`#FFF`) · `success` (`successFg`) |
| :--- | :--- | :--- | :--- | :--- |
| **`ink`** | 暗夜墨色 / Midnight Ink | `#0B0E14` / `#131924` / `#1C2434` / `#253044` | `#EEF2F8` / `#C7D0DF` / `#94A3B8` / `#738096` | `#BB9AF7` (`#101624`) · `#FF7A90` · `#D6304F` · `#73D5A2` (`#0A1C14`) |
| **`paper`** | 晨雾微光 / Morning Paper | `#F0F3F7` / `#FFFFFF` / `#E8EDF4` / `#DCE3EE` | `#1B2430` / `#3A4656` / `#546275` / `#768396` | `#4C62CC` (`#FFFFFF`) · `#BF3956` · `#BF3956` · `#1F7A54` (`#FFFFFF`) |
| **`sakura`** | 绯樱和纸 / Sakura Paper | `#FDF2F6` / `#FFFFFF` / `#FBE6EE` / `#F5D8E4` | `#2E2429` / `#56474F` / `#66565F` / `#8A7882` | `#C73A6D` (`#FFFFFF`) · `#C42F47` · `#C42F47` · `#1C7B58` (`#FFFFFF`) |
| **`glassLight`** | 冰蓝流光 / Frosted Ice | `#F3F6FA` / `#FFF@0.88` / `#E8EEF5@0.76` / `#DCE4F0@0.88` | `#111A26` / `#344152` / `#515F71` / `#738092` | `#006AD6` (`#FFFFFF`) · `#C9264B` · `#C9264B` · `#147A54` (`#FFFFFF`) |
| **`glassDark`** | 曜石流光 / Obsidian Glass | `#0E1218` / `#1A202B@0.78` / `#242C3A@0.72` / `#2E3747@0.80` | `#EEF3FA` / `#C3CCD9` / `#9AA6B8` / `#748094` | `#3EA6FF` (`#081320`) · `#FF6B8B` · `#D6304F` · `#4ADE9B` (`#081D14`) |
| **`cyberNight`** | 夜城霓虹 / Night City | `#08090B` / `#12161C` / `#1B222B` / `#252E38` | `#EAFBFF` / `#C3D4D9` / `#93A6AE` / `#6D7E86` | `#FCEE0A` (`#08090B`) · `#FF4769` · `#D62848` · `#34F5A4` (`#061912`) |
| **`pixelNight`** | 暗夜地牢 / Retro RPG | `#17182B` / `#262A43` / `#343B5A` / `#424E70` | `#FFF3C4` / `#D2D8CE` / `#B4C2DA` / `#7C8CA8` | `#FFD35A` (`#17182B`) · `#F47A88` · `#DA3351` · `#64C260` (`#101F12`) |
| **`brutalDark`** | 暗黑工业 / Carbon Signal | `#0A0A0A` / `#121212` / `#1A1A1A` / `#262626` | `#FFFFFF` / `#EDEDED` / `#B8B8B8` / `#8F8F8F` | `#F25C2A` (`#0A0A0A`) · `#FF4D6A` · `#D6304F` · `#2CE59B` (`#061A12`) |
| **`brutalLight`** | 报刊白纸 / Newsprint | `#F5F3EC` / `#FFFFFF` / `#EAE6DC` / `#DDD7C9` | `#0A0A0A` / `#1F1F1F` / `#4F4F4F` / `#707070` | `#C93218` (`#FFFFFF`) · `#C01C37` · `#C01C37` · `#0F7A53` (`#FFFFFF`) |

> `sakura` 其余语义色全部达标 AA：`accentSecondary #BA3D56`（5.40）、`warning #965E08`（5.38）、`kindText #2F66B0`（5.76）、`kindLink #6A4CB8`（6.29）、`kindImage #1B7B6F`（5.11）、`qrTint #C73A6D`（4.94）。  
> **`warning` 九套终值（双端统一）**：`ink` `#F5C76A` · `paper` `#965E08` · `sakura` `#965E08` · `glassLight` `#9A5E00` · `glassDark` `#FBBF49` · `cyberNight` `#FCEE0A` · `pixelNight` `#F29B42` · `brutalDark` `#F5A623` · `brutalLight` `#A95600`；文字对自身 `@0.10` 胶囊底全部 `≥ 4.5:1`。  
> 暗色 `dangerFill` 按钮可附 `1px danger@0.65` 内高光描边，确保深色面板下边界锐利。

---

## 4. 同心圆角、两级选中描边与 Windows DWM 协调

### 4.1 5 套形态同心圆角表（$R_{\text{inner}} = \max(0, R_{\text{outer}} - \text{inset})$）

| 圆角 Token | `Standard` | `Glass` | `Cyberpunk` (切角) | `Pixel` | `Brutalism` | 说明 |
| :--- | ---: | ---: | ---: | ---: | ---: | :--- |
| `panelCorner` | `20` | `24` | `14` | `0` | `0` | 大面板（卡片栏、晾衣架浮层、检查器壳） |
| `popoverCorner` | `16` | `20` | `12` | `0` | `0` | 菜单栏下拉、收藏夹气泡、`PanelConfirmationDialog` |
| `cardCorner` / `hangingCardCorner` | `12` | `14` | `8` | `0` | `0` | 标准历史卡、晾衣架挂卡、设置分组卡、提示条、`SyncHUD` |
| `tileCorner` | `8` | `10` | `6` | `0` | `0` | 托盘小卡、收藏夹瓷砖（严格 `popoverCorner - 8`） |
| `controlCorner` | `8` | `10` | `6` | `0` | `0` | 按钮、输入框、分段外框、下拉框 |
| `segmentedThumbCorner` | `6` | `8` | `4` | `0` | `0` | `max(0, controlCorner - 2)` |
| `themePreviewCorner` | `4` | `6` | `2` | `0` | `0` | `max(0, cardCorner - 8)` |
| `mediaCorner` | `6` | `6` | `4` | `0` | `0` | 卡片内图片、拼贴格、格式徽标 |
| `pillCorner` | `Capsule` | `Capsule` | `6` | `0` | `0` | 搜索框、筛选胶囊、状态胶囊 |
| `selectionBorderWidth` | `1.5` | `1.5` | `1.5` | `2.0` | `2.0` | 双端统一（macOS 取消固定 `2pt`） |

### 4.2 Windows 11 DWM 8epx 硬件对齐规则
- 新增 `WindowHelper.SetCornerPreference(hwnd, rounded: palette.PanelCorner > 0)`，确保 `Pixel`/`Brutalism` 真正切换 `DWMWCP_DONOTROUND`（0px 直角）。
- 挂载系统 `DesktopAcrylicBackdrop` 的非透明弹出窗口（`TrayWindow`、`FolderGridWindow`、卡片栏 `HistoryWindow`）：新增 `WindowOuterCorner = palette.PanelCorner > 0 ? 8 : 0`，最外层贴边描边锁定 `WindowOuterCorner`（`8/0`），消除 `16/20px` 内描边与 `8px` DWM 硬件裁切的双角伪影；透明分层窗口（`Clothesline`、`SyncHudWindow`、截图浮层）与窗口内遮罩弹窗（`PanelConfirmationView`）及 macOS 全部窗口完整使用 4.1 表。

### 4.3 两级选中描边契约（WCAG 1.4.11 全线 ≥ 3.17:1）
- **Tier A（小控件、设置单选主题卡、晾衣架挂卡）**：`Accent@0.14` 叠底 + **`selectionBorderWidth` `Accent@1.0`** 实色全框。
- **Tier B（带 `3px Accent@1.0` 左轨的内容大卡：标准历史卡、托盘收藏卡）**：**保持 `BgElevated` 表面底色**（可叠极轻 `Accent@0.05` 柔光，严禁在浅色模式替换成更暗的半透明色）+ **`selectionBorderWidth` `Accent@0.80`** 外框（9 配色最低 `3.35:1` ✅）+ 左侧 **`3px Accent@1.0` `PanelAccentRail`**。

---

## 5. 统一六态视觉配方、焦点环与动效规范

### 5.1 六态合成优先级与配方
优先级：`Disabled > Loading > Pressed > Focus (独立外环) > Hover > Selected > Rest`。

| 状态 | 中性控件 | Ghost 顶栏图标 | 已选中控件 | 主提交按钮（Primary CTA，同浮层最多 1 颗） | 形变 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Rest** | `BgHighlight` + `1px Border` | 透明底 + 0 描边 + `TextSecondary` | `Accent@0.14` + `1.5px Accent@1.0` | `Accent@1.0` + `AccentForeground`（危险：`DangerFill + #FFF`） | `1.0` |
| **Hover** | 叠 `TextPrimary@0.08` + 边 `Accent@0.48` | `BgHover` 底 + `TextPrimary` | 叠 `Accent@0.08` + 实色边 | 叠「前景反色」`@0.08` | `1.0`（禁位移） |
| **Pressed** | 叠 `Accent@0.20` + 边 `Accent@0.64` | `PressedFill` + `TextPrimary` | 叠 `Accent@0.14` | 叠「前景反色」`@0.14` | 图标 `0.94` / 胶囊 `0.98`（Pixel/Brutal 禁缩放改硬影收拢） |
| **Focus** | **`1px BgBase` 隔离缝 + `2px Accent@1.0` 外环** | 同左 | 同左 | 同左 | 仅键盘焦点可见；输入框改内聚 `1.5px Accent@1.0`；卡片流用 Selected 代焦点 |
| **Disabled** | **全局统一 `Opacity = 0.40`**，彻底屏蔽 Hover/Press/手型光标 | 同左 | 同左 | 同左 | `1.0` |
| **Loading** | 锁宽高防抖动，图标换 `12px` 旋转环，禁重复点击 | 同左 | 同左 | 同左 | `1.0` |

> **WinUI 焦点环像素同构**：`ApplySystemControlTheme` 统一覆写 `FocusVisualPrimaryBrush = Accent (2)`、`FocusVisualSecondaryBrush = BgBase (1)`、`FocusVisualMargin = -3`，与 macOS `1px` 缝 + `2px` 外环 100% 等价。Windows 13 类 `Border + Tapped` 伪按钮全量迁移至基于真实 WinUI `Button` 的 `InteractiveSurfaceButton`。

### 5.2 Motion Token 与减弱动态效果（Reduce Motion）六条铁律

| Token | 时长 | 曲线 | 适用场景 |
| :--- | ---: | :--- | :--- |
| `motion.press` | `80 ms` | `(0, 0, 0, 1)` | 按下缩放与按压着色 |
| `motion.hover` | `120 ms` | `(0, 0, 0, 1)` | 悬停底色/描边与焦点环 |
| `motion.select` | `180 ms` | `(0.2, 0, 0, 1)` | 分段滑块、筛选胶囊选中 |
| `motion.popover.in / out` | `160 ms / 100 ms` | 入 `(0,0,0,1)` / 出 **`(0.3,0,1,1)`** | Tooltip、浮层弹窗、AI 气泡（加速退场） |
| `motion.panel.in / out` | `160 ms / 125 ms` | 入 `(0.32,0.72,0,1)` / 出 **`(0.3,0,1,1)`** | 历史抽屉、晾衣架、下拉面板 |
| `motion.dragReturn` | `240 ms` | `(0.2, 0, 0, 1)` | 拖拽取消飞回 |

- **Reduce Motion 六铁律**：① 零空间位移/缩放/弹跳/流光旋转；② 仅留瞬时或 `≤100ms` 纯淡入；③ 保留跟手拖拽，取消松手惯性；④ 业务回调不依赖动画完成；⑤ **运行期实时读取**（Windows 清除全部 5 处 `static/readonly AnimationsEnabled` 缓存，统一走 `Motion.AnimationsEnabled` 实时属性）；⑥ 禁止视图层绕过门面裸挂 `ScalarTransition` / `.animation()`。

---

## 6. 核心界面逐模块量化规格

### 6.1 主历史面板、晾衣架、托盘、收藏夹与同步
- **标准历史 `44` 顶栏**：全元素统一 **`28`** 高；左区 `[回到最新 Ghost]`（统一 `arrow.left.to.line`）+ `SearchField(28, 宽 200–240, 短占位)` + 筛选胶囊（`spacing: 4`）；右区采用 **方案 B 精炼 8 钮 Ghost 化**：`[星标] [贴图] [收藏夹] [⋯ 更多(待办/二维码/文本处理)] | 1×16 | [多选] [删除] [设置] [关闭]`。
- **历史卡片（`176×176`）**：正文 `13 Regular` + `lineSpacing: 2.5`（Win `LineHeight: 19`）；头部次要与底部元数据统一 **`10 Medium`**；macOS 文件卡片补齐 1–2 行 `11 Medium` 文件名；Windows 选中卡保持 `BgElevated` 不变暗；收藏夹顶部色带避让 2pt/1.5pt 选中边框与晾衣架中央物理挂件（晾衣架移至底沿或肩部避开中央 `44pt` 挂件区）。
- **记录预览窗（双端，三种历史形态与菜单栏／托盘下拉）**：全应用一个，没有标题栏、分隔线和外框底板，看起来像卡片放大了；圆角取当前主题的 `cardCorner`（Windows 无边框外窗贴合 `WindowOuterCorner`），描边 `borderSubtle`，与面板和屏幕边缘各留 `12`。
  - **位置**：贴边的面板放在让出来的一侧左右居中；跟随光标和菜单栏下拉放在左右较宽的一侧，与面板顶边对齐。窗口大小跟着内容变，靠面板的那条边不动，变形 `180ms`。打开时从面板方向滑出 `16` 并淡入 `160ms`，收起 `125ms` 退回；减弱动态效果时只淡入淡出。
  - **图片**：铺满整个窗口，不留边、不垫玻璃（透明图片后面垫 `bgElevated` 纯色）。小图放大到长边 `320`，最多 4 倍；窗口最小 `120×64`。缩放时窗口跟着变大变小，到边界后改为在窗口里移动。长截图按宽 `480–960` 铺满、从顶部看起。
  - **文字**：用面板同款底（`PanelBackdrop` 的 `elevated` 层），窗口按字数收缩，最宽 `728`（栏宽 `680` 加两侧 `24`）。正文 `14 / 22`，标题 `22 / 18 / 16 / 14 SemiBold`，代码 `13` 等宽。
  - **浮条**：说明 `11 Medium`、该类内容的操作和关闭按钮收在一枚胶囊里，底色与晾衣架工具条一致。鼠标在窗口里移动时出现，停 `1.6s` 收起；用按键缩放时亮 `1.2s`。放在靠面板的一边，窗口变大时按钮不移位；放不下时依次去掉说明和操作，矮于 `120` 的文字窗口只留关闭按钮。
  - 预览窗不拿键盘焦点，按键仍由面板处理。
- **卡片预览按钮（双端）**：鼠标停在记录卡片上时，右下角的字数换成 `24` 的眼睛按钮；多选时不出现。跟随光标和菜单栏／托盘下拉的行没有底栏，按钮带 `bgElevated` 实色底，浮在行的右边或格子的右下角。
- **多选勾选圈（macOS）**：直径 `18`，距卡片右缘 `12`；标准卡片距顶 `9`，晾衣架卡片距顶 `16`（`pegClearance`），与头部文字垂直居中；头部右侧让出 `直径 + 4`。标准卡片的收藏夹色带在勾选圈左侧 `6` 处收住，不从圈上穿过。
- **晾衣架**：收起态：Windows 纯文字胶囊高 `32`；macOS 含搜索框，与展开态同高 `40`（短占位不截断）；展开态 `28` 高控件 + 上下各 `6` 内边距 + Ghost 分组 + `maxWidth: viewportWidth - 32` 防 13" 屏溢出；修复多选对勾 `accentForeground`、空状态图标 `pointSize: 24`、检查器 `PanelChromeShape(role: .panel)`；自定义背景图 scrim 保底收紧为 **浅色 `0.94 - t*0.24`（默认 `0.83` / 下限 `0.70`）、暗色 `0.92 - t*0.26`（默认 `0.80` / 下限 `0.66`）**。
- **菜单栏下拉 / 托盘紧凑窗**：宽度双端 1:1 统一 **`360`**（`(360-16-8)/2 = 168` 整 8px 网格）；搜索行全元素 `28` 高对齐；「收藏」页上半区 2 列高 `56` 收藏夹瓷砖，下半区「全部收藏」**统一为单列高密双行等高卡（高 `64–72`、`13 Regular`、`BgElevated` 常态 + `BgHover` 悬停、颜色实块/右 `44×44` 缩略图、独立底栏 `[⌘1..9] [元数据] [● FolderDots]`）**；「图片」与「二维码」页双端统一 2 列纯净 `1:1`（`168×168`）缩略图格（Windows 废除塞 `HistoryCard`）；补全 Windows 缺失居中空状态与 3 处 `L(zh, en)`。
- **收藏夹网格与同步**：`FolderGridPopover` 外圆角 `popoverCorner` > 瓷砖 `tileCorner`，顶栏 4 钮升至 `24×24` Ghost 热区，文字全 `≥ 10`；`IncomingCard` 彻底弃用 `textDim`（标题 `textSecondary`、时间/来源 `textMuted`、文件名 `textPrimary`）；`DeviceBar` 送达/失败用 `successForeground` / `dangerForeground`、`.tiles` 提示升至 `10pt`、`OutgoingBadge` 与 `SyncHUD` 接入 `PanelChromeShape` 且失败色双端统一 `danger`。
- **设备栏 `DeviceBar`（双端）**：同一时刻只有一处亮着，不叠边框。
  - **底**：整排设备共用一块底，比设备外扩 `4`，设备自己不画框也没有阴影。盖在面板上时是 `bgHover` 叠在实色底上、不描边；晾衣架和收藏夹气泡后面是别的内容，才加 `1` 的 `hairline` 和阴影。
  - **图标**：设备色 `0.18` 的浅底，没有描边，没有状态点；收不到的去色，原因写在名字下面。
  - **亮着的那台**：整排只有一块高亮，换设备时滑过去。拖拽悬停和键盘选中是同一个样子，和选中的卡片一致：`accent` `0.14` 的底加一圈 `selectionBorderWidth` 的 `accent`。
  - **发出以后**：描边收掉，只留 `0.10` 的淡底，其余设备降到 `0.35`。发送中亮的是图标外的进度圈；送到和没送到时进度圈也收掉，只剩实底的对勾或叹号，淡底换成 `success` / `danger`。直角主题的进度圈也是直角。
  - **键盘打开时**：两台以上标数字，`10 Medium` 等宽，只写数字不套键帽；提示写「回车发送」，拖拽时写「松手发送」。
- **同步页一张图**：没连过和已经连上用同一张「我的电脑」图，概念只有「电脑」「线」「早早集市」三个。还没有别的电脑时，图下只有一个主按钮「连接另一台电脑」；流程的每一步（正在找、核对数字、连上了、没连上）都在图下原地换，不跳页。同一时刻只有一个主按钮。备用钥匙、用地址连接、自己的服务器和退出同步收在默认收起的「更多」里，开始同步后才出现；页尾一行「安全与隐私」始终在。「用自己的服务器」随时能点：正在用早早集市时，按「切换」会先确认，确认按钮用主色，不用删除那种红色。
- **连接前说清会共享什么**：核对数字、显示连接码、填连接码和同意新设备时，都写清「连上后，两边的全部电脑会互相看到，新复制的内容自动同步」，显示连接码时再提醒只用来连接自己的电脑；同步不用来给别人临时传文件；连上了的那一步再写怎么只传文件，「把这台电脑的复制发给其他设备」下面写关掉后怎么单独传。用说明文字色，不用警告色。
- **连不上时给下一步**：找不到、中断或有电脑一直离线时，写一句原因，紧跟一个能点的办法（「不在同一个 Wi-Fi」「再试一次」、点亮早早集市图标），不只报错。
- **早早集市图标 `SyncMarketStop`**：连线中段一个直径 `36` 的圆，里面只有 `15` 的店铺图标，**不写名字、数字和余量**，点开才看。底色不透明，再叠 `0.14` 的着色和 `1` 的描边：连着服务器时用 `accent`，待命时用 `textSecondary`，传得慢时用 `warning`。光标移上去和点开时填满颜色并放大到 `1.12`，按下缩到 `0.9`；正在连接时外圈转动。只有要人处理时（余量或天数不到 10%、到期、连不上）右上角才多一个 `9` 的 `warning` 点。对方离线时也留在线上；全部是直接连上的，就退到一边，和「添加电脑」对齐。还没开通而有电脑离线时是 `accent` 虚线圈，表示「用它就能连上」。
- **上网卡明细**：点图标弹出，宽 `280`（Windows `252`），是一张从出票口里挂下来的票，和购买页打出来的是同一张。出票口是高 `8` 的深色圆角条。上半截写卡名、余量（一行三列，小字 `11` 说明、大字 `15 Semibold` 数字，不画进度条，不到 10% 时换成警告色），一切正常时不写别的；下半截按位置分成几张撕条，中间是虚线，写「1 号机」「2 号机」，每条一格 `30`：自己的设备图标、别人的人像、空位是淡淡的电脑，超过 6 个位置就不分条。撕线两头各缺半个圆，最底下是锯齿。票下面一行写几台在用，右边是文字按钮「复制卡号」。
- **纸的颜色不跟主题**：票是实物，五种主题、深浅色下都是白纸黑字。纸 `#FFFDF8`、字 `#17131F`、次要的字 `#6D6777`、警告 `#B45309`、出票口 `#14091F`（双端 `SyncTicket`）。
- **票的动作**：只有刚开通、续费或换卡以后才打印一次，`1.7` 秒，一行一行地走，中间停两下；平时点开就是挂好的。正在添加电脑时不弹出来挡住下一步，只在图标下面露出一小截票，点开再打印。复制卡号后，下一个空位的那条翘起来，`1.5` 秒后放回去。系统减弱动态效果时，票直接出现，撕条不动。
- **明细里的操作**：最下面两个按钮一样宽、一样样式，占满一行，只有一个时独占一行。**填卡号时在原地换成另一页，卡片大小和按钮位置都不变**（平时那一页内容少时，也按填卡号那一页留好高度），只有「开通」用主按钮样式；错误写在输入框下，代替那句说明。已经在用买来的卡时，标题的位置换成两段选择「续费 / 换一张」，下面的说明跟着变；用的是试用，或者卡已经停用时没得选，仍是一行标题。停用的卡不显示余量和天数。
- **连线说明**：每台电脑名字下一个小标签写走的路（同一 Wi-Fi、Tailscale、早早集市），不再另列一段说明；传得慢时标签和图标变 `warning`，并写明慢在哪里。
- **开通与到期**：还没开通时最多两个按钮，主按钮只有一个（没用过是「免费试用」，用过是「我有上网卡」），输入框在原地展开；开通以后都在明细里操作。到期用平常的说明文字色，不用 `danger`，因为同一 Wi-Fi 下照常可用。错误写在输入框下，`11` 号 `danger`；等服务器回话时按钮上转圈，宽度不变。
- **核对数字与连接码**：6 位数字 `34 Semibold` 等宽；连接码 `24 Semibold` 等宽、可选中，右边是「复制」。
- **动效**：正在找时从本机图标荡开波纹；找到的电脑弹入；连上时连线从本机画到对方；内容经过早早集市时，图标跳一下并荡开一圈。系统减弱动态效果时直接显示结果。

### 6.2 设置窗口与独立工具工作台
- **设置窗口在鼠标所在的屏幕上打开**：窗口停在别的屏幕（包括已经开着）时移到这块屏幕中间，已经在这块屏幕上则保留用户摆好的位置。
- **设置窗口统一网格**：默认 `812 × 600`（最小 `700 × 460`）；侧栏宽 **`212`**（常态零边框、选中与悬停底色占满整行、搜索与导航高 `32`、`BETA (10)` 与告警圆点 `6×6` 并存、权限点用 `warning`）；阅读列 `MaxWidth = 600`（外边距 `24/24/24/28`）；分组间距 **`20`**；组头/卡片/脚注间距 **`8`**；**卡片内所有标准行、折叠头、规则行、标签排序行、高级抽屉、搜索行水平内边距 100% 强制统一 `16`**；垂直内边距 `10`，**单行 `MinHeight = 44`、双行 `56`**；行内 `detail ≤ 1 行`（`12/16 Regular TextMuted`）。
- **右侧三档对齐槽位（高度 `30`）**：
  - **紧凑槽 `124`**：短单位下拉、紧凑步进器；
  - **标准槽 `168`**：标准下拉、全部快捷键录制框 `HotKeyRecorder`（规则表内 `152`）、存储配额数字框；
  - **宽复合槽 `220`**：统一滑块（`136` 轨 + `8` + `44` 等宽读数 + `8` + `24` 重置 = `220`）、长名 AI 下拉、音效（`182` 下拉 + `8` + `30` 试听 = `220`）。
- **表单控件与交互**：清零全部 4 处违规 5 段 `SegmentedPicker`（严格 2–4 项）；落地 macOS `PanelTextField`（替换 15+ `.roundedBorder`）与 `PanelMenuPicker`（自绘 `30` 高外框 + 原生 `NSMenu`）；重写 Windows `HotKeyRecorder`（`168×30` 等宽 + 悬停清空 `×` + 框外横幅报错）；Windows 快速操作/快速预设压缩为紧凑 2 行组；设置搜索补 `↑/↓/Enter/Esc` 键盘选行并修复 Windows `Grid` 目标行高亮；macOS 外观页补 `104pt` 背景实时预览条、存储卡补第 4 列「收藏」。
- **设置页顶部的数据提示**：页标题下一条 `warning` 横幅，右边是 `hitTargetMicro` 的关闭按钮，关掉后有新的问题才会再出现。只有数据库损坏、已停止写入时不给关闭按钮：这时的修改都不会保存，要一直看得到。
- **两类窗口外壳契约**：
  - **速查抽屉 / 单例紧凑工具窗**：Windows `UtilitiesWindow` 单例化 + 最小 `560×420` + 顶栏 `Pin 📌` + 失焦自动隐藏（附子浮层/拖拽/已钉住 3 道豁免守卫）。
  - **重度工作区窗口（`Settings` / `Collage`）**：原生标题栏 + 根铺 `PanelBackdrop(level: .base)`，**严禁 `.premiumPanelBackground()` 圆角内裁切**；Windows `CollageWindow` 补最小 `940×600`、`ApplyLanguage()`、4 处 `L(zh, en)` 与 `Esc` 先取消槽位选中；Windows `TextResultDialog` 绑定 `RequestedTheme` 与 `ApplySystemControlTheme` 并将拥挤双排按钮收纳为清爽顶栏。

### 6.3 截图、录屏、长截图、钉图与 10 层 Esc 栈
- **截图第一行主工具栏（`28×28` 按钮，6 组 5 条 `1×16` 竖线，组内 `2` / 组间 `8+1+8`）**：
  `[标注 10 + 取色 1]` ｜ `[撤销 · 重做]` ｜ `[OCR · 翻译 · AI]` ｜ `[长截图 · 录屏]` ｜ `[外观与边框 · 保存 · 钉图 · 复制(唯一实底 CTA)]` ｜ `[取消 ✕]`
  - 「复制」为唯一实底 `Accent` 主提交钮，与「取消 ✕」净距 `17`，当前标注工具与弹窗入口一律走 Selected 配方（消灭“三颗实心蓝圆”）。
  - Windows 第一行第 5 组补齐 `260epx` 轻量「外观与边框」弹窗（收纳现有圆角/留白/阴影）。
- **截图第二行工具属性条（纯工具/标注属性，定高 `28`）**：
  - 字号 **`11`**（`monospacedDigit`，百分比槽宽 `≥ 34`）、色板视觉 `14×14` / 热区 mac `20×20` Win `24×24`、滑块轨高 `3` / 圆点 `12` / 热区高 `24`（支持方向键步进）、开关 `28×16`（热区 `24`）。
  - 退回 `Select` 且无选中标注，或展开录屏/OCR 子面板时**整条隐藏**。
  - 滑块（macOS）：圆点全程落在轨道内（行程 = 轨宽 − `12`），两端不超出轨道、不压住左侧读数；焦点环画在 `18` 高的内框外侧，不被 `28` 高胶囊裁掉；与按钮一致，仅在系统开启「键盘导航」时参与焦点。
- **高反差三明治选区框**：内 `1.5px Accent@1.0` + 外 `1px White@0.75` + 最外 `1px Black@0.55`（任意背景 `≥ 4.6:1`）；手柄热区 `≥ 20×20`；短边 `< 60` 隐中点手柄。
- **Tooltip 与浮层**：截图 `.screenSaver` 层全量纯图标控件走应用内 `ScreenshotToolbarTooltip`（`500ms` 首显 / `300ms` 宽限内 `100ms` 连切 / 键盘聚焦触发），禁原生 `.help()`；AI 悬停快捷气泡加 **`250ms`** 驻留延迟；录屏弹窗 `recordToggle` 加 `Spacer()` 双列右对齐（标题只画一次：自绘 `ToggleStyle` 不认 `labelsHidden()`，开关标题留空并用 `accessibilityLabel` 朗读）、废除 `"Sens."` 与 `"3-2-1"` 硬缩写、接入 `PanelChromeShape`；截图底部状态提示 `1.6s`（成功）/ `4.0s`（错误）自动淡出。
- **两级破坏性确认 & 10 层 Esc 栈**：
  - Level 1 可逆（单条删除 + Agent 清空对话）：零弹窗 + `5s` 撤销横幅（`⌘Z/Ctrl+Z`）；
  - Level 2 不可逆（清空历史、批量删除、移除同步设备、退出同步、删除 AI 服务）：统一窗口内非模态 **`PanelConfirmationDialog`（宽 `320`、按钮 `minWidth: 68 × 28`、`dangerFill + #FFFFFF`、默认焦点 `[取消]`、Focus Trap）**，彻底清零 `NSAlert.runModal()` 与 Win32 `MessageBox`；
  - 10 层 Esc：`0. IME hasMarkedText 绝对放行` → `1. Tooltip/气泡/菜单` → `2. 拖拽/画笔取消` → `2.5 PanelConfirmationDialog 遮罩` → `3. 停 AI 生成 / 关子面板` → `4. 结束文字编辑` → `5. 取消标注/槽位选中` → `6. 退回 Select 工具` → `7. 退气泡/多选/清搜索` → `8. 无标注直退` → **`9. 有标注双端原子写 CaptureMemory 秒退 + 2.5s 非抢焦提示条（附 [恢复编辑] 按钮）`**。
- **录屏 / 长截图 / 钉图安全与快捷键**：
  - 双端录屏与长截图 HUD 均不抢焦点、弹性宽度（`MinWidth 360, MaxWidth WorkArea - 48`）、仅标注真实全局生效的热键；录制 `≥ 1s` 触发取消/Esc 弹三选保护 `[继续录制(默认)] [停止并保存] [丢弃录像(dangerFill)]`；导出禁取消；macOS 保存框取消不删文件退回「未保存」态；
  - 钉图关闭钮强制绑定 `Tapped / PointerReleased`（WCAG 2.5.2 Level A），缩放 HUD 双端统一 `1600ms`，补方向键 `1px / Shift 10px` 微调、中键关闭与 macOS `⌘C / ⌘W`；截图双端对齐单键工具切换。

### 6.4 双语排版防溢出准则
1. 所有浮条弹性宽度，以英文 `1.5×` 长度预算，主按钮与取消按钮禁止截断；
2. 弹窗标签列自适应（`52–96`），废除 `"Sens."` / `"3-2-1"` 生硬缩写与 `< 0.9` 缩字兜底；
3. 100% 用户可见文本、报错与无障碍朗读标签经由 `L(zh, en)`。
