import Foundation

// 两帧之间的上下位移。只用整数运算，与 Windows 的 ScrollingOverlap 逐步对应，同一组画面两端结果相同。
//
// 判断顺序：
// 1. 把每行缩成最多 192 格亮度。
// 2. 去掉没有跟着滚动的列（侧栏）和滚动条滑块所在的窄列。
// 3. 用抽样行给每个可能的位移打分，取最好的若干个。
// 4. 逐行核对这些位移：重叠区里有内容的行要对得上，并且明显好过其它位移，否则算没对上。

/// One frame reduced to at most 192 luma cells per row. Every pixel row is kept.
public final class ScrollingCaptureFrameFeatures: @unchecked Sendable {
    public enum PixelLayout: Sendable { case rgba, bgra }

    public let sourceWidth: Int
    public let height: Int
    private let count: Int
    /// Cells per row, padded to a multiple of 16.
    let stride: Int
    let cells: UnsafeMutablePointer<UInt8>
    /// Range of each cell over the rows above and below, widened by the tolerance.
    let low: UnsafeMutablePointer<UInt8>
    let high: UnsafeMutablePointer<UInt8>
    /// 255 where the cell differs from the rows four above or below, so it says something about position.
    let detail: UnsafeMutablePointer<UInt8>

    public convenience init(_ buffer: ScrollingCapturePixelBuffer) {
        self.init(width: buffer.width, height: buffer.height)
        buffer.pixels.withUnsafeBytes {
            reduce(base: $0.baseAddress!, bytesPerRow: buffer.bytesPerRow, layout: .rgba)
        }
        summarizeNeighbours()
    }

    public convenience init(base: UnsafeRawPointer, bytesPerRow: Int, width: Int, height: Int, layout: PixelLayout) {
        self.init(width: width, height: height)
        reduce(base: base, bytesPerRow: bytesPerRow, layout: layout)
        summarizeNeighbours()
    }

    private init(width: Int, height: Int) {
        sourceWidth = width
        self.height = height
        count = min(width, ScrollingCapturePolicy.featureCellCount)
        stride = (count + 15) / 16 * 16
        let total = max(16, stride * height)
        cells = UnsafeMutableRawPointer.allocate(byteCount: total, alignment: 16).assumingMemoryBound(to: UInt8.self)
        low = UnsafeMutableRawPointer.allocate(byteCount: total, alignment: 16).assumingMemoryBound(to: UInt8.self)
        high = UnsafeMutableRawPointer.allocate(byteCount: total, alignment: 16).assumingMemoryBound(to: UInt8.self)
        detail = UnsafeMutableRawPointer.allocate(byteCount: total, alignment: 16).assumingMemoryBound(to: UInt8.self)
        cells.initialize(repeating: 0, count: total)
    }

    deinit {
        UnsafeMutableRawPointer(cells).deallocate()
        UnsafeMutableRawPointer(low).deallocate()
        UnsafeMutableRawPointer(high).deallocate()
        UnsafeMutableRawPointer(detail).deallocate()
    }

    @_optimize(speed)
    private func reduce(base: UnsafeRawPointer, bytesPerRow: Int, layout: PixelLayout) {
        // 1、2 或 4 个取样点，正好用移位求平均。
        let span = sourceWidth / count
        let samples = span >= 4 ? 4 : (span >= 2 ? 2 : 1)
        let shift = UInt32(samples == 4 ? 10 : (samples == 2 ? 9 : 8))
        let firstWeight: UInt32 = layout == .rgba ? 77 : 29
        let thirdWeight: UInt32 = layout == .rgba ? 29 : 77
        let offsets = UnsafeMutablePointer<Int>.allocate(capacity: count * samples)
        defer { offsets.deallocate() }
        for cell in 0..<count {
            let start = cell * sourceWidth / count
            let end = (cell + 1) * sourceWidth / count
            for sample in 0..<samples {
                offsets[cell * samples + sample] = (start + sample * (end - start) / samples) * 4
            }
        }
        for y in 0..<height {
            let row = base + y * bytesPerRow
            let target = cells + y * stride
            var position = 0
            for cell in 0..<count {
                var firstAndThird: UInt32 = 0
                var second: UInt32 = 0
                for _ in 0..<samples {
                    let pixel = UInt32(littleEndian: row.loadUnaligned(fromByteOffset: offsets[position], as: UInt32.self))
                    firstAndThird &+= pixel & 0x00FF_00FF
                    second &+= (pixel >> 8) & 0xFF
                    position &+= 1
                }
                let luma = (firstAndThird & 0xFFFF) &* firstWeight &+ second &* 150 &+ (firstAndThird >> 16) &* thirdWeight
                target[cell] = UInt8(truncatingIfNeeded: luma >> shift)
            }
        }
    }

    @_optimize(speed)
    private func summarizeNeighbours() {
        let tolerance = SIMD16<UInt8>(repeating: UInt8(ScrollingCapturePolicy.cellTolerance))
        let ceiling = SIMD16<UInt8>(repeating: 255) &- tolerance
        let detailThreshold = SIMD16<UInt8>(repeating: UInt8(ScrollingCapturePolicy.detailThreshold))
        let reach = ScrollingCapturePolicy.detailReach
        // 热循环里用 while 和不检查溢出的加法：逐元素的溢出检查会让这里慢几倍。
        var y = 0
        while y < height {
            let here = cells + y * stride
            let above = cells + max(0, y - 1) * stride
            let below = cells + min(height - 1, y + 1) * stride
            let farAbove = cells + max(0, y - reach) * stride
            let farBelow = cells + min(height - 1, y + reach) * stride
            let row = y &* stride
            var x = 0
            while x < stride {
                let v = here.vector(x), a = above.vector(x), b = below.vector(x)
                var lo = v.smaller(a).smaller(b)
                var hi = v.larger(a).larger(b)
                lo = lo.larger(tolerance) &- tolerance
                hi = hi.smaller(ceiling) &+ tolerance
                let far = v.distance(farAbove.vector(x)).larger(v.distance(farBelow.vector(x)))
                low.store(lo, row &+ x)
                high.store(hi, row &+ x)
                detail.store((far .> detailThreshold).bytes, row &+ x)
                x &+= 16
            }
            y &+= 1
        }
    }
}

private extension UnsafeMutablePointer where Pointee == UInt8 {
    @inline(__always)
    func vector(_ offset: Int) -> SIMD16<UInt8> {
        UnsafeRawPointer(self + offset).assumingMemoryBound(to: SIMD16<UInt8>.self).pointee
    }

    @inline(__always)
    func store(_ value: SIMD16<UInt8>, _ offset: Int) {
        UnsafeMutableRawPointer(self + offset).assumingMemoryBound(to: SIMD16<UInt8>.self).pointee = value
    }
}

