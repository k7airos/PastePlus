# 03 · 截图、录屏、钉图与全应用交互评审（Opus）

- 评审人：`opus-56`（`interaction-critic`），Phase 1 只读评审，未改业务源码
- 基线：`feat/ui-design-overhaul` @ `68ca3b6`（工作区：`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`）
- 范围：
  - 截图 / 标注 / 套壳 / Agent 画布 / 钉图 / 长截图 / 录屏全链路（macOS 9 文件 + Windows `ScreenshotWindow*.cs` / `CaptureChrome.cs` / `PinWindow.cs` / `RecordingWindow.cs` / `ScrollingCaptureWindow.cs`）
  - 全应用跨界面交互状态机、键盘/焦点、Esc 分层退出、拖拽与落点、动效与减弱动态效果、无障碍对比度与中英双语边界（macOS 10 文件 + Windows 7 文件）
  - 实景截图佐证：`docs/assets/preview-capture.png`、`docs/assets/preview-recording.png`

**证据等级。** 结论来自逐文件读源码、按 WCAG 相对亮度公式实算 9 套配色对比度，以及逐像素审视两张实景截图；未在双端实机运行。需实机验证系统事件顺序的条目标注「待实机」。两张实景图早于部分新功能（如 AI 按钮），仅用于佐证当前源码中依然存在的结构与视觉问题。

**路径约定。** `mac/` = `Sources/PastePlus/`，`win/` = `windows/src/PastePlus.App/Views/`。

---

## 0. 核心结论摘要

1. **4 处 P0 级丢数据或打断输入缺陷，须先于视觉重构修复：**
   - **录屏中按 Esc 直接静默删录像**：macOS 与 Windows 均无二次确认，导出阶段（macOS）按 Esc 同样直接丢弃。
   - **macOS 录屏保存框点「取消」即删录像**：直接触发 `tearDown()` 删除临时文件；Windows 同一步会保留文件并显示「未保存 · 点“保存”重新选择位置」，双端语义相反。
   - **Windows 截图按 Esc 永久丢失全部标注**：Windows 仅在复制/保存/钉图完成时写入 `CaptureMemory`，按 Esc 直接 `_finish()` 且不落盘（而同窗口右键在有标注时却会拦截退出）。
   - **macOS 历史面板中文输入法组词时按键被抢**：搜索框拼音组词期间按 Esc、方向键、Tab 未检查 `hasMarkedText`，导致取消候选词变清空/关窗、选词变切卡片（菜单栏托盘已正确防护）。
2. **截图工具栏与浮层控件交互六态严重残缺：**
   - 双端截图主工具栏按钮均**无 Hover 态、无键盘 Focus 环**（Windows `CaptureButton` 注释写有悬停，代码实际未监听 `PointerEntered`）；选中态下按压无反馈；「复制」常驻选中强调色，导致实景图中出现**最多 3 个实心蓝圆同时亮起**（当前工具 + 录屏弹窗 + 复制）。
3. **点击热区与字号击穿平台无障碍下限：**
   - macOS 截图第二行标签与数值仅 **8pt**（低于 Apple HIG 10pt 底线），色板热区仅 **9×9pt**（低于 HIG 20×20pt 与 WCAG 2.2 AA 24×24px），AI 工作徽章停止钮仅 **15×15pt**，设置帮助钮 **18×18pt**，长截图取消钮 **22×22epx**。
4. **9 套配色中有 3 套主按钮文字对比度未达 AA 4.5:1，6 套选中描边未达 3:1：**
   - 白字压强调色：绯樱 `sakura` **3.17:1**、亮玻璃 `glassLight` **3.65:1**、暗玻璃 `glassDark` **2.67:1**；选中描边 `accent@0.54` 在 6 套配色中仅 **1.86:1–2.75:1**；单色选区框在浅底网页上最低仅 **1.13:1–2.31:1**。
5. **非激活浮条（录屏 / 长截图）键盘契约失真 & 双语硬编码截断：**
   - Windows 录屏与长截图浮条均以 `activateWindow: false` 显示（不抢焦点），但界面与 Tooltip 承诺的 `Space` / `Enter` / `Esc` 仅绑定在窗口 `KeyDown` 上，未点击浮条前全部失效；固定 `380epx` / `360epx` 宽度在英文提示下必裁切。
6. **「减弱动态效果」整体覆盖良好，主要盲区在 Windows 静态缓存开关：**
   - `Motion.cs`、`PinWindow.cs`、`ScreenshotWindow.cs`、`PanelControls.cs`、`HistoryWindow.Clothesline.cs` 在启动或建窗时只读一次 `AnimationsEnabled`，运行中切换系统开关不生效；另有 4 处淡入淡出漏判开关。

---

## 1. 外部大厂规范量化速查表

### 1.1 状态层（State Layers）与空间网格（Spatial Grid）

| 规范维度 | Hover | Focus | Pressed | Dragged | Disabled | 空间网格基准 | 出处 |
|---|---:|---:|---:|---:|---|---|---|
| **M3 Token v0.192** | `8%` | `12%` | `12%` | `16%` | 内容 `38%` / 容器 `12%` | **8dp 主网格**（`space100 = 8dp`，容器/边距/栏高按 8dp 递增）；**4dp 微网格**（紧凑内边距、图标与文字对齐、工具条组内间距） | [S1][S3b] |
| **M3 Token v6.1（Flutter 同步版）** | `8%` | **`10%`** | **`10%`** | `16%` | 内容 `38%` / 容器 `12%` | 同上（桌面紧凑区允许 4dp 子刻度，触控热区仍锁 48×48dp） | [S2][S8] |
| **PastePlus 现状** | 面板用实色 `BgHover` + 描边 `48%`；截图工具栏**无 Hover** | 截图与面板自定义按钮**均无焦点环** | `14%–28%` 不等；已选中按钮**无按压态** | 原位卡片 `opacity 0.35`（mac/win） | `0.42 / 0.45 / 0.50 / 0.56` 四档混用 | 面板大体遵循 4/8，但截图工具栏出现 `3 / 5 / 7 / 9 / 11 / 13 / 15` 大量非网格散值 | 见 §2、§3 |

> 注：M3 两代公开 token 的 Focus/Pressed 由 12% 下调为 10%；桌面小尺寸工具按钮上 10% 按压反馈偏弱，本文 §4.1 采用 **Hover 8% 叠加 + Pressed 20%（未选中）/ 12%（已选中或实底）** 的混合配方。

### 1.2 动效时长与缓动曲线（Motion Easing & Duration）

| 规范体系 | Token / 档位 | 具体数值 | 曲线控制点 / 规则 | 出处 |
|---|---|---|---|---|
| **Material Design 3** | `short1–4` | `50 / 100 / 150 / 200 ms` | 微交互（开关、按压、悬停、小气泡淡出） | [S3] |
| **Material Design 3** | `medium1–4` | `250 / 300 / 350 / 400 ms` | 面板展开、卡片位移、弹层容器过渡 | [S3] |
| **Material Design 3** | `long1–4` | `450 / 500 / 550 / 600 ms` | 大画布转场（桌面高频工具一般不用） | [S3] |
| **Material Design 3** | `standard` | `(0.2, 0, 0, 1)` | 屏内状态切换、选中滑块移动 | [S3] |
| **Material Design 3** | 入场 `decelerate` | Standard `(0, 0, 0, 1)`<br>Emphasized `(0.05, 0.7, 0.1, 1)` | 元素进入屏幕：初速快、柔和减速落位 | [S3] |
| **Material Design 3** | 退场 `accelerate` | Standard `(0.3, 0, 1, 1)`<br>Emphasized `(0.3, 0, 0.8, 0.15)` | 元素离开屏幕：快速加速离场，不拖泥带水 | [S3] |
| **Material Design 3** | **入场 vs 退场比例** | 淡入 `150ms` / 淡出 `75ms`（**0.50**）<br>容器入 `300ms` / 出 `250ms`（**0.83**） | 退场时长恒为入场的 **0.50–0.83×** | [S4] |
| **Microsoft WinUI 3** | `Faster / Fast / Normal` | `83 ms / 167 ms / 250 ms` | 入场减速 `(0, 0, 0, 1)`，退场加速 `(1, 0, 1, 1)` | [S5] |
| **Apple HIG (macOS)** | 高频工具与 Reduce Motion | 桌面高频动作避免慢动画；开启 Reduce Motion 时禁用位移/缩放/弹跳，改用短淡入淡出或直达终态 | 跟手拖拽允许保留，松手惯性与弹簧回弹须关闭 | [S6] |

### 1.3 无障碍对比度、最小点击热区与焦点（WCAG 2.2 + 平台基线）

| 规范条目 | 等级 / 平台 | 量化硬指标 | 出处 |
|---|---|---|---|
| **WCAG 1.4.3 / 1.4.6** | AA / AAA | 常规文本对比度 **≥ 4.5:1**（AA）/ **≥ 7.0:1**（AAA）；大号文本（≥18pt 或 ≥14pt Bold）**≥ 3.0:1** / **4.5:1** | [S7] |
| **WCAG 1.4.11** | AA | 非文本 UI 控件边界、选中/聚焦/悬停关键状态指示、图形语义对象对比度 **≥ 3.0:1**（禁用态豁免） | [S7] |
| **WCAG 2.5.8** | AA（WCAG 2.2 新增） | 指针点击目标 **≥ 24×24 CSS px**（或小目标中心满足直径 24px 圆互不相交的间距豁免） | [S7] |
| **WCAG 2.4.7 / 2.4.13** | AA / AAA（2.2 新增） | 键盘焦点必须可见（AA）；焦点环面积 ≥ 控件周长×2px 且聚焦前后对比度变化 **≥ 3.0:1**（AAA） | [S7] |
| **WCAG 2.5.2** | **A（基础红线）** | 指针取消：**不在 `Down` 按下瞬间执行不可逆动作**；必须在 `Up` 抬起触发，且移出目标松手可取消 | [S7] |
| **WCAG 1.4.13** | AA | 悬停/聚焦触发的浮层（Tooltip/快捷气泡）须满足：**可按 Esc 关闭（不误关宿主）、指针可移入、不无故闪退** | [S7] |
| **M3 / Android 触控** | 触控基线 | 最小触控热区 **48×48dp**；标准图标按钮视觉状态层 `40×40dp`、图标 `24dp` | [S1][S8] |
| **Apple HIG (macOS)** | 桌面指针基线 | 标准控件高度 `28pt`，**绝对最小点击热区 `20×20pt`**；正文默认 `13pt`，**绝对最小字号 `10pt`** | [S6] |
| **Windows Fluent 2** | 桌面指针 / 触控 | 桌面紧凑按钮 `28–32epx`；触控入口约 `7.5mm`（**40×40epx** @ 135 PPI）；WinUI 系统焦点框为 **外 2px + 内 1px 双色框** | [S9] |

### 1.4 桌面浮层、画布工具栏、钉图与 Esc 分层基准

