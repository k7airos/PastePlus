# PastePlus Design System 2.0 最终验收总报告（Phase 4 Verification Report）

> **验收日期**：2026-12-25  
> **开发分支与 Worktree**：`feat/ui-design-overhaul` @ `880b06c`（基于 `main` @ `68ca3b6`，位于 `/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`）  
> **验收规范基线**：[`DESIGN-SYSTEM-SPEC.md`](DESIGN-SYSTEM-SPEC.md)、[`docs/design-tokens.json`](../design-tokens.json)、[`IMPLEMENTATION-PLAN.md`](IMPLEMENTATION-PLAN.md)  
> **验收团队（Cindy Orca 协同 · 全量切换至 `Gemini Neon xhigh`）**：
> - Track A（`neon-verify-a` / `verifier-tokens-history`）：Token 2.0、9 套配色 WCAG AA、同心圆角与 DWM、历史 / 晾衣架 / 托盘 / 收藏夹 / 同步
> - Track B（`neon-verify-b` / `verifier-settings-utilities`）：设置中心精密网格、双端表单控件与无障碍、非模态确认框、独立工具与 `windows/DESIGN.md` 一致性
> - Track C（`neon-polish` / `macos-polish-verifier`，交叉验收原截图/交互模块）：截图 / 录屏 / 钉图 / 长截图、10 层 Esc 栈、IME 组词守卫、动效与 Reduce Motion
>
> **总体结论**：**✅ ALL 3 TRACKS SIGNED OFF（0 P0 / 0 P1 阻断项，已具备合并评审条件；未合并 `main`、未推送远程）**

---

## 1. 三轨独立验收与闭环签发总览

Phase 4 采用「独立只读初审 → 三轨零冲突并行闭环修复 → 全量双端构建/单测与 macOS 隔离真机 Retina 复拍 → 三轨逐项交叉复验签发」流程：

| 轨道 | 验收官（Orca Worker） | 详细报告 | 初审结论（@ `7e3efe2`） | 闭环提交（@ `880b06c`） | 终局签发结论 |
| :--- | :--- | :--- | :---: | :--- | :---: |
| **Track A** | `neon-verify-a`（`Gemini Neon xhigh`） | [05a-verify-tokens-history.md](05a-verify-tokens-history.md) | ⚠️ CONDITIONAL HOLD<br>（2 P0 / 7 P1 / 4 组 P2） | 25 文件定点修复 + 跨轨验证（`V-A01`–`V-A13` 全清） | **✅ APPROVED / SIGN-OFF** |
| **Track B** | `neon-verify-b`（`Gemini Neon xhigh`） | [05b-verify-settings-utilities.md](05b-verify-settings-utilities.md) | ⚠️ CONDITIONAL HOLD<br>（0 P0 / 2 P1 / 7 P2） | 20 文件定点修复 + Track C 交叉修复 `TB-P1-02`（2 P1 + 7 P2 全清） | **✅ SIGN-OFF** |
| **Track C** | `neon-polish`（`Gemini Neon xhigh`） | [05c-verify-capture-interactions.md](05c-verify-capture-interactions.md) | ⚠️ CONDITIONAL HOLD<br>（0 P0 / 5 P1 / 5 组 P2） | 15 文件定点修复 + Track A/B 交叉清零禁用态 `0.40`（5 P1 + 5 组 P2 收口；1 项非规范阻断增强登记延后） | **✅ APPROVED / SIGN-OFF** |

---

## 2. 闭环修复总账（`7e3efe2` → `880b06c`）

### 2.1 P0 阻断缺陷闭环（2 / 2 已闭环，初审原 4 项数据/IME P0 全程零回归）

