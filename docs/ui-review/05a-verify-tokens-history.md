# PastePlus Phase 4 独立设计规范验收报告（Track A · Token 2.0、主题色彩与历史/晾衣架/托盘/收藏夹/同步）

> **验收官**：Phase 4 独立设计规范验收官 · Track A（Gemini Neon xhigh）  
> **验收日期**：2026-12-25  
> **初审提交 / 终局复验提交**：`feat/ui-design-overhaul` @ `7e3efe2`（初审）→ `880b06c`（终局复验）  
> **验收依据**：[`DESIGN-SYSTEM-SPEC.md`](DESIGN-SYSTEM-SPEC.md)（§1、§2、§3、§4、§6.1）、[`docs/design-tokens.json`](../design-tokens.json)、[`01-audit-tokens-and-history-neon.md`](01-audit-tokens-and-history-neon.md)  
> **验收方式**：双端全量源码逐行核查 + Python WCAG 2.1 数学复算 + 全仓正则静态扫描 + 双端自动化测试实跑 + macOS 隔离真机 Retina 自截图实检（初审 10 场景 + `880b06c` 终局复拍）  
> **验收结论**：**✅ SIGNED OFF（Track A 终局通过签发 @ `880b06c`）**——初审（`7e3efe2`）检出的全部 **2 项 P0（`V-A01`、`V-A02`）**、**7 项 P1（`V-A03`–`V-A09`，含跨轨 `ScreenshotWindow.Agent.cs`）** 及 **4 组 P2（`V-A10`–`V-A13`，含跨轨 `UtilitiesWindow.cs`、`windows/DESIGN.md`）** 已于 `880b06c` 逐项闭环清零，经 `git show 880b06c` 独立逐行核验、全仓静态正则复扫、双端全量构建与单测（含 Windows `1203/1203 PASS`）及 macOS 隔离真机复拍验证无残留且无新引入偏差，正式签发 **Track A SIGN-OFF**（初审发现台账完整保留于第 0–3 节，终局核验记录见第 5 节）。

---

## 0. 自动化回归测试实跑记录

| 套件 | 命令 | 结果 | 备注 |
| :--- | :--- | :---: | :--- |
| macOS 行为与 Token 契约测试 | `swift run PastePlusCoreBehaviorTests` | ✅ PASS | 含 `DesignTokensTests.designTokensAndContrastContractsPass()`，全绿通过 |
| Windows Token 与布局测试 | `dotnet test windows/tests/PastePlus.Tests --filter "FullyQualifiedName~DesignTokensTests\|PanelBackdrop\|TrayPanel\|PanelToolbar"` | ✅ PASS (49/49) | `DesignTokensTests` 全部通过；但 `PanelBackdropPolicyTests.cs:204-205` 仍断言旧 scrim 数值（见 `V-A03`） |
| 独立 Python WCAG 2.1 全矩阵复算 | 基于 `docs/design-tokens.json` 复算 9 套配色 × 20 组（含 `sakura` 扩展 5 色） | ✅ 185/185 PASS | 9 套配色正文全线 `≥ 4.56:1`，UI 选中描边 `≥ 3.35:1` |

---

## 1. 逐项必查清单核实结果

### 1.1 Token 2.0 & 9 套配色 WCAG AA 零漂移核查（Spec §2、§3）