| 对标产品 / 规范 | 核心交互机制与量化特征 | 对 PastePlus 的直接启示 | 出处 |
|---|---|---|---|
| **Figma UI3** | 主工具栏收拢在底部单轨；早期把导航与属性面板做成全悬浮后因遮挡画布在迭代中改回固定侧栏；`⇧\` 最小化 UI；次级属性仅在激活对应工具或选中标注对象时按需浮现 | 主工具条保持单行清晰分组；密集二级参数（尤其画布全局圆角/内边距/阴影）不应与单工具笔触挤在同一窄条 | [S10] |
| **CleanShot X** | **钉图**：滚轮缩放、透明度调节、方向键微调位置、锁定点击穿透、鼠标中键一键关闭、一键关闭全部；**录屏**：官方更新日志明确将「按 ESC 意外停止录制」作为 Bug 修复移除 | 钉图必须补齐方向键 1px/10px 微调与中键关闭；**录制进行中按 Esc 绝不能直接丢弃或静默停录** | [S11] |
| **Shottr** | 框选拖拽中按 Esc 仅取消本次框选；编辑器内按 Esc 行为可配置（安全复制/保存退出，避免白画标注）；长截图采集中按 Esc 停止采集 | 有标注时按 Esc 必须走「自动存入截图记忆 + 明确可恢复提示」或保护确认，绝不能静默销毁标注 | [S12] |
| **Radix UI Tooltip** | 首次悬停延迟默认 **`700ms`**（桌面工具常用 `500ms`），离开后 **`300ms` 宽限期内**滑向相邻按钮免等待立即切换 | PastePlus 主工具栏已实现 `550ms` 首显 + 相邻快切，但 AI 快捷气泡 `0ms` 秒弹极易误触，须加 `250ms` 门槛 | [S13] |
| **Windows / Apple 提示与 Esc** | Windows Esc 规范：**每次按键只关闭最顶层瞬态 UI**，不越级关闭宿主面板；Apple Tooltip 文案 ≤ 60–75 字符且不重复无意义前缀，定位须避让指针与选区 | 全应用须建立统一的 10 层 Esc 退出栈（§4.5），首层永远礼让输入法 `hasMarkedText` | [S6][S9][S14] |

> **资料边界声明。** `resources.arc.net` 返回 HTTP 403，本文不编造任何 Arc 数值；Figma / CleanShot X / Shottr 官方文档未公开工具栏内部像素间距，表中仅引用其官方博客、知识库与更新日志可核实的交互机制；M3 数值取自 Google 官方 `material-web` / `flutter` token 源文件。

### 1.5 规范出处索引

- `[S1]` `material-components/material-web`：`tokens/versions/v0_192/_md-sys-state.scss`、`_md-comp-filled-button.scss`、`_md-comp-icon-button.scss`
- `[S2]` `flutter/flutter`：`dev/tools/gen_defaults/data/state.json`（M3 token `v6_1_0`，commit `c83f80b2`）
- `[S3]` `material-components/material-web`：`tokens/versions/v0_192/_md-sys-motion.scss`；`[S3b]` Material Design 3 Layout — Spacing & 8dp/4dp Baseline Grid (`m3.material.io/foundations/layout/applying-layout`)
- `[S4]` `material-components/material-components-android`：`docs/theming/Motion.md`
- `[S5]` Microsoft Learn：<https://learn.microsoft.com/windows/apps/design/motion/timing-and-easing>
- `[S6]` Apple Human Interface Guidelines：<https://developer.apple.com/design/human-interface-guidelines>（Accessibility / Typography / Motion / Toolbars / Offering help）
- `[S7]` W3C WCAG 2.2 Understanding Docs：<https://www.w3.org/WAI/WCAG22/Understanding/>（1.4.3, 1.4.6, 1.4.11, 1.4.13, 2.4.7, 2.4.13, 2.5.2, 2.5.8）
- `[S8]` Android Compose Accessibility Defaults：<https://developer.android.com/develop/ui/compose/accessibility/api-defaults>
- `[S9]` Microsoft Learn：`guidelines-for-targeting`、`guidelines-for-visualfeedback`
- `[S10]` Figma Blog：<https://www.figma.com/blog/our-approach-to-designing-ui3/>；Figma Help Center `23954856027159`
- `[S11]` CleanShot X：<https://cleanshot.com/features>、<https://cleanshot.com/changelog>
- `[S12]` Shottr Knowledge Base：<https://shottr.cc/kb/startguide>、<https://shottr.cc/kb/scrollingcapture>
- `[S13]` Radix Primitives Tooltip：<https://www.radix-ui.com/primitives/docs/components/tooltip>
- `[S14]` Microsoft Learn：`keyboard-interactions`（Escape key dismissal hierarchy）

---

## 2. 实景截图与全量状态机盘点

### 2.1 实景截图逐像素诊断（`preview-capture.png` & `preview-recording.png`）

| 实景图 | 画面实测现象 | 对应源码根因 |
|---|---|---|
| **`preview-capture.png`** | ① **双实心蓝圆语义冲突**：主工具栏上「箭头工具 `↗`」（持续激活模式）与「复制 `📋`」（一次性提交主操作）完全同色同形，一眼分不清当前处于什么状态；<br>② **右半区 9 钮无分隔连成一串**：从撤销 `↶` 到取消 `✕` 连续 9 个圆形按钮无任何分割线（现代码扩至 11 个），且放弃钮 `✕` 紧贴主提交钮 `📋` 仅隔 `5pt`，极易误点；<br>③ **第二行微型控件过载**：`Width 5`、`Curve`、`①`、`Color` 7 颗微型色点与右侧画布全局参数 `Radius`、`Pad`、`Shadow` 强塞进同一条 `24pt` 高窄带，标签仅 `8pt`、轨道 `2pt`、色点 `9pt`；<br>④ **选区单色细框靠白卡边缘发虚**：浅灰衬底与白色圆角卡片旁，单色蓝紫选区框与微型白点手柄缺乏双色描边衬底。 | `mac/ScreenshotOverlayView.swift:2385-2540`、`:2527`、`:2828-3083`、`:435-445`、`:4760-4805` |
| **`preview-recording.png`** | ① **三颗实心蓝圆同时亮起**：打开区域录屏面板时，`↗`（箭头）+ `📹`（录屏）+ `📋`（复制）三个实心蓝圆并存，且底部仍在展示箭头的 `Width / Curve / Color` 二级条；<br>② **双列开关呈锯齿阶梯错位**：`Region Recording` 弹窗内 `Cursor / Key HUD / System Audio / Auto Zoom` 与右列 `Click FX / 3-2-1 / Mic` 的胶囊开关紧贴各自文字末尾，因未加 `Spacer()` 导致 7 个开关停在 7 个不同 X 坐标上，视觉杂乱；<br>③ **英文硬缩写与硬编码圆角底色**：左侧 `48pt` 固定标签列逼出 `"Sens."` 与 `"3-2-1"` 生硬缩写；弹窗外壳硬编码 `RoundedRectangle(cornerRadius: 12)` 与暗色 RGB 值，脱离主题几何。 | `mac/ScreenshotOverlayView.swift:2459`、`:2527`、`:3958-4101`（尤其 `:4082-4093` `recordToggle` 缺 `Spacer`） |

### 2.2 全应用核心控件六态矩阵（macOS + Windows 双端对照）

符号：`✅` 完整　`⚠️` 有缺陷/不一致　`❌` 缺失　`—` 不适用

| 组件 | Hover | Press | Selected | Focus | Disabled | Loading | 源码位置 |
|---|:-:|:-:|:-:|:-:|:-:|:-:|---|
| mac 截图主工具按钮 | ❌ | ⚠️ 选中时无反馈 | ⚠️ 与主操作 `复制` 同色 | ❌ | ⚠️ `0.45` | ❌ | `mac/ScreenshotOverlayView.swift:4760-4810` |
| mac 截图二级选项胶囊 | ❌ | ⚠️ 选中时无反馈 | ✅ | ❌ | ⚠️ `0.45` | — | `mac/ScreenshotOverlayView.swift:4825-4873` |
| mac 截图色板圆点 | ❌ | ❌ | ⚠️ 仅 `1pt` 细环 | ❌ | — | — | `mac/ScreenshotOverlayView.swift:3064-3083` |
| mac 截图紧凑滑块 / 开关 | ❌ | ❌ | ✅（开关） | ❌ | ❌ | — | `mac/ScreenshotOverlayView.swift:4581-4618`、`:4702-4737` |
| mac 套壳弹窗背景/顶栏卡 | ❌ | ❌ | ⚠️ 无选中朗读 trait | ❌ | — | — | `mac/ScreenshotFramingPopoverView.swift:242-299`、`:317-389` |
| mac AI 快捷气泡按钮 | ✅ | ❌ | — | ❌ | ⚠️ `0.50` | — | `mac/ScreenshotAgentEffects.swift:198`、`:243-295` |
| mac AI 工作徽章 & 顶栏钮 | ❌ | ❌ | — | ❌ | — | ✅（徽章环） | `mac/ScreenshotAgentEffects.swift:473-536`；`mac/ScreenshotCanvasAgentSurface.swift:1171-1193` |
| mac 长截图 / 录屏 HUD 按钮 | ❌ | ❌ | — | ❌ | — | ⚠️ 仅改文案/环 | `mac/ScreenshotCaptureController.swift:8195-8225`、`:8297-8318` |
| mac 通用图标按钮 `IconOnly` | ⚠️ 禁用仍触发 | ✅ 缩 `0.92` | — | ❌ | ✅ `0.42` | — | `mac/PanelDesign.swift:2977-3019` |
| mac 胶囊操作按钮 `CapsuleAction` | ❌ | ✅ `0.82` + 缩 `0.975` | — | ❌ | ✅ `0.42` | ❌ | `mac/PanelDesign.swift:2864-2920` |
| mac 筛选胶囊 / 分段选择器 | ✅（筛选） / ❌（分段） | ❌ | ✅ | ❌ | — | — | `mac/PanelComponents.swift:57-127`、`:1239-1324` |
| mac 粗野开关 `BrutalToggle` | ❌ | ❌ | ✅ | ❌ | ✅ `0.42` | — | `mac/PanelComponents.swift:379-413` |
| mac 快捷键录入框 | ✅ | ✅ | ✅ 录入态 | ❌（显式关系统环） | ⚠️ `0.45` | — | `mac/KeyboardHandlingView.swift:134` |
| win 截图按钮 `CaptureButton` | ❌（注释与代码不符） | ⚠️ 选中无反馈、禁用仍置 `_pressed` | ⚠️ 与主操作 `复制` 同色 | ❌ | ⚠️ `0.45` | ❌ | `win/CaptureChrome.cs:219-284` |
| win 截图互斥胶囊 `ChoiceGroup` | ❌ | ❌ | ✅ | ❌ | ⚠️ 整组 `0.45` / 单项 `0.42` | — | `win/CaptureChrome.cs:403-477` |
| win 截图紧凑滑块 / 开关 | ❌ | ❌ | ✅（开关） | ❌ | — | — | `win/CaptureChrome.cs:298-399` |
| win 长截图 / 录屏 HUD 按钮 | ❌ | ❌ | — | ❌ | — | ⚠️ 隐藏按钮 | `win/ScrollingCaptureWindow.cs:58-73`；`win/RecordingWindow.cs:96-123` |
| win 通用图标按钮 `IconButton` | ✅ | ⚠️ 无 `0.92` 缩放（违背 `DESIGN.md:254`） | — | ❌ | — | — | `win/PanelControls.cs:311-338` |
| win 胶囊操作按钮 `ActionPill` | ✅ | ✅ | — | ❌ | ✅ `0.42` | ❌ | `win/PanelControls.cs:479-533` |
| win 筛选胶囊 `FilterPill` | ✅ | ❌ | ✅ | ❌ | — | — | `win/PanelControls.cs:376-426` |
| win 分段选择器 `Segmented` | ⚠️ 仅变字色 | ❌ | ✅ | ❌ | — | — | `win/PanelControls.cs:730-913` |

**系统性根因。** Windows 大量自定义控件直接用 `Border` + `Tapped` 拼装（非 `Button` 子类且未设 `IsTabStop = true`），天生拿不到 Tab 焦点、系统焦点框和 UIA `Button` 控制角色；macOS 自定义 `ButtonStyle` 均未订阅 `@Environment(\.isFocused)` 绘制键盘焦点环。

### 2.3 指派范围 26 个核心文件逐一核对台账

| 端 | 文件 | 核对结论与关联问题编号 |
|---|---|---|
| macOS | `ScreenshotOverlayView.swift` | 发现主工具栏分组/选中冲突/无悬停焦点、第二行 8pt 与 9×9pt 色板、录屏弹窗开关锯齿错位、选区单色框等（P1-13~20, P1-25, P1-28, P1-29, P2-2, P2-5, P2-11） |
| macOS | `ScreenshotFramingPopoverView.swift` | 背景与窗口顶栏卡片缺 Hover 和选中无障碍 trait，保存反馈硬编码 `Color.green`，关闭钮 20×20 无悬停（P2-9, P2-10） |
| macOS | `ScreenshotCanvasAgentSurface.swift` | 清空对话 20×20 紧挨关闭且无确认/撤销，面板内图标用 `.help()` 被遮罩挡住（P1-19, P1-21） |
| macOS | `ScreenshotToolbarTooltip.swift` | 自绘浮层解决 `.screenSaver` 遮挡（`550ms` 首显 / 相邻快切架构优秀），但仅覆盖第一行、不支持键盘焦点触发、文案重复控件名（P1-19, P2-14） |
| macOS | `ScreenshotPinBoard.swift` | 滚轮缩放已正确适配 `reduceMotion`（`:1300`），但缺方向键 1px/10px 移动、中键关闭与 `⌘C`/`⌘W`，HUD 停留 `1900ms` 与 Win 不一致（P1-12, P2-15） |
| macOS | `ScreenshotAgentEffects.swift` | 光晕动画正确响应 `reduceMotion`（`:341`）；但 AI 按钮 `0ms` 秒弹快捷气泡易误触，工作徽章停止钮仅 `15×15pt` 且用被遮挡的 `.help()`（P1-16, P1-19, P2-16） |
| macOS | `ScrollingCaptureSession.swift` | 窄带配准 + 固定底栏剥离 + 滚太快断层保护架构扎实；对应的 `ScrollingCaptureHUDView`（`ScreenshotCaptureController.swift:8266-8338`）按钮无 Hover/Press/Focus，取消钮 `22×22pt`（P1-30） |
| macOS | `ScreenRecordController.swift` | **两项 P0**：录制/导出按 Esc 直接删文件（P0-1），保存面板点取消直接 `tearDown()` 删文件（P0-2）；开录抢键盘导致首键空格即停录（P1-9） |
| macOS | `ScreenRecordInputOverlay.swift` | 全局鼠标脉冲与按键胶囊线程安全；但权限缺失标记 `keyCaptureAvailable = false` 从未被界面读取提示用户（P2-8） |
| macOS | `KeyboardHandlingView.swift` | 本地事件监听器早于输入法拦截按键（触发 P0-4）；快捷键录入框 `focusRingType = .none` 却无自定义焦点环（P1-5） |
| macOS | `PanelEventRouting.swift` | `accepts`、`hasMarkedText`、`isOverTextInput` 三个路由守卫实现正确，问题出在 `HistoryPanelViewModel` 与 `TodoPanelView` 未统一调用 `hasMarkedText`（P0-4, P1-6） |
| macOS | `FloatingPanelController.swift` | 抽屉滑入 `160ms` / 滑出 `125ms` 比例合理且已判断 `reduceMotion`（降级为淡入），但退场复用了入场减速曲线 `(0.32, 0.72, 0, 1)`（P2-6） |
| macOS | `MenuBarDropdownController.swift` | `hide` 已判断 `reduceMotion`（`100ms` `.easeIn`），失焦防抖与收藏夹气泡保活严谨；惟 `cornerRadiusOverride: 10` 写死未随像素/粗野主题归零（P2-17） |
| macOS | `ClotheslineDragController.swift` | 基于 `CGWindowList` 跳过自身 `.floating` 层 + AX 兜底的目标应用解析逻辑清晰稳健 |
| macOS | `ClotheslineDragSourceView.swift` | AppKit `NSDraggingSession` + 液态玻璃分层快照 + 离窗自动缩至 `120pt` 避让光标 + 拖拽中 Esc 透传取消机制完备 |
| macOS | `RecordDrag.swift` | `takesEscape` 0.6s 冷却防误关面板、`flyBack` 尊重 `reduceMotion` 体验好；惟 `isLifted` 透明度过渡（`:260`）漏判 `reduceMotion`（P2-5） |
| macOS | `PanelPresentation.swift` | 双语类型名、字符计数与相对时间本地化完整；`headerHeight = 55` 与历史顶栏存在分化（已由 Neon 统筹顶栏高度） |
| macOS | `PanelDesign.swift` | 3 套配色强调色白字对比度不足、次要字悬停对比度下降、`IconOnly` 禁用仍响应悬停、按钮缺焦点环、选中框 `2pt` 与 Win 分叉（P1-5, P1-22, P1-23, P2-1, P2-13） |
| macOS | `PanelComponents.swift` | `BrutalToggleStyle` 丢失 Switch 无障碍角色与悬停/焦点态，`SettingsHelpButton` 仅 `18×18pt`，搜索清空/横幅关闭钮仅 `12pt` 无热区扩展，`SettingsRow` 禁用 `0.56` 不统一（P1-16, P2-2, P2-18） |
| Windows | `ScreenshotWindow*.cs` | **P0-3** 按 Esc 丢全部标注且不进 `CaptureMemory`；复制常驻选中色；选区单色框；录屏子面板英文 `"Sens."` 缩写；AI 清空无确认（P0-3, P1-13, P1-21, P1-25, P1-28, P2-3, P2-4） |
| Windows | `CaptureChrome.cs` | `CaptureButton` 无悬停、无 Tab 焦点（违背 `DESIGN.md:246`）、选中无按压反馈；`CompactSlider` `14epx` 高且无键盘支持；禁用透明度 `0.42/0.45` 混用（P1-4, P1-17, P1-18, P2-2） |
| Windows | `PinWindow.cs` | 关闭钮在 `PointerPressed` 按下瞬间关窗（违背 WCAG 2.5.2 Level A）；无方向键微调与中键关闭；动画开关静态缓存；提示 `1200ms` 与 mac 不一致（P1-11, P1-12, P2-3, P2-15） |
| Windows | `RecordingWindow.cs` | **P0-1** 按 Esc 直接删录像；浮条不激活导致提示的 `Space`/`Esc` 实为死键；固定 `380epx` 宽裁切英文找回提示（P0-1, P1-8, P1-26） |
| Windows | `ScrollingCaptureWindow.cs` | 浮条同样 `activateWindow: false` 导致提示的 `Enter`/`Esc` 失灵；固定 `360epx` 宽裁切 68 字符英文默认提示；按钮无悬停/按压/焦点且取消钮仅 `22×22epx`（P1-30） |
| Windows | `Motion.cs` / `WindowSlide.cs` | `Motion.IsEnabled` 静态只读缓存一次（P2-3）；`WindowSlide.cs` 实时读取正确但进出共用同一减速曲线（P2-6） |
| Windows | `PanelControls.cs` / `WindowChrome.cs` | `FilterPill`/`SegmentedControl`/`ActionPill`/`IconButton` 均为 `Border` 无 Tab 焦点，`IconButton` 按下无 `0.92` 缩放，选中 `14%` 底+`54%` 边在 6 套配色不足 3:1（P1-24, P2-3）；`WindowChrome.cs` 23H2 降级稳健 |
| Windows | `HistoryWindow.Drag.cs` / `TrayWindow.Drag.cs` / `DESIGN.md` | 拖拽 `ScalarTransition` 漏判动画开关（P2-4）；托盘拖拽缺结果反馈（P2-7）；`DESIGN.md` 与实际 `CaptureButton` 焦点及 9 配色现状脱节（P1-4, P2-13） |

---

## 3. 问题清单（按严重度分级）

等级定义：**P0** 静默丢失用户创作数据或阻断基础输入；**P1** 显著损害任务完成、可读性、键盘可达性或跨端一致性；**P2** 状态细节一致性与交互打磨。

### 3.1 P0：数据丢失与输入阻断

| 编号 | 精确位置 | 现状数值 / 行为 | 用户体验影响 |
|---|---|---|---|
| **P0-1** | `mac/ScreenRecordController.swift:234-238`, `:245-249`, `:211-213`, `:411-432`<br>`win/RecordingWindow.cs:138`, `:414-426` | 录制进行中按 `Esc` 直接调用 `cancelRecording()` / `Discard()` 删除临时录像文件，**无任何确认也不可恢复**；macOS 在 `.exporting` 导出合成阶段按 `Esc`（`:245-249`）同样直接销毁成果 | `Esc` 是桌面用户关闭弹窗/输入法最高频误触键（CleanShot X 曾专门发版移除 Esc 停录），数分钟录屏一键灰飞烟灭 |
| **P0-2** | `mac/ScreenRecordController.swift:718-720`, `:426` | 录制完成后弹出 `NSSavePanel`，用户点「取消」（或按 Esc 关保存框）时，`guard response == .OK` 失败直接执行 `self.tearDown()` 删除已录好的视频文件 | 用户常因想确认目录或改用剪贴板而点取消；Windows 同一步会保留文件并切换为「未保存 · 点“保存”重新选择位置」（`win/RecordingWindow.cs:367-371`），macOS 却直接毁档 |
| **P0-3** | `win/ScreenshotWindow.cs:2239`, `:2588-2598`, `:612` | Windows 截图标注阶段按 `Esc` 直接 `_finish()` 退出；而 `QueueMemorySave` 仅在复制/保存/钉图成功时调用，Esc 路径**完全不保存标注**。同文件右键退出在 `_document.Annotations.Count == 0` 时才放行（`:612`） | 用户画完多处标注后误碰 Esc（本想取消当前工具或选中的框），标注永久丢失无法找回，且同一窗口 Esc 与右键规则自相矛盾 |
| **P0-4** | `mac/HistoryPanelViewModel.swift:875-906`<br>调用链：`mac/HistoryPanelView.swift:672`、`mac/ClotheslineHistoryPanelView.swift:861`、`mac/KeyboardHandlingView.swift:65` | `NSEvent.addLocalMonitorForEvents` 先于系统输入法收到 `keyDown`；回车（`:837`）与收藏快捷键（`:908`）检查了 `!hasMarkedText`，但 **Esc（`:875`）、Tab（`:885`）和方向键（`:896`）均未检查 `PanelEventRouting.hasMarkedText`** | 在搜索框用中文输入法拼音组词时，按 Esc 取消拼音会直接清空搜索词甚至关面板，按上下左右选重码会变成切换底下卡片（托盘 `mac/MenuBarDropdownView.swift:386` 已做全局守卫）。待实机确认 |

### 3.2 P1：Esc 分层、键盘可达性与焦点环

| 编号 | 精确位置 | 现状数值 / 行为 | 用户体验影响 |
|---|---|---|---|
| **P1-1** | `mac/ScreenshotCaptureController.swift:4134-4137`, `:3127`, `:5932-5956`, `:7942-7968` | macOS 有标注时按 Esc 虽已通过 `persistActiveRegionState()` 实时写入截图记忆（下次截图按 `,` 可恢复），但退出瞬间**没有任何提示**，且右键有标注时不退出、Esc 却直接退出 | 用户不知道标注已被记忆保存，误以为白画了而重头再截一遍 |
| **P1-2** | `mac/ScreenshotCaptureController.swift:3905-4161`<br>`win/ScreenshotWindow.cs:2235-2240` | Esc 状态栈缺少「取消当前选中标注」和「放下当前绘图工具回到选择态」两个中间层 | 在 Figma / Shottr 习惯下按 Esc 想放下画笔或取消选中框，结果直接退出了整个截图会话 |
| **P1-3** | `mac/ScreenshotCaptureController.swift:4153-4160`<br>`win/ScreenshotWindow.cs:2263-2272` | 双端选区与已选标注均不支持方向键 `1px` / `Shift+方向键 10px` 微调；Windows 支持 `L/R/O/A/H/T/B/M/N/E` 单键切工具，macOS 完全没有对应单键 | 像素级对齐只能靠鼠标硬拖；双端用户的标注快捷键肌肉记忆断裂 |
| **P1-4** | `win/CaptureChrome.cs:219-284`<br>对照 `windows/DESIGN.md:246` | `windows/DESIGN.md:246` 明确规定截图工具条使用「支持键盘焦点的 `PanelControls.ToolButton`」，但实际代码用 `Border` 实现了 `CaptureButton`，既无 `IsTabStop` 也无 `PointerEntered` 悬停态 | 键盘用户无法 Tab 操作截图工具条，鼠标滑过按钮也毫无悬停反馈，实现与设计规范直接背离 |
| **P1-5** | `mac/KeyboardHandlingView.swift:134`<br>`mac/PanelDesign.swift:2864-3019` | 快捷键录入框显式设置 `focusRingType = .none` 且未在非录入聚焦态绘制替代焦点框；`CapsuleActionButtonStyle` 与 `IconOnlyButtonStyle` 均无键盘焦点环 | 开启 macOS「全键盘控制（键盘导航）」后，Tab 移动到按钮或快捷键框时焦点完全隐身，违反 WCAG 2.4.7 AA |
| **P1-6** | `mac/TodoPanelView.swift:418-434` | 待办面板在 `editingTodoID != nil` 或输入框聚焦时按 Esc 直接取消编辑或关面板，未调用 `PanelEventRouting.hasMarkedText(in: event.window)` | 中文输入法编辑待办时按 Esc 取消候选词会直接丢失正在输入的待办内容。待实机 |
| **P1-7** | `win/HistoryWindow.cs:1924-1967`<br>`win/TrayWindow.cs:1432-1470` | 历史与托盘窗口拦截 Esc / 方向键时未做 IME 组合态守卫（而同仓库截图文字框与 Agent 输入框均做了组合态判断） | Windows 中文输入法搜索时存在与 P0-4 同类的候选词按键抢夺风险。待实机确认 WinUI `VirtualKey.ProcessKey` 时序 |
| **P1-8** | `win/RecordingWindow.cs:136-143`, `:199` | 录屏控制浮条以 `AppWindow.Show(activateWindow: false)` 非激活弹出（避免打断被录窗口），但按钮 Tooltip 写着「提前结束并导出（空格）」「取消（Esc）」，而按键监听仅挂在浮条自身 `root.KeyDown` 上 | 用户未手动点过浮条前，按空格和 Esc 全部落入被录窗口而非录屏器，界面承诺的快捷键形同虚设 |
| **P1-9** | `mac/ScreenRecordController.swift:234-243`, `:565` | 与 Windows 相反，macOS 录屏开录时让 HUD 抢占键盘焦点：按空格立即停录，按其他任何键都被 HUD 返回 `true` 吞掉并发出警告音/静默丢弃 | 用户点开始录屏后立刻在被录编辑器敲字，第一个空格直接把录屏停掉，其他按键也打不进目标应用 |
| **P1-10** | `win/CollageWindow.cs:1202`<br>对照 `mac/CollagePanelView.swift:1776-1780` | Windows 拼图窗口按 Esc 无条件 `Close()` 关窗；macOS 则先取消当前选中的拼图槽位 `selectedSlotID = nil`，再按一次才关窗 | Windows 拼图误按一次 Esc 即关窗丢进度，双端分层不一致 |
| **P1-11** | `win/PinWindow.cs:229-233` | 钉图右上角关闭按钮将 `Close()` 绑定在 `PointerPressed`（鼠标按下瞬间）而非 `Tapped` / `PointerReleased` | 按下后发现点错无法移开光标反悔，直接违反 WCAG 2.5.2 Pointer Cancellation（Level A 级强制红线） |
| **P1-12** | `mac/ScreenshotPinBoard.swift:1492-1508`<br>`win/PinWindow.cs:1285-1324` | 双端钉图窗口只支持滚轮缩放、拖拽和 Esc 关闭，不支持方向键 `1px / 10px` 微调位置与鼠标中键关闭；macOS 钉图还缺少 `⌘C` 复制与 `⌘W` 关闭（Windows 已有 `Ctrl+C`） | 多张参考钉图并排比对 UI 时无法用键盘精确对齐 |
| **P1-30** | `win/ScrollingCaptureWindow.cs:37`, `:58-73`, `:88-96`, `:107`, `:115`<br>`mac/ScreenshotCaptureController.swift:8297-8318` | ① Windows 长截图浮条同样 `activateWindow: false` 不持焦点，导致 Tooltip 承诺的 `Enter` 完成与 `Esc` 取消在滚动目标窗口时不触发；② 固定 `360×64epx` 窗口装不下 68 字符英文默认提示（`:37`）；③ 双端长截图 HUD 的「完成」与「取消」均为裸 `Border`/`.plain` 按钮，无 Hover/Press/Focus，且取消钮热区仅 `22×22` | 用户边滚网页边按 `Enter` 想收尾长截图却把回车发给了网页；英文提示首屏即被裁切；关闭热区低于 24px AA 下限 |

### 3.3 P1：工具栏密度、点击热区、布局错位与浮层遮挡

| 编号 | 精确位置 | 现状数值 / 行为 | 用户体验影响 |
|---|---|---|---|
| **P1-13** | `mac/ScreenshotOverlayView.swift:2527`, `:2459`<br>`win/ScreenshotWindow.Toolbar.cs:139` | 「复制」按钮硬编码 `isSelected: !controller.isPinReEditSession` / `copy.Selected = true`，与当前激活标注工具、已展开的录屏/套壳弹窗共用同一种实心 `Accent` 填充 | 如 `preview-capture.png` / `preview-recording.png` 所示，工具条同时亮起 2–3 个实心蓝圆，「模式选中」与「主提交动作」视觉混淆 |
| **P1-14** | `mac/ScreenshotOverlayView.swift:2385-2540`<br>`win/ScreenshotWindow.Toolbar.cs:67-162` | 第一行多达 22 个按钮仅靠 2 条竖线粗分，右侧从「撤销」到「取消」11 个功能各异的按钮（历史、AI、OCR、长截图、录屏、保存、钉图、复制、取消）零分隔平铺，「复制」与「取消」间距仅 `5pt` / `3–5epx` | 认知检索成本高，提交时手抖偏 3px 即点中「取消」销毁截图 |
| **P1-15** | `mac/ScreenshotOverlayView.swift:2901`, `:2934`, `:2975`, `:2997`, `:3061`, `:3529`, `:3535` | macOS 第二行属性条所有标签与实时数值字号均为 **`8pt`** | 击穿 Apple HIG `10pt` 绝对可读底线（Windows 同位置已用 `10epx`） |
| **P1-16** | `mac/ScreenshotOverlayView.swift:3068-3081`（色板 `9×9pt`）<br>`win/ScreenshotWindow.Toolbar.cs:391`（色板 `13×13epx`）<br>`mac/ScreenshotAgentEffects.swift:525-532`（停止钮 `15×15pt`）<br>`mac/PanelComponents.swift:770`（帮助钮 `18×18pt`）、`:209-221` & `:303-312`（清空/关闭钮 `12pt`） | 多处高频交互热区低于平台底线：macOS 色板仅 **`9×9pt`**（间距 3pt，中心距 12pt，且无颜色无障碍标签与 `.isSelected` trait），Windows 色板仅 **`13×13epx`**；AI 徽章停止钮 **`15×15pt`**；设置问号 **`18×18pt`**；搜索清空与横幅关闭图标仅 **`12pt`** 无外扩 `frame` | 远低于 Apple HIG `20×20pt` 与 WCAG 2.5.8 AA `24×24px` 下限，高分屏上极易点空或误触相邻色点 |
| **P1-17** | `mac/ScreenshotOverlayView.swift:3537`（宽 `11pt`）<br>`win/CaptureChrome.cs:192`（宽 `18epx`） | 滑块旁数值文本框写死极窄宽度 `11pt` / `18epx`，而荧光笔浓度格式化为 `"70%"` / `"100%"`（3–4 字符） | 3–4 个字符在 `11pt` / `18epx` 内必发生截断或挤压变形。待实机 |
| **P1-18** | `mac/ScreenshotOverlayView.swift:4581-4617`<br>`win/CaptureChrome.cs:298-355` | 双端紧凑滑块轨道高 `2`、圆点 `8×8`、总热区高度仅 `14`，不支持键盘方向键步进，也未暴露 `accessibilityAdjustableAction` / UIA `RangeValue` | 拖拽容错带过窄，键盘与读屏用户完全无法调节线宽、字号与圆角 |
| **P1-19** | `mac/ScreenshotOverlayView.swift:2828-3082`, `:3330-3375`<br>`mac/ScreenshotCanvasAgentSurface.swift:1181-1328`<br>`mac/ScreenshotAgentEffects.swift:287`, `:521`, `:535`<br>对照 `mac/ScreenshotToolbarTooltip.swift:297-298` | `ScreenshotToolbarTooltip.swift:297-298` 注释已明确指出：截图面板位于 `.screenSaver` 窗口层，系统原生 `NSToolTipWindow`（`.help()`）会被遮罩挡在底下；但**只有主工具栏第一行接入了应用内 Tooltip**，第二行、OCR 纯图标操作栏、AI 快捷气泡、AI 工作徽章和 Agent 对话面板仍全部调用系统 `.help()` | OCR 栏等纯图标按钮既无文字标签、悬停提示又被遮罩盖住，用户只能盲猜图标含义。待实机验证遮挡层级 |
| **P1-20** | `mac/ScreenshotOverlayView.swift:2014-2024`<br>对照 `win/ScreenshotWindow.cs:276` | macOS 截图底部 `controller.statusMessage` 胶囊在大多数赋值路径下没有自动消失定时器（Windows 统一设了 `2.5s` `_statusTimer`） | 「文字标注只能粘贴文本」等状态提示弹出后会长期滞留在截图画面底部，直到下次状态变更 |
| **P1-21** | `mac/ScreenshotCanvasAgentSurface.swift:1171-1182`<br>`win/ScreenshotWindow.Agent.cs:370-375` | Agent 面板顶栏「清空对话记录」垃圾桶按钮（macOS 仅 `20×20pt` 且紧邻右侧关闭钮 `✕`）点击即直接 `messages.removeAll()`，无二次确认也无撤销恢复 | 用户想点 `✕` 收起 AI 面板时偏几像素就会把多轮 AI 问答与提取结果瞬间清空 |
| **P1-29** | `mac/ScreenshotOverlayView.swift:4082-4093`, `:4070`, `:4079`, `:4099` | ① `RecordSettingsPanelView` 的 `recordToggle` 用默认 `Toggle` + `.frame(maxWidth: .infinity, alignment: .leading)`，标签与开关之间没有 `Spacer()`，导致 `preview-recording.png` 中双列 7 个开关左右参差成锯齿状；② 面板硬编码 `RoundedRectangle(cornerRadius: 12)` 与暗色 `Color(red: 0.14, green: 0.15, blue: 0.18)`，未接入 `PanelChromeShape` 与主题令牌 | 双列开关视觉秩序崩坏；切换到像素或粗野主义主题时，录屏设置弹窗仍顶着 12pt 圆角与固定灰底，破坏主题一致性 |

### 3.4 P1：WCAG 对比度实测不达标

按源码 RGB/Alpha 值先做 Alpha 合成再按 WCAG 2.1/2.2 相对亮度公式计算：

| 配色方案 | 主按钮文字 vs `Accent`（需 ≥ 4.5） | `TextMuted` vs `BgHover`（需 ≥ 4.5） | 选中描边 `Accent@0.54` vs 浮层底（需 ≥ 3.0） | 实色 `Accent@1.0` vs 浮层底（需 ≥ 3.0） |
|---|---:|---:|---:|---:|
| 墨夜 `ink` | 7.81 ✅ | 4.09 ✗ | 3.14 ✅ | 7.75 ✅ |
| 纸白 `paper` | 4.51 ✅ | **3.27 ✗** | **2.08 ✗** | 4.51 ✅ |
| 绯樱 `sakura` | **3.17 ✗** | **3.47 ✗** | **1.86 ✗** | 3.17 ✅ |
| 亮玻璃 `glassLight` | **3.65 ✗** | 4.12 ✗ | **2.00 ✗** | 3.65 ✅ |
| 暗玻璃 `glassDark` | **2.67 ✗** | **3.74 ✗** | **2.75 ✗** | 6.17 ✅ |
| 赛博 `cyberNight` | 16.48 ✅ | 4.36 ✗ | 5.08 ✅ | 15.01 ✅ |
| 像素 `pixelNight` | 12.24 ✅ | **2.74 ✗** | 3.93 ✅ | 9.85 ✅ |
| 粗野暗 `brutalDark` | 5.98 ✅ | 8.03 ✅ | **2.44 ✗** | 5.98 ✅ |
| 粗野亮 `brutalLight` | 4.63 ✅ | 5.45 ✅ | **2.32 ✗** | 4.63 ✅ |

| 编号 | 精确位置 | 现状数值 / 行为 | 用户体验影响 |
|---|---|---|---|
| **P1-22** | `mac/PanelDesign.swift:436-438`, `:473-475`, `:510-512`<br>`win/Palette.cs:201`, `:245`, `:286` | `sakura`（`#EE5E8F`）、`glassLight`（`#0A84FF`）、`glassDark`（`#38A3FF`）三套配色的 `accentForeground` 均设为纯白 `#FFFFFF`，对比度分别为 **3.17 / 3.65 / 2.67:1** | 截图「复制」、录屏「开始录制 / 停止」、长截图「完成」等 11–12pt 主按钮白字发虚刺眼，违反 WCAG 1.4.3 AA |
| **P1-23** | `mac/PanelDesign.swift` & `win/Palette.cs` 各主题 `textMuted` / `bgHover` | 7 套非粗野主题的 `textMuted` 落在 `bgHover` 悬停底上时对比度跌至 **2.74:1–4.36:1**（像素主题最低仅 `2.74:1`） | 鼠标悬停到次级按钮或列表项上时，文字反而比未悬停时更糊 |
| **P1-24** | `win/PanelControls.cs:424-425`（`FilterPill`）<br>`windows/DESIGN.md:94`, `:256` | 选中态依赖 `Accent@0.14` 浅填充（对底仅 `1.15–1.43:1`）+ `Accent@0.54` 半透明描边（9 套中有 6 套仅 `1.86–2.75:1`） | 纸白、绯樱、亮/暗玻璃、粗野亮/暗 6 套配色下选中胶囊与未选中胶囊边界区分度不足 WCAG 1.4.11 的 3:1 下限 |
| **P1-25** | `mac/ScreenshotOverlayView.swift:435-445`<br>`win/ScreenshotWindow.Toolbar.cs:758` | 双端截图选区框采用单色 `Accent` 实线（`1.5–2.5px`），外侧无高反差双色护边：墨夜紫对亮白网页仅 `2.31:1`（对遮罩压暗后的浅灰仅 `1.72:1`），纸白蓝对压暗白底仅 `1.13:1` | 在浅色网页、文档或同色系壁纸上框选时，选区边缘与手柄融进背景（`preview-capture.png` 已初现此问题） |

