import Accelerate
import CoreGraphics
import CoreVideo
import Darwin
import Foundation
import ImageIO
import IOSurface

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

/// 独立页内存承托的 32-bit BGRA 预乘位图，供记录预览与卡片缩略图复用。
///
/// 绕开 `CGImageSourceCreateThumbnailAtIndex` / `CGContextDrawImage` 经过的
/// CoreGraphics `ripc_AcquireRIPImageData` 全局缓存（`DefaultPurgeableMallocZone`），
/// 最后一个持有者释放时直接 `munmap` 归还物理内存，不在进程堆中常驻。
public final class PagedBitmap: @unchecked Sendable {
    public static let bitmapInfo = CGBitmapInfo(
        rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
    )

    public let bytes: PagedBytes
    public let width: Int
    public let height: Int
    public let bytesPerRow: Int
    public let colorSpaceName: CFString

    public init(bytes: PagedBytes, width: Int, height: Int, bytesPerRow: Int, colorSpaceName: CFString) {
        self.bytes = bytes
        self.width = width
        self.height = height
        self.bytesPerRow = bytesPerRow
        self.colorSpaceName = colorSpaceName
    }

    public var colorSpace: CGColorSpace {
        CGColorSpace(name: colorSpaceName) ?? CGColorSpaceCreateDeviceRGB()
    }

    /// 图片显示出来的尺寸（已按 EXIF 方向对调宽高）。只读文件头，不建立 ImageIO 缓存。
    public static func pixelSize(at path: String) -> (width: Int, height: Int)? {
        guard let source = CGImageSourceCreateWithURL(
            URL(fileURLWithPath: path) as CFURL,
            [kCGImageSourceShouldCache: false] as CFDictionary
        ),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = (properties[kCGImagePropertyPixelWidth] as? NSNumber)?.intValue,
              let height = (properties[kCGImagePropertyPixelHeight] as? NSNumber)?.intValue,
              width > 0, height > 0 else { return nil }
        let orientation = (properties[kCGImagePropertyOrientation] as? NSNumber)?.intValue ?? 1
        return orientation >= 5 ? (height, width) : (width, height)
    }

