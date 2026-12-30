import AppKit
import PastePlusCore
import SwiftUI
import UniformTypeIdentifiers

/// 历史面板的预览窗：在面板让出来的那一侧，把选中的大图、长文、Markdown 放大看。
///
/// 全应用只有一个，切换记录时窗口不动、只换内容。它从不拿键盘焦点，按键都由历史面板转过来，
/// 所以面板原有的操作不受影响。内容只留当前这一条：切走就放掉，收起时立刻清空，
/// 面板收起一会儿以后连窗口也销毁。
@MainActor
final class RecordPreviewController {
    static let shared = RecordPreviewController()

    let model = RecordPreviewModel()
    private(set) var isOpen = false

    private weak var host: FloatingPanelController?
    private var window: RecordPreviewWindow?
    private var container: PanelVibrancyContainerView?
    private var edge = PanelEdge.bottom
    private var closePanel: () -> Void = {}
    /// 正在看的内容。相同就不重新读。
    private var shown: Request?
    private var loading: Task<Void, Never>?
    /// 每次打开或收起都加一，晚到的收尾动作据此作废。
    private var generation = 0
    private var isYielding = false

    struct Request: Equatable {
        var item: HistoryPanelItem
        var query: String
    }

    private init() {
        model.controller = self
    }

    func attach(to host: FloatingPanelController) {
        self.host = host
        host.companionFrame = { [weak self] in self?.visibleFrame }
        host.onWillHide = { [weak self] in self?.close() }
    }

    /// 预览窗占着的地方。拎着卡片往外拖时它让开了，不算。
    var visibleFrame: NSRect? {
        guard isOpen, !isYielding, let window else { return nil }
        return window.frame
    }

    // MARK: - 打开、切换、收起

