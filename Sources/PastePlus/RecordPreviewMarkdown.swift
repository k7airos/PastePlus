import AppKit
import PastePlusCore
import SwiftUI

extension NSAttributedString.Key {
    /// 这一段背后要画的东西，值是 `RecordPreviewBlock`。
    static let previewBlock = NSAttributedString.Key("pasteplus.previewBlock")
    /// 只为了显示加进去的字符，复制时去掉。
    static let previewFold = NSAttributedString.Key("pasteplus.previewFold")
}

/// 预览正文的配色，按打开时的主题取一份，带到后台排版用。
struct RecordPreviewStyle: @unchecked Sendable {
    var text: NSColor
    var muted: NSColor
    var link: NSColor
    var fill: NSColor
    var line: NSColor
    var match: NSColor

    @MainActor
    static var current: RecordPreviewStyle {
        RecordPreviewStyle(
            text: NSColor(PanelDesign.textPrimary), muted: NSColor(PanelDesign.textMuted), link: NSColor(PanelDesign.accent),
            fill: NSColor(PanelDesign.textPrimary).withAlphaComponent(0.06), line: NSColor(PanelDesign.textPrimary).withAlphaComponent(0.16),
            match: NSColor(PanelDesign.warning).withAlphaComponent(0.35)
        )
    }

    static let size: CGFloat = 14
    static let lineHeight: CGFloat = 22
    static func font(_ size: CGFloat = size, _ weight: NSFont.Weight = .regular) -> NSFont { .systemFont(ofSize: size, weight: weight) }
    static func code(_ size: CGFloat = 13) -> NSFont { .monospacedSystemFont(ofSize: size, weight: .regular) }
    /// 中文没有斜体字形，把字倾斜一点来代替。
    static func slanted(_ font: NSFont) -> NSFont {
        var slant = CGAffineTransform(a: 1, b: 0, c: 0.2, d: 1, tx: 0, ty: 0)
        return CTFontCreateCopyWithAttributes(font as CTFont, font.pointSize, &slant, nil) as NSFont
    }
}

/// 把文字排成预览里的样子。只读文字：网络图片不加载，HTML 当普通文字显示。
enum RecordPreviewMarkdown {
    static func plain(_ text: String, link: String?, style: RecordPreviewStyle) -> NSAttributedString {
        let paragraph = NSMutableParagraphStyle()
        paragraph.minimumLineHeight = RecordPreviewStyle.lineHeight
        let result = NSMutableAttributedString(string: text, attributes: [
            .font: RecordPreviewStyle.font(), .foregroundColor: style.text, .paragraphStyle: paragraph
        ])
        if let link, let url = URL(string: link) {
            let range = (text as NSString).range(of: link)
            if range.location != NSNotFound { result.addAttributes([.link: url, .foregroundColor: style.link], range: range) }
        }
        return result
    }

    /// 太长的行折开。加进去的换行带着记号，复制时会去掉。
    static func foldLongLines(in text: NSMutableAttributedString) {
        for position in RecordPreviewText.foldPositions(in: text.string).reversed() {
            var attributes = text.attributes(at: position, effectiveRange: nil)
            attributes[.previewFold] = true
            text.insert(NSAttributedString(string: "\n", attributes: attributes), at: position)
        }
    }

    static func copyableText(_ selection: NSAttributedString) -> String {
        let text = NSMutableAttributedString(attributedString: selection)
        text.enumerateAttribute(.previewFold, in: NSRange(location: 0, length: text.length), options: .reverse) { value, range, _ in
            if value != nil { text.deleteCharacters(in: range) }
        }
        return text.string.replacingOccurrences(of: "\u{2028}", with: "\n")
    }

    static func build(_ text: String, style: RecordPreviewStyle) -> NSAttributedString? {
        let options = AttributedString.MarkdownParsingOptions(
            allowsExtendedAttributes: false, interpretedSyntax: .full, failurePolicy: .returnPartiallyParsedIfPossible
        )
        guard let parsed = try? AttributedString(markdown: frontMatterAsCode(text), options: options) else { return nil }
        let builder = Builder(style: style)
        builder.add(parsed)
        return builder.output.length > 0 ? builder.output : nil
    }

