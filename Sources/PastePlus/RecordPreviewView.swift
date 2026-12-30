import AppKit
import PastePlusCore
import SwiftUI

/// 预览里能滚动、缩放的那一块。按键由历史面板转过来，再交给它。
@MainActor
protocol RecordPreviewSurface: AnyObject {
    var hasSelection: Bool { get }
    func scroll(_ step: RecordPreviewKeys.Scroll)
    func zoom(_ change: RecordPreviewZoomChange)
    func copySelection()
    /// 切到下一条记录时先放掉全尺寸高清底图，避免淡出过渡期间两张大图同时占内存。
    func releaseDetail()
    /// 预览关闭或销毁时立刻卸掉像素缓冲与图层。
    func releaseContent()
    #if PASTEPLUS_DEBUG_TOOLS
    var debugState: String { get }
    #endif
}

extension RecordPreviewSurface {
    func releaseDetail() {}
}

enum RecordPreviewZoomChange { case larger, smaller, fit }

struct RecordPreviewImage: Equatable, Sendable {
    let id = UUID()
    var path: String
    var width: Int
    var height: Int
    /// 按窗口能用的地方算出来的缩放倍数。
    var zoom = RecordPreviewImagePolicy.Zoom(fit: 1, initial: 1, actual: 1, isTall: false)
}

/// 排好版的文字。生成以后不再改动，可以跨线程传。
struct RecordPreviewBody: @unchecked Sendable {
    let id = UUID()
    var text: NSAttributedString
    var firstMatch: NSRange?
    var count: Int
    /// 是 Markdown，能在排版和原文之间切换。
    var canFormat: Bool
    var isFormatted: Bool
    var isTruncated: Bool
}

enum RecordPreviewContent: Sendable {
    case none
    case image(RecordPreviewImage)
    case text(RecordPreviewBody)
    case files([String], FileRecordSummary)
    case message(symbol: String, text: String)

    var isImage: Bool {
        if case .image = self { true } else { false }
    }

    var isNone: Bool {
        if case .none = self { true } else { false }
    }

    #if PASTEPLUS_DEBUG_TOOLS
    var debugName: String {
        switch self {
        case .none: "none"
        case .image(let image): "image \(image.width)x\(image.height)"
        case .text(let body): "text \(body.text.length) formatted=\(body.isFormatted) canFormat=\(body.canFormat) match=\(body.firstMatch.map { "\($0.location)" } ?? "-")"
        case .files(let paths, _): "files \(paths.count)"
        case .message(_, let text): "message \(text)"
        }
    }
    #endif
}

struct RecordPreviewHeader {
    var fileName = ""
    var detail = ""

    init() {}

    @MainActor
    init(item: HistoryPanelItem) {
        switch item {
        case .record(let record), .member(_, let record):
            if record.kind == .file, record.filePaths.count == 1 { fileName = (record.filePaths[0] as NSString).lastPathComponent }
            detail = record.panelRelativeAge
        case .todo(let todo): detail = todo.createdAt.panelRelativeAge
        case .qrCode(let code): detail = code.createdAt.panelRelativeAge
        case .group(let summary): fileName = summary.group.name
        case .incoming(let item): fileName = item.title
        }
    }
}

@MainActor
final class RecordPreviewModel: ObservableObject {
    @Published var header = RecordPreviewHeader()
    @Published private(set) var content = RecordPreviewContent.none
    /// 每换一次内容加一，画面据此淡入淡出。
    @Published private(set) var revision = 0
    @Published var zoomPercent: Int?
    /// 这份内容要的窗口大小。窗口变形途中内容按它排版，不会跟着反复折行。
    @Published private(set) var size = CGSize.zero
    @Published var anchor = RecordPreviewSide.above
    @Published var showsControls = false
    var prefersSource = false
    weak var controller: RecordPreviewController?
    weak var surface: RecordPreviewSurface?

    func show(_ content: RecordPreviewContent, size: CGSize) {
        surface?.releaseDetail()
        self.content = content
        self.size = size
        revision &+= 1
        if case .image = content {} else { zoomPercent = nil }
    }

    func clear() {
        surface?.releaseContent()
        content = .none
        revision &+= 1
        zoomPercent = nil
        surface = nil
    }

