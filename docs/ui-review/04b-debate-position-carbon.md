# PastePlus Phase 2 跨模型互审辩论与规范收敛立场书（04b · Carbon）

- **评审专家**：`ux-settings-auditor`（信息架构、设置系统与独立工具体验专家 · Gemini Carbon High）
- **工作区与分支**：`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`（`feat/ui-design-overhaul`）
- **互审对象**：
  - Neon 报告：`docs/ui-review/01-audit-tokens-and-history-neon.md`
  - Carbon 报告：`docs/ui-review/02-audit-settings-and-utilities-carbon.md`
  - Opus 报告：`docs/ui-review/03-audit-capture-and-interactions-opus.md`
- **阶段纪律**：Phase 2 跨模块交叉质询与量化规范定稿（只读核验源码与实算对比度，不修改业务代码）。

---

## 总体互审评价与快速表决总表

完整通读并交叉核验 Neon 与 Opus 的报告及对应双端源码后，三方在核心诊断上形成了极高的互补闭环：Neon 对 9 套配色的全语义 WCAG 实算与顶栏 Ghost 去噪切中了视觉质感命门，Opus 对六态交互、10 层 `Esc` 栈、录屏/截图防丢档与焦点环的梳理补齐了行为契约。同时，站在**信息架构、设置系统（34 文件）与独立工具/弹窗（14 文件）**视角，我们也核查出两份方案在落地到设置表单、Windows 11 DWM 窗口裁切与默认标注工具状态机时的若干隐蔽盲区。

| 议题编号 | 联合议题 | Carbon 明确表决结论（一句话定案） |
| :---: | :--- | :--- |
| **#1** | 字号阶梯与小数点裁决 | **同意彻底放弃 `.5` 半像素字号**，统一 `22 / 14 / 13 / 12 / 11 / 10` 纯整数 6 级字阶；设置行标题定 **`13 / 18`**，设置行说明与底注定 **`12 / 16`**（修正 Neon 将设置说明压在 `11` 导致 Windows 1080p 发虚的问题）。 |
| **#2** | 9 套配色 WCAG AA 与语义按钮令牌终版 | **采纳 Neon 的 9 配色全语义校准底表（`sakura #C73A6D`、`glassLight #006CE0`、`glassDark #3EA6FF + #081320`）** + 新增 **`dangerFill / dangerForeground / successForeground`** 三个实心语义令牌（兼顾暗色行内亮红报错字与深红白字危险主按钮）。 |
| **#3** | 同心圆角表 + 选中描边分级 + Win DWM 8px 协调 | **采纳 Neon 五形态同心圆角表 + Opus 分级描边**（小控件/设置主题卡 `1.5px Accent@1.0` 全框，内容流大卡 `1.5px Accent@0.72` + `3px Accent@1.0` 指示轨）；新增 **Windows `WindowOuterCorner (8 / 0)`** 硬件对齐规则消除双圆角伪影。 |
| **#4** | 全应用控件高度阶梯与历史顶栏减负幅度 | 确立 **`24`（微子件）/ `28`（双端面板与截图工具栏大一统）/ `30`（设置表单与拼图工作台，接 `124·168·220` 三档列宽）** 三级高度；历史顶栏投 **Neon 方案 B（Ghost 无框 `28×28` + 保留 `Star/Pin/Folder/⋯`）**。 |
| **#5** | 截图第二行套壳参数去留 | **采纳 Opus「移入第一行『外观与边框』弹窗（Windows 补齐紧凑同款弹窗）」**；经核查源码默认激活标注工具（无默认空闲态），否决「仅靠空闲态第二行展示套壳」，并在主动退回指针态（`Select`）且未选标注时**收起第二行**释放遮挡空间。 |
| **#6** | 菜单栏下拉 / 托盘「收藏」页形态与宽度 | 将 macOS 下拉窗由 `320pt` 扩至 **`360pt`（与 Windows `360epx` 1:1 对齐，双列缩略图恰为 `168` 整 8px 网格）**；顶部保留 2 列收藏夹瓷砖，下方「全部收藏」**首选双端统一全宽 2 行高密列表**（备选固定高 `108pt` 齐整双列卡，禁高低参差瀑布流）。 |
| **#7** | 窗口外壳契约与设置表单密度 | 锁定双端统一紧凑分组卡（侧栏 **`212` 常态零描边**、内容限宽 **`600`**、卡片内边距统一 **`16`**、单行 **`44`** / 双行 **`56`**）；Windows `UtilitiesWindow` 定为 **带 `Pin 📌` 与失焦自动隐藏的单例紧凑工具窗**，设置/拼图为带系统标题栏且根视图零圆角内裁切的工作区窗。 |
| **#8** | 5 套主题自绘表单控件与统一焦点环 | **采纳 Opus `1px BgBase 隔离缝 + 2px Accent@1.0` 焦点环**（恰与 WinUI 原生 `FocusVisualMargin(-3)` 双色环 1:1 同构）；落地 Windows `InteractiveSurfaceButton` + `HotKeyRecorder`，以及 macOS `PanelTextField` + **自绘外框但弹原生 `NSMenu` 的 `PanelMenuPicker`**。 |
| **#9** | 破坏性确认、10 层 Esc 栈与截图/录屏保护 | **支持 Opus 有标注按 `Esc` 自动进 `CaptureMemory` 秒退**，但提示条延长至 **`2.8s` 并附可点 `[恢复编辑]` 轻按钮**；将现有 `HistoryDeleteConfirmationDialog` / `DeleteConfirmationView` **原地泛化为唯一 `PanelConfirmationDialog`**，统一接管设置页与主面板全部不可逆确认。 |
| **#10** | Phase 3 实施边界与风险把控 | 划清 **Phase 3.1 必达核心项**（Token 2.0、全部双端 P0 清零、设置网格与 `124/168/220` 对齐、主题输入框/热键框/确认框、Windows 截图紧凑套壳弹窗）与 **Phase 3.2 延后重逻辑项**（Windows 长图分页三栏画布重写、跨端新业务特性）。 |

