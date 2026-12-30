import AppKit
import ImageIO
import PastePlusCore
import SwiftUI

/// 预览用的图片解码。一次只解一张，结果不进任何缓存，谁要的谁拿着。
actor RecordPreviewDecoder {
    static let shared = RecordPreviewDecoder()

    struct Picture: @unchecked Sendable { let image: CGImage }

    /// - Parameter scale: 解到原图的几分之几。
    func picture(at path: String, width: Int, height: Int, scale: Double) -> Picture? {
        // 排队时可能已经切到别的记录了。
        guard !Task.isCancelled else { return nil }
        return autoreleasepool {
            let side = max(32, Int((Double(max(width, height)) * scale).rounded(.up)))
            guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
                  let image = CGImageSourceCreateThumbnailAtIndex(source, 0, [
                      kCGImageSourceCreateThumbnailFromImageAlways: true,
                      kCGImageSourceCreateThumbnailWithTransform: true,
                      kCGImageSourceShouldCache: false,
                      kCGImageSourceShouldCacheImmediately: true,
                      kCGImageSourceThumbnailMaxPixelSize: side
                  ] as CFDictionary) else { return nil }
            return Picture(image: image)
        }
    }

    /// 图片显示出来的尺寸，已经算上拍照方向。只读文件头。
    nonisolated static func pixelSize(at path: String) -> (width: Int, height: Int)? {
        guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = (properties[kCGImagePropertyPixelWidth] as? NSNumber)?.intValue,
              let height = (properties[kCGImagePropertyPixelHeight] as? NSNumber)?.intValue, width > 0, height > 0 else { return nil }
        let orientation = (properties[kCGImagePropertyOrientation] as? NSNumber)?.intValue ?? 1
        return orientation >= 5 ? (height, width) : (width, height)
    }
}

struct RecordPreviewImageHost: NSViewRepresentable {
    let image: RecordPreviewImage
    let model: RecordPreviewModel

    func makeNSView(context: Context) -> RecordPreviewImageView {
        let view = RecordPreviewImageView(image: image)
        view.onZoomChange = { [weak model] percent in
            if model?.zoomPercent != percent { model?.zoomPercent = percent }
        }
        model.surface = view
        return view
    }

    func updateNSView(_: RecordPreviewImageView, context: Context) {}

    static func dismantleNSView(_ view: RecordPreviewImageView, coordinator: ()) { view.release() }
}

/// 能缩放、平移的大图。先放卡片上现成的缩略图，再换成和窗口一样清楚的，放大时才读更细的。
///
/// 文档视图的大小就是图片的像素数，缩放交给滚动视图。图片切成小块，只给看得见的几块配图层，
/// 一万多像素高的长截图也不会一次全部送进显存。
final class RecordPreviewImageView: NSScrollView, RecordPreviewSurface {
    var onZoomChange: (Int) -> Void = { _ in }