### 3.5 P1：中英文双语溢出与本地化缺失

| 编号 | 精确位置 | 现状数值 / 行为 | 用户体验影响 |
|---|---|---|---|
| **P1-26** | `win/RecordingWindow.cs:158`, `:369`, `:103` | 录屏控制浮条窗口写死固定宽 **`380epx`**；保存取消后提示英文 `"Not saved · Click Save to choose a location"` 共 43 字符（12px 等宽字约 `302epx`），加上左侧圆点、右侧「保存」「取消」两颗按钮与内边距总需约 **`440epx`** | 超出窗口约 `60epx` 导致文字或右侧「保存」按钮被硬裁切——而这正是用户找回未保存录像的唯一入口 |
| **P1-27** | `win/CollageWindow.cs:278`, `:407`, `:735`, `:1205` | Windows 拼图窗口 4 处状态/错误提示硬编码纯中文字符串，未经过 `L(zh, en)` | 英文界面下弹出纯中文报错，违反仓库双语铁律 |
| **P1-28** | `mac/ScreenshotOverlayView.swift:3972`, `:4023`, `:4087`<br>`win/ScreenshotWindow.Record.cs:211` | 录屏设置弹窗左列标签写死 `width: 48`，迫使英文将「灵敏度」缩写成晦涩的 `"Sens."`、macOS 将「倒计时 3-2-1」缩写成 `"3-2-1"`，再叠加 `minimumScaleFactor(0.85)` 缩字 | 英文母语用户难以一眼理解 `"Sens."` 与孤立的 `"3-2-1"`（实景图 `preview-recording.png` 直接暴露） |

