import Foundation

public enum ScrollingCaptureStep: Sendable, Equatable { case waiting, kept, coverageGap, gapCleared, limit }

/// Turns viewport frames into one long image. Only downward progress is appended; a frame that cannot be
/// matched never moves the anchor and raises `hasCoverageGap` until the user scrolls back to known content.
///
/// 约定：已拼内容 + `footer` 始终等于“从第一屏顶部到锚点帧底部”。底部没有跟着滚动的行放在 `footer` 里，
/// 每次按最近两帧重新判断，所以底栏中途出现、消失或变高都能改回来。Not thread-safe.
public final class ScrollingCaptureAccumulator {
    private let width: Int
    private let height: Int
    private let maxOutputHeight: Int
    private var parts: [ScrollingCapturePixelBuffer] = []
    /// Bottom rows of the anchor frame that are held back from `parts`.
    private var footer: ScrollingCapturePixelBuffer?
    /// Last frame that extended the output.
    private var anchor: ScrollingCaptureFrameFeatures?
    /// Last recognised frame while the user is scrolled above the anchor, and its (negative) distance to it.
    private var rewound: (frame: ScrollingCaptureFrameFeatures, offset: Int)?
    /// Fixed bars seen when the page last moved.
    private var bars: ScrollingCaptureBars?
    /// Tightest confirmed bottom bar height seen while a footer remained present (guards truncation against transient blank padding above the footer).
    private var confirmedFooterHeight: Int?
    private var reachedLimit = false

    public private(set) var stripCount = 0
    public private(set) var estimatedHeight = 0
    public private(set) var hasCoverageGap = false
    public private(set) var truncated = false

    public convenience init(width: Int, height: Int) {
        self.init(width: width, height: height, maxOutputHeight: ScrollingCapturePolicy.maxOutputHeight)
    }

    public init(width: Int, height: Int, maxOutputHeight: Int) {
        self.width = width
        self.height = height
        self.maxOutputHeight = maxOutputHeight
    }

    /// 完整分辨率 RGBA 一帧
    public func accept(_ frame: ScrollingCapturePixelBuffer) -> ScrollingCaptureStep {
        guard !reachedLimit else { return .waiting }
        return accept(ScrollingCaptureFrameFeatures(frame)) { frame }
    }

    /// Same as `accept(_:)`, but only asks for the full frame when it is going to be kept.
    public func accept(
        _ features: ScrollingCaptureFrameFeatures,
        loadFrame: () -> ScrollingCapturePixelBuffer?
    ) -> ScrollingCaptureStep {
        guard features.sourceWidth == width, features.height == height else { return .waiting }
        guard let anchor else {
            guard let frame = loadFrame() else { return .waiting }
            self.anchor = features
            parts = [frame]
            stripCount = 1
            estimatedHeight = height
            return .kept
        }

        // 到上限后不再拼，也不再报缺口。
        if reachedLimit { return .waiting }

        let match = ScrollingCaptureAligner.align(previous: anchor, next: features, knownBars: bars)
        switch match.alignment(viewHeight: height) {
        case let .extendDown(novelRows):
            return commit(features, match: match, novelRows: novelRows, loadFrame: loadFrame)

        case .identical, .contained:
            // 锚点不动，小位移累积到够大再一起拼。位置完全没变时只刷新比对用的画面，
            // 这样页面里慢慢加载或播放的内容不会越差越多、最后对不上。
            if match.shift == 0 { self.anchor = features }
            rewound = nil
            return clearGap()

        case let .extendUp(novelRows):
            // 只向下拼；记住回看到了哪里，继续往上翻时不误报缺口。
            rewound = (features, -novelRows)
            return clearGap()

        case .unmatched:
            if let rewound, let shift = ScrollingCaptureAligner.align(previous: rewound.frame, next: features).shift,
               rewound.offset + shift < 0 {
                self.rewound = (features, rewound.offset + shift)
                return clearGap()
            }
            // Never advance the anchor across content nobody has seen.
            if hasCoverageGap { return .waiting }
            hasCoverageGap = true
            return .coverageGap
        }
    }

    private func clearGap() -> ScrollingCaptureStep {
        guard hasCoverageGap else { return .waiting }
        hasCoverageGap = false
        return .gapCleared
    }