private extension SIMD16 where Scalar == UInt8 {
    // 用位运算挑大小：编译器会合成单条取最大 / 最小指令，`replacing(with:where:)` 则会逐个元素处理。
    @inline(__always) func larger(_ other: Self) -> Self {
        let mask = (self .> other).bytes
        return (self & mask) | (other & ~mask)
    }
    @inline(__always) func smaller(_ other: Self) -> Self {
        let mask = (self .< other).bytes
        return (self & mask) | (other & ~mask)
    }
    @inline(__always) func distance(_ other: Self) -> Self {
        let mask = (self .> other).bytes
        return ((self &- other) & mask) | ((other &- self) & ~mask)
    }
    /// Adjacent lanes added together. Splitting into halves instead would go lane by lane.
    @inline(__always) var pairSums: SIMD8<UInt16> {
        let pairs = unsafeBitCast(self, to: SIMD8<UInt16>.self)
        return (pairs & 0xFF) &+ (pairs &>> 8)
    }
    /// The low 16-bit lane for each byte lane; 255 widens to 65535.
    @inline(__always) var wide: SIMD16<UInt16> {
        let value = SIMD16<UInt16>(truncatingIfNeeded: self)
        return value | (value &<< 8)
    }
    @inline(__always) var isZero: Bool {
        let halves = unsafeBitCast(self, to: SIMD2<UInt64>.self)
        return (halves[0] | halves[1]) == 0
    }
}

private extension SIMDMask where Storage == SIMD16<Int8> {
    /// 255 in every true lane.
    @inline(__always) var bytes: SIMD16<UInt8> { unsafeBitCast(self, to: SIMD16<UInt8>.self) }
}

/// Rows at the top and bottom of the view that stay put.
public struct ScrollingCaptureBars: Sendable, Equatable {
    public var top = 0
    public var bottom = 0
}

/// Where the next frame sits relative to the previous one.
public struct ScrollingCaptureMatch: Sendable, Equatable {
    /// Rows the content moved up (positive when the user scrolled down). Nil when nothing can be trusted.
    public var shift: Int?
    /// Rows at the bottom of the previous frame that did not move with the content.
    public var footerRows = 0
    /// Rows with content at both edges that are the same in the two frames.
    public var bars = ScrollingCaptureBars()
    /// Every row is unchanged.
    public var isIdentical = false

    static let unmatched = ScrollingCaptureMatch(shift: nil)

    public func alignment(viewHeight: Int) -> ScrollingCaptureAlignment {
        guard let shift else { return .unmatched }
        if isIdentical { return .identical }
        let minimum = ScrollingCapturePolicy.minimumNovelRows(viewHeight: viewHeight)
        if shift >= minimum { return .extendDown(novelRows: shift) }
        if shift <= -minimum { return .extendUp(novelRows: -shift) }
        return .contained
    }
}

public enum ScrollingCaptureAligner {
    /// `knownBars` are the bars seen when the page last moved. 有了它才能分清“页面停着、中间在放视频”和“只剩固定栏没变”。
    public static func align(
        previous: ScrollingCaptureFrameFeatures,
        next: ScrollingCaptureFrameFeatures,
        knownBars: ScrollingCaptureBars? = nil
    ) -> ScrollingCaptureMatch {
        guard previous.sourceWidth == next.sourceWidth, previous.height == next.height, next.height >= 16 else {
            return .unmatched
        }
        return Comparison(previous: previous, next: next).resolve(knownBars: knownBars)
    }
}

/// Scratch state for one pair of frames.
private final class Comparison {
    /// One byte per block of 16 columns.
    private typealias Blocks = SIMD16<UInt8>

    /// A shift checked against every overlapping row.
    private struct Candidate {
        var shift: Int
        /// Overlap rows with content that agrees.
        var matching = 0
        /// First and last agreeing row, in rows of the lower frame.
        var firstMatch = 0
        var lastMatch = 0
        /// Kept body range after trimming a changed header or footer, in rows of the lower frame.
        var segmentStart = 0
        var segmentEnd = 0
        /// Per block: rows that agree, and rows that disagree in short runs (lines of text, not whole pictures).
        var agreeing = [Int](repeating: 0, count: 16)
        var scattered = [Int](repeating: 0, count: 16)
        /// Per block: how many eighths of the view those runs are spread over.
        var places = [Int](repeating: 0, count: 16)
        /// That many eighths means the block is wrong all over.
        var widespread = 5
        /// Per block: rows that disagree, long runs counted only up to a cap.
        var disagreeing = [Int](repeating: 0, count: 16)
        /// Tallest disagreement in any block cut off at the ends as a header or footer that changed.
        var excludedRows = 0
        /// Raw count of disagreeing rows cut off at the ends (uncapped by blockCap).
        var excludedSpan = 0
        /// Whether those rows span the view, as a bar does. 只有个别块对不上的，多半是内容本来就不同。
        var isExcludedWide = false
        /// Block rows live in the shared tables at this slot.
        var slot = 0
        /// Blocks that moved with this shift; the others belong to a sidebar with its own motion.
        var blocks = [Bool](repeating: true, count: 16)
        var isTrusted = false

        /// 要么不一致的行太多，要么从上到下到处都有一点（每行都差一两个数字）。光标、按钮只会集中在一两处。
        func disagrees(in block: Int) -> Bool {
            scattered[block] >= 4 && (places[block] >= widespread || scattered[block] * 2 > agreeing[block])
        }
        func total(_ counts: [Int], in blocks: [Bool]) -> Int { counts.indices.reduce(0) { $0 + (blocks[$1] ? counts[$1] : 0) } }
    }

    private let previous: ScrollingCaptureFrameFeatures
    private let next: ScrollingCaptureFrameFeatures
    private let height: Int
    private let stride: Int
    /// Rows at the top / bottom that are the same in both frames.
    private var stillTop = 0
    private var stillBottom = 0
    /// The part of those rows that holds content, at most a third of the view: a fixed header or footer.
    private var topBar = 0
    private var bottomBar = 0
    /// Some columns were taken for a sidebar although a few of their cells changed.
    private var hasDoubtfulColumns = false
    /// 255 for columns that take part in the comparison.
    private let columns: UnsafeMutablePointer<UInt8>
    /// 255 for cells that hold content and stay at the same spot: 悬浮按钮、半截固定栏。
    private let pinned: UnsafeMutablePointer<UInt8>
    /// Per overlapping row and block: 255 where the block agrees / disagrees.
    private let agreements: UnsafeMutablePointer<Blocks>
    private let disagreements: UnsafeMutablePointer<Blocks>

    init(previous: ScrollingCaptureFrameFeatures, next: ScrollingCaptureFrameFeatures) {
        self.previous = previous
        self.next = next
        height = next.height
        stride = next.stride
        let slots = ScrollingCapturePolicy.candidateCount + 1
        columns = UnsafeMutableRawPointer.allocate(byteCount: max(16, stride), alignment: 16).assumingMemoryBound(to: UInt8.self)
        pinned = UnsafeMutableRawPointer.allocate(byteCount: max(16, stride * height), alignment: 16).assumingMemoryBound(to: UInt8.self)
        agreements = .allocate(capacity: slots * height)
        disagreements = .allocate(capacity: slots * height)
    }