1. **`V-A01`（macOS 深色主题文件卡片文件名隐身）**：`Sources/PastePlus/FileRecordSupport.swift` 中 `FileRecordPreview` 订阅 `PanelThemeController.shared` 并读取 `revision`，实机复拍确认 `paper → ink` 与 `paper → pixelNight` 切换后文件名清晰锐白；缺失文件态同步改为 `PanelDesign.disabledOpacity`。
2. **`V-A02`（macOS 同步失败徽标与多卡拖拽角标红底对比度不足）**：`DeviceBarView.swift` 与 `RecordDragImage.swift` 从 `PanelDesign.danger` 改为 `PanelDesign.dangerFill` 垫 `PanelDesign.dangerForeground`，全 9 套配色满足 WCAG AA（≥ 4.5:1）。
3. **Phase 1 原 4 项数据安全 / IME P0 零回归确认**：双端录屏退出自动保存与 `ScreenRecordRecovery` 异常恢复、Windows Esc 标注暂存与「恢复编辑」、双端 10 层 Esc 栈与中文 IME 组词守卫全部经源码与单测（`CaptureInteractionTests`）复核通过。

### 2.2 P1 规范偏差闭环（14 / 14 已闭环）

| 编号 | 模块与平台 | 核心修复摘要（基线 `880b06c`） |
| :--- | :--- | :--- |
| **`V-A03`** | Windows 背景图 Scrim | `PanelBackdropPolicy.cs` 对齐 macOS 公式（浅 `0.94→0.70`、暗 `0.92→0.66`），同步更新 `PanelBackdropPolicyTests.cs` |
| **`V-A04`** | 双端 `.5` 半像素字号 | 清零 `OutgoingBadge.cs`（`10.5→10`）、`PasteQueueController.swift`（`10.5/12.5→10/13`）、`ScreenshotWindow.Agent.cs`（`11.5→11`），双端 `DesignTokensTests` 均纳入静态整数字号护栏 |
| **`V-A05`** | macOS 拼图可读 `textDim` | `CollagePanelView.swift` 12 处可读文本全量切换为 `PanelDesign.textMuted`（仅保留 4 处纯装饰图标） |
| **`V-A06`** | 双端 `accent` 徽章对比度 | `HistoryCardContent.swift`、`MenuBarDropdownView.swift`、`PasteQueueController.swift`、`HistoryCard.cs` 格式/序号胶囊文字统一改为 `textPrimary` |
| **`V-A07`** | macOS 英文 `"View"` 折行 | `HistoryItemCardContent.swift` 补 `.lineLimit(1).fixedSize(horizontal: true, vertical: false)`，实机复拍确认单行不折行 |
| **`V-A08`** | macOS 晾衣架收集胶囊位置 | `ClotheslineHistoryPanelView.swift` 展开态将 `GroupCollectingChip` 移入 `expandedActions` 条数胶囊前，确保关闭 `✕` 恒居最右 |
| **`V-A09`** | macOS 多选勾选圆图标叠打 | 新增 `EnvironmentValues.isHistoryMultiSelecting`，多选态隐藏卡片右上角装饰图标并给未勾选圆填充不透明 `bgElevated`，实机复拍零叠打 |
| **`TB-P1-01`** | Windows 设计文档同步 | 全量刷新 `windows/DESIGN.md`（+139/-121），对齐 5 形态 × 9 配色、`docs/design-tokens.json`、新增语义色、全形态 `SurfaceOpacity`、`0.40` 禁用态、同心圆角与 DWM `8px`、`28` 紧凑工具栏、360 托盘与动效表 |
| **`TB-P1-02`** | macOS 最后 1 处 `.roundedBorder` | `ScreenshotCanvasAgentSurface.swift` 输入框迁至 `.plain` + `recessedWellFill` + 主题焦点边框 + `disabledOpacity`，全仓 `.roundedBorder` 归零 |
| **`P1-A`** | macOS 长截图/录屏 HUD | `ScreenshotCaptureController.swift` 取消长截图 HUD `makeKey()` 抢焦与不可靠局部热键标注；升级录屏/长截图 HUD 按钮六态与 `24×24` 关闭钮 |
| **`P1-B`** | macOS 录屏按键 HUD 权限提醒 | `ScreenRecordInputOverlay` / `ScreenRecordController` / `ScreenshotOverlayView` 补齐录屏设置弹窗内琥珀色双语提醒条 +「去授权」跳转及录屏启动降级提示 |
| **`P1-C`** | Windows 截图 Esc Layer 1 Tooltip | `CaptureChrome.cs` 公开 `CaptureTooltips.IsOpen`，`ScreenshotWindow.cs` 接入 `HasTransient` / `DismissTransient` 优先关闭 Tooltip |
| **`P1-D`** | macOS 截图实底主钮叠色 | `ScreenshotOverlayView.swift` `isPrimary` Hover/Pressed 统一走 `PanelDesign.solidButtonOverlay(on: PanelDesign.accentForeground, isPressed:)` |
| **`P1-E`** | macOS 截图动效 Reduce Motion | `ScreenshotToolbarInteractionChrome`、`ScreenshotAgentWorkingGlowView`、`ScreenshotAgentQuickBubbleView`、`ScreenshotAgentWorkingBadgeView` 全面补齐 `reduceMotion`（≤80ms / 瞬切）与气泡加速退场 `(0.3, 0, 1, 1, 0.10)` |