    /// 文章开头两行 `---` 之间的资料不是正文，照原样放进代码框。
    private static func frontMatterAsCode(_ text: String) -> String {
        guard text.hasPrefix("---\n"), let end = text.range(of: "\n---\n", range: text.index(text.startIndex, offsetBy: 3)..<text.endIndex) else { return text }
        let start = text.index(text.startIndex, offsetBy: 4)
        guard start <= end.lowerBound else { return text }
        return "```\n\(text[start..<end.lowerBound])\n```\n\n\(text[end.upperBound...])"
    }
}

private final class Builder {
    let output = NSMutableAttributedString()
    private let style: RecordPreviewStyle
    private var shownItems = Set<Int>()
    /// 上一段是列表：列表各项挨得近，后面接别的内容时要多空一点。
    private var isAfterList = false
    private var table: Table?

    private struct Table {
        var id: Int
        var indent: CGFloat
        var quoteDepth: Int
        /// 按行、列排好的内容，第一行是表头。
        var rows: [(id: Int, cells: [NSAttributedString])] = []
    }

    init(style: RecordPreviewStyle) { self.style = style }

    func add(_ parsed: AttributedString) {
        var current: PresentationIntent?
        var piece = NSMutableAttributedString()
        for run in parsed.runs {
            let intent = run.presentationIntent
            if intent?.components.first?.identity != current?.components.first?.identity {
                flush(piece, current)
                (piece, current) = (NSMutableAttributedString(), intent)
            }
            piece.append(inline(String(parsed[run.range].characters), run))
        }
        flush(piece, current)
        finishTable()
        // 最后一段后面不留空行。
        if output.string.hasSuffix("\n") { output.deleteCharacters(in: NSRange(location: output.length - 1, length: 1)) }
    }

    // MARK: 行内

    private func inline(_ text: String, _ run: AttributedString.Runs.Run) -> NSAttributedString {
        let marks = run.inlinePresentationIntent ?? []
        // 原文里换了行，这里也换行：聊天和笔记里的换行多半是有意的。
        if marks.contains(.softBreak) || marks.contains(.lineBreak) { return NSAttributedString(string: "\u{2028}", attributes: [.font: RecordPreviewStyle.font()]) }
        var attributes: [NSAttributedString.Key: Any] = [.foregroundColor: style.text]
        var font = RecordPreviewStyle.font()
        if marks.contains(.code) {
            font = RecordPreviewStyle.code()
            attributes[.backgroundColor] = style.fill
        } else if marks.contains(.stronglyEmphasized) {
            font = RecordPreviewStyle.font(RecordPreviewStyle.size, .semibold)
        }
        if marks.contains(.emphasized) { font = RecordPreviewStyle.slanted(font) }
        if marks.contains(.strikethrough) { attributes[.strikethroughStyle] = NSUnderlineStyle.single.rawValue }
        attributes[.font] = font
        if let link = run.link {
            attributes[.link] = link
            attributes[.foregroundColor] = style.link
        }
        if run.imageURL != nil {
            attributes[.foregroundColor] = style.muted
            return NSAttributedString(string: L("[图片：\(text)]", "[Image: \(text)]"), attributes: attributes)
        }
        return NSAttributedString(string: text, attributes: attributes)
    }

    // MARK: 段落

