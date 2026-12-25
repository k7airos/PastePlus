import PastePlusCore
import SwiftUI

enum ScreenshotToolbarTooltipID: Hashable {
    case line
    case pen
    case rectangle
    case ellipse
    case arrow
    case highlighter
    case mosaic
    case spotlight
    case text
    case stepStamp
    case eraser
    case colorPicker
    case undo
    case redo
    case save
    case record
    case longScreenshot
    case ocr
    case translate
    case aiAssistant
    case pin
    case copy
    case cancel
    case appearance
    /// 主工具栏之外的纯图标控件：气泡只显示动作名和快捷键。
    case custom(title: String, shortcut: String?)
}

struct ScreenshotToolbarHotKeys: Equatable {
    let pin: String?
    let copy: String?
    let save: String?
    let longScreenshot: String?
    let ocr: String?
    let translate: String?
    let record: String?
    let colorPicker: String?
}

struct ScreenshotToolbarTooltipContent: Equatable {
    let title: String
    let detail: String
    let shortcut: String?

    static func content(
        for id: ScreenshotToolbarTooltipID,
        isPickingColor: Bool,
        isOCRPresented: Bool,
        isTranslationAvailable: Bool = true,
        hotKeys: ScreenshotToolbarHotKeys
    ) -> ScreenshotToolbarTooltipContent {
        switch id {
        case let .custom(title, shortcut):
            return ScreenshotToolbarTooltipContent(title: title, detail: "", shortcut: shortcut)
        case .appearance:
            return ScreenshotToolbarTooltipContent(
                title: L("外观与边框", "Frame & Style"),
                detail: L("背景、窗口顶栏、比例、圆角、留白、阴影与描边", "Backdrop, window bar, ratio, radius, padding, shadow and border"),
                shortcut: nil
            )
        case .line:
            return ScreenshotToolbarTooltipContent(
                title: L("直线标注", "Line"),
                detail: L("绘制直线，支持线型与序号", "Draw straight lines; hold ⇧ to snap"),
                shortcut: L("L · ⇧ 水平/竖直", "L · ⇧ Snap")
            )
        case .pen:
            return ScreenshotToolbarTooltipContent(
                title: L("画笔", "Pen"),
                detail: L("自由手绘标注，支持多种线型", "Freehand drawing with custom stroke styles"),
                shortcut: "B"
            )
        case .rectangle:
            return ScreenshotToolbarTooltipContent(
                title: L("矩形标注", "Rectangle"),
                detail: L("框选高亮区域，支持圆角与序号", "Highlight areas with corner radius and numbers"),
                shortcut: "R"
            )
        case .ellipse:
            return ScreenshotToolbarTooltipContent(
                title: L("椭圆标注", "Ellipse"),
                detail: L("绘制椭圆或正圆框选，支持线型与序号", "Draw ellipses or circles; hold ⇧ for circle"),
                shortcut: L("O · ⇧ 正圆", "O · ⇧ Circle")
            )
        case .arrow:
            return ScreenshotToolbarTooltipContent(
                title: L("箭头标注", "Arrow"),
                detail: L("绘制指向箭头，支持直线或弧形", "Point out details with straight or curved arrows"),
                shortcut: "A"
            )
        case .highlighter:
            return ScreenshotToolbarTooltipContent(
                title: L("荧光笔", "Highlighter"),
                detail: L("半透明高亮涂抹或框选，保持文字清晰", "Translucent highlight stroke or box behind ink"),
                shortcut: L("H · ⇧ 直线", "H · ⇧ Straight")
            )
        case .mosaic:
            return ScreenshotToolbarTooltipContent(
                title: L("遮挡（马赛克 / 模糊）", "Redact (Mosaic / Blur)"),
                detail: L("马赛克或高斯模糊遮挡敏感信息，可调强度", "Pixelate or Gaussian blur sensitive areas with adjustable strength"),
                shortcut: "M"
            )
        case .spotlight:
            return ScreenshotToolbarTooltipContent(
                title: L("聚光灯", "Spotlight"),
                detail: L("框选一个或多个高亮焦点，统一压暗其余背景", "Highlight one or more focus regions and uniformly dim the rest"),
                shortcut: "F"
            )
        case .text:
            return ScreenshotToolbarTooltipContent(
                title: L("文字标注", "Text"),
                detail: L("在选区添加多行文字说明，支持序号", "Add multi-line text notes with optional numbering"),
                shortcut: "T"
            )
        case .stepStamp:
            return ScreenshotToolbarTooltipContent(
                title: L("步骤序号", "Step Stamp"),
                detail: L("单击放置高对比度序号圆章，删除自动重排", "Click to place numbered step badges; auto-renumbers"),
                shortcut: "N"
            )
        case .eraser:
            return ScreenshotToolbarTooltipContent(
                title: L("橡皮擦", "Eraser"),
                detail: L("整条擦除标注，或涂抹还原选区原始画面", "Erase annotations or restore original crop pixels"),
                shortcut: "E"
            )
        case .colorPicker:
            if isPickingColor {
                return ScreenshotToolbarTooltipContent(
                    title: L("退出取色", "Exit Color Picker"),
                    detail: L("关闭取色放大镜并返回标注模式", "Close color loupe and return to annotations"),
                    shortcut: "Esc"
                )
            }
            let formatHint = L("⇧ 切换格式", "⇧ Format")
            let shortcutText = hotKeys.colorPicker.map { "\($0) · \(formatHint)" } ?? formatHint
            return ScreenshotToolbarTooltipContent(
                title: L("取色器", "Color Picker"),
                detail: L("吸取屏幕像素颜色，单击即可复制", "Sample any pixel color; click to copy"),
                shortcut: shortcutText
            )
        case .undo:
            return ScreenshotToolbarTooltipContent(
                title: L("撤销", "Undo"),
                detail: L("撤销上一步标注或样式修改", "Undo the last annotation or style change"),
                shortcut: "⌘Z"
            )
        case .redo:
            return ScreenshotToolbarTooltipContent(
                title: L("重做", "Redo"),
                detail: L("恢复已撤销的标注操作", "Restore the previously undone change"),
                shortcut: "⇧⌘Z"
            )
        case .save:
            return ScreenshotToolbarTooltipContent(
                title: L("保存图片", "Save"),
                detail: L("将当前截图导出为 PNG 文件", "Export the screenshot as a PNG file"),
                shortcut: hotKeys.save
            )
        case .record:
            return ScreenshotToolbarTooltipContent(
                title: L("区域录屏", "Record"),
                detail: L("录制选区画面并导出为 MP4 或 GIF", "Record the selected region as MP4 or GIF"),
                shortcut: hotKeys.record
            )
        case .longScreenshot:
            return ScreenshotToolbarTooltipContent(
                title: L("长截图", "Long Screenshot"),
                detail: L("滚动选区内容并自动拼接长图", "Scroll inside the region to stitch a long image"),
                shortcut: hotKeys.longScreenshot
            )
        case .ocr:
            if isOCRPresented {
                return ScreenshotToolbarTooltipContent(
                    title: L("退出文字识别", "Exit OCR"),
                    detail: L("关闭 OCR 面板并返回标注模式", "Close the OCR panel and return to annotations"),
                    shortcut: "Esc"
                )
            }
            return ScreenshotToolbarTooltipContent(
                title: L("文字识别（OCR）", "OCR Text"),
                detail: L("识别截图中的文字，支持复制与翻译", "Recognize text in the capture to copy or translate"),
                shortcut: hotKeys.ocr
            )
        case .translate:
            return ScreenshotToolbarTooltipContent(
                title: L("翻译文字", "Translate Text"),
                detail: isTranslationAvailable
                    ? L("识别并翻译选区内的文字", "Recognize and translate text in selection")
                    : L("系统翻译需要 macOS 15+，或在「设置 → 截图」选择模型端点", "Requires macOS 15+ or a model endpoint in Settings → Screenshot"),
                shortcut: isTranslationAvailable ? hotKeys.translate : nil
            )
        case .aiAssistant:
            return ScreenshotToolbarTooltipContent(
                title: L("AI 助手 (Beta)", "AI Assistant (Beta)"),
                detail: L("解释内容、敏感信息打码、按序号标注，或用一句话画框、圈、箭头", "Explain, redact, number steps, or draw boxes, circles and arrows from one sentence"),
                shortcut: "⌘K"
            )
        case .pin:
            return ScreenshotToolbarTooltipContent(
                title: L("贴图到屏幕", "Pin to Screen"),
                detail: L("将当前截图置顶悬浮在桌面上", "Float the screenshot above other windows"),
                shortcut: hotKeys.pin
            )
        case .copy:
            let copyShortcut = hotKeys.copy.map { "\($0) / ↵" } ?? "↵"
            return ScreenshotToolbarTooltipContent(
                title: L("复制到剪贴板", "Copy to Clipboard"),
                detail: L("复制截图并关闭（也可双击选区）", "Copy capture and close (or double-click selection)"),
                shortcut: copyShortcut
            )
        case .cancel:
            return ScreenshotToolbarTooltipContent(
                title: L("取消截图", "Cancel"),
                detail: L("放弃本次截图并关闭浮层", "Discard this capture and close the overlay"),
                shortcut: L("Esc / 右键", "Esc / Right-click")
            )
        }
    }
}

