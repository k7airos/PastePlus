# PastePlus Phase 3 实施路线图与分工清单（Implementation Plan）

> **开发分支**：`feat/ui-design-overhaul`（`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`）  
> **依据规范**：[DESIGN-SYSTEM-SPEC.md](DESIGN-SYSTEM-SPEC.md) · [`docs/design-tokens.json`](../design-tokens.json)  
> **质量门禁**：每个波次完成后必须通过 `swift run PastePlusCoreBehaviorTests`、`swift build --product PastePlus`、`bash windows/scripts/check-on-mac.sh`，最后全量交回原 3 个设计模型（Neon / Carbon / Opus）逐项验收。

---

## 一、Wave 1：Design Token 2.0 底座、无障碍原语与 P0 安全止血（三线零冲突并行）

> 严格划分文件所有权，确保 3 个 Worker 并行无任何文件冲突。

### Wave 1A（`gemini-neon`）：macOS Token 2.0 & 共享组件原语
- **文件范围**：
  - `Sources/PastePlus/PanelDesign.swift`
  - `Sources/PastePlus/PanelComponents.swift`
  - `Sources/PastePlus/AppIcon.swift`
  - `Sources/PastePlus/HistoryDeleteConfirmationDialog.swift`（泛化为支持通用 `PanelConfirmationConfig` 的 `PanelConfirmationDialog`，宽 `320`、`dangerFill + #FFFFFF`、`accentForeground` 勾、`PanelChromeShape`、按钮高 `28`）
  - `Sources/PastePlusCore/PanelBackdropModels.swift`（收紧浅/暗 scrim 底线 `0.70/0.66`）
  - `Sources/PastePlusCore/MenuBarPresentation.swift`（默认宽度 `320 → 360`）
  - `Sources/PastePlusCoreBehaviorTests/main.swift`（同步宽度断言 + 新增读取 `docs/design-tokens.json` 的 9 配色 WCAG 对比度与整数阶梯自动化校验测试）
- **核心交付**：
  1. 同步 `docs/design-tokens.json` 全部 9 套配色、`dangerFill / dangerForeground / successForeground`、6 级纯整数字阶（废除 Brutal `Impact/Menlo`、Cyber `.italic()` 及 `.5` / `<10`）、7 级同心圆角、两级选中描边（`1.5/2.0`、`0.80` / `1.0`）、禁用态 `0.40`；
  2. 新增 `ToolbarGhostIconButtonStyle`（28×28 常态无框、激活实框、键盘双层焦点环、禁用不响应 Hover）；
  3. 提炼公开 `PanelTextField` / `PanelSecureField`（`30` 高、主题外框、聚焦 `1.5pt Accent`）与 `PanelMenuPicker`（自绘 `30` 高主题外框 + 槽宽参数 + 原生 `NSMenu`）；
  4. `IconOnlyButtonStyle` 尊重 `panelCompactToolbar`（`28`）、全按钮补键盘双层焦点环、`BrutalToggleStyle` 补 `.accessibilityValue` 与 Hover/Focus、`SettingsHelpButton`/搜索清空/横幅关闭补 `≥24×24` 热区、`AppIconStyle.solid` 取消 0.5pt 亚像素线宽、`SettingsRow` 单行 `44` / 双行 `56` / `detail` 改 `12 Regular`。

### Wave 1B（`gemini-carbon`）：Windows Token 2.0、DWM 与无障碍按钮原语
- **文件范围**：
  - `windows/src/PastePlus.Native/Windowing/WindowHelper.cs`（新增 `SetCornerPreference(hwnd, bool rounded)`）
  - `windows/src/PastePlus.App/Views/Palette.cs`（全量同步 `docs/design-tokens.json` 9 配色 + `DangerFill / DangerForeground / SuccessForeground` + 同心圆角 + `WindowOuterCorner (8/0)` + 卡片选中保 `BgElevated`）
  - `windows/src/PastePlus.App/Views/Motion.cs`（`AnimationsEnabled` 改为实时属性，补退场加速曲线与统一时长常量）
  - `windows/src/PastePlus.App/Views/WindowSlide.cs`（退场改用加速曲线 `(0.3, 0, 1, 1)`）
  - `windows/src/PastePlus.App/Views/PanelControls.cs`（落地真实 WinUI `Button` 的 `InteractiveSurfaceButton`、`ToolbarGhostIconButton`、更新 `IconButton/FilterPill/ActionPillButton/SegmentedControl` 全量支持 Tab 焦点与六态、`ApplySystemControlTheme` 统一 `FocusVisual* (-3, 2 Accent + 1 BgBase)` 与 `ToggleSwitchKnobFillOn = AccentForeground`、禁用态 `0.40`）
  - `windows/src/PastePlus.App/Views/DeleteConfirmationView.cs`（原地泛化支持通用 `PanelConfirmationConfig`，宽 `320`、`DangerFill + #FFF`、按钮 `minWidth 68 × 28`）
  - `windows/src/PastePlus.App/Views/HotKeyBox.cs`（升级为主题化 `HotKeyRecorder`：`168×30`、`Cascadia Mono`、录制高亮、悬停清空 `×`、非法键外部回调不截断）
  - `windows/tests/PastePlus.Tests/`（新增读取 `docs/design-tokens.json` 校验 `Palette` 9 配色 WCAG 对比度与跨端零漂移测试）