    /// 按最长边 `maxPixelSize` 解码并应用 EXIF 方向。不会放大原图，也不会污染 CoreGraphics RIP 图像缓存。
    public static func decode(at path: String, maxPixelSize: Int) -> PagedBitmap? {
        autoreleasepool {
            let limit = max(1, maxPixelSize)
            guard let source = CGImageSourceCreateWithURL(
                URL(fileURLWithPath: path) as CFURL,
                [kCGImageSourceShouldCache: false] as CFDictionary
            ) else { return nil }
            let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]
            let rawWidth = (properties?[kCGImagePropertyPixelWidth] as? NSNumber)?.intValue ?? 0
            let rawHeight = (properties?[kCGImagePropertyPixelHeight] as? NSNumber)?.intValue ?? 0
            let orientation = (properties?[kCGImagePropertyOrientation] as? NSNumber)?.intValue ?? 1

            var options: [CFString: Any] = [
                kCGImageSourceShouldCache: false,
                kCGImageSourceShouldCacheImmediately: false
            ]
            // 仅在仍能保留足够像素供高质量 Lanczos 缩小时开启硬件/DCT 降采样（JPEG/HEIC 生效，PNG 自动忽略）。
            let rawLongEdge = max(rawWidth, rawHeight)
            if rawLongEdge > 0 {
                if rawLongEdge / 8 >= limit {
                    options[kCGImageSourceSubsampleFactor] = 8
                } else if rawLongEdge / 4 >= limit {
                    options[kCGImageSourceSubsampleFactor] = 4
                } else if rawLongEdge / 2 >= limit {
                    options[kCGImageSourceSubsampleFactor] = 2
                }
            }

            guard let cgImage = CGImageSourceCreateImageAtIndex(source, 0, options as CFDictionary) else {
                return nil
            }
            guard let decoded = from(cgImage: cgImage) else { return nil }
            let scaled = decoded.scaledIfLarger(maxPixelSize: limit)
            return scaled.applyingEXIFOrientation(orientation)
        }
    }

    /// 将已有 `CGImage` 转为 32-bit BGRA 预乘 `PagedBitmap`。优先走 `vImage` 避免进入 `ripc` 缓存。
    public static func from(cgImage: CGImage) -> PagedBitmap? {
        let width = cgImage.width
        let height = cgImage.height
        guard width > 0, height > 0 else { return nil }

        let targetColorSpaceName = (cgImage.colorSpace?.isWideGamutRGB == true)
            ? CGColorSpace.displayP3
            : CGColorSpace.sRGB
        let targetColorSpace = CGColorSpace(name: targetColorSpaceName) ?? CGColorSpaceCreateDeviceRGB()
        let rowBytes = Self.alignedRowBytes(width: width)
        let bytes = PagedBytes(zeroedCount: rowBytes * height)

        var format = vImage_CGImageFormat(
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            colorSpace: Unmanaged.passUnretained(targetColorSpace),
            bitmapInfo: Self.bitmapInfo,
            version: 0,
            decode: nil,
            renderingIntent: .defaultIntent
        )
        let vImageError = bytes.withUnsafeMutableBytes { raw -> vImage_Error in
            guard let base = raw.baseAddress else { return kvImageNullPointerArgument }
            var buffer = vImage_Buffer(
                data: base,
                height: vImagePixelCount(height),
                width: vImagePixelCount(width),
                rowBytes: rowBytes
            )
            return vImageBuffer_InitWithCGImage(
                &buffer,
                &format,
                nil,
                cgImage,
                vImage_Flags(kvImageNoAllocate)
            )
        }
        if vImageError == kvImageNoError {
            return PagedBitmap(
                bytes: bytes,
                width: width,
                height: height,
                bytesPerRow: rowBytes,
                colorSpaceName: targetColorSpaceName
            )
        }

        // 兜底：极少数特殊色彩模型/像素格式若 vImage 无法直转，退回独立页内存 CGContext 绘制。
        let drew = bytes.withUnsafeMutableBytes { raw -> Bool in
            guard let base = raw.baseAddress,
                  let context = CGContext(
                      data: base,
                      width: width,
                      height: height,
                      bitsPerComponent: 8,
                      bytesPerRow: rowBytes,
                      space: targetColorSpace,
                      bitmapInfo: Self.bitmapInfo.rawValue
                  ) else { return false }
            context.setBlendMode(.copy)
            context.draw(cgImage, in: CGRect(x: 0, y: 0, width: width, height: height))
            return true
        }
        guard drew else { return nil }
        return PagedBitmap(
            bytes: bytes,
            width: width,
            height: height,
            bytesPerRow: rowBytes,
            colorSpaceName: targetColorSpaceName
        )
    }

    /// 将当前位图（或指定裁剪区域）复制到独立 GPU 零拷贝 `IOSurface`，可直接赋给 `CALayer.contents`。
    /// 避免 CoreAnimation 退化到 `CA::Render::create_image_by_rendering` 触发 `ripc` 缓存与堆碎片。
    public func makeIOSurface(crop: CGRect? = nil) -> IOSurfaceRef? {
        let rect = crop ?? CGRect(x: 0, y: 0, width: width, height: height)
        let x = max(0, min(width, Int(rect.minX.rounded(.down))))
        let y = max(0, min(height, Int(rect.minY.rounded(.down))))
        let cropWidth = max(0, min(width - x, Int(rect.width.rounded(.up))))
        let cropHeight = max(0, min(height - y, Int(rect.height.rounded(.up))))
        guard cropWidth > 0, cropHeight > 0 else { return nil }

        let dstRowBytes = Self.alignedRowBytes(width: cropWidth)
        let allocSize = dstRowBytes * cropHeight
        let properties: [CFString: Any] = [
            kIOSurfaceWidth: cropWidth,
            kIOSurfaceHeight: cropHeight,
            kIOSurfaceBytesPerElement: 4,
            kIOSurfaceBytesPerRow: dstRowBytes,
            kIOSurfaceAllocSize: allocSize,
            kIOSurfacePixelFormat: Int(kCVPixelFormatType_32BGRA)
        ]
        guard let surface = IOSurfaceCreate(properties as CFDictionary) else { return nil }
        IOSurfaceSetValue(surface, kIOSurfaceColorSpace, colorSpaceName)
        IOSurfaceLock(surface, [], nil)
        defer { IOSurfaceUnlock(surface, [], nil) }

        let dstBase = IOSurfaceGetBaseAddress(surface)
        let copyBytes = cropWidth * 4
        bytes.withUnsafeBytes { raw in
            guard let srcBase = raw.baseAddress else { return }
            for row in 0..<cropHeight {
                memcpy(
                    dstBase.advanced(by: row * dstRowBytes),
                    srcBase.advanced(by: (y + row) * bytesPerRow + x * 4),
                    copyBytes
                )
            }
        }
        return surface
    }

    /// 零拷贝包装成 `CGImage`，底层像素仍由 `PagedBytes` 承托。
    public func makeCGImage() -> CGImage? {
        guard let provider = bytes.makeDataProvider() else { return nil }
        return CGImage(
            width: width,
            height: height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: bytesPerRow,
            space: colorSpace,
            bitmapInfo: Self.bitmapInfo,
            provider: provider,
            decode: nil,
            shouldInterpolate: true,
            intent: .defaultIntent
        )
    }

    private static func alignedRowBytes(width: Int) -> Int {
        ((width * 4 + 63) / 64) * 64
    }

    private func scaledIfLarger(maxPixelSize: Int) -> PagedBitmap {
        let longest = max(width, height)
        guard longest > maxPixelSize else { return self }
        let ratio = Double(maxPixelSize) / Double(longest)
        let targetWidth = max(1, Int((Double(width) * ratio).rounded()))
        let targetHeight = max(1, Int((Double(height) * ratio).rounded()))
        guard targetWidth < width || targetHeight < height else { return self }

        let outRowBytes = Self.alignedRowBytes(width: targetWidth)
        let outBytes = PagedBytes(zeroedCount: outRowBytes * targetHeight)
        let scaled = bytes.withUnsafeMutableBytes { srcRaw -> Bool in
            outBytes.withUnsafeMutableBytes { dstRaw -> Bool in
                guard let srcBase = srcRaw.baseAddress, let dstBase = dstRaw.baseAddress else { return false }
                var srcBuf = vImage_Buffer(
                    data: srcBase,
                    height: vImagePixelCount(height),
                    width: vImagePixelCount(width),
                    rowBytes: bytesPerRow
                )
                var dstBuf = vImage_Buffer(
                    data: dstBase,
                    height: vImagePixelCount(targetHeight),
                    width: vImagePixelCount(targetWidth),
                    rowBytes: outRowBytes
                )
                let flags = vImage_Flags(kvImageHighQualityResampling)
                let tempSize = vImageScale_ARGB8888(&srcBuf, &dstBuf, nil, flags | vImage_Flags(kvImageGetTempBufferSize))
                if tempSize > 0 {
                    let tempBytes = PagedBytes(zeroedCount: tempSize)
                    return tempBytes.withUnsafeMutableBytes { tempRaw in
                        vImageScale_ARGB8888(&srcBuf, &dstBuf, tempRaw.baseAddress, flags) == kvImageNoError
                    }
                }
                return vImageScale_ARGB8888(&srcBuf, &dstBuf, nil, flags) == kvImageNoError
            }
        }
        guard scaled else { return self }
        return PagedBitmap(
            bytes: outBytes,
            width: targetWidth,
            height: targetHeight,
            bytesPerRow: outRowBytes,
            colorSpaceName: colorSpaceName
        )
    }

    /// EXIF 1..8 方向变换，全部在 `PagedBytes` 中通过 `vImage` 完成。
    private func applyingEXIFOrientation(_ orientation: Int) -> PagedBitmap {
        switch orientation {
        case 2:
            return reflectedHorizontally() ?? self
        case 3:
            return rotated(UInt8(kRotate180DegreesClockwise)) ?? self
        case 4:
            return reflectedVertically() ?? self
        case 5:
            return (rotated(UInt8(kRotate90DegreesClockwise)) ?? self).reflectedHorizontally() ?? self
        case 6:
            return rotated(UInt8(kRotate90DegreesClockwise)) ?? self
        case 7:
            return (rotated(UInt8(kRotate270DegreesClockwise)) ?? self).reflectedHorizontally() ?? self
        case 8:
            return rotated(UInt8(kRotate270DegreesClockwise)) ?? self
        default:
            return self
        }
    }

    private func rotated(_ rotation: UInt8) -> PagedBitmap? {
        let swaps = rotation == UInt8(kRotate90DegreesClockwise) || rotation == UInt8(kRotate270DegreesClockwise)
        let outWidth = swaps ? height : width
        let outHeight = swaps ? width : height
        let outRowBytes = Self.alignedRowBytes(width: outWidth)
        let outBytes = PagedBytes(zeroedCount: outRowBytes * outHeight)
        let ok = bytes.withUnsafeMutableBytes { srcRaw -> Bool in
            outBytes.withUnsafeMutableBytes { dstRaw -> Bool in
                guard let srcBase = srcRaw.baseAddress, let dstBase = dstRaw.baseAddress else { return false }
                var srcBuf = vImage_Buffer(
                    data: srcBase,
                    height: vImagePixelCount(height),
                    width: vImagePixelCount(width),
                    rowBytes: bytesPerRow
                )
                var dstBuf = vImage_Buffer(
                    data: dstBase,
                    height: vImagePixelCount(outHeight),
                    width: vImagePixelCount(outWidth),
                    rowBytes: outRowBytes
                )
                var background: [UInt8] = [0, 0, 0, 0]
                return vImageRotate90_ARGB8888(&srcBuf, &dstBuf, rotation, &background, vImage_Flags(kvImageNoFlags)) == kvImageNoError
            }
        }
        guard ok else { return nil }
        return PagedBitmap(
            bytes: outBytes,
            width: outWidth,
            height: outHeight,
            bytesPerRow: outRowBytes,
            colorSpaceName: colorSpaceName
        )
    }

    private func reflectedHorizontally() -> PagedBitmap? {
        let outRowBytes = Self.alignedRowBytes(width: width)
        let outBytes = PagedBytes(zeroedCount: outRowBytes * height)
        let ok = bytes.withUnsafeMutableBytes { srcRaw -> Bool in
            outBytes.withUnsafeMutableBytes { dstRaw -> Bool in
                guard let srcBase = srcRaw.baseAddress, let dstBase = dstRaw.baseAddress else { return false }
                var srcBuf = vImage_Buffer(
                    data: srcBase,
                    height: vImagePixelCount(height),
                    width: vImagePixelCount(width),
                    rowBytes: bytesPerRow
                )
                var dstBuf = vImage_Buffer(
                    data: dstBase,
                    height: vImagePixelCount(height),
                    width: vImagePixelCount(width),
                    rowBytes: outRowBytes
                )
                return vImageHorizontalReflect_ARGB8888(&srcBuf, &dstBuf, vImage_Flags(kvImageNoFlags)) == kvImageNoError
            }
        }
        guard ok else { return nil }
        return PagedBitmap(
            bytes: outBytes,
            width: width,
            height: height,
            bytesPerRow: outRowBytes,
            colorSpaceName: colorSpaceName
        )
    }

    private func reflectedVertically() -> PagedBitmap? {
        let outRowBytes = Self.alignedRowBytes(width: width)
        let outBytes = PagedBytes(zeroedCount: outRowBytes * height)
        let ok = bytes.withUnsafeMutableBytes { srcRaw -> Bool in
            outBytes.withUnsafeMutableBytes { dstRaw -> Bool in
                guard let srcBase = srcRaw.baseAddress, let dstBase = dstRaw.baseAddress else { return false }
                var srcBuf = vImage_Buffer(
                    data: srcBase,
                    height: vImagePixelCount(height),
                    width: vImagePixelCount(width),
                    rowBytes: bytesPerRow
                )
                var dstBuf = vImage_Buffer(
                    data: dstBase,
                    height: vImagePixelCount(height),
                    width: vImagePixelCount(width),
                    rowBytes: outRowBytes
                )
                return vImageVerticalReflect_ARGB8888(&srcBuf, &dstBuf, vImage_Flags(kvImageNoFlags)) == kvImageNoError
            }
        }
        guard ok else { return nil }
        return PagedBitmap(
            bytes: outBytes,
            width: width,
            height: height,
            bytesPerRow: outRowBytes,
            colorSpaceName: colorSpaceName
        )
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