    private func flush(_ piece: NSMutableAttributedString, _ intent: PresentationIntent?) {
        guard piece.length > 0 else { return }
        let components = intent?.components ?? []
        var quoteDepth = 0
        var lists: [Bool] = []
        var item: (id: Int, ordinal: Int)?
        var tableID: Int?, rowID: Int?, column = 0
        var isCode = false, isRule = false, level = 0
        for component in components {
            switch component.kind {
            case .header(let value): level = value
            case .codeBlock: isCode = true
            case .thematicBreak: isRule = true
            case .blockQuote: quoteDepth += 1
            case .orderedList: lists.append(true)
            case .unorderedList: lists.append(false)
            case .listItem(let ordinal): if item == nil { item = (component.identity, ordinal) }
            case .table: tableID = component.identity
            case .tableHeaderRow, .tableRow: rowID = component.identity
            case .tableCell(let index): column = index
            default: break
            }
        }
        let indent = CGFloat(quoteDepth) * 16 + CGFloat(lists.count) * 22
        if isAfterList, lists.isEmpty, level == 0 { gap(8, quoteDepth: 0) }
        isAfterList = !lists.isEmpty

        if let tableID, let rowID {
            if table?.id != tableID {
                finishTable()
                table = Table(id: tableID, indent: indent, quoteDepth: quoteDepth)
            }
            var rows = table?.rows ?? []
            if rows.last?.id != rowID { rows.append((rowID, [])) }
            // 空单元格不会出现在结果里，补上才能对齐。
            while rows[rows.count - 1].cells.count < column { rows[rows.count - 1].cells.append(NSAttributedString()) }
            rows[rows.count - 1].cells.append(piece)
            table?.rows = rows
            return
        }
        finishTable()

        if isRule { return append(NSAttributedString(string: " "), .rule, indent: indent, quoteDepth: quoteDepth, before: 6, after: 6) }
        if isCode { return appendCode(piece.string, indent: indent, quoteDepth: quoteDepth) }
        if level > 0 {
            let size: CGFloat = [22, 18, 16, 14][min(level, 4) - 1]
            piece.enumerateAttribute(.font, in: NSRange(location: 0, length: piece.length)) { value, range, _ in
                let isMono = (value as? NSFont)?.isFixedPitch == true
                piece.addAttribute(.font, value: isMono ? RecordPreviewStyle.code(size - 1) : RecordPreviewStyle.font(size, .semibold), range: range)
            }
            return append(piece, .plain, indent: indent, quoteDepth: quoteDepth, before: output.length == 0 ? 0 : 14, after: 8, lineHeight: size + 8)
        }
        guard let item, let isOrdered = lists.first else {
            if quoteDepth > 0 { piece.addAttribute(.foregroundColor, value: style.muted, range: NSRange(location: 0, length: piece.length)) }
            return append(piece, .plain, indent: indent, quoteDepth: quoteDepth, after: 10)
        }
        // 一项里有好几段时，只有第一段带圆点或编号。
        guard shownItems.insert(item.id).inserted else { return append(piece, .plain, indent: indent, quoteDepth: quoteDepth, after: 4) }
        var marker = isOrdered ? "\(item.ordinal)." : (lists.count.isMultiple(of: 2) ? "◦" : "•")
        if piece.string.hasPrefix("[ ] ") || piece.string.lowercased().hasPrefix("[x] ") {
            marker = piece.string.hasPrefix("[ ]") ? "☐" : "☑"
            piece.deleteCharacters(in: NSRange(location: 0, length: 4))
        }
        piece.insert(NSAttributedString(string: "\(marker)\t", attributes: [.font: RecordPreviewStyle.font(), .foregroundColor: style.muted]), at: 0)
        append(piece, .plain, indent: indent, quoteDepth: quoteDepth, hanging: 22, after: 4)
    }

    private func append(
        _ text: NSAttributedString, _ kind: RecordPreviewBlock.Kind, isFirst: Bool = true, isLast: Bool = true, indent: CGFloat, quoteDepth: Int,
        hanging: CGFloat = 0, padding: CGFloat = 0, before: CGFloat = 0, after: CGFloat = 0, lineHeight: CGFloat = RecordPreviewStyle.lineHeight, tabs: [CGFloat] = []
    ) {
        let paragraph = NSMutableParagraphStyle()
        paragraph.minimumLineHeight = lineHeight
        paragraph.firstLineHeadIndent = indent - hanging + padding
        paragraph.headIndent = indent + padding
        paragraph.tailIndent = -padding
        paragraph.paragraphSpacingBefore = before
        paragraph.paragraphSpacing = after
        if hanging > 0 { paragraph.tabStops = [NSTextTab(textAlignment: .left, location: indent)] }
        if !tabs.isEmpty { paragraph.tabStops = tabs.map { NSTextTab(textAlignment: .left, location: $0) } }
        let line = NSMutableAttributedString(attributedString: text)
        line.append(NSAttributedString(string: "\n", attributes: [.font: RecordPreviewStyle.font()]))
        let range = NSRange(location: 0, length: line.length)
        line.addAttribute(.paragraphStyle, value: paragraph, range: range)
        if kind != .plain || quoteDepth > 0 {
            line.addAttribute(.previewBlock, value: RecordPreviewBlock(
                kind: kind, isFirst: isFirst, isLast: isLast, indent: indent, quoteDepth: quoteDepth, fill: style.fill, line: style.line
            ), range: range)
        }
        output.append(line)
    }