@MainActor
final class ScreenshotToolbarTooltipState: ObservableObject {
    @Published private(set) var presentedID: ScreenshotToolbarTooltipID?
    var buttonFrames: [ScreenshotToolbarTooltipID: CGRect] = [:]
    var toolbarFrame: CGRect = .zero

    private var hoveredID: ScreenshotToolbarTooltipID?
    private var lastDismissedAt: TimeInterval?
    private var showTask: Task<Void, Never>?

    /// Continuous dwell (pointer or keyboard focus) before showing a tooltip from idle.
    static let dwellDelayNanoseconds: UInt64 = 500_000_000
    /// Brief beat when moving directly between adjacent buttons.
    static let switchDelayNanoseconds: UInt64 = 100_000_000
    /// Grace interval to bridge the narrow gap/divider between buttons.
    static let slideGraceInterval: TimeInterval = 0.30

    func hoverChanged(id: ScreenshotToolbarTooltipID, hovering: Bool) {
        if hovering {
            hoverEnter(id)
        } else {
            hoverExit(id)
        }
    }

    func updateButtonFrame(_ frame: CGRect, for id: ScreenshotToolbarTooltipID) {
        if buttonFrames[id] != frame {
            buttonFrames[id] = frame
        }
    }

    func updateToolbarFrame(_ frame: CGRect) {
        if toolbarFrame != frame {
            toolbarFrame = frame
        }
    }