### 3.6 P2：动效、无障碍与跨端细节打磨

| 编号 | 精确位置 | 现状数值 / 行为 | 优化建议 |
|---|---|---|---|
| **P2-1** | `mac/PanelDesign.swift:3005`, `:3018` | `IconOnlyButtonBody` 在 `isEnabled == false` 禁用时，`onHover` 仍会把描边和底色切到悬停高亮态 | 悬停条件改为 `isEnabled && isHovering` |
| **P2-2** | `mac/ScreenshotOverlayView.swift:2405`, `:2417` (`0.45`)；`mac/PanelDesign.swift:2919` (`0.42`)；`mac/ScreenshotAgentEffects.swift:198` (`0.50`)；`mac/PanelComponents.swift:991` (`0.56`)；`win/CaptureChrome.cs:281` (`0.45`), `:450` (`0.45`), `:474` (`0.42`)；`win/ScreenshotWindow.Agent.cs:660` (`0.50`) | 全应用禁用态不透明度散落 `0.42 / 0.45 / 0.50 / 0.56` 四种魔数；且 Windows `CaptureButton` 禁用时按下仍触发 `_pressed = true` 变色（`win/CaptureChrome.cs:242`） | 全局统一 Disabled 透明度为 **`0.40`**，且禁用时彻底屏蔽 Hover / Press |
| **P2-3** | `win/Motion.cs:9`；`win/PinWindow.cs:92`；`win/ScreenshotWindow.cs:60`；`win/PanelControls.cs:737`；`win/HistoryWindow.Clothesline.cs:40` | 5 处将 `new UISettings().AnimationsEnabled` 缓存在 `static readonly` 或实例 `readonly` 字段中（仅 `WindowSlide.cs:38` 做到每次读取） | 统一走 `Motion.AnimationsEnabled` 实时属性读取（或订阅 `UISettings.AnimationsEnabledChanged`） |
| **P2-4** | `win/HistoryWindow.Drag.cs:76`；`win/TrayWindow.Drag.cs:67`；`win/ScreenshotWindow.Agent.cs:199` | 3 处 `ScalarTransition`（`180ms` / `150ms` 透明度过渡）未判断系统 `AnimationsEnabled`，违背 `windows/DESIGN.md:299` | 关闭系统动画时将 `ScalarTransition` 时长置 `0` 或不挂载 |
| **P2-5** | `mac/ScreenshotOverlayView.swift:4265`；`mac/RecordDrag.swift:260`；`mac/ScreenshotAgentEffects.swift:382` | 标注避让时工具条变淡（`120ms`）、卡片拎起变淡（`180ms`）、AI 光晕显隐（`260/300ms`）未判断 `reduceMotion` | 统一收口：开启 `reduceMotion` 时时长 `≤ 100ms` 或 `nil` |
| **P2-6** | `mac/FloatingPanelController.swift:8-12`, `:639-654`<br>`win/WindowSlide.cs:25-75` | 抽屉面板滑入 `160ms` / 滑出 `125ms`（退场比 `0.78×` 合理），但退场复用了入场的减速曲线 `(0.32, 0.72, 0, 1)` | 退场改用加速曲线 `(0.3, 0, 1, 1)`，收起更干脆 |
| **P2-7** | `win/TrayWindow.Drag.cs` 对照 `win/HistoryWindow.Drag.cs` | 历史主面板拖拽结束有完整的落点/取消提示，托盘紧凑窗拖拽缺少对等的状态反馈 | 双窗口复用同一套拖拽结束反馈函数 |
| **P2-8** | `mac/ScreenRecordInputOverlay.swift:81` | 缺少「辅助功能/输入监控」权限时已记录 `keyCaptureAvailable = false`，但全仓无任何 UI 读取该标志 | 勾选「按键显示」且无权限时，在录屏弹窗内给出琥珀色内联提醒与授权入口 |
| **P2-9** | `mac/ScreenshotFramingPopoverView.swift:581`, `:592` | 「已保存为默认」反馈硬编码系统 `Color.green` | 替换为语义令牌 `PanelDesign.success` |
| **P2-10** | `mac/ScreenshotFramingPopoverView.swift:242-299`, `:317-389` | 套壳弹窗中的背景色卡与窗口顶栏卡无 Hover 态，也未添加 `.accessibilityAddTraits(isSelected ? .isSelected : [])` | 补齐 8% Hover 描边高亮与无障碍选中 trait |
| **P2-11** | `mac/ScreenshotOverlayView.swift:3444-3504` | 赛博/像素/粗野主题在截图二级条上的装饰头标硬编码纯英文且字号 `8–9pt` | 纯装饰元素加 `.accessibilityHidden(true)`；若承载语义则走 `L(zh, en)` 且 `≥ 10pt` |
| **P2-12** | `win/HistoryCard.cs:445`（`9epx`）；`win/SettingsWindow.Search.cs:120`（`9.5epx`） | 低于 `windows/DESIGN.md` 规定的 `10epx` 最小字号 | 统一上调至 `≥ 10epx` |
| **P2-13** | `mac/PanelDesign.swift:1465`（常规 `2pt`） vs `windows/DESIGN.md`（`1.5epx`） | 双端常规选中描边线宽定义不一 | Phase 2 统一定稿（建议小控件 `1.5`、大卡片按主题见 §6 争议点 1） |
| **P2-14** | `mac/ScreenshotToolbarTooltip.swift:219-220` | 应用内 Tooltip 仅响应鼠标 `.onHover`，不支持键盘焦点触发，且部分文案重复前缀 | 支持键盘聚焦 `500ms` 触发，精简为「动作 + 快捷键」 |
| **P2-15** | `mac/ScreenshotPinBoard.swift:981`（`1900ms`） vs `win/PinWindow.cs:272`（`1200ms`） | 钉图缩放比例 HUD 自动消失时长跨端差 `700ms` | 双端统一为 **`1600ms`** |
| **P2-16** | `mac/ScreenshotAgentEffects.swift:30-32`；`win/ScreenshotWindow.Agent.cs:165` | 鼠标掠过截图工具条上的 AI 图标时 **`0ms` 立即弹出** `470×38` 快捷操作条 | 增加 **`250ms` 悬停驻留门槛**，防止横向移向「复制/保存」途中频繁误弹遮挡选区 |
| **P2-17** | `mac/MenuBarDropdownController.swift:144` | `PanelVibrancyContainerView(..., cornerRadiusOverride: 10)` 硬编码 `10pt` 圆角 | 跟随 `PanelDesign.panelRadius`（像素/粗野形态归 `0`） |
| **P2-18** | `mac/PanelComponents.swift:379-413` | `BrutalToggleStyle` 用普通 `Button` 重绘开关，丢失了 VoiceOver 的开关状态值（开/关）以及 Hover/Focus 视觉态 | 补 `.accessibilityValue(configuration.isOn ? L("开","On") : L("关","Off"))` 及 Hover/Focus 态 |

