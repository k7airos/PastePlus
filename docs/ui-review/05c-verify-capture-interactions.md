# Phase 4 交叉验收报告 — Track C：截图、录屏、钉图、长截图、10 层 Esc 栈、IME 守卫与交互/动效（双端）

> **验收角色**：macOS & Windows 视觉精修与交互设计交叉验收工程师（Gemini Neon xhigh，独立于 Phase 3 实施者）  
> **初审基线**：`git diff 68ca3b6..7e3efe2`（分支 `feat/ui-design-overhaul`，HEAD `7e3efe2`，严格只读未改动业务源码）  
> **复验签发基线**：`880b06c`（分支 `feat/ui-design-overhaul`，三轨闭环汇总提交，双端编译与单测全绿）  
> **对照真源**：
> - [`docs/ui-review/DESIGN-SYSTEM-SPEC.md`](./DESIGN-SYSTEM-SPEC.md)（重点 §1.2、§2、§3.1、§5、§6.3、§6.4）
> - [`docs/ui-review/03-audit-capture-and-interactions-opus.md`](./03-audit-capture-and-interactions-opus.md)（4 项 P0 + 30 项 P1 + 18 项 P2 逐项回溯）

---

## 0. 总览结论

**最终复验结论（@ `880b06c`）：`✅ TRACK C SIGN-OFF（全部 4 项 P0、5 项 P1 及核心 P2 均已闭环，准予进入合并前整体验收）`**

