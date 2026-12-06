using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PastePlus.Core.Presentation;

/// <summary>
/// 将 Windows scRGB（RGBA16F，线性 1.0 = 80 nits）HDR 帧色调映射并编码为标准 sRGB BGRA8。
/// 全程纯托管 Span 计算、零逐像素堆分配，可在 macOS / Linux 单元测试直接运行。
/// </summary>
public static class HdrToneMapper
{
    public const double DefaultSdrWhiteLevelNits = 80.0;
    public const float DefaultKnee = 0.80f;

    /// <summary>
    /// 将单像素线性 scRGB 颜色经 SDR 白电平反归一化、亮度/色相保持软拐点压缩和精确 sRGB OETF 转为 8-bit sRGB。
    /// </summary>
    public static (byte R, byte G, byte B) ToneMapPixel(
        float r,
        float g,
        float b,
        double sdrWhiteLevelNits = DefaultSdrWhiteLevelNits,
        float knee = DefaultKnee)
    {
        var invSdrScale = ComputeInverseSdrScale(sdrWhiteLevelNits);
        var clampedKnee = ClampKnee(knee);
        return ToneMapPixelCore(r, g, b, invSdrScale, clampedKnee);
    }

    /// <summary>将紧密排列的 RGBA16F（每像素 4 个 <see cref="Half"/>）缓冲区转换为紧密排列的 BGRA8。</summary>
    public static void ConvertRgba16FToBgra8(
        ReadOnlySpan<Half> rgba16f,
        Span<byte> bgra8,
        int width,
        int height,
        double sdrWhiteLevelNits = DefaultSdrWhiteLevelNits,
        float knee = DefaultKnee)
    {
        ValidateDimensions(width, height);
        var bytes = MemoryMarshal.AsBytes(rgba16f);
        ConvertRgba16FToBgra8(
            bytes,
            checked(width * 8),
            bgra8,
            checked(width * 4),
            width,
            height,
            sdrWhiteLevelNits,
            knee);
    }

    /// <summary>
    /// 将带行步长的 RGBA16F 源缓冲区（如 DXGI 映射纹理）转换为 BGRA8 缓冲区（A 通道固定 255）。
    /// </summary>
    public static void ConvertRgba16FToBgra8(
        ReadOnlySpan<byte> rgba16fSource,
        int sourceStrideBytes,
        Span<byte> bgra8Destination,
        int destinationStrideBytes,
        int width,
        int height,
        double sdrWhiteLevelNits = DefaultSdrWhiteLevelNits,
        float knee = DefaultKnee)
    {
        ValidateDimensions(width, height);
        var minSourceStride = checked(width * 8);
        var minDestinationStride = checked(width * 4);
        if (sourceStrideBytes < minSourceStride)
            throw new ArgumentOutOfRangeException(nameof(sourceStrideBytes));
        if (destinationStrideBytes < minDestinationStride)
            throw new ArgumentOutOfRangeException(nameof(destinationStrideBytes));

        var requiredSourceBytes = checked((long)(height - 1) * sourceStrideBytes + minSourceStride);
        if (rgba16fSource.Length < requiredSourceBytes)
            throw new ArgumentException("Source buffer is smaller than required dimensions and stride.", nameof(rgba16fSource));

        var requiredDestinationBytes = checked((long)(height - 1) * destinationStrideBytes + minDestinationStride);
        if (bgra8Destination.Length < requiredDestinationBytes)
            throw new ArgumentException("Destination buffer is smaller than required dimensions and stride.", nameof(bgra8Destination));

        var invSdrScale = ComputeInverseSdrScale(sdrWhiteLevelNits);
        var clampedKnee = ClampKnee(knee);

        for (var row = 0; row < height; row++)
        {
            var srcRow = MemoryMarshal.Cast<byte, Half>(
                rgba16fSource.Slice(row * sourceStrideBytes, minSourceStride));
            var dstRow = bgra8Destination.Slice(row * destinationStrideBytes, minDestinationStride);

            var srcIndex = 0;
            var dstIndex = 0;
            for (var col = 0; col < width; col++)
            {
                var (r, g, b) = ToneMapPixelCore(
                    (float)srcRow[srcIndex],
                    (float)srcRow[srcIndex + 1],
                    (float)srcRow[srcIndex + 2],
                    invSdrScale,
                    clampedKnee);

                dstRow[dstIndex] = b;
                dstRow[dstIndex + 1] = g;
                dstRow[dstIndex + 2] = r;
                dstRow[dstIndex + 3] = 255;

                srcIndex += 4;
                dstIndex += 4;
            }
        }
    }

