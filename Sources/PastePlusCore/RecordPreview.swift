import Foundation

// 历史面板的预览窗：位置、按键、图片解码尺寸和文字识别。
// 这里只有规则，不碰界面，两端的行为测试都从这里取值。

// MARK: - 位置

public enum RecordPreviewLayout {
    public static let maximumWidth: Double = 960
    /// 预览窗和历史面板之间、和屏幕边缘之间的留白。
    public static let gap: Double = 12
    public static let sideMargin: Double = 24
    /// 矮屏幕上也要留出能看的高度，此时允许盖住面板一点。
    public static let minimumHeight: Double = 220
    public static let headerHeight: Double = 44
    /// 打开、收起时朝面板方向滑动的距离。
    public static let slideDistance: Double = 16
    /// 文字栏宽：一行太长不好读。
    public static let textColumnWidth: Double = 680

    /// 预览窗在面板让出来的那一侧居中，高度用满剩余空间。
    /// 面板贴在屏幕底部时在它上方，贴在顶部时在它下方；切换记录时位置不变。
    public static func frame(panel: PanelScreenFrame, edge: PanelEdge, screen: PanelScreenFrame) -> PanelScreenFrame {
        let width = min(maximumWidth, max(0, screen.width - sideMargin * 2)).rounded(.down)
        let x = (screen.x + (screen.width - width) / 2).rounded()
        if edge == .top {
            let top = panel.y - gap
            let height = min(max(minimumHeight, top - screen.y - gap), screen.height).rounded(.down)
            return PanelScreenFrame(x: x, y: max(screen.y, top - height), width: width, height: height)
        }
        let bottom = panel.maxY + gap
        let height = min(max(minimumHeight, screen.maxY - gap - bottom), screen.height).rounded(.down)
        return PanelScreenFrame(x: x, y: min(bottom, screen.maxY - height), width: width, height: height)
    }

    /// 打开前、收起后的位置：往面板那边退一点。
    public static func hiddenFrame(_ frame: PanelScreenFrame, edge: PanelEdge) -> PanelScreenFrame {
        frame.offsetBy(dx: 0, dy: edge == .top ? slideDistance : -slideDistance)
    }
}

// MARK: - 按键

public enum RecordPreviewKeys {
    public struct Modifiers: OptionSet, Sendable {
        public let rawValue: Int
        public init(rawValue: Int) { self.rawValue = rawValue }
        public static let command = Modifiers(rawValue: 1)
        public static let shift = Modifiers(rawValue: 2)
        public static let option = Modifiers(rawValue: 4)
        public static let control = Modifiers(rawValue: 8)
    }

    public enum Scroll: Equatable, Sendable { case lineUp, lineDown, pageUp, pageDown }

    public enum Action: Equatable, Sendable {
        case toggle, close, zoomIn, zoomOut, zoomToFit, copySelection
        case scroll(Scroll)
    }

    public struct Context: Equatable, Sendable {
        public var isOpen: Bool
        /// 光标在某个输入框里。
        public var isEditingText: Bool
        /// 那个输入框是面板的搜索框。
        public var isSearchFocused: Bool
        public var hasSelectedText: Bool

        public init(isOpen: Bool, isEditingText: Bool = false, isSearchFocused: Bool = false, hasSelectedText: Bool = false) {
            self.isOpen = isOpen
            self.isEditingText = isEditingText
            self.isSearchFocused = isSearchFocused
            self.hasSelectedText = hasSelectedText
        }
    }

    /// 预览自己的按键。空格另外判断（`takesSpace`），它还要管收藏夹和多选。
    public static func action(keyCode: UInt16, modifiers: Modifiers, context: Context) -> Action? {
        // 正在填待办、改名字时，除了 Esc 都不抢。
        let isTyping = context.isEditingText && !context.isSearchFocused
        if keyCode == 53 { return context.isOpen && modifiers.isEmpty ? .close : nil }
        guard !isTyping else { return nil }
        if modifiers == .command, keyCode == 16 { return .toggle }
        guard context.isOpen else { return nil }
        switch (keyCode, modifiers) {
        case (24, .command), (24, [.command, .shift]), (69, .command): return .zoomIn
        case (27, .command), (78, .command): return .zoomOut
        case (29, .command), (82, .command): return .zoomToFit
        case (8, .command): return context.hasSelectedText ? .copySelection : nil
        case (116, []): return .scroll(.pageUp)
        case (121, []): return .scroll(.pageDown)
        case (126, .option): return .scroll(.lineUp)
        case (125, .option): return .scroll(.lineDown)
        default: return nil
        }
    }