    deinit {
        UnsafeMutableRawPointer(columns).deallocate()
        UnsafeMutableRawPointer(pinned).deallocate()
        agreements.deallocate()
        disagreements.deallocate()
    }

    func resolve(knownBars: ScrollingCaptureBars?) -> ScrollingCaptureMatch {
        measureStillRows()
        if stillTop == height { return ScrollingCaptureMatch(shift: 0, isIdentical: true) }
        if let shift = barelyMoved() { return ScrollingCaptureMatch(shift: shift) }
        // 只有占多数的列都没动、变化的只是一小块（光标、加载动画）时，这里就能得出“没滚动”。
        guard selectColumns() else {
            // 除了固定栏什么内容都没有时，空白滚过去也是这个样子，不能当作没滚动。
            let bars = knownBars ?? ScrollingCaptureBars()
            return stillContentRows(from: bars.top, to: height - bars.bottom) >= evidenceRows(0) ? ScrollingCaptureMatch(shift: 0) : .unmatched
        }

        let previousDetail = rowDetail(previous)
        defer { previousDetail.deallocate() }
        measureBars(previousDetail)
        markPinnedCells()
        let bars = ScrollingCaptureBars(top: topBar, bottom: bottomBar)
        var match = search()
        if match.shift == nil, includeStillColumns() {
            // 重复的表格里，大部分列看起来没动，其实是一样的字换了行。连它们一起比，往往就能分清。
            match = search()
        }
        match.bars = bars
        if match.shift == nil {
            let known = knownBars ?? ScrollingCaptureBars()
            let bodyStill = contentRows(beyond: known, within: bars) > height / 6
            // 大半个画面带着正文内容原地不动，变化的那段里还有别的列也没动：页面停着，只是局部在动。
            // 或者上次滚动时会动的内容现在原地不动（中间那段在放视频）。
            let pausedWithLocalMotion = (bars.top > height / 3 || bars.bottom > height / 3 || bars.top + bars.bottom > height / 2)
                && hasStillColumnsInside()
                && bodyStill
            let pausedBeyondKnownBars = knownBars != nil && bodyStill
            if pausedWithLocalMotion || pausedBeyondKnownBars {
                match.shift = 0
            }
        }
        return match
    }

    private func search() -> ScrollingCaptureMatch {
        let previousDetail = rowDetail(previous), nextDetail = rowDetail(next)
        defer { previousDetail.deallocate(); nextDetail.deallocate() }
        var candidates = [check(shift: 0, slot: 0)]
        for shift in likelyShifts(previousDetail, nextDetail) { candidates.append(check(shift: shift, slot: candidates.count)) }
        for index in candidates.indices { judge(&candidates[index], among: candidates) }
        guard var best = candidates.first(where: \.isTrusted) else { return .unmatched }
        for candidate in candidates where candidate.isTrusted && candidate.shift != best.shift && isBetter(candidate, than: best) {
            best = candidate
        }
        for rival in candidates where abs(rival.shift - best.shift) > 2 && isPlausible(rival, in: best.blocks) && !isBetter(best, than: rival) {
            // 两个位移都说得通（重复行、大片空白）：不猜。
            return .unmatched
        }
        // 渐变画面里错开一两行也算“对得上”，用全部重叠行的累计差值找到最低点。
        let rows = max(best.firstMatch, 3)..<max(best.firstMatch, 3, best.lastMatch - 2)
        let sums = (-3...3).map { difference(shift: best.shift + $0, rows: rows, blocks: best.blocks, ignoring: best) }
        var offset = 0
        for step in [-1, 1, -2, 2, -3, 3] where sums[step + 3] < sums[offset + 3] { offset = step }
        let shift = best.shift + offset
        var match = ScrollingCaptureMatch(shift: shift, footerRows: footerRows(best))
        // 静止的底栏整段留到最后；若底部完全跟着滚动内容走（footerRows == 0），只承认严格静止且含内容的部分（stillBottom），
        // 不把靠 glassTolerance 放宽凑出的浅色表格线/空白误当成固定底栏，也不丢掉微滚下的真实底栏。
        let stillBar = min(bottomBar, stillBottom)
        let bar = match.footerRows > 0 ? bottomBar : (stillBar > 0 && stillContentRows(from: height - stillBar, to: height) > 0 ? stillBar : 0)
        if bar > match.footerRows, height - bar - shift > best.firstMatch {
            match.footerRows = bar
        }
        return match
    }

    /// Agreeing rows needed before a shift is believed. 位移越大，重叠越少，碰巧相同的概率越高，要求也越高。
    private func evidenceRows(_ shift: Int) -> Int {
        max(min(12, height / 5), (height * 3 + max(0, abs(shift) - height / 4) * 20) / 100)
    }

    // MARK: Fixed regions

    @_optimize(speed)
    private func measureStillRows() {
        while stillTop < height, isStill(row: stillTop) { stillTop += 1 }
        guard stillTop < height else { return }
        while isStill(row: height - 1 - stillBottom) { stillBottom += 1 }
    }

    /// 每一格都没超出上下相邻行的范围：最多动了一行。这时大部分格子看起来没变，按列挑选会把正文误当成侧栏。
    @_optimize(speed)
    private func barelyMoved() -> Int? {
        for offset in Swift.stride(from: 0, to: stride * height, by: 16) {
            let p = previous.cells.vector(offset), q = next.cells.vector(offset)
            let outside = (q .> previous.high.vector(offset)).bytes | (q .< previous.low.vector(offset)).bytes
                | (p .> next.high.vector(offset)).bytes | (p .< next.low.vector(offset)).bytes
            guard outside.isZero else { return nil }
        }
        // 固定栏留在原处，不能让它替正文作证；剩下的几乎是空白时，两屏相像说明不了什么。
        let rows = max(1, stillTop)..<max(1, stillTop, height - 1 - max(1, stillBottom))
        let content = rows.reduce(0) { count, y in
            count + (Swift.stride(from: y * stride, to: (y + 1) * stride, by: 16).contains { !previous.detail.vector($0).isZero } ? 1 : 0)
        }
        guard content >= evidenceRows(0) else { return nil }
        // 完全没变的列是侧栏或空白，只看变了的列。
        let tolerance = Blocks(repeating: UInt8(ScrollingCapturePolicy.stillTolerance))
        for x in Swift.stride(from: 0, to: stride, by: 16) {
            var moved = Blocks.zero
            for offset in Swift.stride(from: x, to: stride * height, by: stride) {
                moved |= (previous.cells.vector(offset).distance(next.cells.vector(offset)) .> tolerance).bytes
            }
            columns.store(moved, x)
        }
        pinned.initialize(repeating: 0, count: stride * height)
        let all = [Bool](repeating: true, count: 16)
        let sums = (-1...1).map { difference(shift: $0, rows: rows, blocks: all) }
        return sums[0] < sums[1] && sums[0] <= sums[2] ? -1 : (sums[2] < sums[1] ? 1 : 0)
    }