    /// 标题后面的说明：图片尺寸、字数。
    var detail: String {
        switch content {
        case .image(let image): "\(image.width) × \(image.height)"
        case .text(let body):
            body.isTruncated
                ? L("只显示开头 \(body.count) 字", "First \(body.count) chars only")
                : L("\(body.count) 个字符", "\(body.count) chars")
        case .files(let paths, let summary):
            paths.count == 1 ? [summary.typeTitle, summary.sizeText].compactMap(\.self).joined(separator: " · ") : L("\(paths.count) 个项目", "\(paths.count) items")
        case .none, .message: ""
        }
    }
}

// MARK: - 界面

/// 图片铺满整个窗口，没有标题栏和底板；文字类用面板同款的底。
/// 说明和按钮是一枚浮在上面的小条，鼠标动了才出现。
struct RecordPreviewView: View {
    @ObservedObject var model: RecordPreviewModel

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    /// 和面板里的卡片同一个圆角，看起来像卡片放大了。
    static var corner: CGFloat { PanelDesign.cardCorner }

    var body: some View {
        let _ = theme.revision
        let shape = PanelChromeShape(role: .card, corner: Self.corner)
        ZStack(alignment: model.anchor.windowAlignment) {
            content
                .id(model.revision)
                .transition(.opacity)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: model.anchor.windowAlignment)
        .animation(model.content.isNone ? nil : .easeOut(duration: 0.12), value: model.revision)
        .background { backdrop }
        .overlay(alignment: model.anchor.controlsAlignment(isImage: model.content.isImage)) { controls }
        .clipShape(shape)
        .overlay {
            if model.content.isImage || !(PanelTheme.usesNativeLiquidGlass && !reduceTransparency) {
                PanelChromeBorder(role: .card, color: PanelDesign.borderSubtle, calibrationColor: PanelDesign.accent, corner: Self.corner)
                    .allowsHitTesting(false)
            }
        }
        .appColorScheme()
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L("预览", "Preview"))
    }

    /// 图片后面只垫一层纯色，给透明的图和细长条用；文字用面板自己的底。
    @ViewBuilder
    private var backdrop: some View {
        if model.content.isImage {
            ViewportBackdropColor.solid(PanelDesign.bgElevated)
        } else {
            PanelBackdrop(level: .elevated)
        }
    }

    // MARK: 浮条

    private var controls: some View {
        // 旁白用户没有鼠标悬停，一直留着。
        let isShown = model.showsControls || NSWorkspace.shared.isVoiceOverEnabled
        // 窗口很小时先去掉说明，再去掉缩放，关闭按钮总在。
        let isCompact = !model.content.isImage && model.size.height < RecordPreviewLayout.compactHeight
        return Group {
            if isCompact {
                controlBar { EmptyView() }
            } else {
                ViewThatFits(in: .horizontal) {
                    controlBar { info; actions }
                    controlBar { actions }
                    controlBar { EmptyView() }
                }
            }
        }
        .padding(PanelDesign.spacingS)
        .opacity(isShown ? 1 : 0)
        .allowsHitTesting(isShown)
        .animation(.easeOut(duration: 0.12), value: isShown)
    }

    private func controlBar(@ViewBuilder _ items: () -> some View) -> some View {
        HStack(spacing: PanelDesign.spacingXS) {
            items()
            PanelToolbarIconButton(systemName: "xmark", helpText: L("关闭预览（空格）", "Close Preview (Space)"), isGhost: true) {
                model.controller?.close()
            }
        }
        .padding(PanelDesign.spacingXS)
        .fixedSize()
        .background {
            PanelSurfaceFill(role: .capsule, color: PanelDesign.bgElevated, glassLayer: .control, nativeLayer: .toolbar)
        }
        .overlay { PanelChromeBorder(role: .capsule, color: PanelDesign.borderSubtle, calibrationColor: PanelDesign.accent) }
        .environment(\.panelCompactToolbar, true)
    }

    private var info: some View {
        Text([model.header.fileName, model.detail, model.header.detail].filter { !$0.isEmpty }.joined(separator: " · "))
            .font(.system(size: 11, weight: .medium))
            .monospacedDigit()
            .foregroundStyle(PanelDesign.textSecondary)
            .lineLimit(1)
            .padding(.leading, PanelDesign.spacingS)
            .padding(.trailing, PanelDesign.spacingXS)
    }

    @ViewBuilder
    private var actions: some View {
        switch model.content {
        case .image:
            PanelToolbarIconButton(systemName: "minus", helpText: L("缩小（⌘−）", "Zoom Out (⌘−)"), isGhost: true) { model.surface?.zoom(.smaller) }
            Text("\(model.zoomPercent ?? 100)%")
                .font(.system(size: 11, weight: .medium, design: .monospaced))
                .foregroundStyle(PanelDesign.textPrimary)
                .frame(width: 40)
            PanelToolbarIconButton(systemName: "plus", helpText: L("放大（⌘+）", "Zoom In (⌘+)"), isGhost: true) { model.surface?.zoom(.larger) }
            PanelToolbarIconButton(
                systemName: "arrow.up.left.and.arrow.down.right", helpText: L("完整显示（⌘0）", "Show Whole Image (⌘0)"), isGhost: true
            ) { model.surface?.zoom(.fit) }
        case .text(let body) where body.canFormat:
            Button(body.isFormatted ? L("看原文", "Show Source") : L("看排版", "Show Formatted")) {
                model.controller?.showSource(body.isFormatted)
            }
            .buttonStyle(CapsuleActionButtonStyle())
        default:
            EmptyView()
        }
    }

    @ViewBuilder
    private var content: some View {
        switch model.content {
        case .none:
            Color.clear
        case .image(let image):
            RecordPreviewImageHost(image: image, model: model)
                .accessibilityLabel(L("图片预览", "Image Preview"))
        case .text(let body):
            RecordPreviewTextHost(content: body, model: model)
                .frame(width: model.size.width, height: model.size.height)
        case .files(let paths, let summary):
            RecordPreviewFiles(paths: paths, summary: summary, controller: model.controller)
        case .message(let symbol, let text):
            VStack(spacing: PanelDesign.spacingM) {
                Image(appSymbol: symbol, pointSize: 24).foregroundStyle(PanelDesign.textMuted)
                Text(text).font(PanelDesign.bodyFont).foregroundStyle(PanelDesign.textMuted)
            }
        }
    }
}