    /// 空格是不是交给卡片。搜索框默认就有光标，不能只看焦点在不在里面：
    /// 正在打搜索词时输入空格；还没打字，或者打完字已经用方向键挑卡片了，就归卡片。
    public static func takesSpace(modifiers: Modifiers, context: Context, isTypingQuery: Bool) -> Bool {
        guard modifiers.isEmpty else { return false }
        return !context.isEditingText || context.isSearchFocused && !isTypingQuery
    }
}

// MARK: - 图片

public enum RecordPreviewImagePolicy {
    /// 一张图最多解出多少像素，约 160 MB。
    public static let maximumPixels: Double = 40_000_000
    /// 停在一条记录上多久才读清晰的图。连着按方向键时只显示缩略图。
    public static let settleDelay: Double = 0.12
    public static let maximumZoom: Double = 8
    /// 边长在这以内的整张画，超过的切成小块，只画看得见的。
    public static let wholeImageSide = 4096
    public static let tileSide = 1024

    /// 缩放统一用「一个图片像素占几个点」表示。
    public struct Zoom: Equatable, Sendable {
        /// 整张放得下。
        public var fit: Double
        /// 打开时用的。
        public var initial: Double
        /// 一个图片像素对一个屏幕像素。
        public var actual: Double
        public var isTall: Bool
        public var minimum: Double { min(fit, actual) }
    }

    /// 长截图整张放下会细得看不清，改成按宽度铺满、从顶部看起。
    public static func zoom(width: Double, height: Double, viewWidth: Double, viewHeight: Double, scale: Double) -> Zoom {
        let actual = 1 / max(1, scale)
        guard width > 0, height > 0, viewWidth > 0, viewHeight > 0 else { return Zoom(fit: 1, initial: 1, actual: actual, isTall: false) }
        let fit = min(viewWidth / width, viewHeight / height, 1)
        let isTall = height / width >= 2.5 && width * fit < viewWidth * 0.45
        return Zoom(fit: fit, initial: isTall ? min(viewWidth / width, 1) : fit, actual: actual, isTall: isTall)
    }

    /// 双击：在打开时的大小和 100% 之间换。两者差不多大时放到 200%，免得双击没有反应。
    public static func doubleClickZoom(current: Double, zoom: Zoom) -> Double {
        if abs(current - zoom.initial) > zoom.initial * 0.02 { return zoom.initial }
        return abs(zoom.actual - zoom.initial) > zoom.initial * 0.1 ? zoom.actual : zoom.actual * 2
    }

    /// 这个缩放需要把图片解码到原图的几分之几。
    public static func decodeScale(width: Double, height: Double, zoom: Double, scale: Double) -> Double {
        guard width > 0, height > 0 else { return 1 }
        let limit = min(1, (maximumPixels / (width * height)).squareRoot())
        return min(limit, max(zoom * scale, 0.01))
    }

    /// 已经解出来的够不够清楚。
    public static func needsMoreDetail(decoded: Double, width: Double, height: Double, zoom: Double, scale: Double) -> Bool {
        decodeScale(width: width, height: height, zoom: zoom, scale: scale) > decoded * 1.1
    }

    /// 一条边切成几段。
    public static func tiles(length: Int, isWhole: Bool) -> [Range<Int>] {
        guard length > 0 else { return [] }
        guard !isWhole else { return [0..<length] }
        return stride(from: 0, to: length, by: tileSide).map { $0..<min(length, $0 + tileSide) }
    }
}

// MARK: - 文字

public enum RecordPreviewText {
    /// 超过这么长的 Markdown 先显示原文，排版要等很久。
    public static let maximumFormattedLength = 200_000
    /// 文本文件最多读这么多。
    public static let maximumFileBytes = 2 * 1024 * 1024
    public static let maximumMatches = 500
    /// 一行超过这么长就折开显示。整行当成一段来排版会卡住，例如压缩过的 JSON。
    public static let maximumLineLength = 4000

    private static let markdownExtensions: Set<String> = ["md", "markdown", "mdown", "mkd", "mdx"]

    public static func isMarkdownFile(_ path: String) -> Bool {
        markdownExtensions.contains((path as NSString).pathExtension.lowercased())
    }

