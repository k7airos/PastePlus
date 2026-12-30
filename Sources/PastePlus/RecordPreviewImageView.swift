import AppKit
import IOSurface
import PastePlusCore
import QuartzCore
import SwiftUI

/// 预览用的图片解码。一次只解一张，结果放在独立页内存（`PagedBitmap`）里，不进任何系统图像缓存，谁要的谁拿着。
actor RecordPreviewDecoder {
    static let shared = RecordPreviewDecoder()

    /// - Parameter scale: 解到原图的几分之几。
    func picture(at path: String, width: Int, height: Int, scale: Double) -> PagedBitmap? {
        // 排队时可能已经切到别的记录了。
        guard !Task.isCancelled else { return nil }
        let side = max(32, Int((Double(max(width, height)) * scale).rounded(.up)))
        return PagedBitmap.decode(at: path, maxPixelSize: side)
    }

    /// 图片显示出来的尺寸，已经算上拍照方向。只读文件头。
    nonisolated static func pixelSize(at path: String) -> (width: Int, height: Int)? {
        PagedBitmap.pixelSize(at: path)
    }
}

/// 等 WindowServer 完成本帧提交、不再占用旧瓦片的 `IOSurface` 后，再主动清空其物理页，
/// 避免滚动或切图瞬间出现黑块，同时确保关窗后显存/统一内存立刻回落。
@MainActor
enum RecordPreviewSurfaceReclaimer {
    private static let purgeableVolatile: UInt32 = 1
    private static let purgeableEmpty: UInt32 = 2

    private struct Entry {
        let surface: IOSurfaceRef
        var retries: Int
    }

    private static var pending: [Entry] = []
    private static var task: Task<Void, Never>?

    static func reclaim(_ surface: IOSurfaceRef) {
        pending.append(Entry(surface: surface, retries: 0))
        schedule()
    }

    /// 关窗或释放窗口后加速清空已卸载的瓦片表面。
    static func reclaimSoon() {
        guard !pending.isEmpty else { return }
        schedule(delayMs: 120)
    }

    private static func schedule(delayMs: Int = 140) {
        guard task == nil else { return }
        task = Task { @MainActor in
            try? await Task.sleep(for: .milliseconds(delayMs))
            task = nil
            drain()
        }
    }

    private static func drain() {
        var remaining: [Entry] = []
        for var entry in pending {
            if !IOSurfaceIsInUse(entry.surface) {
                _ = IOSurfaceSetPurgeable(entry.surface, purgeableEmpty, nil)
            } else if entry.retries < 4 {
                _ = IOSurfaceSetPurgeable(entry.surface, purgeableVolatile, nil)
                entry.retries += 1
                remaining.append(entry)
            } else {
                _ = IOSurfaceSetPurgeable(entry.surface, purgeableVolatile, nil)
            }
        }
        pending = remaining
        if !pending.isEmpty {
            schedule(delayMs: 180)
        }
    }
}

struct RecordPreviewImageHost: NSViewRepresentable {
    let image: RecordPreviewImage
    let model: RecordPreviewModel

    func makeNSView(context: Context) -> RecordPreviewImageView {
        let view = RecordPreviewImageView(image: image)
        view.onResize = { [weak model] in model?.controller?.resize(for: image, zoom: $0) }
        view.targetSize = model.size
        view.onZoomChange = { [weak model] percent in
            if model?.zoomPercent != percent { model?.zoomPercent = percent }
        }
        model.surface = view
        return view
    }

    func updateNSView(_: RecordPreviewImageView, context: Context) {}

    static func dismantleNSView(_ view: RecordPreviewImageView, coordinator: ()) { view.releaseContent() }
}

/// 能缩放、平移的大图。先放卡片上现成的缩略图，再换成和窗口一样清楚的，放大时才读更细的。
///
/// 文档视图的大小就是图片的像素数，缩放交给滚动视图。图片切成小块，只给看得见的几块配图层，
/// 一万多像素高的长截图也不会一次全部送进显存。
final class RecordPreviewImageView: NSScrollView, RecordPreviewSurface {
    var onZoomChange: (Int) -> Void = { _ in }
    /// 缩放时先让窗口变成合适的大小。
    var onResize: (Double) -> Void = { _ in }
    /// 打开时窗口要变成的大小。变形途中图片跟着放大缩小，始终铺满。
    var targetSize = CGSize.zero

