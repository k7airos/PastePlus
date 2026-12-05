import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

extension ImageExportFormat {
    public var contentType: UTType {
        switch self {
        case .png: return .png
        case .jpeg: return .jpeg
        case .heic: return .heic
        }
    }

    public var utTypeIdentifier: CFString {
        contentType.identifier as CFString
    }
}

/// 原生图片导出编码器（基于 ImageIO / CoreGraphics，无第三方依赖）。
public enum ImageExportEncoder {
    /// JPEG / HEIC 固定导出质量。
    public static let lossyCompressionQuality: Double = 0.9

    /// 将 CGImage 编码为目标格式字节；JPEG 导出前若含透明通道，先合成到纯白底色避免黑底。
    public static func encode(_ image: CGImage, format: ImageExportFormat) -> Data? {
        let preparedImage: CGImage
        if format == .jpeg, hasAlpha(image) {
            guard let flattened = compositeOnOpaqueWhite(image) else {
                return nil
            }
            preparedImage = flattened
        } else {
            preparedImage = image
        }

        let output = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(
            output as CFMutableData,
            format.utTypeIdentifier,
            1,
            nil
        ) else {
            return nil
        }

        let properties: CFDictionary?
        switch format {
        case .png:
            properties = nil
        case .jpeg, .heic:
            properties = [
                kCGImageDestinationLossyCompressionQuality: lossyCompressionQuality
            ] as CFDictionary
        }

        CGImageDestinationAddImage(destination, preparedImage, properties)
        guard CGImageDestinationFinalize(destination) else {
            return nil
        }
        return output as Data
    }

    /// 从图片字节解码并按目标格式重新编码（保留 EXIF 朝向）。
    public static func encode(imageData: Data, format: ImageExportFormat) -> Data? {
        guard !imageData.isEmpty,
              let source = CGImageSourceCreateWithData(imageData as CFData, nil),
              let cgImage = orientedCGImage(from: source) else {
            return nil
        }
        return encode(cgImage, format: format)
    }

    /// 读取源图片文件并转码为目标格式；文件不存在或不可读时保留原始 FileManager / Data 错误。
    public static func transcode(from fileURL: URL, format: ImageExportFormat) throws -> Data {
        let sourceData = try Data(contentsOf: fileURL)
        guard let encoded = encode(imageData: sourceData, format: format) else {
            throw CocoaError(.fileReadCorruptFile)
        }
        return encoded
    }

    public static func hasAlpha(_ image: CGImage) -> Bool {
        switch image.alphaInfo {
        case .none, .noneSkipFirst, .noneSkipLast:
            return false
        case .premultipliedFirst, .premultipliedLast, .first, .last, .alphaOnly:
            return true
        @unknown default:
            return true
        }
    }

    /// 将含透明通道的图片合成到不透明纯白画布，保证 JPEG 无黑边/黑底。
    public static func compositeOnOpaqueWhite(_ image: CGImage) -> CGImage? {
        let width = image.width
        let height = image.height
        guard width > 0, height > 0 else { return nil }

        let targetColorSpace: CGColorSpace
        if let sourceSpace = image.colorSpace, sourceSpace.model == .rgb {
            targetColorSpace = sourceSpace
        } else {
            targetColorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        }

        let bitmapInfo = CGBitmapInfo.byteOrder32Big.rawValue | CGImageAlphaInfo.noneSkipLast.rawValue
        let context: CGContext
        if let preferred = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: 0,
            space: targetColorSpace,
            bitmapInfo: bitmapInfo
        ) {
            context = preferred
        } else if let fallbackSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? Optional(CGColorSpaceCreateDeviceRGB()),
                  let fallback = CGContext(
                    data: nil,
                    width: width,
                    height: height,
                    bitsPerComponent: 8,
                    bytesPerRow: 0,
                    space: fallbackSpace,
                    bitmapInfo: bitmapInfo
                  ) {
            context = fallback
        } else {
            return nil
        }

        let bounds = CGRect(x: 0, y: 0, width: width, height: height)
        if let white = CGColor(colorSpace: context.colorSpace ?? targetColorSpace, components: [1, 1, 1, 1]) {
            context.setFillColor(white)
        } else {
            context.setFillColor(red: 1, green: 1, blue: 1, alpha: 1)
        }
        context.fill(bounds)
        context.interpolationQuality = .high
        context.draw(image, in: bounds)
        return context.makeImage()
    }

    private static func orientedCGImage(from source: CGImageSource) -> CGImage? {
        let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]
        let orientation = (properties?[kCGImagePropertyOrientation] as? NSNumber)?.intValue ?? 1
        if orientation != 1,
           let width = (properties?[kCGImagePropertyPixelWidth] as? NSNumber)?.intValue,
           let height = (properties?[kCGImagePropertyPixelHeight] as? NSNumber)?.intValue,
           max(width, height) > 0 {
            let options: CFDictionary = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceShouldCacheImmediately: true,
                kCGImageSourceThumbnailMaxPixelSize: max(width, height)
            ] as CFDictionary
            if let oriented = CGImageSourceCreateThumbnailAtIndex(source, 0, options) {
                return oriented
            }
        }
        return CGImageSourceCreateImageAtIndex(source, 0, nil)
    }
}