    /// 段落之间空出一小段。底色块的上下间距要在底色之外，不能用段落自己的间距。
    private func gap(_ height: CGFloat, quoteDepth: Int) {
        let paragraph = NSMutableParagraphStyle()
        (paragraph.minimumLineHeight, paragraph.maximumLineHeight) = (height, height)
        var attributes: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 1), .paragraphStyle: paragraph, .previewFold: true]
        if quoteDepth > 0 {
            attributes[.previewBlock] = RecordPreviewBlock(kind: .plain, indent: 0, quoteDepth: quoteDepth, fill: style.fill, line: style.line)
        }
        output.append(NSAttributedString(string: "\n", attributes: attributes))
    }

    private func appendCode(_ code: String, indent: CGFloat, quoteDepth: Int) {
        var lines = code.components(separatedBy: "\n")
        if lines.count > 1, lines.last?.isEmpty == true { lines.removeLast() }
        gap(4, quoteDepth: quoteDepth)
        for (index, line) in lines.enumerated() {
            let (isFirst, isLast) = (index == 0, index == lines.count - 1)
            append(
                NSAttributedString(string: line, attributes: [.font: RecordPreviewStyle.code(), .foregroundColor: style.text]), .code,
                isFirst: isFirst, isLast: isLast, indent: indent, quoteDepth: quoteDepth, padding: 12,
                before: isFirst ? 8 : 0, after: isLast ? 8 : 0, lineHeight: 20
            )
        }
        gap(12, quoteDepth: quoteDepth)
    }

    // MARK: 表格

    private func finishTable() {
        guard let table else { return }
        self.table = nil
        let columns = table.rows.map(\.cells.count).max() ?? 0
        guard columns > 0 else { return }
        let rows = table.rows.enumerated().map { index, row in
            (0..<columns).map { column -> NSAttributedString in
                let cell = NSMutableAttributedString(attributedString: column < row.cells.count ? row.cells[column] : NSAttributedString())
                if index == 0 { cell.addAttribute(.font, value: RecordPreviewStyle.font(13, .semibold), range: NSRange(location: 0, length: cell.length)) }
                return cell
            }
        }
        gap(4, quoteDepth: table.quoteDepth)
        let widths = (0..<columns).map { column in rows.map { $0[column].size().width.rounded(.up) }.max() ?? 0 }
        let available = RecordPreviewLayout.textColumnWidth - table.indent - 24
        if widths.reduce(0, +) + CGFloat(columns - 1) * 24 <= available {
            appendGrid(rows, widths: widths, table)
        } else {
            appendList(rows, table)
        }
        gap(12, quoteDepth: table.quoteDepth)
    }

    private func appendGrid(_ rows: [[NSAttributedString]], widths: [CGFloat], _ table: Table) {
        var tabs: [CGFloat] = []
        var x = table.indent + 12
        for width in widths.dropLast() {
            x += width + 24
            tabs.append(x)
        }
        for (index, row) in rows.enumerated() {
            let line = NSMutableAttributedString()
            for (column, cell) in row.enumerated() {
                if column > 0 { line.append(NSAttributedString(string: "\t", attributes: [.font: RecordPreviewStyle.font()])) }
                line.append(cell)
            }
            append(line, index == 0 ? .tableHeader : .tableRow, indent: table.indent, quoteDepth: table.quoteDepth, padding: 12, before: 5, after: 5, tabs: tabs)
        }
    }

    /// 放不下的宽表格：每一行写成「列名：内容」，不用横向滚动也不会截断。
    private func appendList(_ rows: [[NSAttributedString]], _ table: Table) {
        guard let header = rows.first else { return }
        for row in rows.dropFirst() {
            for (column, cell) in row.enumerated() where cell.length > 0 {
                let line = NSMutableAttributedString(
                    string: header[column].string + L("：", ": "), attributes: [.font: RecordPreviewStyle.font(13, .semibold), .foregroundColor: style.muted]
                )
                line.append(cell)
                let isLast = column == row.count - 1
                append(line, isLast ? .tableRow : .plain, indent: table.indent, quoteDepth: table.quoteDepth, padding: 12, before: 3, after: isLast ? 10 : 3)
            }
        }
    }
}
