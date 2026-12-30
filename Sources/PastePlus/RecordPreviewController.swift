import AppKit
import PastePlusCore
import SwiftUI
import UniformTypeIdentifiers

/// 能带着预览窗的面板。
@MainActor
protocol RecordPreviewHost: AnyObject {
    var isVisible: Bool { get }
    /// 跟着面板一起出现的窗口（记录预览）现在的位置。点在它上面不算点到了外面。
    var companionFrame: (() -> NSRect?)? { get set }
    /// 开始收起时通知，不等动画结束：跟着面板的窗口要一起走。
    var onWillHide: (() -> Void)? { get set }
    var previewStage: RecordPreviewStage? { get }
    var previewLevel: NSWindow.Level { get }
    var previewScale: CGFloat { get }
    /// 预览窗里点一下以后，按键仍然要送到面板。
    func takeKeyIfVisible()
}

/// 历史面板的预览窗：在面板让出来的那一侧，把选中的大图、长文、Markdown 放大看。
///
/// 全应用只有一个，切换记录时换内容，窗口跟着内容变大小，靠面板的那条边不动。
/// 它从不拿键盘焦点，按键都由历史面板转过来，所以面板原有的操作不受影响。
/// 内容只留当前这一条：切走就放掉，收起时立刻清空，面板收起一会儿以后连窗口也销毁。
@MainActor
final class RecordPreviewController {
    static let shared = RecordPreviewController()

    let model = RecordPreviewModel()
    private(set) var isOpen = false

    /// 从哪种面板打开的：贴边的历史面板，或者跟随光标和菜单栏下拉共用的小面板。
    enum Place { case panel, dropdown }

    private weak var panelHost: (any RecordPreviewHost)?
    private weak var dropdownHost: (any RecordPreviewHost)?
    private weak var host: (any RecordPreviewHost)?
    private var window: RecordPreviewWindow?
    private var container: PanelVibrancyContainerView?
    private var stage: RecordPreviewStage?
    private var closePanel: () -> Void = {}
    /// 正在看的内容。相同就不重新读。
    private var shown: Request?
    private var loading: Task<Void, Never>?
    /// 每次打开或收起都加一，晚到的收尾动作据此作废。
    private var generation = 0
    private var isYielding = false
    /// 第一份内容到了，窗口已经亮出来。
    private var isPresented = false
    private var controlsTimer: Task<Void, Never>?
    /// 关闭预览后若短时间内未再次打开，连同窗口与宿主视图树一并释放（即使历史面板保持打开或钉住）。
    private var windowReleaseTask: Task<Void, Never>?

    struct Request: Equatable {
        var item: HistoryPanelItem
        var query: String
    }

    private init() {
        model.controller = self
    }

    func attach(to host: any RecordPreviewHost, as place: Place) {
        if place == .panel { panelHost = host } else { dropdownHost = host }
        host.companionFrame = { [weak self, weak host] in
            guard let self, let host, self.host === host else { return nil }
            return visibleFrame
        }
        host.onWillHide = { [weak self, weak host] in
            guard let self, let host, self.host === host else { return }
            close()
        }
    }

    /// 预览是不是从这种面板打开的。收起来的另一种面板还会跟着历史记录刷新，不能动别人的预览。
    func isOpen(from place: Place) -> Bool {
        isOpen && host != nil && host === (place == .panel ? panelHost : dropdownHost)
    }

    /// 预览窗占着的地方。拎着卡片往外拖时它让开了，不算。
    var visibleFrame: NSRect? {
        guard isOpen, isPresented, !isYielding, let window else { return nil }
        return window.frame
    }

    // MARK: - 打开、切换、收起

    /// - Parameter closePanel: 从预览里打开文件以后，连同面板一起收起。
    func open(_ request: Request, from place: Place, closePanel: @escaping () -> Void) {
        guard let host = place == .panel ? panelHost : dropdownHost, host.isVisible, let stage = host.previewStage else { return }
        if isOpen, self.host !== host { close() }
        windowReleaseTask?.cancel()
        windowReleaseTask = nil
        self.host = host
        self.stage = stage
        self.closePanel = closePanel
        if !isOpen {
            isOpen = true
            isPresented = false
            isYielding = false
            generation += 1
        }
        show(request)
    }

