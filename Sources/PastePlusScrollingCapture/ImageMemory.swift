import CoreGraphics
import Darwin
import Foundation

/// 一整块直接向系统要的内存，最后一个持有者放手时整块还回去。
///
/// 大数组释放后，系统分配器会把它们留着备用，几百 MB 的长截图拼完了占用也不降。
/// 只给大块像素用；内容写好以后不再改，可以跨线程读。
public final class PagedBytes: @unchecked Sendable {
    public let count: Int
    private let address: UnsafeMutableRawPointer

    /// `fill` 必须写满整块；没写到的地方是 0。
    public init(count: Int, fill: (UnsafeMutableRawBufferPointer) -> Void) {
        precondition(count > 0)
        guard let address = mmap(nil, count, PROT_READ | PROT_WRITE, MAP_ANON | MAP_PRIVATE, -1, 0),
              address != MAP_FAILED else {
            fatalError("Out of memory allocating \(count) bytes")
        }
        self.count = count
        self.address = address
        fill(UnsafeMutableRawBufferPointer(start: address, count: count))
    }

    /// 分配一整块零初始化页内存，供底层像素解码直接写入。
    public init(zeroedCount count: Int) {
        precondition(count > 0)
        guard let address = mmap(nil, count, PROT_READ | PROT_WRITE, MAP_ANON | MAP_PRIVATE, -1, 0),
              address != MAP_FAILED else {
            fatalError("Out of memory allocating \(count) bytes")
        }
        self.count = count
        self.address = address
    }

    deinit { munmap(address, count) }

    public func withUnsafeBytes<Result>(_ body: (UnsafeRawBufferPointer) throws -> Result) rethrows -> Result {
        try withExtendedLifetime(self) {
            try body(UnsafeRawBufferPointer(start: address, count: count))
        }
    }

    public func withUnsafeMutableBytes<Result>(_ body: (UnsafeMutableRawBufferPointer) throws -> Result) rethrows -> Result {
        try withExtendedLifetime(self) {
            try body(UnsafeMutableRawBufferPointer(start: address, count: count))
        }
    }

    /// 图片直接读这块内存，不再复制一份；图片释放时才归还。
    /// 读 `dataProvider.data` 同样不复制；别再转成 `Data`，那一步会复制整块。
    public func makeDataProvider() -> CGDataProvider? {
        CGDataProvider(data: NSData(bytesNoCopy: address, length: count) { _, _ in withExtendedLifetime(self) {} })
    }
}

extension CGImage {
    /// `cropping(to:)` 得到的图仍引用整张原图：留着一小块，整屏画面就一直占着内存。
    /// 要长期保留的裁剪图用这个单独拷一份，像素格式和色彩空间不变；拷不了时返回原图。
    public func detachedCopy() -> CGImage {
        guard let colorSpace,
              let context = CGContext(
                  data: nil,
                  width: width,
                  height: height,
                  bitsPerComponent: bitsPerComponent,
                  bytesPerRow: 0,
                  space: colorSpace,
                  bitmapInfo: bitmapInfo.rawValue
              ) else { return self }
        context.setBlendMode(.copy)
        context.interpolationQuality = .none
        context.draw(self, in: CGRect(x: 0, y: 0, width: width, height: height))
        return context.makeImage() ?? self
    }
}
