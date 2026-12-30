# PastePlus for Windows 设计规范

Windows 版写界面时照这份文档做：间距、排版、字号、圆角、颜色、图标、动效、交互和文案。
设计令牌的跨端机读真源是 `docs/design-tokens.json`（完整规范见 `docs/ui-review/DESIGN-SYSTEM-SPEC.md`），并与 mac 版 Swift 源码
（`Sources/PastePlus/PanelDesign.swift`、`PanelComponents.swift`、`AppIcon.swift`、`SettingsPanelView.swift`、`HistoryCardContent.swift`，
以及 `Sources/PastePlusCore/DomainModels.swift` 里的布局常量）保持单测锁死一致。
`docs/design-tokens.json` 或 mac 源码改了而这里没跟上时，以 `docs/design-tokens.json` 与源码为准，并顺手把本文改对。

---

## 0. 取舍原则

遇到冲突时按下面的顺序判断：

1. **视觉跟 mac**：颜色、字号、间距、圆角、阴影、组件外形、信息结构（卡片里放什么、设置怎么分组）都和 mac 一致。
   用户在两台电脑上看到的应该是同一个产品。
2. **手感跟 Windows**：快捷键、右键菜单、键盘焦点、托盘、通知、窗口激活、DPI 缩放、无障碍按 Windows 习惯做。
   不把 mac 的操作方式硬搬过来（例如不显示 ⌘ 符号，不要求用户在“菜单栏”里找图标）。
3. **看起来一样比数值一样重要**：Windows 渲染和 mac 有差别（中文字重、阴影、像素对齐）。
   数值照搬后在虚拟机截图里明显不像时，可以微调，但要在代码注释里写原因，并记到 `HANDOFF.md`“与 mac 的差异”。
4. **做不到就简化，不要将就模仿**：mac 的某个效果在 WinUI 上做不出来或代价太大时，换成更朴素、干净的做法，
   并在 `HANDOFF.md` 记录。不要拼一个“差不多但有瑕疵”的仿制品。
5. **不用 WinUI 默认外观**：面板和设置窗口里的按钮、输入框、分段选择都按本文自己画（`PanelControls`）。
   设置窗口里允许用系统 `ToggleSwitch`、`NumberBox`、`MenuFlyout`、`ContentDialog`，但颜色要改成我们的 token（参考 `SettingsWindow.Build()` 对 ToggleSwitch 的处理）。
   **不使用 Windows 系统强调色**，强调色永远是 `Palette.Accent`。
6. **mac 没有的新界面**：先用已有组件拼；需要新组件时用本文的 token 构造，放进 `PanelControls`，并在本文第 6 节补一条。

---

## 1. 单位与字体

- **mac 的 pt = WinUI 的有效像素（epx），数值 1:1 照搬**。现有界面就是这样对齐的，截图对比已确认大小一致。
- **字体不设置 `FontFamily`**，用系统默认（Segoe UI Variable，中文回退微软雅黑 UI）。mac 的 `.rounded` 字形在 Windows 上没有对应，不要找圆体替代。
- 等宽字体（颜色值、快捷键、技术信息）：`new FontFamily("Cascadia Mono, Consolas")`。
- 图标：设置侧栏和截图工具栏用 `LineIcon`（与 mac 相同的 Lucide 矢量图标，见第 5 节）；其余用图标字体 `FontIcon`（Windows 11 是 Segoe Fluent Icons，Windows 10 自动回退 Segoe MDL2 Assets），不要写死字体名。

### 字号表

| 角色 | mac token | 字号 / 行高 | 字重 | 用在 |
| :--- | :--- | ---: | :--- | :--- |
| 页面标题 | `pageTitleFont` | 22 / 28 | SemiBold | 设置页每个分区的大标题 |
| 小节标题 | `sectionTitleFont` | 14 / 20 | SemiBold | 空状态标题、主题形态卡标题、弹窗标题 |
| 正文 / 行标题 | `bodyFont` | 13 / 19（行标题 18） | Regular | 卡片预览文字、搜索框输入、设置侧栏项、`SettingsRow` 左侧标题 |
| 标签与行说明 | `labelFont` | 12 / 16 | SemiBold（控件）/ Regular `TextMuted`（说明与脚注） | 按钮文字、筛选胶囊、状态胶囊、提示条、设置分组标题、卡片类型名；设置行说明与分组脚注统一 12 / 16 Regular `TextMuted` |
| 辅助说明 | `captionFont` | 11 / 15 | Medium（分段选择 SemiBold） | 分段选择、链接域名、次级元信息、表单字段小标签 |
| 等宽工具 | `utilityFont` | 11 / 15 | Medium | 快捷键标签、版本号、路径 |
| 微型 | — | 10 / 14 | Medium / SemiBold | 卡片时间、卡片底部来源和长度、角标胶囊（**禁止用 `TextDim` 承载可读文字**，最低使用 `TextMuted`） |

- **最小字号 10**。mac 有几处 9pt（文件卡片的大小和时间），Windows 上中文 9 像素发糊，统一用 10。
- **中文字重的坑**：微软雅黑只有 Light / Regular / Bold。`Medium` 显示成 Regular，`SemiBold` 显示成 Bold。
  所以中文的层级**主要靠颜色**（`TextPrimary` / `TextSecondary` / `TextMuted`）区分，不靠 Medium 和 Regular 的差别；
  SemiBold 只用在上表规定的位置，不要给正文、说明加粗。
- 单行文字一律 `TextTrimming = CharacterEllipsis`，胶囊、按钮、卡片头部不允许折行。
- 设置行说明只占一行（12 / 16 Regular `TextMuted`）；脚注和弹窗里的多行说明设 `TextWrapping = Wrap`，12 号行高 16（11 号行高 15）。其他地方不手调行高。

---

## 2. 颜色

**跨端机读真源是 `docs/design-tokens.json`，Windows 实现唯一来源是 `src/PastePlus.App/Views/Palette.cs`**，与 mac `ThemeCatalog` 的 **5 套主题形态（`ThemeStyle`）× 9 套配色（`ThemePaletteId`）**一一对应，并保留每套形态下独立的「跟随系统」深浅色自动映射与旧版 `AppTheme` 迁移兼容：

### 5 套主题形态

| 形态 (`ThemeStyle`) | 中文名 | 英文名 | 几何与材质特征 |
| :--- | :--- | :--- | :--- |
| `Standard` | 默认现代 | Standard | 柔和同心圆角（Panel 20 / Card 12 / Control 8）、自然柔影 |
| `Glass` | 流光玻璃 | Liquid Glass | 更大圆角（Panel 24 / Card 14 / Control 10）、透光镜面与冰蓝/曜石磨砂渐变 |
| `Cyberpunk` | 赛博朋克 | Cyberpunk | 紧凑利落小圆角（Panel 14 / Card 8 / Control 6）、等宽标签、双段撞色竖条 |
| `Pixel` | 像素背包 | Pixel Pack | 0 圆角直角、`#596681` 单层像素边框、`#0B0D18` 硬偏移阴影、按下禁缩放改硬影下沉 |
| `Brutalism` | 粗野主义 | Brutalism | 0 圆角直角、0 阴影高对比、6px 实色强调竖条、按下禁缩放 |

### 9 套配色方案

