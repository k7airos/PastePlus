# PastePlus Phase 4 独立设计规范验收报告（Track B · 设置中心、独立工具、确认弹窗、键盘无障碍与 `windows/DESIGN.md` 一致性）

- **验收角色**：Track B 独立设计规范验收官（Gemini Neon · xhigh）
- **核查分支与基线**：初验 `feat/ui-design-overhaul` @ `7e3efe2` → 复验签发 `feat/ui-design-overhaul` @ `880b06c`（工作区 `/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`）
- **核查依据**：
  - 总规范：[`docs/ui-review/DESIGN-SYSTEM-SPEC.md`](DESIGN-SYSTEM-SPEC.md)（重点 §1.2、§2、§3.1、§4、§5.1、§6.2、§6.3）
  - 机读真源：[`docs/design-tokens.json`](../design-tokens.json)
  - 实施清单与延后边界：[`docs/ui-review/IMPLEMENTATION-PLAN.md`](IMPLEMENTATION-PLAN.md)（§3.1 必达项 vs §3.2 延后项）
  - 初审台账：[`docs/ui-review/02-audit-settings-and-utilities-carbon.md`](02-audit-settings-and-utilities-carbon.md)
- **验收方式**：全量静态源码逐行核验 + 全仓正则清零审计 + `git show 880b06c` 逐项闭环复验
- **总体结论**：**✅ SIGN-OFF（正式签发通过 — 0 P0 / 0 P1 / 0 P2 残留 @ `880b06c`）**
  - 初验（`7e3efe2`）为有条件待闭环（0 P0 / 2 P1 / 7 P2）：设置中心网格、13 类 Windows 伪按钮无障碍迁移、双端 5 段分段器清零、非模态确认框替代 `NSAlert.runModal()` / 主程序 `MessageBoxes`、Agent 授权弹窗默认「允许到退出」、macOS 拼图去 `.premiumPanelBackground()`、Windows `UtilitiesWindow` 单例与外部左键拖入延迟保护、双端同步 HUD 与 `TextResultDialog` 改造等核心功能与交互均零 P0 高标准落地。
  - 终局复验（`880b06c`）：全部 2 项 P1（`TB-P1-01` `windows/DESIGN.md` 全量刷新、`TB-P1-02` Track C 交叉修复 `ScreenshotCanvasAgentSurface.swift` 清零 `.roundedBorder`）及全部 7 项 P2（`TB-P2-01`–`TB-P2-07`）均已完整闭环，叠加 Lead 双端全量构建与 1203/1203 单测通过、全仓正则清零，Track B 正式签发 **SIGN-OFF**（详见第五节）。

---

## 一、逐项核验总览表

| 编号 | 核查主题 | 状态 | 核心证据与结论摘要 |
| :--- | :--- | :---: | :--- |
| **1.1** | 设置窗口默认 `812×600` / 最小 `700×460` | ✅ PASS | 双端统一定义于 `SettingsWindowLayout` (`DomainModels.swift:1418-1422`) 与 `SettingsLayout` (`SettingsLayout.cs:6-9`) |
| **1.2** | 侧栏 `212`、常态无边框、搜索/导航高 `32`、`BETA(10)`+圆点并存、`warning` 权限点、版本号订阅主题+`textMuted` | ✅ PASS | 双端 100% 达标（`SettingsPanelView.swift:104,341-387,838-849`；`SettingsWindow.cs:43-44,474-587`；`SettingsWindow.Search.cs:138`）；仅 `BETA/NEW` 彩字压彩底归 P2 |
| **1.3** | 阅读列 `MaxWidth=600` (`24/24/24/28`)、组距 `20`、组头/卡/脚注 `8`、卡片行水平内边距全量 `16` | ✅ PASS *(880b06c)* | 全仓设置卡片 `14pt` 残留已 **100% 清零**；`SettingsPanelView+Shortcuts.swift:278` 组头间距已于 `880b06c` 修正为 `spacing: 8`（`TB-P2-02` 闭环） |
| **1.4** | 单行 `44` / 双行 `56`、说明 `12 Regular TextMuted`、`?` 行间距一致、右槽 `124/168/220` 与滑块 `220` | ✅ PASS *(880b06c)* | 行高、说明、`?` 负边距补偿与双端 220 滑块全绿；Windows 5 处短单位下拉/存储配额/模型框槽宽已于 `880b06c` 对齐 `124/168`（`TB-P2-03` 闭环） |
| **2.1** | macOS 清零 `.textFieldStyle(.roundedBorder)` 与 `PanelMenuPicker` 槽宽对齐 | ✅ PASS *(880b06c)* | 设置与独立工具 15+ 处及 `ScreenshotCanvasAgentSurface.swift:1682` 已全量迁移至主题化输入框，`880b06c` 全仓 `.roundedBorder` **0 命中**（`TB-P1-02` 闭环） |
| **2.2** | 双端 4 处原 5 段 `SegmentedPicker` 清零（严格 2–4 项） | ✅ PASS | 历史保留时间（双端）、Win 截图默认动作、Win 快速操作、Win 长图比例全部改为下拉，全仓分段均 ≤ 4 项 |
| **2.3** | Windows `InteractiveSurfaceButton`/`SurfaceButton` 覆盖 13 类伪按钮、焦点环 `(-3, 2+1)` 与 `ToggleSwitchKnobFillOn` | ✅ PASS | 13 类伪按钮（含 `8dc7a34` 主题卡/配色芯片/拼图右栏）100% 迁移并配方向键单选与 UIA `SelectionItem`；附 2 处 P2（星标 `20×20`、`0.56` 禁用透明度） |
| **2.4** | Windows `HotKeyBox` → `HotKeyRecorder`（`168×30` 等宽/清空/外部报错）与规则 2 行压缩 | ✅ PASS | `HotKeyBox.cs:26-320` + `SettingsWindow.QuickActions.cs:141-165` + `SettingsWindow.QuickPresets.cs:44-157` 全部符合 |
| **2.5** | 设置搜索 `↑/↓/Enter/Esc`、Win `Grid` 高亮、mac `104pt` 预览、4 列收藏、英文芯片与 700 宽精简+`.help()` | ✅ PASS | 双端键盘检索+IME 守卫、Win `Highlight` 全元素兼容、macOS `SettingsBackdropPreview(104)`、4 列统计与 `7e3efe2` 精修全数核实通过 |
| **3.1** | 清零 `NSAlert.runModal()` 与主程序 `MessageBoxes`；`PanelConfirmation*` 规格；Agent 授权默认「允许到退出」 | ✅ PASS | 0 处 `NSAlert.runModal()`、主程序 0 处 `MessageBoxes`（`PastePlus.Installer` 引用完好）、`320`/`28`/`dangerFill+#FFF`/`accentForeground`/Tab+Space/Esc 2.5 与 Agent 默认按钮 100% 达标 |
| **3.2** | macOS `CollagePanelView` 去 `.premiumPanelBackground()`；Win `CollageWindow` 最小 `940×600`/`ApplyLanguage`/双语/`Esc`/Pager | ✅ PASS | 全部必达项通过（Win Pager 三栏实时切分线画布按 `IMPLEMENTATION-PLAN.md §3.1` 明确延后至 Phase 3.2） |
| **3.3** | Windows `UtilitiesWindow` 单例、最小 `560×420`、`Pin`、失焦自动隐藏 + 外部左键拖入延迟保护 | ✅ PASS | 单例、`UtilitiesDeactivateTracker` + `AllowDrop(handledEventsToo)` + 35ms 按需轮询 + 125 行单测全部验证通过（附 1 处 P2 对勾前景色） |
| **3.4** | `SyncHUD` 主题与 `danger` 失败色、`NonModalAlert` 深浅色、`NonModalUpdateUserDriver` 去感叹号、`TextResultDialog` 主题与顶栏 | ✅ PASS | 双端全部必查点精确达标 |
| **4.1** | `windows/DESIGN.md` 与 `windows/HANDOFF.md` 同步核查 | ✅ PASS *(880b06c)* | `880b06c` 已全量刷新 `windows/DESIGN.md`（+139/-121 行）与 `windows/HANDOFF.md` 3 处旧差异描述，过期数值清零（`TB-P1-01`、`TB-P2-07` 闭环） |

