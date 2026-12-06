import Foundation

/// Pure portable HDR-to-sRGB perceptual knee tone mapper matching PastePlus Windows (`HdrToneMapper.cs`).
///
/// Pipeline:
/// 1. Sanitize NaN / negative / +Inf inputs and anti-normalize by `sdrHeadroomScale`.
/// 2. Keep the SDR band `[0, knee]` strictly 1:1 linear with zero hue or saturation shift.
/// 3. Apply peak-preserving C1-smooth Reinhard shoulder compression above `knee` toward `1.0`.
/// 4. Encode via exact IEC 61966-2-1 sRGB OETF and quantize to 8-bit sRGB `[0, 255]`.
public enum HdrToneMapper {
    public static let defaultSdrHeadroomScale: Double = 1.0
    public static let defaultKnee: Float = 0.80

    /// Computes inverse SDR headroom scale `1 / max(sdrHeadroomScale, 1.0)`.
    @inline(__always)
    public static func computeInverseSdrScale(sdrHeadroomScale: Double = defaultSdrHeadroomScale) -> Float {
        guard sdrHeadroomScale.isFinite, sdrHeadroomScale > 1.0 else {
            return 1.0
        }
        return Float(1.0 / sdrHeadroomScale)
    }

    /// Exact IEC 61966-2-1 sRGB OETF (`linear [0, 1]` -> `sRGB [0, 1]`).
    @inline(__always)
    public static func linearToSrgb(_ linear: Float) -> Float {
        if linear.isNaN || linear <= 0 { return 0 }
        if linear >= 1 { return 1 }
        return linear <= 0.0031308
            ? linear * 12.92
            : 1.055 * powf(linear, 1.0 / 2.4) - 0.055
    }

    /// Tone-maps a single linear RGB pixel into 8-bit sRGB `(r, g, b)`.
    @inline(__always)
    public static func toneMapPixel(
        r rawR: Float,
        g rawG: Float,
        b rawB: Float,
        sdrHeadroomScale: Double = defaultSdrHeadroomScale,
        knee: Float = defaultKnee
    ) -> (r: UInt8, g: UInt8, b: UInt8) {
        let invSdrScale = computeInverseSdrScale(sdrHeadroomScale: sdrHeadroomScale)
        let clampedKnee = clampKnee(knee)
        return toneMapPixelCore(
            rawR: rawR,
            rawG: rawG,
            rawB: rawB,
            invSdrScale: invSdrScale,
            knee: clampedKnee
        )
    }

    /// Converts a strided RGBA16F (IEEE 754 half-float, 8 bytes/pixel) buffer to RGBA8 (4 bytes/pixel, A = 255).
    public static func convertRGBA16FToRGBA8(
        source: UnsafeRawBufferPointer,
        sourceBytesPerRow: Int,
        destination: UnsafeMutableRawBufferPointer,
        destinationBytesPerRow: Int,
        width: Int,
        height: Int,
        sdrHeadroomScale: Double = defaultSdrHeadroomScale,
        knee: Float = defaultKnee
    ) -> Bool {
        guard width > 0, height > 0 else { return false }
        let minSrcStride = width * 8
        let minDstStride = width * 4
        guard sourceBytesPerRow >= minSrcStride,
              destinationBytesPerRow >= minDstStride,
              let srcBase = source.baseAddress,
              let dstBase = destination.baseAddress else {
            return false
        }
        let requiredSrcBytes = (height - 1) * sourceBytesPerRow + minSrcStride
        let requiredDstBytes = (height - 1) * destinationBytesPerRow + minDstStride
        guard source.count >= requiredSrcBytes, destination.count >= requiredDstBytes else {
            return false
        }

        let invSdrScale = computeInverseSdrScale(sdrHeadroomScale: sdrHeadroomScale)
        let clampedKnee = clampKnee(knee)

        for row in 0..<height {
            let srcRow = srcBase.advanced(by: row * sourceBytesPerRow)
                .assumingMemoryBound(to: UInt16.self)
            let dstRow = dstBase.advanced(by: row * destinationBytesPerRow)
                .assumingMemoryBound(to: UInt8.self)

            var srcIdx = 0
            var dstIdx = 0
            for _ in 0..<width {
                let r = floatFromHalfBits(srcRow[srcIdx])
                let g = floatFromHalfBits(srcRow[srcIdx + 1])
                let b = floatFromHalfBits(srcRow[srcIdx + 2])
                let mapped = toneMapPixelCore(
                    rawR: r,
                    rawG: g,
                    rawB: b,
                    invSdrScale: invSdrScale,
                    knee: clampedKnee
                )
                dstRow[dstIdx] = mapped.r
                dstRow[dstIdx + 1] = mapped.g
                dstRow[dstIdx + 2] = mapped.b
                dstRow[dstIdx + 3] = 255
                srcIdx += 4
                dstIdx += 4
            }
        }
        return true
    }

