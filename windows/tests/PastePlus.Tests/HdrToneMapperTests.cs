using System.Runtime.InteropServices;
using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class HdrToneMapperTests
{
    private static float SrgbToLinear(byte srgbByte)
    {
        var s = srgbByte / 255f;
        return s <= 0.04045f
            ? s / 12.92f
            : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    }

    [Theory]
    [InlineData(80.0)]
    [InlineData(200.0)]
    [InlineData(400.0)]
    public void SdrBandIsPreservedOneToOneAcrossWhiteLevels(double sdrWhiteLevelNits)
    {
        var sdrScale = (float)(sdrWhiteLevelNits / 80.0);
        // sRGB 220 对应线性 ~0.716，位于 [0, DefaultKnee(0.80)] 1:1 线性段内。
        byte[] srgbSamples = [0, 1, 10, 32, 64, 128, 180, 220];

        foreach (var expected in srgbSamples)
        {
            var linear = SrgbToLinear(expected);
            Assert.True(linear <= HdrToneMapper.DefaultKnee);

            var scRgb = linear * sdrScale;
            var (r, g, b) = HdrToneMapper.ToneMapPixel(scRgb, scRgb * 0.5f, 0f, sdrWhiteLevelNits);

            Assert.Equal(expected, r);
            Assert.Equal(0, b);

            var expectedHalfG = (byte)Math.Clamp((int)(HdrToneMapper.LinearToSrgb(linear * 0.5f) * 255f + 0.5f), 0, 255);
            Assert.Equal(expectedHalfG, g);
        }

        // 验证 RGBA16F (Half) 批量转换在 80 / 200 / 400 nits 下与期望 sRGB 一致（允许 Half 量化 ±1）。
        var halfPixels = new Half[srgbSamples.Length * 4];
        for (var i = 0; i < srgbSamples.Length; i++)
        {
            var scRgb = SrgbToLinear(srgbSamples[i]) * sdrScale;
            halfPixels[i * 4] = (Half)scRgb;
            halfPixels[i * 4 + 1] = (Half)scRgb;
            halfPixels[i * 4 + 2] = (Half)scRgb;
            halfPixels[i * 4 + 3] = (Half)1.0f;
        }

        var bgra = new byte[srgbSamples.Length * 4];
        HdrToneMapper.ConvertRgba16FToBgra8(halfPixels, bgra, srgbSamples.Length, 1, sdrWhiteLevelNits);

        for (var i = 0; i < srgbSamples.Length; i++)
        {
            var offset = i * 4;
            Assert.InRange(Math.Abs(bgra[offset] - srgbSamples[i]), 0, 1);
            Assert.Equal(bgra[offset], bgra[offset + 1]);
            Assert.Equal(bgra[offset], bgra[offset + 2]);
            Assert.Equal(255, bgra[offset + 3]);
        }
    }

    [Theory]
    [InlineData(80.0)]
    [InlineData(200.0)]
    public void HdrHighlightsCompressSmoothlyWithoutHardClipping(double sdrWhiteLevelNits)
    {
        var sdrScale = (float)(sdrWhiteLevelNits / 80.0);
        // 从 0.8x（SDR knee）、1.0x（SDR 白）、2.0x、1000 nits（12.5*80）、2000 nits 到 4000 nits。
        float[] nitsLevels =
        [
            (float)(0.8 * sdrWhiteLevelNits),
            (float)sdrWhiteLevelNits,
            (float)(2.0 * sdrWhiteLevelNits),
            1000f,
            2000f,
            4000f,
        ];

        var previous = (byte)0;
        for (var i = 0; i < nitsLevels.Length; i++)
        {
            var scRgb = nitsLevels[i] / 80f;
            Assert.True(scRgb / sdrScale >= HdrToneMapper.DefaultKnee - 1e-5f);

            var (r, g, b) = HdrToneMapper.ToneMapPixel(scRgb, scRgb, scRgb, sdrWhiteLevelNits);
            Assert.Equal(r, g);
            Assert.Equal(g, b);
            Assert.True(r >= previous, $"Tone curve must be monotonic at index {i}: {r} < {previous}");

            // SDR 白（1.0x）与 2.0x 不应提前硬裁切到 255，保留高光层次。
            if (i <= 2)
                Assert.True(r < 255, $"Level {nitsLevels[i]} nits clipped prematurely to {r}");

            previous = r;
        }

        // 1000 nits 明显亮于 SDR 白，且 2000 nits 不低于 1000 nits。
        var sdrWhite = HdrToneMapper.ToneMapPixel(sdrScale, sdrScale, sdrScale, sdrWhiteLevelNits).R;
        var peak1000 = HdrToneMapper.ToneMapPixel(1000f / 80f, 1000f / 80f, 1000f / 80f, sdrWhiteLevelNits).R;
        var peak2000 = HdrToneMapper.ToneMapPixel(2000f / 80f, 2000f / 80f, 2000f / 80f, sdrWhiteLevelNits).R;
        Assert.True(peak1000 > sdrWhite);
        Assert.True(peak2000 >= peak1000);
    }

    [Fact]
    public void HueAndChannelRatiosArePreservedInHdrHighlights()
    {
        // 饱和 HDR 橙色 (4.0, 2.0, 0.0) 与品红 (6.0, 1.5, 3.0) 在 200 nits SDR 白电平下做压缩。
        var (orangeR, orangeG, orangeB) = HdrToneMapper.ToneMapPixel(4.0f * 2.5f, 2.0f * 2.5f, 0f, 200.0);
        Assert.Equal(0, orangeB);
        Assert.True(orangeR > orangeG);
        var orangeRatio = SrgbToLinear(orangeG) / SrgbToLinear(orangeR);
        Assert.InRange(orangeRatio, 0.48f, 0.52f);

        var (magentaR, magentaG, magentaB) = HdrToneMapper.ToneMapPixel(6.0f * 2.5f, 1.5f * 2.5f, 3.0f * 2.5f, 200.0);
        Assert.True(magentaR > magentaB);
        Assert.True(magentaB > magentaG);
        var bOverR = SrgbToLinear(magentaB) / SrgbToLinear(magentaR);
        var gOverR = SrgbToLinear(magentaG) / SrgbToLinear(magentaR);
        Assert.InRange(bOverR, 0.48f, 0.52f);
        Assert.InRange(gOverR, 0.23f, 0.27f);
    }

    [Fact]
    public void BlackZeroNanInfinityAndNegativeChannelsAreSafe()
    {
        Assert.Equal((0, 0, 0), HdrToneMapper.ToneMapPixel(0f, 0f, 0f));
        Assert.Equal((0, 0, 0), HdrToneMapper.ToneMapPixel(-0.25f, -10f, -0.001f));
        Assert.Equal((0, 0, 0), HdrToneMapper.ToneMapPixel(float.NaN, float.NegativeInfinity, -1f));
        Assert.Equal((255, 255, 255), HdrToneMapper.ToneMapPixel(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity));

        // 混合广色域负通道 + 合法正通道：负通道归零，正通道保持准确。
        var mixed = HdrToneMapper.ToneMapPixel(-0.5f, 0.5f, -0.1f, 80.0);
        Assert.Equal(0, mixed.R);
        Assert.Equal((byte)Math.Round(HdrToneMapper.LinearToSrgb(0.5f) * 255f), mixed.G);
        Assert.Equal(0, mixed.B);

        // Half 特殊值批量转换安全。
        Half[] specialHalf =
        [
            Half.NaN, Half.NegativeInfinity, (Half)(-0.5f), Half.NaN,
            Half.PositiveInfinity, (Half)0f, (Half)0.5f, (Half)0f,
        ];
        var outBgra = new byte[8];
        HdrToneMapper.ConvertRgba16FToBgra8(specialHalf, outBgra, 2, 1, double.NaN);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, outBgra[..4]);
        Assert.Equal(0, outBgra[5]); // G == 0
        Assert.Equal(255, outBgra[6]); // R == 255 (+Inf)
        Assert.Equal(255, outBgra[7]); // A == 255
    }

    [Fact]
    public void ConvertRgba16FToBgra8HandlesStridedBuffersAndUnpaddedFinalRow()
    {
        // 3x2 像素：minSourceStride = 24 字节，sourceStrideBytes = 32 字节；
        // 最后一行故意不加尾部对齐填充（总长 32 + 24 = 56 字节），验证不会越界读取。
        const int width = 3;
        const int height = 2;
        const int sourceStride = 32;
        const int destinationStride = 16;

        var source = new byte[sourceStride + width * 8];
        var row0 = MemoryMarshal.Cast<byte, Half>(source.AsSpan(0, width * 8));
        var row1 = MemoryMarshal.Cast<byte, Half>(source.AsSpan(sourceStride, width * 8));

        // 第 0 行：红、绿、蓝（Alpha 分别为 0、0.5、NaN，输出应统一为 255）
        row0[0] = (Half)0.5f; row0[1] = (Half)0f; row0[2] = (Half)0f; row0[3] = (Half)0f;
        row0[4] = (Half)0f; row0[5] = (Half)0.5f; row0[6] = (Half)0f; row0[7] = (Half)0.5f;
        row0[8] = (Half)0f; row0[9] = (Half)0f; row0[10] = (Half)0.5f; row0[11] = Half.NaN;

        // 第 1 行：黑、白(0.8)、HDR 高光(12.5)
        row1[0] = (Half)0f; row1[1] = (Half)0f; row1[2] = (Half)0f; row1[3] = (Half)1f;
        row1[4] = (Half)0.8f; row1[5] = (Half)0.8f; row1[6] = (Half)0.8f; row1[7] = (Half)1f;
        row1[8] = (Half)12.5f; row1[9] = (Half)12.5f; row1[10] = (Half)12.5f; row1[11] = (Half)1f;

        var destination = new byte[destinationStride * height];
        Array.Fill(destination, (byte)0xAA);

        HdrToneMapper.ConvertRgba16FToBgra8(source, sourceStride, destination, destinationStride, width, height, 80.0);

        var expectedHalfSrgb = (byte)Math.Round(HdrToneMapper.LinearToSrgb(0.5f) * 255f);
        // (0,0) 红 -> BGRA = [0, 0, R, 255]
        Assert.Equal(new byte[] { 0, 0, expectedHalfSrgb, 255 }, destination[0..4]);
        // (1,0) 绿 -> BGRA = [0, G, 0, 255]
        Assert.Equal(new byte[] { 0, expectedHalfSrgb, 0, 255 }, destination[4..8]);
        // (2,0) 蓝 -> BGRA = [B, 0, 0, 255]
        Assert.Equal(new byte[] { expectedHalfSrgb, 0, 0, 255 }, destination[8..12]);
        // 目标步长尾部填充字节未被修改
        Assert.Equal(new byte[] { 0xAA, 0xAA, 0xAA, 0xAA }, destination[12..16]);

        // (0,1) 黑
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, destination[16..20]);
        // (1,1) 0.8 灰
        var expected08 = (byte)Math.Round(HdrToneMapper.LinearToSrgb(0.8f) * 255f);
        Assert.Equal(new byte[] { expected08, expected08, expected08, 255 }, destination[20..24]);
        // (2,1) 12.5 HDR 高光 > 0.8 灰且不透明
        Assert.True(destination[24] > expected08);
        Assert.Equal(255, destination[27]);
    }

    [Fact]
    public void ConvertRgbaFloatToBgra8MatchesPixelToneMapping()
    {
        float[] rgba =
        [
            0.25f * 2.5f, 0.50f * 2.5f, 0.75f * 2.5f, 0.1f,
            5.0f * 2.5f, 2.5f * 2.5f, 0f, 1.0f,
        ];
        var bgra = new byte[8];
        HdrToneMapper.ConvertRgbaFloatToBgra8(rgba, bgra, 2, 1, 200.0);

        var p0 = HdrToneMapper.ToneMapPixel(rgba[0], rgba[1], rgba[2], 200.0);
        var p1 = HdrToneMapper.ToneMapPixel(rgba[4], rgba[5], rgba[6], 200.0);
        Assert.Equal(new byte[] { p0.B, p0.G, p0.R, 255, p1.B, p1.G, p1.R, 255 }, bgra);
    }

    [Fact]
    public void ConvertRgba16FToBgra8ValidatesDimensionsStridesAndBuffers()
    {
        var src = new byte[64];
        var dst = new byte[32];

        Assert.Throws<ArgumentOutOfRangeException>(() => HdrToneMapper.ConvertRgba16FToBgra8(src, 16, dst, 8, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => HdrToneMapper.ConvertRgba16FToBgra8(src, 16, dst, 8, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => HdrToneMapper.ConvertRgba16FToBgra8(src, 12, dst, 8, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => HdrToneMapper.ConvertRgba16FToBgra8(src, 16, dst, 4, 2, 1));
        Assert.Throws<ArgumentException>(() => HdrToneMapper.ConvertRgba16FToBgra8(src.AsSpan(0, 8), 16, dst, 8, 2, 1));
        Assert.Throws<ArgumentException>(() => HdrToneMapper.ConvertRgba16FToBgra8(src, 16, dst.AsSpan(0, 4), 8, 2, 1));
    }

    [Fact]
    public void SrgbOetfMatchesIec61966ReferencePoints()
    {
        Assert.Equal(0f, HdrToneMapper.LinearToSrgb(0f));
        Assert.Equal(1f, HdrToneMapper.LinearToSrgb(1f));
        Assert.InRange(HdrToneMapper.LinearToSrgb(0.002f), 0.002f * 12.92f - 1e-6f, 0.002f * 12.92f + 1e-6f);
        Assert.InRange(HdrToneMapper.LinearToSrgb(0.5f), 0.7353f, 0.7354f);
        // IEC 61966-2-1 分段点 0.0031308 两侧连续
        var below = HdrToneMapper.LinearToSrgb(0.0031308f);
        var above = HdrToneMapper.LinearToSrgb(0.0031309f);
        Assert.InRange(MathF.Abs(above - below), 0f, 0.0001f);
    }
}