| 配色 ID | 中文名 | 英文名 | 所属形态 | 深/浅 | 核心视觉特征 |
| :--- | :--- | :--- | :--- | :---: | :--- |
| `ink` | 暗夜墨色 | Midnight Ink | `Standard` | 深 | 深色默认，紫蓝强调 `#BB9AF7` |
| `paper` | 晨雾微光 | Morning Paper | `Standard` | 浅 | 浅色默认，靛蓝强调 `#4C62CC` |
| `sakura` | 绯樱和纸 | Sakura Paper | `Standard` | 浅 | 暖粉和纸底，绯樱玫瑰强调 `#C73A6D` |
| `glassLight` | 冰蓝流光 | Frosted Ice | `Glass` | 浅 | 透光冰蓝磨砂，清澈蓝强调 `#006AD6` |
| `glassDark` | 曜石流光 | Obsidian Glass | `Glass` | 深 | 深色曜石流光，亮蓝强调 `#3EA6FF` |
| `cyberNight` | 夜城霓虹 | Night City | `Cyberpunk` | 深 | 深黑底 + 霓虹黄 `#FCEE0A` / 赛博青强调 |
| `pixelNight` | 暗夜地牢 | Retro RPG | `Pixel` | 深 | 复古靛蓝底 + 金黄强调 `#FFD35A` + 硬偏移阴影 |
| `brutalDark` | 暗黑工业 | Carbon Signal | `Brutalism` | 深 | 纯黑 `#0A0A0A` 高对比 + 工业橙红强调 `#F25C2A` |
| `brutalLight` | 报刊白纸 | Newsprint | `Brutalism` | 浅 | 暖白报刊纸底 `#F5F3EC` + 朱红强调 `#C93218` |

代码里不出现裸色值（例外见本节末尾）。需要新颜色时先更新 `docs/design-tokens.json` 与双端 `ThemePalette` / `Palette`，否则用透明度从现有 token 派生。

### token 的用途

| token | 用途 |
| :--- | :--- |
| `BgBase` | 面板底色、设置窗口内容区底色（半透明模式下由 `ApplyWindowBackdrop` 叠加原生亚克力或磨砂渐变） |
| `BgElevated` | 卡片、设置分组卡片、提示条、分段选择的选中块 |
| `BgHighlight` | 控件常态底色：带底图标按钮、搜索框、状态胶囊、输入框 |
| `BgHover` | 按钮悬停底色、筛选胶囊与列表项悬停；步进按钮底（@0.6） |
| `BgSidebar` | 设置窗口侧栏 |
| `TextPrimary` | 标题、正文、选中项文字、以及 `Accent@0.12–0.14` 胶囊内文字 |
| `TextSecondary` | 设置分组标题、状态胶囊、图标按钮常态图标、卡片次级标题 |
| `TextMuted` | 说明文字、脚注、未选中项、时间、占位符（可读文字的最低亮度档） |
| `TextDim` | **仅限**装饰性图标、禁用态图标、拖拽握把与未激活装饰竖条（**严禁承载可读文字**） |
| `Border` | 控件描边（mac 叫 hairline）、卡片常态描边、面板内分隔线 |
| `BorderSubtle` | 设置分组卡片描边、设置行分隔线、分段选择外框 |
| `Accent` | 选中、键盘焦点环、主按钮、开关打开、滑块填充、搜索框聚焦图标 |
| `AccentSecondary` | 链接卡片的域名、选中竖条渐变的尾色 |
| `AccentForeground` | 实底主按钮（`Accent` 底）上的文字、勾选框对勾、开关打开时的滑块圆点（`ToggleSwitchKnobFillOn`） |
| `Danger` / `DangerFill` / `DangerForeground` | `Danger` 用于危险文字与图标；破坏性实底主按钮必须使用 `DangerFill` + `DangerForeground`（`#FFFFFF`），保证暗色主题对比度 ≥ 4.5:1 |
| `Success` / `SuccessForeground` | 成功提示色；实底成功圆徽/按钮上的对勾与文字必须使用 `SuccessForeground`（如已完成待办对勾） |
| `Warning` | 收藏星标、权限告警圆点、容量风险提醒 |
| `KindText` / `KindLink` / `KindImage` | 卡片类型名、筛选胶囊的小圆点（`Palette.KindTint`） |
| `QrTint` | 二维码图标、筛选点与详情强调色 |
| `SelectedFill` / `PressedFill` | 小控件选中填充（常规 `Accent @0.14`，像素硬阴影主题用实色 `BgHighlight`）；按下填充（常规 `Accent @0.20`，像素主题用实色 `BgHover`） |
| 几何与特征 token | `PanelCorner`、`PopoverCorner`、`CardCorner`、`HangingCardCorner`、`TileCorner`、`ControlCorner`、`SegmentedThumbCorner`、`ThemePreviewCorner`、`MediaCorner`、`PillCorner`、`WindowOuterCorner`、`SelectionBorderWidth`、`AccentBarWidth`、`ElevatedShadowOpacity`、`ShadowColor`、`SurfaceOpacity`、`IsTranslucent`、`SupportsTranslucency`、`UsesWindowAcrylic`、`UsesHardShadow`、`UsesMonospaceLabels`、`UsesFlatSelectionAccent` |

### 通用表面不透明度（`ThemeStyleSurfaceOpacity`）

- **全部 5 套主题形态均支持 50%–100% 表面不透明度**（`SupportsTranslucency == true`），按 `ThemeStyle` 独立持久化在 `AppSettings.ThemeStyleSurfaceOpacity`（取值 `0.50–1.00`，步进 `0.05`，兼容旧版 `ThemeSurfaceSolidity` 迁移），由 `ThemeSurfaceOpacity` 统一夹紧与计算有效透明度。
- 当 `SurfaceOpacity < 0.995`（`IsTranslucent == true`）时，普通窗口通过 `PanelControls.ApplyWindowBackdrop` 自动启用 `DesktopAcrylicBackdrop`（受 `DesktopAcrylicController.IsSupported()` 保护，且绝不覆盖 `FloatingWindow` 的 `TransparentBackdrop`），并在系统不支持亚克力时自动回退为不透明底色（`Glass` 回退为不透明对角磨砂渐变）。

### 固定的透明度与描边配方

同一种状态在所有组件里用同一个配方，不要每个控件各调一个值。

