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
    #if PASTEPLUS_DEBUG_TOOLS
    var debugState: String { get }
    #endif
}

enum RecordPreviewZoomChange { case larger, smaller, fit }

struct RecordPreviewImage: Equatable, Sendable {
    let id = UUID()
    var path: String
    var width: Int
    var height: Int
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
    var symbol = "doc"
    var tint: Color = .clear
    var title = ""
    var detail = ""

    init() {}

    @MainActor
    init(item: HistoryPanelItem) {
        tint = item.panelTint
        switch item {
        case .record(let record), .member(_, let record):
            symbol = record.kind.panelFooterIcon
            if record.kind == .file, record.filePaths.count == 1 {
                title = (record.filePaths[0] as NSString).lastPathComponent
            } else {
                title = record.kind.panelTitle
            }
            detail = record.panelRelativeAge
        case .todo(let todo): (symbol, title, detail) = ("checklist", L("待办", "Todo"), todo.createdAt.panelRelativeAge)
        case .qrCode(let code): (symbol, title, detail) = ("qrcode", L("二维码", "QR Code"), code.createdAt.panelRelativeAge)
        case .group(let summary):
            (symbol, title) = ("folder", summary.group.name)
            detail = L("\(summary.memberCount) 条", summary.memberCount == 1 ? "1 item" : "\(summary.memberCount) items")
        case .incoming(let item): (symbol, title) = ("hourglass", item.title)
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
    var prefersSource = false
    weak var controller: RecordPreviewController?
    weak var surface: RecordPreviewSurface?

    func show(_ content: RecordPreviewContent) {
        self.content = content
        revision &+= 1
        if case .image = content {} else { zoomPercent = nil }
    }

    func clear() {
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

struct RecordPreviewView: View {
    @ObservedObject var model: RecordPreviewModel

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    var body: some View {
        let _ = theme.revision
        VStack(spacing: 0) {
            header
                .frame(height: RecordPreviewLayout.headerHeight)
            Rectangle().fill(PanelDesign.hairline).frame(height: 1)
            ZStack {
                content
                    .id(model.revision)
                    .transition(.opacity)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            // 有的主题底板带网格线，垫一层实色，读长文时不受干扰。
            .background(PanelTheme.style == .glass ? NativeLiquidGlass.contentCanvasFill(for: PanelDesign.bgBase, reduceTransparency: reduceTransparency) : PanelDesign.bgBase)
            .animation(.easeOut(duration: 0.1), value: model.revision)
        }
        .clipShape(PanelChromeShape(role: .panel))
        .premiumPanelBackground()
        .appColorScheme()
        .accessibilityElement(children: .contain)
        .accessibilityLabel(L("预览", "Preview"))
    }

    private dynamic var header: ViewPart<some View> { ViewPart {
        HStack(spacing: PanelDesign.spacingS) {
            Image(appSymbol: model.header.symbol, pointSize: 13)
                .foregroundStyle(model.header.tint)
            Text(model.header.title)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(PanelDesign.textPrimary)
                .lineLimit(1)
                .truncationMode(.middle)
            Text([model.detail, model.header.detail].filter { !$0.isEmpty }.joined(separator: " · "))
                .font(.system(size: 11, weight: .medium))
                .monospacedDigit()
                .foregroundStyle(PanelDesign.textMuted)
                .lineLimit(1)
                .layoutPriority(1)
            Spacer(minLength: PanelDesign.spacingM)
            hint
            controls
            PanelToolbarIconButton(systemName: "xmark", helpText: L("关闭预览（空格）", "Close Preview (Space)"), isGhost: true) {
                model.controller?.close()
            }
        }
        .padding(.leading, PanelDesign.spacingL)
        .padding(.trailing, PanelDesign.spacingS)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .environment(\.panelCompactToolbar, true)
    } }

    /// 窄的时候先让出位置，不挤标题。
    private var hint: some View {
        ViewThatFits(in: .horizontal) {
            Text(L("方向键切换 · 回车粘贴 · 空格关闭", "Arrows to switch · Return to paste · Space to close"))
                .font(.system(size: 11))
                .foregroundStyle(PanelDesign.textMuted)
                .lineLimit(1)
                .fixedSize()
            Color.clear.frame(width: 0, height: 0)
        }
        .padding(.trailing, PanelDesign.spacingXS)
    }

    @ViewBuilder
    private var controls: some View {
        switch model.content {
        case .image:
            if let percent = model.zoomPercent {
                PanelToolbarIconButton(systemName: "minus", helpText: L("缩小（⌘−）", "Zoom Out (⌘−)"), isGhost: true) { model.surface?.zoom(.smaller) }
                Text("\(percent)%")
                    .font(.system(size: 11, weight: .medium, design: .monospaced))
                    .foregroundStyle(PanelDesign.textSecondary)
                    .frame(width: 44)
                PanelToolbarIconButton(systemName: "plus", helpText: L("放大（⌘+）", "Zoom In (⌘+)"), isGhost: true) { model.surface?.zoom(.larger) }
                PanelToolbarIconButton(
                    systemName: "arrow.up.left.and.arrow.down.right", helpText: L("适应窗口（⌘0）", "Fit to Window (⌘0)"), isGhost: true
                ) { model.surface?.zoom(.fit) }
            }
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

/// 不能直接显示内容的文件：缩略图、名称和位置，可以用默认应用打开。
private struct RecordPreviewFiles: View {
    var paths: [String]
    var summary: FileRecordSummary
    weak var controller: RecordPreviewController?

    @State private var thumbnail: NSImage?

    var body: some View {
        VStack(spacing: PanelDesign.spacingL) {
            if let thumbnail {
                Image(nsImage: thumbnail).resizable().scaledToFit().frame(maxWidth: 320, maxHeight: 320)
            } else {
                Image(appSymbol: "doc", pointSize: 24).foregroundStyle(PanelDesign.textMuted).frame(width: 160, height: 160)
            }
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
            .frame(maxWidth: RecordPreviewLayout.textColumnWidth)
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
