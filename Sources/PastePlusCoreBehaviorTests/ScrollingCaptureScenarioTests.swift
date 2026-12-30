import Foundation
import PastePlusCore

/// 长截图独立场景测试：从用户视角覆盖典型页面结构与滚动手法。
/// 核心不变量只有两条：最终长图与原页面逐行一致；或明确报告内容缺口（coverageGap）。
/// 绝不允许悄悄漏行、重复行、把固定顶栏/底栏拼进正文，或滚动了却毫无反应也不提示。
/// 与 Windows 端 windows/tests/PastePlus.Tests/ScrollingCaptureScenarioTests.cs
/// 使用同一个确定性伪随机生成器与相同页面参数，生成逐像素一致的测试画面。
enum ScrollingCaptureScenarioTests {
    private static let defaultWidth = 160
    private static let defaultViewHeight = 240

    /// 全部 25 个互相独立的场景测试条目，按耗时降序（LPT）排列以便并发调度消除长尾。
    static let scenarioTasks: [(name: String, run: @Sendable () -> String?)] = [
        ("PlainArticleLight_ReachHeightLimit", plainArticleLightReachHeightLimit),
        ("PlainArticleLight_TrackpadMicroScroll", plainArticleLightTrackpadMicroScroll),
        ("PlainArticleLight_SteadySlow", plainArticleLightSteadySlow),
        ("PlainArticleDark_SteadySlow", plainArticleDarkSteadySlow),
        ("CodeViewDark_SteadySlow", codeViewDarkSteadySlow),
        ("UniformSimilarTable_SteadySlow", uniformSimilarTableSteadySlow),
        ("PlainArticleLight_MidScrollRewindUpThenDown", plainArticleLightMidScrollRewindUpThenDown),
        ("PlainArticleLight_FastSlowAlternating", plainArticleLightFastSlowAlternating),
        ("LargeBlankWithinViewport_SteadyModerate", largeBlankWithinViewportSteadyModerate),
        ("PlainArticleLight_JumpOverViewportThenRewind", plainArticleLightJumpOverViewportThenRewind),
        ("FullViewportBlankGap_AmbiguousMustReportGap", fullViewportBlankGapAmbiguousMustReportGap),
        ("DelayedStickyNav_SteadyModerate", delayedStickyNavSteadyModerate),
        ("FixedHalfWidthSidebar_FastSlowAlternating", fixedHalfWidthSidebarFastSlowAlternating),
        ("FixedBottomInputBar_MidScrollRewindUpThenDown", fixedBottomInputBarMidScrollRewindUpThenDown),
        ("SparseChatBubbles_FastSlowAlternating", sparseChatBubblesFastSlowAlternating),
        ("ShrinkingStickyHeader_SteadyModerate", shrinkingStickyHeaderSteadyModerate),
        ("PlainArticleLight_PauseSeveralFrames", plainArticleLightPauseSeveralFrames),
        ("AnimatedRegion_PauseAndScroll", animatedRegionPauseAndScroll),
        ("FixedDarkHeader_FastSlowAlternating", fixedDarkHeaderFastSlowAlternating),
        ("FixedNarrowSidebar_SteadyModerate", fixedNarrowSidebarSteadyModerate),
        ("PlainArticleDark_BottomRepeatedFrames", plainArticleDarkBottomRepeatedFrames),
        ("FixedHeaderAndFooter_FastSlowAlternating", fixedHeaderAndFooterFastSlowAlternating),
        ("FixedDarkHeader_JumpOverViewportThenRewind", fixedDarkHeaderJumpOverViewportThenRewind),
        ("IdenticalRepeatingRows_AmbiguousMustReportGap", identicalRepeatingRowsAmbiguousMustReportGap),
        ("FixedBottomInputBarDark_BottomRepeatedFrames", fixedBottomInputBarDarkBottomRepeatedFrames)
    ]

    static func runAll() {
        let scenarios = scenarioTasks
        let showTimings = CommandLine.arguments.contains("--timings")
        let timer = TestTimer()
        let suiteStart = ContinuousClock.now
        nonisolated(unsafe) let errors = UnsafeMutablePointer<String?>.allocate(capacity: scenarios.count)
        errors.initialize(repeating: nil, count: scenarios.count)
        defer {
            errors.deinitialize(count: scenarios.count)
            errors.deallocate()
        }
        DispatchQueue.concurrentPerform(iterations: scenarios.count) { index in
            let (name, run) = scenarios[index]
            let t0 = ContinuousClock.now
            errors[index] = run()
            timer.record(name, duration: t0.duration(to: .now))
        }
        let failures = (0..<scenarios.count).compactMap { errors[$0] }
        if showTimings {
            timer.printSummary(label: "ScrollingCaptureScenarioTests", totalDuration: suiteStart.duration(to: .now), verbose: true)
        }

        expectTrue(
            failures.isEmpty,
            "ScrollingCaptureScenarioTests 失败 \(failures.count)/\(scenarios.count) 项:\n" + failures.joined(separator: "\n")
        )
    }

    // MARK: - Deterministic PRNG & RGB->RGBA Canvas (bit-identical with C#)

    private struct DeterministicRng {
        private var state: UInt64

        init(seed: UInt64) {
            self.state = seed
        }

        mutating func nextUInt64() -> UInt64 {
            state &+= 0x9E3779B97F4A7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58476D1CE4E5B9
            z = (z ^ (z >> 27)) &* 0x94D049BB133111EB
            return z ^ (z >> 31)
        }

        mutating func nextInt(_ bound: Int) -> Int {
            Int(nextUInt64() % UInt64(bound))
        }

        mutating func nextRange(_ minInclusive: Int, _ maxExclusive: Int) -> Int {
            minInclusive + nextInt(maxExclusive - minInclusive)
        }

        mutating func nextByte(_ minInclusive: Int, _ maxExclusive: Int) -> UInt8 {
            UInt8(nextRange(minInclusive, maxExclusive))
        }
    }

    private struct Rgb {
        let r: UInt8
        let g: UInt8
        let b: UInt8

        @inline(__always)
        var packedRGBA: UInt32 {
            UInt32(r) | (UInt32(g) << 8) | (UInt32(b) << 16) | 0xFF00_0000
        }
    }

    private struct PixelRect {
        let x: Int
        let y: Int
        let width: Int
        let height: Int

        func contains(x px: Int, y py: Int) -> Bool {
            px >= x && px < x + width && py >= y && py < y + height
        }
    }

    private final class PixelCanvas {
        let width: Int
        let height: Int
        var rgba: [UInt8]

        init(width: Int, height: Int, rgba: [UInt8]) {
            self.width = width
            self.height = height
            self.rgba = rgba
        }

        init(width: Int, height: Int, background: Rgb) {
            self.width = width
            self.height = height
            self.rgba = [UInt8](unsafeUninitializedCapacity: width * height * 4) { buffer, initializedCount in
                let pixel = background.packedRGBA
                let words = UnsafeMutableRawBufferPointer(buffer).bindMemory(to: UInt32.self)
                words.initialize(repeating: pixel)
                initializedCount = width * height * 4
            }
        }

        func setPixel(x: Int, y: Int, color: Rgb) {
            guard x >= 0, x < width, y >= 0, y < height else { return }
            let i = (y * width + x) * 4
            rgba[i] = color.r
            rgba[i + 1] = color.g
            rgba[i + 2] = color.b
            rgba[i + 3] = 255
        }