    @_optimize(speed)
    private func isStill(row: Int, tolerance: Int = ScrollingCapturePolicy.stillTolerance) -> Bool {
        let a = previous.cells + row * stride, b = next.cells + row * stride
        let tolerance = SIMD16<UInt8>(repeating: UInt8(tolerance))
        for x in Swift.stride(from: 0, to: stride, by: 16)
        where !(a.vector(x).distance(b.vector(x)) .> tolerance).bytes.isZero {
            return false
        }
        return true
    }

    /// Unchanged rows with content inside `bars`, leaving out the bars that are already known.
    private func contentRows(beyond known: ScrollingCaptureBars, within bars: ScrollingCaptureBars) -> Int {
        stillContentRows(from: known.top, to: bars.top) + stillContentRows(from: height - bars.bottom, to: height - known.bottom)
    }

    /// Rows holding content that is unchanged at the same position.
    @_optimize(speed)
    private func stillContentRows(from start: Int, to end: Int) -> Int {
        let tolerance = SIMD16<UInt8>(repeating: UInt8(ScrollingCapturePolicy.stillTolerance))
        var count = 0
        for y in start..<max(start, end) {
            var any = SIMD16<UInt8>.zero
            for offset in Swift.stride(from: y * stride, to: (y + 1) * stride, by: 16) {
                let same = (previous.cells.vector(offset).distance(next.cells.vector(offset)) .<= tolerance).bytes
                any |= same & previous.detail.vector(offset) & next.detail.vector(offset)
            }
            if !any.isZero { count += 1 }
        }
        return count
    }

    /// 两端没动的行里要真有内容才算固定栏；碰巧都是空白的页边不算。
    /// 半透明的栏会透出一点下面的内容，所以靠边的五分之一放宽到“只差一点”。
    private func measureBars(_ detail: UnsafeMutablePointer<UInt8>) {
        let reach = ScrollingCapturePolicy.detailReach
        let glass = ScrollingCapturePolicy.glassTolerance
        var top = stillTop, bottom = stillBottom
        while top < height / 5, isStill(row: top, tolerance: glass) { top += 1 }
        while bottom < height / 5, isStill(row: height - 1 - bottom, tolerance: glass) { bottom += 1 }
        bottom = min(bottom, height - top)
        if let last = (0..<max(0, top - reach)).last(where: { detail[$0] != 0 }) {
            topBar = top - last > reach * 2 + 1 && isPageBackground(row: top - 1, beyond: top) ? last + 1 : top
        }
        if let last = (0..<max(0, bottom - reach)).last(where: { detail[height - 1 - $0] != 0 }) {
            bottomBar = bottom - last > reach * 2 + 1 && isPageBackground(row: height - bottom, beyond: height - 1 - bottom) ? last + 1 : bottom
        }
    }

    /// 每列块里最常见的亮度当作页面底色；没动而且不是底色的格子才算“钉在原地”。
    @_optimize(speed)
    private func markPinnedCells() {
        let counts = UnsafeMutablePointer<Int32>.allocate(capacity: 256)
        defer { counts.deallocate() }
        let still = Blocks(repeating: UInt8(ScrollingCapturePolicy.stillTolerance))
        let tolerance = Blocks(repeating: UInt8(ScrollingCapturePolicy.cellTolerance))
        for x in Swift.stride(from: 0, to: stride, by: 16) {
            counts.initialize(repeating: 0, count: 256)
            for y in Swift.stride(from: 0, to: height, by: 4) {
                for lane in 0..<16 { counts[Int(previous.cells[y * stride + x + lane])] &+= 1 }
            }
            var background = 0
            for value in 1..<256 where counts[value] > counts[background] { background = value }
            let page = Blocks(repeating: UInt8(background))
            for y in 0..<height {
                let offset = y * stride + x
                let a = previous.cells.vector(offset)
                let same = (a.distance(next.cells.vector(offset)) .<= still).bytes
                let solid = same & (a.distance(page) .> tolerance).bytes
                pinned.store((same & Blocks(repeating: 1)) | (solid & Blocks(repeating: 2)), offset)
            }
        }
    }

    /// Whether a flat row simply continues into the moving part, i.e. it is blank page rather than the edge of a bar.
    private func isPageBackground(row: Int, beyond: Int) -> Bool {
        guard beyond >= 0, beyond < height else { return false }
        let same = (0..<stride).filter {
            abs(Int(next.cells[row * stride + $0]) - Int(next.cells[beyond * stride + $0])) <= ScrollingCapturePolicy.stillTolerance
        }.count
        return same * 4 >= stride * 3
    }

    /// Puts the columns that looked like a sidebar back in. False when that changes nothing.
    private func includeStillColumns() -> Bool {
        guard hasDoubtfulColumns else { return false }
        for x in 0..<stride { columns[x] = 255 }
        return true
    }

    /// Whether excluded columns hold content in the rows between the bars.
    private func hasStillColumnsInside() -> Bool {
        (topBar..<(height - bottomBar)).contains { y in
            (0..<stride).contains { columns[$0] == 0 && previous.detail[y * stride + $0] != 0 && next.detail[y * stride + $0] != 0 }
        }
    }

    /// Picks the columns that moved. False when nothing but small local changes happened.
    @_optimize(speed)
    private func selectColumns() -> Bool {
        let changed = UnsafeMutablePointer<Int32>.allocate(capacity: stride)
        let still = UnsafeMutablePointer<Int32>.allocate(capacity: stride)
        let detailed = UnsafeMutablePointer<Int32>.allocate(capacity: stride)
        defer { changed.deallocate(); still.deallocate(); detailed.deallocate() }
        let tolerance = SIMD16<UInt8>(repeating: UInt8(ScrollingCapturePolicy.stillTolerance))
        let one = SIMD16<UInt8>(repeating: 1)
        let rows = min(stillTop, height / 3)..<(height - min(stillBottom, height / 3))
        for x in Swift.stride(from: 0, to: stride, by: 16) {
            for lane in x..<(x + 16) { changed[lane] = 0; still[lane] = 0; detailed[lane] = 0 }
            var y = rows.lowerBound
            while y < rows.upperBound {
                // 8 位计数器最多累加 255 行再汇总。
                let end = min(rows.upperBound, y + 255)
                var changedCount = SIMD16<UInt8>.zero, stillCount = SIMD16<UInt8>.zero, detailCount = SIMD16<UInt8>.zero
                while y < end {
                    let offset = y * stride + x
                    let moved = (previous.cells.vector(offset).distance(next.cells.vector(offset)) .> tolerance).bytes
                    let a = previous.detail.vector(offset), b = next.detail.vector(offset)
                    changedCount = changedCount &+ (moved & one)
                    stillCount = stillCount &+ (a & ~moved & one)
                    detailCount = detailCount &+ ((a | b) & one)
                    y += 1
                }
                for lane in 0..<16 {
                    changed[x + lane] += Int32(changedCount[lane])
                    still[x + lane] += Int32(stillCount[lane])
                    detailed[x + lane] += Int32(detailCount[lane])
                }
            }
        }

        // 侧栏：有内容的格子绝大多数没动。
        for x in 0..<stride {
            columns[x] = still[x] > 0 && still[x] >= changed[x] * 8 ? 0 : 255
            if columns[x] == 0, changed[x] > 0 { hasDoubtfulColumns = true }
        }
        // 滚动条滑块：一两列里有大段变化，却几乎没有上下细节，走的也不是内容的位移。
        // 零零碎碎有很多处时，那是刚露出或快滚走的一行字，不是滑块。
        let narrow = max(1, stride / 24)
        var thumbs: [Int] = []
        var x = 0
        while x < stride {
            var end = x
            while end < stride, columns[end] != 0, changed[end] > 0, detailed[end] <= height / 16 { end += 1 }
            if end - x <= narrow { thumbs += x..<end }
            x = max(end, x + 1)
        }
        if thumbs.count <= narrow * 2 { for column in thumbs { columns[column] = 0 } }
        return (0..<stride).contains { columns[$0] != 0 && changed[$0] > 0 }
    }