> **核查后确认健康、无需误报的模块。** `mac/SyncDeviceMap.swift:392` 连线动画受 `isMoving` 与 `reduceMotion` 双重门控；`mac/CollagePanelView.swift:1715` 文本编辑态整体放行无 IME 冲突；`mac/ClotheslineDragController.swift`、`mac/ClotheslineDragSourceView.swift` 与 `win/WindowChrome.cs` 架构稳健。

---

## 4. 量化交互与状态规范提案

### 4.1 统一六态视觉配方（6-State Recipe）

**状态合成优先级**：`Disabled > Loading > Pressed > Focus（外环叠加）> Hover > Selected > Rest`。其中 `Focus` 为独立外环层，可与 `Rest / Hover / Selected` 任意可用态并存。

| 状态 | 中性控件（未选中按钮 / 胶囊） | 已选中控件（当前工具 / 筛选项） | 主提交按钮（Primary CTA，如「复制 / 开始录制」） | 几何形变 |
|---|---|---|---|---|
| **Rest** | `BgHighlight` 底 + `1px Border` | `Accent@0.14` 底 + **`1.5px Accent@1.0` 实色描边** | `Accent@1.0` 实底 + `AccentForeground` 文字/图标 | `scale 1.0` |
| **Hover** | 叠 `TextPrimary@0.08`，描边升至 `Accent@0.48` | 在选中底上叠 `Accent@0.08`，保持实色描边 | 在 `Accent` 实底上叠 `AccentForeground@0.08` | `scale 1.0`（禁位移） |
| **Pressed** | 叠 `Accent@0.20`，描边 `Accent@0.64` | 在选中底上叠 `Accent@0.14`（比 Hover 明显加深） | 在 `Accent` 实底上叠 `AccentForeground@0.14`（压暗/提亮可感知） | 图标按钮 **`0.94`**<br>胶囊按钮 **`0.98`** |
| **Focus** | 控件外扩 **`1px BgBase` 隔离缝 + `2px Accent@1.0` 焦点外环** | 同左 | 同左 | `scale 1.0` |
| **Disabled** | 整体不透明度 **`0.40`**，彻底锁定无 Hover / 无 Press / 无手型光标 | 同左 | 同左 | `scale 1.0` |
| **Loading** | 锁定控件原有宽高不跳动，主图标替换为 `12px` 旋转环，屏蔽重复点击 | 同左 | 同左 | `scale 1.0` |