        func fillRect(x: Int, y: Int, w: Int, h: Int, color: Rgb) {
            let x0 = max(0, x)
            let y0 = max(0, y)
            let x1 = min(width, x + w)
            let y1 = min(height, y + h)
            guard x0 < x1, y0 < y1 else { return }
            let spanPixels = x1 - x0
            let spanBytes = spanPixels * 4
            let pixel = color.packedRGBA
            let strideBytes = width * 4
            rgba.withUnsafeMutableBytes { raw in
                guard let base = raw.baseAddress else { return }
                let firstRowPtr = base.advanced(by: y0 * strideBytes + x0 * 4)
                let firstWords = firstRowPtr.assumingMemoryBound(to: UInt32.self)
                for i in 0..<spanPixels { firstWords[i] = pixel }
                if y0 + 1 < y1 {
                    for py in (y0 + 1)..<y1 {
                        memcpy(base.advanced(by: py * strideBytes + x0 * 4), firstRowPtr, spanBytes)
                    }
                }
            }
        }

        func drawTextLine(x: Int, y: Int, width w: Int, height h: Int, ink: Rgb, seedPhase: Int) {
            let x0 = max(0, x)
            let y0 = max(0, y)
            let x1 = min(self.width, x + w)
            let y1 = min(self.height, y + h)
            guard x0 < x1, y0 < y1 else { return }
            let pixel = ink.packedRGBA
            let stridePixels = self.width
            rgba.withUnsafeMutableBytes { raw in
                guard let base = raw.baseAddress?.assumingMemoryBound(to: UInt32.self) else { return }
                for py in y0..<y1 {
                    let localY = py - y
                    let rowPtr = base.advanced(by: py * stridePixels)
                    let yTerm = localY * 3 + seedPhase
                    for px in x0..<x1 {
                        let localX = px - x
                        if ((localX + seedPhase) % 19) < 16 && ((localX * 5 + yTerm) % 7) != 0 {
                            rowPtr[px] = pixel
                        }
                    }
                }
            }
        }

        func drawCircle(cx: Int, cy: Int, radius: Int, color: Rgb) {
            let r2 = radius * radius
            for dy in (-radius)...radius {
                for dx in (-radius)...radius where dx * dx + dy * dy <= r2 {
                    setPixel(x: cx + dx, y: cy + dy, color: color)
                }
            }
        }

        func blitRows(from source: PixelCanvas, srcY: Int, dstY: Int, rowCount: Int) {
            let count = min(rowCount, min(source.height - srcY, height - dstY))
            guard count > 0 else { return }
            let byteCount = count * width * 4
            let srcStart = srcY * source.width * 4
            let dstStart = dstY * width * 4
            source.rgba.withUnsafeBytes { srcRaw in
                rgba.withUnsafeMutableBytes { dstRaw in
                    guard let s = srcRaw.baseAddress, let d = dstRaw.baseAddress else { return }
                    memcpy(d.advanced(by: dstStart), s.advanced(by: srcStart), byteCount)
                }
            }
        }

        func blitRect(from source: PixelCanvas, srcX: Int, srcY: Int, dstX: Int, dstY: Int, w: Int, h: Int) {
            let dxStart = max(0, max(-srcX, -dstX))
            let dxEnd = min(w, min(source.width - srcX, width - dstX))
            let dyStart = max(0, max(-srcY, -dstY))
            let dyEnd = min(h, min(source.height - srcY, height - dstY))
            guard dxStart < dxEnd, dyStart < dyEnd else { return }
            let copyBytes = (dxEnd - dxStart) * 4
            let srcStride = source.width * 4
            let dstStride = width * 4
            source.rgba.withUnsafeBytes { srcRaw in
                rgba.withUnsafeMutableBytes { dstRaw in
                    guard let s = srcRaw.baseAddress, let d = dstRaw.baseAddress else { return }
                    for dy in dyStart..<dyEnd {
                        let sOff = (srcY + dy) * srcStride + (srcX + dxStart) * 4
                        let dOff = (dstY + dy) * dstStride + (dstX + dxStart) * 4
                        memcpy(d.advanced(by: dOff), s.advanced(by: sOff), copyBytes)
                    }
                }
            }
        }

        func sliceRows(startY: Int, rowCount: Int) -> PixelCanvas {
            let byteCount = rowCount * width * 4
            let startByte = startY * width * 4
            let sliced = [UInt8](unsafeUninitializedCapacity: byteCount) { dst, initializedCount in
                rgba.withUnsafeBytes { src in
                    if let s = src.baseAddress, let d = dst.baseAddress {
                        memcpy(d, s.advanced(by: startByte), byteCount)
                    }
                }
                initializedCount = byteCount
            }
            return PixelCanvas(width: width, height: rowCount, rgba: sliced)
        }

        func toPixelBuffer() -> ScrollingCapturePixelBuffer {
            ScrollingCapturePixelBuffer(width: width, height: height, rgba: rgba)
        }
    }

    // MARK: - Deterministic Page & Chrome Builders

    private static func buildArticlePage(width: Int, height: Int, seed: UInt64, darkTheme: Bool, leftMargin: Int = 8) -> PixelCanvas {
        var rng = DeterministicRng(seed: seed)
        let bg = darkTheme ? Rgb(r: 22, g: 24, b: 30) : Rgb(r: 248, g: 249, b: 251)
        let cardBg = darkTheme ? Rgb(r: 32, g: 36, b: 46) : Rgb(r: 236, g: 240, b: 246)
        let divider = darkTheme ? Rgb(r: 54, g: 60, b: 74) : Rgb(r: 212, g: 218, b: 228)
        let canvas = PixelCanvas(width: width, height: height, background: bg)

        var y = 6
        var blockIndex = 0
        let contentWidth = width - leftMargin - 8
        while y < height - 6 {
            let kind = rng.nextInt(10)
            if kind == 0 && y + 48 < height {
                let h = rng.nextRange(34, 56)
                let cardX = leftMargin + rng.nextRange(0, max(1, contentWidth / 6))
                let cardW = max(32, contentWidth - (cardX - leftMargin) - rng.nextRange(0, 12))
                let phase = rng.nextInt(500)
                let baseR = darkTheme ? rng.nextRange(40, 130) : rng.nextRange(70, 190)
                let baseG = darkTheme ? rng.nextRange(50, 150) : rng.nextRange(80, 200)
                let baseB = darkTheme ? rng.nextRange(70, 180) : rng.nextRange(90, 215)
                let maxPy = min(h, height - y)
                let maxPx = min(cardW, width - cardX)
                if maxPy > 0, maxPx > 0 {
                    canvas.rgba.withUnsafeMutableBytes { raw in
                        guard let base = raw.baseAddress?.assumingMemoryBound(to: UInt32.self) else { return }
                        for py in 0..<maxPy {
                            let rowPtr = base.advanced(by: (y + py) * width + cardX)
                            for px in 0..<maxPx {
                                let r = UInt32((baseR + px * 3 + py * 2 + phase) & 0xFF)
                                let g = UInt32((baseG + py * 5 + (px ^ py) + phase) & 0xFF)
                                let b = UInt32((baseB + px * 2 + py * 4 + phase) & 0xFF)
                                rowPtr[px] = r | (g << 8) | (b << 16) | 0xFF00_0000
                            }
                        }
                    }
                }
                y += h + rng.nextRange(8, 14)
            } else if kind == 1 && y + 26 < height {
                let accent = darkTheme
                    ? Rgb(r: rng.nextByte(110, 230), g: rng.nextByte(130, 240), b: rng.nextByte(180, 255))
                    : Rgb(r: rng.nextByte(20, 110), g: rng.nextByte(50, 140), b: rng.nextByte(130, 220))
                canvas.fillRect(x: leftMargin, y: y, w: 4, h: 12, color: accent)
                let headingW = rng.nextRange(max(24, contentWidth / 3), max(25, contentWidth - 4))
                let headingInk = darkTheme ? Rgb(r: 232, g: 236, b: 244) : Rgb(r: 24, g: 28, b: 36)
                canvas.drawTextLine(x: leftMargin + 8, y: y + 2, width: headingW - 8, height: 8, ink: headingInk, seedPhase: blockIndex * 13 + rng.nextInt(97))
                canvas.fillRect(x: leftMargin, y: y + 16, w: contentWidth, h: 1, color: divider)
                y += 22
            } else if kind == 2 && y + 30 < height {
                let h = rng.nextRange(22, 34)
                canvas.fillRect(x: leftMargin, y: y, w: contentWidth, h: h, color: cardBg)
                canvas.fillRect(x: leftMargin, y: y, w: 3, h: h, color: darkTheme ? Rgb(r: 120, g: 170, b: 255) : Rgb(r: 48, g: 108, b: 210))
                let ink = darkTheme
                    ? Rgb(r: rng.nextByte(175, 225), g: rng.nextByte(180, 230), b: rng.nextByte(190, 240))
                    : Rgb(r: rng.nextByte(40, 85), g: rng.nextByte(45, 90), b: rng.nextByte(55, 105))
                let w1 = max(20, contentWidth - 18 - rng.nextInt(20))
                let p1 = rng.nextInt(300)
                canvas.drawTextLine(x: leftMargin + 8, y: y + 5, width: w1, height: 5, ink: ink, seedPhase: p1)
                let w2 = max(16, contentWidth - 24 - rng.nextInt(26))
                let p2 = rng.nextInt(300)
                canvas.drawTextLine(x: leftMargin + 8, y: y + 14, width: w2, height: 5, ink: ink, seedPhase: p2)
                y += h + 7
            } else {
                let lineH = rng.nextRange(5, 8)
                let indent = rng.nextInt(5) == 0 ? 10 : 0
                let maxW = max(16, contentWidth - indent)
                let lineW = rng.nextRange(max(12, maxW / 3), maxW + 1)
                let ink = darkTheme
                    ? Rgb(r: rng.nextByte(180, 235), g: rng.nextByte(185, 238), b: rng.nextByte(195, 245))
                    : Rgb(r: rng.nextByte(25, 95), g: rng.nextByte(28, 98), b: rng.nextByte(35, 108))
                canvas.drawTextLine(x: leftMargin + indent, y: y, width: lineW, height: lineH, ink: ink, seedPhase: blockIndex * 17 + rng.nextInt(251))
                y += lineH + rng.nextRange(5, 10)
            }
            blockIndex += 1
        }

        return canvas
    }