    // MARK: Search

    /// Brightness of each row over the selected columns, added up in at most eight groups from left to right.
    @_optimize(speed)
    private func groupSums(_ frame: ScrollingCaptureFrameFeatures) -> UnsafeMutablePointer<SIMD8<UInt16>> {
        let sums = UnsafeMutablePointer<SIMD8<UInt16>>.allocate(capacity: height)
        let vectors = stride / 16
        for y in 0..<height {
            var row = SIMD8<UInt16>.zero
            for index in 0..<vectors {
                let group = vectors <= 8 ? index : index * 8 / vectors
                row[group] &+= (frame.cells.vector(y * stride + index * 16) & columns.vector(index * 16)).pairSums.wrappedSum()
            }
            sums[y] = row
        }
        return sums
    }

    @_optimize(speed)
    private func rowDetail(_ frame: ScrollingCaptureFrameFeatures) -> UnsafeMutablePointer<UInt8> {
        let result = UnsafeMutablePointer<UInt8>.allocate(capacity: height)
        for y in 0..<height {
            var any = SIMD16<UInt8>.zero
            for x in Swift.stride(from: 0, to: stride, by: 16) { any |= frame.detail.vector(y * stride + x) & columns.vector(x) }
            result[y] = any.isZero ? 0 : 1
        }
        return result
    }

    /// Scores every shift on a sample of rows and returns the best local minima.
    @_optimize(speed)
    private func likelyShifts(_ aDetail: UnsafeMutablePointer<UInt8>, _ bDetail: UnsafeMutablePointer<UInt8>) -> [Int] {
        let limit = ScrollingCapturePolicy.maximumShift(viewHeight: height)
        let a = groupSums(previous), b = groupSums(next)
        defer { a.deallocate(); b.deallocate() }
        let step = max(1, height / 400)
        let unknown = UInt32.max
        let costs = UnsafeMutablePointer<UInt32>.allocate(capacity: limit * 2 + 1)
        let innerCosts = UnsafeMutablePointer<UInt32>.allocate(capacity: limit * 2 + 1)
        defer { costs.deallocate(); innerCosts.deallocate() }
        for shift in -limit...limit {
            // 固定的顶栏、底栏在哪个位移下都对不上，不计入。
            let start = max(0, -shift) + topBar
            let end = min(height, height - shift) - bottomBar
            guard start < end else {
                costs[shift + limit] = unknown
                innerCosts[shift + limit] = unknown
                continue
            }
            // 两端各六分之一另外记账：顶栏、底栏变了样时，靠中间部分也能把真实位移选进来。
            let edge = min(height / 6, (end - start) / 3)
            let head = sampleCost(a, b, aDetail, bDetail, shift: shift, from: start, to: start + edge, step: step)
            let body = sampleCost(a, b, aDetail, bDetail, shift: shift, from: start + edge, to: end - edge, step: step)
            let tail = sampleCost(a, b, aDetail, bDetail, shift: shift, from: end - edge, to: end, step: step)
            let rows = head.rows + body.rows + tail.rows
            let needed = evidenceRows(shift)
            costs[shift + limit] = Int(rows) * step * 2 >= needed ? (head.cost + body.cost + tail.cost) * 16 / (rows + 4) : unknown
            innerCosts[shift + limit] = Int(body.rows) * step * 2 >= needed ? body.cost * 16 / (body.rows + 4) : unknown
        }
        // 重复的表格里一大半位移的粗略得分都差不多，所以先多取一些，再按格子细看一遍排序。
        let count = ScrollingCapturePolicy.candidateCount
        var pool = Array(bestMinima(costs, limit: limit).prefix(count * 3))
        for shift in bestMinima(innerCosts, limit: limit).prefix(count) where !pool.contains(shift) { pool.append(shift) }
        let ranked = pool.enumerated().map { (mismatch: sampleMismatch(shift: $0.element), order: $0.offset, shift: $0.element) }
            .sorted { ($0.mismatch, $0.order) < ($1.mismatch, $1.order) }
        var result = ranked.prefix(count * 3 / 4).map(\.shift)
        for shift in pool where result.count < count && !result.contains(shift) { result.append(shift) }
        return result
    }

    /// Share of blocks (0…1024) that disagree on a sample of rows, among blocks that hold content.
    @_optimize(speed)
    private func sampleMismatch(shift: Int) -> Int {
        let distance = abs(shift)
        let upper = shift >= 0 ? previous : next, lower = shift >= 0 ? next : previous
        let end = height - distance - bottomBar
        let step = max(1, (end - topBar) / 160)
        var wrong = 0, right = 0
        var y = topBar
        while y < end {
            let u = (y &+ distance) &* stride, l = y &* stride
            var x = 0
            while x < stride {
                let mask = columns.vector(x)
                if !mask.isZero {
                    let q = lower.cells.vector(l &+ x)
                    let outsideUpper = ((q .> upper.high.vector(u &+ x)).bytes | (q .< upper.low.vector(u &+ x)).bytes) & mask
                    var mismatch = false
                    if !outsideUpper.isZero {
                        let p = upper.cells.vector(u &+ x)
                        let outsideLower = (p .> lower.high.vector(l &+ x)).bytes | (p .< lower.low.vector(l &+ x)).bytes
                        mismatch = !(outsideUpper & outsideLower).isZero
                    }
                    if mismatch {
                        wrong &+= 1
                    } else if !((upper.detail.vector(u &+ x) | lower.detail.vector(l &+ x)) & mask).isZero {
                        right &+= 1
                    }
                }
                x &+= 16
            }
            y &+= step
        }
        return wrong * 1024 / (wrong + right + 4)
    }