    /// 选中了另一条，或者搜索词变了。
    func update(_ request: Request, from place: Place) {
        guard isOpen(from: place) else { return }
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
        hideControls()
        guard let window, let stage, isPresented else {
            clearPresentedContent()
            scheduleWindowRelease()
            return
        }
        isPresented = false
        window.ignoresMouseEvents = true
        let current = PanelScreenFrame(rect: window.frame)
        NSAnimationContext.runAnimationGroup { context in
            context.duration = Self.reduceMotion ? 0.08 : 0.125
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.3, 0, 1, 1)
            window.animator().alphaValue = 0
            window.animator().setFrame(NSRect(Self.reduceMotion ? current : stage.hidden(current)), display: false)
        } completionHandler: { [weak self] in
            MainActor.assumeIsolated {
                guard let self, self.generation == mine else { return }
                self.window?.orderOut(nil)
                self.clearPresentedContent()
                self.scheduleWindowRelease()
            }
        }
    }

    /// 面板收起一段时间后（或预览关闭静置后）连窗口一起销毁，释放界面和图层。
    func releaseWindow() {
        guard !isOpen else { return }
        windowReleaseTask?.cancel()
        windowReleaseTask = nil
        controlsTimer?.cancel()
        controlsTimer = nil
        loading?.cancel()
        loading = nil
        shown = nil
        closePanel = {}
        host = nil
        stage = nil
        isPresented = false
        isYielding = false
        generation += 1
        clearPresentedContent()
        if let container {
            for area in container.trackingAreas {
                container.removeTrackingArea(area)
            }
        }
        container = nil
        window?.onPress = {}
        window?.onPointer = { _ in }
        window?.contentView = nil
        window?.close()
        window = nil
        CATransaction.flush()
        RecordPreviewSurfaceReclaimer.reclaimSoon()
    }

    private func clearPresentedContent() {
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction) {
            model.clear()
        }
        if let window, !window.isVisible {
            window.contentView?.needsLayout = true
            window.contentView?.layoutSubtreeIfNeeded()
        }
        CATransaction.flush()
        RecordPreviewSurfaceReclaimer.reclaimSoon()
    }

    private func scheduleWindowRelease() {
        windowReleaseTask?.cancel()
        guard window != nil else { return }
        windowReleaseTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(3))
            guard let self, !Task.isCancelled, !self.isOpen else { return }
            self.releaseWindow()
            ProcessMemory.scheduleFreedMemoryRelief(after: 0.35)
        }
    }

    /// 拎着卡片往别处拖时预览让开，露出下面的应用。
    func setYielding(_ yielding: Bool, from place: Place) {
        guard isOpen(from: place), isYielding != yielding, let window else { return }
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
        updateBacking()
        window.invalidateShadow()
        if isOpen, case .text = model.content { reload() }
    }

    static var reduceMotion: Bool { NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }

    private func makeWindow() -> RecordPreviewWindow {
        let window = RecordPreviewWindow()
        window.onPress = { [weak self] in self?.host?.takeKeyIfVisible() }
        window.onPointer = { [weak self] in self?.pointerMoved($0) }
        let hosting = NSHostingView(rootView: RecordPreviewView(model: model))
        hosting.sizingOptions = []
        let container = PanelVibrancyContainerView(hostingView: hosting, cornerRadiusOverride: RecordPreviewView.corner)
        container.addTrackingArea(NSTrackingArea(
            rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: window, userInfo: nil
        ))
        self.container = container
        window.contentView = container
        return window
    }

    /// 图片自己就是画面，后面不垫玻璃，免得四周露出一圈。
    private func updateBacking() {
        container?.cornerOverride = RecordPreviewView.corner
        container?.applyTheme(isSuppressed: model.content.isImage)
    }

    // MARK: - 窗口大小

    /// 内容读好了：窗口变成它要的大小，再换上去。
    private func present(_ content: RecordPreviewContent) {
        guard let host, let stage = host.previewStage ?? stage else { return }
        self.stage = stage
        let window = window ?? makeWindow()
        self.window = window
        var content = content
        let size = Self.fit(&content, in: stage.region, scale: host.previewScale)
        let target = stage.frame(width: size.width, height: size.height)
        model.anchor = stage.side
        model.show(content, size: CGSize(width: target.width, height: target.height))
        updateBacking()
        guard !isPresented else {
            guard window.frame != NSRect(target) else { return }
            return move(window, to: target, duration: 0.18)
        }
        isPresented = true
        window.appearance = PanelTheme.nsAppearance
        window.level = host.previewLevel
        window.ignoresMouseEvents = false
        window.alphaValue = 0
        window.setFrame(NSRect(target), display: true)
        if !Self.reduceMotion { window.setFrameOrigin(NSRect(stage.hidden(target)).origin) }
        window.orderFrontRegardless()
        move(window, to: target, duration: 0.16)
    }

    private func move(_ window: NSWindow, to frame: PanelScreenFrame, duration: Double) {
        let mine = generation
        NSAnimationContext.runAnimationGroup { context in
            context.duration = Self.reduceMotion ? 0.08 : duration
            context.timingFunction = CAMediaTimingFunction(controlPoints: 0.32, 0.72, 0, 1)
            if !isYielding { window.animator().alphaValue = 1 }
            if Self.reduceMotion { window.setFrame(NSRect(frame), display: true) } else { window.animator().setFrame(NSRect(frame), display: true) }
        } completionHandler: { [weak self] in
            MainActor.assumeIsolated {
                guard let self, self.generation == mine else { return }
                self.window?.invalidateShadow()
            }
        }
    }

    private static func fit(_ content: inout RecordPreviewContent, in region: PanelScreenFrame, scale: CGFloat) -> (width: Double, height: Double) {
        switch content {
        case .image(var image):
            let zoom = RecordPreviewImagePolicy.zoom(
                width: Double(image.width), height: Double(image.height), maxWidth: region.width, maxHeight: region.height, scale: scale
            )
            image.zoom = zoom
            content = .image(image)
            return imageSize(image, zoom: zoom.initial, in: region)
        case .text(let body):
            return RecordPreviewTextView.fittingSize(of: body, maxWidth: min(region.width, RecordPreviewLayout.textWidth), maxHeight: region.height)
        case .files(let paths, let summary):
            let size = NSHostingView(rootView: RecordPreviewFiles(paths: paths, summary: summary, controller: nil)).fittingSize
            return (size.width, size.height)
        case .none, .message: return (320, 160)
        }
    }

    private static func imageSize(_ image: RecordPreviewImage, zoom: Double, in region: PanelScreenFrame) -> (width: Double, height: Double) {
        RecordPreviewImagePolicy.windowSize(width: Double(image.width), height: Double(image.height), zoom: zoom, maxWidth: region.width, maxHeight: region.height)
    }

    /// 用户放大、缩小图片时窗口立刻跟上。
    func resize(for image: RecordPreviewImage, zoom: Double) {
        guard isOpen, isPresented, let window, let stage,
              case .image(let current) = model.content, current.path == image.path else { return }
        let size = Self.imageSize(image, zoom: zoom, in: stage.region)
        let frame = NSRect(stage.frame(width: size.width, height: size.height))
        guard window.frame != frame else { return }
        // 打开的动画还没走完时，先让它停下。
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0
            window.animator().setFrame(frame, display: false)
        }
        window.setFrame(frame, display: false)
        window.contentView?.layoutSubtreeIfNeeded()
    }

    // MARK: - 浮在内容上的按钮

    /// 鼠标动了才出现，停下一会儿就收起，不挡着看。
    private func pointerMoved(_ location: NSPoint?) {
        guard isOpen, let window, let location else { return hideControls() }
        let strip = 56.0
        let isOnControls = model.anchor == .above ? location.y < strip : location.y > window.frame.height - strip
        showControls(for: isOnControls ? nil : 1.6)
    }

    /// - Parameter seconds: 为空表示一直显示，直到鼠标移开。
    func showControls(for seconds: Double?) {
        controlsTimer?.cancel()
        controlsTimer = nil
        if !model.showsControls { model.showsControls = true }
        guard let seconds else { return }
        controlsTimer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled else { return }
            self?.hideControls()
        }
    }

    private func hideControls() {
        controlsTimer?.cancel()
        controlsTimer = nil
        if model.showsControls { model.showsControls = false }
    }

    // MARK: - 按键

    var hasSelectedText: Bool { isOpen && model.surface?.hasSelection == true }

    func perform(_ action: RecordPreviewKeys.Action) {
        switch action {
        case .toggle: break
        case .close: close()
        case .zoomIn: zoom(.larger)
        case .zoomOut: zoom(.smaller)
        case .zoomToFit: zoom(.fit)
        case .copySelection: model.surface?.copySelection()
        case .scroll(let step): model.surface?.scroll(step)
        }
    }

    /// 用按键缩放时鼠标不在窗口上，把倍数亮出来看一眼。
    private func zoom(_ change: RecordPreviewZoomChange) {
        guard model.content.isImage else { return }
        model.surface?.zoom(change)
        if controlsTimer != nil || !model.showsControls { showControls(for: 1.2) }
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
            self.present(content)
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
        return "open \(model.header.fileName) | \(model.header.detail) \(model.detail) | \(model.content.debugName) | \(model.surface?.debugState ?? "-")"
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
    /// 鼠标在窗口里动了；移出去时为空。
    var onPointer: (NSPoint?) -> Void = { _ in }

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

    override func mouseMoved(with event: NSEvent) { onPointer(event.locationInWindow) }
    override func mouseExited(with _: NSEvent) { onPointer(nil) }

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
