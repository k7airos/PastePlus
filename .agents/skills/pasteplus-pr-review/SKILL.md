---
name: pasteplus-pr-review
description: >-
  PastePlus 仓库专属的 PR 审查与分支合并校验清单（覆盖 macOS SwiftUI/AppKit、Windows WinUI 3 Native AOT、跨端配置兼容、文档与发版构建脚本）。在 PastePlus 中审查 PR、合并功能分支或发布前自检时与全局 `pr-review` skill 配合使用。
---

# PastePlus PR 审查与合入检查清单

本清单补充仓库级架构红线与必跑验证命令；通用 PR 流程、合并顺序和回复规范请先遵循全局 `pr-review` skill。

## 0. 产品原则与兼容性红线（先于代码细节审查）

- **以全量兼容性为前提**：功能新增和 Bug 修复都不得以牺牲全量用户在主流生态应用（编辑器、终端、IDE、浏览器、IM、Finder/资源管理器、浮窗/启动器、全屏与多语言系统）上的默认稳定性和性能为代价。
- **区分自身缺陷与第三方软件 Bug**：当根因落在第三方闭源进程的缺陷（如跨线程竞态、全局 Hook 冲突）时，严禁为绕过单一第三方应用而替换面向全部用户的核心默认主路径（粘贴、剪贴板监听、全局热键等）。
- **不为单一第三方兼容新增设置项**：设置界面保持克制，不通过“加一个兼容开关”来兜底个别第三方软件的 workaround，避免配置膨胀与长期维护负担。
- **核心链路验证覆盖面门槛**：改动粘贴、激活、热键、剪贴板写入、拖拽等核心交互路径时，仅靠少数标准文本输入框的正向手测不足以放行，必须核查终端、IDE、Electron/Java/Qt、无独立菜单栏浮窗、未聚焦态与非中英文系统语言等场景。

## 1. macOS（`Sources/`）重点核查

- **SwiftUI 大 `body` 拆分与 Swift 6.2 兼容**：
  - `HistoryPanelView`、`ClotheslineHistoryPanelView` 等大型视图拆分计算属性时，每段链式修饰符控制在不触发类型检查超时的小规模内，且**必须核对拆分前后所有修饰符的包裹顺序严格 1:1 等价**（并逐项清点 `.onChange` / `.onAppear` / `.onDisappear` / `.animation` / `.overlay` / `.onPreferenceChange` / `#if PASTEPLUS_DEBUG_TOOLS` 数量无遗漏）。
- **状态广播与后台视图开销**：
  - 避免在切 tab、选区移动等高频交互中修改多个 `@Published` 属性引发 `AppState.objectWillChange` 双重重绘风暴；持久化快照与 UI 状态分离。
  - `MenuBarDropdownView` 等隐藏后仍驻留内存的视图，在面板不可见时不得响应后台剪贴板变更触发多页 SQLite 查询；隐藏后的分页需及时驱逐旧缓存。
- **音效与系统资源**：
  - 默认关闭（`SoundFeedbackSettings.default.isEnabled == false`），关闭态不扫盘、不实例化 `NSSound`、不唤醒音频设备；禁用或离开设置页时停止试听并清理模板缓存。
  - 目录扫描在后台线程完成，不阻塞 `@MainActor`；限制用户音频体积并封顶并发 `NSSound` 实例数；核对所有粘贴路径（含晾衣架拖拽回退）与截图/贴图下载路径无漏触发或双触发。
- **自动粘贴与辅助功能（`AXUIElement`）规范**：
  - 保持 `sendCommandV()` 为默认粘贴主路径，且严格遵守「仅在目标进程存活且确实位于前台时才发送全局按键」；任何异步重试或延迟派发任务必须纳入可取消生命周期（新粘贴取消旧任务），并在真正派发前重新校验目标进程存活与 `frontmostApplication`，防切窗误贴或双贴。
  - `completion(.pasted)` 与 `PasteTrace` 必须在粘贴动作实际派发完成后触发，并在 `PasteTrace` 中记录分支与耗时，不得提前回调导致音效/关窗错位或诊断日志失真。
  - 禁止在 `@MainActor` 主线程同步递归遍历跨进程 `AXUIElement` 树；AX 桥接值必须先做 `CFGetTypeID(...) == AXUIElementGetTypeID()` 校验（禁止 `as!` 强转）；`AXUIElementSetMessagingTimeout` 不会从父元素继承，必须逐节点设置到每个子 `AXUIElement`，防止慢响应节点触发系统默认 6 秒 IPC 阻塞。