    /// Capped difference over a sample of rows, counting only rows that hold content.
    @_optimize(speed)
    @inline(__always)
    private func sampleCost(
        _ a: UnsafeMutablePointer<SIMD8<UInt16>>,
        _ b: UnsafeMutablePointer<SIMD8<UInt16>>,
        _ aDetail: UnsafeMutablePointer<UInt8>,
        _ bDetail: UnsafeMutablePointer<UInt8>,
        shift: Int,
        from start: Int,
        to end: Int,
        step: Int
    ) -> (cost: UInt32, rows: UInt32) {
        let rowCap = UInt16(ScrollingCapturePolicy.searchRowCap)
        var cost: UInt32 = 0
        var rows: UInt32 = 0
        var y = start
        while y < end {
            let p = a[y &+ shift], q = b[y]
            let mask = unsafeBitCast(p .> q, to: SIMD8<UInt16>.self)
            // 每组最多 6120，八组相加不会溢出。
            let difference = (((p &- q) & mask) | ((q &- p) & ~mask)).wrappedSum()
            let hasDetail = UInt32(truncatingIfNeeded: aDetail[y &+ shift] | bDetail[y])
            cost &+= UInt32(truncatingIfNeeded: difference < rowCap ? difference : rowCap) &* hasDetail
            rows &+= hasDetail
            y &+= step
        }
        return (cost, rows)
    }

    private func bestMinima(_ costs: UnsafeMutablePointer<UInt32>, limit: Int) -> [Int] {
        var minima: [(cost: UInt32, shift: Int)] = []
        for index in 0...(limit * 2) where costs[index] != .max && index != limit {
            let left = index > 0 ? costs[index - 1] : .max
            let right = index < limit * 2 ? costs[index + 1] : .max
            if costs[index] <= left, costs[index] <= right { minima.append((costs[index], index - limit)) }
        }
        minima.sort { ($0.cost, abs($0.shift), $0.shift) < ($1.cost, abs($1.shift), $1.shift) }
        return minima.map(\.shift)
    }

    // MARK: Verification

    /// Compares every overlapping row of one shift, block by block. `upper` is the frame further up the page.
    @_optimize(speed)
    private func compareRows(upper: ScrollingCaptureFrameFeatures, lower: ScrollingCaptureFrameFeatures, distance: Int, slot: Int, ignoringPinned: Bool) {
        let pinned = pinned, forgiven = Blocks(repeating: ignoringPinned ? 2 : 0)
        // 两边都原地没动的格子说明不了位移，只在比较“没滚动”时算数。
        let inert = Blocks(repeating: distance == 0 ? 0 : 1)
        let agreements = agreements + slot * height, disagreements = disagreements + slot * height
        let columns = columns, stride = stride
        let upperCells = upper.cells, upperLow = upper.low, upperHigh = upper.high, upperDetail = upper.detail
        let lowerCells = lower.cells, lowerLow = lower.low, lowerHigh = lower.high, lowerDetail = lower.detail
        let rows = height - distance
        var y = 0
        while y < rows {
            let u = (y &+ distance) &* stride, l = y &* stride
            let agreement = UnsafeMutableRawPointer(agreements + y).assumingMemoryBound(to: UInt8.self)
            let disagreement = UnsafeMutableRawPointer(disagreements + y).assumingMemoryBound(to: UInt8.self)
            agreements[y] = .zero
            disagreements[y] = .zero
            var x = 0
            while x < stride {
                let mask = columns.vector(x)
                if !mask.isZero {
                    let block = x &>> 4
                    let q = lowerCells.vector(l &+ x)
                    // 允许落在上下相邻行之间：有些应用滚动时会停在半个像素上。
                    var outside = ((q .> upperHigh.vector(u &+ x)).bytes | (q .< upperLow.vector(u &+ x)).bytes) & mask
                    if !outside.isZero {
                        let p = upperCells.vector(u &+ x)
                        outside &= (p .> lowerHigh.vector(l &+ x)).bytes | (p .< lowerLow.vector(l &+ x)).bytes
                    }
                    var fixed = Blocks.zero
                    var hasFixed = false
                    var a = Blocks.zero, b = Blocks.zero
                    var loadedPinned = false
                    if ignoringPinned {
                        a = pinned.vector(u &+ x)
                        b = pinned.vector(l &+ x)
                        loadedPinned = true
                        let abForgiven = (a | b) & forgiven
                        if !abForgiven.isZero {
                            fixed = (abForgiven .> .zero).bytes
                            hasFixed = true
                            outside &= ~fixed
                        }
                    }
                    if outside.isZero {
                        var detail = (upperDetail.vector(u &+ x) | lowerDetail.vector(l &+ x)) & mask
                        if !detail.isZero {
                            var tooFixed = false
                            if hasFixed {
                                let fh = unsafeBitCast(fixed & 1, to: SIMD2<UInt64>.self)
                                tooFixed = fh[0].nonzeroBitCount + fh[1].nonzeroBitCount > 8
                                if !tooFixed { detail &= ~fixed }
                            }
                            if !tooFixed && !detail.isZero {
                                if distance != 0 {
                                    if !loadedPinned {
                                        a = pinned.vector(u &+ x)
                                        b = pinned.vector(l &+ x)
                                    }
                                    let abInert = a & b & inert
                                    if !abInert.isZero {
                                        detail &= ~(abInert .> .zero).bytes
                                    }
                                }
                                if !detail.isZero {
                                    agreement[block] = 255
                                }
                            }
                        }
                    } else {
                        disagreement[block] = 255
                    }
                }
                x &+= 16
            }
            y &+= 1
        }
    }

    @_optimize(speed)
    private func check(shift: Int, slot: Int) -> Candidate {
        let distance = abs(shift)
        compareRows(
            upper: shift >= 0 ? previous : next, lower: shift >= 0 ? next : previous,
            distance: distance, slot: slot, ignoringPinned: true
        )
        let agreements = agreements + slot * height, disagreements = disagreements + slot * height
        let rows = height - distance

        // 固定顶栏、底栏那几行既不算反证，碰巧对上了也不算证据。
        for y in 0..<rows where y < topBar || y + distance >= height - bottomBar {
            disagreements[y] = .zero
            agreements[y] = .zero
        }

        // 不一致的行旁边几行不算吻合。这样每行文字都差一两个字的错位（表格错开几行）攒不出“大部分吻合”。
        let reach = ScrollingCapturePolicy.mismatchReach
        var age = Blocks(repeating: 255)
        let one = Blocks(repeating: 1), old = Blocks(repeating: 254), limit = Blocks(repeating: UInt8(reach))
        for y in 0..<rows {
            age = (age.smaller(old) &+ one) & ~disagreements[y]
            agreements[y] &= (age .> limit).bytes
        }
        age = Blocks(repeating: 255)
        for y in Swift.stride(from: rows - 1, through: 0, by: -1) {
            age = (age.smaller(old) &+ one) & ~disagreements[y]
            agreements[y] &= (age .> limit).bytes
        }

        return tally(shift: shift, slot: slot, blocks: [Bool](repeating: true, count: 16))
    }