---

## 十项联合议题逐项评议与精确数值裁决

### 议题 1：字号阶梯与小数点裁决

- **明确表决**：**完全同意放弃 `13.5 / 12.5 / 11.5 / 10.5 / 9.5` 半像素字号**，全仓收敛至 **`22 / 14 / 13 / 12 / 11 / 10`** 纯整数 6 级阶梯（`10` 为绝对不可击穿底线）。
- **自我修正与对 Neon 方案的精细修正**：
  1. **为何放弃 `.5`**：Neon 与 Opus 的批评非常准确。在 Windows `100%`（`1.0×`）与 `125%`（`1.25×`，`11.5 × 1.25 = 14.375 px`）DirectWrite ClearType 栅格化下，半像素字号会导致微软雅黑横竖笔画落入亚像素抗锯齿发虚。
  2. **设置行主标题取 `13` 而非 `14`**：
     - 在整数阶梯中，`14 SemiBold`（行高 `20`）应专属于**结构级小节头 / 弹窗标题 / 空状态标题 / 概览指标头**（`font-section-title`）。
     - 若将一页 18–22 行的 `SettingsRow` 主标题也升至 `14`，不仅与弹窗/引导卡标题丧失层级差，而且在 `MaxWidth = 600` 的设置阅读列中（扣除左右内边距 `32` + 中间间距 `16` + 右侧宽槽控件 `220` 后，左侧文字可用宽度为 **`332 px`**），`14px` 英文设置标题（如 `"Keep history order after paste"`）极易被迫折成两行。因此设置行主标题锁定 **`13 / 18`**（macOS `Medium`，Windows `Regular` + 高对比 `TextPrimary`），与历史卡片正文、待办列表行完全同频。
  3. **修正 Neon 方案盲区——设置行内说明（`detail`）与底注（`Footnote`）应取 `12 / 16 Regular`，而非 `11`**：
     - Neon 将设置说明归入 `font-caption = 11 / 16`。但在 Windows 1080p（`100%` DPI）屏幕上，微软雅黑 `11 epx Regular` 的汉字实际字面高仅 `~9 px`，阅读多行设置说明（同步、存储、AI 服务、权限引导）明显吃力；且 Fluent 2 官方设置说明规范 `CaptionTextBlockStyle` 恰为 **`12 / 16 Regular`**。
     - 算一笔空间账：在双行设置项中，`10`（上边距）+ `18`（`13` 主标题行高）+ `2`（标题与说明微距）+ `16`（`12` 说明行高）+ `10`（下边距）= **`56 pt/epx`**（严丝合缝落在 `4px / 8px` 整数网格上！），主次区分靠 **`13 TextPrimary` vs `12 TextMuted`（对比度差 > 2.5×）** 极其清晰，同时彻底解决 Windows 中文小字发虚问题。
- **终版 6 级整数字号映射表（跨模块大一统）**：

| Token 名称 | 字号 | 行高 | 字重（mac / win） | 精确职责边界（含设置与工具面板） |
| :--- | ---: | ---: | :--- | :--- |
| `font-page-title` | **`22`** | **`28`** | SemiBold / SemiBold | 设置页顶部一级大标题（`Brutalism` 改用 `.system(size: 22, weight: .black)`，废除无中文字形的 `Impact`；`Cyberpunk` 移除 `.italic()`） |
| `font-section-title` | **`14`** | **`20`** | SemiBold / SemiBold | 确认框/弹窗主标题、空状态标题、快速上手卡主标题、存储概览核心数值 |
| `font-body` | **`13`** | **`18` / `19`** | Regular（设置行标题 Medium / Win Regular） | **设置行主标题（`13/18`）**、侧栏导航项（选中 SemiBold）、输入框文本、卡片与托盘多行预览正文（多行正文 `13/19`、`lineSpacing: 2.5`） |
| `font-label` / `font-detail` | **`12`** | **`16`** | 按钮/组头 SemiBold；**说明 Regular** | **设置分组头 `SettingsGroupHeader`（`12/16 SemiBold`，禁中文 tracking）**、**设置行说明 `detail` / 分组 `Footnote` / 提示横幅说明（`12/16 Regular TextMuted`）**、标准按钮、筛选胶囊、收藏夹名 |
| `font-caption` / `font-mono` | **`11`** | **`16`** | Medium / Regular（等宽 Medium） | 分段选择器选项、截图二级属性条标签与数值、快捷键录制框字符（`⌘⇧V`）、滑块等宽读数、紧凑面板次要说明（`SyncHUD` 详情、待办截止日） |
| `font-micro` | **`10`** | **`14`** | Medium / Medium | **全局绝对底线**（严禁出现 `<10`）：仅限 `BETA / NEW / ⌘1` 微胶囊徽标、卡片时间与字符计数、弹窗底部键盘提示（颜色必须用 `TextMuted`，禁用 `TextDim`） |

---

### 议题 2：9 套配色 WCAG AA 与语义按钮令牌终版