    /// - Parameter closePanel: 从预览里打开文件以后，连同面板一起收起。
    func open(_ request: Request, edge: PanelEdge, closePanel: @escaping () -> Void) {
        guard let host, host.isVisible, let place = host.restingPlace else { return }
        self.edge = edge
        self.closePanel = closePanel
        let isFirst = !isOpen
        isOpen = true
        show(request)
        guard isFirst else { return }

        generation += 1
        isYielding = false
        let window = window ?? makeWindow()
        self.window = window
        applyTheme()
        let target = RecordPreviewLayout.frame(panel: PanelScreenFrame(rect: place.frame), edge: edge, screen: PanelScreenFrame(rect: place.screen))
        let start = Self.reduceMotion ? target : RecordPreviewLayout.hiddenFrame(target, edge: edge)
        window.ignoresMouseEvents = false
        window.alphaValue = 0
        window.setFrame(NSRect(target), display: true)
        window.setFrameOrigin(NSRect(start).origin)
        window.orderFrontRegardless()
        NSAnimationContext.runAnimationGroup { context in
            context.duration = Self.reduceMotion ? 0.08 : 0.16
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.32, 0.72, 0, 1)
            window.animator().alphaValue = 1
            window.animator().setFrame(NSRect(target), display: false)
        }
    }

    /// 选中了另一条，或者搜索词变了。
    func update(_ request: Request) {
        guard isOpen else { return }
        show(request)
    }

    func close() {
        guard isOpen else { return }
        isOpen = false
        generation += 1
        let mine = generation
        loading?.cancel()
        loading = nil
        shown = nil
        closePanel = {}
        guard let window else { return model.clear() }
        window.ignoresMouseEvents = true
        let frame = NSRect(Self.reduceMotion ? PanelScreenFrame(rect: window.frame) : RecordPreviewLayout.hiddenFrame(PanelScreenFrame(rect: window.frame), edge: edge))
        NSAnimationContext.runAnimationGroup { context in
            context.duration = Self.reduceMotion ? 0.08 : 0.125
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.3, 0, 1, 1)
            window.animator().alphaValue = 0
            window.animator().setFrame(frame, display: false)
        } completionHandler: { [weak self] in
            MainActor.assumeIsolated {
                guard let self, self.generation == mine else { return }
                self.window?.orderOut(nil)
                self.model.clear()
            }
        }
    }

    /// 面板收起一段时间后连窗口一起销毁，释放界面和图层。
    func releaseWindow() {
        guard !isOpen else { return }
        generation += 1
        model.clear()
        container = nil
        window?.contentView = nil
        window?.close()
        window = nil
    }

    /// 拎着卡片往别处拖时预览让开，露出下面的应用。
    func setYielding(_ yielding: Bool) {
        guard isOpen, isYielding != yielding, let window else { return }
        isYielding = yielding
        window.ignoresMouseEvents = yielding
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.1
            window.animator().alphaValue = yielding ? 0 : 1
        }
    }

    /// 换主题后窗口跟着换，正文里的颜色也要重新生成。
    func applyTheme() {
        guard let window else { return }
        window.appearance = PanelTheme.nsAppearance
        container?.applyTheme()
        window.invalidateShadow()
        if isOpen, case .text = model.content { reload() }
    }

    private static var reduceMotion: Bool { NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }

    private func makeWindow() -> RecordPreviewWindow {
        let window = RecordPreviewWindow()
        window.onPress = { [weak self] in self?.host?.takeKeyIfVisible() }
        let hosting = NSHostingView(rootView: RecordPreviewView(model: model))
        hosting.sizingOptions = []
        let container = PanelVibrancyContainerView(hostingView: hosting)
        self.container = container
        window.contentView = container
        return window
    }

    // MARK: - 按键

    var hasSelectedText: Bool { isOpen && model.surface?.hasSelection == true }

    func perform(_ action: RecordPreviewKeys.Action) {
        switch action {
        case .toggle: break
        case .close: close()
        case .zoomIn: model.surface?.zoom(.larger)
        case .zoomOut: model.surface?.zoom(.smaller)
        case .zoomToFit: model.surface?.zoom(.fit)
        case .copySelection: model.surface?.copySelection()
        case .scroll(let step): model.surface?.scroll(step)
        }
    }

    // MARK: - 内容

    private func show(_ request: Request) {
        guard shown != request else { return }
        // 同一条记录只是排序、收藏变了，不重新读，正在看的位置也不动。
        if let shown, shown.query == request.query, shown.item.id == request.item.id, Self.sameContent(shown.item, request.item) {
            self.shown = request
            return
        }
        if shown?.item.id != request.item.id { model.prefersSource = false }
        shown = request
        reload()
    }

    private static func sameContent(_ a: HistoryPanelItem, _ b: HistoryPanelItem) -> Bool {
        guard let a = a.record, let b = b.record else { return false }
        return a.contentHash == b.contentHash && a.text == b.text && a.imagePath == b.imagePath
    }

    func showSource(_ source: Bool) {
        guard model.prefersSource != source else { return }
        model.prefersSource = source
        reload()
    }

    private func reload() {
        guard let shown else { return }
        loading?.cancel()
        let job = RecordPreviewLoader.Job(
            source: RecordPreviewLoader.source(of: shown.item), query: shown.query,
            prefersSource: model.prefersSource, style: RecordPreviewStyle.current
        )
        model.header = RecordPreviewHeader(item: shown.item)
        loading = Task { [weak self] in
            let content = await RecordPreviewLoader.load(job)
            guard !Task.isCancelled, let self, self.isOpen, self.shown?.item.id == shown.item.id else { return }
            self.model.show(content)
        }
    }

    // MARK: - 文件

    func openFile(_ url: URL) {
        let closePanel = closePanel
        NSWorkspace.shared.open(url)
        closePanel()
    }

    func revealFile(_ url: URL) {
        let closePanel = closePanel
        NSWorkspace.shared.activateFileViewerSelecting([url])
        closePanel()
    }

    #if PASTEPLUS_DEBUG_TOOLS
    var debugWindow: NSWindow? { window }
    var debugState: String {
        guard isOpen else { return "closed" }
        return "open \(model.header.title) | \(model.header.detail) \(model.detail) | \(model.content.debugName) | \(model.surface?.debugState ?? "-")"
    }
    #endif
}

extension NSRect {
    init(_ frame: PanelScreenFrame) {
        self.init(x: frame.x, y: frame.y, width: frame.width, height: frame.height)
    }
}

/// 预览窗不拿焦点：搜索框的光标、方向键和回车都留在历史面板里。
final class RecordPreviewWindow: NSPanel {
    var onPress: () -> Void = {}

    init() {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .floating
        hidesOnDeactivate = false
        isReleasedWhenClosed = false
        animationBehavior = .none
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        title = L("预览", "Preview")
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }

    override func sendEvent(_ event: NSEvent) {
        super.sendEvent(event)
        if event.type == .leftMouseUp { onPress() }
    }
}

// MARK: - 读取

/// 预览内容都在后台读取和排版，主线程只负责显示。
enum RecordPreviewLoader {
    enum Source: Sendable {
        case text(String, link: String?)
        case image(String)
        case files([String])
        case message(symbol: String, text: String)
    }