---

## 二、逐项详细核查证据

### 1. 设置中心精密网格与双端一致性（§6.2）

#### 1.1 窗口默认尺寸 `812×600` 与最小尺寸 `700×460` — `✅ PASS`
- **macOS**：
  - `Sources/PastePlusCore/DomainModels.swift:1418-1422`：`SettingsWindowLayout.defaultWidth = 812`、`defaultHeight = 600`、`minimumWidth = 700`、`minimumHeight = 460`。
  - `Sources/PastePlus/AppDelegate.swift:839`：`ensureSettingsPanel()` 以 `SettingsWindowLayout.defaultWidth/defaultHeight` 初始化窗口。
  - `Sources/PastePlus/SettingsPanelView.swift:115-119`：根视图约束 `.frame(minWidth: SettingsWindowLayout.minimumWidth, minHeight: SettingsWindowLayout.minimumHeight)`。
- **Windows**：
  - `windows/src/PastePlus.Core/Presentation/SettingsLayout.cs:6-9`：`WindowWidth = 812`、`WindowHeight = 600`、`MinimumWidth = 700`、`MinimumHeight = 460`。
  - `windows/src/PastePlus.App/Views/SettingsWindow.cs:41-42, 157-158, 290-291`：`OverlappedPresenter.PreferredMinimumWidth/Height` 与 `PlaceOnCurrentDisplay()` 均引用 `SettingsLayout` 常量并按显示器 DPI 换算。

#### 1.2 侧栏 `212`、边框、高 `32`、`BETA`+圆点、告警色与版本号 — `✅ PASS`
- **侧栏宽 `212`**：macOS `DomainModels.swift:1423` + `SettingsPanelView.swift:104`；Windows `SettingsLayout.cs:10` + `SettingsWindow.cs:43, 323`。
- **常态无多余边框**：
  - macOS `SettingsPanelView.swift:353-363`：常态底色 `Color.clear` 无描边，仅选中态在 `Glass` 下叠加细边。
  - Windows `SettingsWindow.cs:587`：`customPainter` 明确返回 `(selected ? palette.SelectedFill : hover ? palette.BgHighlight : transparent, transparent, 0)`，常态与选中均无冗余描边。
- **搜索框与侧栏导航项高 `32`**：
  - macOS `SettingsPanelView.swift:341, 387`（`PanelDesign.controlHeightProminent = 32`，定义于 `PanelDesign.swift:1603`）。
  - Windows `SettingsWindow.Search.cs:138`（`Height = 32`）与 `SettingsWindow.cs:44, 581`（`SettingsNavHeight = 32`）。
- **`BETA (10)` 与未读/告警圆点并存**：
  - macOS `SettingsPanelView.swift:344-348` 依次渲染 `SettingsBetaBadge(compact: true)`（`SettingsGuidanceComponents.swift:36` 字号 `10 Bold`）与 `sidebarIndicatorDot(for: section)`（`6×6` 圆点），互不排斥。
  - Windows `SettingsWindow.cs:554-556` 将 `NewBadgePill("BETA")`（`SettingsWindow.Guidance.cs:96` 字号 `10 SemiBold`）与 `6×6` `Ellipse` 放进同一水平 `StackPanel marks`，允许并存。
- **权限告警点使用 `warning`（清除裸 `Color.orange`）**：
  - macOS `SettingsPanelView.swift:378`：`Circle().fill(PanelDesign.warning).frame(width: 6, height: 6)`；权限页图标徽章亦改为 `PanelDesign.accent` / `PanelDesign.danger`（`SettingsPanelView+System.swift:16, 68`）；全仓设置页 grep `Color.(orange|indigo|red)` 为 **0 命中**。
- **左下角版本号订阅主题且使用 `textMuted`**：
  - macOS `SettingsPanelView.swift:838, 845, 849`：`SettingsCopyableVersionPill` 订阅 `@ObservedObject private var themeController = PanelThemeController.shared` + `let _ = themeController.revision`，常态前景色为 `PanelDesign.textMuted`，字号 `10pt` 等宽（`DesignTokensTests.swift:512-515` 护栏保护）。
  - Windows `SettingsWindow.cs:474, 495-520`：`BuildSidebarFooter` 在 `Build()` 换主题时重建，版本号使用 `11pt Cascadia Mono` + `_palette.TextMuted`，外层使用可聚焦 `InteractiveSurfaceButton`。

#### 1.3 阅读列、组距、组头/卡片/脚注间距与卡片内 `16` 水平内边距 — `⚠️ PARTIAL`
- **阅读列 `MaxWidth = 600`（外边距 `24/24/24/28`）**：
  - macOS `DomainModels.swift:1424` + `SettingsPanelView.swift:549, 567, 608-610`（顶部 `.padding(.top, 24)`、水平 `.padding(.horizontal, 24)`、底部 `.padding(.bottom, 28)`）。
  - Windows `SettingsLayout.cs:12` + `SettingsWindow.cs:330`（`Padding = new Thickness(24, 24, 24, 28)`）+ `SettingsWindow.cs:625` & `SettingsWindow.Search.cs:270`（`MaxWidth = SettingsLayout.ColumnMaxWidth`）。