| 状态 | 配方 |
| :--- | :--- |
| 选中填充（小控件） | `Palette.SelectedFill`（常规 `Accent @0.14`，像素硬阴影主题实色 `BgHighlight`） |
| 按下填充（小控件） | `Palette.PressedFill`（常规 `Accent @0.20`，像素硬阴影主题实色 `BgHover`） |
| 实底按钮悬停 / 按下 | `Palette.SolidButtonFill(fill, foreground, pressed)`：按前景色明暗叠加反色层（悬停 `0.08` / 按下 `0.14`），交互时文字对比度只升不降 |
| Tier A 控件选中描边（筛选胶囊、顶栏开关按钮、主题形态卡、配色芯片） | `Accent @1.0`（`Palette.ControlSelectedBorderOpacity = 1.0`），线宽 `SelectionBorderWidth`（常规 `1.5`，像素/粗野主义 `2.0`） |
| Tier B 内容卡片选中（历史卡片、托盘项、收藏夹卡片） | 保持 `BgElevated` 抬升底色（非像素叠 5% 强调柔光 `Palette.CardSurfaceBrush`，严禁浅色模式替换为半透明 `SelectedFill`）+ `Accent @0.80`（`Palette.CardSelectedBorderOpacity = 0.80`）描边 + `AccentBarWidth` 左侧竖条 |
| 设置侧栏导航项 | 常态、悬停、选中均**零描边**，单色图标；常态透明底（取悬停色的透明版，`SurfaceButton` 统一处理；用透明黑会在过渡中途闪一层灰），悬停 `BgHighlight`，选中 `SelectedFill` + `TextPrimary SemiBold`（仅赛博朋克/粗野主义附加左侧竖条） |
| 图标按钮悬停描边 | `Accent @0.48` |
| 分段选择选中块描边 | `Accent @0.38` |
| 搜索框聚焦描边 | `Accent @0.75` |
| 输入框聚焦描边 | `Accent @0.60`；校验失败 `Danger` |
| 主按钮描边 | `Accent @0.72` |
| 需要注意的卡片 / 控件描边 | `Danger @0.75` / `@0.70`，线宽 1.5 |
| 未选中筛选圆点 / 未选中竖条 | 类型色 `@0.55` |
| 强调色胶囊底（`BETA`/`NEW`/`默认`/`已自定义`） | 底色 `Accent @0.12–0.14`（或 `SelectedFill`），**文字必须使用 `TextPrimary`（SemiBold/Bold）**，禁止在浅强调底上叠加 `Accent` 文字 |
| 语义徽章底 | 语义色（`Danger` / `Warning` / `Success`）`@0.10–0.14` |
| 禁用状态（控件与设置行统一） | 整体 `Opacity = Palette.DisabledOpacity`（**`0.40`**） |

### 阴影

统一经由 `Palette.ApplyShadow` 应用到 `RoundedShadow`（Composition DropShadow）：

| 用途 | 深色主题（ink / glassDark / cyberNight） | 浅色主题（paper / sakura / glassLight） | 模糊半径 | 下移 |
| :--- | ---: | ---: | ---: | ---: |
| 面板（卡片栏整体） | 0.42 | 0.13 | 30 / 24 | 14 |
| 卡片常态 | 0.10 | 0.045 | 5 | 3 |
| 卡片选中 | 0.22 | 0.11 | 9 | 3 |
| 浮层（提示条、菜单） | 0.32–0.34 | 0.11–0.13 | 12 | 4 |
| 设置分组卡片 | 0.10 | 0.045 | 6 | 1 |

- **粗野主义（`Brutalism`：`brutalDark` / `brutalLight`）**：`ElevatedShadowOpacity = 0`，完全关闭阴影；`RoundedShadow.Update` 在 `opacity <= 0` 时清空底板画刷与阴影，不残留底板色块。
- **像素背包（`Pixel`：`pixelNight`）**：`UsesHardShadow = true`，使用 `#0B0D18` 硬偏移阴影（`radius: 0`，`offsetX: 3`，`offsetY: 3`）；按钮使用 2×2 实色硬影并在按下时下沉收起。
- **半透明表面（`IsTranslucent` / `Glass`）**：`ApplyShadow` 先通过 `Palette.OpaqueComposite(fill, BgBase)` 合成不透明底板，避免半透明底板在 Composition Layer 上产生发灰伪影。
- 钉图的主题色阴影由 `PinShadow` 自己画：按高斯模糊后的边缘算（贴边处约为设定浓度的一半），和 mac 的 `CALayer` 阴影一样淡。
- 常规主题阴影颜色为黑色；WinUI 的阴影比 mac 看起来硬一些，宁可淡也不要重。

**例外**：颜色值卡片的色块用记录本身的颜色（`ColorValue`）；收藏夹分组色点/色带取自 `ClipboardGroupPalette` 固定分组色板。设置侧栏导航图标为单色（`TextMuted` / `Accent`），不再使用彩色图标底。

---

## 3. 间距

基础刻度：**4 / 8 / 12 / 16 / 24**（mac `spacingXS…XL`）。新组件只用刻度值。
下表是 mac 组件里的具体数值，做同一个组件时照抄，不要“取整”到刻度。

### 历史面板（卡片栏）

| 项 | 值 |
| :--- | :--- |
| 顶栏高度 | 44 |
| 顶栏与卡片区之间 | 1 像素 `Border` 分隔线 |
| 卡片尺寸 | 176 × 176（与晾衣架相同） |
| 卡片间距 | 12 |
| 卡片行左右内边距 / 上下内边距 | 20 / 12 |
| 面板总高 | 44 + 1 + 176 + 12 × 2 = 245 |
| 顶栏内元素间距 | 12（分组之间）、8（同组内） |
| 提示条 | 高 34，距面板底 12，水平居中 |

### 卡片内部（`HistoryCardContent`）

| 区域 | 内边距 | 内容 |
| :--- | :--- | :--- |
| 头部 | 左右 12，上 10，下 6 | 类型名（12 SemiBold，类型色）· 时间（10，`TextMuted`）· 右侧收藏星 / 类型小图标 |
| 预览 | 左右 12 | 文本 13 号最多 5 行；链接先一行域名（11 SemiBold，`AccentSecondary`）再最多 4 行；图片等比缩放，6 圆角，`BgHighlight` 垫底 |
| 底部 | 左右 12，上 8，下 10 | 左：来源应用；右：长度（都是 10 号，`TextMuted`） |

头部元素间距 8（文件卡片 5）。颜色值卡片整张填该颜色，文字按明暗自动用深色或浅色（`ColorValue`）。

### 晾衣架

全部在 `PastePlus.Core/Presentation/Clothesline.cs`（对应 mac `ClotheslineLayout`）：卡片 176、间距 14、两端留白 40、工具条预算 46、
横杆距顶 10、横杆粗 6、挂点间隙 4、夹子避让 16、阴影余量 28、最大倾角 1.6°。改动先改 mac，再同步这里。

### 设置窗口

数值在 `PastePlus.Core/Presentation/SettingsLayout.cs`，改布局先改这里。

| 项 | 值 |
| :--- | :--- |
| 窗口 | 默认 812 × 600，最小 700 × 460；在鼠标所在的屏幕上打开，已经在这块屏幕上就不动 |
| 侧栏 | 宽 212，右侧 1 像素分隔线；搜索框和侧栏项高 32 |
| 侧栏项 | 常态无框无底；选中、悬停的底色和点击范围占满整行；`BETA` 标记和 6 × 6 提醒圆点可同时出现（权限类提醒用 `Warning`） |
| 阅读列 | 最宽 600，页边距左右 24、上 24、下 28 |
| 分组之间 | 20；分组标题、卡片、脚注间距 8 |
| 设置行 | 左右 16，上下 10；单行最小高 44，带说明 56 |
| 行标题 / 说明 | 13 Regular / 12 Regular `TextMuted`，说明只占一行（超出省略并给提示），长说明放进标题旁的“?” |
| 右侧控件槽 | 高 30；紧凑 124、标准 168（下拉、快捷键框）、宽 220（滑块 136 + 8 + 数值 44 + 8 + 重置 24；长名称下拉）；规则卡片里的快捷键框 152 |
| 选文件夹的行 | 当前路径写在说明行（中间省略，完整路径在提示里），右侧「重置」（改过才有）+「更改…」 |
| 分段与下拉 | 2～4 个选项用分段，5 个以上用下拉（按钮显示当前值，菜单打勾） |
| 规则卡片 | 快速操作、快速截图预设：一张卡片，每条两行。上行是下拉 / 名称和右上角删除，下行是附加项和右下角快捷键框 |
| 提示条 | 内容列底部；撤销条 5 秒（`Ctrl+Z`），错误和警告 8 秒 |
| 主题卡网格 | 两层选择器：第一层 5 套主题形态卡（响应式 2/3 列网格，最小宽 145、间距 12、内边距 10、最小高 86，基于 `SurfaceButton` 支持 Tab / 方向键）；第二层对应形态的配色方案芯片（含跟随系统）；下方附全 5 套形态通用的表面不透明度滑块（50%–100%，`ThemeStyleSurfaceOpacity`，拖动期间仅原地更新不重建视觉树） |