    func dismissImmediately() {
        showTask?.cancel()
        showTask = nil
        hoveredID = nil
        lastDismissedAt = nil
        if presentedID != nil {
            presentedID = nil
        }
    }

    private func hoverEnter(_ id: ScreenshotToolbarTooltipID) {
        showTask?.cancel()
        showTask = nil
        hoveredID = id

        let now = ProcessInfo.processInfo.systemUptime
        let isSliding: Bool = {
            if presentedID != nil {
                return true
            }
            if let dismissedAt = lastDismissedAt, now - dismissedAt <= Self.slideGraceInterval {
                return true
            }
            return false
        }()

        let delay = isSliding ? Self.switchDelayNanoseconds : Self.dwellDelayNanoseconds
        showTask = Task { [weak self] in
            do {
                try await Task.sleep(nanoseconds: delay)
            } catch {
                return
            }
            guard !Task.isCancelled, let self, self.hoveredID == id else { return }
            self.presentedID = id
            self.lastDismissedAt = nil
        }
    }

    private func hoverExit(_ id: ScreenshotToolbarTooltipID) {
        if hoveredID == id {
            showTask?.cancel()
            showTask = nil
            hoveredID = nil
        }
        if presentedID == id {
            presentedID = nil
            lastDismissedAt = ProcessInfo.processInfo.systemUptime
        }
    }
}

/// Custom in-overlay tooltip rendered above the `.screenSaver`-level capture panel
/// where AppKit's native `NSToolTipWindow` is occluded.
struct ScreenshotToolbarTooltipView: View {
    let content: ScreenshotToolbarTooltipContent
    let buttonFrame: CGRect
    let toolbarFrame: CGRect
    let canvasSize: CGSize

    @ObservedObject private var themeController = PanelThemeController.shared
    @State private var measuredSize: CGSize = .zero

    private let screenMargin: CGFloat = 12
    private let verticalGap: CGFloat = 8