### 2.3 P2 精修闭环与透明登记延后项

- **已全部闭环**：
  - 双端 `0.56` / `0.45` / `0.5` 残余禁用透明度全部收敛至 `0.40`；
  - 双端 `BETA`/`NEW`/`已自定义`/`默认`/`仅本次` 弱强调胶囊文字统一改用 `textPrimary`；
  - Windows `SettingsWindow` 槽宽对齐 `124/168`、`CollageWindow`/`PinWindow`/`UtilitiesWindow`/`SettingsWindow.HistoryTabs` 微热区对齐 `24×24`、`UtilitiesWindow` 对勾改用 `SuccessForeground`、`SettingsWindow` 实底按钮改用 `Palette.SolidButtonFill`、`AgentMenu` 迁至 `InteractiveSurfaceButton`、`ScrollingCaptureWindow` 按钮 `28` + `PreventActivation`、`OutgoingBadge` Cyber 圆角与 `FolderGridWindow`/`TrayWindow` Tier A 描边、`DeviceChip`/`GroupCard`/`SyncHudWindow` 细节与 `windows/HANDOFF.md` 同步；
  - macOS `10pt` `.minimumScaleFactor(0.8)` 移除、菜单栏选中标签 `1.5pt` 描边、英文单复数（`1 collection` / `1 item`）、Tooltip 10 工具单键标注、双端取消 `✕` 钮统一路由 `exitByEscape()` / `ExitByEscape()`、装饰头标 `.accessibilityHidden(true)`、`ScreenshotPinBoard` `24×24` 关闭热区、`SettingsPanelView+Shortcuts.swift` `spacing: 8`。
- **明确延后项（不阻断 Sign-Off）**：
  1. **Phase 3.2 既定独立 Feature PR**（见 `IMPLEMENTATION-PLAN.md`）：Windows `CollageWindow.Pager.cs` 三栏交互切分线重写、Windows 截图套壳渐变/标题栏导出管线、跨平台新增业务功能（Windows Core `keepHistoryOrderAfterPaste`、macOS 二维码文字生成/解码、Windows 独立无边框滑出 `UtilitiesWindow`）。
  2. **Track C 非阻断增强登记**（见 `05c §8.2`）：截图画布选区/已选标注的方向键 `1px/10px` 像素微调（双端钉图微调已完整落地；画布微调需改动 `PastePlusCore` 模型并与 `.focusable()` 滑块协调焦点，划入后续功能迭代）及紧凑滑块 `Shift+方向键` / UIA `RangeValue`。
  3. **macOS 原生 `NSSwitch`/`NSSlider` `.tint(accent)` 说明**：经 `otool -l` 与 AppKit 运行时证实，SwiftPM `.macOS(.v14)` 链接 `sdk 14.0` 导致经典 CoreUI 内部压暗控件着色；按架构克制原则保持系统原生控件不做自绘替代。

---

## 3. 自动化构建、单测、静态扫描与实机截图证据（@ `880b06c`）