- **调试隔离**：`ControlPlaneRouter`、`DemoSeedBuilder`、`SelfCaptureEngine` 等必须严格包裹在 `#if PASTEPLUS_DEBUG_TOOLS` 内，不得泄漏进 Release 产物。

## 2. Windows（`windows/`）重点核查

- **WinUI 3 纯代码与 100% Native AOT**：
  - 禁止引入 XAML，禁止运行时反射；JSON 序列化必须走源生成上下文（`SettingsJsonContext`），枚举解码用显式 `switch`。
- **Win11 23H2 / 系统兼容性**：
  - 严禁直接调用 `AppWindow.IsShownInSwitchers = false`，所有浮窗必须统一经由 `WindowChrome.HideFromSwitchers(...)`（支持 `WS_EX_TOOLWINDOW` 降级）。
- **UI 线程与内存生命周期**：
  - 禁止在 UI 线程逐卡同步调用 `File.Exists`（应在 `Task.Run` 预计算后传入视图）。
  - 窗口清空搜索框需使用静默设置方法（停掉防抖计时器并屏蔽 `TextChanged`），避免打开时重复 `Reload()`。
  - `HistoryWindow` 与 `TrayWindow` 共用同一份 `lastHistoryTab` 状态来源；落盘使用防抖计时器并在 `Shutdown()` 时 flush；`Destroy()` 中完整退订事件并释放计时器/CTS。
- **CI 脚本隔离（`windows/scripts/ci/*.ps1`）**：
  - 串行共享同一临时数据库目录的回归脚本，切换面板形态或收尾清理时需显式复位 `lastHistoryTab = 'all'`，避免前序脚本留下的状态污染后续用例。

## 3. 跨端配置、双语与文档

- **双向向后兼容**：`Sources/PastePlusCore/PersistentModels.swift` 与 `windows/src/PastePlus.Core/Settings/SettingsCodec.cs` 缺省字段、异常值或未知枚举均安全回落；`SettingsCodec` 保存时保留未知顶层键（含另一端特有配置）。
- **双语文案一致**：所有用户可见字符串在 macOS 使用 `L(zh, en)`、在 Windows 提供完整双语实现；双端同一概念英文用词保持统一（如收藏统一用 `Favorites`）。
- **文档同步**：面板交互、快捷键或设置项变更时，同步检查 `docs/user-guide/`，单平台独有功能明确标注适用平台（如 `（仅 macOS）`）。
- **品牌与合规**：官方 Bundle ID 保持 `local.pasteplus`，外部 PR 按 `CONTRIBUTING.md` / `TRADEMARK.md` 核对。

## 4. 构建脚本与 CI（`Scripts/`、`.github/workflows/`）

- 修改 `Scripts/build-app.sh` 时，必须确认在**不设置额外环境变量**的情况下，正式发布的 SwiftPM 参数、导出表收敛（`-exported_symbol _main`）、签名、公证与 Sparkle 注入路径与改动前**逐字节一致**。
- 涉及双架构（`arm64` + `x86_64`）处理时，`otool -l` 提取的 rpath 需 `sort -u` 去重后再执行 `install_name_tool -delete_rpath`。
- 新增社区构建 workflow 须保持仅 `workflow_dispatch` 手动触发、`permissions: contents: read`、跳过官方签名与 Sparkle 更新源。

## 5. 合并前后必跑校验

- **macOS 改动**：
  ```bash
  swift run PastePlusCoreBehaviorTests
  swift build --product PastePlus
  ```
- **Windows 改动**：
  ```bash
  bash windows/scripts/check-on-mac.sh
  ```
- **脚本 / Workflow 改动**：
  ```bash
  bash -n Scripts/build-app.sh
  ruby -ryaml -e "YAML.load_file('.github/workflows/<file>.yml')"
  ```
