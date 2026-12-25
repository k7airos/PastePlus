# PastePlus 全量界面与交互设计深度评审报告（02 · 信息架构、设置系统与独立工具体验）

- **评审角色**：`ux-settings-auditor`（信息架构与设置 / 工具体验专家 · Gemini Carbon High）
- **工作区与分支**：`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`（`feat/ui-design-overhaul`）
- **评审阶段**：Phase 1（全量源码逐像素审查 + 大厂开放设计规范量化对标 + 可执行优化方案）
- **覆盖范围**：
  - **macOS 设置与引导/搜索（15 文件）**：`SettingsPanelView.swift`、`SettingsPanelView+General.swift`、`+Appearance.swift`、`+Shortcuts.swift`、`+HistoryStorage.swift`、`+Panels.swift`、`+Screenshot.swift`、`+Recording.swift`、`+Sync.swift`、`+Agents.swift`、`+System.swift`、`HistoryTabsSettingsView.swift`、`SettingsGuidanceComponents.swift`、`SettingsSearchCatalog.swift`、`KeyboardHandlingView.swift`（`ShortcutRecorderView`）
  - **Windows 设置与设计规范（19 文件）**：`SettingsWindow.cs`、`SettingsWindow.Agents.cs`、`.Backdrop.cs`、`.ClotheslineRail.cs`、`.Guidance.cs`、`.HistoryTabs.cs`、`.MarkdownExport.cs`、`.Ocr.cs`、`.Panels.cs`、`.QuickActions.cs`、`.QuickPresets.cs`、`.Recording.cs`、`.Search.cs`、`.Sound.cs`、`.Storage.cs`、`.Support.cs`、`.Sync.cs`、`HotKeyBox.cs`、`PastePlus.Core/Settings/SettingsSearchCatalog.cs`、`windows/DESIGN.md`
  - **双端独立工具、同步 HUD 与弹窗提示（14 文件）**：`TodoPanelView.swift`、`QRCodeListContent.swift`、`CollagePanelView.swift`、`SyncHUDController.swift`、`SyncDeviceMap.swift`、`NonModalAlert.swift`、`NonModalUpdateUserDriver.swift`；`UtilitiesWindow.cs`、`UtilityCards.cs`、`CollageWindow.cs`、`CollageWindow.Pager.cs`、`SyncHudWindow.cs`、`SyncDeviceMap.cs`、`TextResultDialog.cs`
  - **全局参照与视觉资产**：`PanelDesign.swift`、`PanelComponents.swift`、`FloatingPanelController.swift`、`AppDelegate.swift`、`Palette.cs`、`PanelControls.cs`、`App.cs`、`docs/assets/preview-*.png`

---

## 一、 外部大厂开放设计规范量化速查表（External Design Systems Benchmark）

> 以下所有数值均基于 Microsoft Fluent 2 / WinUI 3 官方规范与 Windows Community Toolkit (`SettingsCard` / `SettingsExpander`)、Apple Human Interface Guidelines (macOS 14–26 System Settings / `FormStyle.grouped`)、Vercel Geist Design System 与 Radix UI Themes 最新公开文档核验提取。

### 1.1 Microsoft Fluent 2 Design System（WinUI 3 / Windows 11 App Settings）