- **组距 `20`**：macOS 全部 11 分区主 `VStack`（含原 `14pt` 的 `permissionSettings` 现 `SettingsPanelView+System.swift:9`）与 `SettingsAdvancedSection` 展开区（`SettingsGuidanceComponents.swift:120`）均为 `spacing: 20`；Windows `SettingsWindow.cs:625`、`SettingsWindow.Guidance.cs:402` 均为 `Spacing = 20`。
- **卡片内全量行水平内边距统一 `16`（零 `14pt` 漏网）**：
  - 全仓 grep `padding(.*14)` / `horizontal, 14` / `EdgeInsets.*14` 核查全部 `Settings*.swift`、`HistoryTabsSettingsView.swift`、`SettingsWindow*.cs`：所有 `SettingsRow`、`SettingsDivider`、折叠头（`+General.swift:212`、`SettingsWindow.Sound.cs:142`）、规则表头/行（`+Shortcuts.swift:481,521`、`QuickActions.cs:148`）、预设行（`+Screenshot.swift:361`）、标签排序行与预览（`HistoryTabsSettingsView.swift:50,83,99,265`、`SettingsWindow.HistoryTabs.cs:139,163,261,376`）、高级抽屉（`SettingsGuidanceComponents.swift:97`、`SettingsWindow.Guidance.cs:380`）、搜索结果行（`SettingsSearchCatalog.swift:669`、`SettingsWindow.Search.cs:405`）、AI/同步表单行全部统一为 **`16`**，**0 处 `14pt` 残留**（`PanelComponents.swift:380` 的 `.padding(14)` 属于 `PanelEmptyState`，非设置卡片行）。
- **偏差 [TB-P2-02]**：`Sources/PastePlus/SettingsPanelView+Shortcuts.swift:278` `quickActionsSection` 外层 `VStack(alignment: .leading, spacing: 7)` 仍为 `7`（其余 `SettingsGroup` 及所有分区组头→卡片→脚注间距均为 `8`）。

#### 1.4 行高 `44/56`、行说明、`?` 间距与右侧三档槽位 `124/168/220` — `⚠️ PARTIAL`
- **行高 `44` / `56`**：macOS `PanelComponents.swift:1166` (`minHeight: hasDetail ? 56 : 44`)；Windows `SettingsLayout.cs:16-18` + `SettingsWindow.cs:1886`。
- **行说明 `12 Regular TextMuted`**：macOS `PanelDesign.swift:1757-1758` (`detailFont = Font.system(size: 12, weight: .regular)`) + `PanelComponents.swift:1152-1158`；Windows `SettingsWindow.cs:1877-1881`（`12 Regular _palette.TextMuted`，`LineHeight = 16`，`MaxLines = 1` + `ToolTip`）。
- **`?` 行与普通行标题→说明间距一致**：
  - macOS `PanelComponents.swift:956, 988-989`：`SettingsHelpButton` 保持 `24×24`（`hitTargetMicro`）点击热区，同时施加 `.padding(.vertical, -5).padding(.horizontal, -3)` 避免撑高标题行（`DesignTokensTests.swift:508-510` 护栏保护）。
  - Windows `SettingsWindow.cs:1839-1844`：`HelpBadge` 保持 `24×24` 点击热区并施加 `Margin = new Thickness(0, -3, 0, -3)`。
- **滑块统一 `136 + 8 + 44 + 8 + 24 = 220`**：
  - macOS `PanelComponents.swift:1232, 1239, 1246, 1282`（`SettingsSliderControl` 全站复用，锁定 `slotWideWidth = 220` × `controlHeightStandard = 30`）。
  - Windows `SettingsLayout.cs:23-29` + `SettingsWindow.cs:1904-1917`（`SliderSlot` 覆盖表面不透明度、背景图 3 滑块、音量、晾衣杆软硬度、吸附延迟全部 7 处滑块，`SettingsAndUtilitiesPolicyTests.cs:9` 单测断言 `== 220`）。
- **偏差 [TB-P2-03]（Windows 槽宽分档漂移）**：macOS 下拉与配额已严格按 `124 / 168 / 220` 分档，但 Windows 有 4 处未传对应分档常量：
  - `windows/src/PastePlus.App/Views/SettingsWindow.Recording.cs:100`：默认帧率 `Choice` 未传 `SettingsLayout.CompactSlot`，落入 `168`（macOS `+Recording.swift:71` 为 `124`）。
  - `windows/src/PastePlus.App/Views/SettingsWindow.Sync.cs:534`：自动接收上限 `Choice` 未传 `CompactSlot`，落入 `168`（macOS `+Sync.swift:562` 为 `124`）。
  - `windows/src/PastePlus.App/Views/SettingsWindow.Agents.cs:292`：图片长边上限 `Choice` 未传 `CompactSlot`，落入 `168`（macOS `+Agents.swift:415` 为 `124`）。
  - `windows/src/PastePlus.App/Views/SettingsWindow.Storage.cs:91-92`：`retention` 与 `count` `Number(...)` 用默认 `CompactSlot (124)`，而同页高级配额 `:93-97` 与 macOS 全量 `SettingsBudgetField` (`PanelComponents.swift:1895`) 为 `StandardSlot (168)`；另 `SettingsWindow.Ocr.cs:383` 自定义翻译模型输入框 `Width = 118`（非标准槽宽）。

---

### 2. 表单控件主题化、分段约束与焦点无障碍（§5.1, §6.2）

#### 2.1 macOS `.textFieldStyle(.roundedBorder)` 全仓清零与 `PanelMenuPicker` — `⚠️ PARTIAL`
- 设置中心与独立工具全部 15+ 处历史 `.roundedBorder` 均已替换为 `PanelTextField` / `PanelSecureField`（`PanelComponents.swift:1304-1378`）：
  - `SettingsPanelView+Agents.swift:317, 599, 610, 616, 646, 710, 720, 721`
  - `SettingsPanelView+Screenshot.swift:294`
  - `SettingsPanelView+Sync.swift:181, 187, 719`
  - `TodoPanelView.swift:611, 633, 635`
  - `SyncDeviceMap.swift:464`
- `PanelMenuPicker` / `PanelSelectionMenuPicker`（`PanelComponents.swift:1383-1479`）：高 `30pt`、槽宽枚举 `PanelSlotWidth (.compact 124 / .standard 168 / .wide 220 / .custom)`（音效事件为 `.custom(182)` + `8` + `IconOnlyButtonStyle 30` = `220`，`+General.swift:237`）、弹出原生 `Menu`、带 `.panelControlFocusRing()`。
- **❌ 偏差 [TB-P1-02]**：全仓 grep `roundedBorder` 检出 **1 处漏网**：
  - `Sources/PastePlus/ScreenshotCanvasAgentSurface.swift:1682`：`inputBar` 中的多行 `TextField(..., axis: .vertical)` 仍使用 `.textFieldStyle(.roundedBorder)`，未改用 `.textFieldStyle(.plain)` + 主题外框，违反全仓清零红线。