设置里的快捷键框录到不能用的组合时，原因写在框外的状态行里。

### 工具窗口与弹窗

| 窗口 | 规格 |
| :--- | :--- |
| 待办与二维码 `UtilitiesWindow` | 全应用一个；默认 640 × 620，最小 560 × 420；贴鼠标所在屏幕左侧或右侧。快捷键同一页再按一次收起，换页直接切换，被盖住时叫到前面。`Esc` 和失焦只隐藏，输入保留 |
| 失焦自动隐藏 | 跟随「点击外部自动隐藏」；钉住、有弹出框或菜单、保存对话框开着、正在拖入时不隐藏（`UtilitiesPanelPolicy`） |
| 待办编辑弹出框 | 宽 340，`BgElevated` + `Border` + `CardCorner`，内边距 16；优先级用分段；只有保存、取消、`Esc` 丢掉输入，其他方式关掉下次接着编辑 |
| 拼图 `CollageWindow` | 默认 1100 × 720，最小 940 × 600；比例用下拉；`Esc` 先取消格子选中，再按才关窗；切换语言立即生效 |
| 识别结果 `TextResultDialog` | 跟随主题深浅色；顶栏左「目标语言 112 + 翻译 + 恢复原文」，右「结构化复制」菜单（含保存 TXT）+ 接口配置齿轮 |

---

## 4. 圆角

圆角由 `Palette` 主题形态 token 驱动，与 `docs/design-tokens.json` 同心收敛（`Standard` 对应 `ink`/`paper`/`sakura`，`Glass` 对应 `glassLight`/`glassDark`，`Cyberpunk` 对应 `cyberNight`，`Pixel / Brutalism` 对应 `pixelNight`/`brutalDark`/`brutalLight`）：

| 角色 | token | Standard | Glass | Cyberpunk | Pixel / Brutalism |
| :--- | :--- | ---: | ---: | ---: | ---: |
| 面板（卡片栏外框） | `PanelCorner` | 20 | 24 | 14 | 0 |
| 浮层与弹窗（确认框、编辑浮层） | `PopoverCorner` | 16 | 20 | 12 | 0 |
| 卡片、设置分组卡片、晾衣架挂卡、提示条、空状态 | `CardCorner` / `HangingCardCorner` | 12 | 14 | 8 | 0 |
| 紧凑方格与列表瓦片（托盘图格、收藏夹瓦片） | `TileCorner` | 8 | 10 | 6 | 0 |
| 控件（按钮、输入框、分段选择外框） | `ControlCorner` | 8 | 10 | 6 | 0 |
| 分段选择的内部滑块 | `SegmentedThumbCorner` | 6 | 8 | 4 | 0 |
| 主题预览缩略条 | `ThemePreviewCorner` | 4 | 6 | 2 | 0 |
| 卡片内媒体 / 图片 | `MediaCorner` | 6 | 6 | 4 | 0 |
| 胶囊（筛选、状态、搜索框、角标） | `PillCorner` | 16（胶囊） | 16（胶囊） | 6 | 0 |
| 无边框亚克力外窗圆角（对齐 Win11 DWM） | `WindowOuterCorner` | 8 | 8 | 8 | 0 |

- **嵌套时内圆角 = 外圆角 − 两者之间的内边距**（不小于 0），严禁内圆角 ≥ 外圆角。
- 无边框独立窗口（卡片栏、托盘、收藏夹网格等）在切换主题时通过 `WindowHelper.SetCornerPreference(hwnd, palette.PanelCorner > 0)` 同步 Windows 11 DWM 窗口圆角偏好：`Standard` / `Glass` / `Cyberpunk` 使用 `WindowOuterCorner = 8` 贴合系统 8epx 裁切，`Pixel` / `Brutalism` 关闭系统圆角以保持 0px 锐利直角。
- 设置窗口是系统窗口，窗口自身圆角交给 Windows 11，不要自己画。

---

## 5. 图标

- 线性图标，注释写清对应 mac 的哪个图标。两种来源，不在业务代码里写字形码或路径：
  - `LineIcon` + `LineIcons`：与 mac 同版本的 Lucide 路径，尺寸和粗细跟 mac 一致。设置侧栏、截图工具栏、同步图上的 Tailscale 标记用它；同一排图标不要混用两种来源。
  - `FontIcon` + `PanelControls.Icons`：系统图标字体，其余界面用。
- 不用 emoji，不用彩色位图图标（应用自身图标和来源应用图标除外）。
- 尺寸（字形 / 容器），对应 mac `AppIconSize`：

| 尺寸 | 字形 | 容器 | 用在 |
| :--- | ---: | ---: | :--- |
| xs | 10 | 16 | 行内、状态胶囊、卡片小图标、清空搜索 |
| sm | 12 | 20 | 提示条徽章、菜单项、紧凑按钮 |
| md | 13 | 24 | 设置侧栏、标准列表、紧凑微型热区（`24 × 24`） |
| lg | 15 | 28 / 30 | 紧凑工具栏（`28 × 28`）/ 标准操作区（`30 × 30`） |
| xl | 22 | 44 | 空状态徽章 |

- 紧凑顶栏图标按钮固定 **28 × 28**（字形 13～14）；截图工具栏按钮 **28 × 28**（`LineIcon` 15），第二行胶囊里的图标 10、左右内边距 6；设置页与标准表单区图标按钮默认 **30 × 30**。
- 图标颜色：常态 `TextMuted` 或 `TextSecondary`，装饰 `TextDim`，选中 / 聚焦 `Accent`，危险操作 `Danger`。
- Segoe Fluent 的字形视觉上比 Lucide 略大，同尺寸看起来偏重时可以小 1 号。

---

## 6. 组件

都在 `src/PastePlus.App/Views/PanelControls.cs`（设置窗口专用的在 `SettingsWindow.cs` 末尾）。业务视图里不散写样式，需要的样式先加成组件。所有自定义交互控件须基于真实 WinUI `Button`（`SurfaceButton` / `InteractiveSurfaceButton`）以保留 Tab 焦点环、键盘激活与 UIA 语义，不再用裸 `Border + Tapped` 伪按钮。

托盘紧凑窗口宽 **360**、高 **440**（与 mac 菜单栏面板同宽，也是「跟随光标」形态的面板）：顶行紧凑筛选胶囊（无圆点、左右 8），下一行高 **28** 的搜索胶囊 + 右侧删除 / 完整历史 / 设置三个 **28 × 28** 无框 `ToolbarGhostIconButton`，再下面是记录列表；图片两列纯缩略图方格、每格 **`168 × 168`**（`TrayPanelLayout.TileSide`，`TileCorner`），收藏页下方为单列高密度等高双行卡。键盘选中项保持 `BgElevated` 表面 + `Accent @0.80`（`SelectionBorderWidth`）描边。正从其他设备接收的内容也列在里面，不能选中，键盘移动时跳过。

