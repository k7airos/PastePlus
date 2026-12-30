import AppKit
import PastePlusCore
import SwiftUI

struct RecordPreviewTextHost: NSViewRepresentable {
    let content: RecordPreviewBody
    let model: RecordPreviewModel

    func makeNSView(context: Context) -> RecordPreviewTextView {
        let view = RecordPreviewTextView(content: content)
        model.surface = view
        return view
    }

    func updateNSView(_: RecordPreviewTextView, context: Context) {}

    static func dismantleNSView(_ view: RecordPreviewTextView, coordinator: ()) { view.releaseContent() }
}

/// 长文预览。用新版文字排版，只排看得见的部分，几百万字也不会先卡一下。
final class RecordPreviewTextView: NSScrollView, RecordPreviewSurface, NSTextViewDelegate, @preconcurrency NSTextLayoutManagerDelegate {
    private let textView = RecordPreviewTextContent(usingTextLayoutManager: true)
    private var pendingMatch: NSRange?
    /// 还没滚动过。排版完成前高度是估的，会把开头顶出去，这时要拉回来。
    private var isAtStart = true

    init(content: RecordPreviewBody) {
        pendingMatch = content.firstMatch
        super.init(frame: .zero)
        drawsBackground = false
        borderType = .noBorder
        hasVerticalScroller = true
        autohidesScrollers = true
        scrollerStyle = .overlay
        textView.isEditable = false
        textView.isSelectable = true
        textView.isRichText = true
        textView.drawsBackground = false
        textView.isVerticallyResizable = true
        textView.isHorizontallyResizable = false
        textView.autoresizingMask = [.width]
        textView.minSize = .zero
        textView.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: .greatestFiniteMagnitude)
        textView.textContainer?.widthTracksTextView = true
        textView.linkTextAttributes = [.cursor: NSCursor.pointingHand]
        textView.delegate = self
        textView.textLayoutManager?.delegate = self
        textView.textStorage?.setAttributedString(content.text)
        textView.setAccessibilityLabel(L("文字预览", "Text Preview"))
        documentView = textView
    }

    @available(*, unavailable)
    required init?(coder _: NSCoder) { fatalError() }

    func releaseContent() {
        textView.delegate = nil
        textView.textLayoutManager?.delegate = nil
        textView.textStorage?.setAttributedString(NSAttributedString())
        documentView = nil
    }

    override func reflectScrolledClipView(_ clip: NSClipView) {
        super.reflectScrolledClipView(clip)
        guard isAtStart, clip.bounds.minY != 0, NSEvent.pressedMouseButtons == 0 else { return }
        clip.scroll(to: .zero)
    }

    override func layout() {
        super.layout()
        guard bounds.width > 1 else { return }
        // 栏宽固定，窗口更宽时两边留白。
        let inset = RecordPreviewLayout.textInset
        let side = max(inset, ((bounds.width - RecordPreviewLayout.textColumnWidth) / 2).rounded(.down))
        if textView.textContainerInset.width != side { textView.textContainerInset = NSSize(width: side, height: inset) }
        guard let match = pendingMatch, window != nil else {
            if isAtStart, contentView.bounds.minY != 0 { contentView.scroll(to: .zero) }
            return
        }
        isAtStart = false
        pendingMatch = nil
        // 排版完成后才知道第一处在哪里。
        Task { [weak self] in
            await Task.yield()
            self?.reveal(match)
        }
    }

    /// 刚好装下这些字的窗口：几句话就是一张小卡片，长文才用满高度。
    static func fittingSize(of body: RecordPreviewBody, maxWidth: Double, maxHeight: Double) -> (width: Double, height: Double) {
        // 这么长一定超出屏幕，不用真的排一遍。
        guard body.text.length <= 6000 else { return (maxWidth, maxHeight) }
        let view = RecordPreviewTextView(content: body)
        defer { view.releaseContent() }
        view.frame = NSRect(x: 0, y: 0, width: maxWidth, height: maxHeight)
        view.layoutSubtreeIfNeeded()
        guard let manager = view.textView.textLayoutManager else { return (maxWidth, maxHeight) }
        manager.ensureLayout(for: manager.documentRange)
        let used = manager.usageBoundsForTextContainer
        let margin = RecordPreviewLayout.textInset * 2
        let height = min(maxHeight, (used.height + margin).rounded(.up))
        // 排了版的有表格和代码底色，保持整栏宽。
        guard !body.isFormatted else { return (maxWidth, height) }
        // 只有几行字时右边给关闭按钮留个位置，浮出来不压字。
        let button = height < RecordPreviewLayout.compactHeight ? RecordPreviewLayout.textInset : 0
        return (min(maxWidth, max(RecordPreviewLayout.minimumWidth, (used.maxX + 12 + margin + button).rounded(.up))), height)
    }

    /// 滚到第一处匹配，放在窗口上方三分之一处。
    private func reveal(_ range: NSRange) {
        guard range.upperBound <= textView.string.utf16.count else { return }
        // 前面还没排版的部分高度是估的，第一次滚过去以后再校一次。
        for _ in 0..<2 {
            guard let manager = textView.textLayoutManager, let content = manager.textContentManager,
                  let start = content.location(content.documentRange.location, offsetBy: range.location),
                  let end = content.location(start, offsetBy: range.length), let target = NSTextRange(location: start, end: end) else { return }
            manager.ensureLayout(for: target)
            var top: CGFloat?
            manager.enumerateTextSegments(in: target, type: .standard, options: []) { _, frame, _, _ in
                top = frame.minY
                return false
            }
            guard let top else { return }
            let y = top + textView.textContainerInset.height - contentView.bounds.height / 3
            contentView.scroll(to: NSPoint(x: 0, y: min(max(0, y), max(0, textView.frame.height - contentView.bounds.height))))
            reflectScrolledClipView(contentView)
            layoutSubtreeIfNeeded()
        }
    }

    // MARK: 按键

    var hasSelection: Bool { textView.selectedRange().length > 0 }
    func zoom(_: RecordPreviewZoomChange) {}
    func scroll(_ step: RecordPreviewKeys.Scroll) {
        isAtStart = false
        scrollPreview(step)
    }

    override func scrollWheel(with event: NSEvent) {
        isAtStart = false
        super.scrollWheel(with: event)
    }

    func copySelection() { textView.copy(nil) }

    #if PASTEPLUS_DEBUG_TOOLS
    var debugState: String {
        "text height=\(Int(textView.frame.height)) offset=\(Int(contentView.bounds.minY)) selection=\(textView.selectedRange()) textkit2=\(textView.textLayoutManager != nil)"
    }
    func debugSelect(_ range: NSRange) { textView.setSelectedRange(range) }
    #endif

    // MARK: 链接和底色

    /// 复制来的内容不一定可信，只打开网页和邮件地址。
    func textView(_: NSTextView, clickedOnLink link: Any, at _: Int) -> Bool {
        let url = link as? URL ?? (link as? String).flatMap(URL.init(string:))
        if let url, ["http", "https", "mailto"].contains(url.scheme?.lowercased()) { NSWorkspace.shared.open(url) }
        return true
    }

    func textLayoutManager(_: NSTextLayoutManager, textLayoutFragmentFor _: NSTextLocation, in element: NSTextElement) -> NSTextLayoutFragment {
        guard let text = (element as? NSTextParagraph)?.attributedString, text.length > 0,
              let block = text.attribute(.previewBlock, at: 0, effectiveRange: nil) as? RecordPreviewBlock else {
            return NSTextLayoutFragment(textElement: element, range: element.elementRange)
        }
        return RecordPreviewBlockFragment(element, block: block)
    }
}