#### 2.2 双端 4 处原 5 段 `SegmentedPicker` 清零（严格 2–4 项） — `✅ PASS`
- 原 5 段点位逐一核实：
  1. macOS 历史保留时间：`SettingsPanelView+HistoryStorage.swift:95-106` → `PanelSelectionMenuPicker` ✅
  2. Windows 历史保留时间：`SettingsWindow.Storage.cs:288-314` → `Choice` 下拉 ✅
  3. Windows 截图选区后默认动作：`SettingsWindow.cs:1554-1559` → `Choice` 下拉 ✅
  4. Windows 快速操作动作：`SettingsWindow.QuickActions.cs:53-61` → `Choice` 下拉 ✅
  5. Windows 长图分页比例：`CollageWindow.Pager.cs:186-194` → `ComboBox` 下拉 ✅
- 全仓复核双端所有其余分段选择器（`+General.swift:41,109`、`+Panels.swift:14,27,97,118`、`+Recording.swift:12,57,144,155`、`TodoPanelView.swift:642`、`CollagePanelView.swift:416`、`HistoryInspectorPanel.swift:27`、`ScreenshotOverlayView.swift:3203`、`SettingsWindow.cs:642,666,1572`、`SettingsWindow.Agents.cs:409`、`SettingsWindow.Ocr.cs:74,98`、`SettingsWindow.Recording.cs:102,119,169,170`、`UtilitiesWindow.cs:709`、`CollageWindow.cs:292`）：全部严格落在 **2–4 项** 区间。

#### 2.3 Windows `InteractiveSurfaceButton` 覆盖 13 类伪按钮、焦点环与 `ToggleSwitchKnobFillOn` — `✅ PASS`
- **13 类原 `Border + Tapped` 伪按钮全覆盖核查**：
  1. 侧栏导航项 `NavItem` → `SurfaceButton`（`SettingsWindow.cs:579`）✅
  2. 主题形态卡 `ThemeStyleCard` → `SurfaceButton` + `BindSingleSelectGroup`（`SettingsWindow.cs:769, 1098`）✅
  3. 配色芯片 `ThemePaletteChip` → `SurfaceButton` + `BindSingleSelectGroup`（`SettingsWindow.cs:824, 1158`）✅
  4. 版本号胶囊 `versionPill` → `SurfaceButton`（`SettingsWindow.cs:513`）✅
  5. 问号帮助 `HelpBadge` → `SurfaceButton` `24×24`（`SettingsWindow.cs:1825`）✅
  6. 清空搜索 `clearButton` → `SurfaceButton` `24×24`（`SettingsWindow.Search.cs:92`）✅
  7. 搜索结果行 `BuildSearchResultRow` → `SurfaceButton`（`SettingsWindow.Search.cs:402`）✅
  8. 全局 `IconButton` / `FilterPill` / `ActionPillButton` / `SegmentedControl` → 底层均为真实 WinUI `Button` (`SurfaceButton` / `SegmentedControl` roving TabStop + `←/→/Home/End`)（`PanelControls.cs:1058, 1075, 1126, 1213, 1512, 1600`）✅
  9. 待办分类钮 `CategoryButton` → `SurfaceButton`（`UtilitiesWindow.cs:476`）✅
  10. 待办完成勾 `check` → `SurfaceButton` `28×28`（`UtilitiesWindow.cs:534`）✅
  11. 待办优先级选择 → `CreateSegmented` 真实 `Button`（`UtilitiesWindow.cs:709`）✅
  12. 卡片小图标 `SmallIcon` → `SurfaceButton`（`UtilitiesWindow.cs:972`）✅
  13. 拼图 `CommandButton`、`AspectPicker`、风格预设芯片、`TemplateTile` (+`star`)、背景/边框色板 `ColorRow`、文字链接 `TextLinkButton`、槽位移除钮 → 全量迁移至 `SurfaceButton` + `BindSingleSelectGroup` + `FocusKeyboardWhenReady`（`CollageWindow.cs:305, 336, 707, 892, 923, 956, 1084, 1141, 1174, 1277, 1301`，覆盖提交 `8dc7a34`）✅
- **焦点环与开关圆球契约**：
  - `PanelControls.cs:629-656`：`ApplyFocusVisual` 与 `ApplySystemControlTheme` 统一设定 `FocusVisualPrimaryBrush = Accent`（厚 `2`）、`FocusVisualSecondaryBrush = BgBase`（厚 `1`）、`FocusVisualMargin = -3`，与 macOS `1px` 缝 + `2px` 外环像素同构。
  - `PanelControls.cs:685, 702`：`ToggleSwitchKnobFillOn* = onAccent (AccentForeground)`、`ToggleSwitchKnobFillOnDisabled = AccentForeground @ 0.40`。
  - `PanelControls.cs:256-273`：`SelectableSurfaceButtonAutomationPeer` 实现 `ISelectionItemProvider` 并同步 `PositionInSet`/`SizeOfSet`/`ItemStatus`。
- **附记 P2 细项**：
  - **[TB-P2-01]**：两处残留旧禁用透明度 `0.56` 未收敛至 `0.40`：`Sources/PastePlus/SettingsPanelView+Panels.swift:110` 与 `windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs:377`。
  - **[TB-P2-04]**：`windows/src/PastePlus.App/Views/CollageWindow.cs:1187` 拼图版式星标钮 `star` 尺寸为 `20×20`，低于 §1.2 `hitTargetMicro ≥ 24×24` 底线。

#### 2.4 Windows `HotKeyBox` 升级与快速操作/预设 2 行压缩 — `✅ PASS`
- `windows/src/PastePlus.App/Views/HotKeyBox.cs:26-28, 56-145, 297-350`：
  - 宽 `168`（`CompactRuleWidth = 152`）× 高 `30`，`Cascadia Mono, Consolas 11 Medium`，真实可聚焦 `Button` + `ApplyFocusVisual`；
  - 悬停或录制态展示 `24×24` 清空 `×` 按钮；
  - 非法按键触发轻抖（遵守 `Motion.AnimationsEnabled`）并通过 `Rejected` 回调写入框外状态行（`SettingsWindow.cs:1291`、`QuickActions.cs:76`、`QuickPresets.cs:66`），框内仅保留短语不截断。
- 快速操作与预设紧凑 2 行压缩：
  - `SettingsWindow.QuickActions.cs:32-39, 141-165`：所有规则并入单张 `SettingsGroup` 卡片，每条经 `RuleRow` 压缩为 2 行，删除改走 5s `ShowUndo`。
  - `SettingsWindow.QuickPresets.cs:33-38, 152-157`：复用单卡 `RuleRow` 2 行布局，仅选「保存」时显示保存位置行，删除走 5s `ShowUndo`。

#### 2.5 设置搜索键盘导航、Win `Grid` 高亮、macOS 预览/4 列统计/英文适配 — `✅ PASS`
- **设置搜索 `↑/↓/Enter/Esc`**：
  - macOS `SettingsPanelView.swift:296-312, 628-636`：支持 `↑/↓`（带 `hasMarkedText()` IME 守卫 + `scrollTo`）、`onSubmit` 跳转、`onExitCommand` 先清空再失焦。
  - Windows `SettingsWindow.cs:111-125` + `SettingsWindow.Search.cs:186-218`：带 `_ime.IsComposing` 守卫、`SettingsSearchNavigation.Move` 循环移动高亮、`Enter` 跳转、`Esc` 二段退出。