    /// 像不像 Markdown。宁可漏掉也不要把代码、日志排乱：一个标记不算，要有明确的写法或者几种一起出现。
    public static func looksLikeMarkdown(_ text: String) -> Bool {
        let lines = text.prefix(20_000).split(separator: "\n", maxSplits: 400, omittingEmptySubsequences: false).prefix(400)
        var score = 0
        var headings = 0, listItems = 0, codeLines = 0, filled = 0
        var isInFence = false, hasFence = false, hasTable = false, hasTask = false, hasQuote = false, hasLink = false, hasBold = false
        for (index, raw) in lines.enumerated() {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.hasPrefix("```") || line.hasPrefix("~~~") {
                if isInFence { hasFence = true }
                isInFence.toggle()
                continue
            }
            guard !isInFence, !line.isEmpty else { continue }
            filled += 1
            if let last = line.last, "{};,".contains(last) || line.hasPrefix("//") || line.hasPrefix("#!") || line.hasPrefix("#include") { codeLines += 1 }
            let marks = line.prefix { $0 == "#" }.count
            if (1...6).contains(marks), line.dropFirst(marks).first == " " {
                // 脚本和配置里的「# 注释」后面紧跟着代码，标题后面通常空一行。
                let next = index + 1 < lines.count ? lines[index + 1].trimmingCharacters(in: .whitespaces) : ""
                headings += marks > 1 || next.isEmpty ? 1 : 0
                if marks > 1 { score += headings == 1 ? 2 : 0 }
            }
            if line.hasPrefix("- [ ] ") || line.lowercased().hasPrefix("- [x] ") { hasTask = true }
            if line.hasPrefix("- ") || line.hasPrefix("* ") || line.hasPrefix("+ ") || isOrderedItem(line) { listItems += 1 }
            if line.hasPrefix("> ") { hasQuote = true }
            if isTableRule(line), index > 0, lines[index - 1].contains("|") { hasTable = true }
            if line.contains("](http") || line.contains("](/") || line.contains("](./") || line.contains("![") { hasLink = true }
            if line.components(separatedBy: "**").count >= 3 { hasBold = true }
        }
        if hasFence || hasTable || hasTask { score += 2 }
        if hasLink { score += 2 }
        if headings > 0 { score += 1 }
        if listItems > 1 { score += 1 }
        if hasQuote { score += 1 }
        if hasBold { score += 1 }
        if filled > 3, Double(codeLines) / Double(filled) > 0.3 { return false }
        return score >= 2
    }

    private static func isOrderedItem(_ line: String) -> Bool {
        let digits = line.prefix { $0.isASCII && $0.isNumber }
        return (1...3).contains(digits.count) && line.dropFirst(digits.count).hasPrefix(". ")
    }

    private static func isTableRule(_ line: String) -> Bool {
        line.contains("|") && line.contains("---") && line.allSatisfy { "|-: ".contains($0) }
    }

    /// 搜索词在正文里的位置：先找整个词，找不到再按空格拆开找。
    public static func matches(of query: String, in text: String) -> [NSRange] {
        let query = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !query.isEmpty else { return [] }
        let source = text as NSString
        func find(_ needle: String, limit: Int) -> [NSRange] {
            var result: [NSRange] = []
            var from = 0
            while result.count < limit, from < source.length {
                let range = source.range(
                    of: needle, options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], range: NSRange(location: from, length: source.length - from)
                )
                guard range.location != NSNotFound, range.length > 0 else { break }
                result.append(range)
                from = range.upperBound
            }
            return result
        }
        let whole = find(query, limit: maximumMatches)
        guard whole.isEmpty else { return whole }
        let words = Set(query.split(whereSeparator: \.isWhitespace).map(String.init))
        guard words.count > 1 else { return [] }
        return Array(words.flatMap { find($0, limit: maximumMatches) }.stableSorted { $0.location < $1.location }.prefix(maximumMatches))
    }

    /// 太长的行在哪些位置折开（UTF-16 位置，已经避开表情等占两格的字符）。
    public static func foldPositions(in text: String) -> [Int] {
        let source = text as NSString
        guard source.length > maximumLineLength else { return [] }
        var result: [Int] = []
        var lineStart = 0
        while lineStart < source.length {
            let newline = source.range(of: "\n", range: NSRange(location: lineStart, length: source.length - lineStart))
            let lineEnd = newline.location == NSNotFound ? source.length : newline.location
            var position = lineStart + maximumLineLength
            while position < lineEnd {
                let safe = source.rangeOfComposedCharacterSequence(at: position).location
                result.append(safe)
                position = safe + maximumLineLength
            }
            lineStart = lineEnd + 1
        }
        return result
    }

    /// 文件内容读成文字。不是文字时为空。
    public static func decode(_ data: Data, isTruncated: Bool) -> String? {
        var data = data
        if isTruncated {
            // 截断处可能正好在一个字中间。
            for _ in 0..<4 where String(data: data, encoding: .utf8) == nil && !data.isEmpty { data.removeLast() }
        }
        if data.starts(with: [0xFF, 0xFE]) || data.starts(with: [0xFE, 0xFF]) { return String(data: data, encoding: .utf16) }
        guard !data.prefix(8192).contains(0) else { return nil }
        if let text = String(data: data, encoding: .utf8) { return text }
        let gb18030 = String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(CFStringEncoding(CFStringEncodings.GB_18030_2000.rawValue)))
        return String(data: data, encoding: gb18030)
    }
}