    private let image: RecordPreviewImage
    private let canvas: RecordPreviewCanvas
    private var zoomLevels: RecordPreviewImagePolicy.Zoom?
    private var isApplyingZoom = false
    /// 用户还没动过缩放时，窗口大小变了要跟着重新铺满。
    private var isZoomUntouched = true
    private var decodedScale = 0.0
    private var decoding: Task<Void, Never>?
    private var requestedScale = 0.0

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
        documentView = canvas
        clip.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(viewportChanged), name: NSView.boundsDidChangeNotification, object: clip)
        canvas.onDoubleClick = { [weak self] point in self?.toggleZoom(at: point) }
        if let cached = [320, 220, 160].lazy.compactMap({ ImagePreviewCache.cachedPreview(at: image.path, maxPixelSize: $0) }).first,
           let picture = cached.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            canvas.show(picture)
        }
    }

    @available(*, unavailable)
    required init?(coder _: NSCoder) { fatalError() }

    /// 切走了：图片和图层马上放掉，不等淡出和系统回收。
    func release() {
        decoding?.cancel()
        decoding = nil
        NotificationCenter.default.removeObserver(self)
        canvas.show(nil)
    }

    override func acceptsFirstMouse(for _: NSEvent?) -> Bool { true }

    // MARK: 缩放

    private var backingScale: Double { Double(window?.backingScaleFactor ?? 2) }

    override func layout() {
        super.layout()
        guard bounds.width > 1, bounds.height > 1, window != nil else { return }
        let inset = 12.0
        let levels = RecordPreviewImagePolicy.zoom(
            width: Double(image.width), height: Double(image.height),
            viewWidth: bounds.width - inset * 2, viewHeight: bounds.height - inset * 2, scale: backingScale
        )
        guard levels != zoomLevels else { return }
        zoomLevels = levels
        minMagnification = levels.minimum
        maxMagnification = max(RecordPreviewImagePolicy.maximumZoom, levels.actual * 4)
        guard isZoomUntouched else { return }
        apply(levels.initial)
        // 长图从最上面看起。
        contentView.scroll(to: NSPoint(x: contentView.bounds.minX, y: 0))
        reflectScrolledClipView(contentView)
        viewportChanged()
    }

    private func apply(_ zoom: Double, at point: NSPoint? = nil) {
        isApplyingZoom = true
        let zoom = min(max(zoom, minMagnification), maxMagnification)
        if let point { setMagnification(zoom, centeredAt: point) } else { magnification = zoom }
        isApplyingZoom = false
        viewportChanged()
    }

    private func userZoom(_ zoom: Double, at point: NSPoint? = nil) {
        isZoomUntouched = false
        let visible = documentVisibleRect
        apply(zoom, at: point ?? NSPoint(x: visible.midX, y: visible.midY))
    }

    func zoom(_ change: RecordPreviewZoomChange) {
        switch change {
        case .larger: userZoom(magnification * 1.25)
        case .smaller: userZoom(magnification / 1.25)
        case .fit:
            guard let zoomLevels else { return }
            userZoom(zoomLevels.fit)
        }
    }

    private func toggleZoom(at point: NSPoint) {
        guard let zoomLevels else { return }
        userZoom(RecordPreviewImagePolicy.doubleClickZoom(current: magnification, zoom: zoomLevels), at: point)
    }

    override func scrollWheel(with event: NSEvent) {
        guard event.modifierFlags.contains(.command) else { return super.scrollWheel(with: event) }
        let delta = event.hasPreciseScrollingDeltas ? event.scrollingDeltaY * 0.01 : event.scrollingDeltaY * 0.1
        guard abs(delta) > 0.0001 else { return }
        userZoom(magnification * exp(delta), at: canvas.convert(event.locationInWindow, from: nil))
    }

    override func magnify(with event: NSEvent) {
        isZoomUntouched = false
        super.magnify(with: event)
    }

    /// 滚动、缩放、窗口变大都会走到这里。
    @objc private func viewportChanged() {
        guard !isApplyingZoom, zoomLevels != nil else { return }
        canvas.updateVisible(documentVisibleRect)
        onZoomChange(Int((magnification * backingScale * 100).rounded()))
        requestDetail()
    }

    // MARK: 清晰度

    private func requestDetail() {
        let (width, height) = (Double(image.width), Double(image.height))
        guard RecordPreviewImagePolicy.needsMoreDetail(decoded: max(decodedScale, requestedScale), width: width, height: height, zoom: magnification, scale: backingScale) else { return }
        // 第一次按窗口大小读。再放大说明要看细节，一次读到最细，免得放大一点读一次。
        let isDetail = decodedScale > 0
        let scale = RecordPreviewImagePolicy.decodeScale(width: width, height: height, zoom: isDetail ? .infinity : magnification, scale: backingScale)
        requestedScale = scale
        decoding?.cancel()
        let image = image
        decoding = Task { [weak self] in
            // 连着按方向键、正在捏合时先不读，停下来再说。
            try? await Task.sleep(for: .seconds(RecordPreviewImagePolicy.settleDelay))
            guard !Task.isCancelled else { return }
            let picture = await RecordPreviewDecoder.shared.picture(at: image.path, width: image.width, height: image.height, scale: scale)
            guard !Task.isCancelled, let self else { return }
            guard let picture else { return }
            decodedScale = scale
            canvas.show(picture.image)
            canvas.updateVisible(documentVisibleRect)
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

    private var picture: CGImage?
    private var tiles: [(source: CGRect, view: RecordPreviewTile?)] = []
    private var dragStart: (mouse: NSPoint, origin: NSPoint)?

    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for _: NSEvent?) -> Bool { true }

    func show(_ picture: CGImage?) {
        tiles.forEach { $0.view?.removeFromSuperview() }
        tiles = []
        self.picture = picture
        guard let picture else { return }
        let isWhole = max(picture.width, picture.height) <= RecordPreviewImagePolicy.wholeImageSide
        let columns = RecordPreviewImagePolicy.tiles(length: picture.width, isWhole: isWhole)
        for row in RecordPreviewImagePolicy.tiles(length: picture.height, isWhole: isWhole) {
            for column in columns {
                tiles.append((CGRect(x: column.lowerBound, y: row.lowerBound, width: column.count, height: row.count), nil))
            }
        }
        if isWhole { updateVisible(bounds) }
    }

    func updateVisible(_ visible: NSRect) {
        guard let picture, bounds.width > 0 else { return }
        let (scaleX, scaleY) = (bounds.width / CGFloat(picture.width), bounds.height / CGFloat(picture.height))
        // 前后多备半屏，滚动时不会露白。
        let area = visible.insetBy(dx: -visible.width * 0.25, dy: -visible.height * 0.5)
        for index in tiles.indices {
            let source = tiles[index].source
            let frame = NSRect(x: source.minX * scaleX, y: source.minY * scaleY, width: source.width * scaleX, height: source.height * scaleY)
            if frame.intersects(area) {
                guard tiles[index].view == nil, let piece = tiles.count == 1 ? picture : picture.cropping(to: source) else { continue }
                let view = RecordPreviewTile(frame: frame, piece: piece)
                addSubview(view)
                tiles[index].view = view
            } else if let view = tiles[index].view {
                view.removeFromSuperview()
                tiles[index].view = nil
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
    var debugSize: String { picture.map { "\($0.width)x\($0.height)" } ?? "-" }
    var debugTiles: String { "\(tiles.filter { $0.view != nil }.count)/\(tiles.count)" }
    #endif
}

private final class RecordPreviewTile: NSView {
    private let piece: CGImage

    init(frame: NSRect, piece: CGImage) {
        self.piece = piece
        super.init(frame: frame)
        wantsLayer = true
        layerContentsRedrawPolicy = .never
        layer?.contents = piece
        layer?.contentsGravity = .resize
        layer?.minificationFilter = .trilinear
        layer?.magnificationFilter = .linear
        // 小块之间不做边缘柔化，否则拼缝处会透出一条细线。
        layer?.edgeAntialiasingMask = []
    }

    @available(*, unavailable)
    required init?(coder _: NSCoder) { fatalError() }
}