- **Windows `Grid` 目标行高亮修复**：`SettingsWindow.Search.cs:456-484` `Highlight(FrameworkElement)` 分别处理 `Border`、`Grid`、`StackPanel`、`Control`，对 `image_export_format` / `win_v_takeover` / `sound_events` 等目标均渲染 `Accent @ 0.12` + `1.5 Accent @ 0.60` 并于 `1300ms` 自动还原。
- **macOS 外观页 `104pt` 背景实时预览条**：`SettingsPanelView+Appearance.swift:182-186, 396-445`（`SettingsBackdropPreview.height = 104`）。
- **macOS 存储卡 4 列收藏指标**：`SettingsPanelView+HistoryStorage.swift:413-444`（图片 / 文本 / 记录 / 收藏 4 列）。
- **macOS 外观页英文配色芯片 812/700 防截断 & 700 英文说明精简 + `.help()`**：
  - `PanelComponents.swift:795-800, 859-862`：`itemCount == 4 ? 200 : 170` + `.frame(maxWidth: .infinity, alignment: .leading)`（`DesignTokensTests.swift:505-506` 护栏保护）。
  - `PanelComponents.swift:1158`（`SettingsRow` `.help(detail)`）、`SettingsGuidanceComponents.swift:89, 361` 及提交 `7e3efe2` 对 7 个设置分区英文说明的精简均已落盘。

---

### 3. 两类窗口外壳、独立工具与非模态确认框（§6.2, §6.3）

#### 3.1 清零 `NSAlert.runModal()` 与主程序 `MessageBoxes`；非模态确认框与 Agent 授权 — `✅ PASS`
- **macOS `NSAlert.runModal()` 全仓清零**：全仓 grep `NSAlert|runModal` 证实 **0 处** `NSAlert.runModal()`；所有文件对话框均为 `NSOpenPanel`/`NSSavePanel`；`UpdateManager.swift:101,120`、`NonModalUpdateUserDriver.swift:17,36`、`AgentRuntimeHost.swift:642` 全走 `NonModalAlert.show`；清空历史（`+HistoryStorage.swift:525`）、移除同步设备（`+Sync.swift:523`）、退出同步（`+Sync.swift:698`）、删除 AI 服务（`+Agents.swift:973`）全走设置窗口内 `PanelConfirmationDialog`。
- **Windows 主程序 `MessageBoxes` 全仓清零**：全仓 grep 证实 `windows/src/PastePlus.App/` **0 处**调用 `MessageBoxes`（仅 `PastePlus.Native/Windowing/Dialogs.cs:15` 启动失败兜底 `PInvoke.MessageBox` 属规范允许例外）；`windows/src/PastePlus.Installer/PastePlus.Installer.csproj:26` 与 `Program.cs:47,59,67,102,201` 对 `MessageBoxes.cs` 的共享编译引用保持完好。
- **`PanelConfirmationDialog` / `PanelConfirmationView` 核验**：
  - 宽 `320`：`HistoryDeleteConfirmationDialog.swift:140` / `DeleteConfirmationView.cs:51` ✅
  - 按钮高 `28`、`minWidth 68`：`HistoryDeleteConfirmationDialog.swift:142, 463-464` / `DeleteConfirmationView.cs:53-54, 332-333` ✅
  - 危险按钮 `dangerFill + #FFFFFF` (`dangerForeground`)：`HistoryDeleteConfirmationDialog.swift:494, 500` / `DeleteConfirmationView.cs:136-138` ✅
  - 勾选框对勾 `accentForeground`：`HistoryDeleteConfirmationDialog.swift:615` / `PanelControls.cs:681` ✅
  - Tab/Space 勾选框可达 + Esc Layer 2.5：`HistoryDeleteConfirmationDialog.swift:62-75, 297-318, 391-409` / `DeleteConfirmationView.cs:254-294` + `SettingsWindow.Feedback.cs:109-112` ✅
- **Agent 授权弹窗回车默认「允许到退出」**：`AgentRuntimeHost.swift:652-662` + `AgentCallerApprovalPolicy.swift:12-23`（`defaultButtonIndex = 1` 对应 `允许到退出 / Allow Until Quit`，`NonModalAlert.swift:92-100` 绑定回车与默认焦点，并启用 `guardsKeyboard: true` 0.6s 防误触）。

#### 3.2 拼图窗口外壳、最小尺寸、双语、`Esc` 与 Pager — `✅ PASS`
- **macOS `CollagePanelView.swift:208-211, 225`**：已移除 `.premiumPanelBackground()`（全仓 grep 确认仅 `HistoryPanelView` 与 `TodoPanelView` 保留无边框浮窗修饰器），改用 `.background(PanelBackdrop(level: .base))` + 最小 `940×600`（`DomainModels.swift:1428-1430`）+ 状态条 `PanelFeedbackBanner`。
- **Windows `CollageWindow.cs` & `CollageWindow.Pager.cs`**：
  - 最小 `940×600`：`CollageWindow.cs:107-108, 179-183` ✅
  - `ApplyLanguage()`：`CollageWindow.cs:256-268` + `App.cs:806` 注册 ✅
  - 双语零漏网：全文件扫描用户可见文本 **100% 经过 `L(...)`** ✅
  - `Esc` 先取消槽位选中再关窗：`CollageWindow.cs:1494-1503` ✅
  - `CollageWindow.Pager.cs:74, 186-194, 209`：已绑定 `RequestedTheme = _palette.ElementTheme`、`ApplySystemControlTheme` 与 5 项比例 `ComboBox`（三栏可视化切分线工作台按 `IMPLEMENTATION-PLAN.md §3.1` 归入 Phase 3.2 延后项）。

#### 3.3 Windows `UtilitiesWindow` 单例、最小尺寸、`Pin` 与失焦拖入保护 — `✅ PASS`
- **单例化**：`App.cs:121, 1513-1536`（`_utilitiesWindow` 单例 + `UtilitiesPanelPolicy.Resolve` 切换/收起/置前）。
- **最小尺寸 `560×420`**：`UtilitiesWindow.cs:79-80, 117-122`（`OverlappedPresenter.PreferredMinimumWidth/Height`）。
- **顶栏 `Pin` 按钮**：`UtilitiesWindow.cs:335-338, 351-358`（切换 `IsAlwaysOnTop`、取消延迟隐藏、恢复选中态与双语 Tooltip）。
- **失焦自动隐藏 + 外部左键拖入延迟保护**：`UtilitiesPanelPolicy.cs:37-124`（`UtilitiesDeactivateTracker`）+ `UtilitiesWindow.cs:96-103, 187-276`（`_root` 与编辑 `Flyout` 均开启 `AllowDrop = true` 并以 `handledEventsToo: true` 跟踪 `DragEnter/DragOver/DragLeave/Drop`，左键按下失焦进入 35ms 按需轮询，松手未入窗则隐藏，入窗/重新激活/钉住/关闭立即取消轮询；`WindowHelper.cs:160-167` 提供 `IsLeftMouseButtonDown` / `IsCursorOverWindow`；`SettingsAndUtilitiesPolicyTests.cs:48-149` 单测完备）。
- **macOS `TodoPanelView.swift:347-357, 611-647`**：分类按钮补齐 `.panelHoverSurface()` 与 `.control` 圆角，编辑器迁入 `PanelTextField` 与 `SettingsSegmentedPicker`。