截图工具条沿用主题浮层，内边距 8、圆角 `PopoverCorner` / `CardCorner`、工具按钮统一 **`28 × 28`**（`CaptureButton` 基于 `SurfaceButton`，支持键盘双层焦点环与 `0.94 / 0.98` 按下微缩放），「复制」为唯一实底主 CTA（`Primary = true`），第二行操作条高 **28**；选区外的工具条贴边后可横向滚动。标注用 mac 的固定八色（定义在 `Palette.AnnotationColors`），第一阶段使用细 / 中 / 粗三档；与 mac 的连续调节不同，后续再补连续调节。文字 14 / 18 / 26 epx，线宽 2 / 3 / 5 epx。历史文本钉图卡片内容宽 340、内边距 18×14、字号 14，最长显示高度 2000；图片与截图钉图按 100% 原始像素显示，截图钉图仅保留圆角、不保留外边距与截图阴影，改用纯 Core 8 切片预乘 BGRA8 主题色高斯阴影（`ShadowPad = 12` epx，常态 `radius 5 / opacity 0.40 / offsetY 1`，悬停/拖动抬升 `radius 7 / opacity 0.55 / offsetY 1.5`，内部像素严格 `A = 0`），悬停显示 2px `Accent` 描边与右上角 20×20 圆形关闭按钮（拖动时隐藏）。

截图选区与吸附：悬停时窗口 / 子窗口切换和会话元素缓存命中都在指针移动当帧同步出框；缓存没覆盖的位置按 `elementSnapDelayMilliseconds`（默认 0 ms 即时，移动中每 20 ms 合并派发一次；范围 0–1000 ms，步进 20 ms，大于 0 时为停留后识别，设置 › 截图「选区与吸附」可调）在后台用 UI Automation（兜底 MSAA）识别界面元素，按元素 → 子窗口 → 窗口 → 全屏回落（跳过桌面壁纸宿主 `Progman` / `WorkerW`、点击穿透 / 全透明覆盖层、`Intermediate D3D Window` 等渲染宿主子窗口和分组框）；选区切换使用临界阻尼弹簧平滑形变（`Response = 0.11s`、最长 0.22s，与 mac 一致，遵循 `Motion.AnimationsEnabled`）；悬停态滚动鼠标滚轮可沿吸附层级栈逐级放大/缩小范围（每 120 刻度切 1 级，单次最多 2 级，尺寸标签临时附加 `· 类型 序号/总数` 1.5s，滚轮锁定期间采用 10 DIP 防手抖阈值）；未锁定时按 `Enter` 直接锁定当前悬停/全屏选区进入标注。

0.4.1 对齐 macOS 0.18.9：矩形圆角 0–40 epx，实际值不超过图形短边一半；文字、矩形、直线、箭头共用序号，文字以 ①–⑳ / (21)… 前缀显示，其他工具在起点上方绘制同色圆徽标，靠顶部时改放下方。文字布局统一使用 `CaptureTextLayout`，横向留边 8、纵向 5，编辑时至少预留 160 宽（小选区按可用宽度缩小），内容高于选区时保留草稿并提示。单击已有标注仅自身透明度 1→0.7→1，240 ms 一次，不显示额外选框；系统关闭动画时跳过，新建和文字提交不触发。选择状态不写入导出。