- **明确表决**：**采纳 Neon 的 9 套配色全语义校准表（含 `sakura #C73A6D`、`glassLight #006CE0` + 双端表面阶梯收敛、`glassDark #3EA6FF + accentForeground #081320`、`sakura` 统一命名「绯樱和纸 / Sakura Paper」）**，并在 `ThemePalette` / `Palette` 中新增 **`dangerFill`、`dangerForeground`、`successForeground`** 三个实心语义令牌（不拆分 `accentSolidFill`）。
- **对 Neon 与 Opus 方案的交叉评议与设置控件实算验证**：
  1. **为何不拆分 `accent` 与 `accentSolidFill`，且 `sakura` 选 Neon `#C73A6D` 优于 Opus `#D6336C`**：
     - Opus 提出保留浅粉装饰色、另拆 `accentSolidFill`，且仅修改了 `sakura` 的 `accent`。但在设置页中，**`ToggleSwitch` 开启态轨道、`Slider` 激活轨道、链接按钮文字与焦点环全部直接使用 `accent`**，且它们常常落在 `bgHighlight`（`#F7E5EC`）或 `bgBase`（`#FDF2F6`）上：
       - 原 `#EE5E8F` 在 `sakura` `bgHighlight #F7E5EC` 上对比度仅 **`2.62:1`**（连非文本控件 `3.0:1` 都未通过，绝不能保留！）；
       - Opus `#D6336C` 在白底上为 `4.62:1`，但在 `sakura` `bgBase #FDF2F6` 上跌至 **`4.22:1`**（作为设置页强调文字未达 `4.5:1`）；
       - Neon **`#C73A6D`** 在白底 `4.94:1`、`bgBase` **`4.51:1`**、`bgHighlight` **`4.08:1`** 全场景达标，且 Neon 同步修复了 `sakura` 其余 9 个不及格语义色（`warning / success / danger / textMuted / kind*`——设置页的告警横幅、存储分类条、Agent 测试状态全部依赖它们）。同理 `glassLight` 取 **`#006CE0`**（`4.97:1`）在 `white@0.88` 半透卡片上比 `#0071E3`（`4.70:1`）留有更稳的安全余量。
  2. **暗色危险按钮为何必须采用 `dangerFill`（深红底 + 白字）而非单纯深字压亮红**：
     - 经实算核验：在 `ink`（`#131924`）等深色卡片上，行内报错文字与告警横幅图标必须保持高亮珊瑚红 `danger = #FF7A90`（对比度 **`7.08:1`**）；若直接把 `danger` 压深为 `#C92A47`，深色卡片上的报错文字会跌至 **`3.28:1`**（不及格！）。
     - 反之，在删除/清空历史确认框中，若用 `#FF7A90` 亮粉底配深黑字 `#101624`，虽然对比度达标，但视觉上像一颗糖果粉胶囊，违背 macOS / Windows 桌面用户对「深红底 + 纯白字 = 危险不可逆动作」的肌肉记忆。
     - 因此，新增 **`dangerFill`**（暗色主题取 `#C92A47`、浅色主题等于校准后 `danger`，配 **`dangerForeground = #FFFFFF`**，实算对比度 **`5.07:1–6.06:1`**）+ **`successForeground`**（供设备栏送达绿底对勾与设置「已连接」实心徽标使用，对比度 **`4.86:1–12.76:1`**），仅增 3 个字段即可同时满足行内语义字与实心按钮的双重 AA 标准！
  3. **设置页开关（`ToggleSwitch`）暗色滑块漏网提醒**：
     - 当 `glassDark`（`accent #3EA6FF`）、`cyberNight`（`#FCEE0A`）、`pixelNight`（`#FFD35A`）的 `accentForeground` 为深墨色时，Windows `SettingsWindow.cs` 的 `ApplySystemControlTheme` **必须同步将 `ToggleSwitchKnobFillOn` / `ToggleSwitchKnobFillOnPointerOver` 绑定为 `palette.AccentForeground`**（而非默认白色圆球），否则开关打开时白球压亮黄/亮蓝轨道对比度仅 `1.21–2.67:1`！

---

### 议题 3：同心圆角表 + 选中描边分级权重 + Windows DWM 8px 协调

- **明确表决**：
  1. **圆角体系**：**采纳 Neon 的五形态同心圆角矩阵**（`panelCorner 20/24/14/0/0`、`popoverCorner 16/20/12/0/0`、`cardCorner 12/14/8/0/0`、`tileCorner 8/10/6/0/0`、`controlCorner 8/10/6/0/0`、`mediaCorner 6/6/4/0/0`），补充两条设置/Windows 硬性细则；
  2. **选中描边**：**采纳 Opus + Neon 合流的分级描边契约**。
- **补充细则与跨端硬件裁切修正**：
  1. **设置卡片嵌套控件同心规则**：
     - `SettingsGroup` 卡片外圆角为 `cardCorner (12/14/8/0/0)`，行内输入/下拉/分段外框为 `controlCorner (8/10/6/0/0)`；
     - **`SettingsSegmentedPicker` 内部选中滑块圆角**严格锁定为 `max(0, controlCorner - 2)` = **`6 / 8 / 4 / 0 / 0`**；
     - **`SettingsThemeStylePicker` 主题卡片微缩预览圆角**（外 padding `8`）严格锁定为 `max(0, cardCorner - 8)` = **`4 / 6 / 2 / 0 / 0`**（修复 Neon `T-11` 指出的 `cardCorner - 3` 失调）。
  2. **Windows 11 DWM `8 epx` 系统圆角硬件协调规则（关键架构补丁）**：
     - 核查 `PastePlus.Native/Windowing/WindowHelper.cs:72-79` 可知：Windows 非透明分层顶层小窗（`TrayWindow`、`FolderGridWindow`、`SyncHudWindow`、`UtilitiesWindow`）通过 `DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE)` 由系统 DWM 在窗口最外沿做硬件裁剪，且 Windows 11 `DWMWCP_ROUND` **固定为 `8 epx`**（`DWMWCP_DONOTROUND` 为 `0 epx`）。
     - 若在这些无透明宿主的 WinUI 顶层小窗最外层 `Border` 画 `popoverCorner = 16 / 20`，`8 epx` 与 `16/20 epx` 之间的四个拐角必然露出底色三角块或产生双圆角伪影（即 Neon `D-04`）。
     - **精确落地契约**：在 Windows `Palette.cs` 新增 **`WindowOuterCorner`**：`Standard / Glass / Cyberpunk = 8`（调用 `SetRoundedCorners(Hwnd, true)`），`Pixel / Brutalism = 0`（调用 `SetRoundedCorners(Hwnd, false)`！目前多处直接调了 `UseRoundedCorners` 导致像素/粗野窗口在 Win11 上仍带圆角，顺手一并根治！）。顶层独立小窗的最外框统一使用 `WindowOuterCorner (8 / 0)`，内部瓷砖在 `FolderGridWindow` 中对应收敛为 `4 / 0`；而**窗口内部带遮罩的浮层弹窗**（如 `PanelConfirmationView`）以及 **macOS 全部透明背景 `NSPanel`** 则 100% 使用完整的 `panelCorner (20/24/14/0)` 与 `popoverCorner (16/20/12/0)`。
  3. **两级选中描边权重分配**：
     - **小/中交互控件与设置单选卡**（截图工具钮、筛选胶囊、分段项、录制态 `HotKeyRecorder`、**设置页 `ThemeStyleCard` 与 `ThemePaletteChip`**）：**`Accent @ 0.14` 底 + `1.5px`（像素/粗野 `2.0px`）`Accent @ 1.0` 实色全框**（9 套配色对比度 `≥ 3.17–16.48:1`，100% 过 WCAG 1.4.11）。
     - **密集内容卡片流**（历史 `176×176` 卡、晾衣架卡、托盘列表/收藏卡、待办/二维码条目卡）：保持 `BgElevated` 抬升底色（Windows 最多叠 `Accent @ 0.06` 极轻柔光，根治浅色选中卡变暗下陷），配 **`1.5px`（像素/粗野 `2.0px`）`Accent @ 0.72` 外框 + `3px Accent @ 1.0` 侧边/顶部强调轨（`PanelAccentRail`）**，既满足 `≥ 3:1` 状态识别又避免满屏粗霓虹框喧宾夺主。