#### 3.4 同步 HUD、`NonModalAlert`、`NonModalUpdateUserDriver` 与 `TextResultDialog` — `✅ PASS`
- **同步 HUD**：macOS `SyncHUDController.swift:454, 483-504` 接入 `PanelChromeShape(role: .card)`、`PanelChromeBorder`、粗野 0 阴影/像素硬阴影与 `PanelDesign.danger` 失败色；Windows `SyncHudWindow.cs:206, 280-287` 同步 `_palette.Danger` 失败色与 `_palette.CardCorner` + `OpaqueComposite`。
- **`NonModalAlert`**：`Sources/PastePlus/NonModalAlert.swift:85` 设置 `window.appearance = PanelTheme.nsAppearance`。
- **`NonModalUpdateUserDriver`**：`Sources/PastePlus/NonModalUpdateUserDriver.swift:41` 改为 `L("更新出错", "Update Error")`，已去感叹号。
- **`TextResultDialog`**：`windows/src/PastePlus.App/Views/TextResultDialog.cs:62, 114-149, 488-493` 绑定 `panel.RequestedTheme`、`ApplySystemControlTheme` 与 `ContentDialog.RequestedTheme = palette.ElementTheme`；顶栏收纳为左侧「目标语言 `112` + 翻译 + 恢复原文」与右侧「结构化复制 ▾ 菜单（Markdown 表格 / TSV / 去行号代码 / 保存 TXT）+ ⚙ 翻译配置图标钮」。

---

### 4. `windows/DESIGN.md` 与 `windows/HANDOFF.md` 同步核查 — `❌ FAIL`

虽然提交 `03e7650` 已刷新 `windows/DESIGN.md` 第 3 节「设置窗口」「工具窗口与弹窗」与第 8 节「删除与确认」（设置窗 `812×600`、侧栏 `212`、阅读列 `600`、行边距 `16`、槽宽 `124/168/220` 已更新），但逐节对照 `DESIGN-SYSTEM-SPEC.md`、`docs/design-tokens.json` 与现行代码后，**仍有 15+ 处高优先级过期参数残留在 `windows/DESIGN.md` 中**：

| `windows/DESIGN.md` 位置 | 文档现状（已过期） | `DESIGN-SYSTEM-SPEC.md` / 现行代码真值 |
| :--- | :--- | :--- |
| `:42, :47, :49, :58, :384`（第 1/9 节） | 保留已移除的「侧栏“PastePlus”」「侧栏“联系作者”」「页面副标题」；`:47` 把设置行说明与脚注写成 `11 Medium`（与同文档 `:189` 冲突） | 页面副标题/侧栏品牌行已移除；设置行说明与脚注统一 **`12 / 16 Regular TextMuted`** |
| `:62-71, :196, :402`（第 2/3/10 节） | 仍写「**全部 6 套主题**（`ink`/`paper`/`blueprint`/`glass`/`pixel`/`brutalism`）」「6 套主题响应式网格（最小高 `78`）」「粗野主义：霓虹黄强调」 | **5 套形态 × 9 套配色**（补 `sakura`/`glassDark`/`brutalLight`；`brutalDark` 强调色为 `#F25C2A`；形态卡 `MinHeight = 86` + 第二层配色芯片） |
| `:75-103`（第 2 节） | Token 表缺少 `DangerFill`、`DangerForeground`、`SuccessForeground`、`PopoverCorner`、`TileCorner`、`WindowOuterCorner`；半透明章节仍写仅 `glass` 支持 `ThemeSurfaceSolidity` | 新增 3 语义前景/实底令牌与 7 级同心圆角；**全 5 套形态支持 50%–100% `ThemeStyleSurfaceOpacity`**（`PanelControls.cs:717`） |
| `:114-125, :140`（第 2 节） | 禁用控件 **`0.42`**、禁用设置行 **`0.56`**；筛选胶囊描边 `0.54`、侧栏选中描边 `0.40`、卡片选中描边实色；`:140` 仍提侧栏分类色 `Rgb(...)` | 全局统一 **`DisabledOpacity = 0.40`**（`Palette.cs:15`）；Tier A `Accent@1.0` / Tier B `Accent@0.80` / 侧栏选中零描边；侧栏改单色图标 |
| `:214-229`（第 4 节） | 旧 1.0 圆角表：`PanelCorner 18/14/20/0`、`CardCorner 12/8/16/0`、`HangingCardCorner 10/6/14/0`、`ControlCorner 9/6/12/0`、`PillCorner 14/6/14/0`；缺 `WindowOuterCorner` 与 `SetCornerPreference` | SPEC §4.1–§4.2 & `Palette.cs`：`PanelCorner 20/14/24/0`、`PopoverCorner 16/12/20/0`、`Card/HangingCard 12/8/14/0`、`TileCorner 8/6/10/0`、`ControlCorner 8/6/10/0`、`PillCorner Capsule/6/Capsule/0`、`WindowOuterCorner 8/0`、`SetCornerPreference` |
| `:251-254, :266-304`（第 5/6 节） | 工具栏按钮与截图按钮 `30×30`（圆角 `9`，缩放 `0.92`/`0.975`）；托盘搜索框 `32` 高、图片格 `164`、称「比 mac 的 `320×440` 略宽」；`GroupCollectingChip` 高 `26`；`FolderGridWindow` 用 `CardCorner`；`IncomingCard` 写 `TextDim` | 顶栏/截图/搜索统一 **`28`** 高（`0.94`/`0.98` 缩放、`ControlCorner 8`）；双端托盘统一 **`360`** 宽、图片 `168`；`GroupCollectingChip` 高 **`28`**；`FolderGridWindow` 用 **`PopoverCorner`**；`IncomingCard` 弃用 `TextDim` |
| `:309-314`（第 7 节） | 按下 **`100 ms`**、面板 **`240 ms`**（缺退场加速与 `popover`/`dragReturn`） | `Motion.cs:13-20` & SPEC §5.2：按下 **`80 ms`**、面板 **`160 ms in / 125 ms out`**、`popover 160 / 100 ms`、`dragReturn 240 ms` |