    struct Job: Sendable {
        var source: Source
        var query: String
        var prefersSource: Bool
        var style: RecordPreviewStyle
    }

    @MainActor
    static func source(of item: HistoryPanelItem) -> Source {
        switch item {
        case .record(let record), .member(_, let record):
            switch record.kind {
            case .image: return record.imagePath.map(Source.image) ?? .message(symbol: "photo.badge.exclamationmark", text: L("图片文件不可用", "Image unavailable"))
            case .file: return .files(record.filePaths)
            case .link: return .text(record.text ?? record.urlString ?? record.preview, link: record.urlString)
            case .text: return .text(record.text ?? record.preview, link: nil)
            }
        case .todo(let todo):
            return .text(todo.detail.isEmpty ? todo.title : "\(todo.title)\n\n\(todo.detail)", link: nil)
        case .qrCode(let code):
            return .image(code.imagePath)
        case .group:
            return .message(symbol: "folder", text: L("按空格或回车打开这个收藏夹", "Press Space or Return to open this collection"))
        case .incoming:
            return .message(symbol: "hourglass", text: L("传完后才能查看", "Available once the transfer finishes"))
        }
    }

    static func load(_ job: Job) async -> RecordPreviewContent {
        await Task.detached(priority: .userInitiated) { content(job) }.value
    }

    private static func content(_ job: Job) -> RecordPreviewContent {
        switch job.source {
        case .message(let symbol, let text): return .message(symbol: symbol, text: text)
        case .text(let text, let link): return self.text(text, link: link, isMarkdownFile: false, isTruncated: false, job)
        case .image(let path): return image(path) ?? .message(symbol: "photo.badge.exclamationmark", text: L("图片文件不可用", "Image unavailable"))
        case .files(let paths): return files(paths, job)
        }
    }

    private static func image(_ path: String) -> RecordPreviewContent? {
        guard let size = RecordPreviewDecoder.pixelSize(at: path) else { return nil }
        return .image(RecordPreviewImage(path: path, width: size.width, height: size.height))
    }

    private static func text(_ text: String, link: String?, isMarkdownFile: Bool, isTruncated: Bool, _ job: Job) -> RecordPreviewContent {
        let isMarkdown = link == nil && (isMarkdownFile || RecordPreviewText.looksLikeMarkdown(text))
        let canFormat = isMarkdown && text.utf16.count <= RecordPreviewText.maximumFormattedLength
        var body: NSAttributedString?
        if canFormat, !job.prefersSource { body = RecordPreviewMarkdown.build(text, style: job.style) }
        let isFormatted = body != nil
        let result = NSMutableAttributedString(attributedString: body ?? RecordPreviewMarkdown.plain(text, link: link, style: job.style))
        RecordPreviewMarkdown.foldLongLines(in: result)
        let matches = RecordPreviewText.matches(of: job.query, in: result.string)
        for range in matches { result.addAttribute(.backgroundColor, value: job.style.match, range: range) }
        return .text(RecordPreviewBody(
            text: result, firstMatch: matches.first, count: text.count, canFormat: canFormat, isFormatted: isFormatted, isTruncated: isTruncated
        ))
    }

    private static func files(_ paths: [String], _ job: Job) -> RecordPreviewContent {
        let summary = FileRecordSupport.summary(for: paths)
        guard paths.count == 1, let path = paths.first, summary.firstExists else { return .files(paths, summary) }
        let type = (try? URL(fileURLWithPath: path).resourceValues(forKeys: [.contentTypeKey]))?.contentType
        if type?.conforms(to: .image) == true { return image(path) ?? .files(paths, summary) }
        let isMarkdown = RecordPreviewText.isMarkdownFile(path)
        let isText = type.map { $0.conforms(to: .text) && !$0.conforms(to: .rtf) } ?? false
        let isLog = ["log", "toml", "lock", "ini", "conf", "env"].contains((path as NSString).pathExtension.lowercased())
        guard isMarkdown || isText || isLog, let handle = FileHandle(forReadingAtPath: path) else { return .files(paths, summary) }
        defer { try? handle.close() }
        let limit = RecordPreviewText.maximumFileBytes
        guard let data = try? handle.read(upToCount: limit + 1), !data.isEmpty else { return .files(paths, summary) }
        let isTruncated = data.count > limit
        guard let text = RecordPreviewText.decode(isTruncated ? data.prefix(limit) : data, isTruncated: isTruncated) else { return .files(paths, summary) }
        return self.text(text, link: nil, isMarkdownFile: isMarkdown, isTruncated: isTruncated, job)
    }
}