private final class RecordPreviewTextContent: NSTextView {
    /// 预览窗不拿焦点，第一下点击就要能选字。
    override func acceptsFirstMouse(for _: NSEvent?) -> Bool { true }

    /// 复制出去的是原来的文字：为了显示而折开的长行要接回去。
    override func copy(_: Any?) {
        guard let storage = textStorage, selectedRange().length > 0 else { return }
        let text = RecordPreviewMarkdown.copyableText(storage.attributedSubstring(from: selectedRange()))
        _ = ClipboardCoordinator.shared.writeString(text, policy: .share)
    }

    override func validateMenuItem(_ item: NSMenuItem) -> Bool {
        item.action == #selector(NSText.copy(_:)) ? selectedRange().length > 0 : super.validateMenuItem(item)
    }
}

// MARK: - 段落底色

/// 一段文字背后要画的东西：代码底色、引用竖线、分隔线、表格线。
final class RecordPreviewBlock: NSObject, @unchecked Sendable {
    enum Kind { case plain, code, rule, tableHeader, tableRow }

    let kind: Kind
    let isFirst: Bool
    let isLast: Bool
    let indent: CGFloat
    let quoteDepth: Int
    let fill: NSColor
    let line: NSColor

    init(kind: Kind, isFirst: Bool = true, isLast: Bool = true, indent: CGFloat, quoteDepth: Int, fill: NSColor, line: NSColor) {
        (self.kind, self.isFirst, self.isLast) = (kind, isFirst, isLast)
        (self.indent, self.quoteDepth, self.fill, self.line) = (indent, quoteDepth, fill, line)
    }
}

