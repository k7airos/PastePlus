import AppKit
import CoreImage
import CoreVideo
import PastePlusCore
import ScreenCaptureKit

/// Off-MainActor HDR/EDR display capture and perceptual sRGB tone mapping.
enum ScreenshotHDRCapture {
    private static let extendedLinearSRGB: CGColorSpace? = CGColorSpace(name: CGColorSpace.extendedLinearSRGB)
    private static let standardSRGB: CGColorSpace = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
    private static let sharedCIContext: CIContext = {
        if let working = extendedLinearSRGB {
            return CIContext(options: [
                .workingColorSpace: working,
                .cacheIntermediates: false
            ])
        }
        return CIContext(options: [.cacheIntermediates: false])
    }()

    struct ScreenCaptureInput: Sendable {
        let displayID: CGDirectDisplayID
        let pointWidth: Double
        let pointHeight: Double
        let backingScaleFactor: Double
        let isHDREnabled: Bool
        let maximumEDR: Double
        let referenceEDR: Double

        @MainActor
        init?(screen: NSScreen, hdrToneMappingEnabled: Bool) {
            let key = NSDeviceDescriptionKey("NSScreenNumber")
            guard let displayID = screen.deviceDescription[key] as? CGDirectDisplayID else {
                return nil
            }
            let maxEDR = Double(screen.maximumExtendedDynamicRangeColorComponentValue)
            let refEDR = Double(screen.maximumReferenceExtendedDynamicRangeColorComponentValue)
            self.displayID = displayID
            self.pointWidth = Double(screen.frame.width)
            self.pointHeight = Double(screen.frame.height)
            self.backingScaleFactor = max(1, Double(screen.backingScaleFactor))
            self.isHDREnabled = hdrToneMappingEnabled && maxEDR > 1.0
            self.maximumEDR = maxEDR
            self.referenceEDR = refEDR
        }
    }

    /// Captures an active EDR/HDR display using floating-point ScreenCaptureKit and tone-maps to 8-bit sRGB off MainActor.
    /// Returns `nil` if the display is SDR, HDR tone mapping is disabled, or floating-point capture is unavailable.
    static func captureAndToneMapHDR(
        input: ScreenCaptureInput,
        display: SCDisplay? = nil
    ) async -> CGImage? {
        guard input.isHDREnabled else { return nil }
        do {
            let resolvedDisplay: SCDisplay
            if let display, display.displayID == input.displayID {
                resolvedDisplay = display
            } else {
                let content = try await SCShareableContent.excludingDesktopWindows(
                    false,
                    onScreenWindowsOnly: true
                )
                guard let found = content.displays.first(where: { $0.displayID == input.displayID }) else {
                    return nil
                }
                resolvedDisplay = found
            }

            let filter = SCContentFilter(display: resolvedDisplay, excludingWindows: [])
            let pixels = ScreenCaptureGeometry.nativePixelSize(
                pointWidth: input.pointWidth,
                pointHeight: input.pointHeight,
                backingScale: input.backingScaleFactor
            )
            let config = SCStreamConfiguration()
            config.width = pixels.width
            config.height = pixels.height
            config.showsCursor = false
            config.pixelFormat = kCVPixelFormatType_64RGBAHalf
            if let extendedLinear = extendedLinearSRGB, let name = extendedLinear.name {
                config.colorSpaceName = name
            }
            if #available(macOS 14.0, *) {
                config.captureResolution = .best
            }
            if #available(macOS 15.0, *) {
                config.captureDynamicRange = .hdrCanonicalDisplay
            }

            let rawHDRImage = try await SCScreenshotManager.captureImage(
                contentFilter: filter,
                configuration: config
            )

            return await Task.detached(priority: .userInitiated) {
                autoreleasepool {
                    toneMapToSRGB(rawHDRImage)
                }
            }.value
        } catch {
            DiagnosticLogger.warn(.screenshot, "hdr sck capture failed=\(error.localizedDescription)")
            return nil
        }
    }

    /// Tone-maps a high-bit-depth or extended-range `CGImage` into an 8-bit sRGB `CGImage` with sRGB ICC profile.
    static func toneMapToSRGB(
        _ image: CGImage,
        sdrHeadroomScale: Double = HdrToneMapper.defaultSdrHeadroomScale
    ) -> CGImage? {
        let width = image.width
        let height = image.height
        guard width > 0, height > 0 else { return nil }

        // Fast direct path: already 16-bit float RGBA in linear extended sRGB.
        let isFloat16 = image.bitsPerComponent == 16
            && image.bitsPerPixel == 64
            && image.bitmapInfo.contains(.floatComponents)
        if isFloat16,
           let space = image.colorSpace,
           space.name == CGColorSpace.extendedLinearSRGB,
           let cfData = image.dataProvider?.data,
           let srcPtr = CFDataGetBytePtr(cfData) {
            let srcLength = CFDataGetLength(cfData)
            let srcBuffer = UnsafeRawBufferPointer(start: srcPtr, count: srcLength)
            if let mapped = makeSRGBImageFromRGBA16F(
                source: srcBuffer,
                sourceBytesPerRow: image.bytesPerRow,
                width: width,
                height: height,
                sdrHeadroomScale: sdrHeadroomScale
            ) {
                return mapped
            }
        }

        // General path for >8-bit or extended/PQ/HLG/DisplayP3 HDR CGImages:
        // convert via CoreImage into linear extended sRGB RGBA16F, then run HdrToneMapper.
        guard let extendedLinear = extendedLinearSRGB else {
            return nil
        }
        let ciImage = CIImage(cgImage: image)
        let bytesPerRow = width * 8
        let byteCount = bytesPerRow * height
        var halfData = Data(count: byteCount)
        return halfData.withUnsafeMutableBytes { rawBuf in
            guard let base = rawBuf.baseAddress else { return nil }
            sharedCIContext.render(
                ciImage,
                toBitmap: base,
                rowBytes: bytesPerRow,
                bounds: CGRect(x: 0, y: 0, width: width, height: height),
                format: .RGBAh,
                colorSpace: extendedLinear
            )
            let srcBuffer = UnsafeRawBufferPointer(start: base, count: byteCount)
            return makeSRGBImageFromRGBA16F(
                source: srcBuffer,
                sourceBytesPerRow: bytesPerRow,
                width: width,
                height: height,
                sdrHeadroomScale: sdrHeadroomScale
            )
        }
    }

    private static func makeSRGBImageFromRGBA16F(
        source: UnsafeRawBufferPointer,
        sourceBytesPerRow: Int,
        width: Int,
        height: Int,
        sdrHeadroomScale: Double
    ) -> CGImage? {
        let dstBytesPerRow = width * 4
        var rgba8 = Data(count: dstBytesPerRow * height)
        let ok = rgba8.withUnsafeMutableBytes { dstRaw in
            HdrToneMapper.convertRGBA16FToRGBA8(
                source: source,
                sourceBytesPerRow: sourceBytesPerRow,
                destination: dstRaw,
                destinationBytesPerRow: dstBytesPerRow,
                width: width,
                height: height,
                sdrHeadroomScale: sdrHeadroomScale
            )
        }
        guard ok, let provider = CGDataProvider(data: rgba8 as CFData) else {
            return nil
        }
        let bitmapInfo = CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipLast.rawValue)
        return CGImage(
            width: width,
            height: height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: dstBytesPerRow,
            space: standardSRGB,
            bitmapInfo: bitmapInfo,
            provider: provider,
            decode: nil,
            shouldInterpolate: false,
            intent: .defaultIntent
        )
    }
}