| 组件 | 规格 | mac 对应 |
| :--- | :--- | :--- |
| 顶栏无框图标按钮 `ToolbarGhostIconButton` | `28 × 28`，圆角 `ControlCorner`（8/10/6/0）；常态透明底零描边、`TextSecondary` 图标，悬停 `BgHover` + `TextPrimary`，激活 `SelectedFill` + `Accent@1.0`（`SelectionBorderWidth`）描边 + `Accent` 图标；按下缩至 `0.94`（Pixel/Brutalism 禁缩放），禁用 `0.40` | `ToolbarGhostIconButtonStyle` |
| 带底图标按钮 `IconButton` / `CreateIconButton` | 默认 `30 × 30`（紧凑顶栏 `28 × 28`），圆角 `ControlCorner`（8/10/6/0），1 像素描边；常态 `BgHighlight` + `Border`，悬停 `BgHover` + `Accent@0.48`，按下 `PressedFill` 并缩至 `0.94`（Pixel/Brutalism 禁缩放），禁用 `0.40`；内部承载 `SurfaceButton`，必须有提示文字 | `IconOnlyButtonStyle` |
| 操作按钮 `ActionButton` | 高 `30`（设置）/ `28`（紧凑与确认弹窗），左右 12，圆角 `ControlCorner`（8/10/6/0），12 SemiBold；普通：`BgHighlight` 底 + `Border` 描边；主按钮：`Accent` 底、`AccentForeground` 字、`Accent@0.72` 描边，悬停/按下走 `Palette.SolidButtonFill`（叠前景反色）；按下缩至 `0.98`，禁用 `0.40` | `CapsuleActionButtonStyle` |
| 筛选胶囊 `FilterPill` | 基于 `SurfaceButton`，高 `28`，左右 10，7 × 7 类型色圆点 + 12 SemiBold；选中 `SelectedFill` + `Accent@1.0`（`SelectionBorderWidth`）描边、文字 `TextPrimary SemiBold`；未选中透明底、`TextMuted`，悬停 `BgHover` | `PanelFilterButton` |
| 状态胶囊 `StatusChip` | 高 `28`，左右 10，`BgHighlight` + `Border`，12 SemiBold `TextSecondary` | `PanelStatusChip` |
| 搜索框 | 历史顶栏与托盘高 **`28`**（历史卡片栏宽 `200–240`，按 `PanelToolbarLayout.SearchWidth` 响应；晾衣架宽 `180`），设置侧栏高 `32`；胶囊形，放大镜聚焦变 `Accent`，有内容出清空按钮，聚焦描边 `Accent@0.75` | `PanelSearchField` |
| 提示条 | 高 34，左右 12，圆角 `CardCorner`，`BgElevated` + `Border`，浮层阴影；左 20 × 20 彩色徽章，中间 12 SemiBold 一行，可带一个文字链接操作，右侧关闭按钮 | `PanelFeedbackBanner` |
| 空状态 | 卡片表面，内边距 14，纵向间距 10：xl 徽章 → 14 SemiBold 标题 → 12 `TextMuted` 说明（居中，可换行） | `PanelEmptyState` |
| 卡片表面 | 圆角 `CardCorner`；常态 `BgElevated` + `Border` 1 像素；选中保持 `BgElevated` 抬升底色（非像素叠 5% 强调柔光 `Palette.CardSurfaceBrush`）+ `Accent @0.80`（`SelectionBorderWidth`）描边；阴影见第 2 节；选中变化 180 ms | `PasteCardSurface` |
| 选中竖条 | 宽 `AccentBarWidth`（常规 3、像素 4、粗野主义 6），上下各缩 10；未选中类型色 `@0.55` 且纵向缩到 0.78；选中走按主题区分的 `AccentGradient`（粗野主义实色 `Accent`，赛博朋克/像素双段撞色，其余 `Accent → AccentSecondary` 竖向渐变） | `PanelAccentRail` |
| 设置分组 | 标题（12 SemiBold `TextSecondary`）→ 卡片（`BgElevated`，圆角 `CardCorner`，`BorderSubtle` 描边，分组阴影）→ 脚注（12 / 16 Regular `TextMuted`） | `SettingsGroup` |
| 设置行 | 左：标题 13 Regular + 可选说明 12 / 16 Regular `TextMuted`（一行）；右：控件，垂直居中 | `SettingsRow` |
| 分段选择 | 外框高 `28`，`BgHighlight` + `BorderSubtle`，内边距 2，圆角 `ControlCorner`；内部滑块高 `24`、圆角 `SegmentedThumbCorner`（`max(0, ControlCorner − 2)`），每项最小宽 52–56、11 SemiBold；选中块 `BgElevated` + `Accent@0.38` 描边；基于 Roving TabStop 真实 `Button`（支持 `←/→/Home/End`）；严格用于 2～4 个互斥选项，5 个以上改用下拉菜单 | `SettingsSegmentedPicker` |
| 数字输入 | 高 30，圆角 `ControlCorner`，`BgHighlight` 底；右侧 −/+ 步进按钮各 24 × 24，中间 1 × 14 分隔线，单位文字 11 `TextMuted` | `SettingsNumericControl` |
| 开关 | 系统 `ToggleSwitch`，打开时填充和描边改成 `Accent`，滑块圆点强制绑定 `AccentForeground`（`ToggleSwitchKnobFillOn*`，保证黄/亮色强调主题下高对比） | `SettingsToggle` |
| 滑块 | 系统 `Slider`，经 `ApplySystemControlTheme` 统一配色：滑块与已填充轨道用 `Accent`，未填充轨道用 `Border` | `Slider` |
| 快捷键标签 | 等宽 11，左右 8、上下 3，圆角 6，`BgHighlight` 底 | 设置 → 快捷键 |
| 确认框 `PanelConfirmationView`（历史删除用 `DeleteConfirmationView` 包装） | 宽 320，外框 `PopoverCorner`；标题 14/20 SemiBold、说明 12/16 Regular、底部键盘提示 10 `TextMuted`；可选勾选框支持 `Tab`/`Space` 与 `AccentForeground` 对勾；按钮最小宽 68、高 `28`，破坏性主按钮用 `DangerFill + DangerForeground (#FFFFFF)`，默认焦点在「取消」，`Esc` 优先关闭弹窗；卡片栏、托盘、设置里加半透明遮罩 | `PanelConfirmationDialog` / `HistoryDeleteConfirmationDialog` |
| 收藏夹网格窗 `FolderGridWindow` | 独立无边框置顶复用窗口，内边距 12、外框圆角 **`WindowOuterCorner`**（配合 `WindowHelper.SetCornerPreference` 与 Win11 DWM 8epx 对齐，零裁切）、`BgElevated` + `Border`；顶部 10×10 颜色点 + 13 SemiBold 名称 + 11 号条数 + 收集 / 导出 / 编辑 / 关闭按钮；3–5 列、最多 3 行滚动，格子 108×112（圆角 `TileCorner`，预览 80 + 底部 32） | `FolderGridPopover` |
| 收藏夹浮层 `GroupEditorView` | 宽 312–380，圆角 `PopoverCorner` / `CardCorner`，`BgElevated` + `Border`；顶部文件夹图标 + 标题 + 主操作按钮 + 关闭；名称输入框、8 色 18×18 圆形色板、收集开关；卡片栏 / 托盘带遮罩，晾衣架悬浮顶部 | `GroupEditorPanel` / `GroupEditorForm` |
| 收藏夹卡片 `GroupCard` | 176×176（与记录卡片同尺寸）；头部 9×9 颜色点 + 12 SemiBold 名称 + 文件夹图标；中间 2×2 最多 4 个成员缩略拼贴；底部条数 + 更新时间 + 「点击查看 / 已打开」；晾衣架背面错开两张无阴影纸片 | `GroupCardContent` |
| 收集提示胶囊 `GroupCollectingChip` | 高 **`28`**，圆角 `min(14, PillCorner)`，色点 8×8 + 11 SemiBold 「正在收集：名称」+ `24 × 24` 可聚焦停止按钮；底色为分组色 `@0.14`，描边 `@0.45` | `GroupCollectingChip` |
| 没传完的卡片 `IncomingCard` | 176×176，底色和描边同未选中的记录卡片；头部 12 SemiBold **`TextSecondary`**「正在接收 / 等待继续」+ 时间（`TextMuted`）+ 10 号锁（`TextSecondary`）；中间 40 圆环，下面 12 号 `TextPrimary` 名称、10 号 `TextMuted` 已传的量和剩余时间；底部电脑图标 + 来源（`TextMuted`）；**不使用 `TextDim` 承载可读文字**，仅左侧装饰竖条用 `TextDim`。不能选中、粘贴、拖走，点一下出提示条，右键只有「取消接收」 | `IncomingCardContent` |
| 没传完的托盘条目 `IncomingTrayItem` | 列表里一行：类型图标、13 号名称 + 10 号来源（都用 `TextMuted`）、右侧 10 号「正在接收 42%」+ 锁，底边 2 像素进度；图片分类里一格：中间 44 圆环，右上角锁。完整信息在提示文字里 | `IncomingHistoryRow` / `IncomingHistoryTile` |
| 进度圆环 `TransferRing` | 线粗 3，底圈 `TextMuted@0.2`，已传部分 `Accent`、圆头，等待对方上线时降到 0.4 不透明度；中间是百分比，字号为边长的 0.26 | `IncomingProgressRing` |
| 设备栏 `DeviceBarWindow` | 拖起卡片或按 `↑` / `Ctrl+↑` 时盖住工具栏的透明小窗，四周留 14。整排共用一块底（外扩 4），设备自身无框无阴影；宽面板一行（112–216、间距 8），托盘面板平分宽度（三台以上图标在上、文字在下）。图标为设备色 `@0.18` 浅底无灯；悬停与键盘选中共用同一块滑动高亮（`Accent@0.14` + `SelectionBorderWidth` `Accent`）；发出后描边收掉仅留 `0.10` 淡底、其余降到 `0.35`；结果态收掉进度圈只留实底对勾或叹号；键盘打开且两台以上时标等宽数字 `1`–`9` | `DeviceBarView` |
| 记录预览窗 `RecordPreviewWindow` | 全应用复用一枚无标题栏不抢焦点的悬浮窗，三种历史形态与托盘下拉共用。贴边面板放在让出的一侧居中，小面板放在左右较宽的一侧顶边对齐；图片铺满整窗并随缩放贴合边界，文本与 Markdown 沿用面板主题表面并按字数收缩（最宽 728）；元信息、缩放/`看原文` 与关闭收进鼠标移动时浮现的小浮条（1.6s 自动收起，按键缩放亮 1.2s） | `RecordPreviewView` / `RecordPreviewController` |
| 发送进度 `OutgoingBadge` | 高 22 的胶囊，圆环 11 + 「正在发送 42%」；送到换成 ✓，没送到换成 ⚠。卡片上压在右下角，托盘的行里只写百分比。没有阴影 | `OutgoingBadge` |
| 角落卡片 `SyncHudWindow` | 宽 348，屏幕右上角，不抢焦点；进度卡片的标题是「正在接收 · 设备名」，对方不在线时换成谁不在线，右侧「取消」按钮 + 收起 ×，底部 4 高进度条；最多同时三张，再多写成一行「另外还有 N 份在接收」 | `SyncHUDController` |
| 系统控件配色 `ApplySystemControlTheme` & `ApplyFocusVisual` | 每个窗口根元素调用一次：统一挂载双层键盘焦点环（`FocusVisualMargin = -3`，`2px Accent@1.0` 主外环 + `1px BgBase` 隔离缝）；勾选框勾与开关 ON 滑块（`ToggleSwitchKnobFillOn*`）强制绑定 `AccentForeground`；滑块（`SliderThumbBackground` / `SliderTrackValueFill` 用 `Accent`，`SliderTrackFill` 用 `Border`）；实底强调按钮走 `Palette.SolidButtonFill`；普通按钮同中性 `SurfaceButton` 配方；输入框聚焦描边 `Accent@0.60` | — |