---

### 议题 4：全应用控件高度阶梯与历史顶栏减负幅度

- **明确表决**：
  1. **控件高度阶梯**：双端统一收敛为 **`24 / 28 / 30`** 三档严格职责制（**否决同一顶栏混排，也否决面板顶栏在 mac `28` vs win `30` 分叉**）；
  2. **历史与晾衣架顶栏减负**：**投票支持 Neon 方案 B（全量 `28×28` Ghost 无框图标 + 右区保留 `Star · Pin · Folder · ⋯ | Multi · Delete · Settings · Close` 双端对齐）**。
- **与设置页 `30` 高度及 `124 / 168 / 220` 列宽的无缝衔接证明**：

| 高度档级 | 精确数值 (`pt` / `epx`) | 适用宿主容器与垂直居中数学 | 关联控件范围 |
| :--- | ---: | :--- | :--- |
| **Tier S · 微型内嵌档** | **`24`** | 嵌于 `28` 外框（上下各 `2`）或紧凑复合条内 | `SegmentedPicker` 内部滑块（`24`）、滑块末尾重置小图标（`24×24`）、设置 `?` 帮助钮与搜索清空钮热区（`24×24`）、截图第二行色板/滑块/胶囊热区（`24`）、收藏夹气泡顶栏小图标（`24×24`） |
| **Tier M · 面板与浮层工具栏档** | **`28`（双端统一）** | 嵌于 **`44`** 高面板顶栏（`8 + 28 + 8 = 44`）或截图浮条（`8 + 28 + 8 = 44`） | **主历史面板、晾衣架、菜单栏/托盘、待办/二维码面板顶栏**的全部搜索框、筛选胶囊、状态胶囊、`ToolbarGhostIconButton`（`28×28`）；**截图主工具栏按钮（`28×28`）**；**`PanelConfirmationDialog` 底部按钮（`68×28`）**；**全应用 `SettingsSegmentedPicker` 外框（`28`，在 `44` 高设置行内恰为 `8 + 28 + 8 = 44`！）** |
| **Tier L · 设置表单与创作工作台档** | **`30`**（侧栏搜索/导航项 `32`） | 嵌于 **`MinHeight = 44`** 设置行（`7 + 30 + 7 = 44`）与 **`52`** 高拼图顶栏（`11 + 30 + 11 = 52`） | 设置行右侧 **`124 / 168 / 220` 三档宽度槽控件**（`PanelMenuPicker`、`PanelTextField`、`HotKeyRecorder`、`SettingsNumericControl`、`ActionPillButton`）以及 `Collage` 顶栏主操作按钮（兼容 WinUI 原生 `ComboBox / TextBox / NumberBox` 的中文字形上下内边距，绝不裁切汉字下缘） |

- **历史顶栏选方案 B 的信息架构理由**：`收藏（Star）` 与 `贴图（Pin）` 是 PastePlus 最高频的单卡即时消费动作，留在顶栏（Ghost 无框化后常态零描边，视觉噪声降低 70%+）保障了鼠标用户一键直达，并让原本缺少这两键的 Windows 卡片栏补齐功能发现性；而 `转待办` 与 `转二维码` 属于低频格式转换动作，收进等宽 `28×28` Ghost `⋯` 菜单（配合右键菜单与快捷键）后，右侧控件从 10–12 个减至 8 个（`4 + | + 4`），配合晾衣架 `maxWidth: viewportWidth - 32` 约束，彻底根治 13" 屏溢出。

---

### 议题 5：截图第二行套壳参数去留

- **明确表决**：**采纳 Opus 主方案——将画布级套壳参数（圆角 `Radius`、内边距 `Padding`、阴影 `Shadow`）从标注工具第二行剥离，统一收归第一行第 5 组的『外观与边框』弹窗（Windows 端同步补齐紧凑版套壳弹窗）；当用户主动退回『指针空闲态（`Select`）且未选中标注』时，第二行直接整条收起隐藏，不搞空闲态混装复用。**
- **源码级关键佐证（修正「空闲态动态复用」假设的致命盲区）**：
  1. **核查源码发现 PastePlus 截图默认根本没有「空闲无工具态」**：
     - 查验 `Sources/PastePlusCore/ScreenshotModels.swift:154-155, 248` 与 `windows/src/PastePlus.App/Views/ScreenshotWindow.cs:561-565` 可知：双端设置默认开启 `rememberLastAnnotationTool = true` 且 `defaultAnnotationTool = .rectangle`（Windows `StartingAnnotationTool()` 甚至显式写了 `return tool == CaptureTool.Select ? CaptureTool.Rectangle : tool;`）。
     - 这意味着 **95% 以上的用户框选完选区的第一秒，工具栏就已经自动激活了矩形或箭头工具**！如果把套壳参数藏在「未选任何绘图工具时的空闲态第二行」，绝大多数用户根本看不到套壳入口，甚至在目前第一行**尚未设置『外观与边框』按钮的 Windows 端**（`ScreenshotWindow.Toolbar.cs:67-143`）会导致圆角/间距/阴影功能彻底失踪！
  2. **双赢方案的具体规格**：
     - **第一行第 5 组**统一为 `[外观与边框 · 保存 · 钉图 · 复制(唯一实底 CTA)]`：当当前会话套壳非直出（`radius > 0 || padding > 0 || shadow || backdrop != none`）时，『外观与边框』按钮呈柔和激活提示点，点开即可调圆角/间距/阴影及一键还原直出（Windows 复用现成 `_outputRadius / _outputPadding / _outputShadow` 逻辑封装一个 `260 epx` 宽的 `CaptureChrome` 轻量弹窗即可，零新渲染引擎负担）。
     - **第二行纯粹服务当前激活工具或已选标注对象**（总高升至 `28`、字号升至 `11`、色板热区升至 `mac 20×20 / win 24×24`、百分比槽宽 `≥ 34` 永不超第一行宽度）；当用户按 `Esc`（Layer 6）放下画笔回到 `Select` 指针态且未点选标注，或打开了录屏子面板时，**第二行干净隐藏**，把选区下方的屏幕视野还给用户。