- **语义解耦铁律（彻底消灭「三颗实心蓝圆」）：** 同一浮层或工具栏最多只允许 **1 个实底 `Accent` 主提交按钮**（如「复制」或「开始录制」）；当前激活的标注工具、已展开的二级面板入口一律使用 **Selected 配方（`Accent@0.14` 底 + `1.5px Accent@1.0` 描边 + `TextPrimary/Accent` 图标）**。
- **为什么选中描边升为 `Accent@1.0` 且焦点环留 `1px` 隔离缝：** 实算表明 `Accent@1.0` 在全部 9 套配色下对浮层底对比度均 **≥ 3.17:1**（100% 通过 WCAG 1.4.11）；而绯樱强调色直接贴 `BgHighlight` 仅 `2.78:1`，留出 `1px BgBase` 隔离缝后焦点环对比度即升至 `3.17:1+`。
- **主题形态适配：** `Pixel` 与 `Brutalism` 形态关闭缩放形变（`scale = 1.0`），按压反馈保持其标志性的 `1–2px` 硬阴影位移收拢。
- **三套主按钮对比度不达标配色的修正候选**（供 Neon 统筹定稿）：
  - 绯樱 `sakura`：主强调色由 `#EE5E8F`（白字 `3.17:1`）沉稳化至 **`#D6336C`**（白字 **`4.62:1`** ✅）；
  - 亮玻璃 `glassLight`：主强调色由 `#0A84FF`（白字 `3.65:1`）微调至 Apple 标准深蓝 **`#0071E3`**（白字 **`4.70:1`** ✅）；
  - 暗玻璃 `glassDark`：`#38A3FF` 保持高亮清透感，但将 `accentForeground` 由纯白改为深墨 **`#0F1218`**（对比度从 `2.67:1` 跃升至 **`7.01:1` AAA** ✅）。

### 4.2 统一 Motion Token 表与 Reduce Motion 六条铁律

| Token 名称 | 时长 (ms) | 标准缓动曲线 (Cubic Bezier) | 适用场景 |
|---|---:|---|---|
| `motion.press` | **`80 ms`** | `(0, 0, 0, 1)` | 按钮按下缩放与按压态着色 |
| `motion.hover` | **`120 ms`** | `(0, 0, 0, 1)` | 悬停底色/描边过渡、焦点环显隐 |
| `motion.select` | **`180 ms`** | `(0.2, 0, 0, 1)` | 分段选择器滑块、筛选胶囊选中切换 |
| `motion.popover.in` | **`160 ms`** | `(0, 0, 0, 1)`（减速入场） | Tooltip、套壳/录屏弹窗、AI 快捷气泡入场（缩放 `0.96→1.0` + 淡入） |
| `motion.popover.out` | **`100 ms`** | `(0.3, 0, 1, 1)`（加速退场，入场的 `0.625×`） | 上述瞬态浮层收起 |
| `motion.panel.in` | **`160 ms`** | `(0.32, 0.72, 0, 1)` | 历史抽屉面板、晾衣架滑入 |
| `motion.panel.out` | **`125 ms`** | **`(0.3, 0, 1, 1)`**（加速退场，入场的 `0.78×`） | 历史抽屉面板、菜单栏下拉面板收起 |
| `motion.dragReturn` | **`240 ms`** | `(0.2, 0, 0, 1)` | 拖拽取消后卡片飞回原位 |

- **主题节奏系数：** 赛博主题时长 `× 0.8`；像素与粗野主题统一采用线性曲线、上限 `≤ 100 ms`。
- **高频打断原则：** 键盘按住方向键连续切换卡片或滑块时，新目标直接覆盖当前动画，严禁队列堆积。