    var body: some View {
        let _ = themeController.revision
        let position = resolvedCenter

        VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .center, spacing: 6) {
                Text(content.title)
                    .font(
                        .system(
                            size: 11,
                            weight: .semibold,
                            design: ScreenshotToolbarChrome.usesMonospacedTypography ? .monospaced : .default
                        )
                    )
                    .foregroundStyle(ScreenshotToolbarChrome.label)
                    .lineLimit(1)

                if let shortcut = content.shortcut, !shortcut.isEmpty {
                    Text(shortcut)
                        .font(.system(size: 10, weight: .medium, design: .monospaced))
                        .foregroundStyle(ScreenshotToolbarChrome.labelMuted)
                        .lineLimit(1)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 2)
                        .background(
                            PanelChromeShape(role: .capsule, corner: 4)
                                .fill(ScreenshotToolbarChrome.chipFill)
                        )
                        .overlay(
                            PanelChromeBorder(
                                role: .capsule,
                                color: ScreenshotToolbarChrome.usesStructuredChrome
                                    ? ScreenshotToolbarChrome.panelStroke
                                    : Color.clear,
                                calibrationColor: PanelDesign.accent,
                                corner: 4
                            )
                        )
                }
            }

            if !content.detail.isEmpty {
                Text(content.detail)
                    .font(.system(size: 10, weight: .regular))
                    .foregroundStyle(ScreenshotToolbarChrome.labelMuted)
                    .lineLimit(1)
            }
        }
        .fixedSize()
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .background(
            ScreenshotChromeBackground(shape: PanelChromeShape(role: .control, corner: 8), nativeCornerRadius: 8)
                .shadow(
                    color: ScreenshotToolbarChrome.shadowColor(regularOpacity: 0.38),
                    radius: ScreenshotToolbarChrome.shadowRadius(10),
                    x: ScreenshotToolbarChrome.shadowX(),
                    y: ScreenshotToolbarChrome.shadowY(4)
                )
        )
        .overlay(
            PanelChromeBorder(
                role: .control,
                color: ScreenshotToolbarChrome.panelStroke,
                calibrationColor: PanelDesign.accent,
                corner: 8
            )
        )
        .compositingGroup()
        .colorScheme(PanelTheme.preferredColorScheme)
        .onGeometryChange(for: CGSize.self) { geometry in
            geometry.size
        } action: { size in
            if measuredSize != size {
                measuredSize = size
            }
        }
        .opacity(measuredSize.width > 0 ? 1 : 0)
        .position(position)
        .allowsHitTesting(false)
        .zIndex(150)
    }

    private var resolvedCenter: CGPoint {
        let width = measuredSize.width
        let height = measuredSize.height
        let halfWidth = width / 2
        let halfHeight = height / 2

        let minX = screenMargin + halfWidth
        let maxX = canvasSize.width - screenMargin - halfWidth
        let centerX: CGFloat = minX <= maxX
            ? min(max(buttonFrame.midX, minX), maxX)
            : canvasSize.width / 2

        // 工具栏里的按钮让开整条工具栏；其他位置的按钮贴着自身显示。
        let insideToolbar = toolbarFrame.contains(CGPoint(x: buttonFrame.midX, y: buttonFrame.midY))
        let anchorTop = insideToolbar ? toolbarFrame.minY : buttonFrame.minY
        let anchorBottom = insideToolbar ? toolbarFrame.maxY : buttonFrame.maxY

        let aboveTop = anchorTop - verticalGap - height
        let centerY: CGFloat
        if aboveTop >= screenMargin {
            centerY = anchorTop - verticalGap - halfHeight
        } else {
            let belowCenter = anchorBottom + verticalGap + halfHeight
            centerY = min(belowCenter, canvasSize.height - screenMargin - halfHeight)
        }

        return CGPoint(x: centerX, y: centerY)
    }
}

private struct ScreenshotTooltipAnchor: ViewModifier {
    let id: ScreenshotToolbarTooltipID
    let state: ScreenshotToolbarTooltipState
    @FocusState private var isFocused: Bool

    func body(content: Content) -> some View {
        content
            .onGeometryChange(for: CGRect.self) { geometry in
                geometry.frame(in: .named("screenshotOverlay"))
            } action: { frame in
                state.updateButtonFrame(frame, for: id)
            }
            .onHover { hovering in
                state.hoverChanged(id: id, hovering: hovering)
            }
            .focused($isFocused)
            .onChange(of: isFocused) { _, focused in
                state.hoverChanged(id: id, hovering: focused)
            }
            .onDisappear {
                state.hoverChanged(id: id, hovering: false)
            }
    }
}

private struct ScreenshotTooltipStateKey: EnvironmentKey {
    static let defaultValue: ScreenshotToolbarTooltipState? = nil
}

extension EnvironmentValues {
    /// 截图层里可用；为 nil 时（独立窗口）退回系统提示。
    var screenshotTooltipState: ScreenshotToolbarTooltipState? {
        get { self[ScreenshotTooltipStateKey.self] }
        set { self[ScreenshotTooltipStateKey.self] = newValue }
    }
}

private struct ScreenshotTip: ViewModifier {
    let title: String
    let shortcut: String?
    @Environment(\.screenshotTooltipState) private var state

    func body(content: Content) -> some View {
        if let state {
            content
                .modifier(ScreenshotTooltipAnchor(id: .custom(title: title, shortcut: shortcut), state: state))
                .accessibilityHint(title)
        } else {
            content.help(shortcut.map { "\(title) (\($0))" } ?? title)
        }
    }
}

extension View {
    func screenshotToolbarTooltip(
        _ id: ScreenshotToolbarTooltipID,
        state: ScreenshotToolbarTooltipState
    ) -> some View {
        modifier(ScreenshotTooltipAnchor(id: id, state: state))
    }

    /// 纯图标控件的提示：截图层画应用内气泡，系统 `.help()` 在遮罩下看不见。
    func screenshotTip(_ title: String, shortcut: String? = nil) -> some View {
        modifier(ScreenshotTip(title: title, shortcut: shortcut))
    }
}
