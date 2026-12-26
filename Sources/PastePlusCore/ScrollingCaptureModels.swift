import Foundation

// MARK: - Policy

/// Tunables for scrolling long-capture. Pure data — no AppKit. Windows 的 ScrollingCapturePolicy 与此相同。
public enum ScrollingCapturePolicy: Sendable {
    /// Sample rate for SCStream / strip evaluation.
    public static let targetFPS: Int = 30
    public static let maxStrips: Int = 512
    public static let maxOutputHeight: Int = 16_384
    /// Width of the side preview.
    public static let previewWidth: Int = 96
    /// Minimum novel rows as a percentage of the view (real progress).
    public static let minNovelPercent: Int = 1
    /// Maximum shift between two frames as a percentage of the view.
    public static let maxNovelPercent: Int = 84

    // 以下为亮度差（0…255）和行数，见 ScrollingCaptureAligner。
    public static let featureCellCount: Int = 192
    /// Cells within this distance count as equal when content has moved.
    static let cellTolerance: Int = 6
    /// Cells within this distance count as unchanged at the same position.
    static let stillTolerance: Int = 3
    /// 半透明顶栏、底栏在同一位置允许的差别。
    static let glassTolerance: Int = 48
    static let detailThreshold: Int = 5
    static let detailReach: Int = 4
    /// Shifts that go through full verification.
    static let candidateCount: Int = 32
    static let searchRowCap: Int = 1_500
    /// Rows this close to a disagreeing row do not count as agreeing.
    static let mismatchReach: Int = 8

    public static func minimumNovelRows(viewHeight: Int) -> Int {
        max(2, (viewHeight * minNovelPercent + 99) / 100)
    }

    public static func maximumShift(viewHeight: Int) -> Int {
        viewHeight * maxNovelPercent / 100
    }
}

// MARK: - Pixel buffer

/// Tight RGBA8888 bitmap used by the stitcher (row-major, 4 bytes/pixel).
public struct ScrollingCapturePixelBuffer: Sendable {
    public let width: Int
    public let height: Int
    public let pixels: PagedBytes

    /// `fill` 写满 `width * height * 4` 字节。
    public init(width: Int, height: Int, fill: (UnsafeMutableRawBufferPointer) -> Void) {
        precondition(width > 0 && height > 0)
        self.width = width
        self.height = height
        pixels = PagedBytes(count: width * height * 4, fill: fill)
    }

    public init(width: Int, height: Int, rgba: [UInt8]) {
        precondition(rgba.count >= width * height * 4)
        self.init(width: width, height: height) { target in
            rgba.withUnsafeBytes { target.copyMemory(from: UnsafeRawBufferPointer(rebasing: $0.prefix(target.count))) }
        }
    }

    /// 复制成数组；整张长图很大，只在需要逐字节比较时用。
    public var rgba: [UInt8] { pixels.withUnsafeBytes { Array($0) } }

    public var bytesPerRow: Int { width * 4 }

    func rows(_ range: Range<Int>) -> ScrollingCapturePixelBuffer {
        ScrollingCapturePixelBuffer(width: width, height: range.count) { target in
            pixels.withUnsafeBytes {
                target.copyMemory(from: UnsafeRawBufferPointer(
                    rebasing: $0[(range.lowerBound * bytesPerRow)..<(range.upperBound * bytesPerRow)]
                ))
            }
        }
    }
}

// MARK: - Alignment

public enum ScrollingCaptureAlignment: Equatable, Sendable {
    case identical
    case contained
    case extendDown(novelRows: Int)
    case extendUp(novelRows: Int)
    case unmatched
}

// MARK: - Stitch

public struct ScrollingCaptureStitchResult: Sendable {
    public var image: ScrollingCapturePixelBuffer
    public var truncated: Bool
    public var stripCountUsed: Int

    public init(
        image: ScrollingCapturePixelBuffer,
        truncated: Bool,
        stripCountUsed: Int
    ) {
        self.image = image
        self.truncated = truncated
        self.stripCountUsed = stripCountUsed
    }
}