**减弱动态效果（Reduce Motion / `AnimationsEnabled == false`）六条铁律：**
1. **零空间位移：** 所有滑入滑出、缩放弹跳、弹簧摆动、流光旋转（如 AI 选区光晕）全部停用。
2. **仅留瞬时或微淡入：** 状态切换直达终态，或仅保留 `≤ 100 ms` 的纯透明度过渡。
3. **保留直接操纵，剥离松手惯性：** 用户手指/鼠标直接拖拽卡片、滚轮缩放钉图时实时跟手保留；松手后的飞回动画与弹性过冲取消。
4. **业务逻辑与动画完成解耦：** 关闭动画分支必须同步触发 `completed` 回调，严禁业务状态依赖动画帧回调。
5. **运行期实时响应：** 严禁把系统动画开关缓存在 `static readonly` 或窗口构造函数字段中；macOS 读 `@Environment(\.accessibilityReduceMotion)` / `NSWorkspace`，Windows 统一每次调 `Motion.AnimationsEnabled` 实时属性。
6. **收口单点调用：** 新增过渡一律经由 `PanelMotion`（mac）/ `Motion`（win）门面，禁止在视图层裸写 `.animation(.easeOut(...))` 或裸挂 `ScalarTransition`。

### 4.3 截图工具栏、二级属性条与选区框精确几何规范

**第一行主工具栏：22 个按钮按心智模型划为 6 组（5 条 `1px × 16` 分隔线）：**
`[标注工具 10 + 取色 1]` ｜ `[撤销 · 重做]` ｜ `[OCR · 翻译 · AI]` ｜ `[长截图 · 录屏]` ｜ `[外观 · 保存 · 钉图 · 复制(CTA)]` ｜ `[取消 ✕]`

| 维度 | 现状（mac / win） | 提案目标值 | 收益说明 |
|---|---|---|---|
| 按钮尺寸 / 图标字号 | `28×28` / `15` | **`28×28` / `16`**（4dp 网格对齐） | 保持紧凑总宽不膨胀，图标清晰度提升 |
| 同组按钮间距 | `5`（非 4dp 网格） | **`2`**（每个按钮自带视觉留白，紧凑成组） | 释放横向空间给组间呼吸感 |
| 跨组分隔区 | `5` 或 `5 + 1 + 5`（仅 2 条线） | **`8 + 1px 竖线(高16) + 8`**（共 5 条线） | 6 大功能区一眼定位；**「复制」与「取消 ✕」中心间距拉开至 `17`（净距 `17pt/epx`）**，彻底杜绝误点毁图 |
| 容器内边距 / 圆角 | `8×10` / `12` | **`8×12` / `12`**（像素/粗野跟随主题归 `0`） | 内外圆角满足同心关系 $12 - 6 = 6$ |
| 22 钮满配总宽 | 约 `733` | **约 `733`**（零宽度膨胀完成清晰分组） | 13" 笔记本小选区下依然不超屏 |

**第二行工具属性条（仅在激活对应标注工具或选中标注时显示）：**

| 维度 | mac 现状 | win 现状 | 提案目标值 |
|---|---:|---:|---:|
| 属性条总高 | `24pt` | `24epx` | **`28pt / 28epx`** |
| 标签 / 数值字号 | **`8pt`** | `10epx` | **`11pt / 11epx`**（数值强制 `monospacedDigit`） |
| 数值槽位最小宽 | `11pt` | `18epx` | 整数2位 **`22`**；百分比（`"100%"`）**`≥ 34`** |
| 色板：视觉直径 / 点击热区 | `9 / 9pt` | `9 / 13epx` | 视觉 **`14×14`**；点击热区 **mac `20×20pt` / win `24×24epx`**（选中加 `2px` 外环；补颜色朗读名与选中 trait） |
| 紧凑滑块：轨高 / 圆点 / 热区高 | `2 / 8 / 14` | `2 / 8 / 14` | 轨高 **`3`** / 圆点 **`12×12`** / 热区高 **`24`**（补方向键 `±1`、`Shift+方向键 ±10` 与无障碍 `Adjustable`） |
| 紧凑开关 | `20×12` | `20×12` | 轨道 **`28×16`**，连同文字整颗胶囊热区高 **`24`** |

- **二级条减负：** 画布级全局套壳参数（圆角 `Radius`、内边距 `Pad`、阴影 `Shadow`）统一收归「外观与边框」弹窗（Windows 同步补齐该弹窗），第二行只展示当前标注工具自身的笔触/字号/颜色，确保字号升至 `11`、热区升至 `20–24` 后第二行宽度永不超过第一行；打开录屏弹窗时自动隐藏标注第二行。

**高反差选区框与控制手柄：**
- **三明治双色护边：** 内层 `1.5px Accent@1.0`，紧贴外侧 `1px White@0.75` + 最外侧 `1px Black@0.55`（黑白双护边对任意明度网页背景至少有一条对比度 `≥ 4.6:1`，彻底解决白底网页选区隐身）。
- **控制手柄：** 视觉直径常态 `8`、悬停/拖拽 `10`，透明命中热区 **`≥ 20×20`**；当选区短边 `< 60` 时自动隐藏四边中点手柄、仅保留四角手柄防打架。

### 4.4 Tooltip、AI 快捷气泡与浮动弹窗规范

| 规范项 | 量化设定 |
|---|---|
| **Tooltip 延迟节奏** | 空闲首次移入 **`500 ms`**；离开后 **`300 ms` 宽限期内**滑入相邻按钮 **`100 ms`** 快切；键盘 Tab 聚焦 **`500 ms`** 同样触发 |
| **Tooltip 关闭与防遮挡** | 移出、按下按钮或按 `Esc` 立即关闭（**`Esc` 关提示时消费事件，不继续向下关闭弹窗或截图**）；定位在工具栏外侧 `8` 处（距屏边 `≥ 12`），绝不遮挡选区与相邻按钮 |
| **截图层全覆盖** | 凡位于 `.screenSaver` 截图遮罩层内的所有纯图标控件（主工具栏、二级条、OCR 栏、套壳弹窗、AI 气泡、AI 工作徽章、Agent 面板顶栏）**一律走应用内 `ScreenshotToolbarTooltip`，禁用会被遮挡的原生 `.help()`** |
| **Tooltip 文案公式** | 统一为 `动作名 (快捷键)`，中文 `≤ 20` 字、英文 `≤ 60` 字符，双语携带完全相同的快捷键信息 |
| **AI 悬停快捷气泡** | 移入 AI 按钮驻留 **`250 ms`** 后弹出；移出图标 `190 ms` / 移出气泡 `130 ms` 宽限保持不变，满足 WCAG 1.4.13 可移入要求 |
| **弹窗排版与状态胶囊** | 浮层弹窗内边距 `12`、分组间距 `12`、行距 `8`、标题 `13 SemiBold`、标签 `11 Medium`、圆角跟随 `PanelChromeShape`；双列开关必须采用 `HStack { Text; Spacer(minLength: 8); Toggle.labelsHidden() }` 右对齐成列；底部状态提示成功态 **`1.6 s`** 自动淡出、错误态 **`4.0 s`**、需用户操作的提示常驻 |

### 4.5 全应用 Esc 分层退出栈与键盘/录屏契约

**核心铁律：每按一次 `Esc` 严格只剥离最顶层 1 个状态；输入法组词态永远拥有最高优先权；单次长按不连发跨层。**

| 优先级层 | 当前所处状态 | 按下 `Esc` 的唯一标准行为 |
|---:|---|---|
| **Layer 0** | **IME 输入法组词中**（`hasMarkedText == true`） | **绝对放行给系统输入法取消候选词**（全窗口统一前置守卫） |
| **Layer 1** | Tooltip、右键菜单、下拉菜单、取色浮盘或 AI 悬停快捷气泡展开中 | 仅关闭该瞬态浮层 |
| **Layer 2** | 指针正在拖拽卡片、框选选区、绘制当前一笔标注或拖动手柄 | 仅取消当前这一笔/这一次拖拽，卡片或选区回到拖拽前位置（配合 `0.6s` Esc 冷却防穿透关窗） |
| **Layer 3** | 套壳弹窗、录屏设置弹窗、OCR 结果抽屉或 Agent 对话面板打开中 | 若 AI 正在生成，第一次按停止生成；空闲时关闭该子面板回到标注态 |
| **Layer 4** | 画布文字标注输入框或待办行内编辑框正在编辑 | 结束文本编辑（非空文本保留提交为标注；空文本移除草稿框） |
| **Layer 5** | 画布有已选中的标注对象，或拼图面板有已选中的槽位 | 取消当前选中（`selectedID = nil`） |
| **Layer 6** | 处于某项持续绘图工具或吸管取色模式 | 退出当前工具，退回指针选择态 |
| **Layer 7** | 历史/托盘/设置面板有非空搜索词、处于多选模式或展开了收藏夹气泡 | 依次退一层（关收藏夹气泡 → 退多选 → 清空搜索词） |
| **Layer 8** | 常规浮层面板空闲态，或截图会话**尚无任何标注** | 关闭面板 / 退出截图 |
| **Layer 9** | **截图会话已有标注**（macOS & Windows 双端统一） | **先将选区与全部标注原子写入 `CaptureMemory`（最多保留最近 5 次），立即退出并在屏幕轻提示 `1.6s`：「已暂存标注，下次截图按 `,` 恢复」**（若用户在设置中关闭了截图记忆，则弹出一次「放弃当前 N 处标注？」内联确认） |

- **录屏与长截图键盘契约修正（解决 P0-1 / P0-2 / P1-8 / P1-9 / P1-30）：**
  1. **录制进行中绝不因单次 `Esc` 删档：** 录屏 HUD 与长截图 HUD 统一保持**不抢夺目标窗口键盘焦点**（修复 macOS 录屏吞空格与打字问题）；
  2. **注册真正的会话级全局热键（而非依赖浮条窗口焦点）：** 录制/长截图期间临时注册全局停止键（如默认或用户配置的录屏热键再次按下 = 停止并保存），浮条按钮 Tooltip **只标注当前真正全局生效的快捷键**；
  3. **点击取消 `✕` 或在浮条聚焦时按 `Esc`：** 若已录制 `≥ 1 秒`，暂停/保持录制并弹出三选保护确认 **`[继续录制（默认焦点）]` `[停止并保存]` `[丢弃录像（Danger）]`**；导出合成阶段禁用取消或二次确认；
  4. **macOS 保存框点「取消」对齐 Windows：** 绝不调用 `tearDown()` 删文件，退回 HUD「未保存」态，提供 **`[重新保存]` `[复制到剪贴板]` `[丢弃]`**。
- **Agent 对话清空保护（解决 P1-21）：** 清空钮热区升至 `24×24` 并与关闭钮拉开 `≥ 8` 间距；点击清空后保留内存快照并在面板底部提供 `5s`「已清空对话 · **撤销**」（同时支持 `⌘Z / Ctrl+Z` 恢复）。
- **跨端统一单键与微调：**
  - 截图双端对齐单键：`L` 直线、`R` 矩形、`O` 椭圆、`A` 箭头、`P` 画笔、`H` 荧光笔、`T` 文字、`B` 模糊/马赛克、`N` 序号、`C` 取色；
  - 方向键微调（截图选区、已选标注、**钉图窗口**双端通用）：`↑↓←→` 移动 `1px`，`Shift + ↑↓←→` 移动 `10px`，截图选区下 `⌘/Ctrl + ↑↓←→` 微调选区宽高；
  - 钉图补齐：鼠标中键释放关闭、`⌘C / Ctrl+C` 复制、`⌘W / Ctrl+W` 关闭；所有按钮一律在指针 **释放（Up / Tapped）** 时触发。