    private func commit(
        _ features: ScrollingCaptureFrameFeatures,
        match: ScrollingCaptureMatch,
        novelRows: Int,
        loadFrame: () -> ScrollingCapturePixelBuffer?
    ) -> ScrollingCaptureStep {
        let remaining = maxOutputHeight - estimatedHeight
        guard remaining > 0 else {
            hasCoverageGap = false
            truncated = true
            reachedLimit = true
            return .limit
        }
        guard let frame = loadFrame() else { return .waiting }

        let rows = min(novelRows, remaining)
        // 达到高度上限被截断时，底栏高度不超过静止固定底栏与此前已确认的最小底栏，避免截断帧把空白/周期行误留进底栏导致吞行。
        let footerRows: Int
        if rows < novelRows {
            var maxBar = match.bars.bottom
            if stripCount > 1 {
                maxBar = min(maxBar, footer?.height ?? 0)
            }
            if let confirmedFooterHeight {
                maxBar = min(maxBar, confirmedFooterHeight)
            }
            footerRows = min(match.footerRows, maxBar)
        } else {
            footerRows = match.footerRows
        }
        holdBack(footerRows)
        let start = height - footerRows - novelRows
        parts.append(frame.rows(start..<(start + rows)))
        footer = footerRows > 0 ? frame.rows((height - footerRows)..<height) : nil
        if footerRows == 0 {
            confirmedFooterHeight = nil
        } else if match.bars.bottom > 0 {
            let observed = min(footerRows, match.bars.bottom)
            confirmedFooterHeight = confirmedFooterHeight.map { min($0, observed) } ?? observed
        }
        anchor = features
        bars = match.bars
        rewound = nil
        hasCoverageGap = false
        stripCount += 1
        estimatedHeight += rows

        if stripCount >= ScrollingCapturePolicy.maxStrips || estimatedHeight >= maxOutputHeight {
            reachedLimit = true
            truncated = novelRows > rows || stripCount >= ScrollingCapturePolicy.maxStrips
            return .limit
        }
        return .kept
    }

    /// Moves rows between `parts` and `footer` until the footer holds exactly `rows` rows of the anchor frame.
    private func holdBack(_ rows: Int) {
        let held = footer?.height ?? 0
        if let footer, rows < held {
            parts.append(footer.rows(0..<(held - rows)))
        }
        var excess = rows - held
        while excess > 0, let last = parts.popLast() {
            if last.height > excess { parts.append(last.rows(0..<(last.height - excess))) }
            excess -= last.height
        }
    }

    /// 拼成一整张，只能调用一次：每段拷进结果后立刻释放，条带和成品不会同时占两份内存。
    public func compose() -> ScrollingCaptureStitchResult? {
        if let footer { parts.append(footer) }
        footer = nil
        reachedLimit = true
        guard !parts.isEmpty else { return nil }
        let rows = parts.reduce(0) { $0 + $1.height }
        parts.reverse()
        let image = ScrollingCapturePixelBuffer(width: width, height: rows) { target in
            var offset = 0
            while let piece = parts.popLast() {
                piece.pixels.withUnsafeBytes {
                    UnsafeMutableRawBufferPointer(rebasing: target[offset...]).copyMemory(from: $0)
                    offset += $0.count
                }
            }
        }
        return ScrollingCaptureStitchResult(image: image, truncated: truncated, stripCountUsed: stripCount)
    }

    /// A narrow thumbnail of everything stitched so far, sampled straight from the strips.
    public func preview(width targetWidth: Int = ScrollingCapturePolicy.previewWidth) -> ScrollingCapturePixelBuffer? {
        let pieces = parts + (footer.map { [$0] } ?? [])
        let total = pieces.reduce(0) { $0 + $1.height }
        guard total > 0 else { return nil }
        let outputWidth = min(width, targetWidth)
        let outputHeight = max(1, total * outputWidth / width)
        return ScrollingCapturePixelBuffer(width: outputWidth, height: outputHeight) { target in
            var index = 0
            var top = 0
            for row in 0..<outputHeight {
                let source = row * total / outputHeight
                while source >= top + pieces[index].height {
                    top += pieces[index].height
                    index += 1
                }
                let line = (source - top) * width * 4
                pieces[index].pixels.withUnsafeBytes { bytes in
                    for column in 0..<outputWidth {
                        let pixel = line + column * width / outputWidth * 4
                        target.storeBytes(
                            of: bytes.loadUnaligned(fromByteOffset: pixel, as: UInt32.self),
                            toByteOffset: (row * outputWidth + column) * 4,
                            as: UInt32.self
                        )
                    }
                }
            }
        }
    }
}