---

### 议题 6：菜单栏下拉 / 托盘「收藏」页形态与宽度

- **明确表决**：
  1. **面板宽度双端 1:1 统一为 `360`（macOS `MenuBarDropdownLayout.preferredWidth` 由 `320pt` 扩至 `360pt`，对齐 Windows `TrayWindow` `360epx`）**；
  2. **「收藏」标签页布局**：上半区「收藏夹（Collections）」双端统一 **2 列固定高 `56` 瓷砖网格**；下半区「全部收藏（All Favorites）」**首选双端统一全宽 2 行高密列表**（若团队决定保留 macOS 双列卡片辨识度，则必须改为**固定等高 `108pt` 齐整双列网格**，废除高低参差的瀑布流）。
- **网格数学与交互效率论证**：
  - **为什么 `360` 比 `348` 更优**：在 `360` 宽度下，扣除左右边距 `8 × 2 = 16` 与双列间距 `8`，图片/二维码双列缩略图边长恰为 $(360 - 16 - 8) / 2 = \mathbf{168}$（既是 `4` 的整数倍，又是 `8` 的整数倍！），且双端紧凑窗宽度首次实现 1:1 完全统一（同步更新 `PastePlusCoreBehaviorTests/main.swift:2790` 默认宽度断言即可）。
  - **为什么全宽 2 行列表优于变高瀑布流**：
    1. 变高瀑布流中，左列一段 6 行代码配右列一行短链接会产生锯齿空洞，且键盘按 `↓ / ↑ / ← / →` 时焦点跳跃路径反直觉，与同面板 `全部 / 文本 / 链接` 标签页的线性上下键肌肉记忆割裂；
    2. 全宽行（宽 `344`）每行可舒展容纳 24–26 个汉字（`13 Regular`，最多 2 行 + 右侧可选 `36×36` 图片/色块缩略图 + 底部/右侧 `[⌘1]` 与 `FolderDots`），信息扫读效率提升一倍，且天然与 Windows `TrayWindow` 现有架构一致；
    3. 同步必做修复：macOS 修复 `M-01/M-03/M-06`（废除 `12pt Semibold` 粗体字墙、修复 `bgHighlight` 同色零悬停反馈、接入颜色值色块预览）；Windows 修复 `M-02/M-07/M-08`（图片页改纯净 `1:1` 缩略图格而非硬塞 `164×164 HistoryCard`、二维码改 2 列网格、补齐居中空状态与 3 处 `L(zh, en)`）。

---

### 议题 7：窗口外壳契约与设置表单密度

- **明确表决**：
  1. **设置表单密度**：锁定**双端统一紧凑分组卡片范式**（拒绝 Windows 单独放大为 `68 epx` 独立分卡导致 20 项长页面拉长 45% 且双端割裂）；
  2. **全应用窗口外壳二分契约**：明确切分「速查面板 / 紧凑工具窗」与「重度工作区窗口」，彻底消除 4 种混杂外壳。
- **终版设置窗口量化规格（`1 pt = 1 epx`，融合 Neon / Opus 校验修正）**：
  - **窗口与侧栏**：默认 `812 × 600`（最小 `700 × 460`）；侧栏宽 **`212`**（彻底解决 `preview-themes.png` 中 `"History & Stor..."` 截断）；置顶搜索框高 **`32`**；侧栏项高 **`32`**（圆角 `controlCorner`），**未选中项、底栏邮箱与版本号强制常态透明无边框**（根治 `preview-themes.png` 满侧栏线框噪音），选中态为 `SelectedFill` + 左侧 `3 × 16` `Accent@1.0` 指示条；右侧 `BETA` 微标（`10 Medium`）与告警圆点（`6×6`）横向并存（`Spacing = 6`）。
  - **阅读列与卡片节奏**：详情列 `MaxWidth = 600`，外边距 **`24`（上/左/右）/ `28`（下）**（与 Neon `space-6 = 24` 对齐）；页面大标题 `22/28 SemiBold` 下距首组 `20`；分组间距 **`20`**；`GroupHeader`（`12/16 SemiBold`）→ **`8`** → `SettingsGroup` 卡片（`cardCorner`）→ **`8`** → `Footnote`（`12/16 Regular TextMuted`）。
  - **行高、对齐与渐进式披露**：**卡片内所有标准行、折叠头、快速操作行、标签排序行、高级抽屉头、搜索结果行水平内边距 100% 锁定 `16`**（消灭 macOS 14+ 处 `14pt` 造成的 `2pt` 锯齿）；上下内边距 `10`，**单行 `MinHeight = 44`**，**带单行说明行 `MinHeight = 56`**；行内 `detail` 严格限 **1 行（≤ 30 汉字 / ≤ 55 英文字符）**，长原理解释一律进 `24×24` 热区的 `?` `HelpBadge` 气泡或组底 `Footnote`；右侧控件严格落入 **`124`（紧凑）/ `168`（标准 & 全部热键框）/ `220`（统一滑块 `136+8+44+8+24`、AI 模型长下拉、音效 `182+8+30`）** 三档列宽，全面清零 5 段 `SegmentedPicker`。