    /// Adds up the compared rows over some blocks.
    @_optimize(speed)
    private func tally(shift: Int, slot: Int, blocks: [Bool]) -> Candidate {
        let distance = abs(shift)
        let rows = height - distance
        let agreements = agreements + slot * height, disagreements = disagreements + slot * height
        let mask = blockMask(blocks), one = Blocks(repeating: 1)
        let eighth = max(1, height / 8)
        let usableRows = max(0, rows - topBar - bottomBar)
        var candidate = Candidate(shift: shift, slot: slot, blocks: blocks)
        candidate.widespread = max(1, min(5, usableRows / eighth))

        // 顶栏可能刚出现、变矮或还没吸住，底栏同理：允许从两端切掉一段对不上的行，再看剩下的部分。
        // 连成一片的不一致（动图、视频、还没加载的图片）只按一小段计，零散的不一致（文字对错行）逐行计。
        let barLimit = height / 3
        let blockCap = SIMD16<UInt16>(repeating: UInt16(max(8, height / 20)))
        var run = SIMD16<UInt16>.zero
        var score = 0, lowestPrefix = 0, segmentStart = 0
        var bestScore = Int.min, bestStart = 0, bestEnd = 0
        for y in 0..<rows {
            if y <= barLimit, score <= lowestPrefix { lowestPrefix = score; segmentStart = y }
            let wrong = (disagreements[y] & mask).wide
            run = (run &+ 1) & wrong
            score += Int((agreements[y] & mask & one).wrappedSum()) * 3
            score -= Int((unsafeBitCast(run .<= blockCap, to: SIMD16<UInt16>.self) & wrong & 1).wrappedSum()) * 7
            if y + 1 + distance >= height - barLimit, score - lowestPrefix > bestScore {
                bestScore = score - lowestPrefix
                bestStart = segmentStart
                bestEnd = y + 1
            }
        }
        guard bestScore > Int.min else { return candidate }

        run = .zero
        var first = -1, last = -1
        var agreeing = SIMD16<UInt16>.zero, disagreeing = SIMD16<UInt16>.zero, scattered = SIMD16<UInt16>.zero
        var places = SIMD16<UInt16>.zero, lastPlace = SIMD16<UInt16>.zero
        for y in 0...rows {
            // 多走一行，把最后一段不一致也收尾。
            let isInside = y >= bestStart && y < bestEnd
            let wrong = isInside ? (disagreements[y] & mask).wide : .zero
            let ended = unsafeBitCast(run .< blockCap, to: SIMD16<UInt16>.self) & ~wrong
            scattered = scattered &+ (run & ended)
            let place = SIMD16<UInt16>(repeating: UInt16(y / eighth + 1))
            let isNew = unsafeBitCast(run .> .zero, to: SIMD16<UInt16>.self) & ended & unsafeBitCast(lastPlace .< place, to: SIMD16<UInt16>.self)
            places = places &+ (isNew & 1)
            lastPlace = (lastPlace & ~isNew) | (place & isNew)
            run = (run &+ 1) & wrong
            disagreeing = disagreeing &+ (unsafeBitCast(run .<= blockCap, to: SIMD16<UInt16>.self) & wrong & 1)
            guard y < rows else { break }
            if isInside {
                agreeing = agreeing &+ ((agreements[y] & mask).wide & 1)
                if !(agreements[y] & mask).isZero {
                    candidate.matching += 1
                    if first < 0 { first = y }
                    last = y
                }
            }
        }
        // 切掉的部分同样按段计。
        var cut = SIMD16<UInt16>.zero
        var excludedSpan = 0
        for range in [0..<bestStart, bestEnd..<rows] {
            run = .zero
            for y in range {
                let wrongBytes = disagreements[y] & mask
                if !wrongBytes.isZero { excludedSpan += 1 }
                let wrong = wrongBytes.wide
                run = (run &+ 1) & wrong
                cut = cut &+ (unsafeBitCast(run .<= blockCap, to: SIMD16<UInt16>.self) & wrong & 1)
            }
        }
        candidate.excludedRows = Int(cut.max())
        candidate.excludedSpan = excludedSpan
        candidate.isExcludedWide = (0..<16).filter { cut[$0] > 0 }.count * 4 >= (0..<(stride / 16)).filter { blocks[$0] }.count * 3
        for block in 0..<16 {
            candidate.agreeing[block] = Int(agreeing[block])
            candidate.disagreeing[block] = Int(disagreeing[block])
            candidate.scattered[block] = Int(scattered[block])
            candidate.places[block] = Int(places[block])
        }
        candidate.firstMatch = max(0, first)
        candidate.lastMatch = max(0, last)
        candidate.segmentStart = bestStart
        candidate.segmentEnd = bestEnd
        return candidate
    }

    /// Decides whether a candidate explains the page: every block with content has to agree. 只差一列数字的错位也过不了。
    /// Blocks that disagree are allowed only when they follow one smaller shift of their own:
    /// 侧栏先跟着页面走一段再吸住时，同一时刻画面里有两种位移。
    private func judge(_ candidate: inout Candidate, among candidates: [Candidate]) {
        guard candidate.matching >= evidenceRows(candidate.shift) else { return }
        // 去掉侧栏后切掉的首尾会变，交界处可能又多出一块，所以最多重算两次。
        for pass in 0...2 {
            let wrong = (0..<16).filter { candidate.blocks[$0] && candidate.disagrees(in: $0) }
            if wrong.isEmpty { break }
            // 位移不大时重叠很多，一两处小地方（悬浮按钮的边、小动图旁边的字）对不上不影响结论。
            // 只在这几行上不同的重复表格不会因此错拼：错开几行的位移会同样说得通，最后按“分不清”处理。
            // 还有别的块对不上时不能先放过小块：它们往往是侧栏里字少的那一边，要和侧栏一起去掉。
            if abs(candidate.shift) <= height / 4, wrong.count * 48 <= stride,
               wrong.allSatisfy({ candidate.places[$0] <= 2 && candidate.scattered[$0] * 5 <= candidate.matching }) { break }
            guard pass < 2 else { return }
            let layered = (0..<16).filter { !candidate.blocks[$0] } + wrong
            let rest = (0..<16).filter { !layered.contains($0) }
            // 侧栏只会在左右两边，剩下的块要连成一片。
            guard let first = rest.first(where: { candidate.agreeing[$0] + candidate.disagreeing[$0] > 0 }),
                  let last = rest.last(where: { candidate.agreeing[$0] + candidate.disagreeing[$0] > 0 }),
                  !layered.contains(where: { $0 > first && $0 < last }) else { return }
            guard candidates.contains(where: { side in
                guard abs(side.shift) < abs(candidate.shift), abs(side.shift) < height / 3,
                      side.shift * candidate.shift >= 0,
                      // 小位移如果连正文也说得通，那它才是真正的位移，对不上的是另一个。
                      rest.contains(where: { side.disagrees(in: $0) }) else { return false }
                let own = layered.filter { side.agreeing[$0] >= evidenceRows(0) / 2 && !side.disagrees(in: $0) }
                // 两种位移交界的那一块可能两边都不完全吻合。
                return !own.isEmpty && layered.allSatisfy { own.contains($0) || own.contains($0 - 1) || own.contains($0 + 1) }
            }) else { return }
            candidate = tally(shift: candidate.shift, slot: candidate.slot, blocks: (0..<16).map { !layered.contains($0) })
            guard candidate.matching >= evidenceRows(candidate.shift) else { return }
        }
        let agreeing = candidate.total(candidate.agreeing, in: candidate.blocks)
        let matchSpan = candidate.lastMatch - candidate.firstMatch + 1
        // 避免吸顶栏单独对上后把下方整片不匹配正文按 blockCap 折算成很小的 excludedRows 切掉误判通过。
        let spanOK = abs(candidate.shift) > height / 2
            ? matchSpan >= candidate.excludedSpan * 3
            : matchSpan * 2 >= candidate.excludedSpan * 3
        candidate.isTrusted = (candidate.agreeing.indices.contains { candidate.blocks[$0] && candidate.agreeing[$0] >= evidenceRows(candidate.shift) / 2 })
            && agreeing * 3 >= candidate.total(candidate.disagreeing, in: candidate.blocks) * 7
            && candidate.matching >= candidate.excludedRows * (candidate.isExcludedWide ? 1 : abs(candidate.shift) <= height / 10 ? 2 : 3)
            && spanOK
    }