| 验证维度 | 执行命令 / 方法 | 结果 | 关键证据 |
| :--- | :--- | :---: | :--- |
| **WCAG 2.1 全矩阵复算** | Python 独立复算 `docs/design-tokens.json`（9 套配色 × 20 组含 `sakura` 扩展色） | ✅ 185/185 PASS | 全 9 套正文最低 `4.56:1`，UI 选中描边最低 `3.35:1` |
| **macOS 核心行为与 Token 测试** | `swift run PastePlusCoreBehaviorTests` | ✅ PASS | 含 `DesignTokensTests`（9 套配色零漂移、占位对比度、整数字号护栏、700 宽/版本胶囊护栏）与 `CaptureInteractionTests` |
| **macOS 主程序与 CLI 构建** | `swift build --product PastePlus && swift build --product pasteplus-cli` | ✅ 0 错误 PASS | Debug 构建全绿 |
| **Windows 单元测试与跨平台校验** | `bash windows/scripts/check-on-mac.sh` | ✅ 1203/1203 PASS | 0 失败 0 跳过；`PastePlus.Windows.sln` Debug 与 `PastePlus.MediaChecks` 0 错误（仅已知 NuGet `NU1903` 漏洞告警） |
| **Windows Release AOT 构建** | `dotnet build windows/src/PastePlus.App/PastePlus.App.csproj -c Release` | ✅ 0 错误 PASS | Release Native AOT 兼容构建通过 |
| **全仓静态合规正则扫描** | `grep` 扫描 `Sources/PastePlus` & `windows/src/PastePlus.App/Views` | ✅ 0 违规 | `.roundedBorder` 0 命中、`NSAlert.runModal()` 0 命中、禁用透明度 `0.56` 0 命中、`.5` 半像素字号 0 命中、`Impact`/`Menlo`/`.italic()` 0 命中 |
| **macOS 隔离真机 Retina 实拍** | `.build/debug/PastePlus --data-dir /tmp/pasteplus-verify-final --demo-seed showcase --allow-self-snap`（已退出并清理临时目录） | ✅ 全部通过 | 覆盖历史（`paper`/`sakura`/`ink` 多选/`pixelNight`）、收藏夹网格、晾衣架（收起/展开 EN）、菜单栏下拉（全部/收藏/图片/二维码）及设置中心 12 场景；终局复拍确认 `V-A01`/`V-A07`/`V-A09`/`V-A11`/`V-A13` 全部肉眼通过 |

---

## 4. Windows 真机视觉验收待办清单（未在 Windows 实机运行）

本机为 macOS，Windows 端已完成全量单元测试（1203/1203）、Debug & Release 编译及静态合规校验，但**尚未在 Windows 11 真机上运行视觉验收**。切换至 Windows 实机后，请按 [`windows/HANDOFF.md`](../../windows/HANDOFF.md) 抽检以下核心路径：

1. **DWM 外角与 5 形态 × 9 配色**：核查标准/液态玻璃/赛博下 `WindowHelper.SetCornerPreference(ROUND)` 与 `WindowOuterCorner (8)` 无双角伪影，像素/粗野下锐利 `0px` 直角；切换 9 套配色确认卡片选中不变暗与 `ThemeStyleSurfaceOpacity` 滑块生效。
2. **托盘（360 宽）与历史面板**：核查托盘收藏页单列等高卡、图片/二维码 2 列 `168×168` 纯净方格与二维码说明行；核查标准历史 44 顶栏 8 钮 Ghost 布局与中文 IME 组词时搜索框/待办输入框按 `Esc`/`Enter` 不误关窗。
3. **设置中心与无障碍焦点环**：核查 `812×600`（最小 `700×460`）、侧栏 `212`、主题卡/配色芯片/拼图版式与色板的 `Tab` 双层焦点环（`1px BgBase + 2px Accent`）及方向键切换；核查 `HotKeyBox` 录制/清空/框外报错提示。
4. **待办窗口（`UtilitiesWindow`）与确认框**：核查单例切换、最小 `560×420`、从外部应用按住左键拖入文件/文字时不提前失焦隐藏、钉住状态高亮；核查清空历史/移除同步设备等非模态确认框 Tab/Space/Esc。
5. **截图 / 录屏 / 钉图 / 长截图**：核查截图 6 组工具栏、悬停 Tooltip 按 `Esc` 优先关闭、带标注 `Esc` 暂存与「恢复编辑」、录屏中退出保护、`PinWindow` `24×24` 松手关闭、`ScrollingCaptureWindow` 不抢焦。