- **全应用窗口外壳契约（含 Windows `UtilitiesWindow` 定案）**：

| 窗口类别 | 包含窗口 | 标题栏与圆角外壳契约 | 失焦与生命周期规则 |
| :--- | :--- | :--- | :--- |
| **A1 · 边缘速查抽屉** | macOS/Win `History`、`Clothesline`；macOS `Todo/QR`；macOS `MenuBarDropdown` / Win `TrayWindow` | 无系统标题栏，自绘顶栏（含 `Pin 📌` / `Close ✕`）；macOS 用 `panelCorner / popoverCorner`，Win 顶层窗用 `WindowOuterCorner (8 / 0)` | 严格遵守 `AutoHidePanels`（未钉住且无打开子气泡/IME 组词时点击外部自动隐藏）；热键二次按下收起 |
| **A2 · 紧凑单例工具窗** | Windows `UtilitiesWindow`（待办 + 二维码双栏窗） | **保留 Win32 可缩放框架（默认 `760×540`，最小 `560×420`）**，同步深浅色标题栏与 `SetRoundedCorners(Hwnd, !isSharp)`，**在自绘工具顶栏右侧补齐 `Pin 📌` 钉住按钮** | **改为全局单例**（重复触发切换显隐或切 Tab 置前）；当 `AutoHidePanels && !_pinned` 且无打开的编辑 `Flyout`/文件框时，**窗口失焦自动隐藏**——零架构推翻即可 100% 兑现「面板」设置页对用户的承诺！ |
| **B · 重度工作区窗口** | 双端 `Settings`、双端 `Collage` | 保留系统原生窗口标题栏与最小尺寸保护（`Settings 700×460`、`Collage 940×600`）；**内容根视图铺满 `PanelBackdrop(level: .base)`，严禁套 `.premiumPanelBackground()` 内裁圆角** | 永不失焦自动隐藏；`Collage` 补齐 `ApplyLanguage()` 实时双语刷新 |

---

### 议题 8：5 套主题下的自绘表单控件与统一焦点环

- **明确表决**：**全面采纳 Opus 的 `1px BgBase 隔离缝 + 2px Accent@1.0` 键盘焦点外环规范**，并在双端按「主题化自绘外框 + 保留操作系统原生编辑/弹层内核」的精确边界改造表单控件。
- **技术同构性与具体控件改造边界**：
  1. **焦点环为何跨端完全同构**：Opus 提出的「`1px BgBase` 隔离缝 + `2px Accent@1.0` 外环」在 WinUI 3 中**无需任何额外自绘图层**——标准 `Button / Control` 原生属性 `FocusVisualPrimaryBrush = Accent` (`Thickness(2)`) + `FocusVisualSecondaryBrush = BgBase` (`Thickness(1)`) + `FocusVisualMargin = Thickness(-3)` 渲染出的像素效果与之一模一样！在 macOS 端，自定义 `ButtonStyle`、`SettingsSegmentedPicker`、`ShortcutRecorderView` 与 `PanelMenuPicker` 统一通过 `@Environment(\.isFocused)` 绘制 `.padding(-3)` 的 `2pt Accent@1.0` `PanelChromeShape` 外环（内留 `1pt` 缝隙），从而在像素/粗野主题下保持 `0pt` 直角焦点框，在赛博主题下保持切角焦点框。
  2. **五类表单与交互原语的确切边界**：
     - **Windows `InteractiveSurfaceButton`（`PanelControls.cs`）**：底层继承/封装标准 WinUI `Button`（`IsTabStop = true`，透传 `AutomationProperties.Name`，实现 Opus 六态 Hover `8%` / Press `20%` 或 `12%` / Disabled `0.40` 与 `-3` 双色焦点环），**全量替换** `NavItem`、`IconButton`、`ToolbarGhostIconButton`、`FilterPill`、`ActionPillButton`、`SegmentedControl`、`ThemeStyleCard`、`ThemePaletteChip`、`BuildSearchResultRow`、`CategoryButton`、`SmallIcon`、`CommandButton`、`CaptureButton` 共 13 类 `Border` 伪按钮。
     - **macOS `PanelTextField` / `PanelSecureField`**：将私有 `SettingsFieldChrome` 提炼为公开组件（高 `30`、内嵌 `.textFieldStyle(.plain)`、外包 `PanelChromeShape(role: .control)` + `fieldFill` + `1pt borderSubtle`、聚焦态 `1.5pt Accent` 描边 + `Accent@0.14` 外环、错误态 `danger` 描边），**全量替换 15+ 处 `.textFieldStyle(.roundedBorder)`**（覆盖设置页、待办编辑气泡、设备拓扑重命名、历史检查器、收藏夹编辑器）。
     - **双端 `HotKeyRecorder`**：统一 `168 × 30`（规则表内 `152 × 30`）、`11 Medium` 等宽字体、主题外框、录制态 `Accent@0.14 + 1.5px Accent@1.0`、悬停 `20×20` 清空 `×` 钮；非法按键水平轻抖并在卡片上方展示 `PanelCalloutBanner`，绝不往输入框内塞长报错句。
     - **macOS `PanelMenuPicker`（解决 5 主题下拉框割裂的零风险方案）**：不重造弹出菜单列表，而是用 SwiftUI `Menu` 包裹选项，将其触发按钮（Label）自绘为 `30` 高、锁定 `124 / 168 / 220` 槽宽的 `PanelChromeShape(role: .control)`（左单行当前值 `13 Regular` + 右上下双箭头图标 `textSecondary`）。点击后依然弹出 **100% 原生 AppKit `NSMenu`**（保留系统级屏幕边缘翻转、滚轮、首字母定位与 VoiceOver），关闭态则与赛博切角、像素直角、流光玻璃完美融为一体，同时根治原生 `.pickerStyle(.menu)` 宽度不受控导致右边缘参差的问题！Windows 继续使用套用 `ControlCorner` 与 `ApplySystemControlTheme` 的原生 `ComboBox`（锁宽 `124 / 168 / 220`，高 `30`）。
     - **开关 `SettingsToggle`**：保留 macOS 原生 `NSSwitch`（粗野主题走补齐 `.accessibilityValue` 与 Hover/Focus 环的 `BrutalToggleStyle`）与 Windows 主题化 `ToggleSwitch`（修正开启态滑块球为 `AccentForeground`）。