---

## 7. 动效

统一令牌集中在 `src/PastePlus.App/Views/Motion.cs`（对齐 `docs/design-tokens.json` 的 `motionMs`）：

| 名称 | 时长与曲线 | 用在 |
| :--- | :--- | :--- |
| 按下 (`PressMs`) | **80 ms**，ease-out | 按钮缩放（`0.94 / 0.98`）、按下底色 |
| 悬停 (`HoverMs`) | **120 ms**，ease-out | 悬停底色和描边、搜索框聚焦 |
| 选中 (`SelectMs`) | **180 ms**，带极轻回弹的弹簧（mac `.snappy(0.18, extraBounce: 0.04)`） | 卡片选中、筛选切换、分段选择、侧栏切换 |
| 浮层 (`PopoverInMs` / `PopoverOutMs`) | 入场 **160 ms**（`EaseDecelerateIn` `0,0,0,1`）/ 退场 **100 ms**（`EaseAccelerateOut` `0.3,0,1,1`） | 确认框、收藏夹弹窗、弹出面板 |
| 面板 (`PanelInMs` / `PanelOutMs`) | 入场 **160 ms**（`EasePanelIn` `0.32,0.72,0,1`）/ 退场 **125 ms**（`EaseAccelerateOut` `0.3,0,1,1`） | 历史面板出现和收起（收起快于展开） |
| 拖放回弹 (`DragReturnMs`) | **240 ms**，ease-out | 取消拖拽复位、标注单击反馈 |

- 动画只用来表达状态变化。悬停只变颜色，不移动位置；只有晾衣架卡片悬停允许摆正放大（照 mac）。
- 不做循环动画，加载中除外。不做页面之间的花哨转场；设置换分区最多是 ≤ 180 ms 的淡入。
- **减弱动态效果降级规则（实时读取 `Motion.AnimationsEnabled`，严禁静态缓存一次）**：系统关闭「动画效果」时，所有空间位移与缩放全部 `0 ms` 直达终态，悬停/按下底色瞬时切换（`ColorTransition` 返回 `null`），纯透明度过渡收敛至 `≤ 100 ms`。新加动画必须遵守。
- 弹簧、透明度等用 Composition / Storyboard 动画实现，不在 UI 线程上逐帧改属性。

---

## 8. 交互

### 键盘

- 符号对应：⌘ → Ctrl，⌥ → Alt，⇧ → Shift，⌫ → Backspace / Delete。界面上**只写 Windows 键名**。
- 组合键显示为 `Ctrl+Shift+V`：加号前后不留空格，顺序 Ctrl、Alt、Shift、Win、主键（`HotKey.ToString()` 已经这样做）。
- 面板内的固定按键（与 mac 对齐，已实现的保持不变）：

| 操作 | 按键 |
| :--- | :--- |
| 粘贴选中记录 | Enter / 双击 |
| 移动选择 | ← → / ↑ ↓ |
| 搜索 | Ctrl+F |
| 切换筛选 | Tab / Ctrl+1～5（第五项为收藏） |
| 复制选中记录 | Ctrl+C |
| 删除选中记录 | Shift+Delete / Ctrl+Backspace（单独的 Delete 留给搜索框编辑） |
| 收藏（0.2.0） | Ctrl+D |
| 新建收藏夹 | Ctrl+G |
| 预览选中记录 | Space（未打搜索词或已用方向键挑卡时）/ Ctrl+Y；图片 `Ctrl++` / `Ctrl+-` / `Ctrl+0`；长文 `PageUp` / `PageDown` / `Alt+↑` / `Alt+↓` |
| 键盘发送到设备 | `↑`（横排面板）/ `Ctrl+↑`（全形态）打开设备栏，`←`/`→` 选设备、`Enter` 或数字键 `1`–`9` 发送、`↓`/`Esc` 关闭 |
| Esc | 分层退出：依次关闭设备栏 → 关闭记录预览 → 关闭收藏夹网格 / 退出多选 → 清空搜索词 → 关闭面板 |

- 面板呼出后键盘立即可用（搜索框或卡片拿到焦点），不需要先点一下。
- **设置窗口与工具窗口里 Tab 能到的控件必须有看得见的双层焦点外环**（`FocusVisualMargin = -3`，`2px Accent@1.0` 外环 + `1px BgBase` 隔离缝，经 `ApplyFocusVisual` / `ApplySystemControlTheme` 统一挂载）。不要关掉焦点框。
  历史面板的卡片用选中态代替焦点框（卡片区 `UseSystemFocusVisuals = false` 是有意的）。

### 鼠标

- 可点的东西都要有悬停态和按下态；只有图标的按钮必须有提示文字（`ToolTipService`）。
- 点击区域至少 `24 × 24`（`hitTargetMicro`），紧凑工具栏按钮 `28 × 28`，设置等标准操作区按钮高 `30`。
- 卡片右键菜单（Windows 用户默认会右键）。顺序：常用操作在上，删除放最后、用分隔线隔开、用 `Danger` 色：
  粘贴 / 复制 / 收藏 / 钉到屏幕 / ─── / 删除。菜单项文字与快捷键标注一致。
- 历史面板的卡片区，滚轮纵向滚动转成横向滚动。

### 窗口与系统

- 面板跟随鼠标所在的显示器；设置窗口出现在当前显示器中央。
- 关闭设置窗口只是隐藏，程序继续在托盘运行。
- 系统提示：面板开着时用面板里的提示条；只有没有窗口可见时（启动时快捷键冲突、后台更新完成）才用 App Notification。
- 检查 100 % 和 150 % 缩放：1 像素描边不要落在半像素坐标上；图片按实际像素解码，不要在高 DPI 下发糊。

### 删除与确认

- 删除单条记录：不弹确认，直接删，提示条告知结果，能撤销就给“撤销”。
- 历史面板和托盘里的批量删除、清空沿用 `DeleteConfirmationView`。
- 清空、批量删除、移除同步设备、退出同步、删除模型服务、迁移数据位置等无法恢复的操作：用窗口内的 `PanelConfirmationView`
  （宽 320），标题说清范围，说明里写后果；默认焦点在「取消」，焦点困在弹窗里，`Esc` 只关弹窗；破坏性确认按钮用 `DangerFill` + `DangerForeground (#FFFFFF)` 并写具体动作。