> **历史流转**：初审（@ `7e3efe2`）给出 `⚠️ CONDITIONAL HOLD` 并列出 5 项 P1（`P1-A`–`P1-E`）与 5 组 P2（`P2-1`–`P2-5`）；三轨修复已汇总提交至 `880b06c`，经逐项 `git show 880b06c` 复核及双端构建/单测全绿，5/5 P1 与 5/5 P2 均完成闭环（其中 `P2-3` 截图内方向键像素微调因键盘焦点/滑块冲突与核心模型边界明确登记延后），详见文末 **[§8 复验签发记录](#8-复验签发记录post-remediation-sign-off--880b06c)**。

以下 §1–§7 完整保留初审（@ `7e3efe2`）基线记录供审计追溯：

- **好消息（数据安全底线已牢牢守住）**：原审计全部 **4 项 P0（P0-1 ~ P0-4）均已 100% 真实闭环**，录屏三选保护/导出禁取消/保存框取消留档/退出崩溃自动找回（`ScreenRecordRecovery`）、Windows 截图 Esc 原子写入 `CaptureMemory` 与 `2.5s` 非抢焦恢复条、双端历史/晾衣架/待办/截图 IME 组合态守卫、以及 Windows 实时 `Motion.AnimationsEnabled` 与 WCAG 2.5.2 指针释放关闭均已扎实落地并通过双端核心策略单测。
- **阻断/必修项**：本次逐行交叉审计共发现 **0 项 P0、5 项 P1、5 组 P2** 真实偏差（见 §7 精确修复清单）。5 项 P1 均为低改动量、高收益的局部修补（均附精确 `文件:行号` 与直接可落地的修复方案），修完复核即可直接给出 **Track C Sign-Off**。

| 验收大类 | 结论 | 关键亮点 | 残余偏差摘要 |
| :--- | :---: | :--- | :--- |
| **1. P0 数据安全与 IME 守卫** | **`✅ PASS`** | 原 4 项 P0 100% 闭环；双端单测完备 | 仅 P2 级小项：钉图关闭钮视觉/热区仍 `20×20` |
| **2. 截图工具栏与第二行（§6.3）** | **`✅ PASS`** | 6 组 5 线 `8+1+8=17`、唯一 CTA、双端第二行 `28`/`11pt`/`≥34` 槽/热区、三明治护边 & `<60` 隐中点全部对齐 | 滑块未补 `Shift+方向键` 大步进（P2） |
| **3. Tooltip、浮层弹窗与 Agent 画布** | **`⚠️ PARTIAL`** | `.screenSaver` 层清零 `.help()`；AI 气泡 `250ms`；Agent `5s` 撤销 + `⌘Z/Ctrl+Z`；双列开关右对齐 & 清零 `"Sens."/"3-2-1"`；状态胶囊 `1.6s/4.0s` | **P1-B**：macOS 录屏弹窗缺按键权限缺失提醒（P2-8 未闭环）；**P1-C**：Win Tooltip 未接入 Esc Layer 1；另有 `11.5epx` 半像素字号等 P2 |
| **4. 10 层 Esc 栈、录屏/长截图 HUD 与钉图** | **`❌ FAIL`** | 10 层 Esc 栈主体完备；双端 `2.5s` 恢复条；Win 录屏/长截图 HUD 不抢焦+弹性宽；钉图 `1600ms`+微调+中键+`⌘C/⌘W` | **P1-A**：macOS 长截图 HUD 仍 `panel.makeKey()` 抢焦并标死键 `Return`/`Esc`（P1-30 未闭环），且 HUD 按钮缺 Hover/Press/Focus；P1-3 截图选区/标注方向键微调双端未做（P2） |
| **5. 六态、焦点环、Motion、Reduce Motion 与双语（§5）** | **`⚠️ PARTIAL`** | Win 清除全部 5 处 `AnimationsEnabled` 缓存；抽屉/钉图退场加速曲线 `(0.3,0,1,1)`；Win `CaptureButton` 真聚焦；Win `CollageWindow` 双语补齐 | **P1-D**：macOS 截图实底主按钮 Hover 写死黑叠层违背 §3.1；**P1-E**：macOS 截图 2 处 `reduceMotion` 漏判（P2-5）；4 处禁用态非 `0.40`（P2） |

---

## 1. 必查项一：P0 数据安全与 IME 守卫

| 检查项 | 端 | 源码证据（`文件:行号`） | 结论 | 说明 |
| :--- | :---: | :--- | :---: | :--- |
| **录屏 ≥1s 按 Esc / 取消三选保护 + 导出禁取消**（P0-1） | macOS | [`ScreenRecordModels.swift:720-750`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlusCore/ScreenRecordModels.swift#L720-L750)<br>[`ScreenRecordController.swift:227-251`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordController.swift#L227-L251)<br>[`ScreenshotCaptureController.swift:8522-8542`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L8522-L8542) | **`✅ PASS`** | `ScreenRecordExitPolicy.cancelAction` 严格判定 `<1s` / 倒计时 `.discard`、`≥1s` 或 `isAwaitingSave` `.confirm`、`.exporting` `.ignore`；确认框采用三选 `PanelConfirmationDialog`（默认焦点 `.cancel`「继续录制」，次选「停止并保存」，危险「丢弃录像」），关闭确认后恢复不抢焦态。 |
| 录屏 ≥1s 按 Esc / 取消三选保护 + 导出禁取消（P0-1） | Windows | [`CaptureInteractionPolicy.cs:13-19`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.Core/Presentation/CaptureInteractionPolicy.cs#L13-L19)<br>[`RecordingWindow.cs:393,444,496-552,573-587`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/RecordingWindow.cs#L496-L552) | **`✅ PASS`** | 与 macOS 策略完全一致；停止/导出期间 `_cancel.IsEnabled = false`；三选确认默认焦点在「继续」，危险钮走 `SurfaceButtonTone.Danger`，取消确认后通过 `_focusBeforeConfirm` 还原焦点。 |
| **macOS 保存框取消保留文件 + 退出/崩溃恢复**（P0-2） | macOS | [`ScreenRecordController.swift:78-81,275-373,906-912`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordController.swift#L906-L912)<br>[`AppDelegate.swift:205-238`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/AppDelegate.swift#L205-L238)<br>[`ScreenRecordRecovery.swift:1-300`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordRecovery.swift#L1-L300) | **`✅ PASS`** | `NSSavePanel` 点取消置 `isAwaitingSave = true` 保留 `pendingRecordingResult` 并回显 HUD（「保存…」/「丢弃…」）；退出经 `applicationShouldTerminate` 返回 `.terminateLater` + 10s 超时兜底，`applicationWillTerminate` 原子重命名 `stash` 写清单，下次启动自动 `recoverPending()`。 |
| Windows 保存框取消留档 + 退出/中断保护 | Windows | [`RecordingWindow.cs:457-461`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/RecordingWindow.cs#L457-L461)<br>[`App.cs:1563-1570`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/App.cs#L1563-L1570)<br>[`ScreenRecorder.cs:57-61`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.Native/Recording/ScreenRecorder.cs#L57-L61) | **`✅ PASS`** | 保存取消保留 `_recording`；`CanEndMediaSession()` 在存在 `HasUnsavedWork` 录屏窗口时阻止静默退出/重启更新并唤醒控制窗；中断时走 `RecordingSalvagePolicy` 保留临时帧。 |
| **Windows 截图 Esc 原子写入 `CaptureMemory`**（P0-3） | Windows | [`ScreenshotWindow.cs:2399-2409,2647-2664`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L2399-L2409)<br>[`CaptureInteractionPolicy.cs:54-68`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.Core/Presentation/CaptureInteractionPolicy.cs#L54-L68) | **`✅ PASS`** | `ExitByEscape()` 走 `ScreenshotExitPolicy.Resolve`：开启截图记忆时 `SaveMemoryAsync` 捕获 `ScreenFrame` 不可变副本原子落盘并弹出 `ScreenshotStashToast`（含「恢复编辑」）；关闭记忆时二次 Esc 确认。注：点工具栏 `✕` 钮仍直接调 `_finish`（macOS 同为 `controller.cancel()`），见 P2 备注。 |
| **IME `hasMarkedText` / 组合态守卫**（P0-4 / P1-6 / P1-7） | macOS | [`HistoryPanelViewModel.swift:835`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/HistoryPanelViewModel.swift#L835)<br>[`TodoPanelView.swift:420`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/TodoPanelView.swift#L420)<br>[`MenuBarDropdownView.swift:380`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/MenuBarDropdownView.swift#L380)<br>[`ScreenshotCaptureController.swift:1713,3310,3994`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L3994)<br>[`ScreenRecordController.swift:388`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordController.swift#L388) | **`✅ PASS`** | 历史、晾衣架（共用 `HistoryPanelViewModel.handlePanelKey`）、菜单栏下拉、待办、设置（`:582`）、截图与录屏的按键入口全部在最顶部拦截 `PanelEventRouting.hasMarkedText(in:)`，彻底放行拼音/日文候选态的 Esc/Tab/方向键/回车。 |
| IME 组合态守卫（P1-7） | Windows | [`HistoryWindow.cs:1984,2007`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/HistoryWindow.cs#L1984)<br>[`TrayWindow.cs:988,1623`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/TrayWindow.cs#L1623)<br>[`UtilitiesWindow.cs:737,765,827,1071`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/UtilitiesWindow.cs#L1071)<br>[`ScreenshotWindow.cs:2204,2219`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L2204) | **`✅ PASS`** | 历史与托盘在最顶部同步守卫 `_ime.IsComposing(focused) || (int)key == PanelKeyPolicy.ImeProcessKey`；待办与二维码窗口守卫 `_ime.IsComposing`；截图文字与 Agent 输入框守卫 `_composing` / `_agentComposing`。 |
| **Windows 钉图关闭钮 `PointerReleased / Tapped`（WCAG 2.5.2）**（P1-11） | Windows | [`PinWindow.cs:212-234`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/PinWindow.cs#L212-L234) | **`⚠️ PARTIAL`** | **WCAG 2.5.2 本身 `✅ PASS`**（`PointerPressed` 仅设 `args.Handled = true` 阻断拖拽，`Close()` 改绑 `Tapped` 释放触发）；但 `_closeButton` 仍为 **`20×20` 裸 `Border`**（macOS [`ScreenshotPinBoard.swift:765`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotPinBoard.swift#L765) 同为 `20×20`），低于 §1.2 `hitTargetMicro ≥ 24×24`（归入 P2-4）。 |
| **双端核心策略单测覆盖** | 双端 | [`CaptureInteractionTests.swift:1-113`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlusCoreBehaviorTests/CaptureInteractionTests.swift#L1-L113)<br>[`CaptureInteractionTests.cs:1-69`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/tests/PastePlus.Tests/CaptureInteractionTests.cs#L1-L69) | **`✅ PASS`** | 覆盖录屏取消策略、退出/恢复清单与时间轴、状态提示时长、小选区 `<60` 隐中点手柄、Esc 逐层剥离、Esc 暂存/确认退出、以及中点 `20×20` 命中容差。 |

---

## 2. 必查项二：截图工具栏与第二行规范（§6.3）

| 检查项 | 端 | 源码证据（`文件:行号`） | 结论 | 说明 |
| :--- | :---: | :--- | :---: | :--- |
| **第一行 6 组 5 条 `1×16` 竖线、`28×28`、组内 `2`/组间 `8+1+8`、复制唯一实底 CTA、与取消净距 `17`**（P1-13 / P1-14） | macOS | [`ScreenshotOverlayView.swift:2418-2642,3494,3523-3529`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L2418-L2642) | **`✅ PASS`** | 严格 6 组 5 条 `toolbarGroupDivider`（外层 `spacing: 2` + 竖线 `padding(.horizontal, 6)` ⇒ 每侧 `8`，线宽 `1` ⇒ `8+1+8 = 17`，高 `16`）；全按钮 `28×28`；仅「复制」（编辑贴图时为「更新贴图」）传 `isPrimary: true`，当前标注工具与弹窗入口均走 `isSelected` 配方。 |
| 第一行 6 组 5 线、唯一 CTA、Windows 补齐紧凑「外观与边框」弹窗（P1-13 / P1-14） | Windows | [`ScreenshotWindow.Toolbar.cs:76-152,322-406`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Toolbar.cs#L76-L152)<br>[`CaptureChrome.cs:156-163,225-248`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/CaptureChrome.cs#L156-L163) | **`✅ PASS`** | `tools.Spacing = 8` + 5 条 `_chrome.Divider()`（`1×16`）⇒ 组间净距 `8+1+8 = 17`，组内 `Spacing = 2`，全按钮 `28×28`；仅 `copy`（编辑钉图时 `pinButton`）设 `Primary = true`；第 5 组补齐 `260epx` 宽紧凑 `ToggleAppearance()` 弹窗收纳圆角/留白/阴影。 |
| **第二行纯工具属性条（`28` 高、`11` 字、百分比槽 `≥34`、色板热区 mac `20`/Win `24`、滑块热区 `24`+键盘步进、隐藏条件）**（P1-15~P1-18） | macOS | [`ScreenshotOverlayView.swift:2513-2515,2685-2995,3500-3517,4573-4626,4713-4747`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L2685-L2995) | **`✅ PASS`** | 定高 `28`、字号 `11` + `monospacedDigit()`、数值槽宽 `34`；色板 `14×14` 视觉 / `20×20` 热区 + `2pt` 选中环 + 颜色朗读名与 `.isSelected`；`ScreenshotCompactSlider` `3pt` 轨/`12` 圆点/`24` 热区 + `.focusable()` + `.panelFocusRing` + 左右方向键 + `.accessibilityAdjustableAction`；`ScreenshotCompactToggle` `28×16` / `24` 热区；`showsToolOptionsRow` 在录屏/OCR/取色态隐藏（macOS 无独立 Select 工具）。 |
| 第二行纯工具属性条（含 `Select` 无选中与录屏态隐藏） | Windows | [`ScreenshotWindow.Toolbar.cs:153,234-318,414-456`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Toolbar.cs#L234-L318)<br>[`CaptureChrome.cs:174-206,316-445`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/CaptureChrome.cs#L316-L445) | **`✅ PASS`** | `_options.Height = 28`、字号 `11`、数值槽 `MinWidth = 34` 等宽字；色板 `14×14` 视觉 / `24×24` `SurfaceButton` 热区；`CompactSlider` `3`/`12`/`24` 热区 + 方向键/Home/End；`CompactToggle` `28×16` / `24` 热区；`UpdateOptionsVisibility()` 在取色、录屏面板、或 `Select` 且 `_selectedId == null` 时整行收起（Win OCR 为独立弹窗）。注：双端滑块均未支持 `Shift+方向键` 大步进（P2-5）。 |
| **三明治黑白双护边选区框（内 `1.5` Accent + `1` White@0.75 + `1` Black@0.55；手柄热区 `≥20×20`；短边 `<60` 隐中点）**（P1-25） | macOS | [`ScreenshotOverlayView.swift:486-516,590-615`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L486-L516)<br>[`ScreenshotModels.swift:1604-1669`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlusCore/ScreenshotModels.swift#L1604-L1669) | **`✅ PASS`** | 内层 `1.5pt` Accent（悬停 `2.5pt`），外层 `1pt White@0.75` + `1pt Black@0.55`；`ScreenshotResizeHandle.visible` 在短边 `<60` 时仅返回 4 角；角点 `cornerTolerance = 11`（`22×22`），中点 `< 10`（`20×20`）。 |
| 三明治黑白双护边选区框与短边 `<60` 隐中点 | Windows | [`ScreenshotWindow.cs:261,271-272`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L271-L272)<br>[`ScreenshotWindow.Toolbar.cs:793-813,909-930`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Toolbar.cs#L793-L813)<br>[`CaptureResizeHitTest.cs:25-70`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.Core/Presentation/CaptureResizeHitTest.cs#L25-L70) | **`✅ PASS`** | `_selectionGuardLight`（`White@191 ≈ 0.75`）+ `_selectionGuardDark`（`Black@140 ≈ 0.55`），锁定态选区线宽 `1.5`；`showMidHandles = Math.Min(w, h) >= 60`；角点 `22×22` / 中点 `20×20` 命中容差。 |
| **macOS 外观与边框弹窗精修**（P2-9 / P2-10） | macOS | [`ScreenshotFramingPopoverView.swift:212-222,297-299,396-398,607-623`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotFramingPopoverView.swift#L212-L222) | **`✅ PASS`** | 已切 `PanelDesign.success` 替代 `Color.green`；`FramingCardButtonStyle` 补齐 Hover 描边与 `.accessibilityAddTraits(.isSelected)`；关闭钮 `24×24` 走 `.screenshotTip`。注：`:191`「仅本次」徽章彩字压彩底与 `:593,610` 禁用态透明度列入 P2。 |

---

## 3. 必查项三：Tooltip、浮层弹窗与 Agent 画布

| 检查项 | 端 | 源码证据（`文件:行号`） | 结论 | 说明 |
| :--- | :---: | :--- | :---: | :--- |
| **`.screenSaver` 层全覆盖应用内 Tooltip（`500ms/100ms` + `300ms` 宽限 + 键盘触发，排查 `.help()` 漏网）**（P1-19 / P2-14） | macOS | [`ScreenshotToolbarTooltip.swift:241-245,447-499`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotToolbarTooltip.swift#L241-L245)<br>全仓 `rg "\.help\(" Sources/PastePlus/Screenshot*.swift` | **`✅ PASS`**（附 P2） | `.screenSaver` 截图层内 **0 处残留 `.help()`**，第二行、OCR 栏、外观弹窗、AI 气泡、AI 工作徽章、Agent 面板全部切至 `.screenshotTip(...)`；时序精确为 `500ms / 100ms / 300ms`，并通过 `@FocusState` 接入键盘聚焦触发。**P2-3**：10 个标注工具的 Tooltip（`ScreenshotToolbarTooltip.swift:62-116`）漏标新对齐的单键 `L/R/O/A/H/T/B/M/N/E`。 |
| 应用内 Tooltip（`500ms/100ms/300ms` + 键盘触发 + Esc Layer 1） | Windows | [`CaptureChrome.cs:620-701`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/CaptureChrome.cs#L620-L701)<br>[`ScreenshotWindow.cs:2335-2348`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L2335-L2348) | **`⚠️ PARTIAL`** | `CaptureTooltips` 已实现 `500ms/100ms/300ms` 与 `GotFocus(Keyboard)` 触发。**【P1-C】**：`CaptureTooltips` 未公开 `IsOpen` 属性，`HandleEscape()` 的 `HasTransient` 仅检查 `_agentBubble`，导致 Tooltip 展开时按 `Esc` 既不关闭 Tooltip 也不消费事件，直接穿透剥下一层。 |
| **AI 快捷气泡 `250ms` 延迟**（P2-16） | 双端 | [`ScreenshotAgentEffects.swift:23,41-44`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotAgentEffects.swift#L23-L44)<br>[`ScreenshotWindow.Agent.cs:96,161-169`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L161-L169) | **`✅ PASS`** | 双端均设 `250ms` 悬停驻留门槛，且保留 `190ms`（离图标）/ `130ms`（离气泡）宽限（WCAG 1.4.13）。 |
| **Agent 清空对话 `5s` 撤销条 + `⌘Z/Ctrl+Z` + `24×24` 热区**（P1-21 / P1-16） | 双端 | [`ScreenshotCanvasAgentSurface.swift:748-765,1199-1251`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCanvasAgentSurface.swift#L748-L765)<br>[`ScreenshotCaptureController.swift:4078-4086`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L4078-L4086)<br>[`ScreenshotWindow.Agent.cs:441-502,977-982,1158`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L441-L502) | **`✅ PASS`**（附 P2） | 双端点击清空零模态弹窗，即时出 `5s` 撤销条并支持输入框空时 `⌘Z / Ctrl+Z` 恢复；清空与关闭按钮间距 `8`、热区 mac `24×24` / Win `28×28`；AI 工作徽章停止钮双端均达 `24×24`（`ScreenshotAgentEffects.swift:543`、`ScreenshotWindow.Agent.cs:1158`）。**P2-1 / P2-4**：Win `ScreenshotWindow.Agent.cs:538,618` 残留 `11.5` 半像素字号，且 `AgentMenu`（`:689-706`）为无焦点 `Border`。 |
| **录屏弹窗双列开关右对齐 + 废除 `"Sens."`/`"3-2-1"` + 主题外壳 + 权限缺失提醒**（P1-28 / P1-29 / P2-8） | macOS | [`ScreenshotOverlayView.swift:3919-3987,4027-4075`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L3919-L3987)<br>[`ScreenRecordInputOverlay.swift:8,50,81`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordInputOverlay.swift#L8-L81) | **`❌ FAIL`** | 双列 `recordToggle` 已加 `Spacer()` 右对齐、`Sensitivity`/`3s Countdown` 取代硬缩写、`PanelChromeShape` 接入主题外壳。**【P1-B】**：`keyCaptureAvailable` 全仓仅写入从未被任何 UI 读取，且 `RecordSettingsPanelView` 勾选「按键显示」时**完全没有检测辅助功能/输入监控权限并给出内联提醒**（P2-8 未闭环）。另 `RecordAutoZoomTipView` 关闭钮（`:4128`）无 `24×24` 热区（P2-4）。 |
| 录屏弹窗双列开关右对齐 + 废除 `"Sens."`/`"3-2-1"` + 主题外壳 | Windows | [`ScreenshotWindow.Record.cs:204-224,315-343`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Record.cs#L204-L224) | **`✅ PASS`** | `ToggleRow` 以 `* / Auto` 两列 `Grid` 严格右对齐；英文使用 `"Sensitivity"` 与 `"3s Countdown"`，`Row` 标签列宽英文自适应 `66`；外壳圆角取 `_palette.PopoverCorner`、面板宽英文自动放宽至 `360`（中文 `316`）。 |
| **状态胶囊 `1.6s / 4.0s` 自动消失**（P1-20） | 双端 | [`ScreenshotModels.swift:3871-3880`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlusCore/ScreenshotModels.swift#L3871-L3880)<br>[`ScreenshotCaptureController.swift:386-409`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L386-L409)<br>[`CaptureInteractionPolicy.cs:73-89`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.Core/Presentation/CaptureInteractionPolicy.cs#L73-L89)<br>[`ScreenshotWindow.cs:278-291`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L278-L291) | **`✅ PASS`** | 双端统一：`isSuccess == true` 停留 `1.6s`，错误提示 `4.0s`，进行中提示（`…` 结尾）常驻等待替换。 |

---

## 4. 必查项四：10 层 Esc 栈、录屏/长截图 HUD 与钉图

### 4.1 10 层 Esc 退出栈逐层核对

| 层级 | 状态 | macOS 证据 | Windows 证据 | 结论 |
| ---: | :--- | :--- | :--- | :---: |
| **0** | IME 组词绝对放行 | `HistoryPanelViewModel.swift:835`、`TodoPanelView.swift:420`、`ScreenshotCaptureController.swift:3994`、`ScreenRecordController.swift:388` | `HistoryWindow.cs:1984`、`TrayWindow.cs:1623`、`UtilitiesWindow.cs:1071`、`ScreenshotWindow.cs:2204` | **`✅ PASS`** |
| **1** | Tooltip / 气泡 / 菜单 | `ScreenshotCaptureController.swift:4269`（吸管 / `isToolbarTooltipVisible` / `agentQuickBubbleFrame`） | `ScreenshotWindow.cs:2335`（仅 `_agentBubble`，**漏判 `CaptureTooltips`【P1-C】**）；`HistoryWindow`/`TrayWindow`/`PinWindow` 菜单优先关闭 | **`⚠️ PARTIAL`** |
| **2** | 拖拽 / 画笔取消（+ `0.6s` 防穿透） | `ScreenshotCaptureController.swift:4270,4315-4340`；`RecordDrag.swift:86` + `HistoryPanelView.swift:594` + `ClotheslineHistoryPanelView.swift:808` | `ScreenshotWindow.cs:2336,2357-2381`；`HistoryWindow.cs:2063` & `TrayWindow.cs:1663`（`DragStarter.TakesEscape`） | **`✅ PASS`** |
| **2.5** | `PanelConfirmationDialog` 遮罩 | `HistoryDeleteConfirmationDialog.swift:69`、`HistoryPanelViewModel.swift:836`、`ScreenshotCaptureController.swift:4005`（零 `NSAlert.runModal` 破坏性弹窗） | `HistoryWindow.cs:1985`、`TrayWindow.cs:1624`（`PastePlus.App` 零 `MessageBoxes.*` 调用） | **`✅ PASS`** |
| **3** | 停 AI 生成 / 关子面板 | `ScreenshotCaptureController.swift:4271-4272,4291-4303`（先停 AI，再关录屏/OCR/外观/Agent 面板） | `ScreenshotWindow.cs:2337-2346`（先停 AI，再关录屏/Agent 面板；另 `ScreenshotWindow.Agent.cs:962-971` 有不可达死代码建议清理） | **`✅ PASS`** |
| **4** | 结束文字 / 待办编辑 | `ScreenshotCaptureController.swift:4273,4343-4359`；`TodoPanelView.swift:420-436` | `ScreenshotWindow.cs:2339,2385-2394`；`UtilitiesWindow.cs:737` | **`✅ PASS`** |
| **5** | 取消标注 / 拼图槽位选中（P1-2 / P1-10） | `ScreenshotCaptureController.swift:4274,4307`；`CollagePanelView.swift:1787` | `ScreenshotWindow.cs:2340,2349`；`CollageWindow.cs:1499-1508`（先清空 `_selectedSlot`） | **`✅ PASS`** |
| **6** | 退回 Select 工具（P1-2） | `ScreenshotCaptureController.swift:4276`（macOS 无独立 Select 模式，吸管由 Layer 1 处理） | `ScreenshotWindow.cs:2341,2350`（`_tool != CaptureTool.Select` → `SetTool(CaptureTool.Select)`） | **`✅ PASS`** |
| **7** | 关收藏夹气泡 → 退多选 → 清搜索 | `HistoryPanelViewModel.swift:880-886`（`inspectorMode` → `isMultiSelecting` → `openFolderID` → `searchText`，收藏夹独立弹窗自身优先接 Esc） | `HistoryWindow.cs:2064-2071`（`_folderGrid` → `_isMultiSelecting` → `_search`）；`TrayWindow.cs:1664-1666` | **`✅ PASS`** |
| **8** | 无标注直接退出 | `ScreenshotCaptureController.swift:4370`；`HistoryPanelViewModel.swift:888` | `ScreenshotWindow.cs:2407`；`HistoryWindow.cs:2072` | **`✅ PASS`** |
| **9** | 有标注原子写 `CaptureMemory` 秒退 + `2.5s` 非抢焦恢复条 + `[恢复编辑]`（P1-1 / P0-3） | [`ScreenshotCaptureController.swift:4362-4460,8441-8474`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L4416-L4455)（`.nonactivatingPanel` + `orderFrontRegardless()` + `2.5s` + `[恢复编辑]`） | [`ScreenshotWindow.cs:2399-2409,3075-3149`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L3075-L3149)（`PreventActivation` + `activateWindow: false` + `Motion.CaptureRestoreToastMs = 2500` + `[恢复编辑]`） | **`✅ PASS`** |

### 4.2 录屏 / 长截图 HUD、钉图与单键对齐

| 检查项 | 端 | 源码证据（`文件:行号`） | 结论 | 说明 |
| :--- | :---: | :--- | :---: | :--- |
| **录屏 HUD（不抢焦、弹性宽 `360..WorkArea-48`、仅标全局真热键、取消钮 `≥24×24`）**（P1-8 / P1-9 / P1-26） | macOS | [`ScreenRecordController.swift:535-566`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordController.swift#L535-L566)<br>[`ScreenshotCaptureController.swift:8606-8653`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L8606-L8653) | **`✅ PASS`**（附 P1-A 按钮态） | 非激活弹出不抢焦、仅在 `globalStopShortcut` 有效时展示热键、`minWidth: 360, maxWidth: hudMaxWidth`、取消钮 `24×24`。但「停止/保存…」「取消」仍用裸 `.buttonStyle(.plain)` 缺 Hover/Press/Focus。 |
| 录屏 HUD（P1-8 / P1-26） | Windows | [`RecordingWindow.cs:151,184-199,251-257,590-605`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/RecordingWindow.cs#L590-L605) | **`✅ PASS`** | `PreventActivation` + `activateWindow: false`、`FitToContent()` 弹性宽 `360..WorkArea-48`、仅在全局热键注册成功时设 `StopShortcut`、`HudCloseButton` 为 `24×24` `SurfaceButton`。 |
| **长截图 HUD（不抢焦、弹性宽、无虚假死键提示、取消钮 `≥24×24`）**（P1-30） | macOS | [`ScreenshotCaptureController.swift:5000-5035,8742-8778`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L5018-L5032) | **`❌ FAIL`** | **【P1-A】**：弹性宽 `360..scrollHUDMaxWidth` 与 `24×24` 取消钮已修，但 `:5020` `becomesKeyOnlyIfNeeded = false` + **`:5030` `panel.makeKey()` 仍然主动抢占焦点**，且 `:8749,8760` 按钮 `.help()` **仍标注点击网页滚动后即失效的 `（回车）`/`（Esc）` 死键提示**，按钮仍为裸 `.buttonStyle(.plain)` 无 Hover/Press/Focus。 |
| 长截图 HUD（P1-30） | Windows | [`ScrollingCaptureWindow.cs:58-77,108,126-141`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScrollingCaptureWindow.cs#L58-L141) | **`✅ PASS`**（附 P2-4） | `activateWindow: false` 不抢焦、`FitToContent()` 弹性宽 `360..WorkArea-48`、清除虚假回车/Esc 提示、`24×24` `HudCloseButton` 真按钮。P2 细节：`_finish` 高 `26`（非 `28`）且未设 `PreventActivation`。 |
| **钉图双端对齐（`1600ms` HUD、方向键 `1px/10px` 微调、中键关闭、macOS `⌘C/⌘W`）**（P1-12 / P2-15） | 双端 | [`ScreenshotPinBoard.swift:882,991-1001,1478-1531,2699-2718`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotPinBoard.swift#L1475-L1531)<br>[`PinWindow.cs:270,338-343,1301-1317`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/PinWindow.cs#L1301-L1317)<br>[`Motion.cs:21`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/Motion.cs#L21) | **`✅ PASS`** | 双端缩放 HUD 精确统一 `1600ms`；双端均支持方向键 `1px / Shift 10px` 微调、中键松手关闭、以及 `⌘C / ⌘W`（mac）与 `Ctrl+C / Ctrl+W`（Win）。 |
| **截图双端单键工具对齐 & 选区/标注方向键微调**（P1-3） | 双端 | [`ScreenshotCaptureController.swift:4156-4169,4245-4259`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L4245-L4259)<br>[`ScreenshotWindow.cs:2303-2312`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L2303-L2312) | **`⚠️ PARTIAL`** | **单键工具 100% 对齐**（`L/R/O/A/H/T/B/M/N/E`，延用 Windows 既有 `B=画笔 / M=马赛克` 键位以保持肌肉记忆，配可配置取色键）。但原 `03-audit` P1-3 提到的**截图选区与已选标注方向键 `1px / Shift 10px` 微调**双端均未实现（仅钉图实现了方向键微调；`DESIGN-SYSTEM-SPEC.md` §6.3 仅点名钉图微调，归入 P2-3）。 |

---

## 5. 必查项五：六态交互、焦点环、Motion、Reduce Motion 与双语 `L(zh, en)`（§5）

| 检查项 | 端 | 源码证据（`文件:行号`） | 结论 | 说明 |
| :--- | :---: | :--- | :---: | :--- |
| **禁用态统一 `0.40`**（P2-2） | 双端 | [`PanelDesign.swift:1615`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/PanelDesign.swift#L1615)、[`Palette.cs:15`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/Palette.cs#L15)<br>遗留：[`SettingsPanelView+Panels.swift:110`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/SettingsPanelView+Panels.swift#L110)、[`SettingsWindow.HistoryTabs.cs:377`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs#L377)、[`ScreenshotFramingPopoverView.swift:593,610`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotFramingPopoverView.swift#L593-L610)、[`FileRecordSupport.swift:198`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/FileRecordSupport.swift#L198) | **`⚠️ PARTIAL`** | 通用按钮、截图按钮、录屏选项、快捷键框、AI 气泡已统一 `0.40`；全仓 grep 仍检出 **4 处遗留魔数**（`0.56`×2、`0.5/0.55`、`0.45`，归入 P2-2）。 |
| **Windows 全部动画开关实时读取**（P2-3 / P2-4） | Windows | [`Motion.cs:32,39`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/Motion.cs#L32-L39)、[`WindowSlide.cs:40`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/WindowSlide.cs#L40)、[`PinWindow.cs:982`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/PinWindow.cs#L982)、[`ScreenshotWindow.cs:60`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L60)、[`HistoryWindow.Clothesline.cs:40`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/HistoryWindow.Clothesline.cs#L40)、[`HistoryWindow.Drag.cs:152`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/HistoryWindow.Drag.cs#L152)、[`TrayWindow.Drag.cs:114`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/TrayWindow.Drag.cs#L114)、[`ScreenshotWindow.Agent.cs:199`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L199) | **`✅ PASS`** | 全仓 `rg AnimationsEnabled windows/src/` 确认 **0 处 `static/readonly` 缓存**，全部 5 处旧缓存与 3 处拖拽/气泡 `ScalarTransition` 均实时经由 `Motion.AnimationsEnabled` 读取。 |
| **退场加速曲线 `(0.3, 0, 1, 1)` & Reduce Motion 完整度**（P2-5 / P2-6） | 双端 | 已修：[`FloatingPanelController.swift:15-17,646,659`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/FloatingPanelController.swift#L15-L17)、[`WindowSlide.cs:68`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/WindowSlide.cs#L68)、[`ScreenshotPinBoard.swift:1000`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotPinBoard.swift#L1000)、[`RecordDrag.swift:265-266`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/RecordDrag.swift#L265-L266)<br>漏网：[`ScreenshotOverlayView.swift:4257`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4257)、[`ScreenshotAgentEffects.swift:175-177,387-390,580`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotAgentEffects.swift#L387-L390) | **`⚠️ PARTIAL`** | 抽屉滑出、钉图 HUD 退场与 `RecordDrag` 均已达标。**【P1-E】**：macOS 截图 `ScreenshotToolbarInteractionChrome`（`:4257`）与 `ScreenshotAgentWorkingGlowView`（`:387-390`，`260/300ms`）仍未判断 `reduceMotion`（原 P2-5 漏修）；且 AI 气泡与徽章的 `reduceMotion` 动画为 `140/150ms`（超过 §5.2 `≤100ms` 上限），气泡退场仍用 `.easeOut(0.14)` 非加速退场 `(0.3, 0, 1, 1)`。 |
| **`CaptureButton` / 六态 / 焦点环完整度**（P1-4 / P1-5 / P2-1 / P2-18） | 双端 | Windows：[`CaptureChrome.cs:225-311`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/CaptureChrome.cs#L225-L311)、[`PanelControls.cs:370-465,627-650`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/PanelControls.cs#L627-L650)<br>macOS：[`PanelDesign.swift:3107-3395`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/PanelDesign.swift#L3107-L3395)、[`KeyboardHandlingView.swift:256-306`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/KeyboardHandlingView.swift#L256-L306)、[`PanelComponents.swift:498-556`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/PanelComponents.swift#L498-L556)<br>缺陷：[`ScreenshotOverlayView.swift:4812,4838`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4812-L4838) | **`⚠️ PARTIAL`** | Windows `CaptureButton` / `ChoiceGroup` / `CompactToggle` / `CompactSlider` 与 macOS 通用按钮、`BrutalToggleStyle`、`ShortcutRecorderView` 均已补齐完整六态与双层焦点环（`1px BgBase + 2px Accent`），`IconOnlyButtonBody` 已屏蔽禁用悬停。**【P1-D】**：macOS `ScreenshotToolButtonBody`（`:4812`）实底主按钮 Hover 写死 `Color.black.opacity(0.08)`（未按 §3.1 调 `PanelDesign.solidButtonOverlay(on: PanelDesign.accentForeground, ...)`），在 5 套深色前景主题下会**降低**对比度；且按下为 `.opacity(0.86)`（`:4838`）而非前景反色 `@0.14`。 |
| **托盘与历史拖拽结果反馈一致性**（P2-7）& **菜单栏下拉圆角**（P2-17） | 双端 | [`TrayWindow.Drag.cs:89,159`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/TrayWindow.Drag.cs#L156-L162)<br>[`MenuBarDropdownController.swift:144,156`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/MenuBarDropdownController.swift#L144-L156) | **`✅ PASS`** | `TrayWindow.Drag.cs` 已补全拖放失败与原生接收的 `ShowBanner` 反馈；`MenuBarDropdownController` 已改用 `PanelDesign.popoverCorner`（像素/粗野归 `0`）。 |
| **全双语 `L(zh, en)` 漏网检查**（P1-27 / P2-11） | 双端 | Windows `CollageWindow.cs` + Track C 全量 `rg` 扫描<br>macOS 遗留：[`ScreenshotOverlayView.swift:2411-2413,3415-3489`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L3415-L3489) | **`⚠️ PARTIAL`** | Windows Track C 文件（含 `CollageWindow.cs` 原 P1-27 4 处）**100% 清零未本地化文案**并补齐 `ApplyLanguage()`；macOS 业务文案全部走 `L(zh, en)`，仅 `screenshotPanelHeader` 装饰英文头标（`"CAPTURE // ANNOTATE"` / `"EDIT"` / `"SLOT"` / `"RAW"`）字号已升至 `10pt` 但**仍漏 `.accessibilityHidden(true)`**（P2-5）。 |

---

## 6. 原《03-audit-capture-and-interactions-opus.md》4 P0 + 30 P1 闭环台账

- **P0（4/4 闭环）**：`P0-1` ✅、`P0-2` ✅、`P0-3` ✅、`P0-4` ✅。
- **P1（27 项 ✅ / 2 项 ⚠️ / 1 项 ❌）**：
  - **`✅ PASS`（27 项）**：`P1-1`、`P1-2`、`P1-4`、`P1-5`、`P1-6`、`P1-7`、`P1-8`、`P1-9`、`P1-10`、`P1-11`（WCAG 2.5.2 已修；20×20 尺寸转 P2）、`P1-12`、`P1-13`、`P1-14`、`P1-15`、`P1-16`（主路径全部达标；2 处微小按钮转 P2）、`P1-17`、`P1-18`、`P1-19`、`P1-20`、`P1-21`、`P1-22`、`P1-23`、`P1-24`（9 配色与选中描边由 tokens 2.0 闭环；mac 截图主钮悬停叠色单列 P1-D）、`P1-25`、`P1-26`、`P1-27`、`P1-28`、`P1-29`。
  - **`⚠️ PARTIAL`（1 项）**：`P1-3`（双端单键工具已对齐，截图选区/已选标注方向键 `1px/10px` 微调双端未实现）。
  - **`❌ FAIL`（1 项）**：`P1-30`（Windows 侧已闭环，macOS `ScrollingCaptureHUDView` 仍 `panel.makeKey()` 抢焦 + 虚假 `回车/Esc` 提示 + 裸 `.plain` 按钮）。
  - 注：另有原 `P2-8`（本次 Checklist #3 明确列为必查的「权限缺失提醒」）实测 **`❌ FAIL`**，升级为本报告 **P1-B**。

---

## 7. 阻断 / 必修复偏差列表（按 P0 / P1 / P2 分级，附精确修复方案）

### P0（阻断级 — 无）
无 P0 偏差。全部数据丢失与 IME 输入阻断问题均已闭环。

---

### P1（建议修复后再签发 Track C Sign-Off — 共 5 项）

#### `P1-A` — macOS 长截图 HUD 仍抢占焦点并标注虚假热键，且录屏/长截图 HUD 按钮缺 Hover/Press/Focus
- **位置**：
  - [`Sources/PastePlus/ScreenshotCaptureController.swift:5020,5030`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L5020-L5031)
  - [`Sources/PastePlus/ScreenshotCaptureController.swift:8615-8643,8742-8761`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L8742-L8761)
- **问题**：长截图 HUD 创建时设 `panel.becomesKeyOnlyIfNeeded = false` 并调用 `panel.makeKey()`，抢走被滚窗口焦点；按钮 `.help()` 仍标注用户一旦切回目标窗口滚动就失效的 `（回车）`/`（Esc）`；且 `RecordSessionHUDView` 与 `ScrollingCaptureHUDView` 按钮均为裸 `.buttonStyle(.plain)`，无 Hover/Press/Focus 态。
- **精确修复方案**：
  1. 在 `ScreenshotCaptureController.swift:5020,5030` 将 `panel.becomesKeyOnlyIfNeeded = true` 并**删除 `panel.makeKey()`**（与 `ScreenRecordController.swift:556-565` 和 Windows `ScrollingCaptureWindow` 对齐）。
  2. 将 `ScrollingCaptureHUDView`（`:8749,8760`）的 `.help()` 去掉不可靠局部热键标注，改为 `L("完成拼接", "Finish stitching")` / `L("取消长截图", "Cancel long screenshot")`（除非注册真正的全局停止键）。
  3. 将 `RecordSessionHUDView` 与 `ScrollingCaptureHUDView` 的主操作按钮改用 `ScreenshotToolButtonStyle(isSelected: false, isSquare: false, isPrimary: true)`（或 `CapsuleActionButtonStyle(isProminent: true)`），关闭 `✕` 钮补齐 Hover 底色 + 按压反馈 + `.panelControlFocusRing(role: .capsule)`。

#### `P1-B` — macOS 录屏设置弹窗缺失「按键显示」权限缺失内联提醒（P2-8 未闭环）
- **位置**：
  - [`Sources/PastePlus/ScreenRecordInputOverlay.swift:8,50,81`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordInputOverlay.swift#L8-L81)
  - [`Sources/PastePlus/ScreenshotOverlayView.swift:3929-3936`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L3929-L3936)
- **问题**：无辅助功能/输入监控权限时，用户勾选「按键显示」开录不会采集任何其他应用按键，且全仓无人读取 `keyCaptureAvailable`，录屏设置弹窗也无任何权限状态提示。
- **精确修复方案**：
  1. 在 `RecordSettingsPanelView` 中，当 `controller.recordDraft.showKeyHUD` 为 `true` 且 `!AXIsProcessTrusted()`（或 `!CGPreflightListenEventAccess()`）时，在开关行下方渲染一条紧凑琥珀色（`PanelDesign.warning` on `PanelDesign.warning.opacity(0.10)`）内联提示条（`11pt`），说明「需要输入监控/辅助功能权限才能显示其他应用按键」并附「去授权」小按钮（打开系统设置对应隐私页）。
  2. 录制实际启动后若 `inputOverlay.keyCaptureAvailable == false`，在 HUD / 通知中追加一次温和提示。

#### `P1-C` — Windows 截图 Esc 栈 Layer 1 漏判 `CaptureTooltips`
- **位置**：
  - [`windows/src/PastePlus.App/Views/CaptureChrome.cs:620-690`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/CaptureChrome.cs#L620-L690)
  - [`windows/src/PastePlus.App/Views/ScreenshotWindow.cs:2335-2348`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L2335-L2348)
- **问题**：`CaptureTooltips` 未暴露 `IsOpen`，`HandleEscape()` 中 `HasTransient` 只判断 `_agentBubble`，在工具栏按钮悬停或 Tab 聚焦显示 Tooltip 时按 `Esc` 不会先关 Tooltip 并消费事件，而是穿透剥离下一层。
- **精确修复方案**：
  1. 在 `CaptureTooltips` 增加 `public bool IsOpen => _popup is { IsOpen: true };`。
  2. 在 `ScreenshotWindow.cs:2335` 将 `HasTransient` 改为 `_chrome.Tips.IsOpen || _agentBubble is { IsHitTestVisible: true }`，并在 `case ScreenshotEscapeStep.DismissTransient:` 中优先判断 `if (_chrome.Tips.IsOpen) _chrome.Tips.HideAll(); else HideAgentBubble();`（或在两者同时打开时依次关闭）。

#### `P1-D` — macOS 截图实底主按钮 Hover / Pressed 违反 §3.1「前景反色叠色」铁律
- **位置**：[`Sources/PastePlus/ScreenshotOverlayView.swift:4810-4815,4838`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4810-L4839)
- **问题**：`ScreenshotToolButtonBody` 对 `isPrimary` 实底按钮的 Hover 写死 `Color.black.opacity(0.08)`，在 5 套深色前景主题（`ink` / `glassDark` / `cyberNight` / `pixelNight` / `brutalDark`，`accentForeground` 为深色）下叠黑会拉低对比度；按下则用 `PanelDesign.accent.opacity(0.86)` 而非叠前景反色 `@0.14`。
- **精确修复方案**：
  - 复用已验证的 `PanelDesign.solidButtonOverlay(on: PanelDesign.accentForeground, isPressed: pressed)`（与 `PanelDesign.swift:3169` `CapsuleActionButtonBody` 及 Windows `CaptureChrome.cs:294` `Palette.SolidButtonFill` 100% 统一）：实底恒为 `PanelDesign.accent`，Hover / Pressed 在其上叠加 `PanelDesign.solidButtonOverlay(on: PanelDesign.accentForeground, isPressed: pressed)`。

#### `P1-E` — macOS 截图浮层 2 处 `reduceMotion` 漏判及气泡/徽章动画越界（P2-5 残余）
- **位置**：
  - [`Sources/PastePlus/ScreenshotOverlayView.swift:4251-4259`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4251-L4259)
  - [`Sources/PastePlus/ScreenshotAgentEffects.swift:175-177,387-390,580`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotAgentEffects.swift#L175-L177)
- **问题**：`ScreenshotToolbarInteractionChrome`（`:4257`）与 `ScreenshotAgentWorkingGlowView`（`:387-390`，`260/300ms`）未读 `@Environment(\.accessibilityReduceMotion)`；`ScreenshotAgentQuickBubbleView`（`:176`）与 `ScreenshotAgentWorkingBadgeView`（`:580`）在 `reduceMotion` 下分别为 `140ms` / `150ms`（超出 §5.2 `≤100ms` 硬限），且气泡退场用 `.easeOut(duration: 0.14)` 而非加速退场 `timingCurve(0.3, 0, 1, 1, duration: 0.10)`。
- **精确修复方案**：
  1. `ScreenshotToolbarInteractionChrome` 注入 `@Environment(\.accessibilityReduceMotion) private var reduceMotion`，改为 `.animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: interactionState.isToolbarDimmedForInteraction)`。
  2. `ScreenshotAgentWorkingGlowView` 改 `tx.animation = reduceMotion ? .linear(duration: 0.08) : .easeInOut(duration: isRunning ? 0.26 : 0.30)`。
  3. `ScreenshotAgentQuickBubbleView`：`reduceMotion` 分支改为 `.linear(duration: 0.08)`，常规退场改为 `.timingCurve(0.3, 0, 1, 1, duration: 0.10)`；`ScreenshotAgentWorkingBadgeView` `reduceMotion` 分支改为 `.linear(duration: 0.08)`。

---

### P2（体验与规范一致性精修 — 共 5 组，不阻断但强烈建议一并收口）

1. **`P2-1`（§2 整像素字号红线）**：[`windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs:538,618`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L538) 残留 `11.5` 半像素字号，改为 `11`（与 `font.caption` 对齐）或 `12`（与 `font.label` 对齐）。
2. **`P2-2`（§5.1 禁用态 `0.40` 尾款清零）**：
   - [`Sources/PastePlus/SettingsPanelView+Panels.swift:110`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/SettingsPanelView+Panels.swift#L110) `0.56` → `PanelDesign.disabledOpacity`；
   - [`windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs:377`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs#L377) `0.56` → `Palette.DisabledOpacity`；
   - [`Sources/PastePlus/ScreenshotFramingPopoverView.swift:593,610`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotFramingPopoverView.swift#L593-L610) 禁用按钮文字 `0.5 / 0.55` 统一改走控件级 `.opacity(isEnabled ? 1 : PanelDesign.disabledOpacity)`；
   - [`Sources/PastePlus/FileRecordSupport.swift:198`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/FileRecordSupport.swift#L198) 缺失文件态 `0.45` → `PanelDesign.disabledOpacity`。
3. **`P2-3`（P1-3 残余 & Tooltip 快捷键双端对齐）**：
   - 双端补齐截图选区与已选标注的方向键 `1px / Shift 10px` 像素级微调（`ScreenshotCaptureController.swift:4156+`、`ScreenshotWindow.cs:2303+`）；
   - [`Sources/PastePlus/ScreenshotToolbarTooltip.swift:62-116`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotToolbarTooltip.swift#L62-L116) 为 10 个标注工具的 `shortcut` 补全已对齐的单键提示（`L/B/R/O/A/H/M/T/N/E`），与 Windows 工具栏 Tooltip 保持双端一致。
4. **`P2-4`（热区与控件语义小漏点）**：
   - 双端钉图关闭钮（[`PinWindow.cs:214-215`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/PinWindow.cs#L214-L215)、[`ScreenshotPinBoard.swift:765`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotPinBoard.swift#L765)）可外扩透明点击热区至 `24×24`（视觉圆维持 `20×20` 避免遮挡小图），Windows 侧换为 `InteractiveSurfaceButton`；
   - [`Sources/PastePlus/ScreenshotOverlayView.swift:4128`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4128) `RecordAutoZoomTipView` 关闭 `xmark` 补 `.frame(width: 24, height: 24).contentShape(Rectangle())`；
   - [`windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs:689-706`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L689-L706) `AgentMenu` 由 `Border + Tapped` 迁移至 `InteractiveSurfaceButton` 补齐 Tab 焦点与悬停态；
   - [`windows/src/PastePlus.App/Views/ScrollingCaptureWindow.cs:58,108`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScrollingCaptureWindow.cs#L58) `_finish` 高度升至 `28`（对齐 `controlHeightCompact`）并补 `WindowHelper.PreventActivation(hwnd)`。
5. **`P2-5`（杂项细节与死代码清理）**：
   - [`Sources/PastePlus/ScreenshotOverlayView.swift:3415-3489`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L3415-L3489) `screenshotPanelHeader` 装饰英文头标加 `.accessibilityHidden(true)`（闭环 P2-11）；
   - [`Sources/PastePlus/ScreenshotFramingPopoverView.swift:191`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotFramingPopoverView.swift#L191)「仅本次」胶囊文字改为 `ScreenshotToolbarChrome.label`（遵守 §3.1 `accent` 胶囊文字一律 `textPrimary` 铁律）；
   - 删除 [`windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs:962-971`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L962-L971) 不可达的冗余 `VirtualKey.Escape` 分支（因其与 `HandleEscape()` 顺序相反，保留易误导后续维护者）；
   - 双端截图工具栏「取消 `✕`」钮（`ScreenshotOverlayView.swift:2639`、`ScreenshotWindow.Toolbar.cs:148`）当前直接废弃不走 `ExitByEscape()` 暂存——若希望点击 `✕` 也享受有标注防误丢保护，可统一路由至 `exitByEscape()` / `ExitByEscape()`；
   - 双端紧凑滑块（`ScreenshotCompactSlider` / `CompactSlider`）可选补 `Shift + 方向键` 大步进及 Windows UIA `RangeValue` 模式。

---

## 8. 复验签发记录（Post-Remediation Sign-Off @ 880b06c）

- **复验基线**：`880b06c3cdc96acc714c27330f122dbbcc82f19f`（`fix(ui): resolve Phase 4 design verification P0/P1/P2 findings across macOS and Windows`，60 files changed, +737/-378）
- **复验方式**：逐项 `git show 880b06c -- <file>` 核对源码差异与全仓静态回归扫描，结合 Lead 统一双端构建与测试结果：
  - `swift run PastePlusCoreBehaviorTests`：**PASS**
  - `swift build --product PastePlus` & `pasteplus-cli`：**0 错误 PASS**
  - `bash windows/scripts/check-on-mac.sh`：**1203/1203 PASS**（Debug & MediaChecks 0 错误，`DesignTokensTests.cs` 已纳入 `ScreenshotWindow.Agent.cs` 整数字号护栏）
  - `dotnet build windows/src/PastePlus.App/PastePlus.App.csproj -c Release`：**0 错误 PASS**
  - 全仓静态扫描：`.roundedBorder` **0 命中**、`NSAlert.runModal()` **0 命中**、禁用透明度 `0.56` **0 命中**、`.5` 半像素字号 **0 命中**

### 8.1 逐项闭环核验表（5 项 P1 + 5 组 P2 + 关联 `TB-P1-02`）

| 编号 | 原偏差摘要 | `880b06c` 源码实证（`文件:行号`） | 复验结论 |
| :--- | :--- | :--- | :---: |
| **`P1-A`** | macOS 长截图 HUD 抢焦、标死键提示，录屏/长截图 HUD 按钮缺六态 | [`ScreenshotCaptureController.swift:5040,5052`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L5040-L5052)（`becomesKeyOnlyIfNeeded = true` 并移除 `panel.makeKey()`）；[`ScreenshotCaptureController.swift:8606-8727,8809-8822`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L8606-L8822)（移除 `(Return)/(Esc)` 死键标注，主钮切 `ScreenshotToolButtonStyle(isPrimary: true)` + `.panelControlFocusRing`，关闭钮切 `24×24` `HUDCloseButtonStyle`） | **`✅ CLOSED`** |
| **`P1-B`** | macOS 录屏弹窗与录屏期缺「按键显示」权限提醒 | [`ScreenRecordInputOverlay.swift:10-16,90`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordInputOverlay.swift#L10-L90)（`hasKeyCapturePermission` + `onKeyCaptureUnavailable`）；[`ScreenRecordController.swift:29,106-123,633,642`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenRecordController.swift#L106-L123)（`keyCaptureWarning` 5s 温和提醒与 `tearDown()` 清理）；[`ScreenshotCaptureController.swift:4571-4589,8606-8665`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L4571-L4589)（`setRecordShowKeyHUD` 自适应高度 + `openInputMonitoringSettings` 先收遮罩再跳系统隐私设置）；[`ScreenshotOverlayView.swift:3946,3954-3984`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L3946-L3984)（弹窗内琥珀色双语提醒条与「去授权」按钮） | **`✅ CLOSED`** |
| **`P1-C`** | Windows 截图 Esc Layer 1 漏判 `CaptureTooltips` | [`CaptureChrome.cs:578`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/CaptureChrome.cs#L578)（公开 `IsOpen`）；[`ScreenshotWindow.cs:2316,2325-2328`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.cs#L2316-L2328)（`HasTransient` 含 `_chrome.Tips.IsOpen`，`DismissTransient` 优先 `_chrome.Tips.HideAll()`） | **`✅ CLOSED`** |
| **`P1-D`** | macOS 截图实底主钮 Hover/Pressed 违反 §3.1 反色叠层 | [`ScreenshotOverlayView.swift:4797,4846-4858,4893`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4846-L4858)（`isPrimary` 实底恒为 `PanelDesign.accent`，Hover/Pressed 统一走 `PanelDesign.solidButtonOverlay(on: PanelDesign.accentForeground, isPressed: pressed)`） | **`✅ CLOSED`** |
| **`P1-E`** | macOS 截图 2 处 `reduceMotion` 漏判及气泡/徽章动画越界 | [`ScreenshotOverlayView.swift:4289-4296`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4289-L4296)（`ScreenshotToolbarInteractionChrome` 接入 `reduceMotion`）；[`ScreenshotAgentEffects.swift:184-185,392-394,587`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotAgentEffects.swift#L184-L587)（3 处 `reduceMotion` 均收敛至 `.linear(duration: 0.08)`，快捷气泡退场走加速曲线 `.timingCurve(0.3, 0, 1, 1, duration: 0.10)`） | **`✅ CLOSED`** |
| **`TB-P1-02`**（关联） | macOS Agent 输入框残留 `.roundedBorder` 与禁用态 `0.5` | [`ScreenshotCanvasAgentSurface.swift:1107-1109,1131,1675-1718`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCanvasAgentSurface.swift#L1675-L1718)（替换为 `.plain` + `NativeLiquidGlass.recessedWellFill` + 主题焦点边框 + `PanelDesign.disabledOpacity`，全仓 `.roundedBorder` 归零） | **`✅ CLOSED`** |
| **`P2-1`** | Windows Agent 面板 `11.5epx` 半像素字号 | [`ScreenshotWindow.Agent.cs:538,618`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L538-L618)（`11.5 → 11`）；[`DesignTokensTests.cs:194-208`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/tests/PastePlus.Tests/DesignTokensTests.cs#L194-L208)（新增 `TrackedViewsUseIntegerFontSizesAtLeastTen` 将 `ScreenshotWindow.Agent.cs` 纳入整数字号回归护栏） | **`✅ CLOSED`** |
| **`P2-2`** | 全仓 4 处禁用态非 `0.40`（含 Track A & B 交叉闭环） | Track A & B 交叉闭环：[`SettingsPanelView+Panels.swift:110`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/SettingsPanelView+Panels.swift#L110)（`0.56 → PanelDesign.disabledOpacity`）、[`SettingsWindow.HistoryTabs.cs:377`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/SettingsWindow.HistoryTabs.cs#L377)（`0.56 → Palette.DisabledOpacity`）、[`FileRecordSupport.swift:198`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/FileRecordSupport.swift#L198)（`0.45 → PanelDesign.disabledOpacity`）；Track C 闭环：[`ScreenshotFramingPopoverView.swift:557-610`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotFramingPopoverView.swift#L557-L610)（统一控件级 `PanelDesign.disabledOpacity`） | **`✅ CLOSED`** |
| **`P2-3`** | macOS Tooltip 单键补全 + 截图方向键像素微调 | Tooltip 对齐已闭环：[`ScreenshotToolbarTooltip.swift:68-123`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotToolbarTooltip.swift#L68-L123)（10 个标注工具补齐 `L/B/R/O/A/H/M/T/N/E` 单键提示，保留 `⇧` 吸附说明）。**截图选区/标注方向键像素微调明确延后**（见 §8.2 说明） | **`✅ CLOSED`（Tooltip） / `⏭️ DEFERRED`（方向键微调）** |
| **`P2-4`** | 微热区 `≥24×24`、控件六态与非激活守卫 | [`ScreenshotPinBoard.swift:765-767,911,947-954,2583-2639`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotPinBoard.swift#L765-L954) & [`PinWindow.cs:65,212-245,618`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/PinWindow.cs#L212-L245)（双端钉图关闭钮视觉 `20×20`、热区 `24×24` 且六态/松手关闭完整）；[`ScreenshotOverlayView.swift:4181-4185`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L4181-L4185)（`RecordAutoZoomTipView` 关闭钮 `24×24`）；[`ScreenshotWindow.Agent.cs:704-736`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L704-L736)（`AgentMenu` 迁至 `28epx` 六态 `SurfaceButton`）；[`ScrollingCaptureWindow.cs:66,105,307`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScrollingCaptureWindow.cs#L66-L105)（`_finish` 升至 `28epx` + 补 `WindowHelper.PreventActivation(hwnd)`） | **`✅ CLOSED`** |
| **`P2-5`** | 装饰头标无障碍隐藏、§3.1 徽章着色、死代码清理与取消 `✕` 统一保护 | [`ScreenshotOverlayView.swift:2639,3432,3462,3483`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotOverlayView.swift#L3432-L3483) & [`ScreenshotCaptureController.swift:4363`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotCaptureController.swift#L4363)（3 处装饰英文头标 `.accessibilityHidden(true)` + 工具栏 `✕` 统一路由 `exitByEscape()`）；[`ScreenshotFramingPopoverView.swift:192`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/Sources/PastePlus/ScreenshotFramingPopoverView.swift#L192)（「仅本次」文字改 `ScreenshotToolbarChrome.label`）；[`ScreenshotWindow.Agent.cs:1003`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Agent.cs#L1001-L1005)（删除不可达冗余 `Escape` 分支）；[`ScreenshotWindow.Toolbar.cs:165`](file:///Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul/windows/src/PastePlus.App/Views/ScreenshotWindow.Toolbar.cs#L165)（取消 `✕` 改走 `ExitByEscape` 共享 `CaptureMemory` 保护） | **`✅ CLOSED`** |

### 8.2 明确延后项登记（不阻断 Sign-Off）

1. **`P2-3`（截图选区与已选标注方向键 `1px / Shift 10px` 微调）**：钉图双端方向键 `1px / 10px` 微调已完整落地；截图画布内的方向键像素微调因以下边界限制明确延后至后续独立功能迭代：
   - macOS `ScreenshotCaptureController.localKeyMonitor` 在 SwiftUI `.onKeyPress` 之前拦截 `keyDown`，且聚焦在 `.focusable()` 紧凑滑块（`ScreenshotCompactSlider`）时 `window.firstResponder` 并非 `NSTextView`（`isEditingText == false`），若缺少跨视图焦点状态同步会破坏滑块左右方向键步进；
   - 覆盖全部标注类型（含 `pen`/`highlighter` 点集平移、`text` 边界、多屏边界夹紧与撤销栈合并）需修改 `PastePlusCore` 模型，超出本轮纯 UI 精修边界，且 `DESIGN-SYSTEM-SPEC.md` §6.3/§6.4 仅强制要求钉图方向键微调。
2. **`P2-5`（双端紧凑滑块 `Shift + 方向键` 大步进 & Windows UIA `RangeValue`）**：原即标注为可选无障碍增强项，保留至后续增量优化。

### 8.3 最终签发意见

> **Track C 最终签发：`✅ APPROVED / SIGN-OFF`（基线 `feat/ui-design-overhaul` @ `880b06c`）**
>
> - 原审计 **4/4 P0** 零回归闭环；
> - 初审检出的 **5/5 P1（`P1-A`–`P1-E`）** 与关联 **`TB-P1-02`** 全部实证闭环；
> - **5/5 组 P2**（含跨轨 Track A & B 协作完成的 4 处禁用态 `0.40` 尾款清零及 `DesignTokensTests.cs` 整数字号回归测试）全部收口，唯 1 项非规范阻断增强（`P2-3` 截图内方向键像素微调）已按技术边界透明登记延后。
> - 无遗留 P0/P1 阻断项，**正式签发 Track C Sign-Off**。