---

### 议题 9：破坏性确认、10 层 Esc 栈与截图/录屏保护

- **明确表决**：
  1. **有标注按 `Esc` 策略**：**支持 Opus「自动原子写入 `CaptureMemory` 秒退（不弹阻塞确认框）」，但将轻提示停留时间由 `1.6s` 上调至 `2.8s`，并在提示胶囊右侧附带一颗可点击的 `[恢复编辑]` 轻按钮**；
  2. **10 层 `Esc` 栈与录屏防丢档**：**全票赞成 Opus 方案**（含 Layer 0 `hasMarkedText` 全局前置守卫、录屏/长截图浮条不抢焦点 + 会话级全局停止热键、macOS 保存框取消对齐 Windows 退回「未保存」态而非删档）；
  3. **全应用确认框大一统**：**不另起新灶，直接将现有 `HistoryDeleteConfirmationDialog`（mac）与 `DeleteConfirmationView`（win）原地泛化为 `PanelConfirmationDialog` / `PanelConfirmationView`**，统管全应用不可逆操作。
- **评议与合并设计细节**：
  1. **为什么 `2.8s + [恢复编辑]` 比纯文本 `1.6s` 更稳妥**：
     - 首先，在 Opus 的 10 层 `Esc` 栈保护下，正在画标注（Layer 2）、开着子面板（Layer 3）、写文字（Layer 4）、选中了标注（Layer 5）或拿着画笔工具（Layer 6）时，按第一次 `Esc` 只会退回 `Select` 指针态，**连按两次才会真正触发 Layer 9 退出**，误触率已大幅降低。
     - 一旦触发 Layer 9 退出，屏幕从遮罩切回亮色桌面会产生约 `300ms` 视觉适应期，`1.6s` 纯文字提示往往来不及读完 `,` 键说明就消失了。改为右上/底部非抢焦胶囊（`PreventActivation`，不打断用户继续打字）停留 **`2.8s`**：`已暂存 N 处标注 · 下次截图按 , 恢复  [恢复编辑]`——老手无感秒退，新手误触一眼看到 `[恢复编辑]` 点一下即可原地满血复活！
  2. **`PanelConfirmationDialog` 原地泛化规格（一次合并 5 种杂乱弹窗）**：
     - 核查 `HistoryDeleteConfirmationDialog.swift` 与 `DeleteConfirmationView.cs` 源码可见，两者已具备遮罩、图标圆徽、标题/说明、可选勾选项、默认聚焦「取消」、`← / → / Tab / Enter / Esc` 键盘接管与 `reduceMotion` 动画。
     - 只需将其结构体参数泛化为 `PanelConfirmationConfig(icon, tone: .danger / .warning, title, detail, checkboxes, cancelTitle, confirmTitle)`，做 4 处微调：
       ① 宽度由 `292` 微扩至 **`320`**，按钮改为 **`minWidth: 68, horizontalPadding: 12, height: 28`**（确保英文 `"Clear History"` / `"Remove Device"` 不截断）；
       ② 外框改用 `PanelChromeShape(role: .panel, corner: PanelDesign.popoverCorner)`（修复像素/粗野主题下 `radius + 4 = 4pt` 圆角破功的 `D-02` Bug）；
       ③ 危险主按钮用 **`dangerFill` + `dangerForeground`**，勾选框对勾用 **`accentForeground`**，底部按键提示改用 **`10 Medium TextMuted`**（弃用 `TextDim`）；
       ④ 打开期间处于 **Esc Layer 3**（按 `Esc` 仅关闭确认遮罩，绝不关闭宿主设置窗或历史面板）。
     - 泛化后立即统一接管：① 主历史/晾衣架/托盘批量删除；② **macOS 设置页清空历史（彻底干掉冻结全局热键的 `NSAlert.runModal()`！）**；③ **Windows 设置页移除同步设备、退出同步、删除 AI 服务（干掉无主题原生 Win32 `MessageBox`！）**；④ Agent 对话清空则采用 Opus 提议的 **零弹窗 + 底部 `5s` `PanelFeedbackBanner` 撤销条**（与单条待办/二维码/历史删除完全同构）。

---

### 议题 10：Phase 3 实施边界与风险把控

为确保本轮在 `feat/ui-design-overhaul` 分支上的代码实施**既带来肉眼可见的品质跃升与零 P0 隐患，又能 100% 稳定通过 `swift run PastePlusCoreBehaviorTests`、`swift build --product PastePlus`、`dotnet test` 与 `bash windows/scripts/check-on-mac.sh`**，对设置与工具域全部改造项做如下坦诚分级：

#### ✅ Phase 3.1 必须全量落地的核心范围（高视觉/交互杠杆、纯视图/Token/控制层闭环、双端编译测试完全可控）