private final class RecordPreviewBlockFragment: NSTextLayoutFragment {
    private let block: RecordPreviewBlock

    init(_ element: NSTextElement, block: RecordPreviewBlock) {
        self.block = block
        super.init(textElement: element, range: element.elementRange)
    }

    @available(*, unavailable)
    required init?(coder _: NSCoder) { fatalError() }

    /// 整栏宽，坐标以这一段的左上角为原点。
    private var area: CGRect {
        let container = textLayoutManager?.textContainer
        let padding = container?.lineFragmentPadding ?? 5
        let width = (container?.size.width ?? layoutFragmentFrame.width) - padding * 2
        return CGRect(x: padding - layoutFragmentFrame.minX, y: 0, width: width, height: layoutFragmentFrame.height)
    }

    override var renderingSurfaceBounds: CGRect { super.renderingSurfaceBounds.union(area) }

    override func draw(at point: CGPoint, in context: CGContext) {
        let area = area.offsetBy(dx: point.x, dy: point.y)
        context.saveGState()
        for depth in 0..<block.quoteDepth {
            context.setFillColor(block.line.cgColor)
            context.fill(CGRect(x: area.minX + CGFloat(depth) * 16, y: area.minY, width: 3, height: area.height))
        }
        let body = CGRect(x: area.minX + block.indent, y: area.minY, width: max(0, area.width - block.indent), height: area.height)
        switch block.kind {
        case .plain: break
        case .code:
            context.setFillColor(block.fill.cgColor)
            context.addPath(Self.panel(body, top: block.isFirst ? 6 : 0, bottom: block.isLast ? 6 : 0))
            context.fillPath()
        case .rule:
            context.setFillColor(block.line.cgColor)
            context.fill(CGRect(x: body.minX, y: body.midY.rounded(), width: body.width, height: 1))
        case .tableHeader, .tableRow:
            if block.kind == .tableHeader {
                context.setFillColor(block.fill.cgColor)
                context.fill(body)
            }
            context.setFillColor(block.line.cgColor)
            context.fill(CGRect(x: body.minX, y: body.maxY - 1, width: body.width, height: 1))
        }
        context.restoreGState()
        super.draw(at: point, in: context)
    }

    private static func panel(_ rect: CGRect, top: CGFloat, bottom: CGFloat) -> CGPath {
        let path = CGMutablePath()
        path.move(to: CGPoint(x: rect.minX + top, y: rect.minY))
        path.addArc(tangent1End: CGPoint(x: rect.maxX, y: rect.minY), tangent2End: CGPoint(x: rect.maxX, y: rect.maxY), radius: top)
        path.addArc(tangent1End: CGPoint(x: rect.maxX, y: rect.maxY), tangent2End: CGPoint(x: rect.minX, y: rect.maxY), radius: bottom)
        path.addArc(tangent1End: CGPoint(x: rect.minX, y: rect.maxY), tangent2End: CGPoint(x: rect.minX, y: rect.minY), radius: bottom)
        path.addArc(tangent1End: CGPoint(x: rect.minX, y: rect.minY), tangent2End: CGPoint(x: rect.maxX, y: rect.minY), radius: top)
        path.closeSubpath()
        return path
    }
}