### Wave 1C（`opus-56`）：全双端 P0 数据安全、IME 守卫与核心交互修复
- **文件范围**（与 1A/1B 零重叠）：
  - macOS：`ScreenRecordController.swift`、`ScreenRecordInputOverlay.swift`、`HistoryPanelViewModel.swift`、`TodoPanelView.swift`（仅 IME `hasMarkedText` 守卫）、`ScreenshotCaptureController.swift`、`ScreenshotPinBoard.swift`、`FloatingPanelController.swift`（退场加速曲线）、`RecordDrag.swift`（`reduceMotion` 守卫）、`KeyboardHandlingView.swift`（`ShortcutRecorderView` 焦点环）
  - Windows：`RecordingWindow.cs`、`ScrollingCaptureWindow.cs`、`PinWindow.cs`（关闭钮改 `Tapped/PointerReleased`、实读 `Motion.AnimationsEnabled`、HUD `1600ms`、方向键微调/中键关闭）、`ScreenshotWindow.cs`（Esc 写入 `CaptureMemory`、`Motion.AnimationsEnabled`、10 层 Esc 栈）、`HistoryWindow.Drag.cs`、`TrayWindow.Drag.cs`（`ScalarTransition` 动画开关 + 拖拽反馈）
- **核心交付**：
  1. 录屏全路径零静默删档：录制 `≥ 1s` Esc/取消弹三选保护 `[继续录制(默认)] [停止并保存] [丢弃录像]`；导出禁取消；macOS 保存框取消保留文件退回「未保存」态；双端 HUD 不抢焦点 + 弹性宽（`Min 360, Max WorkArea-48`）+ 真实全局热键标注；
  2. 双端截图 10 层 Esc 栈：Layer 0 IME `hasMarkedText` 守卫（覆盖 History / Clothesline / Todo / Screenshot）、Layer 5 退选中、Layer 6 退回 `Select`、Layer 9 有标注双端原子写 `CaptureMemory` 秒退 + `2.5s` 轻提示（附 `[恢复编辑]` 按钮）；
  3. 钉图修复 WCAG 2.5.2（`PointerReleased`）、补方向键 `1px/10px` 微调、中键关闭与 macOS `⌘C/⌘W`；截图双端对齐单键工具切换。

---

## 二、Wave 2：全界面重构落地（三线零冲突并行）

Wave 1 全部编译单测绿灯后，立即并行展开 3 条业务界面线：

### Wave 2A（`gemini-neon`）：历史、晾衣架、菜单栏/托盘、收藏夹与同步界面
- **macOS**：`HistoryPanelView.swift`、`HistoryCardContent.swift`、`HistoryItemCardContent.swift`、`FileRecordSupport.swift`、`ClotheslineHistoryPanelView.swift`、`ClotheslineCardView.swift`、`MenuBarDropdownView.swift`、`MenuBarDropdownController.swift`、`FolderGridPopover.swift`、`GroupEditorPanel.swift`、`HistoryInspectorPanel.swift`、`DeviceBarView.swift`、`IncomingHistoryCards.swift`、`OutgoingDeliveries.swift`
- **Windows**：`HistoryWindow.cs`、`HistoryWindow.Clothesline.cs`、`HistoryWindow.Delete.cs`、`HistoryCard.cs`、`TrayWindow.cs`、`FolderGridWindow.cs`、`DeviceChip.cs`、`IncomingCard.cs`
- **验收要点**：顶栏统一 `28` + Ghost 方案 B 8 钮；卡片正文 `13/19` + 底部 `10` + macOS 文件名 + Win 选中保 `BgElevated`；晾衣架防溢出 + 挂件避让色带 + 多选对勾/空状态修复；菜单栏/托盘 `360` 宽 + 收藏页单列双行等高卡 + Win 图片/二维码 1:1 纯净方格 + 3 处 `L()`；`FolderGrid` 同心圆角与 `24×24` 热区；`IncomingCard` 弃 `textDim`、`DeviceBar` `successForeground/dangerForeground`、DWM `SetCornerPreference`。