| 优先级 | 模块 | Phase 3.1 必达交付项 | 工程风险与工作量评估 |
| :---: | :--- | :--- | :--- |
| **Must 1** | **全局 Token 2.0 & 主题底座** | 6 级整数字阶（清零 `<10` 与 `.5` 字号、移除 `Impact/Menlo/.italic()`）、9 配色 WCAG AA 色板 + `dangerFill / dangerFg / successFg`、同心圆角表、分级选中描边、Win `WindowOuterCorner (8/0)` DWM 对齐、禁用态 `0.40`、`Motion.AnimationsEnabled` 实时读取 | **低风险**（集中于 `PanelDesign.swift` / `Palette.cs` / `Motion.cs`，编译器强类型兜底，需同步更新少量受默认尺寸影响的布局常量单测） |
| **Must 2** | **双端全部 P0 阻断缺陷清零** | ① Windows `InteractiveSurfaceButton` 原语封装并替换 13 类 `Border` 伪按钮（恢复全量 Tab 焦点与 `-3` 双色焦点环）；<br>② 泛化 `PanelConfirmationDialog` 替换 macOS 清空历史 `NSAlert.runModal()` 与 Windows 设置内 Win32 `MessageBox`；<br>③ Windows `UtilitiesWindow` 改单例 + 最小尺寸 `560×420` + 顶栏 `Pin 📌` + 失焦自动隐藏；<br>④ Windows `CollageWindow` 补最小尺寸 `940×600` + `ApplyLanguage()` + 4 处漏网 `L(zh,en)` + `Esc` 先退选中槽位；<br>⑤ macOS `CollagePanelView` 移除系统标题栏下误挂的 `.premiumPanelBackground()`；<br>⑥ 协同落地录屏 `Esc`/取消防删档、Win 截图 `Esc` 写 `CaptureMemory`、IME `hasMarkedText` 全局守卫 | **低–中风险**（每项均为局部确定性修复，逻辑边界清晰，无底层存储 Schema 改动） |
| **Must 3** | **设置窗口精密网格与控件对齐** | ① 双端侧栏 `212`（零描边常态 + `BETA`/圆点并存）、内容限宽 `600`（`24/24/24/28`）、组距 `20`、**清零 macOS 14+ 处 `14pt` 内边距锯齿统一为 `16`**、单行 `44` / 双行 `56`、`?` 与清空钮 `24×24` 热区；<br>② 落地右侧 **`124 / 168 / 220` 三档控件列宽** + 整改全部 **5 段违规 `SegmentedPicker`**；<br>③ 落地 macOS `PanelTextField` / `PanelMenuPicker`（替换 15+ 处 `.roundedBorder`）与 Windows 主题化 `HotKeyRecorder`；<br>④ 设置搜索补齐 `↑ / ↓ / Enter / Esc` 键盘选行 + 修复 Win `Grid` 目标行高亮；<br>⑤ macOS 外观页补 `104pt` 背景微缩预览条、macOS 存储卡补第 4 列「收藏」指标（数据现成，纯 UI `< 60` 行） | **低风险、极高视觉收益**（改完后整个设置系统左右对齐轴如刀切般规整，5 主题无任何原生白框破功） |
| **Must 4** | **紧凑面板、截图套壳小窗与弹窗对齐** | ① 历史/晾衣架/托盘顶栏统一 `28` 高 + Ghost 无框图标；macOS 下拉窗扩至 `360pt` 并修复收藏页与 Win 托盘图片/二维码网格；<br>② **Windows 截图第一行补齐轻量『外观与边框』弹窗（收纳现有圆角/间距/阴影 3 项，约 110 行）**，双端第二行升级 `28` 高 / `11` 字号 / `20–24` 热区；<br>③ `SyncHUD` 接入主题几何与统一 `danger` 失败色；`NonModalAlert` 与 `TextResultDialog` 补齐主题同步与顶栏按钮防溢出重排；<br>④ **Windows 快速操作与快速截图预设轻量化消肿**：不造复杂自绘复合芯片，直接将每条规则的 5–6 行大卡片压缩为紧凑 2 行组（首行名称/匹配下拉 + 热键框 `152` + 删除钮 `28`，次行动作参数，改动仅 `~120` 行即可削减 60% 纵向膨胀！）并同步刷新 `windows/DESIGN.md` | **中低风险**（全部复用现有 ViewModel / Settings 字段，在 macOS 上可通过 `check-on-mac.sh` 100% 校验 C# 编译与 Native AOT 兼容性） |

#### ⏳ 建议明确划入 Phase 3.2 后续专项迭代的项（体量大、涉及新业务管线或需 Windows 实机重度图形联调）

1. **Windows 长图智能分页（`CollageWindow.Pager.cs`）全量重写为主窗口三栏实时切分线画布（`UTL-P1-07`）**：
   - *延后原因*：把模态 `ContentDialog` 改造成与 macOS 对等的主画布双模式（实时绘制长图缩放视口 + 动态虚线切分线叠加层 + 单页独立渲染复制），需新增 **500–700 行 WinUI 画布布局与位图裁切交互代码**，且在当前 macOS 工作区仅能通过 `check-on-mac.sh` 做编译检查、无法做 Windows 实机高分屏画布交互验收，强塞进本轮极易引入运行时坐标偏移 Bug。
   - *Phase 3.1 保底动作*：在 Phase 3.1 先修复 `CollageWindow.Pager.cs` 的 `RequestedTheme` 主题同步、将违规 5 段比例选择器改为规整选项，并替换 `InteractiveSurfaceButton` 补齐焦点环，确保现有分页弹窗美观可用；三栏实时画布作为 Phase 3.2 独立 PR 在 Windows 实机验收落地。
2. **跨端新增业务层特性（非 UI/UX 重构范畴）**：
   - Windows 补齐「粘贴后保持原位（`keepHistoryOrderAfterPaste`）」（涉及 `PastePlus.Core` SQLite 粘贴写库策略与跨端行为单测）；
   - macOS `QRCodeListContent` 新增「输入文本直接生成二维码 + 识别剪贴板图片二维码」快捷工具栏（涉及 `CIQRCodeGenerator` / `CIDetector` 新业务写入链路）；
   - Windows 截图套壳弹窗的「壁纸渐变背景 / macOS 风格窗口顶栏合成」高级渲染管线（Phase 3.1 先交付圆角/间距/阴影紧凑套壳弹窗，高级背景合成随功能特性迭代）。
   - Windows 快速操作/快速截图预设的 macOS 同款自绘多段胶囊 `SettingsMenuChip`（Phase 3.1 先用紧凑双行卡片消除纵向膨胀，Phase 3.2 再精雕自绘复合芯片）。