    private let image: RecordPreviewImage
    private let canvas: RecordPreviewCanvas
    private var isLaidOut = false
    private var isApplyingZoom = false
    private var zoomAnimation: (link: CADisplayLink, start: CFTimeInterval, from: Double, to: Double, point: NSPoint?)?
    /// 用户还没动过缩放时，窗口大小变了要跟着重新铺满。
    private var isZoomUntouched = true
    private var decodedScale = 0.0
    private var baseScale = 0.0
    private var decoding: Task<Void, Never>?
    private var requestedScale = 0.0
    private var isReleased = false

    init(image: RecordPreviewImage) {
        self.image = image
        canvas = RecordPreviewCanvas(frame: NSRect(x: 0, y: 0, width: image.width, height: image.height))
        super.init(frame: .zero)
        let clip = RecordPreviewClipView()
        clip.drawsBackground = false
        contentView = clip
        drawsBackground = false
        borderType = .noBorder
        hasVerticalScroller = true
        hasHorizontalScroller = true
        autohidesScrollers = true
        scrollerStyle = .overlay
        allowsMagnification = true
        minMagnification = 0.0001
        maxMagnification = 1000
        documentView = canvas
        clip.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(viewportChanged), name: NSView.boundsDidChangeNotification, object: clip)
        canvas.onDoubleClick = { [weak self] point in self?.toggleZoom(at: point) }
        if let cached = [320, 220, 160].lazy.compactMap({ ImagePreviewCache.cachedPreview(at: image.path, maxPixelSize: $0) }).first,
           let picture = cached.cgImage(forProposedRect: nil, context: nil, hints: nil),
           let bitmap = PagedBitmap.from(cgImage: picture) {
            canvas.showBase(bitmap)
        }
    }

    @available(*, unavailable)
    required init?(coder _: NSCoder) { fatalError() }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        if window == nil {
            stopZoomAnimation()
        }
    }

    func releaseDetail() {
        stopZoomAnimation()
        decoding?.cancel()
        decoding = nil
        canvas.clearDetail()
    }

    /// 切走了：图片和图层马上放掉，不等淡出和系统回收。
    func releaseContent() {
        guard !isReleased else { return }
        isReleased = true
        stopZoomAnimation()
        decoding?.cancel()
        decoding = nil
        onZoomChange = { _ in }
        onResize = { _ in }
        canvas.onDoubleClick = { _ in }
        NotificationCenter.default.removeObserver(self)
        canvas.showBase(nil)
    }

    override func acceptsFirstMouse(for _: NSEvent?) -> Bool { true }

    // MARK: 缩放

    private var backingScale: Double { Double(window?.backingScaleFactor ?? 2) }

    override func layout() {
        super.layout()
        guard bounds.width > 1, bounds.height > 1, targetSize.width > 1, window != nil, isZoomUntouched else { return }
        isLaidOut = true
        let zoom = image.zoom.initial * max(bounds.width / targetSize.width, bounds.height / targetSize.height)
        isApplyingZoom = true
        if abs(magnification - zoom) > zoom * 0.0001 { magnification = zoom }
        // 长图从最上面看起，别的图居中。
        let clip = contentView.bounds.size
        let origin = NSPoint(x: (CGFloat(image.width) - clip.width) / 2, y: image.zoom.isTall ? 0 : (CGFloat(image.height) - clip.height) / 2)
        contentView.scroll(to: contentView.constrainBoundsRect(NSRect(origin: origin, size: clip)).origin)
        reflectScrolledClipView(contentView)
        isApplyingZoom = false
        viewportChanged()
    }

    /// 放到指定倍数，窗口跟着变大变小。给了位置时那一点留在原处不动，否则画面中心不动。
    private func apply(_ zoom: Double, at point: NSPoint?) {
        guard let window else { return }
        let zoom = min(max(zoom, zoomRange.lowerBound), zoomRange.upperBound)
        let center = NSPoint(x: documentVisibleRect.midX, y: documentVisibleRect.midY)
        let place = point.map { window.convertPoint(toScreen: canvas.convert($0, to: nil)) }
        isApplyingZoom = true
        onResize(zoom)
        magnification = zoom
        let visible = contentView.bounds
        let kept = point ?? center
        let now = place.map { canvas.convert(window.convertPoint(fromScreen: $0), from: nil) } ?? NSPoint(x: visible.midX, y: visible.midY)
        let moved = visible.offsetBy(dx: kept.x - now.x, dy: kept.y - now.y)
        contentView.scroll(to: contentView.constrainBoundsRect(moved).origin)
        reflectScrolledClipView(contentView)
        isApplyingZoom = false
        viewportChanged()
    }

    private var zoomRange: ClosedRange<Double> {
        image.zoom.minimum...max(RecordPreviewImagePolicy.maximumZoom, image.zoom.actual * 4)
    }

    /// 捏合和滚轮直接跟手；按键、按钮和双击走一小段动画。
    private func userZoom(_ zoom: Double, at point: NSPoint? = nil, animated: Bool) {
        isZoomUntouched = false
        stopZoomAnimation()
        let zoom = min(max(zoom, zoomRange.lowerBound), zoomRange.upperBound)
        guard animated, !RecordPreviewController.reduceMotion, abs(zoom - magnification) > 0.0001 else { return apply(zoom, at: point) }
        let link = displayLink(target: self, selector: #selector(stepZoom))
        zoomAnimation = (link, CACurrentMediaTime(), magnification, zoom, point)
        link.add(to: .main, forMode: .common)
    }

    @objc private func stepZoom() {
        guard let animation = zoomAnimation else { return }
        let progress = min(1, (CACurrentMediaTime() - animation.start) / 0.16)
        let eased = 1 - pow(1 - progress, 3)
        if progress >= 1 { stopZoomAnimation() }
        apply(animation.from * pow(animation.to / animation.from, eased), at: animation.point)
    }

    private func stopZoomAnimation() {
        zoomAnimation?.link.invalidate()
        zoomAnimation = nil
    }

    func zoom(_ change: RecordPreviewZoomChange) {
        // 连着按时从上一次要到的倍数接着算。
        let current = zoomAnimation?.to ?? magnification
        switch change {
        case .larger: userZoom(current * 1.25, animated: true)
        case .smaller: userZoom(current / 1.25, animated: true)
        case .fit: userZoom(image.zoom.fit, animated: true)
        }
    }

    private func toggleZoom(at point: NSPoint) {
        userZoom(RecordPreviewImagePolicy.doubleClickZoom(current: magnification, zoom: image.zoom), at: point, animated: true)
    }

    override func scrollWheel(with event: NSEvent) {
        guard event.modifierFlags.contains(.command) else { return super.scrollWheel(with: event) }
        let delta = event.hasPreciseScrollingDeltas ? event.scrollingDeltaY * 0.01 : event.scrollingDeltaY * 0.1
        guard abs(delta) > 0.0001 else { return }
        userZoom(magnification * exp(delta), at: canvas.convert(event.locationInWindow, from: nil), animated: false)
    }

    override func magnify(with event: NSEvent) {
        guard event.magnification != 0 else { return }
        userZoom(magnification * (1 + event.magnification), at: canvas.convert(event.locationInWindow, from: nil), animated: false)
    }

    override func smartMagnify(with event: NSEvent) {
        toggleZoom(at: canvas.convert(event.locationInWindow, from: nil))
    }

    /// 滚动、缩放、窗口变大都会走到这里。
    @objc private func viewportChanged() {
        guard !isApplyingZoom, isLaidOut else { return }
        updateCanvas()
        onZoomChange(Int((settledZoom * backingScale * 100).rounded()))
        requestDetail()
    }

    /// 动画走完以后的倍数。清晰度和百分比都按它算，途中不反复读图。
    private var settledZoom: Double { isZoomUntouched ? image.zoom.initial : zoomAnimation?.to ?? magnification }

    // MARK: 清晰度

    private func updateCanvas() {
        // 正在缩小时按要到的倍数算，不为途中的几帧铺细图。
        let zoom = isZoomUntouched ? image.zoom.initial : min(magnification, settledZoom)
        canvas.updateVisible(documentVisibleRect, needsDetail: decodedScale > baseScale && RecordPreviewImagePolicy.needsMoreDetail(
            decoded: baseScale, width: Double(image.width), height: Double(image.height), zoom: zoom, scale: backingScale
        ))
    }

    private func requestDetail() {
        let (width, height) = (Double(image.width), Double(image.height))
        guard RecordPreviewImagePolicy.needsMoreDetail(decoded: max(decodedScale, requestedScale), width: width, height: height, zoom: settledZoom, scale: backingScale) else { return }
        // 第一次按窗口大小读。再放大说明要看细节，一次读到最细，免得放大一点读一次。
        let isDetail = decodedScale > 0
        let scale = RecordPreviewImagePolicy.decodeScale(width: width, height: height, zoom: isDetail ? .infinity : settledZoom, scale: backingScale)
        requestedScale = scale
        decoding?.cancel()
        let image = image
        decoding = Task { [weak self] in
            // 连着按方向键、正在捏合时先不读，停下来再说。
            try? await Task.sleep(for: .seconds(RecordPreviewImagePolicy.settleDelay))
            guard !Task.isCancelled else { return }
            let picture = await RecordPreviewDecoder.shared.picture(at: image.path, width: image.width, height: image.height, scale: scale)
            guard !Task.isCancelled, let self, !self.isReleased else { return }
            guard let picture else { return }
            decodedScale = scale
            if isDetail { canvas.showDetail(picture) } else {
                baseScale = scale
                canvas.showBase(picture)
            }
            updateCanvas()
            requestDetail()
        }
    }

    // MARK: 按键

    var hasSelection: Bool { false }
    func copySelection() {}
    func scroll(_ step: RecordPreviewKeys.Scroll) { scrollPreview(step) }

    #if PASTEPLUS_DEBUG_TOOLS
    var debugState: String {
        "zoom=\(String(format: "%.3f", magnification)) decoded=\(String(format: "%.3f", decodedScale)) pixels=\(canvas.debugSize) tiles=\(canvas.debugTiles) visible=\(NSStringFromRect(documentVisibleRect))"
    }
    #endif
}