    private static func buildDarkHeader(width: Int, height: Int, seed: UInt64) -> PixelCanvas {
        var rng = DeterministicRng(seed: seed)
        let header = PixelCanvas(width: width, height: height, background: Rgb(r: 24, g: 28, b: 38))
        header.drawCircle(cx: 14, cy: height / 2, radius: min(6, height / 4), color: Rgb(r: 76, g: 154, b: 255))
        header.drawTextLine(x: 26, y: height / 2 - 3, width: 38, height: 6, ink: Rgb(r: 236, g: 240, b: 248), seedPhase: rng.nextInt(100))
        header.fillRect(x: width - 54, y: height / 2 - 5, w: 28, h: 10, color: Rgb(r: 44, g: 52, b: 68))
        header.drawTextLine(x: width - 50, y: height / 2 - 2, width: 20, height: 4, ink: Rgb(r: 170, g: 182, b: 200), seedPhase: rng.nextInt(100))
        header.fillRect(x: width - 20, y: height / 2 - 5, w: 12, h: 10, color: Rgb(r: 62, g: 128, b: 240))
        header.fillRect(x: 0, y: height - 2, w: width, h: 2, color: Rgb(r: 66, g: 76, b: 98))
        return header
    }

    private static func buildBottomInputBar(width: Int, height: Int, darkTheme: Bool) -> PixelCanvas {
        let bg = darkTheme ? Rgb(r: 28, g: 32, b: 42) : Rgb(r: 238, g: 241, b: 246)
        let border = darkTheme ? Rgb(r: 64, g: 72, b: 90) : Rgb(r: 192, g: 199, b: 212)
        let fieldBg = darkTheme ? Rgb(r: 18, g: 20, b: 28) : Rgb(r: 255, g: 255, b: 255)
        let placeholder = darkTheme ? Rgb(r: 118, g: 128, b: 148) : Rgb(r: 142, g: 150, b: 165)
        let bar = PixelCanvas(width: width, height: height, background: bg)
        bar.fillRect(x: 0, y: 0, w: width, h: 2, color: border)
        bar.fillRect(x: 8, y: 7, w: width - 46, h: height - 14, color: border)
        bar.fillRect(x: 9, y: 8, w: width - 48, h: height - 16, color: fieldBg)
        bar.drawTextLine(x: 14, y: height / 2 - 2, width: max(20, width - 76), height: 4, ink: placeholder, seedPhase: 42)
        bar.fillRect(x: width - 32, y: 8, w: 24, h: height - 16, color: Rgb(r: 48, g: 124, b: 246))
        bar.drawTextLine(x: width - 27, y: height / 2 - 2, width: 14, height: 4, ink: Rgb(r: 245, g: 248, b: 255), seedPhase: 7)
        return bar
    }

    private static func buildSidebar(width: Int, height: Int, darkTheme: Bool, seed: UInt64) -> PixelCanvas {
        var rng = DeterministicRng(seed: seed)
        let bg = darkTheme ? Rgb(r: 26, g: 30, b: 40) : Rgb(r: 232, g: 236, b: 244)
        let border = darkTheme ? Rgb(r: 56, g: 64, b: 80) : Rgb(r: 196, g: 204, b: 218)
        let sidebar = PixelCanvas(width: width, height: height, background: bg)
        sidebar.fillRect(x: width - 2, y: 0, w: 2, h: height, color: border)

        var y = 10
        var item = 0
        while y + 18 < height {
            let iconColor = Rgb(r: rng.nextByte(60, 210), g: rng.nextByte(80, 220), b: rng.nextByte(100, 240))
            if width <= 36 {
                sidebar.fillRect(x: 6, y: y, w: width - 14, h: 12, color: iconColor)
            } else {
                if item == 2 {
                    sidebar.fillRect(x: 4, y: y - 2, w: width - 10, h: 16, color: darkTheme ? Rgb(r: 45, g: 58, b: 86) : Rgb(r: 208, g: 222, b: 246))
                }
                sidebar.drawCircle(cx: 12, cy: y + 6, radius: 4, color: iconColor)
                let labelInk = darkTheme ? Rgb(r: 205, g: 214, b: 228) : Rgb(r: 42, g: 50, b: 66)
                let labelW = max(12, width - 38 - rng.nextInt(14))
                sidebar.drawTextLine(x: 20, y: y + 3, width: labelW, height: 5, ink: labelInk, seedPhase: item * 23 + rng.nextInt(40))
                sidebar.fillRect(x: width - 14, y: y + 3, w: 8, h: 6, color: darkTheme ? Rgb(r: 70, g: 80, b: 102) : Rgb(r: 186, g: 196, b: 214))
            }
            y += 22
            item += 1
        }
        return sidebar
    }