    /// Rows of the upper frame below the last agreeing row, when they hold something that stayed put.
    private func footerRows(_ candidate: Candidate) -> Int {
        let rows = height - abs(candidate.shift), last = candidate.lastMatch
        compareRows(
            upper: candidate.shift >= 0 ? previous : next, lower: candidate.shift >= 0 ? next : previous,
            distance: abs(candidate.shift), slot: candidate.slot, ignoringPinned: false
        )
        let disagreements = disagreements + candidate.slot * height
        let mask = blockMask(candidate.blocks)
        return ((last + 1)..<max(rows, last + 1)).contains { !(disagreements[$0] & mask).isZero } ? rows - last - 1 : 0
    }

    private func blockMask(_ blocks: [Bool]) -> Blocks {
        var mask = Blocks.zero
        for block in 0..<16 where blocks[block] { mask[block] = 255 }
        return mask
    }

    private func isPlausible(_ candidate: Candidate, in blocks: [Bool]) -> Bool {
        candidate.matching >= evidenceRows(0)
            && candidate.matching >= candidate.excludedRows
            && candidate.total(candidate.agreeing, in: blocks) >= candidate.total(candidate.disagreeing, in: blocks)
    }

    /// Compares two shifts on the rows both cover, so an animated area that fits neither has no say.
    @_optimize(speed)
    private func isBetter(_ a: Candidate, than b: Candidate) -> Bool {
        let mask = blockMask(a.blocks)
        // 证据悬殊：一两行碰巧相同的内容，抵不过大面积吻合。
        if a.isTrusted, a.total(a.agreeing, in: a.blocks) >= b.total(b.agreeing, in: a.blocks) * 3 { return true }
        let start = max(0, -a.shift, -b.shift)
        let end = height - max(0, a.shift, b.shift)
        // 一个往上、一个往下时，除了固定栏可能没有共同的行可比：只有一边完全说得通时才认它。
        if end - start - topBar - bottomBar < evidenceRows(0) {
            let agreeing = a.total(a.agreeing, in: a.blocks)
            return a.isTrusted && agreeing >= a.total(a.disagreeing, in: a.blocks) * 10
                && (!b.isTrusted || agreeing >= b.total(b.agreeing, in: a.blocks) * 3 / 2)
                && (0..<16).contains { a.blocks[$0] && (b.isTrusted ? b.scattered[$0] >= 4 : b.disagrees(in: $0)) }
        }
        // 吸顶顶栏/底栏会跟着页面走一段再停住：正文位移切掉这段整行栏后，别让只在栏里对得上、正文对不上的小位移反过来否决正文。
        let ignoreExcludedBar = a.isTrusted && !b.isTrusted && a.isExcludedWide
            && abs(b.shift) < abs(a.shift) && a.shift * b.shift >= 0
        let compareStart = ignoreExcludedBar ? max(start, a.segmentStart - min(0, a.shift)) : start
        let compareEnd = ignoreExcludedBar ? min(end, a.segmentEnd - min(0, a.shift)) : end
        let aBase = a.slot * height + min(0, a.shift), bBase = b.slot * height + min(0, b.shift)
        let aAgree = agreements + aBase, aWrong = disagreements + aBase
        let bAgree = agreements + bBase, bWrong = disagreements + bBase
        var onlyA = 0, onlyB = 0, shared = 0
        var y = compareStart
        while y < compareEnd {
            if !(aAgree[y] & bWrong[y] & mask).isZero { onlyA += 1 }
            if !(bAgree[y] & aWrong[y] & mask).isZero { onlyB += 1 }
            if !(aAgree[y] & bAgree[y] & mask).isZero { shared += 1 }
            y += 1
        }
        if onlyA >= max(4, evidenceRows(0) / 4), onlyA >= onlyB * 3 { return true }
        guard onlyB == 0, shared >= evidenceRows(0) / 2 else { return false }
        // 平滑渐变里相邻位移都“对得上”，按累计差值分高下。
        let aRows = (compareStart + min(0, a.shift))..<(compareEnd + min(0, a.shift)), bRows = (compareStart + min(0, b.shift))..<(compareEnd + min(0, b.shift))
        return difference(shift: b.shift, rows: bRows, blocks: a.blocks) >= difference(shift: a.shift, rows: aRows, blocks: a.blocks) * 3 + shared * 16
    }

    /// Sum of the cell differences over some rows of the lower frame, each row capped, leaving out fixed bars
    /// and the blocks that already disagree in `candidate` (videos would drown out everything else).
    @_optimize(speed)
    private func difference(shift: Int, rows: Range<Int>, blocks: [Bool], ignoring candidate: Candidate? = nil) -> Int {
        let distance = abs(shift)
        let upper = (shift >= 0 ? previous : next).cells, lower = (shift >= 0 ? next : previous).cells
        var total = 0
        for y in max(rows.lowerBound, topBar)..<max(rows.lowerBound, topBar, min(rows.upperBound, height - distance - bottomBar)) {
            var sum = SIMD8<UInt16>.zero
            let skipped = candidate.map { disagreements[$0.slot * height + y] } ?? .zero
            for x in Swift.stride(from: 0, to: stride, by: 16) where blocks[x / 16] && skipped[x / 16] == 0 {
                let u = (y + distance) * stride + x, l = y * stride + x
                let pFixed = (pinned.vector(u) | pinned.vector(l)) & 2
                var diff = upper.vector(u).distance(lower.vector(l)) & columns.vector(x)
                if !pFixed.isZero { diff &= ~(pFixed .> .zero).bytes }
                sum = sum &+ diff.pairSums
            }
            total += min(Int(sum.wrappedSum()), ScrollingCapturePolicy.searchRowCap)
        }
        return total
    }
}