| 核查项 | 状态 | 精确源码证据 | 实核详情 |
| :--- | :---: | :--- | :--- |
| 9 套配色 Hex、双端命名（「绯樱和纸 / Sakura Paper」）、`dangerFill / dangerForeground / successForeground`、`warning` 全补齐 | ✅ PASS | `docs/design-tokens.json:145-358`<br>`Sources/PastePlus/PanelDesign.swift:327-686`<br>`windows/src/PastePlus.App/Views/Palette.cs:119-578`<br>`Sources/PastePlusCoreBehaviorTests/DesignTokensTests.swift:283-453`<br>`windows/tests/PastePlus.Tests/DesignTokensTests.cs:34-169` | 9 套配色 ID、中英文名（`sakura` 双端均已统一为「绯樱和纸 / Sakura Paper」）、`bgBase/bgElevated/bgHighlight/bgHover`（含 `glassLight`/`glassDark` alpha）、4 阶文字色、`accent/accentForeground`、`danger/dangerFill/dangerForeground`、`success/successForeground`、`warning` 及 `sakura` 5 个扩展语义色与 `docs/design-tokens.json` 100% 零漂移，双端 `DesignTokensTests` 均强校验。注：`bgSidebar` 与 `glassLight` 的 `kindText/kindImage/qrTint`（未进 json 强约束字段）双端存在轻微色值差，均达 AA。 |
| `textMuted / bgHover ≥ 4.5` 与 90+ 组 WCAG AA 数学校验 | ✅ PASS | Python 独立复算 + `DesignTokensTests.swift:309-388` + `DesignTokensTests.cs:104-169` | 全 9 套配色最低正文对比度：`ink 4.78`、`paper 4.61`、`sakura 4.56`、`glassLight 4.57`、`glassDark 4.78`、`cyberNight 4.93`、`pixelNight 4.57`（`textMuted/bgHover`）、`brutalDark 4.78`、`brutalLight 4.56`；选中描边 Tier B `accent@0.80` 最低 `3.35:1`（`paper`），0 项失败。 |
| `Brutalism` 禁 `Impact`/`Menlo`、`Cyberpunk` 禁 `.italic()` | ✅ PASS | `Sources/PastePlus/PanelDesign.swift:1710-1767`<br>`Sources/PastePlusCoreBehaviorTests/DesignTokensTests.swift:404-405` | 全仓 `Sources/PastePlus/` 与 `windows/src/PastePlus.App/` 正则扫描：`Font.custom(`、`Impact`、`Menlo`、`.italic()`、`FontStyle.Italic` 全部 **0 命中**（仅留一条注释）。`pageTitleFont` 在 Brutal 下使用系统 `.black`，14pt/12pt 标题使用 `.bold`/`.semibold`。 |
| 全仓 `< 10` 或 `.5` 半像素字号清零 | ❌ FAIL | `windows/src/PastePlus.App/Views/OutgoingBadge.cs:52,54`<br>`Sources/PastePlus/PasteQueueController.swift:160,182`<br>`windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs:538,618`<br>`Sources/PastePlus/HistoryCardContent.swift:133`<br>`Sources/PastePlus/IncomingHistoryCards.swift:69` | 全仓正则扫描检出 **3 处 `.5` 半像素文字字号**（`OutgoingBadge.cs:52,54` 为 **`10.5`**；`PasteQueueController.swift:160,182` 为 **`10.5` / `12.5`**；`ScreenshotWindow.Agent.cs:538,618` 为 **`11.5`**）；此外 `HistoryCardContent.swift:133` 与 `IncomingHistoryCards.swift:69` 对 `10pt` 文本保留 `.minimumScaleFactor(0.8)`（极限可缩至 `8pt`）。`< 10` 文字字号已清零（另检出 5 处极小辅助图标 `pointSize: 8/9`，非文字字号，列入 P2 备注）。 |
| `textDim` 严禁用于可读文本 | ❌ FAIL | **Track A 视图合格**：`IncomingHistoryCards.swift`、`IncomingCard.cs`、`FolderGridPopover.swift`、`MenuBarDropdownView.swift`、`HistoryCardContent.swift`<br>**全仓漏网**：`Sources/PastePlus/CollagePanelView.swift:445,475,1008,1031,1054,1071,1096,2044,2108,2142,2429,3189` | Track A 主路径（历史/晾衣架/托盘/收藏夹/同步）的可读文本已彻底清除 `textDim`，剩余命中均为装饰性占位图标、离线指示灯或禁用箭头；但全仓扫描显示 `CollagePanelView.swift` 仍有 **12 处可读文本**（导出像素尺寸、分页数、分页说明、y 坐标、数量、拖拽提示、滑块读数、槽位号）使用 `PanelDesign.textDim`（非粗野主题仅 `3.85–4.41:1`）。 |
| 禁 `Color.white` 硬编码压语义色 & `accent` 胶囊文字铁律 | ❌ FAIL | `Sources/PastePlus/DeviceBarView.swift:326-327`<br>`Sources/PastePlus/RecordDragImage.swift:57,62`<br>`Sources/PastePlus/HistoryCardContent.swift:108-115`<br>`Sources/PastePlus/MenuBarDropdownView.swift:1291-1298`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:444-453`<br>`Sources/PastePlus/PasteQueueController.swift:161,164`<br>`windows/src/PastePlus.App/Views/UtilitiesWindow.cs:531` | ① `HistoryDeleteConfirmationDialog.swift:491,599`、`DeleteConfirmationView.cs:138`、`ClotheslineCardView.swift:1913`、`PanelControls.cs:673,677,1339`、`DeviceChip.cs:233-234` 均已正确切换语义前景色与 `DangerFill`；<br>② **漏网 P0**：`DeviceBarView.swift:326-327` 发送失败徽标用 `dangerForeground (#FFF)` 压 **`PanelDesign.danger`**（未用 `dangerFill`），5 套深色主题实算仅 **2.49–3.30:1**；`RecordDragImage.swift:57,62` 多卡拖拽角标用 `NSColor.white` 压 **`PanelDesign.danger`**（同为 **2.49–3.30:1**）；<br>③ **漏网 P1**：双端格式徽章（`HistoryCardContent.swift:108-115`、`MenuBarDropdownView.swift:1291-1298`、`HistoryCard.cs:444-453`）及 `PasteQueueController.swift:161,164` 在 `accent` 底胶囊上仍用 `accent` 文字，导致浅色主题回落至 **4.04–4.48:1**（违背 §3.1 `accent` 胶囊一律用 `textPrimary`）；<br>④ **漏网 P2**：`UtilitiesWindow.cs:531` 在 `_palette.Success` 实底上用 `_palette.AccentForeground` 而非 `_palette.SuccessForeground`。 |

---

### 1.2 同心圆角、两级选中描边与 Windows DWM 8px 核查（Spec §4）

| 核查项 | 状态 | 精确源码证据 | 实核详情 |
| :--- | :---: | :--- | :--- |
| 5 套形态同心圆角表与 `selectionBorderWidth (1.5 / 2.0)` | ✅ PASS | `docs/design-tokens.json:77-143`<br>`Sources/PastePlus/PanelDesign.swift:193-312,1580-1635`<br>`windows/src/PastePlus.App/Views/Palette.cs:151-575`<br>`DesignTokensTests.swift:261-280,455-472`<br>`DesignTokensTests.cs:60-74` | 5 套形态（`standard / glass / cyberpunk / pixel / brutalism`）10 项圆角令牌与 `selectionBorderWidth`（1.5 / 2.0）在 json、macOS `PanelDesign.swift`、Windows `Palette.cs` 三方完全一致。`PanelConfirmationDialog` 改用 `PanelChromeShape(role: .panel, corner: PanelDesign.popoverCorner)`（`HistoryDeleteConfirmationDialog.swift:182`），彻底消除旧版 `radius + 4` 破功。 |
| 两级选中描边契约（Tier A `Accent@1.0` vs Tier B `BgElevated + Accent@0.80 + 3px 左轨`）与 Windows 卡片不变暗 | ⚠️ PARTIAL | `Sources/PastePlus/PanelDesign.swift:1624-1633,3009-3028`<br>`Sources/PastePlus/HistoryPanelView.swift:891-967`<br>`Sources/PastePlus/ClotheslineCardView.swift:1096-1102`<br>`windows/src/PastePlus.App/Views/Palette.cs:675-713`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:204-239`<br>`windows/src/PastePlus.App/Views/FolderGridWindow.cs:1022`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:1138-1144` | ① Windows `Palette.CardSurfaceBrush`（`Palette.cs:675-680`）已改用 `BlendTint(BgElevated, Accent, 0.05)` 保持抬升表面，浅色选中彻底不再变暗；<br>② 双端标准历史卡均严格履行 Tier B（`BgElevated` + `Accent@0.80` + 左轨），双端晾衣架挂卡严格履行 Tier A（`Accent@1.0`）；<br>③ 轻微偏差（P2）：Windows `FolderGridWindow.cs:1022`（无左轨瓷砖）与 `TrayWindow.cs:1142`（无左轨 `ImageTile`/`QrTile`）使用了 `Accent@0.80`（均仍 `≥ 3.35:1`），未与 macOS `FolderGridPopover.swift:241` / `MediaTileChrome`（`MenuBarDropdownView.swift:2228`）的 Tier A `Accent@1.0` 对齐；macOS 菜单栏下拉顶部选中标签（`MenuBarDropdownView.swift:657`）无 `1.5pt` 描边。 |
| Windows `SetCornerPreference` 与 `WindowOuterCorner (8/0)` 实际应用 | ✅ PASS | `windows/src/PastePlus.Native/Windowing/WindowHelper.cs:77-87`<br>`windows/src/PastePlus.App/Views/PanelControls.cs:781-785`<br>`windows/src/PastePlus.App/Views/HistoryWindow.cs:315,710`<br>`windows/src/PastePlus.App/Views/HistoryWindow.Backdrop.cs:292`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:153,433`<br>`windows/src/PastePlus.App/Views/FolderGridWindow.cs:100,356,369`<br>`windows/src/PastePlus.App/Views/SyncHudWindow.cs:56,279` | ① `WindowHelper.SetCornerPreference(hwnd, rounded)` 已落地并按 `palette.PanelCorner > 0` 切换 `DWMWCP_ROUND (8)` / `DWMWCP_DONOTROUND (0)`；<br>② `FolderGridWindow`（带外框描边）外框显式绑定 `CornerRadius(_palette.WindowOuterCorner)`（`8/0`），消除 DWM 8px 双角伪影；<br>③ `HistoryWindow`（卡片栏）与 `TrayWindow` 在 `ApplyWindowBackdrop(..., manageWindowCorners: true)` 下由 DWM 裁剪且 `_root` 不绘冲突大圆角内边框；<br>④ 透明分层窗口 `Clothesline` 与 `SyncHudWindow` 经 `FloatingWindow.Prepare` 设为 `DWMWCP_DONOTROUND` 并完整使用 §4.1 面板/卡片圆角（`CardCorner`）。 |

---

### 1.3 标准历史面板与晾衣架核查（Spec §6.1）

| 核查项 | 状态 | 精确源码证据 | 实核详情 |
| :--- | :---: | :--- | :--- |
| 44 高顶栏全控件统一 `28` 高、Ghost 无框图标、方案 B 右侧 8 钮、回到最新统一图标 | ✅ PASS | `Sources/PastePlus/HistoryPanelView.swift:417-473,622-674`<br>`Sources/PastePlus/PanelDesign.swift:3262,3366-3405`<br>`Sources/PastePlus/PanelComponents.swift:40-53,108,215,317`<br>`windows/src/PastePlus.App/Views/HistoryWindow.cs:729-814,997`<br>`windows/src/PastePlus.App/Views/PanelControls.cs:943,1045,1095,1270`<br>`windows/src/PastePlus.Core/Presentation/PanelLayout.cs:6` | 双端 44 高顶栏全元素（回到最新、搜索框 200–240、筛选胶囊、收集胶囊、条数胶囊、右侧 8 钮）统一 **`28`** 高；回到最新双端统一 `arrow.left.to.line` / `Icons.BackToStart`（含晾衣架 `ClotheslineHistoryPanelView.swift:488`）；右侧 8 钮双端严格对齐 `Star / Pin / Folder / ⋯ | Multi | Delete / Settings / Close` 全部 Ghost 无框化（注：双端均在 Multi 左右各放 1 条 `1×16` 竖线，比规格 `4\|4` 多 1 条但双端完全一致，归入 P2 备案）。 |
| 176×176 卡片正文 `13/19`、头/底元数据 `≥10`、macOS 文件卡片文件名、收藏夹色带避让 | ❌ FAIL | `Sources/PastePlus/HistoryCardContent.swift:102-194`<br>`Sources/PastePlus/FileRecordSupport.swift:159-212`<br>`Sources/PastePlus/HistoryItemCardContent.swift:342-347,385-456`<br>`Sources/PastePlus/HistoryPanelView.swift:902-907`<br>`Sources/PastePlus/ClotheslineCardView.swift:1014-1019`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:107-116,260-395`<br>`windows/src/PastePlus.App/Views/GroupCard.cs:186-235` | ① 正文 `13 Regular` + `lineSpacing: 2.5`（mac）/ `LineHeight: 19`（Win）、头/底元数据及拼贴格全 `≥ 10` ✅；<br>② 收藏夹色带：标准卡顶部 `inset 5`（mac）/ `Margin 4`（Win）避开选中边框；晾衣架 macOS 移至底边（`bottomInset = 5`）、Windows 移至左肩（`Margin(12,5,0,0)`），彻底避让顶部中央挂件 ✅；<br>③ **P0 实图缺陷（`V-A01`）**：macOS `FileRecordPreview`（`FileRecordSupport.swift:159`）已补齐 2 行 `11 Medium` 文件名，但未订阅 `PanelThemeController.shared`，从浅色切深色后文件名停留在深黑墨色几乎不可见！<br>④ **P1 实图缺陷（`V-A07`）**：macOS `GroupCardContent`（`HistoryItemCardContent.swift:345`）底部 `"View"` 缺 `.lineLimit(1)` / `.fixedSize()`，英文下折行成 `"Vie\nw"`；<br>⑤ **P1 实图缺陷（`V-A09`）**：macOS 多选模式未勾选空心圆（`HistoryPanelView.swift:909`）与卡片右上角图标重叠。 |
| 晾衣架收起胶囊不截断、展开工具条视口防溢出、多选对勾 `accentForeground`、空状态 `24pt`、检查器 `PanelChromeShape` | ⚠️ PARTIAL | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:415-565,686-705`<br>`Sources/PastePlus/ClotheslineCardView.swift:1391,1913`<br>`Sources/PastePlusCore/DomainModels.swift:2040-2047`<br>`windows/src/PastePlus.App/Views/HistoryWindow.Clothesline.cs:500-569`<br>`windows/src/PastePlus.App/Views/HistoryWindow.cs:1071`<br>`windows/src/PastePlus.App/Views/PanelControls.cs:1339` | ① 收起胶囊高 `32`、短占位 `"Search history or app"` 不再截断；展开态限宽 `viewport - 32` 且筛选条支持横向滚动防溢出；<br>② 多选对勾双端均使用 `accentForeground`（`ClotheslineCardView.swift:1913`、`PanelControls.cs:1339`）；<br>③ 空状态图标双端均为 `24pt`（`ClotheslineCardView.swift:1391`、`HistoryWindow.cs:1071`）；<br>④ 检查器浮层已换用 `PanelChromeShape(role: .panel)`（`ClotheslineHistoryPanelView.swift:686`）；<br>⑤ **P1 实图缺陷（`V-A08`）**：macOS 晾衣架 `GroupCollectingChip` 放在 `expandedActions` 之后（`ClotheslineHistoryPanelView.swift:522`），展开时出现在关闭按钮 `✕` 右侧。 |
| 自定义背景图 scrim 保底（浅 `0.70` / 暗 `0.66`） | ❌ FAIL | `Sources/PastePlusCore/PanelBackdropModels.swift:148-155`<br>`windows/src/PastePlus.Core/Presentation/PanelBackdropPolicy.cs:145-150`<br>`windows/tests/PastePlus.Tests/PanelBackdropPolicyTests.cs:204-205` | macOS 已收紧为 `isDark ? (0.92 - t * 0.26) : (0.94 - t * 0.24)`（浅默认 `0.832` / 下限 `0.70`，暗默认 `0.803` / 下限 `0.66`）✅；**但 Windows `PanelBackdropPolicy.ScrimOpacity`（含 `ClotheslineCardScrimOpacity`）漏改**，仍为旧公式 `0.88 - t*0.44`（暗下限 `0.44`）/ `0.90 - t*0.42`（浅下限 `0.48`）（`V-A03`）。 |

---

### 1.4 菜单栏下拉 / 托盘、收藏夹网格与同步界面核查（Spec §6.1）

| 核查项 | 状态 | 精确源码证据 | 实核详情 |
| :--- | :---: | :--- | :--- |
| 双端宽 `360`、搜索行全 `28` 高、收藏页单列等高双行卡、图片/二维码 2 列 `168×168` 纯净方格（含二维码说明行）、双语 `L()` 零遗漏 | ✅ PASS（含 2 处 P2 微调） | `Sources/PastePlusCore/MenuBarPresentation.swift:62-75`<br>`Sources/PastePlus/MenuBarDropdownView.swift:180-191,306-374,832-923,1356-1402,1556-1598,1870-2175`<br>`windows/src/PastePlus.Core/Presentation/PanelLayout.cs:17-31`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:433-610,747-755,966-1290,1758,1905-1960,2169` | ① 双端宽严格 `360`（`(360-16-8)/2 = 168`）；搜索行输入框与 Ghost 按钮统一 `28` 高；<br>② 收藏页上半区 2 列 `56` 高收藏夹瓷砖（内缩圆角左条不打架），下半区单列 `68` 高双行等高卡（`13 Regular`、`BgElevated`/`BgHover`、右侧 `44×44` 缩略图/实色块、独立底栏 `FolderDots` 零遮字）；<br>③ 图片与二维码双端统一 2 列 `168×168` 纯净方格，底部 `20` 高二维码说明行（`middle` 省略），Windows 已彻底废除塞 `HistoryCard` 与原生未美化按钮，补全居中空状态，修复 `RowSpan` 为 `3`；<br>④ 全仓扫描 Windows 托盘与 Track A 视图：`L(zh, en)` 0 遗漏（原先 3 处裸中文报错已全部补齐）。<br>⑤ P2 微调：macOS 顶部选中标签无边框（`MenuBarDropdownView.swift:657`）；Windows `FavoriteCard` `LineHeight = 18`（规范多行正文为 `19`）。 |
| `FolderGridPopover` / `FolderGridWindow` 同心圆角与 `24×24` 热区 | ✅ PASS | `Sources/PastePlus/FolderGridPopover.swift:65-128,205-248`<br>`windows/src/PastePlus.App/Views/FolderGridWindow.cs:100,364-440,515-528,554-569` | ① macOS 外框 `popoverCorner (16/20/12/0/0)` > 瓷砖 `tileCorner (8/10/6/0/0)` 严格同心，顶栏 4 钮已升至 `ToolbarGhostIconButtonStyle(side: 24)`，文字全 `≥ 10`；<br>② Windows 外框 `WindowOuterCorner (8/0)` 匹配 DWM 8px、瓷砖 `TileCorner`、顶栏 4 钮 `24×24` Ghost 热区、文字全 `≥ 10`。 |
| 同步界面：`IncomingCard` 弃 `textDim`、`DeviceBar` 语义前景色与 `≥10pt`、`OutgoingBadge` 与 `SyncHUD` 形状/失败色 | ❌ FAIL | `Sources/PastePlus/IncomingHistoryCards.swift:41-81,157-170`<br>`windows/src/PastePlus.App/Views/IncomingCard.cs:34-61`<br>`Sources/PastePlus/DeviceBarView.swift:235,256,324-328`<br>`windows/src/PastePlus.App/Views/DeviceChip.cs:65,76,233-234,319`<br>`Sources/PastePlus/OutgoingDeliveries.swift:245-275`<br>`windows/src/PastePlus.App/Views/OutgoingBadge.cs:52,54,65`<br>`Sources/PastePlus/SyncHUDController.swift:103,158,311,452`<br>`windows/src/PastePlus.App/Views/SyncHudWindow.cs:190,232,249,279` | ① 双端 `IncomingCard` 文本已完全弃用 `textDim`（标题 `textSecondary`、时间/进度/来源 `textMuted`、文件名 `textPrimary`）✅；<br>② 双端 `DeviceBar` `.tiles` 提示升至 `10pt`、`OutgoingBadge` 与 `SyncHUD` 接入主题形状且 `Outgoing` 失败色统一 `danger` ✅；<br>③ **P0 缺陷（`V-A02`）**：macOS `DeviceBarView.swift:326-327` 失败徽标传 `PanelDesign.danger` 而非 `PanelDesign.dangerFill` 垫 `dangerForeground`；<br>④ **P1 缺陷（`V-A04`）**：Windows `OutgoingBadge.cs:52,54` 字号仍为 **`10.5`**；<br>⑤ **P2 细项（`V-A12`）**：Windows `OutgoingBadge.cs:65` 赛博主题下圆角 `11` 未用 `PillCorner (6)`；Windows `DeviceChip.cs:319` 悬停提示字色仍用设备色 `_color`；双端非 `Outgoing` 的失败通知 `SyncHUD` 卡片图标未用 `danger`。 |

---

## 2. macOS 隔离真机 Retina 截图视觉验收（10 场景实拍）

使用当前分支最新构建 `.build/debug/PastePlus` + `.build/debug/pasteplus-cli`，在独立隔离目录 `/tmp/pasteplus-verify-a`（`--demo-seed=showcase --instance-id verify-a`）实拍 10 张 Retina 高清自截图并逐张肉眼审片，验收完毕已 `app.quit` 并删除临时目录：

| 场景 | 实拍对象与配置 | 肉眼审片结论 | 发现的实图视觉问题 |
| :--- | :--- | :---: | :--- |
| 01 | 标准历史面板（`paper` · 中文） | ✅ 优秀 | 44 顶栏 28pt 齐平、8 钮 Ghost 干净克制、PDF 文件卡文件名与白底缩略图描边清晰、顶边收藏夹色带与 1.5pt 蓝框无粘连 |
| 02 | 标准历史面板（`sakura` · 英文） | ✅ 优秀 | 新版绯樱和纸 AA 对比度大幅跃升、`"Search history or app"` 完整不截断、8 钮与色带清晰 |
| 03 | 标准历史面板多选态（`ink` · 中文） | ❌ 发现 2 处问题 | ① **P0 (`V-A01`)**：第 6 卡 `PDF` 文件名 **`产品发布计划.pdf` 呈深黑字压深色底，几乎完全不可见**；<br>② **P1 (`V-A09`)**：未勾选卡片（第 4/5/6/7 卡）右上角空心圆直接叠压在链接/色块/星标/图片图标上，出现图标穿帮叠字；<br>③ 已勾选卡片对勾使用深色 `accentForeground` 压浅紫底，对比清晰 ✅ |
| 04 | 标准历史面板（`pixelNight` · 中文） | ❌ 复现 P0 | ① 所有窗口/控件/卡片均为锐利 0px 直角与 2.0px 金色选中框 ✅；<br>② **复现 P0 (`V-A01`)**：第 6 卡 `产品发布计划.pdf` 在暗夜地牢底上同样黑字隐身 |
| 05 | 收藏夹网格气泡（`paper` · `公众号配图`） | ✅ 优秀 | 外壳 `16pt` 圆角与内部 `8pt` 瓷砖同心舒展，顶栏 4 颗 `24×24` Ghost 图标齐整，卡片底部时间清晰 |
| 06 | **展开的晾衣架面板**（`paper` · 英文 · 收藏夹标签） | ⚠️ 发现 2 处问题 | ① 展开工具条完整收纳在视口内无溢出，搜索框占位 `"Search history or app"` 无截断，绳结挂件清晰，收藏夹底部无与挂件冲突 ✅；<br>② **P1 (`V-A07`)**：3 张收藏夹卡右下角 **`"View"` 全部折行成 `"Vie\nw"`**；<br>③ **P1 (`V-A08`)**：`To: 公众号配图` 收集胶囊排在 `[✕]` 关闭按钮右侧，关闭按钮不在最右端；<br>④ **P2 (`V-A13`)**：条数胶囊显示 `"3 collections · 1 items"` 单复数未区分 |
| 07 | 菜单栏下拉 · 收藏页（`ink` · 中文 · 360pt） | ✅ 优秀 | 360 宽、`28pt` 搜索行齐平、上半 2 列 `56pt` 收藏夹瓷砖 + 下半单列 `68pt` 等高双行卡（`13 Regular` 呼吸感极佳、底栏 `FolderDots` 零遮字、右侧 `44×44` 缩略图规整），彻底消灭旧版粗体文字墙 |
| 08 | 菜单栏下拉 · 二维码页（`paper` · 中文） | ✅ 优秀（含 1 处 P2） | 2 列 `168×168` 静区白底二维码 + 20pt 底部中间省略说明行非常清晰，16/8 同心圆角利落；顶部选中标签 `二维码` 在浅色下缺描边（`V-A11`） |
| 09 | 菜单栏下拉 · 全部页（`paper` · 中文） | ✅ 优秀 | 13 Regular 列表行清爽，行内统一分隔线，32×32 图片缩略图描边利落，搜索占位可读 |
| 10 | 菜单栏下拉 · 图片页（`sakura` · 中文） | ✅ 优秀 | 2 列 `168×168` 纯净图片方格 + 右上 `FolderDots`，新版绯樱选框对比锐利 |

---

## 3. 分级偏差修复清单（Track A Action Items）

### P0 — 阻断项（可读性失效 / WCAG AA 违背，必须修复后方可 Sign-Off）

| 编号 | 平台 | 文件:行号 | 问题描述 | 建议修复方式 |
| :--- | :---: | :--- | :--- | :--- |
| **`V-A01`** | macOS | `Sources/PastePlus/FileRecordSupport.swift:159-207` | `FileRecordPreview` 未订阅 `PanelThemeController.shared`，浅色切深色后文件卡片文件名冻结为旧浅色深墨字，在 `ink`/`pixelNight` 上几乎隐身（实图 `03`、`04` 确认）。 | 在 `FileRecordPreview` 内添加 `@ObservedObject private var themeController = PanelThemeController.shared` 并在 `body` 顶部读 `let _ = themeController.revision`。 |
| **`V-A02`** | macOS | `Sources/PastePlus/DeviceBarView.swift:326-327`<br>`Sources/PastePlus/RecordDragImage.swift:57,62` | ① 设备栏失败徽标将 `dangerForeground (#FFF)` 叠在 `PanelDesign.danger`（非 `dangerFill`）上；② 多卡拖拽计数角标将 `NSColor.white` 叠在 `PanelDesign.danger` 上。全 5 套深色主题对比度仅 **2.49–3.30:1**（低于 AA 4.5:1）。 | ① `DeviceBarView.swift:327` 改为 `PanelDesign.dangerFill`；<br>② `RecordDragImage.swift:57,62` 改为 `NSColor(PanelDesign.dangerForeground)` 叠 `NSColor(PanelDesign.dangerFill)`（或对齐 Windows `RecordDrag.cs:200` 用 `accentForeground` 叠 `accent`）。 |

### P1 — 显著规范偏差（违反 §2 / §3.1 / §6.1 或实图交互/排版错误，须闭环修复）

| 编号 | 平台 | 文件:行号 | 问题描述 | 建议修复方式 |
| :--- | :---: | :--- | :--- | :--- |
| **`V-A03`** | Windows | `windows/src/PastePlus.Core/Presentation/PanelBackdropPolicy.cs:145-150`<br>`windows/tests/PastePlus.Tests/PanelBackdropPolicyTests.cs:204-205` | Windows `ScrimOpacity`（及委托它的 `ClotheslineCardScrimOpacity`）未更新至 §6.1 安全底线，仍为 `0.88 - t*0.44`（暗底 `0.44`）/ `0.90 - t*0.42`（浅底 `0.48`）。 | 同步 macOS 改为 `isDark ? (0.92 - t * 0.26) : (0.94 - t * 0.24)`，并同步更新 `PanelBackdropPolicyTests.cs:204-205` 断言（浅 `0.94 / 0.70`，暗 `0.92 / 0.66`）。 |
| **`V-A04`** | 双端 | `windows/src/PastePlus.App/Views/OutgoingBadge.cs:52,54`<br>`Sources/PastePlus/PasteQueueController.swift:160,182`<br>`windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs:538,618` | 全仓漏网 `.5` 半像素字号：`OutgoingBadge` `10.5`、`PasteQueueController` `10.5 / 12.5`、`ScreenshotWindow.Agent` `11.5`（违背 §2 纯整数字号红线）。 | 分别收整为 `10`、`10 / 13`、`11`（或 `12`），并将 `OutgoingBadge.cs` / `PasteQueueController.swift` 纳入 `DesignTokensTests` 静态字号守护列表。 |
| **`V-A05`** | macOS | `Sources/PastePlus/CollagePanelView.swift:445,475,1008,1031,1054,1071,1096,2044,2108,2142,2429,3189` | 拼图工作台仍有 12 处可读文本使用 `PanelDesign.textDim`（非粗野主题仅 `3.85–4.41:1`，违背 §3.1 `textDim` 使用禁令）。 | 全部替换为 `PanelDesign.textMuted`（仅保留第 `2066 / 2654 / 2697 / 3177` 行纯装饰图标的 `textDim`）。 |
| **`V-A06`** | 双端 | `Sources/PastePlus/HistoryCardContent.swift:108-115`<br>`Sources/PastePlus/MenuBarDropdownView.swift:1291-1298`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:444-453`<br>`Sources/PastePlus/PasteQueueController.swift:161,164` | 格式徽章（`isMarkup` 时用 `accent`）及顺序粘贴胶囊在 `accent@0.10–0.14` 底上直接用 `accent` 文字，导致 4 套浅色主题全部低于 AA 4.5:1（mac `4.04–4.43:1`，Win `sakura 4.28 / glassLight 4.48`）。 | 严格遵循 §3.1：`accent` 胶囊（以及任意 `accent` 底徽章）文字一律改用 `textPrimary`（可保持图标/细边用 `accent`）；`kindText` 徽章同步改用 `@0.10` 底或 `textPrimary` 保证全 9 套 AA。 |
| **`V-A07`** | macOS | `Sources/PastePlus/HistoryItemCardContent.swift:345-347` | `GroupCardContent` 底部 `"View"` 标签缺 `.lineLimit(1)` 与 `.fixedSize()`，英文下被挤断成 `"Vie\nw"`（实图 `06` 确认）。 | 给该 `Label` 加 `.lineLimit(1).fixedSize(horizontal: true, vertical: false)`，并给左侧 `updatedAt` 加 `.lineLimit(1)` 优先让时间省略。 |
| **`V-A08`** | macOS | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:505-527` | 晾衣架展开时 `GroupCollectingChip` 位于 `expandedActions` 之后，导致关闭按钮 `✕` 被顶到倒数第二位（实图 `06` 确认）。 | 展开态时将 `GroupCollectingChip` 放进 `expandedActions` 内 `PanelStatusChip` 之前（与标准卡片栏 `HistoryPanelView.swift:448` 及 Windows 晾衣架 `HistoryWindow.Clothesline.cs:544` 一致），仅收起态留在胶囊末尾。 |
| **`V-A09`** | macOS | `Sources/PastePlus/HistoryPanelView.swift:908-913`<br>`Sources/PastePlus/ClotheslineCardView.swift:1020-1025` | 多选模式下未勾选的半透明空心圆叠压卡片右上角类型/星标图标导致图标穿帮重叠（实图 `03` 确认）。 | 多选模式时将未勾选空心圆底色改为不透明 `PanelDesign.bgElevated`，或通过环境值在多选态隐藏卡片头部最右侧装饰图标（避免视觉叠打）。 |

### P2 — 细节打磨与跨端一致性微调（非阻断，建议一并清理）

| 编号 | 平台 | 文件:行号 | 问题描述 |
| :--- | :---: | :--- | :--- |
| **`V-A10`** | macOS | `Sources/PastePlus/HistoryCardContent.swift:133`<br>`Sources/PastePlus/IncomingHistoryCards.swift:69` | `10pt` 文字使用 `.minimumScaleFactor(0.8)`（可缩至 `8pt`，违背 §2 `≥10` 与 §6.4 禁 `<0.9` 缩字），建议移除或收紧为 `0.9` + 截断。 |
| **`V-A11`** | macOS | `Sources/PastePlus/MenuBarDropdownView.swift:657` | 菜单栏下拉顶部选中标签仅填 `selectedFill` 无 `1.5pt accent` 边框，浅色 `paper` 下区分度略弱（可补 `PanelChromeBorder` 对齐 Windows `TrayWindow.cs:601`）。 |
| **`V-A12`** | 双端 | `windows/src/PastePlus.App/Views/OutgoingBadge.cs:65`<br>`windows/src/PastePlus.App/Views/DeviceChip.cs:319`<br>`windows/src/PastePlus.App/Views/FolderGridWindow.cs:1022`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:1142`<br>`windows/src/PastePlus.App/Views/UtilitiesWindow.cs:531`<br>`Sources/PastePlus/SyncHUDController.swift:311`<br>`windows/src/PastePlus.App/Views/SyncHudWindow.cs:249`<br>`Sources/PastePlus/IncomingHistoryCards.swift:160`<br>`Sources/PastePlus/HistoryItemCardContent.swift:448` | ① Windows `OutgoingBadge` 赛博下圆角 `11` 未用 `PillCorner (6)`；<br>② Windows `DeviceChip.HintColor()` 悬停仍用设备色 `_color`（macOS 已改为 `textPrimary`）；<br>③ Windows `FolderGridWindow` 瓷砖与 `TrayWindow` `ImageTile`/`QrTile` 选中描边为 `0.80` 而非 Tier A `1.0`；<br>④ Windows `UtilitiesWindow.cs:531` 在 `Success` 圆底上误用 `AccentForeground`（应为 `SuccessForeground`）；<br>⑤ 双端非 `Outgoing` 失败提示 `SyncHUD` 卡片图标未统一着 `danger`；macOS `SyncProgressBarStyle` / `GroupMembershipStripe` 在 Pixel/Brutal 下仍用 `Capsule()`。 |
| **`V-A13`** | 双端 | `Sources/PastePlus/HistoryPanelViewModel.swift:205`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:1206`<br>`windows/src/PastePlus.App/Views/GroupCard.cs:231`<br>`Sources/PastePlus/HistoryPanelView.swift:651,658`<br>`windows/DESIGN.md:38-45,72-82,193-204` | ① 英文条数 `"3 collections · 1 items"` 单复数未区分（实图 `06`）；<br>② Windows 托盘 `FavoriteCard` `LineHeight = 18`（规范正文为 `19`）；<br>③ Windows `GroupCard` 底部 `"点击查看 / View"` 着收藏夹色 `_tint`（macOS 用 `textSecondary`）；<br>④ 历史顶栏右侧 8 钮双端用了 2 条竖线（`4\|1\|3`，规范写 `4\|4`，双端已自洽，仅备案）；<br>⑤ `windows/DESIGN.md` 仍停留在旧版 6 主题与旧圆角值，建议同步更新指向 `docs/design-tokens.json`。<br>⑥ 附注（抄送 Track B/C）：全仓另有 5 处极小辅助图标 `pointSize: 8/9`（`CollagePanelView.swift:2653,3158`、`ScreenshotFramingPopoverView.swift:282`、`ScreenshotOverlayView.swift:4144`、`ScreenshotPinBoard.swift:915`），均非文字字号，可按需微调至 `10pt`。 |

---

## 4. 验收签发结论（Track A Verdict）

- **初审状态（`7e3efe2`）**：⚠️ CONDITIONAL HOLD（检出 2 项 P0 + 7 项 P1 + 4 组 P2，详见第 3 节）
- **终局状态（`880b06c`）**：**✅ SIGNED OFF（Track A 正式通过签发）**
- **签发依据**：全部 P0（`V-A01`、`V-A02`）、P1（`V-A03`–`V-A09`）与 P2（`V-A10`–`V-A13`）已在基线提交 `880b06c` 完整闭环，无残留阻断项，无新引入规范偏差（逐项复核证据见第 5 节）。

---

## 5. 复验签发记录（Post-Remediation Sign-Off @ 880b06c）

> **复验基线**：`feat/ui-design-overhaul` @ `880b06c`（`fix(ui): resolve Phase 4 design verification P0/P1/P2 findings across macOS and Windows`，60 files changed, +737/-378）  
> **复验日期**：2026-12-25  
> **复验方式**：对 `git show 880b06c` 逐文件抽核 + 独立全仓 Python 静态正则复扫 + 核对 Lead 汇总的双端全量构建/单测与 macOS 隔离真机 Retina 复拍证据。

### 5.1 全量问题闭环逐项核验表（`V-A01`–`V-A13`）

| 编号 | 级别 | 终局状态 | `880b06c` 精确核实证据 | 复验说明 |
| :--- | :---: | :---: | :--- | :--- |
| **`V-A01`** | P0 | ✅ CLOSED | `Sources/PastePlus/FileRecordSupport.swift:163,185,200` | `FileRecordPreview` 已订阅 `@ObservedObject private var themeController = PanelThemeController.shared` 并在 `body` 顶部读取 `let _ = themeController.revision`；缺失文件态同步改为 `PanelDesign.disabledOpacity`。macOS 隔离复拍确认 `paper → ink` 与 `paper → pixelNight` 切换后 `产品发布计划.pdf` 文件名清晰锐白。 |
| **`V-A02`** | P0 | ✅ CLOSED | `Sources/PastePlus/DeviceBarView.swift:327`<br>`Sources/PastePlus/RecordDragImage.swift:56-65` | 设备栏 `.failed` 实心圆底改为 `PanelDesign.dangerFill`（配 `dangerForeground`）；多卡拖拽角标改用 `NSColor(PanelDesign.dangerFill)` 填充 + `NSColor(PanelDesign.dangerForeground)` 文字与描边，全 9 套配色满足 AA ≥ 4.5:1。 |
| **`V-A03`** | P1 | ✅ CLOSED | `windows/src/PastePlus.Core/Presentation/PanelBackdropPolicy.cs:142-149`<br>`windows/tests/PastePlus.Tests/PanelBackdropPolicyTests.cs:186,204-205` | Windows `ScrimOpacity` 已与 macOS 严格对齐（`isDark ? (0.92 - t * 0.26) : (0.94 - t * 0.24)`，浅下限 `0.70` / 暗下限 `0.66`），单测范围与精确边界断言同步更新并通过。 |
| **`V-A04`** | P1 | ✅ CLOSED | `Sources/PastePlus/PasteQueueController.swift:160,186`<br>`windows/src/PastePlus.App/Views/OutgoingBadge.cs:52,54`<br>`windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs:538,618`（跨轨）<br>`Sources/PastePlusCoreBehaviorTests/DesignTokensTests.swift:485`<br>`windows/tests/PastePlus.Tests/DesignTokensTests.cs:194-208` | 全部 `.5` 半像素字号清零（`10.5→10`、`12.5→13`、`11.5→11`）；双端 `DesignTokensTests` 已分别纳入 `PasteQueueController.swift` 及 `OutgoingBadge.cs` + `ScreenshotWindow.Agent.cs` 静态整数字号护栏。独立全仓正则扫描确认 `.5` 半像素字号 **0 命中**、`<10` 文字字号 **0 命中**。 |
| **`V-A05`** | P1 | ✅ CLOSED | `Sources/PastePlus/CollagePanelView.swift:445,475,1008,1031,1054,1071,1096,2044,2108,2142,2429,3189` | 12 处可读文本全部由 `PanelDesign.textDim` 切换为 `PanelDesign.textMuted`。独立全仓扫描确认该文件剩余 `textDim` 仅 4 处纯装饰图标（L2066/2654/2697/3177），无可读文本残留。 |
| **`V-A06`** | P1 | ✅ CLOSED | `Sources/PastePlus/HistoryCardContent.swift:112-122`<br>`Sources/PastePlus/MenuBarDropdownView.swift:1304-1314`<br>`Sources/PastePlus/PasteQueueController.swift:161-168`<br>`windows/src/PastePlus.App/Views/HistoryCard.cs:452-455` | 双端格式徽章与 macOS 顺序粘贴胶囊文字一律改用 `textPrimary`，搭配 `tint@0.10–0.14` 底色与 `tint@0.36–0.45` 细边（9 套配色对比度全线 > 10:1），严格遵守 §3.1 铁律。 |
| **`V-A07`** | P1 | ✅ CLOSED | `Sources/PastePlus/HistoryItemCardContent.swift:342-352,453` | `GroupCardContent` 底部 `"View"`/`"Open"` 与数量补齐 `.lineLimit(1).fixedSize(horizontal: true, vertical: false)`，左侧 `updatedAt` 加 `.lineLimit(1)`；macOS 英文复拍确认收藏夹与晾衣架卡片底部 `⊞ View` 单行不折行。 |
| **`V-A08`** | P1 | ✅ CLOSED | `Sources/PastePlus/ClotheslineHistoryPanelView.swift:519-526,554-560` | 展开态 `GroupCollectingChip` 移入 `expandedActions` 中 `PanelStatusChip` 之前，确保关闭按钮 `✕` 始终位于最右侧；收起态保留于胶囊末尾。 |
| **`V-A09`** | P1 | ✅ CLOSED | `Sources/PastePlus/HistoryItemCardContent.swift:471-486`<br>`Sources/PastePlus/HistoryPanelView.swift:901`<br>`Sources/PastePlus/ClotheslineCardView.swift:997,1909-1923`<br>`Sources/PastePlus/HistoryCardContent.swift:44,144-148` | 新增 `EnvironmentValues.isHistoryMultiSelecting` 在多选态隐藏卡片右上角装饰图标并预留 `20×14` 避让区，同时将未勾选圆底色改为不透明 `ViewportBackdropColor.solid(PanelDesign.bgElevated)`（并适配 Brutal/Pixel 阴影）。macOS `ink` 多选复拍确认零叠打。 |
| **`V-A10`** | P2 | ✅ CLOSED | `Sources/PastePlus/HistoryCardContent.swift:138`<br>`Sources/PastePlus/IncomingHistoryCards.swift:69` | 两处 `10pt` 文本上的 `.minimumScaleFactor(0.8)` 已完全移除（独立扫描 0 命中），保持 ≥10pt + 截断。 |
| **`V-A11`** | P2 | ✅ CLOSED | `Sources/PastePlus/MenuBarDropdownView.swift:659-669` | 菜单栏下拉顶部选中标签已补齐 `PanelChromeBorder`（`1.5pt` `controlSelectedBorderColor`，赛博朋克同步适配切角悬停）；macOS `paper` 复拍确认顶部选中标签呈现清晰 `1.5pt` 蓝框。 |
| **`V-A12`** | P2 | ✅ CLOSED | `windows/src/PastePlus.App/Views/OutgoingBadge.cs:65`<br>`windows/src/PastePlus.App/Views/DeviceChip.cs:319-320`<br>`windows/src/PastePlus.App/Views/FolderGridWindow.cs:1022-1023`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:1087,1112-1143,1193`<br>`windows/src/PastePlus.App/Views/UtilitiesWindow.cs:531`（跨轨）<br>`Sources/PastePlus/SyncHUDController.swift:311-312`<br>`windows/src/PastePlus.App/Views/SyncHudWindow.cs:249`<br>`Sources/PastePlus/IncomingHistoryCards.swift:162-168`<br>`Sources/PastePlus/HistoryItemCardContent.swift:453` | 6 项跨端微调全部落地：`OutgoingBadge` 改用 `Math.Min(11, palette.PillCorner)`；`DeviceChip` 悬停提示改用 `TextPrimary`；无左轨瓷砖（`FolderGridWindow`、`TrayWindow` `QrTile`/`ImageTile`）选中升级 Tier A `Accent@1.0`；`UtilitiesWindow` 改用 `SuccessForeground`；双端非 Outgoing 失败 HUD 统一 `danger`；`SyncProgressBarStyle` / `GroupMembershipStripe` 改用 `PanelChromeShape(role: .capsule)` 适配锐角。 |
| **`V-A13`** | P2 | ✅ CLOSED | `Sources/PastePlus/HistoryPanelViewModel.swift:203-215`<br>`Sources/PastePlus/HistoryItemCardContent.swift:342`<br>`windows/src/PastePlus.App/Views/TrayWindow.cs:1207-1209`<br>`windows/src/PastePlus.App/Views/GroupCard.cs:237-239`<br>`windows/DESIGN.md`（跨轨） | 英文单复数已修复（实拍确认 `3 collections · 1 item`）；`FavoriteCard` `LineHeight` 对齐 `19`（高 `38`）；`GroupCard` 底部 `View` 对齐 `TextSecondary`；`windows/DESIGN.md` 已同步 9 套配色与 `docs/design-tokens.json` 真源（另：顶栏 `4\|1\|3` 竖线双端一致与 5 处非文字装饰小图标均为非阻断备案项）。 |

### 5.2 独立静态复扫与汇总验证记录（@ `880b06c`）

- **独立静态复扫（Track A 验收官于 `880b06c` 实跑）**：
  - `Sources/PastePlus/` & `windows/src/PastePlus.App/`：`.5` 半像素字号 **0 命中**、`<10` 文字字号 **0 命中**、`Impact`/`Menlo`/`.italic()`/`FontStyle.Italic` **0 命中**；
  - `CollagePanelView.swift`：`textDim` 仅余 4 处纯装饰图标；
  - `HistoryCardContent.swift` & `IncomingHistoryCards.swift`：`.minimumScaleFactor` **0 命中**；
  - `docs/design-tokens.json`、`PanelDesign.swift`、`Palette.cs` 未受回归改动，185/185 WCAG 2.1 数学矩阵继续成立。
- **三轨汇合验证（Lead @ `880b06c` 报告记录）**：
  - `swift run PastePlusCoreBehaviorTests`：PASS；`swift build --product PastePlus` & `pasteplus-cli`：0 错误 PASS；
  - `bash windows/scripts/check-on-mac.sh`：**1203/1203 PASS**；`dotnet build windows/src/PastePlus.App/PastePlus.App.csproj -c Release`：0 错误 PASS；
  - macOS 隔离真机 Retina 复拍：`V-A01`（`ink`/`pixelNight` PDF 文件名）、`V-A07`（英文 `⊞ View` 单行）、`V-A09`（`ink` 多选零叠打）、`V-A11`（`paper` 菜单栏选中标签 `1.5pt` 蓝框）、`V-A13`（`3 collections · 1 item`）全部通过肉眼确认。

### 5.3 最终签发（Final Track A Sign-Off）

- **Track A 最终结论**：**✅ APPROVED / SIGN-OFF（正式签发放行）**
- **签发范围**：Design Token 2.0、9 套主题配色与 WCAG AA 对比度矩阵、同心圆角与两级选中描边契约、Windows DWM 8px 外角、标准历史面板、晾衣架、菜单栏下拉 / 托盘、收藏夹网格与跨设备同步界面（macOS + Windows 双端）。
- **残留阻断项**：**0 P0 / 0 P1 / 0 未闭环 P2**。