    private static func buildUniformTablePage(width: Int, height: Int, rowHeight: Int, seed: UInt64) -> PixelCanvas {
        var rng = DeterministicRng(seed: seed)
        let page = PixelCanvas(width: width, height: height, background: Rgb(r: 250, g: 251, b: 253))
        let evenBg = Rgb(r: 250, g: 251, b: 253)
        let oddBg = Rgb(r: 242, g: 245, b: 250)
        let grid = Rgb(r: 216, g: 222, b: 232)
        let textInk = Rgb(r: 42, g: 48, b: 62)
        let col1 = 36
        let col2 = 96
        let col3 = 128

        var rowIdx = 0
        while rowIdx * rowHeight < height {
            let y = rowIdx * rowHeight
            let h = min(rowHeight, height - y)
            page.fillRect(x: 0, y: y, w: width, h: h, color: (rowIdx % 2 == 0) ? evenBg : oddBg)
            page.fillRect(x: 0, y: y + h - 1, w: width, h: 1, color: grid)
            page.fillRect(x: col1, y: y, w: 1, h: h, color: grid)
            page.fillRect(x: col2, y: y, w: 1, h: h, color: grid)
            page.fillRect(x: col3, y: y, w: 1, h: h, color: grid)

            if h >= 12 {
                page.fillRect(x: 6, y: y + 7, w: 16, h: 6, color: Rgb(r: 90, g: 100, b: 120))
                for bit in 0..<6 where ((rowIdx >> bit) & 1) != 0 {
                    page.fillRect(x: 23 + bit * 2, y: y + 7, w: 2, h: 6, color: Rgb(r: 42, g: 68, b: 128))
                }

                page.drawTextLine(x: col1 + 5, y: y + 7, width: 42, height: 6, ink: textInk, seedPhase: 100)
                let tailW = rng.nextRange(6, 12)
                page.drawTextLine(x: col1 + 48, y: y + 7, width: tailW, height: 6, ink: textInk, seedPhase: rowIdx * 29 + rng.nextInt(113))

                let statusKind = (rowIdx % 7 == 0) ? 1 : ((rowIdx % 11 == 0) ? 2 : 0)
                let pillColor: Rgb = switch statusKind {
                case 0: Rgb(r: 62, g: 152, b: 104)
                case 1: Rgb(r: 218, g: 152, b: 46)
                default: Rgb(r: 204, g: 78, b: 82)
                }
                page.fillRect(x: col2 + 6, y: y + 7, w: 18, h: 6, color: pillColor)

                page.drawTextLine(x: col3 + 4, y: y + 7, width: 10, height: 6, ink: Rgb(r: 55, g: 65, b: 85), seedPhase: 77)
                let numW = rng.nextRange(6, 14)
                page.drawTextLine(x: col3 + 16, y: y + 7, width: numW, height: 6, ink: Rgb(r: 55, g: 65, b: 85), seedPhase: rowIdx * 37 + rng.nextInt(89))
            }
            rowIdx += 1
        }

        return page
    }

    private static func buildIdenticalRepeatingRowsPage(width: Int, height: Int, introHeight: Int, rowHeight: Int, seed: UInt64) -> PixelCanvas {
        let page = PixelCanvas(width: width, height: height, background: Rgb(r: 246, g: 248, b: 250))
        let intro = buildArticlePage(width: width, height: introHeight, seed: seed, darkTheme: false)
        page.blitRows(from: intro, srcY: 0, dstY: 0, rowCount: introHeight)

        let template = PixelCanvas(width: width, height: rowHeight, background: Rgb(r: 244, g: 246, b: 250))
        template.fillRect(x: 0, y: rowHeight - 1, w: width, h: 1, color: Rgb(r: 204, g: 210, b: 222))
        template.drawCircle(cx: 14, cy: rowHeight / 2, radius: 5, color: Rgb(r: 78, g: 132, b: 220))
        template.drawTextLine(x: 26, y: 5, width: 72, height: 4, ink: Rgb(r: 42, g: 48, b: 60), seedPhase: 19)
        template.drawTextLine(x: 26, y: 11, width: 54, height: 4, ink: Rgb(r: 110, g: 118, b: 134), seedPhase: 31)
        template.fillRect(x: width - 34, y: 5, w: 24, h: 10, color: Rgb(r: 218, g: 226, b: 240))

        var y = introHeight
        while y < height {
            page.blitRows(from: template, srcY: 0, dstY: y, rowCount: min(rowHeight, height - y))
            y += rowHeight
        }

        return page
    }

    private static func buildSparseChatPage(width: Int, height: Int, seed: UInt64, darkTheme: Bool) -> PixelCanvas {
        var rng = DeterministicRng(seed: seed)
        let bg = darkTheme ? Rgb(r: 20, g: 22, b: 28) : Rgb(r: 245, g: 247, b: 250)
        let incomingBg = darkTheme ? Rgb(r: 40, g: 44, b: 56) : Rgb(r: 228, g: 232, b: 240)
        let outgoingBg = darkTheme ? Rgb(r: 36, g: 92, b: 180) : Rgb(r: 56, g: 132, b: 246)
        let incomingInk = darkTheme ? Rgb(r: 224, g: 230, b: 240) : Rgb(r: 34, g: 40, b: 52)
        let outgoingInk = Rgb(r: 244, g: 248, b: 255)
        let page = PixelCanvas(width: width, height: height, background: bg)

        var y = 14
        var msg = 0
        while y + 30 < height {
            let outgoing = (msg % 3 == 1) || (rng.nextInt(2) == 1)
            let lines = rng.nextRange(1, 4)
            let bubbleW = rng.nextRange(44, 96)
            let bubbleH = 8 + lines * 8
            let bubbleX = outgoing ? (width - 10 - bubbleW) : 24

            if !outgoing {
                let avatar = Rgb(r: rng.nextByte(70, 210), g: rng.nextByte(70, 210), b: rng.nextByte(90, 220))
                page.drawCircle(cx: 12, cy: y + 8, radius: 6, color: avatar)
            }

            page.fillRect(x: bubbleX, y: y, w: bubbleW, h: bubbleH, color: outgoing ? outgoingBg : incomingBg)
            for l in 0..<lines {
                let lw = max(14, bubbleW - 12 - rng.nextInt(max(1, bubbleW / 4)))
                page.drawTextLine(
                    x: bubbleX + 6,
                    y: y + 5 + l * 8,
                    width: lw,
                    height: 4,
                    ink: outgoing ? outgoingInk : incomingInk,
                    seedPhase: msg * 31 + l * 17 + rng.nextInt(97)
                )
            }

            y += bubbleH + rng.nextRange(22, 38)
            msg += 1
        }

        return page
    }

    private static func buildLargeBlankPage(width: Int, height: Int, blankStart: Int, blankHeight: Int, seed: UInt64) -> PixelCanvas {
        let bg = Rgb(r: 248, g: 249, b: 251)
        let page = buildArticlePage(width: width, height: height, seed: seed, darkTheme: false)
        page.fillRect(x: 0, y: blankStart, w: width, h: blankHeight, color: bg)
        return page
    }