- 能撤销的单条删除（快速操作规则、快速预设、自定义目标、待办、二维码）：不弹确认，给 5 秒撤销条。
- 不用系统 MessageBox；只有界面还没建好时（应用启动失败）例外。

---

## 9. 文案

### 通用

- 简体中文。中文和英文、数字之间加一个空格：“登录 Windows 后”“共 12 条”“v0.1.0 (1)”。快捷键内部不加空格。
- 中文标点用全角；省略号用单个“…”；引用界面上的名称用「」（与 mac 一致，现有的 “” 改到时顺手换掉）。
- 说结果，不说实现。用户看不懂的词不出现：SQLite、HRESULT、DWM、句柄、异常类型名都只进日志。
- 平台用词：托盘（不说菜单栏）、文件资源管理器（不说访达）、Windows 设置（不说系统偏好设置）。
- 不用感叹号、emoji、“成功！”；不自称“我们”。需要称呼用户时用“你”。
- 同一个东西全程同一个叫法：历史面板、卡片栏、晾衣架、记录、收藏、提示条。新增叫法前先看 mac 怎么叫。

### 各位置的写法

| 位置 | 规则 | 例 |
| :--- | :--- | :--- |
| 设置行标题 | 名词短语或动宾短语，≤ 12 字，不加句号；单位放全角括号里 | 暂停监听剪贴板；历史记录上限（条） |
| 设置行说明 | 一句完整的话，句号结尾，说开启 / 修改后会怎样；只在标题说不清时才写 | 开启后，新复制的内容不会保存到历史。 |
| 分组标题 | 2～4 字 | 基本、面板布局、更新 |
| 按钮 | 动词开头，2～5 字，不加句号；不用“确定 / OK” | 检查更新、恢复默认值、打开、应用预算 |
| 提示文字（tooltip） | 动作名，不加句号，可带快捷键 | 搜索（Ctrl+F） |
| 成功提示 | 已 + 动词 + 对象 | 已复制；已删除 3 条记录 |
| 进行中 | 正在 + 动作 + … | 正在检查…；正在下载 v0.2.0（42%） |
| 失败提示 | 无法 + 动作 + 原因或下一步 | 无法保存剪贴板内容，请检查磁盘空间和文件权限。 |
| 部分成功 | 先说做到了什么，再说没做到的 | 已复制，请手动粘贴 |
| 空状态 | 标题说缺什么，说明说怎么得到 | 没有匹配记录 / 清空搜索或切换内容类型再试。 |
| 输入框占位 | 说能做什么 | 搜索全部复制记录 |

mac 已有的文案（`Sources/PastePlus` 里的中文字符串）能复用就复用，两个平台说法一致。

---

## 10. 自检清单

0.9.1 长截图预览限制在 240×320 像素内，控制条与预览共用主题；长图标注复用截图工具条，固定在窗口顶部，图片可滚动查看，导出保留原像素。选区整体移动使用空格拖动，兼容现有图形选择与落笔，不增加另一组工具。

0.9 主线新增界面继续使用主题 token、系统窗口与代码控件；媒体窗口是工作区式布局，尚未在 Windows 截图验收。文件历史当前显示文件图标 / 名称与缺失状态，待办 / 二维码从紧凑托盘打开独立工作区；与 mac 的精细差异记录在 `PARITY.md`。截图样式 / 拼图背景允许使用内容颜色，不属于 UI 主题强调色。

做完一块界面，交给 UI 审查前自己过一遍：

- [ ] 有 Windows 运行环境时查看全部 5 套主题形态 × 9 套配色（`Standard`: `ink` / `paper` / `sakura`、`Glass`: `glassLight` / `glassDark`、`Cyberpunk`: `cyberNight`、`Pixel`: `pixelNight`、`Brutalism`: `brutalDark` / `brutalLight`）及全形态通用表面不透明度滑块；当前无虚拟机，截图与交互记为未验证，以 x64 打包成功作为当前阶段验收标准。
- [ ] 颜色全部来自 `Palette`，字号、圆角、间距能在本文找到出处；找不到的写了注释。
- [ ] 长文本、空内容、几百条记录、图片加载失败、文件不存在这几种情况都看过，没有溢出、折行错位或空白卡片。
- [ ] 只用键盘能完成主要流程；设置窗口 Tab 焦点可见。
- [ ] 系统“动画效果”关闭后没有残留动画，状态正确。
- [ ] 所有图标按钮有提示文字，可点元素有悬停和按下态。
- [ ] 文案按第 9 节过了一遍。
- [ ] 与 mac 不一致的地方记进 `HANDOFF.md`“与 mac 的差异”；还想打磨但没做的记进 `HANDOFF.md` 的“UI 待打磨”。

---

## 附：Swift ↔ C# 对照

| mac | Windows |
| :--- | :--- |
| `PanelDesign.swift`（token、表面、按钮样式） | `Views/Palette.cs`、`Views/PanelControls.cs`、`Views/RoundedShadow.cs` |
| `PanelComponents.swift`（筛选、胶囊、搜索、提示条、设置控件） | `Views/PanelControls.cs`、`Views/SettingsWindow.cs` |
| `AppIcon.swift` | `PanelControls.Icons` + `PanelControls.Glyph` |
| `HistoryPanelView.swift` | `Views/HistoryWindow.cs`、`Views/HistoryWindow.Groups.cs` |
| `HistoryCardContent.swift` / `HistoryItemCardContent.swift` | `Views/HistoryCard.cs`、`Views/GroupCard.cs` |
| `FolderGridPopover.swift` / `GroupEditorPanel.swift` | `Views/FolderGridWindow.cs`、`Views/GroupEditorView.cs` |
| `ClotheslineHistoryPanelView.swift` / `ClotheslineCardView.swift` | `Views/HistoryWindow.Clothesline.cs` / `Views/ClotheslineSlot.cs` |
| `IncomingHistoryCards.swift` | `Views/IncomingCard.cs` |
| `DeviceBar.swift` / `DeviceBarView.swift` | `Views/DeviceBar.cs`、`Views/DeviceBarWindow.cs`、`Views/DeviceChip.cs` |
| `RecordDrag.swift` / `RecordDragImage.swift` / `ClotheslineDragSourceView.swift` | `Views/RecordDrag.cs`、`Views/HistoryWindow.Drag.cs`、`Views/TrayWindow.Drag.cs`、`PastePlus.Core/Presentation/CardPicture.cs` |
| `DeviceMenu.swift` | `Views/DeviceMenu.cs` |
| `OutgoingDeliveries.swift` | `PastePlus.Core/Services/OutgoingDeliveries.cs`、`Views/OutgoingBadge.cs` |
| `SyncHUDController.swift` | `PastePlus.Core/Services/SyncHud.cs`（显示什么）、`Views/SyncHudWindow.cs`（样子） |
| `SettingsPanelView+Sync.swift` | `Views/SettingsWindow.Sync.cs` |
| `SettingsPanelView.swift` | `Views/SettingsWindow.cs` |
| `PastePlusCore/DomainModels.swift`（布局常量、默认值、`ThemeSurfaceOpacity` / `ThemeStyleSurfaceOpacity`） & `docs/design-tokens.json` | `PastePlus.Core/Presentation/*`、`PastePlus.Core/Settings/*`（含 `ThemeSurfaceOpacity.cs` 与 `AppSettings.ThemeStyleSurfaceOpacity`） & `Views/Motion.cs` |