extension NSScrollView {
    /// 预览里的翻页和逐行滚动。
    func scrollPreview(_ step: RecordPreviewKeys.Scroll) {
        guard let documentView else { return }
        let page = contentView.bounds.height
        let line = 60 / max(0.01, magnification)
        let distance = switch step {
        case .lineUp: -line
        case .lineDown: line
        case .pageUp: -(page - line)
        case .pageDown: page - line
        }
        var origin = contentView.bounds.origin
        origin.y = min(max(origin.y + distance, documentView.frame.minY), max(documentView.frame.minY, documentView.frame.maxY - page))
        contentView.scroll(to: origin)
        reflectScrolledClipView(contentView)
    }
}

/// 图片比窗口小时放在正中间。
private final class RecordPreviewClipView: NSClipView {
    override func constrainBoundsRect(_ proposed: NSRect) -> NSRect {
        var rect = super.constrainBoundsRect(proposed)
        guard let document = documentView?.frame else { return rect }
        if rect.width > document.width { rect.origin.x = document.midX - rect.width / 2 }
        if rect.height > document.height { rect.origin.y = document.midY - rect.height / 2 }
        return rect
    }
}

/// 画图片的地方。大小等于图片的像素数。
private final class RecordPreviewCanvas: NSView {
    var onDoubleClick: (NSPoint) -> Void = { _ in }