    private static func buildCodePage(width: Int, height: Int, seed: UInt64) -> PixelCanvas {
        var rng = DeterministicRng(seed: seed)
        let bg = Rgb(r: 24, g: 26, b: 34)
        let gutterBg = Rgb(r: 30, g: 33, b: 43)
        let gutterBorder = Rgb(r: 50, g: 56, b: 70)
        let gutterW = 26
        let page = PixelCanvas(width: width, height: height, background: bg)
        page.fillRect(x: 0, y: 0, w: gutterW, h: height, color: gutterBg)
        page.fillRect(x: gutterW, y: 0, w: 1, h: height, color: gutterBorder)

        let palette: [Rgb] = [
            Rgb(r: 198, g: 120, b: 221),
            Rgb(r: 97, g: 175, b: 239),
            Rgb(r: 152, g: 195, b: 121),
            Rgb(r: 229, g: 192, b: 123),
            Rgb(r: 171, g: 178, b: 191),
            Rgb(r: 102, g: 112, b: 130)
        ]

        let lineH = 14
        var line = 0
        while line * lineH < height - 4 {
            let y = line * lineH + 3
            for bit in 0..<7 where (((line + 1) >> bit) & 1) != 0 {
                page.fillRect(x: 4 + bit * 3, y: y + 1, w: 2, h: 6, color: Rgb(r: 118, g: 128, b: 150))
            }

            if line % 9 != 8 {
                let indent = rng.nextInt(4) * 8
                var x = gutterW + 6 + indent
                let tokens = rng.nextRange(2, 6)
                for t in 0..<tokens {
                    guard x + 10 < width - 6 else { break }
                    let tokenW = rng.nextRange(8, min(34, width - 6 - x + 1))
                    let color = palette[rng.nextInt(palette.count)]
                    page.drawTextLine(x: x, y: y + 1, width: tokenW, height: 6, ink: color, seedPhase: line * 41 + t * 13 + rng.nextInt(61))
                    x += tokenW + 5
                }
            }
            line += 1
        }

        return page
    }

    // MARK: - Viewport Renderers & Animation Overlay

    private static func renderPlainViewport(page: PixelCanvas, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        page.sliceRows(startY: offset, rowCount: viewHeight).toPixelBuffer()
    }

    private static func renderFixedHeaderViewport(page: PixelCanvas, header: PixelCanvas, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        frame.blitRows(from: header, srcY: 0, dstY: 0, rowCount: header.height)
        return frame.toPixelBuffer()
    }

    private static func renderDelayedStickyViewport(page: PixelCanvas, stickyNav: PixelCanvas, stickAtOffset: Int, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        if offset >= stickAtOffset {
            frame.blitRows(from: stickyNav, srcY: 0, dstY: 0, rowCount: stickyNav.height)
        }
        return frame.toPixelBuffer()
    }

    private static func renderShrinkingHeaderViewport(page: PixelCanvas, tallHeader: PixelCanvas, shortHeader: PixelCanvas, shrinkAtOffset: Int, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        let active = offset >= shrinkAtOffset ? shortHeader : tallHeader
        frame.blitRows(from: active, srcY: 0, dstY: 0, rowCount: active.height)
        return frame.toPixelBuffer()
    }

    private static func renderFixedFooterViewport(page: PixelCanvas, footer: PixelCanvas, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        frame.blitRows(from: footer, srcY: 0, dstY: viewHeight - footer.height, rowCount: footer.height)
        return frame.toPixelBuffer()
    }

    private static func renderHeaderAndFooterViewport(page: PixelCanvas, header: PixelCanvas, footer: PixelCanvas, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        frame.blitRows(from: header, srcY: 0, dstY: 0, rowCount: header.height)
        frame.blitRows(from: footer, srcY: 0, dstY: viewHeight - footer.height, rowCount: footer.height)
        return frame.toPixelBuffer()
    }

    private static func renderFixedSidebarViewport(page: PixelCanvas, sidebar: PixelCanvas, offset: Int, viewHeight: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        frame.blitRect(from: sidebar, srcX: 0, srcY: 0, dstX: 0, dstY: 0, w: sidebar.width, h: viewHeight)
        return frame.toPixelBuffer()
    }

    private static func renderAnimatedViewport(page: PixelCanvas, animPageRect: PixelRect, offset: Int, viewHeight: Int, frameIndex: Int) -> ScrollingCapturePixelBuffer {
        let frame = page.sliceRows(startY: offset, rowCount: viewHeight)
        var rng = DeterministicRng(seed: UInt64(frameIndex * 1009 + 77))
        let boxColor = Rgb(r: rng.nextByte(30, 240), g: rng.nextByte(30, 240), b: rng.nextByte(30, 240))
        let stripeColor = Rgb(r: rng.nextByte(30, 240), g: rng.nextByte(30, 240), b: rng.nextByte(30, 240))
        for py in animPageRect.y..<(animPageRect.y + animPageRect.height) {
            let vy = py - offset
            guard vy >= 0, vy < viewHeight else { continue }
            for px in animPageRect.x..<(animPageRect.x + animPageRect.width) {
                let stripe = ((px + py + frameIndex * 7) % 12) < 6
                frame.setPixel(x: px, y: vy, color: stripe ? boxColor : stripeColor)
            }
        }
        return frame.toPixelBuffer()
    }

    // MARK: - Verification & Detailed Failure Diagnostics

    private static func rowsMatch(
        actual: [UInt8],
        actualY: Int,
        expected: [UInt8],
        expectedY: Int,
        width: Int,
        compareStartX: Int,
        compareEndX: Int,
        ignoredMask: PixelRect?
    ) -> Bool {
        let aBase = actualY * width * 4
        let eBase = expectedY * width * 4
        if ignoredMask == nil {
            let startOff = compareStartX * 4
            let byteCount = (compareEndX - compareStartX) * 4
            if byteCount > 0 {
                let identical = actual.withUnsafeBytes { aRaw in
                    expected.withUnsafeBytes { eRaw in
                        guard let aPtr = aRaw.baseAddress, let ePtr = eRaw.baseAddress else { return false }
                        return memcmp(aPtr.advanced(by: aBase + startOff), ePtr.advanced(by: eBase + startOff), byteCount) == 0
                    }
                }
                if identical { return true }
            }
        }
        for x in compareStartX..<compareEndX {
            if let mask = ignoredMask, mask.contains(x: x, y: actualY) { continue }
            let ai = aBase + x * 4
            let ei = eBase + x * 4
            if actual[ai] != expected[ei] || actual[ai + 1] != expected[ei + 1] || actual[ai + 2] != expected[ei + 2] {
                return false
            }
        }
        return true
    }

    private static func findMatchingSourceRow(
        actual: [UInt8],
        actualY: Int,
        expected: [UInt8],
        expectedHeight: Int,
        width: Int,
        compareStartX: Int,
        compareEndX: Int,
        ignoredMask: PixelRect?
    ) -> Int? {
        for ey in 0..<expectedHeight {
            if rowsMatch(
                actual: actual,
                actualY: actualY,
                expected: expected,
                expectedY: ey,
                width: width,
                compareStartX: compareStartX,
                compareEndX: compareEndX,
                ignoredMask: ignoredMask
            ) {
                return ey
            }
        }
        return nil
    }