### Wave 2B（`gemini-carbon`）：设置中心全量分区、工具窗口、弹窗与 `windows/DESIGN.md`
- **macOS**：`SettingsPanelView.swift`、`SettingsPanelView+*.swift`、`HistoryTabsSettingsView.swift`、`SettingsGuidanceComponents.swift`、`SettingsSearchCatalog.swift`、`TodoPanelView.swift`（外观/编辑器，保留 1C 的 IME 守卫）、`CollagePanelView.swift`（移除 `.premiumPanelBackground()`）、`SyncHUDController.swift`、`SyncDeviceMap.swift`、`NonModalAlert.swift`、`NonModalUpdateUserDriver.swift`
- **Windows**：`SettingsWindow*.cs`、`UtilitiesWindow.cs`、`CollageWindow.cs`、`CollageWindow.Pager.cs`、`SyncHudWindow.cs`、`TextResultDialog.cs`、`App.cs`（`UtilitiesWindow` 单例 + `CollageWindow.ApplyLanguage()`）、`windows/DESIGN.md`
- **验收要点**：设置 `812×600` / 侧栏 `212`（常态无框 + `BETA`/圆点并存） / 阅读列 `600` / 水平内边距全量 `16`（清零 14+ 处 `14pt`） / 行高 `44·56` / 右槽 `124·168·220` / 整改全部 5 段 `SegmentedPicker` / 替换全部 15+ `.roundedBorder` / 搜索 `↑↓` + Win `Grid` 高亮 / 清零 `NSAlert.runModal()` 与 Win32 `MessageBox` / Win 快速操作与预设 2 行压缩 / macOS 外观 `104pt` 背景预览条 + 第 4 列收藏统计 / `UtilitiesWindow` 单例+最小尺寸+`Pin`+三守卫自动隐藏 / `Collage` 外壳+最小尺寸+双语+Esc退选中 / `TextResultDialog` 主题与顶栏收纳 / 同步刷新 `windows/DESIGN.md`。

### Wave 2C（`opus-56`）：截图画布工具栏、浮层弹窗、Tooltip 与 Agent 画布
- **macOS**：`ScreenshotOverlayView.swift`、`ScreenshotFramingPopoverView.swift`、`ScreenshotCanvasAgentSurface.swift`、`ScreenshotToolbarTooltip.swift`、`ScreenshotAgentEffects.swift`
- **Windows**：`ScreenshotWindow.Toolbar.cs`、`ScreenshotWindow.Record.cs`、`ScreenshotWindow.Agent.cs`、`ScreenshotWindow.Advanced.cs`、`CaptureChrome.cs`
- **验收要点**：第一行 6 组 5 线 `28×28` + 唯一实底「复制」CTA + Windows 补齐 `260epx` 紧凑「外观与边框」弹窗；第二行纯工具属性条（`28` 高 / `11` 字 / `20·24` 热区 / 百分比槽 `≥34` / Select 无选中与录屏/OCR 态隐藏）；三明治黑白双护边选区框；`.screenSaver` 层全覆盖应用内 Tooltip（`500ms/100ms` + 键盘聚焦触发）；AI 快捷气泡 `250ms` 延迟、Agent 清空对话 `5s` 撤销条；`RecordSettingsPanelView` 双列开关 `Spacer()` 右对齐 + 废除 `"Sens."`/`"3-2-1"` 缩写 + 主题外框；状态胶囊 `1.6s/4.0s` 自动消失；`CaptureButton` 迁入可聚焦 `InteractiveSurfaceButton`（补齐 Hover/Focus）。

---

## 三、明确划入 Phase 3.2 后续独立 Feature PR 的延后项

1. **Windows `CollageWindow.Pager.cs` 三栏实时切分线画布重写**（Phase 3.1 先修复主题、焦点环与 5 段选择器）。
2. **Windows 截图完整渐变壁纸 / 窗口顶栏合成导出渲染管线**（Phase 3.1 先交付圆角/留白/阴影轻量套壳弹窗）。
3. **非 UI/UX 重构的跨端新业务逻辑**：Windows `keepHistoryOrderAfterPaste` 核心入库策略、macOS 二维码页文本直生/剪贴板识码业务逻辑、Windows `UtilitiesWindow` 无标题栏透明边缘滑出壳。

---

## 四、Wave 3（Phase 4）：全量构建测试 & 原参与设计模型交叉验收

1. **自动化构建与测试门禁**（Lead 执行并记录日志）：
   - `swift run PastePlusCoreBehaviorTests`（含 WCAG AA & Token 2.0 断言）
   - `swift build --product PastePlus`
   - `bash windows/scripts/check-on-mac.sh`（含 `PastePlus.Tests` WCAG & Token 断言）
   - 必要时使用 `Scripts/build-app.sh --debug-tools --adhoc` 构建 debug 包检查。
2. **交叉验收分工（避免自审自签）**：
   - `gemini-neon` 核查：全局 Token 2.0、双端对比度单测、Wave 2B（设置/工具）与 Wave 2C（截图浮层）是否 100% 符合 `DESIGN-SYSTEM-SPEC.md`；
   - `gemini-carbon` 核查：Wave 2A（历史/托盘/同步）、Wave 2C（截图弹窗/双语/键盘）与 `windows/DESIGN.md` 一致性；
   - `opus-56` 核查：Wave 1A/1B/2A/2B 的六态交互、焦点环、10 层 Esc 栈、IME 守卫、Reduce Motion 与双语防溢出是否零回归。
3. 所有偏差立即修复并复核，直至三方全部 Sign-Off，输出 `docs/ui-review/VERIFICATION-REPORT.md`；保持分支 `feat/ui-design-overhaul` 干净提交，等待用户审阅确认后再决定是否合并回 `main`。