    /// 一张解好的页内存位图，按需切成独立 `IOSurface` 小块直接交给图层。
    private struct Sheet {
        var bitmap: PagedBitmap
        var tiles: [(source: CGRect, view: RecordPreviewTile?)] = []

        init(_ bitmap: PagedBitmap) {
            self.bitmap = bitmap
            let isWhole = max(bitmap.width, bitmap.height) <= RecordPreviewImagePolicy.wholeImageSide
            let columns = RecordPreviewImagePolicy.tiles(length: bitmap.width, isWhole: isWhole)
            for row in RecordPreviewImagePolicy.tiles(length: bitmap.height, isWhole: isWhole) {
                for column in columns {
                    tiles.append((CGRect(x: column.lowerBound, y: row.lowerBound, width: column.count, height: row.count), nil))
                }
            }
        }
    }

    /// 和窗口一样清楚的底图，一直垫着。
    private var base: Sheet?
    /// 放大后才读的细图，盖在底图上。缩回去时只用底图，不用把整张原图送进显存。
    private var detail: Sheet?
    private var dragStart: (mouse: NSPoint, origin: NSPoint)?

    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for _: NSEvent?) -> Bool { true }

    func showBase(_ bitmap: PagedBitmap?) {
        remove(&base)
        remove(&detail)
        base = bitmap.map(Sheet.init)
    }

    func showDetail(_ bitmap: PagedBitmap) {
        remove(&detail)
        detail = Sheet(bitmap)
    }

    func clearDetail() {
        remove(&detail)
    }

    private func remove(_ sheet: inout Sheet?) {
        sheet?.tiles.forEach { $0.view?.release() }
        sheet = nil
    }

    func updateVisible(_ visible: NSRect, needsDetail: Bool) {
        // 前后多备半屏，滚动时不会露白。
        let area = visible.insetBy(dx: -visible.width * 0.25, dy: -visible.height * 0.5)
        update(&base, area: area, isBelow: true)
        update(&detail, area: needsDetail ? area : nil, isBelow: false)
    }

    private func update(_ sheet: inout Sheet?, area: NSRect?, isBelow: Bool) {
        guard let bitmap = sheet?.bitmap, let count = sheet?.tiles.count, bounds.width > 0 else { return }
        let (scaleX, scaleY) = (bounds.width / CGFloat(bitmap.width), bounds.height / CGFloat(bitmap.height))
        for index in 0..<count {
            guard let tile = sheet?.tiles[index] else { continue }
            let source = tile.source
            let frame = NSRect(x: source.minX * scaleX, y: source.minY * scaleY, width: source.width * scaleX, height: source.height * scaleY)
            if let area, frame.intersects(area) {
                guard tile.view == nil, let surface = bitmap.makeIOSurface(crop: count == 1 ? nil : source) else { continue }
                let view = RecordPreviewTile(frame: frame, surface: surface)
                addSubview(view, positioned: isBelow ? .below : .above, relativeTo: nil)
                sheet?.tiles[index].view = view
            } else if let view = tile.view {
                view.release()
                sheet?.tiles[index].view = nil
            }
        }
    }

    // MARK: 拖动平移

    override func hitTest(_ point: NSPoint) -> NSView? {
        super.hitTest(point) == nil ? nil : self
    }

    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 { return onDoubleClick(convert(event.locationInWindow, from: nil)) }
        guard let clip = superview as? NSClipView else { return }
        dragStart = (event.locationInWindow, clip.bounds.origin)
    }

    override func mouseDragged(with event: NSEvent) {
        guard let dragStart, let clip = superview as? NSClipView, let scroll = enclosingScrollView else { return }
        NSCursor.closedHand.set()
        let zoom = scroll.magnification
        let moved = NSRect(
            x: dragStart.origin.x - (event.locationInWindow.x - dragStart.mouse.x) / zoom,
            y: dragStart.origin.y + (event.locationInWindow.y - dragStart.mouse.y) / zoom, width: clip.bounds.width, height: clip.bounds.height
        )
        clip.scroll(to: clip.constrainBoundsRect(moved).origin)
        scroll.reflectScrolledClipView(clip)
    }

    override func mouseUp(with _: NSEvent) {
        dragStart = nil
        NSCursor.arrow.set()
    }

    #if PASTEPLUS_DEBUG_TOOLS
    var debugSize: String { (detail ?? base).map { "\($0.bitmap.width)x\($0.bitmap.height)" } ?? "-" }
    var debugTiles: String {
        let tiles = (base?.tiles ?? []) + (detail?.tiles ?? [])
        return "\(tiles.filter { $0.view != nil }.count)/\(tiles.count)"
    }
    #endif
}

private final class RecordPreviewTile: NSView {
    private var surface: IOSurfaceRef?

    init(frame: NSRect, surface: IOSurfaceRef) {
        self.surface = surface
        super.init(frame: frame)
        wantsLayer = true
        layerContentsRedrawPolicy = .never
        layer?.isOpaque = false
        layer?.contents = surface
        layer?.contentsGravity = .resize
        layer?.minificationFilter = .trilinear
        layer?.magnificationFilter = .linear
        // 小块之间不做边缘柔化，否则拼缝处会透出一条细线。
        layer?.edgeAntialiasingMask = []
    }

    @available(*, unavailable)
    required init?(coder _: NSCoder) { fatalError() }

    func release() {
        layer?.contents = nil
        removeFromSuperview()
        if let surface {
            self.surface = nil
            RecordPreviewSurfaceReclaimer.reclaim(surface)
        }
    }
}