    private static func checkExactStitch(
        scenario: String,
        scrollPattern: String,
        expected: PixelCanvas,
        accumulator: ScrollingCaptureAccumulator,
        steps: [ScrollingCaptureStep],
        compareStartX: Int = 0,
        compareEndX: Int? = nil,
        ignoredMask: PixelRect? = nil
    ) -> String? {
        guard let result = accumulator.compose() else {
            return "[\(scenario) | \(scrollPattern)] compose() 返回 nil，期望高度=\(expected.height)"
        }
        let actual = result.image
        let width = expected.width
        let endX = compareEndX ?? width
        let heightDelta = actual.height - expected.height
        let commonHeight = min(actual.height, expected.height)
        let actualRGBA = actual.rgba

        if heightDelta == 0 && !accumulator.hasCoverageGap && ignoredMask == nil && compareStartX == 0 && endX == width {
            let totalBytes = commonHeight * width * 4
            let identical = actualRGBA.withUnsafeBytes { aRaw in
                expected.rgba.withUnsafeBytes { eRaw in
                    guard let aPtr = aRaw.baseAddress, let ePtr = eRaw.baseAddress else { return false }
                    return memcmp(aPtr, ePtr, totalBytes) == 0
                }
            }
            if identical { return nil }
        }

        var firstMismatch: Int?
        for y in 0..<commonHeight {
            if !rowsMatch(
                actual: actualRGBA,
                actualY: y,
                expected: expected.rgba,
                expectedY: y,
                width: width,
                compareStartX: compareStartX,
                compareEndX: endX,
                ignoredMask: ignoredMask
            ) {
                firstMismatch = y
                break
            }
        }

        if heightDelta == 0 && firstMismatch == nil && !accumulator.hasCoverageGap {
            return nil
        }

        var parts: [String] = []
        if heightDelta < 0 {
            parts.append("少了 \(-heightDelta) 行 (expected=\(expected.height), actual=\(actual.height))")
        } else if heightDelta > 0 {
            parts.append("多了 \(heightDelta) 行 (expected=\(expected.height), actual=\(actual.height))")
        } else if firstMismatch != nil {
            parts.append("高度一致 (\(actual.height)) 但像素不匹配")
        } else {
            parts.append("高度与像素一致 (\(actual.height))")
        }

        if accumulator.hasCoverageGap {
            parts.append("意外报告了 hasCoverageGap=true")
        }

        if let y = firstMismatch {
            if let matchedRow = findMatchingSourceRow(
                actual: actual.rgba,
                actualY: y,
                expected: expected.rgba,
                expectedHeight: expected.height,
                width: width,
                compareStartX: compareStartX,
                compareEndX: endX,
                ignoredMask: ignoredMask
            ) {
                let shift = matchedRow - y
                let detail = shift > 0 ? "跳过/少了 \(shift) 行" : "重复/多了 \(-shift) 行"
                parts.append("首个不匹配行 y=\(y) 实际对应期望行 \(matchedRow) (\(detail))")
            } else {
                parts.append("首个不匹配行 y=\(y) 在期望页面中找不到对应行（可能混入固定栏或错拼）")
            }
        }

        let stepSummary = steps.enumerated().map { "\($0.offset):\($0.element)" }.joined(separator: ", ")
        return "[\(scenario) | \(scrollPattern)] " + parts.joined(separator: "; ")
            + "; strips=\(accumulator.stripCount), truncated=\(accumulator.truncated), steps=[\(stepSummary)]"
    }

    private static func checkExactOrExplicitGap(
        scenario: String,
        scrollPattern: String,
        expected: PixelCanvas,
        accumulator: ScrollingCaptureAccumulator,
        steps: [ScrollingCaptureStep],
        sawCoverageGap: Bool
    ) -> String? {
        if sawCoverageGap { return nil }
        guard let error = checkExactStitch(
            scenario: scenario,
            scrollPattern: scrollPattern,
            expected: expected,
            accumulator: accumulator,
            steps: steps
        ) else {
            return nil
        }
        return "\(error) — 无法唯一对齐时必须明确报告 coverageGap，不得悄悄错拼或静默忽略。"
    }

    private static func makeSteadyOffsets(start: Int, step: Int, count: Int) -> [Int] {
        (0..<count).map { start + $0 * step }
    }

    private static func accumulateSteps(start: Int, _ deltas: Int...) -> [Int] {
        var result: [Int] = [start]
        var current = start
        for d in deltas {
            current += d
            result.append(current)
        }
        return result
    }

    // MARK: - 1. Plain Article (Light & Dark) + Core Scroll Patterns

    private static func plainArticleLightSteadySlow() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "SteadySlow(12px)"
        let offsets = makeSteadyOffsets(start: 0, step: 12, count: 41)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 1001, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func plainArticleDarkSteadySlow() -> String? {
        let scenario = "PlainArticleDark"
        let scroll = "SteadySlow(14px)"
        let offsets = makeSteadyOffsets(start: 0, step: 14, count: 36)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 1002, darkTheme: true)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func plainArticleLightFastSlowAlternating() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "FastSlowAlternating"
        let offsets = accumulateSteps(start: 0, 10, 145, 8, 160, 15, 130, 12, 150, 20, 110)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 1003, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func plainArticleLightJumpOverViewportThenRewind() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "JumpOverViewportThenRewind"
        let offsets = [0, 60, 120, 500, 540, 200, 280, 360, 440, 520]
        let page = buildArticlePage(width: defaultWidth, height: 540 + defaultViewHeight, seed: 1004, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if i == 3 {
                if step != .coverageGap || !acc.hasCoverageGap {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧跳过超过一屏 (offset 120->500)，应报告 coverageGap，实际 step=\(step), hasCoverageGap=\(acc.hasCoverageGap)"
                }
                if acc.estimatedHeight != 120 + defaultViewHeight {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧出现缺口时不得硬拼，期望高度=\(120 + defaultViewHeight)，实际=\(acc.estimatedHeight)（多了 \(acc.estimatedHeight - (120 + defaultViewHeight)) 行）"
                }
            } else if i == 4 {
                if !acc.hasCoverageGap || acc.estimatedHeight != 120 + defaultViewHeight {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧仍在缺口后 (offset 540)，应维持缺口且不硬拼，实际 hasCoverageGap=\(acc.hasCoverageGap), height=\(acc.estimatedHeight)"
                }
            } else if i == 5 {
                if acc.hasCoverageGap || (step != .kept && step != .gapCleared) {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧回滚到重叠处 (offset 200) 应消除缺口，实际 step=\(step), hasCoverageGap=\(acc.hasCoverageGap)"
                }
            }
        }