同时核查 **`windows/HANDOFF.md`**，第 2 节近况与 `UI 待打磨` 清单（`:261-269`）已随 `03e7650` / `8dc7a34` 同步到位（含 `MessageBoxes.cs` 安装程序保留说明与 3 项 Phase 3.2 延后边界），但仍有 **3 处旧差异描述过期**（归入 P2）：
- `windows/HANDOFF.md:11`：仍写「设置里的『清空历史』也用同一确认框，**mac 用系统 NSAlert**」（macOS 现已迁移至窗口内 `PanelConfirmationDialog`）。
- `windows/HANDOFF.md:13`：仍写「托盘面板 360×440，**比 mac 菜单栏面板宽**」（macOS `MenuBarPresentation.swift:63` 现已统一 `360`）。
- `windows/HANDOFF.md:258`：仍写「全部 **6 套**主题」（应更新为 5 套形态 × 9 套配色）。

---

## 三、精确分级偏差清单（P0 / P1 / P2）

### 🔴 P0（阻塞发布 / 无障碍断裂 / 数据或生命周期破损）
- **无（0 项）**。

### 🟠 P1（违反明确验收红线，建议修复后给 Track B 正式 Sign-Off）
1. **`[TB-P1-01]` 同步刷新 `windows/DESIGN.md` 残留的 Design System 1.0 过期规格**
   - **位置**：`windows/DESIGN.md:42, 47, 49, 58, 62-71, 75-103, 114-125, 140, 196, 214-229, 251-254, 266-304, 309-314, 384, 402`
   - **修复动作**：按 `DESIGN-SYSTEM-SPEC.md` 与 `docs/design-tokens.json` 一次性更新第 1、2、3（主题卡网格行）、4、5、6、7、9、10 节的 5×9 主题体系、新增 3 语义令牌、全形态 `SurfaceOpacity`、`0.40` 禁用透明度、同心圆角表与 `WindowOuterCorner`/`SetCornerPreference`、`28` 紧凑工具栏高度与 `0.94/0.98` 缩放、`360` 双端托盘宽度、`80ms`/`160/125ms` 动效时长，并删去已废弃的「页面副标题」「侧栏 PastePlus/联系作者」。
2. **`[TB-P1-02]` 清零 macOS 全仓最后 1 处 `.textFieldStyle(.roundedBorder)`**
   - **位置**：`Sources/PastePlus/ScreenshotCanvasAgentSurface.swift:1682`
   - **修复动作**：将 `inputBar` 的多行 `TextField(..., axis: .vertical)` 改为 `.textFieldStyle(.plain)` + 主题 `fieldFill` 底色 + `PanelChromeShape(role: .control)` + 聚焦 `1.5pt Accent` 描边（对齐 `PanelTextField` / `SettingsFieldChrome`）。

### 🟡 P2（轻微一致性和视觉精修项，建议顺手闭环）
1. **`[TB-P2-01]` 双端各 1 处禁用透明度残留 `0.56`**：`Sources/PastePlus/SettingsPanelView+Panels.swift:110` 与 `windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs:377` 改为 `PanelDesign.disabledOpacity` / `Palette.DisabledOpacity`（`0.40`）。
2. **`[TB-P2-02]` macOS 快速操作分组头间距残留 `7pt`**：`Sources/PastePlus/SettingsPanelView+Shortcuts.swift:278` 由 `spacing: 7` 改为 `spacing: 8`。
3. **`[TB-P2-03]` Windows 4 处设置槽宽未对齐 `124 / 168` 分档**：`SettingsWindow.Recording.cs:100`、`SettingsWindow.Sync.cs:534`、`SettingsWindow.Agents.cs:292` 的短单位 `Choice` 显式传 `SettingsLayout.CompactSlot`（`124`）；`SettingsWindow.Storage.cs:91-92` 的 `retention`/`count` 显式传 `SettingsLayout.StandardSlot`（`168`）；`SettingsWindow.Ocr.cs:383` 的 `model` 宽度可按标准槽整理。
4. **`[TB-P2-04]` Windows 拼图版式星标热区 `20×20` 低于 `24×24` 底线**：`windows/src/PastePlus.App/Views/CollageWindow.cs:1187` 建议将可点击热区提升至 `24×24`（图标保持 `10pt`）；另 `SettingsWindow.HistoryTabs.cs:469-470` 与 `UtilitiesWindow.cs:974` 的 `26×26` 可顺手收敛至 `24×24` 或 `28×28`。
5. **`[TB-P2-05]` `accent@0.14` 胶囊文字色对齐 §3.1 铁律**：`SettingsGuidanceComponents.swift:14,38,133,267`、`SettingsPanelView.swift:823`、`SettingsPanelView+General.swift:202`、`SettingsPanelView+Agents.swift:525`、`HistoryTabsSettingsView.swift:296` 及 `SettingsWindow.cs:486`、`SettingsWindow.Guidance.cs:96`、`SettingsWindow.Sound.cs:122`、`SettingsWindow.HistoryTabs.cs:447` 的 `BETA`/`NEW`/`已自定义`/`默认` 胶囊文字建议在 `accent@0.14` 底上改为 `textPrimary`（消除浅色 `sakura`/`glassLight` 下的 `4.0–4.3:1` 边界回落）。
6. **`[TB-P2-06]` Windows 2 处语义前景色与实底按钮叠色微漂移**：`UtilitiesWindow.cs:530` 已完成待办对勾前景色改为 `_palette.SuccessForeground`；`SettingsWindow.cs:2041, 2046` `ActionButton(accent: true)` 悬停/按下改为 `Palette.SolidButtonFill(_palette.Accent, _palette.AccentForeground, pressed)`。
7. **`[TB-P2-07]` 同步清理 `windows/HANDOFF.md` 3 处旧差异描述**：更新 `windows/HANDOFF.md:11, 13, 258`（移除「mac 用系统 NSAlert」「比 mac 菜单栏面板宽」「全部 6 套主题」）。

---

## 四、Track B 验收结论

- **初验结论（`7e3efe2`）**：Conditional Hold（0 P0 / 2 P1 / 7 P2）。
- **最终结论（`880b06c`）**：**✅ SIGN-OFF（正式签发通过 — 0 P0 / 0 P1 / 0 P2）**。
- 业务交互与架构层面（设置精密网格、Windows 13 类伪按钮无障碍与方向键、非模态确认框、Agent 授权默认策略、拼图与待办窗口外壳与拖入保护、双端搜索与同步 HUD）及全部 2 项 P1 + 7 项 P2 闭环整改均已通过 `git show 880b06c` 逐行复验，叠加双端全量构建与单测通过，Track B 正式签发 **SIGN-OFF**。

---

## 五、复验签发记录（Post-Remediation Sign-Off @ 880b06c）

- **复验基线**：`feat/ui-design-overhaul` @ `880b06c3cdc96acc714c27330f122dbbcc82f19f`（Track B 关联 21 文件变更：`+209 / -151` 行）
- **复验方式**：逐文件检视 `git show 880b06c` 精确变更 + 全仓零回归静态扫描（严格只读，未改动业务源码，未执行 build/test/commit）

### 5.1 偏差项逐条闭环核实