private extension RecordPreviewSide {
    /// 窗口靠着面板的那条边不动，内容也从那边排起。
    var windowAlignment: Alignment {
        switch self {
        case .above: .bottom
        case .below: .top
        case .left: .topTrailing
        case .right: .topLeading
        }
    }

    /// 浮条放在不会随窗口变形移动的位置，连点放大时按钮不跑。文字靠右，少挡一点正文。
    func controlsAlignment(isImage: Bool) -> Alignment {
        switch self {
        case .above: isImage ? .bottom : .bottomTrailing
        case .below: isImage ? .top : .topTrailing
        case .left: .topTrailing
        case .right: isImage ? .topLeading : .topTrailing
        }
    }
}

/// 不能直接显示内容的文件：缩略图、名称和位置，可以用默认应用打开。
struct RecordPreviewFiles: View {
    var paths: [String]
    var summary: FileRecordSummary
    weak var controller: RecordPreviewController?

    @State private var thumbnail: NSImage?

    var body: some View {
        VStack(spacing: PanelDesign.spacingL) {
            // 位置先占好，缩略图晚到时窗口不用再变。
            ZStack {
                if let thumbnail {
                    Image(nsImage: thumbnail).resizable().scaledToFit()
                } else {
                    Image(appSymbol: "doc", pointSize: 24).foregroundStyle(PanelDesign.textMuted)
                }
            }
            .frame(width: 240, height: 200)
            VStack(spacing: PanelDesign.spacingXS) {
                ForEach(Array(paths.prefix(12).enumerated()), id: \.offset) { _, path in
                    Text(path)
                        .font(.system(size: 12))
                        .foregroundStyle(PanelDesign.textSecondary)
                        .lineLimit(1)
                        .truncationMode(.middle)
                }
                if paths.count > 12 {
                    Text(L("还有 \(paths.count - 12) 个", "\(paths.count - 12) more")).font(.system(size: 11)).foregroundStyle(PanelDesign.textMuted)
                }
            }
            .frame(width: 400)
            if summary.firstExists, let path = paths.first {
                let url = URL(fileURLWithPath: path)
                HStack(spacing: PanelDesign.spacingS) {
                    Button(L("在访达中显示", "Show in Finder")) { controller?.revealFile(url) }
                        .buttonStyle(CapsuleActionButtonStyle())
                    if paths.count == 1 {
                        Button(L("打开", "Open")) { controller?.openFile(url) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    }
                }
            } else {
                Text(summary.typeTitle).font(PanelDesign.bodyFont).foregroundStyle(PanelDesign.warning)
            }
        }
        .padding(PanelDesign.spacing2XL)
        .task {
            guard let path = paths.first else { return }
            thumbnail = await FileRecordSupport.thumbnail(for: path, exists: summary.firstExists, side: 320).image
        }
    }
}