        let expected = page.sliceRows(startY: 0, rowCount: 520 + defaultViewHeight)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    private static func plainArticleLightMidScrollRewindUpThenDown() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "MidScrollRewindUpThenDown"
        let offsets = [0, 65, 130, 195, 260, 210, 150, 185, 240, 260, 325, 390, 455]
        let page = buildArticlePage(width: defaultWidth, height: 455 + defaultViewHeight, seed: 1005, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if i >= 5 && i <= 9 && acc.estimatedHeight != 260 + defaultViewHeight {
                return "[\(scenario) | \(scroll)] 第 \(i) 帧向上回滚/重走已覆盖区 (offset=\(offset)) 不应增长高度，期望=\(260 + defaultViewHeight)，实际=\(acc.estimatedHeight)（多了 \(acc.estimatedHeight - (260 + defaultViewHeight)) 行）"
            }
        }

        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func plainArticleLightPauseSeveralFrames() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "PauseSeveralFrames"
        let offsets = [0, 55, 110, 110, 110, 110, 110, 110, 165, 220, 220, 220, 275, 330]
        let page = buildArticlePage(width: defaultWidth, height: 330 + defaultViewHeight, seed: 1006, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        var prevHeight = 0
        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if i > 0 && offset == offsets[i - 1] && (step != .waiting || acc.estimatedHeight != prevHeight) {
                return "[\(scenario) | \(scroll)] 第 \(i) 帧停住未滚 (offset=\(offset)) 应返回 waiting 且高度不变，实际 step=\(step), height=\(acc.estimatedHeight) vs \(prevHeight)"
            }
            prevHeight = acc.estimatedHeight
        }

        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func plainArticleDarkBottomRepeatedFrames() -> String? {
        let scenario = "PlainArticleDark"
        let scroll = "BottomRepeatedFrames"
        let offsets = [0, 70, 140, 210, 280, 360, 360, 360, 360, 360, 360, 360, 360]
        let page = buildArticlePage(width: defaultWidth, height: 360 + defaultViewHeight, seed: 1007, darkTheme: true)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if i >= 6 && (step != .waiting || acc.estimatedHeight != page.height) {
                return "[\(scenario) | \(scroll)] 第 \(i) 帧滚到底后收到重复帧，应返回 waiting 且高度不变，实际 step=\(step), height=\(acc.estimatedHeight)（多了 \(acc.estimatedHeight - page.height) 行）"
            }
        }

        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func plainArticleLightReachHeightLimit() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "ReachHeightLimit"
        let width = 120
        let viewHeight = 400
        let stepSize = 240
        let maxLimit = ScrollingCapturePolicy.maxOutputHeight
        let offsets = makeSteadyOffsets(start: 0, step: stepSize, count: 71)
        let page = buildArticlePage(width: width, height: offsets.last! + viewHeight, seed: 1008, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: width, height: viewHeight)
        var steps: [ScrollingCaptureStep] = []
        var sawLimit = false

        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: viewHeight))
            steps.append(step)
            if step == .limit { sawLimit = true }
            if acc.estimatedHeight > maxLimit {
                return "[\(scenario) | \(scroll)] 第 \(i) 帧超过高度上限 \(maxLimit)，实际 height=\(acc.estimatedHeight)（多了 \(acc.estimatedHeight - maxLimit) 行）"
            }
        }

        if !sawLimit {
            return "[\(scenario) | \(scroll)] 滚动超过 \(maxLimit) 行但从未返回 limit 状态"
        }
        if !acc.truncated {
            return "[\(scenario) | \(scroll)] 达到高度上限后 truncated 应为 true"
        }
        let expected = page.sliceRows(startY: 0, rowCount: maxLimit)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    private static func plainArticleLightTrackpadMicroScroll() -> String? {
        let scenario = "PlainArticleLight"
        let scroll = "TrackpadMicroScroll(2px)"
        let offsets = makeSteadyOffsets(start: 0, step: 2, count: 101)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 1009, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    // MARK: - 2. Fixed Top Header & Sticky / Shrinking Nav

    private static func fixedDarkHeaderFastSlowAlternating() -> String? {
        let scenario = "FixedDarkHeader(48px)"
        let scroll = "FastSlowAlternating"
        let headerHeight = 48
        let offsets = accumulateSteps(start: 0, 12, 110, 18, 125, 10, 105, 25, 115)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 2001, darkTheme: false)
        let header = buildDarkHeader(width: defaultWidth, height: headerHeight, seed: 20011)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderFixedHeaderViewport(page: page, header: header, offset: offset, viewHeight: defaultViewHeight)))
        }

        let expected = page.sliceRows(startY: 0, rowCount: page.height)
        expected.blitRows(from: header, srcY: 0, dstY: 0, rowCount: headerHeight)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    private static func fixedDarkHeaderJumpOverViewportThenRewind() -> String? {
        let scenario = "FixedDarkHeader(44px)"
        let scroll = "JumpOverViewportThenRewind"
        let headerHeight = 44
        let offsets = [0, 55, 110, 480, 180, 250, 320, 390]
        let page = buildArticlePage(width: defaultWidth, height: 480 + defaultViewHeight, seed: 2002, darkTheme: false)
        let header = buildDarkHeader(width: defaultWidth, height: headerHeight, seed: 20021)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderFixedHeaderViewport(page: page, header: header, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if i == 3 {
                if step != .coverageGap || !acc.hasCoverageGap {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧跳过超过一屏 (110->480)，固定顶栏不得干扰缺口检测，实际 step=\(step), hasCoverageGap=\(acc.hasCoverageGap)"
                }
                if acc.estimatedHeight != 110 + defaultViewHeight {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧出现缺口时不得硬拼，期望高度=\(110 + defaultViewHeight)，实际=\(acc.estimatedHeight)"
                }
            } else if i == 4 {
                if acc.hasCoverageGap || (step != .kept && step != .gapCleared) {
                    return "[\(scenario) | \(scroll)] 第 \(i) 帧回滚到重叠处 (180) 应消除缺口，实际 step=\(step), hasCoverageGap=\(acc.hasCoverageGap)"
                }
            }
        }

        let expected = page.sliceRows(startY: 0, rowCount: 390 + defaultViewHeight)
        expected.blitRows(from: header, srcY: 0, dstY: 0, rowCount: headerHeight)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    private static func delayedStickyNavSteadyModerate() -> String? {
        let scenario = "DelayedStickyNav(sticks@68,h=28)"
        let scroll = "SteadyModerate"
        let stickAt = 68
        let navHeight = 28
        let offsets = [0, 25, 50, 75, 105, 140, 180, 225, 270, 315, 360]
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 2003, darkTheme: false)
        let nav = buildDarkHeader(width: defaultWidth, height: navHeight, seed: 20031)
        page.blitRows(from: nav, srcY: 0, dstY: stickAt, rowCount: navHeight)

        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderDelayedStickyViewport(page: page, stickyNav: nav, stickAtOffset: stickAt, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func shrinkingStickyHeaderSteadyModerate() -> String? {
        let scenario = "ShrinkingStickyHeader(48->24@40)"
        let scroll = "SteadyModerate"
        let tallH = 48
        let shortH = 24
        let shrinkAt = 40
        let offsets = [0, 20, 40, 70, 110, 150, 195, 240, 290, 340]
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 2004, darkTheme: false)
        let tallHeader = buildDarkHeader(width: defaultWidth, height: tallH, seed: 20041)
        let shortHeader = buildDarkHeader(width: defaultWidth, height: shortH, seed: 20042)

        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderShrinkingHeaderViewport(page: page, tallHeader: tallHeader, shortHeader: shortHeader, shrinkAtOffset: shrinkAt, offset: offset, viewHeight: defaultViewHeight)))
        }

        let expected = page.sliceRows(startY: 0, rowCount: page.height)
        expected.blitRows(from: tallHeader, srcY: 0, dstY: 0, rowCount: tallH)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    // MARK: - 3. Fixed Bottom Input Bar & Header + Footer

    private static func fixedBottomInputBarMidScrollRewindUpThenDown() -> String? {
        let scenario = "FixedBottomInputBar(36px)"
        let scroll = "MidScrollRewindUpThenDown"
        let footerHeight = 36
        let offsets = [0, 60, 120, 180, 135, 95, 140, 180, 240, 300, 360]
        let page = buildArticlePage(width: defaultWidth, height: 360 + defaultViewHeight, seed: 3001, darkTheme: false)
        let footer = buildBottomInputBar(width: defaultWidth, height: footerHeight, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderFixedFooterViewport(page: page, footer: footer, offset: offset, viewHeight: defaultViewHeight)))
        }

        let expected = page.sliceRows(startY: 0, rowCount: page.height)
        expected.blitRows(from: footer, srcY: 0, dstY: expected.height - footerHeight, rowCount: footerHeight)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    private static func fixedBottomInputBarDarkBottomRepeatedFrames() -> String? {
        let scenario = "FixedBottomInputBarDark(36px)"
        let scroll = "BottomRepeatedFrames"
        let footerHeight = 36
        let offsets = [0, 65, 130, 195, 260, 340, 340, 340, 340, 340, 340]
        let page = buildArticlePage(width: defaultWidth, height: 340 + defaultViewHeight, seed: 3002, darkTheme: true)
        let footer = buildBottomInputBar(width: defaultWidth, height: footerHeight, darkTheme: true)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderFixedFooterViewport(page: page, footer: footer, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if i >= 6 && (step != .waiting || acc.estimatedHeight != page.height) {
                return "[\(scenario) | \(scroll)] 第 \(i) 帧到底重复，应返回 waiting 且高度不变，实际 step=\(step), height=\(acc.estimatedHeight)"
            }
        }

        let expected = page.sliceRows(startY: 0, rowCount: page.height)
        expected.blitRows(from: footer, srcY: 0, dstY: expected.height - footerHeight, rowCount: footerHeight)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    private static func fixedHeaderAndFooterFastSlowAlternating() -> String? {
        let scenario = "FixedHeader(32)+Footer(36)"
        let scroll = "FastSlowAlternating"
        let headerHeight = 32
        let footerHeight = 36
        let offsets = accumulateSteps(start: 0, 14, 95, 10, 105, 18, 90, 22, 100)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 3003, darkTheme: false)
        let header = buildDarkHeader(width: defaultWidth, height: headerHeight, seed: 30031)
        let footer = buildBottomInputBar(width: defaultWidth, height: footerHeight, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderHeaderAndFooterViewport(page: page, header: header, footer: footer, offset: offset, viewHeight: defaultViewHeight)))
        }

        let expected = page.sliceRows(startY: 0, rowCount: page.height)
        expected.blitRows(from: header, srcY: 0, dstY: 0, rowCount: headerHeight)
        expected.blitRows(from: footer, srcY: 0, dstY: expected.height - footerHeight, rowCount: footerHeight)
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: expected, accumulator: acc, steps: steps)
    }

    // MARK: - 4. Fixed Sidebars (Narrow & Half-Width)

    private static func fixedNarrowSidebarSteadyModerate() -> String? {
        let scenario = "FixedNarrowSidebar(28/160)"
        let scroll = "SteadyModerate"
        let sidebarWidth = 28
        let offsets = [0, 45, 95, 150, 205, 260, 320, 380]
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 4001, darkTheme: false, leftMargin: sidebarWidth + 6)
        let sidebar = buildSidebar(width: sidebarWidth, height: defaultViewHeight, darkTheme: false, seed: 40011)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderFixedSidebarViewport(page: page, sidebar: sidebar, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps, compareStartX: sidebarWidth)
    }

    private static func fixedHalfWidthSidebarFastSlowAlternating() -> String? {
        let scenario = "FixedHalfWidthSidebar(80/160)"
        let scroll = "FastSlowAlternating"
        let sidebarWidth = 80
        let offsets = accumulateSteps(start: 0, 15, 110, 12, 130, 20, 105, 18, 120)
        let page = buildArticlePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 4002, darkTheme: false, leftMargin: sidebarWidth + 6)
        let sidebar = buildSidebar(width: sidebarWidth, height: defaultViewHeight, darkTheme: true, seed: 40021)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderFixedSidebarViewport(page: page, sidebar: sidebar, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps, compareStartX: sidebarWidth)
    }

    // MARK: - 5. Tables, Repeating Rows, Chat, Blank Regions, Code, Animation

    private static func uniformSimilarTableSteadySlow() -> String? {
        let scenario = "UniformSimilarTable(row=22px)"
        let scroll = "SteadySlow(16px)"
        let offsets = makeSteadyOffsets(start: 0, step: 16, count: 31)
        let page = buildUniformTablePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, rowHeight: 22, seed: 5001)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func identicalRepeatingRowsAmbiguousMustReportGap() -> String? {
        let scenario = "IdenticalRepeatingRows(period=20px)"
        let scroll = "SteadyNonMultiple(53px)"
        let offsets = [0, 40, 103, 156, 209, 262]
        let page = buildIdenticalRepeatingRowsPage(width: defaultWidth, height: offsets.last! + defaultViewHeight, introHeight: 90, rowHeight: 20, seed: 5002)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []
        var sawCoverageGap = false

        for offset in offsets {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if step == .coverageGap || acc.hasCoverageGap {
                sawCoverageGap = true
            }
        }
        return checkExactOrExplicitGap(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps, sawCoverageGap: sawCoverageGap)
    }

    private static func sparseChatBubblesFastSlowAlternating() -> String? {
        let scenario = "SparseChatBubblesLight"
        let scroll = "FastSlowAlternating"
        let offsets = accumulateSteps(start: 0, 18, 72, 22, 88, 30, 95, 35, 90)
        let page = buildSparseChatPage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 5003, darkTheme: false)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func largeBlankWithinViewportSteadyModerate() -> String? {
        let scenario = "LargeBlankWithinViewport(140px)"
        let scroll = "SteadyModerate(55px)"
        let offsets = makeSteadyOffsets(start: 0, step: 55, count: 11)
        let page = buildLargeBlankPage(width: defaultWidth, height: offsets.last! + defaultViewHeight, blankStart: 250, blankHeight: 140, seed: 5004)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func fullViewportBlankGapAmbiguousMustReportGap() -> String? {
        let scenario = "FullViewportBlankGap(360px>240px)"
        let scroll = "SteadyModerate(75px)"
        let offsets = makeSteadyOffsets(start: 0, step: 75, count: 10)
        let page = buildLargeBlankPage(width: defaultWidth, height: offsets.last! + defaultViewHeight, blankStart: 250, blankHeight: 360, seed: 5005)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []
        var sawCoverageGap = false

        for offset in offsets {
            let step = acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight))
            steps.append(step)
            if step == .coverageGap || acc.hasCoverageGap {
                sawCoverageGap = true
            }
        }
        return checkExactOrExplicitGap(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps, sawCoverageGap: sawCoverageGap)
    }

    private static func codeViewDarkSteadySlow() -> String? {
        let scenario = "CodeViewDark"
        let scroll = "SteadySlow(15px)"
        let offsets = makeSteadyOffsets(start: 0, step: 15, count: 33)
        let page = buildCodePage(width: defaultWidth, height: offsets.last! + defaultViewHeight, seed: 5006)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        for offset in offsets {
            steps.append(acc.accept(renderPlainViewport(page: page, offset: offset, viewHeight: defaultViewHeight)))
        }
        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps)
    }

    private static func animatedRegionPauseAndScroll() -> String? {
        let scenario = "AnimatedRegion(48x60)"
        let scroll = "PauseAndScroll"
        let offsets = [0, 45, 90, 90, 90, 90, 140, 195, 250, 305]
        let page = buildArticlePage(width: defaultWidth, height: 305 + defaultViewHeight, seed: 5007, darkTheme: false)
        let animRect = PixelRect(x: 100, y: 140, width: 48, height: 60)
        let acc = ScrollingCaptureAccumulator(width: defaultWidth, height: defaultViewHeight)
        var steps: [ScrollingCaptureStep] = []

        var prevHeight = 0
        for (i, offset) in offsets.enumerated() {
            let step = acc.accept(renderAnimatedViewport(page: page, animPageRect: animRect, offset: offset, viewHeight: defaultViewHeight, frameIndex: i))
            steps.append(step)
            if i >= 3 && i <= 5 && (step != .waiting || acc.estimatedHeight != prevHeight || acc.hasCoverageGap) {
                return "[\(scenario) | \(scroll)] 第 \(i) 帧页面停住仅局部动画变化 (offset=\(offset))，不应增长高度或报错，实际 step=\(step), height=\(acc.estimatedHeight) vs \(prevHeight), hasCoverageGap=\(acc.hasCoverageGap)"
            }
            prevHeight = acc.estimatedHeight
        }

        return checkExactStitch(scenario: scenario, scrollPattern: scroll, expected: page, accumulator: acc, steps: steps, ignoredMask: animRect)
    }
}