| 编号 | 级别 | 核实文件与 `880b06c` 变更证据 | 复验状态 |
| :--- | :---: | :--- | :---: |
| **`TB-P1-01`** | P1 | `windows/DESIGN.md`（`+139 / -121`）：明确 `docs/design-tokens.json` 为机读真源；移除废弃「页面副标题」「侧栏 PastePlus / 联系作者」；行说明与脚注统一 `12/16 Regular TextMuted`；全量更新为 5 形态 × 9 配色（含 `sakura`/`glassDark`/`brutalLight` 与 `brutalDark #F25C2A`）、全 5 形态 `ThemeStyleSurfaceOpacity`、3 语义令牌（`DangerFill`/`DangerForeground`/`SuccessForeground`）、`DisabledOpacity = 0.40`、Tier A `Accent@1.0` / Tier B `Accent@0.80` / 侧栏零描边与单色图标、Design System 2.0 同心圆角与 `WindowOuterCorner` + `SetCornerPreference`、顶栏/托盘/截图 `28` 紧凑体系与 `0.94/0.98` 缩放、双端 `360` 托盘宽与 `168` 图格、`GroupCollectingChip 28`、`IncomingCard` 去 `TextDim`、`ApplyFocusVisual (-3, 2+1)` 与 `ToggleSwitchKnobFillOn*`、动效表（`80ms`/`160/125ms`/`160/100ms`/`240ms` 与 `Motion.AnimationsEnabled` 实时降级）。过期旧值 grep 清零。 | ✅ CLOSED |
| **`TB-P1-02`** | P1 | `Sources/PastePlus/ScreenshotCanvasAgentSurface.swift:1107-1109, 1131, 1675, 1679-1715`（Track C 交叉修复）：`ScreenshotAgentPromptDockView` 接入 `PanelThemeController.shared` 与 `reduceTransparency` / `reduceMotion`；移除全仓最后 1 处 `.textFieldStyle(.roundedBorder)`，替换为 `.textFieldStyle(.plain)` + `.panelPlaceholder(...)` + `PanelDesign.bodyFont` / `textPrimary` + `controlHeightStandard` + `NativeLiquidGlass.recessedWellFill(for: PanelDesign.fieldFill)` + `PanelChromeShape(role: .control)` + 聚焦态 `1.5pt PanelDesign.controlSelectedBorderColor` 描边，并顺手将两处运行态禁用透明度统一为 `PanelDesign.disabledOpacity`。 | ✅ CLOSED |
| **`TB-P2-01`** | P2 | `Sources/PastePlus/SettingsPanelView+Panels.swift:110` 改为 `PanelDesign.disabledOpacity`；`windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs:377` 改为 `Palette.DisabledOpacity`。 | ✅ CLOSED |
| **`TB-P2-02`** | P2 | `Sources/PastePlus/SettingsPanelView+Shortcuts.swift:278` `quickActionsSection` `VStack` `spacing: 7` → `spacing: 8`。 | ✅ CLOSED |
| **`TB-P2-03`** | P2 | `SettingsWindow.Recording.cs:4,101-103`（补 `using PastePlus.Core.Presentation;` + `width: SettingsLayout.CompactSlot`）、`SettingsWindow.Sync.cs:534-536`（`CompactSlot`）、`SettingsWindow.Agents.cs:292-294`（`CompactSlot`）、`SettingsWindow.Storage.cs:86-87`（`retention`/`count` 显式传 `StandardSlot`）、`SettingsWindow.Ocr.cs:385`（`model` 宽 `118` → `SettingsLayout.CompactSlot` `124`）。 | ✅ CLOSED |
| **`TB-P2-04`** | P2 | `CollageWindow.cs:1186-1187` 版式星标热区 `20×20` → `24×24`（图标保持 `10pt`）；`SettingsWindow.HistoryTabs.cs:473-474` 与 `UtilitiesWindow.cs:974` 统一收敛 `26×26` → `24×24`。 | ✅ CLOSED |
| **`TB-P2-05`** | P2 | macOS 5 文件（`SettingsGuidanceComponents.swift:14,40,139,287`、`SettingsPanelView.swift:859`、`SettingsPanelView+General.swift:202-203`、`SettingsPanelView+Agents.swift:554`、`HistoryTabsSettingsView.swift:154,318`）与 Windows 4 文件（`SettingsWindow.cs:410`、`SettingsWindow.Guidance.cs:91`、`SettingsWindow.Sound.cs:123`、`SettingsWindow.HistoryTabs.cs:229,453`）全部 `accent@0.12–0.14` / `selectedFill` 小胶囊前景统一为 `textPrimary`。 | ✅ CLOSED |
| **`TB-P2-06`** | P2 | `UtilitiesWindow.cs:531` 已完成待办对勾前景由 `_palette.AccentForeground` 改为 `_palette.SuccessForeground`；`SettingsWindow.cs:2041-2051` `ActionButton(accent: true)` 悬停/按下改为 `Palette.SolidButtonFill(_palette.Accent, _palette.AccentForeground, pressed: false/true)`。 | ✅ CLOSED |
| **`TB-P2-07`** | P2 | `windows/HANDOFF.md:12,14,260` 清除「mac 用系统 NSAlert」「比 mac 菜单栏面板宽」「全部 6 套主题」3 处旧差异描述，与现行双端架构一致。 | ✅ CLOSED |

### 5.2 全仓零回归与双端构建验证基线

- **Track B 独立正则复扫（`880b06c`）**：
  - `grep -rn "\.roundedBorder" Sources/`：**0 命中** ✅
  - `grep -rn "runModal()" Sources/`：**0 处 `NSAlert.runModal()`**（仅余合法 `NSOpenPanel`/`NSSavePanel` 文件选择框与注释）✅
  - `grep -rn "0\.56" Sources/ windows/src/`：**0 处禁用透明度残留**（其余命中均为数学/物理/色彩字面量）✅
- **Lead 汇总双端构建与测试验证（`880b06c`）**：
  - `swift run PastePlusCoreBehaviorTests`：PASS ✅
  - `swift build --product PastePlus` & `pasteplus-cli`：0 错误 PASS ✅
  - `bash windows/scripts/check-on-mac.sh`：**1203/1203 PASS**，解决方案 Debug & MediaChecks 0 错误 ✅
  - `dotnet build windows/src/PastePlus.App/PastePlus.App.csproj -c Release`：0 错误 PASS ✅

### 5.3 最终签发结论

> **Track B Final Verdict: ✅ SIGN-OFF（0 P0 / 0 P1 / 0 P2）**
> 设置中心精密网格、双端表单控件与焦点无障碍、非模态确认框与独立工具窗外壳、`windows/DESIGN.md` & `windows/HANDOFF.md` 规范同步已全部达到 Design System 2.0 验收标准，同意 Track B 放行进入最终交付阶段（Phase 3.2 延后项与 Windows 真机视觉抽检继续按 `windows/HANDOFF.md` 跟踪）。