### 4.6 全应用拖拽六阶段反馈规范

| 阶段 | 量化视觉与交互反馈 |
|---|---|
| **1. 悬停可拖物** | 光标切换为抓手 `openHand`（Windows 显示可交互悬停描边） |
| **2. 按下预备** | `80 ms` 缩至 `0.985`（像素/粗野主题改阴影收拢），不立即启动系统拖拽 |
| **3. 越过阈值起拖** | 位移 **`≥ 4px`** 方启动拖拽会话；原位卡片保留 **`0.35` 透明度占位影**；光标变 `closedHand`；移出宿主面板外 `12px` 后拖影平滑缩至最长边 `120px` 并偏移到光标右下角，不挡目标落点 |
| **4. 经过有效落点** | 设备栏芯片或收藏夹落点高亮为 **`Accent@0.14` 底 + `1.5px Accent@1.0` 实色描边** |
| **5. 经过无效落点** | 显示禁止态并直接写出简短原因（如「设备离线」「多条记录不支持粘贴到该应用」） |
| **6. 落地或取消** | 历史主面板与菜单栏/托盘紧凑窗**输出完全一致的成功/降级/失败横幅**；按 `Esc` 或原地松手取消时以 `240 ms` 飞回原卡片位置（开启减弱动态效果时直接复位原卡透明度） |

### 4.7 双语排版防溢出八条准则

1. **容器弹性化（禁写死窄浮条）：** 所有浮条（录屏 HUD、长截图 HUD、截图状态胶囊）由固定像素宽改为 `MinWidth + 随内容自适应伸展 + MaxWidth(屏幕工作区宽 - 48)`。
2. **以英文长度做基准预算：** 同一槽位英文平均比中文宽 `1.35×–1.65×`；凡中文刚好放下的定宽槽位，必须按英文实测宽度或 `1.5×` 预留。
3. **表单标签列自适应：** 弹窗左侧标签列取消写死 `48pt`，改为按当前语言该组最长标签对齐（允许区间 `52–96`）。
4. **废除生硬截词缩写：** 将 `"Sens."` 恢复为完整 `"Sensitivity"`，将 `"3-2-1"` 恢复为 `"Countdown"`（中文「倒计时」），无需缩写即可放入自适应标签列。
5. **严禁靠缩字兜底布局：** 全面清理 `minimumScaleFactor(0.8 / 0.85)`；确需动态缩放的数字读数下限不得低于 `0.9` 且折算字号 **严禁 `< 10pt/epx`**。
6. **主操作与取消按钮零截断：** 提交按钮与取消/找回按钮强制 `fixedSize(horizontal: true)` / `Auto` 列宽，空间不足时整体换为上下双行布局，绝不裁切按钮字。
7. **动态数字一律等宽预留极值槽位：** 计时器、段数、像素宽高、滑块百分比全部启用 `monospacedDigit` / 等宽数字特性，并按最大值（如 `"100%"`、`"9999 × 9999"`）锁死槽位宽度防抖动。
8. **100% 本地化门禁：** 所有用户可见文案、异常错误提示（含 `CollageWindow.cs` 4 处漏网中文）及无障碍朗读标签 `accessibilityLabel` / `AutomationProperties.Name` 必须经由 `L(zh, en)`。

---

## 5. 建议实施批次与验证方法

| 批次 | 修复范围 | 可量化验收门禁 |
|---|---|---|
| **Batch 1（P0 止血）** | `P0-1` ~ `P0-4`、`P1-8`、`P1-9`、`P1-11`、`P1-26`、`P1-30` | ① 录屏在录制中、导出中、保存框点取消三条路径下均**零静默删档**；② Windows 截图画标注后按 Esc 可通过截图记忆完整恢复；③ 录屏/长截图浮条不吞打字且英文未保存提示零裁切；④ 拼音组词按 Esc/方向键不抢事件；⑤ 钉图关闭钮移出松手可取消 |
| **Batch 2（状态与对比度）** | §4.1 六态配方、`P1-4`、`P1-5`、`P1-22` ~ `P1-24`、`P2-1`、`P2-2`、`P2-18` | ① 9 套配色主按钮文字对比度全部 `≥ 4.5:1`，选中与焦点环全部 `≥ 3.0:1`；② Windows 工具条与面板胶囊改为真 `Button`（或补齐 `IsTabStop` + 键盘激活 + UIA `Button` 角色），双端 Tab 焦点环清晰可见；③ 禁用态统一 `0.40` |
| **Batch 3（截图工具栏与浮层）** | §4.3 & §4.4、`P1-13` ~ `P1-21`、`P1-25`、`P1-29`、`P2-8` ~ `P2-11`、`P2-14`、`P2-16` | ① 主工具栏 6 组 5 线，「复制」为唯一实底按钮，与「取消」间距 `17`；② 第二行字号 `≥ 11`、热区 mac `≥ 20` / win `≥ 24`；③ 截图层所有图标统一走防遮挡应用内 Tooltip；④ 选区三明治双色框在纯白/纯黑背景对比度均 `≥ 4.5:1`；⑤ 录屏弹窗双列开关右边缘严丝合缝对齐 |
| **Batch 4（Esc 栈、键盘与拖拽）** | §4.5 & §4.6、`P1-1` ~ `P1-3`、`P1-6`、`P1-7`、`P1-10`、`P1-12`、`P2-7` | ① 10 层 Esc 状态栈逐层单测通过；② 双端支持相同的 `L/R/O/A/...` 单键与方向键 `1px/10px` 微调（含钉图）；③ 托盘与历史拖拽反馈对齐 |
| **Batch 5（动效收口与双语）** | §4.2 & §4.7、`P1-27`、`P1-28`、`P2-3` ~ `P2-6`、`P2-12`、`P2-15`、`P2-17` | ① Windows 运行期切换系统动画开关即时生效；② 退场统一用加速曲线；③ 全仓 `≥ 10pt/epx` 且中英双语零硬编码、零截断 |

---

## 6. 提交给 Neon 与 Carbon 共同拍板的开放争议点

1. **【与 Neon 共议】选中态描边升为 `Accent@1.0` 实色在密集卡片区的视觉权重平衡：**
   - **Opus 主张**：截图工具按钮、筛选胶囊、分段选项等小控件统一用 `Accent@0.14` 底 + `1.5px Accent@1.0` 实色描边（彻底解决 `0.54` 描边在 6 套配色下 `< 3:1` 的无障碍缺陷）。
   - **待拍板分歧**：大面积历史卡片若也用 `1.5–2px Accent@1.0` 全包围实色框，在霓虹或高饱和主题下是否过重（Neon 在 `preview-themes.png` 中亦指出 2pt 亮紫框抢眼）？是否采用「小控件 `1.5px` 实色全框 + 历史大卡片 `1px Accent@0.65` 外框配左侧/顶部 `3px Accent@1.0` 指示轨」的分级方案？
2. **【与 Neon 共议】三套主按钮对比度不达标配色（`sakura` / `glassLight` / `glassDark`）的修复路径：**
   - **Opus 主张**：`sakura` 强调色加深至 `#D6336C`（`4.62:1`）、`glassLight` 调至 `#0071E3`（`4.70:1`），`glassDark` 保持 `#38A3FF` 亮蓝但把 `accentForeground` 改为深墨 `#0F1218`（`7.01:1`）。
   - **待拍板分歧**：直接加深 `sakura` 主强调色是否会削弱「绯樱粉」在浅底上的柔和调性？要不要拆分出 `accent`（装饰/描边/高亮）与 `accentSolidFill`（专供实底按钮与徽章底色）两个语义令牌，同时解决 Neon 发现的 `danger` 实底按钮白字不达标问题？
3. **【与 Carbon 共议】截图已有标注时按 `Esc` 的默认体验——「自动暂存秒退 + 提示」还是「弹窗二次确认」？**
   - **Opus 主张**：**自动写入 `CaptureMemory` 秒退 + 屏幕轻提示 `1.6s`「已暂存标注，下次截图按 `,` 恢复」**（仅当用户显式关闭了截图记忆功能时才做一次确认）。截图是每天几十次的肌肉记忆操作，每次按 Esc 弹确认框会造成严重阻塞；前提是 Windows 必须补齐 Esc 写入 `CaptureMemory`。
   - **待拍板分歧**：普通用户是否足够容易发现 `,` 恢复机制？提示条上是否需要附带一颗 `2.5s` 可点的「撤销退出」轻按钮？
4. **【与 Neon、Carbon 共议】图标按钮尺寸刻度统一 `28` 还是分层 `28 / 30 / 32`？**
   - **Opus 主张**：**按场景分两档标准刻度**——截图浮层工具栏锁 **`28×28`**（22 个按钮若扩至 30 会凭空增宽 `44px`，在小屏选区易撞边）；常规面板顶栏与设置操作钮统一 **`28×28`（mac）/ `30×30`（win）**（粗野主题 `32`），消除同一顶栏内 `24/28/30/32` 四种高度混排。
   - **待拍板分歧**：macOS 与 Windows 常规面板顶栏是否直接跨端统一为同一个尺寸（如全端 `28` + 紧凑托盘 `26`），以简化跨端组件规格？
5. **【与 Carbon 共议】截图第二行属性条中的画布套壳参数（圆角 / 内边距 / 阴影）去留：**
   - **Opus 主张**：从第二行移入第一行的「外观与边框」弹窗（同时在 Windows 端补齐对等弹窗），让第二行纯粹服务当前激活标注工具（线宽、颜色、字号、曲率），从而腾出空间将第二行字号从 `8pt` 提至 `11pt`、色板热区从 `9pt` 提至 `20–24`。
   - **待拍板分歧**：圆角和阴影也是部分用户的高频开关，移入弹窗多一次点击是否可接受？还是在未激活任何绘图工具（纯选区空闲态）时，允许第二行默认展示「圆角 / 内边距 / 阴影 / 背景预设」，一旦选中画笔/箭头再切换为工具笔触属性（上下文动态单行复用）？
6. **【与 Carbon、Neon 共议】全应用键盘焦点环样式的跨窗口统一契约：**
   - **Opus 主张**：所有自定义按钮、胶囊、色板、滑块、快捷键录入框在键盘聚焦时统一绘制 **`1px BgBase` 隔离缝 + `2px Accent@1.0` 外环**；唯一例外是历史/晾衣架/托盘的**内容卡片流**继续以强化后的 Selected 态充当焦点指示（避免列表上下键浏览时同时套两层框）。
   - **待拍板分歧**：设置窗口内的原生输入控件（macOS `TextField` / `Picker`、WinUI 原生控件系统双色焦点框）是保留各自操作系统原生焦点环，还是与自定义控件统一覆盖为主题 `Accent` 焦点环？