    /// Converts a tightly packed or strided RGBA32F (4 floats/pixel) buffer to RGBA8 (A = 255).
    public static func convertRGBAFloatToRGBA8(
        source: UnsafeRawBufferPointer,
        sourceBytesPerRow: Int,
        destination: UnsafeMutableRawBufferPointer,
        destinationBytesPerRow: Int,
        width: Int,
        height: Int,
        sdrHeadroomScale: Double = defaultSdrHeadroomScale,
        knee: Float = defaultKnee
    ) -> Bool {
        guard width > 0, height > 0 else { return false }
        let minSrcStride = width * 16
        let minDstStride = width * 4
        guard sourceBytesPerRow >= minSrcStride,
              destinationBytesPerRow >= minDstStride,
              let srcBase = source.baseAddress,
              let dstBase = destination.baseAddress else {
            return false
        }
        let requiredSrcBytes = (height - 1) * sourceBytesPerRow + minSrcStride
        let requiredDstBytes = (height - 1) * destinationBytesPerRow + minDstStride
        guard source.count >= requiredSrcBytes, destination.count >= requiredDstBytes else {
            return false
        }

        let invSdrScale = computeInverseSdrScale(sdrHeadroomScale: sdrHeadroomScale)
        let clampedKnee = clampKnee(knee)

        for row in 0..<height {
            let srcRow = srcBase.advanced(by: row * sourceBytesPerRow)
                .assumingMemoryBound(to: Float.self)
            let dstRow = dstBase.advanced(by: row * destinationBytesPerRow)
                .assumingMemoryBound(to: UInt8.self)

            var srcIdx = 0
            var dstIdx = 0
            for _ in 0..<width {
                let mapped = toneMapPixelCore(
                    rawR: srcRow[srcIdx],
                    rawG: srcRow[srcIdx + 1],
                    rawB: srcRow[srcIdx + 2],
                    invSdrScale: invSdrScale,
                    knee: clampedKnee
                )
                dstRow[dstIdx] = mapped.r
                dstRow[dstIdx + 1] = mapped.g
                dstRow[dstIdx + 2] = mapped.b
                dstRow[dstIdx + 3] = 255
                srcIdx += 4
                dstIdx += 4
            }
        }
        return true
    }

    /// Portable IEEE-754 binary16 (`UInt16`) -> `Float` decoder (works on both arm64 and x86_64).
    @inline(__always)
    public static func floatFromHalfBits(_ bits: UInt16) -> Float {
        let sign = UInt32(bits & 0x8000) << 16
        let exp = UInt32((bits >> 10) & 0x1F)
        let mant = UInt32(bits & 0x03FF)

        let f32Bits: UInt32
        if exp == 0 {
            if mant == 0 {
                f32Bits = sign
            } else {
                // Subnormal binary16 -> normalized float32.
                var m = mant
                var e: UInt32 = 127 - 15 + 1
                while (m & 0x0400) == 0 {
                    m <<= 1
                    e -= 1
                }
                m &= 0x03FF
                f32Bits = sign | (e << 23) | (m << 13)
            }
        } else if exp == 0x1F {
            // Inf or NaN.
            f32Bits = sign | 0x7F80_0000 | (mant << 13)
        } else {
            f32Bits = sign | ((exp + (127 - 15)) << 23) | (mant << 13)
        }
        return Float(bitPattern: f32Bits)
    }

    /// Portable `Float` -> IEEE-754 binary16 (`UInt16`) encoder (useful for tests & buffers).
    @inline(__always)
    public static func halfBitsFromFloat(_ value: Float) -> UInt16 {
        let f32 = value.bitPattern
        let sign = UInt16((f32 >> 16) & 0x8000)
        let exp = Int((f32 >> 23) & 0xFF)
        let mant = f32 & 0x007F_FFFF

        if exp == 0xFF {
            if mant == 0 {
                return sign | 0x7C00
            }
            return sign | 0x7E00 | UInt16(truncatingIfNeeded: mant >> 13)
        }
        let halfExp = exp - 127 + 15
        if halfExp >= 0x1F {
            return sign | 0x7C00
        }
        if halfExp <= 0 {
            if halfExp < -10 {
                return sign
            }
            let shifted = (mant | 0x0080_0000) >> (14 - halfExp)
            return sign | UInt16(shifted)
        }
        return sign | UInt16(halfExp << 10) | UInt16(mant >> 13)
    }

    @inline(__always)
    private static func toneMapPixelCore(
        rawR: Float,
        rawG: Float,
        rawB: Float,
        invSdrScale: Float,
        knee: Float
    ) -> (r: UInt8, g: UInt8, b: UInt8) {
        var r = sanitizeChannel(rawR) * invSdrScale
        var g = sanitizeChannel(rawG) * invSdrScale
        var b = sanitizeChannel(rawB) * invSdrScale

        let peak = max(r, max(g, b))
        if peak > knee {
            let headroom = 1.0 - knee
            let excess = peak - knee
            let compressedPeak = knee + headroom * (excess / (excess + headroom))
            let scale = compressedPeak / peak
            r *= scale
            g *= scale
            b *= scale
        }

        return (quantizeSrgb(r), quantizeSrgb(g), quantizeSrgb(b))
    }

    @inline(__always)
    private static func sanitizeChannel(_ value: Float) -> Float {
        if value.isNaN || value <= 0 { return 0 }
        if value == .infinity { return 65504 }
        return value
    }

    @inline(__always)
    private static func quantizeSrgb(_ linear: Float) -> UInt8 {
        let srgb = linearToSrgb(linear)
        let scaled = Int(srgb * 255.0 + 0.5)
        return UInt8(min(max(scaled, 0), 255))
    }

    private static func clampKnee(_ knee: Float) -> Float {
        guard knee.isFinite else { return defaultKnee }
        return min(max(knee, 0.01), 0.999)
    }
}