    /// <summary>将紧密排列的 RGBA32F（每像素 4 个 <see cref="float"/>）缓冲区转换为紧密排列的 BGRA8。</summary>
    public static void ConvertRgbaFloatToBgra8(
        ReadOnlySpan<float> rgbaFloat,
        Span<byte> bgra8,
        int width,
        int height,
        double sdrWhiteLevelNits = DefaultSdrWhiteLevelNits,
        float knee = DefaultKnee)
    {
        ValidateDimensions(width, height);
        var requiredFloats = checked((long)width * height * 4);
        if (rgbaFloat.Length < requiredFloats)
            throw new ArgumentException("Source float buffer is smaller than required dimensions.", nameof(rgbaFloat));
        var requiredBytes = checked((long)width * height * 4);
        if (bgra8.Length < requiredBytes)
            throw new ArgumentException("Destination buffer is smaller than required dimensions.", nameof(bgra8));

        var invSdrScale = ComputeInverseSdrScale(sdrWhiteLevelNits);
        var clampedKnee = ClampKnee(knee);

        var pixelCount = width * height;
        for (var i = 0; i < pixelCount; i++)
        {
            var offset = i * 4;
            var (r, g, b) = ToneMapPixelCore(
                rgbaFloat[offset],
                rgbaFloat[offset + 1],
                rgbaFloat[offset + 2],
                invSdrScale,
                clampedKnee);

            bgra8[offset] = b;
            bgra8[offset + 1] = g;
            bgra8[offset + 2] = r;
            bgra8[offset + 3] = 255;
        }
    }

    /// <summary>根据显示器 SDR 白电平（nits）计算 scRGB 反归一化系数：1 / max(nits / 80, 1)。</summary>
    public static float ComputeInverseSdrScale(double sdrWhiteLevelNits)
    {
        if (!double.IsFinite(sdrWhiteLevelNits) || sdrWhiteLevelNits <= DefaultSdrWhiteLevelNits)
            return 1f;
        var scale = Math.Max(sdrWhiteLevelNits / DefaultSdrWhiteLevelNits, 1.0);
        return (float)(1.0 / scale);
    }

    /// <summary>精确 IEC 61966-2-1 sRGB OETF 转换（线性 [0, 1] → sRGB [0, 1]）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LinearToSrgb(float linear)
    {
        if (float.IsNaN(linear) || linear <= 0f) return 0f;
        if (linear >= 1f) return 1f;
        return linear <= 0.0031308f
            ? linear * 12.92f
            : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (byte R, byte G, byte B) ToneMapPixelCore(
        float rawR,
        float rawG,
        float rawB,
        float invSdrScale,
        float knee)
    {
        // Step 1: 清洗 NaN / 负值并按 SDR 白电平反归一化，使 SDR 桌面内容落回 [0, 1]。
        var r = SanitizeChannel(rawR) * invSdrScale;
        var g = SanitizeChannel(rawG) * invSdrScale;
        var b = SanitizeChannel(rawB) * invSdrScale;

        // Step 2: [0, knee] 保持 1:1 线性零偏移；> knee 按最大分量等比做 C1 平滑 Reinhard 压缩，
        // 保证三通道比例（色相/饱和度）完全一致且不超出 1.0 发生硬裁切或泛白。
        var peak = MathF.Max(r, MathF.Max(g, b));
        if (peak > knee)
        {
            var headroom = 1f - knee;
            var excess = peak - knee;
            var compressedPeak = knee + headroom * (excess / (excess + headroom));
            var scale = compressedPeak / peak;
            r *= scale;
            g *= scale;
            b *= scale;
        }

        // Step 3: 精确 sRGB OETF 并量化到 [0, 255]。
        return (QuantizeSrgb(r), QuantizeSrgb(g), QuantizeSrgb(b));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SanitizeChannel(float value)
    {
        if (float.IsNaN(value) || value <= 0f) return 0f;
        if (float.IsPositiveInfinity(value)) return 65504f;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte QuantizeSrgb(float linear)
    {
        var srgb = LinearToSrgb(linear);
        return (byte)Math.Clamp((int)(srgb * 255f + 0.5f), 0, 255);
    }

    private static float ClampKnee(float knee)
    {
        if (!float.IsFinite(knee)) return DefaultKnee;
        return Math.Clamp(knee, 0.01f, 0.999f);
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
    }
}