**出处**：[Fluent 2 Typography](https://fluent2.microsoft.design/typography/)、[Microsoft Learn — Guidelines for App Settings](https://learn.microsoft.com/en-us/windows/apps/design/app-settings/guidelines-for-app-settings)、[WinUI 3 Motion Timing & Easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing)、[CommunityToolkit.WinUI.Controls.SettingsCard](https://learn.microsoft.com/en-us/dotnet/api/communitytoolkit.winui.controls.settingscard)

#### （1）Fluent 2 Windows 字体阶梯（Type Ramp · `Segoe UI Variable`）

| 语义层级 (WinUI Style) | 字号 (epx) | 行高 (epx) | 行高比 | 字重 (Weight) | Optical Size 轴 (`opsz`) | 典型桌面端使用场景 |
| :--- | ---: | ---: | ---: | :--- | :--- | :--- |
| **Caption** (`CaptionTextBlockStyle`) | `12` | `16` | `1.33×` | Regular (`400`) | Small (`8 pt`) | 设置项辅助说明、脚注、徽章、时间戳（Fluent 2 Web 另设 `Caption 2 = 10/14` 为绝对极限底线） |
| **Body** (`BodyTextBlockStyle`) | `14` | `20` | `1.43×` | Regular (`400`) | Text (`10.5 pt`) | 标准正文、输入框文本、侧栏未选中导航项、下拉菜单项 |
| **Body Strong** (`BodyStrongTextBlockStyle`) | `14` | `20` | `1.43×` | SemiBold (`600`) | Text (`10.5 pt`) | `SettingsCard.Header`（设置行主标题）、分组小标题、侧栏选中项、按钮文案 |
| **Body Large** (`BodyLargeTextBlockStyle`) | `18` | `24` | `1.33×` | Regular (`400`) | Text (`10.5 pt`) | 引导卡导语、空状态副标题 |
| **Subtitle** (`SubtitleTextBlockStyle`) | `20` | `28` | `1.40×` | SemiBold (`600`) | Display (`36 pt`) | 对话框标题（`ContentDialog.Title`）、大分区标题（Web 另设 `Subtitle 2 = 16/22`） |
| **Title** (`TitleTextBlockStyle`) | `28` | `36` | `1.29×` | SemiBold (`600`) | Display (`36 pt`) | 设置页顶部一级大标题（Page Header）、存储用量等核心大数字 |
| **Title Large** (`TitleLargeTextBlockStyle`) | `40` | `52` | `1.30×` | SemiBold (`600`) | Display (`36 pt`) | 配对校验码等高聚焦展示数字 |
| **Display** (`DisplayTextBlockStyle`) | `68` | `92` | `1.35×` | SemiBold (`600`) | Display (`36 pt`) | 营销级超大英雄数字（桌面工具面板一般不使用） |

#### （2）4px / 8px 网格、控件尺寸、表面层次、焦点环与动效曲线

| 维度 | Fluent 2 / WinUI 3 官方规格 | 关键量化数值 | 设计意图与约束 |
| :--- | :--- | :--- | :--- |
| **空间网格** | `4 epx` 微距基准 + `8 epx` 结构网格 | `4 / 8 / 12 / 16 / 20 / 24 / 32 epx` | 所有控件尺寸、内边距与间距必须落在 `4 epx` 整数倍（微调文本基线允许 `2 epx`） |
| **标准交互控件高度** | `Button` / `TextBox` / `ComboBox` / `NumberBox` | 标准 `32 epx`；紧凑 `24 epx`；大号 `40 epx` | 水平内边距 `12 epx`，图标与文字间距 `8 epx`，最小点击热区 `≥ 32 × 32 epx`（紧凑图标下限 `24 × 24`） |
| **侧栏导航 (`NavigationView`)** | 展开态 / 紧凑态 / 导航项 | `OpenPaneLength = 320 epx`（紧凑设置窗常用 `220–260 epx`）；`CompactPaneLength = 48 epx`；项高 `36 epx`（含上下 `2 epx` 外边距占 `40 epx` 槽位）；左侧选中指示条 `3 × 16 epx`（圆角 `1.5 epx`）；图标 `16 epx` | 选中态以 `SubtleFillColorSecondaryBrush` + 左侧 `3 × 16` 强调色胶囊指示，常态零描边以降低视觉噪音 |
| **设置卡片 (`SettingsCard` / `SettingsExpander`)** | Windows 11 标准设置行与折叠组 | `MinHeight = 68 epx`（无说明单行约 `56 epx`）；`Padding = 16, 16, 16, 16`；左侧图标 `20 epx` + 右距 `16 epx`；标题与说明间距 `2–4 epx`；右侧控件区 `MinWidth = 120 epx`（推荐统一列宽 `160–200 epx`）；独立卡片间距 `4 epx`，`SettingsExpander` 子项间 `1 epx` 分隔线；分区间距 `24–28 epx`；内容区最大宽 `1000 epx`（外边距 `36 epx`，窄窗回落 `16–24 epx`） | 窄于自适应阈值时右侧控件自动折入标题下方（`WrapThreshold`），避免长说明与宽控件水平互挤 |
| **表面材质与层级 (Elevation & Materials)** | Base (`Mica`) → Content Layer → Card → Overlay (`Acrylic`) | 持久主窗/设置窗基底用 **Mica**（只采样桌面壁纸，低开销不透后方应用文字）；内容层叠 `LayerFillColorDefaultBrush`（亮 `White @ 50%` / 暗 `#3A3A3A @ 30%`）；卡片层 `CardBackgroundFillColorDefaultBrush` + `1 epx` `CardStrokeColorDefaultBrush`（亮 `Black @ 5.78%` / 暗 `Black @ 10%`）；瞬态浮层/菜单用 **Desktop Acrylic** + `ThemeShadow` | 严禁多层高透亚克力层层叠加导致文字对比度崩塌；非激活窗口自动平稳回退纯色底板 |
| **圆角体系** | `ControlCornerRadius` / `OverlayCornerRadius` | 页面内控件、输入框、导航项、`SettingsCard` 统一 `4 epx`；浮层、菜单、`Flyout`、`ContentDialog`、顶层窗口统一 `8 epx` | 嵌套圆角遵循 `R_inner = max(0, R_outer - Padding)`，严禁内外同半径造成拐角厚薄不均 |
| **键盘焦点框 (`FocusVisual`)** | 双层反差环（High-Visibility Reveal Focus） | `FocusVisualPrimaryThickness = 2 epx`（外环：主前景色或 `Accent`），`FocusVisualSecondaryThickness = 1 epx`（内环：反相高对比底色），`FocusVisualMargin = -3 epx`（浮于控件边界外 `3 epx`） | 双层环保证在任意同色系背景（如强调色主按钮）上依然满足 WCAG 2.1 非文本 `3:1` 对比度 |
| **动效时长与缓动曲线** | WinUI 3 `ControlFastOutSlowInKeySpline` & Fluent 2 Motion Tokens | 快速响应（悬停/按下/开关）`167 ms`（Web `100–150 ms`）；常规过渡（浮层/内容显隐）`250 ms`（Web `200–250 ms`）；结构展开（`SettingsExpander`/切页）`333 ms`（Web `300 ms`）。减速进入 `cubic-bezier(0.1, 0.9, 0.2, 1.0)`；加速退出 `cubic-bezier(0.7, 0.0, 1.0, 0.5)` 或 `(1, 0, 1, 1)`；通用过渡 `cubic-bezier(0.33, 0, 0.67, 1)` | 离开屏幕必须快于进入屏幕；当 `UISettings.AnimationsEnabled == false` 时必须 `0 ms` 瞬时跳到终态 |

---

### 1.2 Apple macOS System Settings（HIG macOS 14–26 · `NavigationSplitView` + `FormStyle.grouped`）

**出处**：[Apple Human Interface Guidelines — Settings](https://developer.apple.com/design/human-interface-guidelines/settings)、[HIG — Layout & Materials](https://developer.apple.com/design/human-interface-guidelines/materials)、WWDC *Design for macOS* & *Liquid Glass* 规范

| 维度 | Apple macOS System Settings 官方规格 | 量化数值 | 核心交互准则 |
| :--- | :--- | :--- | :--- |
| **窗口与侧栏** | `NavigationSplitView` 双栏固定侧栏 | 侧栏宽 **`200–220 pt`**（系统设置实测 `215 pt`）；侧栏行高 **`28–32 pt`**（`.medium`）；分类彩色圆角方标 **`20 × 20 pt`**（圆角 `5 pt`，内嵌 `12 pt` SF Symbol）；侧栏水平内边距 `10 pt` | 侧栏项绝不换行、绝不出现省略号截断（英文长分区名如 `History & Storage` 必须完整显示）；底部不堆叠杂乱多行联系信息 |
| **详情区与分组卡片** | `.formStyle(.grouped)` 内嵌卡片表单 | 详情区外边距 `20 pt`（宽窗居中阅读列 `500–600 pt`）；分组间距 **`16–20 pt`**；分组容器圆角 **`10 pt` (`.continuous`)**；组内行水平内边距 **`12–16 pt`**、垂直内边距 **`9–11 pt`**（单行最小高 `38–42 pt`）；组内 `1 pt` hairline 分隔线与行文字左边缘对齐 | 同一张分组卡片内所有标准行、折叠触发行、自定义表单行的左右内边距必须 100% 一致，绝不允许 `14 pt` 与 `16 pt` 混排 |
| **字体与说明层级** | SF Pro 系统动态光学字号 | 分组标题 `12–13 pt Semibold`；设置行标题 `13 pt Regular/Medium`（`labelColor`）；行内短说明与组底脚注 **`11 pt Regular`**（`secondaryLabelColor`，行高 `14–15 pt`） | **渐进式披露（Progressive Disclosure）**：行内只放一句话结果说明；机制解释放分组 `footer` 或 `?` 弹出气泡；分段选择器（`SegmentedControl`）严禁超过 4 项，5 项及以上必须改用下拉菜单（`Pop-Up Button`） |
| **非模态反馈与告警** | Sheet / Popover / Alert 分级 | 仅不可逆破坏性动作使用确认框（确认按钮明确写出动词如「清空」并标 `destructive` 红色，默认焦点或 `Esc` 安全取消）；常规可逆删除不弹窗，直接执行并给撤销入口 | 状态栏/全局热键工具严禁用 `NSAlert.runModal()` 锁死主运行循环 |

---

### 1.3 Vercel Geist Design System & Radix UI Themes（高密度桌面/开发者工作台对标）

**出处**：[Vercel Geist Typography & Components](https://vercel.com/geist/typography)、[Radix UI Themes — Typography / Spacing / Layout](https://www.radix-ui.com/themes/docs/theme/typography)

| 维度 | Vercel Geist Design System | Radix UI Themes | 对 PastePlus 设置与工具面板的启发 |
| :--- | :--- | :--- | :--- |
| **排版职责分离** | 严格区分单行控件 **`text-label-*`**（字重 `500`，紧凑行高以便与图标垂直居中：`12/16`、`13/16`、`14/20`）与多行说明 **`text-copy-*`**（字重 `400`，舒展行高 `13/18`、`14/20`，行高比 `~1.4×`）；所有计数器、滑块读数、配额数字强制开启 **`tabular-nums`** 等宽数字对齐 | 9 级比例字阶：Step 1 `12/16` (`+0.0025em`)、Step 2 `14/20` (`0`)、Step 3 `16/24` (`0`)、Step 4 `18/26` (`-0.0025em`)、Step 5 `20/28` (`-0.005em`)、Step 6 `24/30`、Step 7 `28/36`；随字号增大自动收紧字距与相对行高 | 修复 PastePlus 中微型字号下探到 `7.5–9.5pt` 的失控现象；明确单行标签与多行说明的行高差；滑块与存储配额全面强制 `tabular-nums` |
| **控件尺寸三档制** | 输入框/按钮三档高度：紧凑 **`32 px`**、标准紧凑 **`36 px`**、舒展表单 **`40 px`**；控件圆角 `6 px` | 严格三档高度：`size="1"` **`24 px`**（行内胶囊/步进子钮）、`size="2"` **`32 px`**（桌面默认按钮/输入框/下拉框）、`size="3"` **`40 px`**（主操作） | 将 PastePlus 散落的 `25 / 26 / 28 / 29 / 30 / 32 / 34 / 36` 控件高度收敛为 **`24`（微紧凑）/ `30–32`（标准桌面控件）** 两档核心高度 |
| **设置卡片与提示框解剖** | 扁平克制：不用重投影，靠 **`1 px` 精细描边**（亮 `#EAEAEA` / 暗 `#333333`）与底色微差界定卡片（圆角 `8–12 px`，内边距 `16–24 px`，卡片底部操作栏采用独立背景色带 + 顶部分隔线）；`Note / Callout` 采用 `1 px` 语义色描边 + 低透明度语义底色 + `12–16 px` 内边距 | 9 级间距刻度 `4 / 8 / 12 / 16 / 24 / 32 / 40 / 48 / 64 px`；`Callout` 与 `Dialog`（标准宽 `450 px`）共享全局圆角缩放因子 | 统一设置页顶部横幅（快速上手、更新微横幅、Beta 提示、清理确认横幅、快捷键冲突提示）为同一套 `PanelCalloutBanner` 解剖规范 |

---

### 1.4 四大规范与 PastePlus 现状横向速查总表

| 指标项 | Fluent 2 (WinUI 3) | macOS System Settings | Vercel Geist / Radix | PastePlus 现状（macOS / Windows） | 诊断结论 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **设置侧栏宽度** | `240–320 epx` | `215 pt` | `220–240 px` | macOS `206 pt` / Win `196 epx`（`DESIGN.md` 写 `178`） | 偏窄；英文及带 `BETA`+圆点行易局促 |
| **侧栏项高度 / 圆角** | `36 epx` / `4 epx` | `28–32 pt` / `6–7 pt` | `32–36 px` / `6 px` | 双端 `minHeight: 30` / 圆角 `7` | 高度合格，但 Win 侧栏 `Border` **无 Tab 焦点** |
| **页面一级标题** | `28 / 36` SemiBold | `20–22` SemiBold | `20–24 / 28–32` SemiBold | 双端 `22` SemiBold（无副标题） | 视觉合适，但 `DESIGN.md` 仍残留副标题规范 |
| **分组间距** | `24–28 epx` | `16–20 pt` | `24 px` | macOS 混用 `14 / 18 / 20`；Win 混用 `16 / 18 / 20` | 需收敛为固定 **`20 pt/epx`** |
| **设置行最小高度** | `56–68 epx` | `38–42 pt` | `44–52 px` | 双端 `minHeight: 42`（`DESIGN.md` 写 `46`） | 单行 `42–44` 紧凑得当，多行需保证上下 `10` 呼吸感 |
| **卡片内水平内边距** | `16 epx` | `12–16 pt` | `16–24 px` | macOS **混用 `16 pt` 与 `14 pt`**；Win `16 epx` | **macOS 同一卡片内 `14` vs `16` 造成 2pt 锯齿错位** |
| **设置行主标题字号** | `14 / 20` SemiBold | `13` Regular/Medium | `14 / 20` Medium | 双端 `13` Medium（Win 雅黑回退为 Regular） | Win 雅黑无 Medium，需靠字号/对比度稳住主次 |
| **说明文案字号 / 行高** | `12 / 16` Regular | `11 / 14.5` Regular | `13 / 18` Regular | 双端 `11` Medium（多处未设行高，微徽章低至 `7.5pt`） | 微型字号突破 `10pt` 底线；Win 多行说明建议明确行高 |
| **右侧控件对齐宽度** | `MinWidth 120`（统一列宽） | 右对齐自适应/同组等宽 | 固定栅格列宽 | 下拉框散落 `110/120/140/145/155/184/200/215`；滑块 `136/150/160/162`；热键框 `140/150/170/200` | **严重参差不齐**，同组控件左右边缘无对齐轴 |
| **分段选择器项数上限** | `2–4` 项 | `2–4` 项 | `2–4` 项 | 保留时间、Win 截图动作、快速操作、长图比例均出现 **5 项** | **违反自身设计规范**，挤压标题区 |
| **键盘焦点可访问性** | 双层环 `2 epx + 1 epx` (`-3` 外扩) | 系统 Focus Ring | `2 px` Ring | Win 大量使用 `Border` 伪装按钮，**完全无法 Tab 聚焦** | **P0 级无障碍缺陷** |

---

## 二、 PastePlus 设置与工具面板全量文件盘点与问题清单

### 2.1 全量受审文件逐一盘点矩阵（48 个核心文件全覆盖）

| 模块分类 | macOS 文件 | Windows 对应文件 | 当前对齐状态与核心诊断摘要 |
| :--- | :--- | :--- | :--- |
| **全局令牌与组件** | `PanelDesign.swift`<br>`PanelComponents.swift`<br>`FloatingPanelController.swift`<br>`AppDelegate.swift` | `Palette.cs`<br>`PanelControls.cs`<br>`windows/DESIGN.md`<br>`App.cs` | 5 套主题形态 × 9 套配色在 `Palette` 层对齐度高；但 Win `PanelControls` 用 `Border` 造按钮丢失键盘焦点，macOS `Collage` 窗口外壳误挂浮窗圆角背景，`windows/DESIGN.md` 多处核心参数过期。 |
| **设置框架与侧栏** | `SettingsPanelView.swift` | `SettingsWindow.cs` | 侧栏宽 `206` vs `196`；内容限宽 `596` vs `640`；macOS 侧栏告警点裸用 `Color.orange`、底栏 `BETA` 字号仅 `7.5pt`；Win `NavItem` 用 `Border` 无法键盘导航，且未读圆点会互斥吞掉 `BETA` 标签。 |
| **设置 · 通用 & 音效** | `SettingsPanelView+General.swift` | `SettingsWindow.cs` (`BuildGeneral`)<br>`SettingsWindow.Sound.cs`<br>`SettingsWindow.MarkdownExport.cs` | macOS 音效折叠头与底栏 `.padding(.horizontal, 14)` 与 `SettingsRow(16)` 错位 `2pt`；macOS 图片格式支持 `PNG/JPEG/HEIC` 而 Win 为 `PNG/JPEG`；音效事件行 macOS 用单下拉框（含静音项 `184pt`），Win 用每行独立 `ToggleSwitch` + 按钮。 |
| **设置 · 外观 & 背景图** | `SettingsPanelView+Appearance.swift` | `SettingsWindow.cs` (`BuildTheme`)<br>`SettingsWindow.Backdrop.cs` | Win 背景图卡片带实时微缩卡片预览条（`104 epx` 高），macOS `panelBackdropSettingsGroup` **缺少该实时预览条**（尽管 `docs/assets/preview-themes.png` 宣传图里有预览条！）；Win 主题卡与配色胶囊用 `Border` 无键盘焦点；滑块宽度 `162` vs `136/160` 不一致。 |
| **设置 · 快捷键 & 快速操作** | `SettingsPanelView+Shortcuts.swift`<br>`KeyboardHandlingView.swift` | `SettingsWindow.cs` (`BuildHotKeys`)<br>`SettingsWindow.QuickActions.cs`<br>`HotKeyBox.cs` | **重灾区**：Win `HotKeyBox` 裸用原生 `TextBox(Width=200)` 无主题、无等宽字体、无清空钮、报错塞入文本框截断；Win 快速操作每条规则生成一整张 5 行卡片（5 条规则超 `1300 epx`），而 macOS 为紧凑单行表格（`14pt` 内边距错位）。 |
| **设置 · 历史与存储** | `SettingsPanelView+HistoryStorage.swift` | `SettingsWindow.Storage.cs` | **P0**：macOS 清空历史调用阻塞式 `NSAlert.runModal()` 冻结全局快捷键（Win 用面板内 `DeleteConfirmationView`）；双端保留时间均违规使用 **5 段分段选择器**；Win 缺失「粘贴后保持原位」开关；存储用量卡 macOS 3 列 vs Win 4 列（多「收藏」列）。 |
| **设置 · 面板 & 标签栏** | `SettingsPanelView+Panels.swift`<br>`HistoryTabsSettingsView.swift` | `SettingsWindow.Panels.cs`<br>`SettingsWindow.ClotheslineRail.cs`<br>`SettingsWindow.HistoryTabs.cs` | macOS `HistoryTabsSettingsView` 内部混用 `14pt` 与 `16pt` 左右边距、预览快捷键仅 `9pt`；Win「点击外部自动隐藏」文案声称对待办面板生效，但 `UtilitiesWindow` 实际根本未实现自动隐藏。 |
| **设置 · 截图 / OCR / 预设** | `SettingsPanelView+Screenshot.swift` | `SettingsWindow.cs` (`BuildScreenshot`)<br>`SettingsWindow.Ocr.cs`<br>`SettingsWindow.QuickPresets.cs` | Win「选区后默认动作」违规用 5 段 Segmented（macOS 用 Menu Picker）；macOS 预设名称裸用 `.roundedBorder` 输入框；Win 快速截图预设每项拆成 6 行独立卡片；macOS 输出样式含实时预览、窗口顶栏、外框比例，Win 仅基础 4 项。 |
| **设置 · 录屏** | `SettingsPanelView+Recording.swift` | `SettingsWindow.Recording.cs` | macOS「不限时长」是嵌入「默认时长」行右侧的胶囊切换按钮，Win 则拆成独立两行 `ToggleSwitch` + `NumberBox`（禁用态半透明）；下拉菜单与数字控件宽度双端不统一。 |
| **设置 · 同步 & 拓扑图** | `SettingsPanelView+Sync.swift`<br>`SyncDeviceMap.swift` | `SettingsWindow.Sync.cs`<br>`SyncDeviceMap.cs` | 双端拓扑连线与脉冲动画完成度高！但 macOS 恢复码/IP 输入框及 `SyncDeviceEditor` 裸用 `.roundedBorder`；移除设备与退出同步在 macOS 用 `NonModalAlert`，在 Win 却用阻塞式原生 Win32 `MessageBox`。 |
| **设置 · AI 与 Agent** | `SettingsPanelView+Agents.swift` | `SettingsWindow.Agents.cs` | macOS 端点配置与自定义目标表单共 **8 处**裸用 `.roundedBorder` `TextField`/`SecureField`，测试状态行 `14pt` 内边距错位 `2pt`，下拉菜单宽散落 `120/145/155/210/215`；Win 删除模型服务弹原生 Win32 `MessageBox`。 |
| **设置 · 权限 & 关于支持** | `SettingsPanelView+System.swift` | `SettingsWindow.Support.cs` | macOS `permissionSettings` 分组间距为 `14pt`（其余页 `20pt`），图标徽章硬编码 `Color.indigo` / `Color.red`；复制邮箱按钮在 macOS 只有图标却套了文字胶囊 `CapsuleActionButtonStyle`（而非 `IconOnlyButtonStyle`）；Win 诊断日志缺少「清空日志」与「导出单文件」按钮。 |
| **设置 · 引导与跨语言搜索** | `SettingsGuidanceComponents.swift`<br>`SettingsSearchCatalog.swift` | `SettingsWindow.Guidance.cs`<br>`SettingsWindow.Search.cs`<br>`SettingsSearchCatalog.cs` | 双端均不支持在搜索框焦点下按 `↑/↓` 键盘上下选结果；macOS `SettingsQuickStartCard`、`SettingsAdvancedSection`、`SettingsSearchResultRow` 全部使用 `14pt` 内边距；Win 搜索高亮通过篡改 `BorderBrush` 实现，对单行 `Grid` 目标（非 `Border`）无法高亮！ |
| **独立工具 · 待办与二维码** | `TodoPanelView.swift`<br>`QRCodeListContent.swift` | `UtilitiesWindow.cs`<br>`UtilityCards.cs` | **P0**：Win `OpenUtilities` 每次新建重复窗口、无最小尺寸限制、无自动隐藏；macOS 二维码页缺失 Win 的「输入文字直接生成 / 识别剪贴板二维码」工具栏；macOS `TodoEditorPopover` 裸用 `.roundedBorder` 与未样式化 `Picker`；Win 编辑 `Flyout` 未设主题边框底色。 |
| **独立工具 · 拼图与长图分页** | `CollagePanelView.swift` | `CollageWindow.cs`<br>`CollageWindow.Pager.cs` | **P0**：macOS 有标题栏窗口误挂 `.premiumPanelBackground()` 导致顶栏下方圆角缺口；Win `CollageWindow` 缺失 `ApplyLanguage()` 且无最小窗口尺寸；**P1**：Win 长图分页退化为无任何图片预览的纯文本 `ContentDialog`（且含 5 段 Segmented）。 |
| **角落同步 HUD & 弹窗** | `SyncHUDController.swift`<br>`NonModalAlert.swift`<br>`NonModalUpdateUserDriver.swift` | `SyncHudWindow.cs`<br>`TextResultDialog.cs` | macOS `SyncHUDCardSurface` 硬编码 `14pt` 圆角与黑影（破坏像素/粗野主义主题）；发送失败图标色 macOS 用 `danger` vs Win 用 `warning`；macOS `NonModalAlert` 未同步主题深浅色；Win `TextResultDialog` 未同步 `ElementTheme` 且单行塞 5 个操作控件易溢出。 |

---

### 2.2 分级问题详单（精确到 `文件:行号`、现状数值与根因分析）

#### 🔴 P0 级（阻塞键盘无障碍、冻结全局热键、破坏窗口生命周期或产生明显渲染破损）

1. **[SET-P0-01] Windows 自定义 `Border` 伪交互控件导致键盘 Tab 焦点链与屏幕阅读器操作大面积断裂**
   - **位置**：
     - `windows/src/PastePlus.App/Views/SettingsWindow.cs:579`（侧栏导航项 `NavItem`）、`:970`（主题形态卡 `ThemeStyleCard`）、`:1032`（配色胶囊 `ThemePaletteChip`）、`:502`（版本号复制胶囊 `versionPill`）、`:1770`（问号帮助 `HelpBadge`）
     - `windows/src/PastePlus.App/Views/SettingsWindow.Search.cs:96`（清空搜索按钮）、`:397`（搜索结果行 `BuildSearchResultRow`）
     - `windows/src/PastePlus.App/Views/PanelControls.cs:270`（全局 `IconButton`）、`:330`（`FilterPill`）、`:381`（`ActionPillButton`）、`:807`（分段选择器 `SegmentedControl`）
     - `windows/src/PastePlus.App/Views/UtilitiesWindow.cs:245`（待办分类按钮 `CategoryButton`）、`:298`（完成勾选框 `check`）、`:458`（优先级芯片）、`:725`（卡片操作 `SmallIcon`）
     - `windows/src/PastePlus.App/Views/CollageWindow.cs:240`（顶栏与画布 `CommandButton`）、`:819`（风格预设芯片）、`:951`（版式卡片 `TemplateTile`）、`:994`（颜色色板 `ring`）
   - **现状数值与表现**：上述控件全部使用 `new Border { ... }` 绑定 `.Tapped` 指针事件。在 WinUI 3 中，`Border` 继承自 `FrameworkElement` 而非 `Control`，不具备 `IsTabStop` 默认焦点能力、无 `FocusVisualPrimaryBrush` 焦点框、不响应键盘 `Space` / `Enter` / 方向键，且缺少 UIA `Button` / `SelectionItem` 控制模式。用户打开设置或工具窗口后，**无法用键盘切换任何设置分区、无法切换分段选项、无法点击任何图标重置/试听/删除按钮**。
   - **根因分析**：为规避 WinUI 默认 `Button` 悬停/按下系统视觉模板闪烁，早期实现直接退回 `Border` 手写 `PointerEntered/Tapped`，但未封装继承或组合自 `Button`（清空系统模板背景并保留原生键盘焦点环与 `Click` 事件）的底层交互原语，直接违反 `windows/DESIGN.md:330, 368` 自检红线与 Fluent 2 无障碍规范。

2. **[SET-P0-02] macOS 设置页「清空历史记录」使用模态 `NSAlert.runModal()` 锁死主线程，导致全局快捷键假死**
   - **位置**：`Sources/PastePlus/SettingsPanelView+HistoryStorage.swift:514-539`（对比 `Sources/PastePlus/NonModalAlert.swift:6-9` 及 `windows/src/PastePlus.App/Views/SettingsWindow.Storage.cs:821-854`）
   - **现状数值与表现**：点击「清空历史…」时构造 `NSAlert` 并执行 `alert.runModal()`（第 `538` 行）。弹窗停留期间，macOS 主队列暂停派发常规异步任务，Carbon 全局热键（呼出历史、截图、录屏、纯文本粘贴）全部积压在队列中直到关掉弹窗才突然连发执行；同时原生系统弹窗完全脱离当前 PastePlus 主题。
   - **根因分析**：仓库后来已专门引入 `NonModalAlert` 解决 `runModal()` 阻塞热键问题，并在 Windows 端（`SettingsWindow.Storage.cs:826`）按 `windows/DESIGN.md:349` 改用面板内主题化遮罩确认框 `DeleteConfirmationView`，但 macOS `confirmClearHistory()` 遗留了早期模态 `NSAlert` 代码未迁移。

3. **[UTL-P0-03] Windows 待办/二维码窗口（`UtilitiesWindow`）重复多开、无最小窗口尺寸保护，且「点击外部自动隐藏」设置完全失效**
   - **位置**：`windows/src/PastePlus.App/App.cs:120, 1500-1508`；`windows/src/PastePlus.App/Views/UtilitiesWindow.cs:62-84`；`windows/src/PastePlus.App/Views/SettingsWindow.Panels.cs:56-59`
   - **现状数值与表现**：
     1. `App.cs:1504` 每次调用 `OpenUtilities(qr)` 均无条件 `new UtilitiesWindow(...)` 并追加到 `List<UtilitiesWindow> _utilities`，反复按待办全局热键或从托盘点击会弹出多个重复的待办窗口（macOS `AppDelegate.swift:765` 为单例复用切换显隐）；
     2. `UtilitiesWindow` 默认尺寸 `640 × 620 epx`，但未在 `OverlappedPresenter` 上设置 `PreferredMinimumWidth` / `PreferredMinimumHeight`，用户拖窄窗口至 `< 340 epx` 时左侧固定 `176 epx` 分类栏会将右侧状态筛选栏与待办卡片彻底挤出视口；
     3. `SettingsWindow.Panels.cs:57` 明文写着「点击外部自动隐藏 — 对历史面板与待办面板生效，固定后不受影响」，但 `UtilitiesWindow.cs` 全文既未监听 `Activated` (`WindowActivationState.Deactivated`) 事件，也未读取 `_settings.Current.AutoHidePanels`，导致该设置项对待办窗口 100% 无效。
   - **根因分析**：Windows 待办从托盘抽离为独立 `Overlapped` 窗口时，未同步 macOS `FloatingPanelController` 的单例切换、最小尺寸约束与非钉住失焦自动收起状态机。

4. **[UTL-P0-04] Windows 拼图工作台（`CollageWindow`）缺失实时语言切换 `ApplyLanguage()` 且未设置最小窗口尺寸**
   - **位置**：`windows/src/PastePlus.App/App.cs:790-797`；`windows/src/PastePlus.App/Views/CollageWindow.cs:96-143, 174-180`
   - **现状数值与表现**：
     1. `App.cs:790` `ApplyLanguage()` 依次刷新了 `_historyWindow`、`_settingsWindow`、`_trayWindow`、`_syncHud` 和 `_utilities`，唯独遗漏 `_collageWindow`（`CollageWindow` 类本身亦无 `ApplyLanguage()` 方法）。用户在设置页切换语言后，已打开的拼图窗口顶栏仍停留在旧语言，而点击交互触发 `BuildInspector()` / `Render()` 后又局部变成新语言，造成同一窗口中英混杂；
     2. `CollageWindow.cs:135` 注释写有 `// mac 最小 940×600`，但未配置 `OverlappedPresenter.PreferredMinimumWidth/Height`；由于左栏固定 `212 epx` + 右栏固定 `252 epx` = `464 epx`，窗口缩窄后中间画布区被挤压为 0，顶栏两组分段器与 3 个命令按钮直接发生水平碰撞裁切。
   - **根因分析**：新增窗口接入全局语言广播清单时漏项，且缺少 Win32 `OverlappedPresenter` 最小尺寸防护。

5. **[UTL-P0-05] macOS 拼图独立窗口带系统平直标题栏却误挂 `.premiumPanelBackground()`，导致顶栏接缝处出现 `18–22pt` 圆角缺口与双描边**
   - **位置**：`Sources/PastePlus/CollagePanelView.swift:195`；`Sources/PastePlus/AppDelegate.swift:847-851`；`Sources/PastePlus/FloatingPanelController.swift:127-143`；`Sources/PastePlus/PanelDesign.swift:2695-2727`
   - **现状数值与表现**：`ensureCollagePanel()` 创建的是 `presentation: nil, usesSeamlessTitlebar: false` 的标准带标题栏 `NSWindow`（顶部为平直水平分隔边），但 `CollagePanelView` 根视图调用了 `.premiumPanelBackground()`，将整个内容视图按 `PanelDesign.trayRadius`（默认 `18pt`、流光玻璃 `22pt`、赛博朋克 `16pt` 斜切角）做四角的 `clipShape` 与外发光描边，导致标准标题栏下方左右两顶角被挖出圆角缺口并叠加冗余内框。
   - **根因分析**：复用了无边框悬浮抽屉（历史卡片栏、待办抽屉）的根修饰器 `.premiumPanelBackground()`，未区分「无边框浮窗（`.borderless`）」与「带系统标题栏独立工作台窗口（`.titled`）」两种外壳形态。

---

#### 🟠 P1 级（跨端体验显著漂移、原生未主题化控件刺破主题、网格对齐失序、违反分段规范）

6. **[SET-P1-01] Windows 快捷键录制框 `HotKeyBox` 裸用原生 `TextBox`，视觉失配、无鼠标清空按钮且错误提示在框内截断**
   - **位置**：`windows/src/PastePlus.App/Views/HotKeyBox.cs:20-31, 88-96`（对比 macOS `Sources/PastePlus/KeyboardHandlingView.swift:81-260`）
   - **现状数值与表现**：`HotKeyBox` 直接 `new TextBox { IsReadOnly = true, Width = 200 }`：
     1. 字体未设为 `Cascadia Mono` 等宽字体（违反 `windows/DESIGN.md:33, 255`），圆角与底边聚焦条沿用 WinUI 默认 `TextBox` 外观，在 `Pixel` / `Brutalism`（0 圆角）和 `Cyberpunk` 下破坏主题一致性；
     2. 录制态仅把文字改成 `"请按下新的组合键…"`，缺少 `SelectedFill` 底色与 `1.5 epx Accent` 高亮边框；
     3. 已绑定快捷键时无悬停清空 `×` 按钮（纯鼠标用户不知如何解绑未提示的槽位）；
     4. 按下非法单键时（第 `90` 行）把 `"单键仅支持字母、数字、标点或 F1–F24"` 直接写入 `200 epx` 宽的 `Element.Text`，导致提示语在窄框内被截断且直到失焦前一直卡在框内。
   - **根因分析**：早期原型直接用只读 `TextBox` 充当录制控件，未升级为主题化胶囊录制组件。

7. **[SET-P1-02] macOS 设置表单与工具弹窗中至少 15 处裸用 `.textFieldStyle(.roundedBorder)` 与系统默认 `Picker`，刺破 5 套主题语法**
   - **位置**：
     - `Sources/PastePlus/SettingsPanelView+Screenshot.swift:344`（快速截图预设名称输入框）
     - `Sources/PastePlus/SettingsPanelView+Sync.swift:190, 196, 650`（恢复码输入、对端地址输入、手动连接地址输入）
     - `Sources/PastePlus/SettingsPanelView+Agents.swift:318, 582, 591, 595, 627, 687, 699, 701`（CLI 模型名、模型服务名称/URL/Model/API Key `SecureField`、自定义 Agent 名称/BundleID/CLI 命令共 8 处）
     - `Sources/PastePlus/TodoPanelView.swift:662, 684, 687, 690`（`TodoEditorPopover` 标题、分类、外部链接输入框及未指定样式的优先级 `Picker`）
     - `Sources/PastePlus/SyncDeviceMap.swift:464`（设备改名弹窗 `SyncDeviceEditor` 输入框）
   - **现状数值与表现**：`PanelComponents.swift:1311` 已经为数字输入框构建了跟随主题几何与焦点的 `SettingsFieldChrome`（`height: 30`、`fieldFill` 内凹底色、`PanelChromeShape(role: .control)` 切角/直角/圆角、`accent@0.6` 聚焦框），但所有文本输入框却全部回退到 AppKit 原生 `.roundedBorder`（固定系统圆角与蓝色外发光焦点环），在赛博朋克、像素背包、粗野主义与流光玻璃主题下极其突兀。
   - **根因分析**：`SettingsFieldChrome` 被声明为 `PanelComponents.swift` 内的 `private struct`，未开放为通用 `PanelTextField` / `.panelFieldChrome()` 供各业务表单复用。

8. **[SET-P1-03] macOS 设置卡片内部水平内边距分裂（`16pt` vs `14pt`），同一卡片左基线产生 `2pt` 锯齿错位**
   - **位置**：
     - 基准：`Sources/PastePlus/PanelComponents.swift:982, 1012`（`SettingsRow` 与 `SettingsDivider` 均为 `.padding(.horizontal, 16)`）
     - 错位行（全部为 `.padding(.horizontal, 14)` 或 `.padding(14)`）：
       - `SettingsPanelView+General.swift:208`（「自定义各事件音色」折叠行）、`:307`（「恢复默认音色」底栏）
       - `SettingsPanelView+Appearance.swift:180, 192`（背景图错误提示行、减弱透明度提示行）
       - `SettingsPanelView+Shortcuts.swift:271`（空规则提示）、`:319`（固定按键速查网格）、`:448`（快速操作表头）、`:491`（快速操作规则行）
       - `SettingsPanelView+Screenshot.swift:39`（`ScreenshotStyleMiniPreview`）、`:326`（空预设提示）、`:405`（`screenshotQuickPresetRow`）
       - `SettingsPanelView+Agents.swift:145`（Beta 提示横幅）、`:292`（AI 引擎测试状态行）
       - `HistoryTabsSettingsView.swift:50`（实时预览外框）、`:80`（待办隐藏提示）、`:224`（7 个标签拖拽行 `tabRow`——而同卡底栏 `:97` 却是 `16pt`！）
       - `SettingsGuidanceComponents.swift:101`（`SettingsAdvancedSection` 折叠头）、`:203`（`SettingsInlineHintRow`）、`:258`（`SettingsQuickStartCard`）
       - `SettingsSearchCatalog.swift:643`（`SettingsSearchResultRow`）
   - **现状数值与表现**：在同一张 `SettingsGroup` 卡片内（例如「操作音效」「历史面板标签栏」「AI 引擎」），上方 `SettingsRow` 文字左起 `16pt`，紧接着下方的折叠行/状态行/列表行左起 `14pt`，底栏又跳回 `16pt`，视觉垂直引导线发生明显 `2pt` 抖动。
   - **根因分析**：早期设置行内边距为 `14pt`（仍记录在过期的 `windows/DESIGN.md:196`），后期将 `SettingsRow` 与 `SettingsDivider` 升级为 `16pt` 时，散落在各分区扩展文件中的自定义 `HStack` 行未同步迁移。

9. **[SET-P1-04] 双端多处设置项违规使用 5 段分段选择器（`SegmentedPicker`），打破「2–4 项」铁律并在双语下挤压标题**
   - **位置**：
     - `Sources/PastePlus/SettingsPanelView+HistoryStorage.swift:92-101` & `windows/src/PastePlus.App/Views/SettingsWindow.Storage.cs:294-332`（历史保留时间：`7 天 / 30 天 / 90 天 / 永久 / 自定义` 共 5 段；macOS 每段 `minWidth: 56` 总宽 `≥ 292pt`）
     - `windows/src/PastePlus.App/Views/SettingsWindow.cs:1487-1490`（Windows 截图选区后默认动作：`标注 / 复制 / 钉图 / 保存 / OCR` 共 5 段；而 macOS 同项 `+Screenshot.swift:18` 已正确使用下拉菜单 `Picker`）
     - `windows/src/PastePlus.App/Views/SettingsWindow.QuickActions.cs:60-74`（Windows 快速操作动作：同步开启时 `粘贴 / 下载 / 钉图 / 发送到 AI / 发送到设备` 共 5 段）
     - `windows/src/PastePlus.App/Views/CollageWindow.Pager.cs:186-196`（Windows 长图分页比例：`3:4 / 4:5 / 9:16 / A4 / 1:1` 共 5 段）
   - **现状数值与表现**：在英文界面下（如 `[Annotate | Copy | Pin | Save | OCR]` 或 `[Paste | Download | Pin | Send to AI | Send to Device]`），5 段胶囊总宽高达 `340–420 epx`，在 `596–640` 限宽卡片中直接把左侧行标题挤压至折行或截断。
   - **根因分析**：直接违反 `PanelComponents.swift:1174` 与 `windows/DESIGN.md:251`「用于 2～4 个互斥选项，更多选项改用下拉菜单」的组件边界约束。

10. **[SET-P1-05] 设置页右侧控件宽度缺乏栅格约束，同一分区内下拉菜单、滑块与输入框左右参差不齐**
    - **位置**：
      - macOS 下拉菜单宽度散落 **8 种尺寸**：`110pt` (`+Sync.swift:485`)、`120pt` (`+Agents.swift:398`)、`140pt` (`PanelComponents.swift:1098` 默认值)、`145pt` (`+Agents.swift:585`)、`155pt` (`+Agents.swift:709`)、`184pt` (`+General.swift:272`)、`200pt` (`+Screenshot.swift:646`)、`210pt` (`+Agents.swift:383`)、`215pt` (`+Agents.swift:197, 320, 337, 358`)；
      - macOS 快捷键录制框散落 **3 种尺寸**：`140pt` (`+Screenshot.swift:363`)、`150pt` (`+Shortcuts.swift:437`)、`170pt` (`+Shortcuts.swift:16` 标准行与 `:346` 同一个快速预设在快捷键页的映射！），而 Windows `HotKeyBox` 为 `200 epx`；
      - Windows 滑块轨道宽度散落 **3 种尺寸**：`136 epx`（`SettingsWindow.cs:842` 表面不透明度、`ClotheslineRail.cs:62` 软硬度）、`150 epx`（`SettingsWindow.cs:1544` 吸附延迟、`Sound.cs:81` 音量）、`160 epx`（`Backdrop.cs:154, 178, 202` 背景图三滑块），而 macOS `SettingsSliderControl` 统一为 `162pt` 轨道 + `44pt` 读数 + `24pt` 重置钮（总宽 `246pt`）；
      - Windows 数字框 `NumberBox` 固定 `150 epx`，而 `Choice` / `Dropdown` 按钮无最小宽度（随当前选中项字数忽宽忽窄，如 `"60 fps"` 仅 `~76 epx`，紧邻上方 `"MP4 | GIF"` `118 epx` 与 `"150 epx"` 数字框）。
    - **根因分析**：缺少统一的右侧控件列宽令牌（Control Slot Width Tokens），各分区作者凭单行文字长度随手指定 `.frame(width:)`。

11. **[SET-P1-06] 双端「快速操作」与「快速截图预设」表单布局架构严重分化（macOS 单行紧凑表 vs Windows 多卡片纵向爆炸）**
    - **位置**：
      - macOS：`SettingsPanelView+Shortcuts.swift:238-277, 437-493`；`SettingsPanelView+Screenshot.swift:297-410`
      - Windows：`SettingsWindow.QuickActions.cs:37-98`；`SettingsWindow.QuickPresets.cs:54-174`
    - **现状数值与表现**：macOS 将所有快速操作收纳在**同一张 `SettingsGroup` 卡片**内，每条规则是一行紧凑三段组合芯片 `SettingsMenuChip` + 快捷键框 + 垃圾桶图标（单条高 `~42pt`，5 条规则总高 `~245pt`）；Windows 则为**每条规则生成一张独立的 5–6 行 `SettingsGroup` 卡片**（含独立一行「移除此规则」按钮），单条高 `~260 epx`，配置 5 条规则时纵向高度膨胀至 **`> 1,350 epx`**，在 `560 epx` 高的设置窗口中需要连续滚动近 3 屏，浏览与对比规则极其费力。
    - **根因分析**：Windows 端未实现 macOS 的行内多段复合下拉芯片 `SettingsMenuChip`，退而把每个字段拆成单独设置行。

12. **[UTL-P1-07] 双端「长图智能分页」交互形态完全割裂：macOS 可视化双模工作台 vs Windows 无预览纯文本模态弹窗**
    - **位置**：`Sources/PastePlus/CollagePanelView.swift:415-426, 801-1065` 对比 `windows/src/PastePlus.App/Views/CollageWindow.cs:225`、`CollageWindow.Pager.cs:67-218`
    - **现状数值与表现**：
      - macOS 拼图顶栏左侧采用 `[拼图版式 | 长图分页]` 一级模式切换，主画布实时渲染完整长图、蓝色虚线切分位置、`P1 / P2` 页码胶囊与选中高亮，支持点击任意页单独复制到剪贴板（`⌘C`）或批量导出全部页（`⌘S`）；
      - Windows 顶栏无模式切换，而是在右侧挤入「长图切页…」按钮弹出 `ContentDialog`，弹窗内**完全没有长图与切线画面预览**，只显示 `P1: 1080×1440 (y: 0–1440)` 等最多 10 行文本坐标，用户根本无法判断切线是否切穿了关键图片或标题，且不支持单页预览与单页复制。
    - **根因分析**：Windows 长图分页采用最小成本对话框接入算法层 `LongImagePagePlanner`，未对齐 macOS 的可视化双模画布架构。

13. **[UTL-P1-08] Windows OCR 识别与翻译对话框（`TextResultDialog`）未绑定主题 `ElementTheme`，且单行横向堆砌 5 个操作控件在英文下极易溢出**
    - **位置**：`windows/src/PastePlus.App/Views/TextResultDialog.cs:54-146, 481-492`
    - **现状数值与表现**：
      1. 第 `54` 行读取了 `var palette = Palette.For(settings.Current)` 用于内部提示文字与折叠框着色，但第 `481` 行创建的 `new ContentDialog` **既未设置 `RequestedTheme = palette.ElementTheme`，也未调用 `PanelControls.ApplySystemControlTheme(panel, palette)`**！当系统为浅色模式而 PastePlus 选用暗夜墨色/赛博朋克/像素/粗野深色主题时，`ContentDialog` 底板为系统浅色白底，而内部 `configPanel`（`palette.BgElevated` 深黑底）与 `palette.TextSecondary`（浅灰白字）直接撞色，文字可读性崩溃；
      2. `actionBar`（`:110`）在单行无折行 `StackPanel` 中横向排列 5 个控件：`目标语言(108) + 翻译 + 恢复原文 + 保存 TXT + 收起配置 ▴`，下方紧跟第二排 3 个按钮 `复制 Markdown 表格 + 复制 TSV + 去行号代码`，再加上 `ContentDialog` 底部的 `复制文字 / 关闭`，三排共 **10 个按钮** 密集堆叠，英文态宽度逼近 `ContentDialog` 默认上限（`548 epx`）产生截断。
    - **根因分析**：`ContentDialog` 挂载在 `ScreenshotWindow` 的 `PopupRoot` 上，未显式继承应用自定义 `Palette.ElementTheme`，且工具栏缺乏主次收纳。

14. **[SET-P1-09] 双端确认与告警弹窗机制碎片化（混用 4 种模态/非模态弹窗），部分场景阻塞交互或脱离主题**
    - **位置**：
      - macOS：`NonModalAlert.swift:38-61`（未设置 `window.appearance = PanelTheme.nsAppearance`，应用深浅色与系统不一致时弹窗明暗反色）；`SettingsPanelView+HistoryStorage.swift:538`（阻塞式 `NSAlert.runModal()`）
      - Windows：`SettingsWindow.Storage.cs:826`（主题化面板内遮罩 `DeleteConfirmationView`）；`SettingsWindow.cs:755, 1922, 1927, 1930`、`SettingsWindow.Agents.cs:471`、`SettingsWindow.Sync.cs:500, 672`、`SettingsWindow.Sound.cs:544, 558`（全部调用原生 Win32 `MessageBoxes.Confirm / Warn / Error`，弹出经典 Windows 系统白/灰对话框，既无视 5 套主题，又阻塞窗口消息循环）。
    - **根因分析**：缺乏跨页面复用的轻量级主题化面板内确认组件（目前 `DeleteConfirmationView` 强耦合于 `HistoryDeletion` 模型，导致同步移除设备、删除 AI 服务等场景被迫回退 Win32 `MessageBox` 或 `NSAlert`）。

15. **[SET-P1-10] 双端设置页多处功能入口与信息呈现不对称（外观背景预览、粘贴保序、音效静音交互、二维码直接生成）**
    - **位置**：
      - 外观背景图预览：Windows `SettingsWindow.Backdrop.cs:96-148` 具备 `104 epx` 高实时迷你卡片预览窗（且 `docs/assets/preview-themes.png` 的 macOS 截图里也有预览窗），但当前 macOS `SettingsPanelView+Appearance.swift:83-196` **没有预览窗**，调显影度/垂直位置/模糊时只能盲调；
      - 历史粘贴保序：macOS `+HistoryStorage.swift:41-50` 有「粘贴后保持原位」开关，Windows `SettingsWindow.Storage.cs:65-75` 缺失该行；
      - 存储用量列数：Windows `SettingsWindow.Storage.cs:555-596` 展示「图片 / 文本 / 记录 / 收藏（永久）」4 列，macOS `+HistoryStorage.swift:410-440` 仅 3 列（缺收藏计数）；
      - 二维码生成与识码：Windows `UtilitiesWindow.cs:580-632` 顶部提供「输入文字回车生成二维码 + 识别剪贴板图片二维码」，macOS `QRCodeListContent.swift` 无任何主动生成或识码入口。
    - **根因分析**：双端功能迭代先后落地但未执行双向 UI 对齐回填。

---

#### 🟡 P2 级（设计文档失步、微型字号越界、裸色值/阴影泄漏、搜索键盘体验与微交互打磨）

16. **[DOC-P2-01] `windows/DESIGN.md` 至少 8 处核心量化参数与现行双端代码失步，持续误导跨端一致性**
    - **位置**：`windows/DESIGN.md:56-90, 190-200, 251`
    - **失步明细**：① 仍写「6 套主题一维列表」（实际已升级为 5 套形态 × 9 套配色两层架构）；② 写「设置窗口最小尺寸 `620 × 420`」（Win 代码 `660 × 420`，macOS `688 × 460`）；③ 写「侧栏宽 `178`，顶部品牌行 PastePlus」（Win 代码侧栏 `196`、macOS `206`，顶部已改为置顶搜索框）；④ 写「页面标题与副标题间距 4」（双端代码均已移除页面副标题）；⑤ 写「设置行左右 `14`、最小高 `46`、分隔线左缩进 `14` 右顶格」（双端代码 `SettingsRow` 均为左右 `16`、最小高 `42`、分隔线左右双缩进 `16`）；⑥ 写「分组标题→卡片→脚注间距 `7`」（代码主流为 `8`）。

17. **[SET-P2-02] 多处微型字号跌破 `10pt` 可读性底线（最低 `7.5pt`），且部分数值控件硬编码 `.rounded` 绕过主题字体 Token**
    - **位置**：
      - 超小字号：`SettingsPanelView.swift:821`（底栏 `BETA` **`7.5pt`**）、`:300, 813`（`⌘F` 与版本号 **`9.5pt`**）；`SettingsGuidanceComponents.swift:12, 38`（`NEW` **`9pt`**、紧凑 `BETA` **`8.5pt`**）；`HistoryTabsSettingsView.swift:158`（预览快捷键 **`9pt`**）；`SettingsPanelView+Agents.swift:525, 869`（默认/状态胶囊 **`9.5pt`**）；`CollagePanelView.swift:865, 1010`（分页像素与 y 坐标 **`9.5pt`**）；
      - 字体设计硬编码：`PanelComponents.swift:1367, 1435`（`SettingsNumericControl` 与 `SettingsBudgetField` 硬编码 `.font(.system(size: 13, weight: .semibold, design: .rounded))`）、`SettingsPanelView+HistoryStorage.swift:319, 459`（存储卡片数字硬编码 `design: .rounded`），在 `Brutalism` / `Pixel` / `Cyberpunk` 主题下未跟随 `PanelDesign` 切换为等宽或工业字体。

18. **[SET-P2-03] 裸色值与固定圆角阴影泄漏，破坏特殊主题（Pixel / Brutalism / Sakura）视觉纯粹度**
    - **位置**：
      - `SettingsPanelView.swift:372`：侧栏权限缺失指示点硬编码 `Color.orange`（应使用 `PanelDesign.warning`）；
      - `SettingsPanelView+System.swift:16, 68`：辅助功能与屏幕录制图标徽章硬编码 `Color.indigo` 与 `Color.red`（应使用 `PanelDesign.accent` 与 `PanelDesign.danger`）；
      - `SyncHUDController.swift:483-490`：`SyncHUDCardSurface` 硬编码 `RoundedRectangle(cornerRadius: 14)` 与 `.shadow(color: .black.opacity(0.18), radius: 8, y: 3)`，在 `Pixel`（应为 `0pt` 直角 + 硬偏移阴影）与 `Brutalism`（应为 `0pt` 直角 + `0` 阴影）主题下依然渲染成大圆角柔影卡片；
      - `CollagePanelView.swift:180-191`：顶部状态浮条硬编码 `Capsule()` 与 `.black.opacity(0.12)` 阴影，未复用主题 `PanelFeedbackBanner`。

19. **[SET-P2-04] 设置搜索缺少 `↑/↓` 键盘选行导航，且 Windows 搜索跳转高亮对 `Grid` 行目标静默失效**
    - **位置**：`Sources/PastePlus/SettingsPanelView.swift:267-285`、`SettingsSearchCatalog.swift:567-659`；`windows/src/PastePlus.App/Views/SettingsWindow.Search.cs:205-217, 434-466`
    - **现状数值与表现**：
      1. 双端搜索框均只支持 `Enter` 跳第一条结果，不支持在搜索框内按 `↑` / `↓` 上下移动高亮选定第 2～N 条结果；
      2. Windows `HighlightAndBringTargetIntoView`（`SettingsWindow.Search.cs:438-449`）只查找 `target as Border` 或 `StackPanel` 下的第一个 `Border` 子节点并修改其 `BorderBrush`。当 `TargetId` 注册在单行 `Row(...)`（返回类型为 `Grid`，如 `image_export_format`、`win_v_takeover`、`sync_limit`）或 `Button`（如 `sound_events`）上时，`targetBorder` 为 `null`，跳转后**没有任何视觉高亮反馈**（macOS `SettingsRow` 有专门的 `isHighlighted` 底色与描边态）。

20. **[HUD-P2-05] 同步 HUD、侧栏角标与待办卡片微交互存在双端细节漂移**
    - **位置**：
      - `SyncHUDController.swift:302, 458` vs `SyncHudWindow.cs:25, 206`：macOS HUD 面板总宽 `372pt`（外层 `.padding(12)` 卡片实宽 `348pt`），但 `place()` 直接贴齐 `visibleFrame.maxY`（顶部无额外 `12pt` 留白，仅靠视图自身 `12pt` padding），Windows 为卡片宽 `348 epx` + `ScreenMargin = 12 epx`；且发送失败图标色 macOS 用 `PanelDesign.danger`，Windows 用 `_palette.Warning`；
      - `SettingsPanelView.swift:335-340` vs `SettingsWindow.cs:544-563`：macOS 侧栏允许 `BETA` 胶囊与未读圆点并存，Windows 用 `else if` 导致有未读新功能时 `BETA` 胶囊消失；
      - `TodoPanelView.swift:282-328` vs `UtilitiesWindow.cs:224-258`：macOS 待办分类按钮缺少悬停反馈（未加 `.panelHoverSurface`）且圆角误用 `.card` (`12–16pt`) 而非 `.control` (`9pt`)；Windows `UtilitiesWindow` 的 `EditTodoAsync` 弹出 `Flyout` 未设置 `FlyoutPresenterStyle`（缺少主题 `BgElevated` 底色、`Border` 描边与 `CardCorner` 圆角），且 `SettingsPanelView+System.swift:235` 复制邮箱仅一个图标却误用宽胶囊 `CapsuleActionButtonStyle()`；
      - `NonModalUpdateUserDriver.swift:41`：英文标题 `"Update Error!"` 含感叹号，违反 `windows/DESIGN.md:360`「不用感叹号」文案规范。

---

## 三、 具体量化设计优化方案（Quantitative Optimization Specification）

### 3.1 设置窗口统一布局网格与排版阶梯（macOS `pt` : Windows `epx` = `1:1`）

```
┌──────────────────────────────────────────────────────────────────────────────┐
│  Sidebar (212)  │1│  Detail Scroll Canvas (Padding: L28 / T24 / R28 / B28)   │
│ ┌──────────────┐│ │  ┌────────────────────────────────────────────────────┐  │
│ │ Search (H32) ││ │  │ Page Title (22 SemiBold, LH 28)          [BETA]    │  │
│ └──────────────┘│ │  ├────────────────────────────────────────────────────┤  │
│  GROUP (10.5)   │ │  │ Callout / QuickStart Banner (CardCorner, Pad 16)   │  │
│ ┌──────────────┐│ │  ├────────────────────────────────────────────────────┤  │
│ │ ● NavRow H32 ││ │  │ Group Header (12 SemiBold)               [Action]  │  │
│ │   NavRow H32 ││ │  │ ↓ 8                                                │  │
│ └──────────────┘│ │  │ ┌── SettingsGroup Card (MaxWidth: 600) ──────────┐ │  │
│                 │ │  │ │ ←16→ Title (13.5 Med)    ←≥16→ [Control Slot]←16│ │  │
│                 │ │  │ │      Detail (11.5 Reg, LH 16)   (120/168/220)   │ │  │
│                 │ │  │ │ ──── Divider (1px, L16 / R16 inset) ─────────── │ │  │
│ ┌──────────────┐│ │  │ └────────────────────────────────────────────────┘ │  │
│ │ v0.21.x BETA ││ │  │ ↓ 8  Footnote (11.5 Reg, LH 16, L4/R4)             │  │
│ └──────────────┘│ │  └────────────────────────────────────────────────────┘  │
└──────────────────────────────────────────────────────────────────────────────┘
```

| 布局 / 字体令牌 | 统一目标值 (`pt` / `epx`) | 相对现状的具体调整说明 |
| :--- | :--- | :--- |
| **设置窗口默认 / 最小尺寸** | 默认 **`812 × 600`**；最小 **`700 × 460`** | 统一 macOS (`792×588`, min `688×460`) 与 Win (`760×560`, min `660×420`)，给右侧控件对齐栅格留足余量 |
| **侧栏宽度 (`SidebarWidth`)** | **`212`**（右侧 `1px` 分隔线） | 从 macOS `206` / Win `196` 拓宽至对齐 Apple System Settings (`215`)，彻底杜绝英文 `History & Storage` + 角标挤压截断 |
| **侧栏置顶搜索框** | 高 **`32`**，左右外边距 **`12`**，内边距 **`10`**，圆角 `min(8, ControlCorner)` | 统一 macOS (`H29, R7`) 与 Win (`H30, R7`) 到 `4px` 基准网格的 `32` 标准紧凑输入高度 |
| **侧栏分组头 / 导航项** | 分组头 `11 SemiBold TextDim`（组距 `14`）；导航项 `MinHeight = 32`、水平内边距 `10`、图标 `18×18`（字形 `14`）、图文间距 `9`、圆角 `min(8, ControlCorner)` | 修复 Win `NavItem`：允许 `BETA` 胶囊与 `6×6` 未读/告警圆点并存；macOS 权限告警点改为 `PanelDesign.warning` |
| **内容区阅读列宽度与外边距** | 阅读列 **`MaxWidth = 600`**；外边距 **`L28 / T24 / R28 / B28`** | 统一 macOS (`596`) 与 Win (`640`) 为 `600`，保证宽窗下左右两侧说明与控件视线跨度不过远 |
| **纵向节奏（分区 / 组内）** | 分区组间距恒定 **`20`**；`GroupHeader → Card → Footnote` 间距恒定 **`8`** | 消除 macOS `+HistoryStorage(18)`、`+System(14)`、自定义组头 `spacing: 7` 与 Win `Advanced(16)` 的节奏漂移 |
| **卡片内行网格 (`SettingsRow`)** | **所有行与分隔线水平内边距强制统一 `16`**；垂直内边距 **`10`**；单行 `MinHeight = 44`，双行（带 `detail`）`MinHeight = 58`；标题与说明间距 `3`；左右列最小间距 `16` | **彻底清除 macOS 全部 14 处 `.padding(.horizontal, 14)` 历史残留**，使折叠头、预览框、规则表、状态行左边缘 100% 严丝合缝对齐 `16` 基线 |
| **字体与行高底线** | 页面标题 `22 / 28 SemiBold`；分组头 `12 / 16 SemiBold TextSecondary`；行标题 `13.5 / 18 Medium`（Win 配合 `TextPrimary` 高对比）；行说明与脚注 `11.5 / 16 Regular TextMuted`；徽章/快捷键角标 **绝对底线 `10 / 14 SemiBold`** | 废除所有 `< 10pt` 字号（`7.5 / 8.5 / 9 / 9.5pt` 全部提至 `10pt`）；所有数字读数、配额与计数器强制 `monospacedDigit()` / `tabular-nums` 且遵循主题字体族 |

---

### 3.2 设置表单右侧控件三档宽度对齐规则（3-Tier Right-Aligned Control Slots）

借鉴 Fluent 2 `SettingsCard` 与 Geist 表单栅格，将设置行右侧控件收敛为 **3 个标准宽度槽位**，消除目前 8 种下拉框宽度、3 种滑块宽度与 4 种热键框宽度的视觉混乱：

| 槽位档级 | 总宽度 (`pt` / `epx`) | 标准高度 | 适用控件类型与内部精确配比 |
| :--- | ---: | ---: | :--- |
| **开关槽 (`Switch`)** | 原生尺寸 (`~40–44`) | `22–24` | `SettingsToggle`（右边缘紧贴卡片右内边距 `16`） |
| **紧凑槽 (`Compact Slot`)** | **`124`** | `30` | 短单位下拉框（帧率 `60 fps`、同步自动接收上限 `100 MB`、图片长边 `1600 px`）、紧凑步进数字框 `SettingsNumericControl` |
| **标准槽 (`Standard Slot`)** | **`168`** | `30` | 标准下拉选择框（选区后默认动作、背景框、外框比例、窗口顶栏、默认标注工具、荧光笔/橡皮擦模式、存储保留时间）、**全部全局与面板内快捷键录制框 `HotKeyRecorder`**、存储配额数字框 `SettingsBudgetField` |
| **宽复合槽 (`Wide Slot`)** | **`220`** | `30` | ① **统一滑块组件 `SettingsSliderControl`**：`136` 轨道 + `8` 间距 + `44` 等宽右对齐数值 + `8` 间距 + `24` 重置图标按钮 = **`220`**（双端所有滑块左端与右端 100% 垂直对齐！）；<br>② **长名称下拉框**：AI 默认引擎、默认模型、思考强度、外发默认目标、OCR 翻译引擎 = **`220`**；<br>③ **音效事件复合控件**：`182` 音色下拉框 + `8` 间距 + `30` 试听图标按钮 = **`220`**；<br>④ **目录选择复合控件**：当前路径写入左侧行 `detail`（中间截断 `truncationMode(.middle)`），右侧放 `[恢复默认]`（自定义时出现）+ `[选择… (MinWidth 88)]`。 |

#### 额外控件收敛准则：
1. **分段选择器（`SettingsSegmentedPicker`）严格限 `2–4` 项**：
   - 外框高 `28`（内边距 `2`，滑块高 `24`，每项 `MinWidth = 52`、`11.5 SemiBold`）。
   - **违规 5 项整改清单**：
     - 「历史保留时间」改为 **4 段** `[7 天 | 30 天 | 90 天 | 永久]` + 右侧/下方「自定义天数」或直接改用 `168` 宽标准下拉框（含「自定义…」展开数字框）；
     - Windows「截图 › 选区后默认动作」对齐 macOS 改为 `168` 宽标准下拉框；
     - Windows「长图分页 › 目标比例」随工作台改造移入右栏检查器纵向比例卡片列表（对齐 macOS `CollagePanelView:900`）。
2. **双端统一紧凑单卡规则表（快速操作 & 快速截图预设）**：
   - Windows 废弃「每条规则生成一张 5 行独立卡片」的膨胀布局，移植 macOS `SettingsMenuChip` 复合分段下拉条，将所有快速操作与快速截图预设收纳在单张 `SettingsGroup` 卡片内（每条规则 1 行 `MinHeight = 44`，左为复合芯片/名称+动作，右为 `152` 宽热键框 + `30×30` 删除图标按钮，卡片右上角 `GroupHeader` 放 `+ 添加规则 / 预设`）。
3. **双端统一主题化输入框 `PanelTextField` 与快捷键录制框 `HotKeyRecorder`**：
   - 将 macOS `SettingsFieldChrome` 提炼为公开的 `PanelTextField` / `PanelSecureField`（高 `30`、`fieldFill` 底、`PanelChromeShape(role: .control)` 外形、`accent@0.6` 聚焦描边、`danger` 校验描边），**全量替换 macOS 15+ 处 `.textFieldStyle(.roundedBorder)`**；
   - 重写 Windows `HotKeyBox` 为基于 `Button` 的主题化 `HotKeyRecorder`（宽 `168`、高 `30`、`Cascadia Mono 11.5 SemiBold`、常态 `BgHighlight + BorderSubtle`、录制态 `SelectedFill + 1.5 epx Accent` 描边、已赋值悬停显示右侧 `18×18` 清空 `×` 按钮；非法单键触发 `160ms` 轻微水平抖动并在卡片顶部 `PanelCalloutBanner` 提示原因，绝不把报错长句塞进输入框内）。
4. **修复 Windows 键盘无障碍焦点环（`PanelInteractiveButton`）**：
   - 在 `PanelControls.cs` 新增 `InteractiveSurfaceButton(...)` 原语：底层继承/封装标准 WinUI `Button`（清空系统默认灰底闪烁模板，由自定义 `VisualState` / 指针与焦点状态驱动 `Palette` 着色），保留 `IsTabStop = true`、`UseSystemFocusVisuals = true`、`FocusVisualPrimaryBrush = Palette.Brush(palette.Accent)` (`2 epx`)、`FocusVisualSecondaryBrush = Palette.Brush(palette.BgBase)` (`1 epx`)、`FocusVisualMargin = new Thickness(-3)`；
   - 将 `NavItem`、`IconButton`、`ActionPillButton`、`ThemeStyleCard`、`ThemePaletteChip`、`BuildSearchResultRow`、`SegmentedControl`（支持 `←/→` 切段）、`CategoryButton`、`SmallIcon`、`CommandButton` 全量迁移至该可聚焦按钮原语。

---

### 3.3 搜索、引导与渐进式折叠交互规范

1. **设置搜索全键盘闭环**：
   - 搜索框支持 `⌘F` / `Ctrl+F` 聚焦；当 `isSearching == true` 时，新增 `@State private var activeSearchIndex: Int = 0`（Windows `_activeSearchIndex`）：
     - 按 `↓` / `↑` 在匹配结果行之间循环移动高亮项（搜索框保持输入焦点，不丢失光标）；
     - 按 `Enter` 立即跳转至 `results[activeSearchIndex]`；
     - 按 `Esc` 第一层清空搜索词并恢复原分区，第二层（搜索词已空时）移出搜索框焦点或关闭窗口。
2. **跳转目标高亮双端统一**：
   - 修复 Windows `HighlightAndBringTargetIntoView` 对 `Grid` 行失效的 Bug：所有 `Row(...)` 外层统一包一层透明圆角 `Border`（`CornerRadius = min(6, ControlCorner)`），命中跳转目标时双端统一渲染 **`Accent @ 0.12` 底色填充 + `1.5 px Accent @ 0.60` 内描边**，停留 `1.3s` 后以 `250ms ease-out` 平滑淡出。
3. **渐进式折叠两级容器统一**：
   - **页面级高级抽屉（`SettingsAdvancedSection` / `BuildAdvancedDrawer`）**：独立卡片式折叠头，`MinHeight = 44`，水平内边距 **`16`**，圆角 `CardCorner`，左 `12` 粗箭头 + `12.5 SemiBold` 标题（可选单行副标题 `11.5 TextMuted`），右 `已自定义 N 项` 或 `含新功能 · NEW` 胶囊；展开区距头部 `16`，内部各 `SettingsGroup` 间距 `20`；展开过渡 `200ms cubic-bezier(0.1, 0.9, 0.2, 1.0)`（减弱动态效果时瞬时切换）。
   - **卡片内二级展开行（操作音效事件列表、历史面板标签排序）**：嵌在 `SettingsGroup` 内部，水平内边距严格 **`16`**，`MinHeight = 42`，悬停底色 `BgHighlight`。
4. **顶部横幅统一解剖（`PanelCalloutBanner`）**：
   - 将快速上手卡、版本更新微横幅、AI Beta 提示、快捷键冲突横幅、存储清理确认横幅收敛为同一套 `PanelCalloutBanner` 规格：圆角 `CardCorner`、内边距 `16 × 11`、`1 px` 语义色 `@0.35` 描边、语义色 `@0.10` 底色、左侧 `16` 语义图标、中间标题 `12.5 SemiBold` + 可选说明 `11.5`、右侧操作按钮与 `24×24` 关闭钮。

---

### 3.4 独立工具面板、同步 HUD 与弹窗提示统一方案

| 模块 | macOS 优化动作 | Windows 优化动作 | 双端统一后的目标规格 |
| :--- | :--- | :--- | :--- |
| **待办与二维码 (`Todo` / `QR`)** | ① 在 `QRCodeListContent` 顶部补齐「输入文字或链接回车生成二维码 + 识别剪贴板图片二维码」快捷栏（对齐 Win 实用特性）；<br>② `TodoPanelView` 分类栏按钮补齐 `.panelHoverSurface` 并将圆角从 `.card` 改为 `.control`；<br>③ `TodoEditorPopover` 输入框换为 `PanelTextField`，优先级换为 3 段 `SettingsSegmentedPicker`。 | ① `App.cs` 将 `_utilities` 列表改为单例 `_utilitiesWindow`（已打开且同 Tab 时再次按热键收起，异 Tab 时切换 Tab 并置前）；<br>② `OverlappedPresenter` 补齐 `PreferredMinimumWidth = 560 * scale`、`PreferredMinimumHeight = 420 * scale`；<br>③ 监听窗口失焦事件：当 `_settings.Current.AutoHidePanels && !_pinned` 且无打开的编辑 `Flyout` / 文件对话框时自动隐藏窗口，兑现设置页承诺；<br>④ 为 `EditTodoAsync` 的 `Flyout` 补齐主题化 `FlyoutPresenterStyle`（`BgElevated`、`Border`、`CardCorner`、`Padding 16`）。 | 分类栏宽自适应 `168–188`；顶栏高 `44`、二级筛选栏高 `42`；支持全键盘 `↑/↓` 选行、`Space` 完成、`Enter` 编辑、`Delete` 删除（底部 `34` 高撤销提示条停留 `5s`）、`⌘N / Ctrl+N` 新建。 |
| **拼图与长图分页 (`Collage` & `Pager`)** | ① **移除 `CollagePanelView.swift:195` 的 `.premiumPanelBackground()`**，改为直角贴合系统标题栏的 `PanelBackdrop(level: .base)`，消除标题栏下方 `18–22pt` 圆角缺口；<br>② 顶部状态提示胶囊改用主题 `PanelFeedbackBanner`（响应像素/粗野主义直角）。 | ① `CollageWindow` 补齐 `PreferredMinimumWidth = 940 * scale`、`PreferredMinimumHeight = 600 * scale`；<br>② 实现 `CollageWindow.ApplyLanguage()` 并在 `App.cs:790` 注册；<br>③ **重构长图智能分页**：废弃盲切纯文本 `ContentDialog`，对齐 macOS 在顶栏左侧加入 `[拼图版式 | 长图分页]` 分段切换，在主画布实时绘制长图 + 蓝色虚线切分线 + 页码尺寸胶囊，右栏切换为目标比例卡片与分页列表（支持单页复制 `Ctrl+C` 与全量导出 `Ctrl+S`）。 | 窗口默认 `1100 × 720`（最小 `940 × 600`）；顶栏高 `52`、左图源栏宽 `212`、右检查器宽 `252`；宫格拼图与长图智能分页双工作区在双端拥有完全一致的三栏可视化体验。 |
| **同步 HUD 与拓扑图 (`SyncHUD` & `SyncDeviceMap`)** | ① `SyncHUDCardSurface` 改用 `PanelChromeShape(role: .card)` + `PanelChromeBorder` + 主题感知阴影（像素硬阴影、粗野主义 0 阴影、赛博切角）；<br>② `SyncHUDController.place()` 距屏幕右上角安全区留出明确边缘间距；<br>③ `SyncDeviceEditor` 输入框换为 `PanelTextField`。 | ① `SyncHudWindow.cs:206` 发送失败图标色由 `_palette.Warning` 改为 `_palette.Danger`，与接收失败及 macOS 保持语义一致；<br>② `SyncHudWindow` 接收/取消按钮迁移至可聚焦按钮原语（仍保持窗口 `PreventActivation` 不抢前台焦点）。 | 右上角非抢焦浮层卡片实宽 `348`、卡片间距 `8`、距离工作区右上角 `12`、底部进度条高 `4`、最多并列 3 张传输卡 + 折叠计数条。 |
| **确认框与识别结果弹窗 (`Alerts` & `TextResultDialog`)** | ① **`SettingsPanelView+HistoryStorage.swift:514` 清空历史废弃 `NSAlert.runModal()`**，改用设置窗口内非阻塞主题遮罩确认框（对齐 `HistoryDeleteConfirmationDialog`）；<br>② `NonModalAlert.swift:55` 补齐 `window.appearance = PanelTheme.nsAppearance`；<br>③ `NonModalUpdateUserDriver.swift:41` 去掉 `"Update Error!"` 感叹号。 | ① **`TextResultDialog.cs`**：补齐 `dialog.RequestedTheme = palette.ElementTheme` 与 `ApplySystemControlTheme(panel, palette)`；将拥挤的 5+3 双排按钮重排为清爽顶栏（左：`目标语言 112` + `翻译` + `恢复原文`；右：`结构化复制 ▾` 下拉菜单收纳 Markdown 表格/TSV/去行号代码/保存 TXT + `⚙ 接口配置` 图标按钮）；<br>② 抽离通用面板内主题确认框 `PanelConfirmationView`，替换 `SettingsWindow` 内的原生 Win32 `MessageBoxes.Confirm`（移除同步设备、退出同步、删除 AI 服务）。 | 可逆单条删除 = 零弹窗 + `5s` 撤销提示条；不可逆配置/批量清理 = 窗口内主题化遮罩确认框（不锁死全局快捷键、100% 跟随 5 套主题、默认安全焦点、`Esc` 取消）。 |

---

### 3.5 macOS & Windows 双端对齐核查与 `windows/DESIGN.md` 修订清单

- [ ] **修订 `windows/DESIGN.md` 过期条款**：更新第 2 节为「5 套形态 × 9 套配色 + 50%–100% 通用表面不透明度」；更新第 3 节设置窗口规格为「最小 `700×460`、侧栏宽 `212`（置顶搜索框）、内容限宽 `600`、分组间距 `20`、组头到卡片间距 `8`、设置行左右 `16` / 上下 `10` / 单行最小高 `44`、分隔线左右双缩进 `16`」。
- [ ] **补齐跨端缺失设置项**：① macOS 外观页补齐「面板背景图实时微缩预览条（`104pt` 高）」；② Windows 历史与存储页补齐「粘贴后保持原位」开关；③ macOS 存储用量卡补齐第 4 列「收藏（永久）」指标；④ macOS 二维码页补齐「输入文字生成 + 剪贴板图片识码」快捷栏。
- [ ] **双端控件宽度与分段数一致性验收**：检查全部 10/11 个设置分区，确认无任何 5 段 `SegmentedPicker`，且同一卡片内所有下拉框/滑块/热键框严格对齐 `124 / 168 / 220` 三档宽度槽。

---

## 四、 提交给 Neon 与 Opus 共同讨论的开放争议点（Open Debate Topics for Phase 2）

以下 5 个跨模块核心设计分歧涉及全局 Token（Neon 负责领域）与全应用键盘/焦点/动效状态机（Opus 负责领域），提请 Phase 2 三方联合辩论拍板：

### 争议点 1：设置表单行密度与卡片范式——Apple 紧凑分组卡片（`44pt`）vs Fluent 2 独立舒展行（`68epx`）如何折中？
- **背景冲突**：Fluent 2 `SettingsCard` 推荐每项独立成卡（`MinHeight = 68 epx`，卡片间距 `4 epx`，左侧每行配 `20 epx` 图标），视觉呼吸感强但纵向占地大；Apple macOS System Settings 采用无行图标的紧凑分组卡片（`.formStyle(.grouped)`，单行 `38–44 pt`，组内 hairline 分隔），高密度扫读效率高。PastePlus 目前拥有多达 11 个设置分区（快捷键、截图、Agent 单页就有 15–25 项配置）。
- **方案 A（Carbon 推荐 · 跨端统一紧凑分组卡 + 适度增高呼吸感）**：保持双端统一的分组卡片结构（不给每行加冗余前置图标），将单行 `MinHeight` 从 `42` 微调至 **`44 pt/epx`**（双行 `58 pt/epx`，垂直内边距 `10`，水平内边距 `16`），右侧强制执行 **`124 / 168 / 220`** 三档控件对齐列宽。既保留工具软件的高效一屏扫读密度，又消除目前的拥挤感与右边缘参差感。
- **方案 B（平台原生分化）**：macOS 维持紧凑分组卡片（`42–44 pt`），Windows 改为 Fluent 2 `64–68 epx` 宽裕行高与 `4 epx` 独立分卡。代价是双端截图视觉不再像同一个产品（违背 `windows/DESIGN.md` 第 0 条「视觉跟 mac，两台电脑上看到同一个产品」），且 Windows 长页面滚动距离增加约 45%。

### 争议点 2：独立工具窗口（待办 / 二维码 / 拼图 / 设置）的外壳契约（Window Chrome Contract）
- **背景冲突**：当前双端存在 **4 种混乱的窗口外壳**：① macOS 待办是无边框圆角悬浮抽屉（自绘 `×` 关闭、点击外部自动隐藏）；② Windows 待办 `UtilitiesWindow` 却是带系统标题栏与最小化/最大化按钮的普通 Win32 窗口（且未实现设置页承诺的「点击外部自动隐藏」）；③ macOS 设置是透明融合标题栏（`fullSizeContentView`），Windows 设置是普通系统标题栏；④ macOS 拼图是普通不透明系统标题栏却在内容区套了 `.premiumPanelBackground()` 圆角裁切。此外，在 `Pixel` 与 `Brutalism`（`0px` 直角）主题下，系统原生圆角标题栏如何自处？
- **待拍板决策**：建议将全应用窗口明确划分为两类契约：
  1. **边缘速查抽屉（Edge Drawers：历史面板 + 待办/二维码面板）**：双端统一采用**无系统标题栏主题化面板外壳**（自绘顶栏钉住 `Pin` 与关闭 `×`，严格遵守 `AutoHidePanels` 失焦自动收起，直角主题下调用 `SetRoundedCorners(hwnd, false)` / `0pt` mask）；**或者**若 Windows 待办保留独立工作区窗口，则必须修改「面板」设置页文案并补齐单例切换与最小尺寸限制；
  2. **重度创作与配置窗口（Workspace Windows：设置 + 拼图）**：保留系统窗口标题栏与缩放能力，内容区根视图**严禁**再套 `.premiumPanelBackground()` 圆角内裁切，统一铺满 `PanelBackdrop(level: .base)`。需 Neon 与 Opus 联合确认 Windows 待办究竟归属「边缘抽屉」还是「独立工作区窗口」。

### 争议点 3：多行说明文字的字号底线、行高与双端中文字重补偿策略
- **背景冲突**：当前双端大量使用 `11 pt/epx Medium` 作为设置行说明与脚注，微角标甚至低至 `7.5–9.5 pt`。在 macOS Retina 屏上 SF Pro / 苹方 `11pt Medium` 尚可辨认，但在 Windows 100% / 125% DPI 屏幕上，**微软雅黑 UI 没有 `Medium` 字重（`Medium` 直接回退为 `Regular`，`SemiBold` 直接跳到 `Bold`）**，`11 epx` 多行灰字显得偏小发虚；而 Fluent 2 官方 `Caption` 为 `12 / 16 epx`、`Body` 为 `14 / 20 epx`，Geist `copy-13` 为 `13 / 18 px`。
- **待拍板决策**：
  1. 全局字号绝对底线是否锁定为 **`10 pt/epx`**（仅限 `NEW / BETA / ⌘1` 等胶囊微标），正文辅助说明（`captionFont`）是否从 `11` 上调至 **`11.5` 或 `12 pt/epx`（固定行高 `16–17`）**，设置行主标题是否从 `13` 微调至 **`13.5`（或 Windows 端 `14`）**？
  2. **渐进式披露文案分流准则**：建议立下硬规矩——设置行内 `detail` **最多 1 行（≤ 28 个汉字 / ≤ 55 英文字符）**，只写「开启/关闭后的直接状态或副作用」；凡涉及原理解释、目录规则、权限指引的长段落，一律收进标题旁的 `?` `HelpBadge` 气泡或分组底部的 `Footnote`，彻底消灭卡片内三四行小字撑破行高节奏的现象。

### 争议点 4：5 套主题下表单输入与下拉控件的自绘边界（Custom-Themed Controls vs Native System Controls）
- **背景冲突**：在「默认现代」形态下，macOS 原生 `.pickerStyle(.menu)` 与 WinUI `NumberBox` 尚算协调；但一旦切换到「流光玻璃」「赛博朋克（切角）」「像素背包（0 圆角斜面）」「粗野主义（0 圆角高对比粗框）」，macOS 的 15+ 处 `.roundedBorder` `TextField`、原生菜单 `Picker` 以及 Windows 的原生 `TextBox`（`HotKeyBox`、Agent 编辑器）立即暴露出圆角、描边与焦点环的剧烈割裂。
- **待拍板决策**：Phase 3 代码改造中，我们应当：
  - **路线 1（全面主题化封装 · Carbon 推荐）**：双端统一提供自绘外框但保留原生文本编辑内核的 `PanelTextField`、`HotKeyRecorder` 与统一宽度的 `PanelMenuPicker`（外框全部走 `PanelChromeShape(role: .control)` + `fieldFill` + 主题聚焦环，点击后依然弹出系统原生 `NSMenu` / `MenuFlyout` 以保留原生菜单手感与无障碍支持）；
  - **路线 2（仅修输入框与热键框）**：只替换最刺眼的 `.roundedBorder` `TextField` 与 `HotKeyBox`，macOS 下拉 `Picker(.menu)` 保持系统原生外观不动。需与 Neon 的全局组件 Token 改造范围对齐。

### 争议点 5：全应用破坏性操作与非模态弹窗的交互状态机统一（与 Neon / Opus 协同）
- **背景冲突**：当前应用内并存 **5 种反馈/确认形态**：① `PanelFeedbackBanner` 底部撤销条（待办/二维码/单条历史删除）；② 窗口内带半透明遮罩的 `HistoryDeleteConfirmationDialog` / `DeleteConfirmationView`（Windows 清空历史、主面板批量删除）；③ macOS `NSAlert.runModal()`（macOS 设置页清空历史——**阻塞全局热键**）；④ macOS `NonModalAlert`（同步移除设备/退出同步、Sparkle 更新提示）；⑤ Windows 原生 Win32 `MessageBoxes.Confirm/Error`（同步移除设备/退出同步、删除 AI 服务、迁移数据目录——**阻塞窗口且无主题**）。
- **待拍板决策**：建议与 Opus 的 `Esc` 分层状态机及 Neon 的 `DeleteConfirmationDialog` 合并，确立全应用唯一的两级破坏性操作规范：
  1. **单条可逆删除**（单条历史、单条待办、单个二维码、拼图单格移除）：**零确认弹窗**，立即执行并在当前面板底部弹出 `5s` 带「撤销」的 `PanelFeedbackBanner`；
  2. **不可逆动作**（清空历史、移除同步设备、退出同步、删除含密钥的 AI 服务、迁移数据目录）：双端统一采用**宿主窗口内非模态主题化遮罩确认框 `PanelConfirmationDialog`**（泛化现有 `DeleteConfirmationView`：支持自定义标题、说明、可选复选框、危险主按钮动词；`Tab / ← / →` 切换按钮，默认焦点在「取消」，`Esc` 关闭遮罩，`Enter` 执行当前焦点按钮，绝不阻塞后台全局快捷键，100% 适配 5 套主题）；`NonModalAlert` 仅保留给「无宿主窗口可见时」的后台更新错误提示。
