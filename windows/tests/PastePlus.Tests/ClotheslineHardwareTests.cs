using System.Text.Json.Nodes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

public class ClotheslineHardwareTests
{
    [Fact]
    public void DefaultSoftnessMatchesMacForAllFiveStyles()
    {
        Assert.Equal(0.25, ClotheslineRailSoftness.DefaultSoftness(ThemeStyle.Standard), 6);
        Assert.Equal(0.15, ClotheslineRailSoftness.DefaultSoftness(ThemeStyle.Glass), 6);
        Assert.Equal(0.35, ClotheslineRailSoftness.DefaultSoftness(ThemeStyle.Pixel), 6);
        Assert.Equal(0.0, ClotheslineRailSoftness.DefaultSoftness(ThemeStyle.Cyberpunk), 6);
        Assert.Equal(0.0, ClotheslineRailSoftness.DefaultSoftness(ThemeStyle.Brutalism), 6);

        var empty = ClotheslineRailSoftnessMap.Empty;
        foreach (var style in ThemeStyles.All)
        {
            Assert.False(empty.HasCustom(style));
            Assert.Equal(ClotheslineRailSoftness.DefaultSoftness(style), empty.Get(style), 6);
        }
    }

    [Fact]
    public void SoftnessClampingAndFivePercentStepWork()
    {
        Assert.Equal(0.0, ClotheslineRailSoftness.Clamped(double.NaN));
        Assert.Equal(0.0, ClotheslineRailSoftness.Clamped(double.PositiveInfinity));
        Assert.Equal(0.0, ClotheslineRailSoftness.Clamped(-0.5));
        Assert.Equal(1.0, ClotheslineRailSoftness.Clamped(2.5));

        Assert.Equal(0.0, ClotheslineRailSoftness.Step(-0.1), 6);
        Assert.Equal(0.25, ClotheslineRailSoftness.Step(0.24), 6);
        Assert.Equal(0.30, ClotheslineRailSoftness.Step(0.28), 6);
        Assert.Equal(1.0, ClotheslineRailSoftness.Step(1.4), 6);
    }

    [Fact]
    public void SoftnessMapNormalizesDefaultsAndSupportsValueEquality()
    {
        var map = ClotheslineRailSoftnessMap.Empty
            .With(ThemeStyle.Standard, 0.65)
            .With(ThemeStyle.Cyberpunk, 0.40);

        Assert.True(map.HasCustom(ThemeStyle.Standard));
        Assert.True(map.HasCustom(ThemeStyle.Cyberpunk));
        Assert.False(map.HasCustom(ThemeStyle.Pixel));
        Assert.Equal(0.65, map.Get(ThemeStyle.Standard), 6);
        Assert.Equal(0.40, map.Get(ThemeStyle.Cyberpunk), 6);
        Assert.Equal(0.35, map.Get(ThemeStyle.Pixel), 6);

        // 写回形态默认值会自动移除自定义条目
        var revertedStandard = map.With(ThemeStyle.Standard, 0.25);
        Assert.False(revertedStandard.HasCustom(ThemeStyle.Standard));
        Assert.True(revertedStandard.HasCustom(ThemeStyle.Cyberpunk));

        var revertedAll = revertedStandard.Without(ThemeStyle.Cyberpunk);
        Assert.Equal(ClotheslineRailSoftnessMap.Empty, revertedAll);
        Assert.Equal(ClotheslineRailSoftnessMap.Empty.GetHashCode(), revertedAll.GetHashCode());

        var same = ClotheslineRailSoftnessMap.Empty
            .With(ThemeStyle.Cyberpunk, 0.40)
            .With(ThemeStyle.Standard, 0.65);
        Assert.Equal(map, same);
        Assert.Equal(map.GetHashCode(), same.GetHashCode());
    }

    [Fact]
    public void CodecRoundTripsMapAndHandlesMacScalarAndMalformedValues()
    {
        Assert.Equal("clotheslineRailSoftness", ClotheslineRailSoftnessCodec.JsonKey);
        Assert.Equal("windowsClotheslineRailSoftnessByStyle", ClotheslineRailSoftnessCodec.WindowsByStyleJsonKey);

        // 1. 按主题形态映射写入 Windows 独立键，绝不向 macOS 标量键写入对象
        var map = ClotheslineRailSoftnessMap.Empty
            .With(ThemeStyle.Standard, 0.75)
            .With(ThemeStyle.Glass, 0.50)
            .With(ThemeStyle.Brutalism, 0.20);

        var root = new JsonObject();
        ClotheslineRailSoftnessCodec.WriteTo(root, map);
        Assert.Null(root[ClotheslineRailSoftnessCodec.JsonKey]);
        Assert.NotNull(root[ClotheslineRailSoftnessCodec.WindowsByStyleJsonKey]);

        var decoded = ClotheslineRailSoftnessCodec.DecodeFrom(root);
        Assert.Equal(map, decoded);
        Assert.Equal(0.75, decoded.Get(ThemeStyle.Standard), 6);
        Assert.Equal(0.50, decoded.Get(ThemeStyle.Glass), 6);
        Assert.Equal(0.20, decoded.Get(ThemeStyle.Brutalism), 6);
        Assert.Equal(0.35, decoded.Get(ThemeStyle.Pixel), 6);

        // 清空回默认时移除 Windows 键（无 macOS 标量共存）
        ClotheslineRailSoftnessCodec.WriteTo(root, ClotheslineRailSoftnessMap.Empty);
        Assert.Null(root[ClotheslineRailSoftnessCodec.WindowsByStyleJsonKey]);
        Assert.Null(root[ClotheslineRailSoftnessCodec.JsonKey]);

        // 2. 兼容 macOS dfaec04 标量覆盖：读取展开且 Windows 写回时原样保留 macOS 标量不破坏
        var macScalar = JsonNode.Parse("""{"clotheslineRailSoftness": 0.85}""") as JsonObject;
        var fromScalar = ClotheslineRailSoftnessCodec.DecodeFrom(macScalar);
        foreach (var style in ThemeStyles.All)
        {
            Assert.Equal(0.85, fromScalar.Get(style), 6);
        }

        ClotheslineRailSoftnessCodec.WriteTo(macScalar!, fromScalar.With(ThemeStyle.Standard, 0.50));
        Assert.True(macScalar![ClotheslineRailSoftnessCodec.JsonKey] is JsonValue);
        Assert.Equal(0.85, macScalar[ClotheslineRailSoftnessCodec.JsonKey]!.GetValue<double>(), 6);
        var roundTrippedWithMacScalar = ClotheslineRailSoftnessCodec.DecodeFrom(macScalar);
        Assert.Equal(0.50, roundTrippedWithMacScalar.Get(ThemeStyle.Standard), 6);
        Assert.Equal(0.85, roundTrippedWithMacScalar.Get(ThemeStyle.Pixel), 6);

        // Windows 全部重置回默认时保留 macOS 标量并写空对象，防止下次启动重新导入标量
        ClotheslineRailSoftnessCodec.WriteTo(macScalar, ClotheslineRailSoftnessMap.Empty);
        Assert.Equal(0.85, macScalar[ClotheslineRailSoftnessCodec.JsonKey]!.GetValue<double>(), 6);
        Assert.IsType<JsonObject>(macScalar[ClotheslineRailSoftnessCodec.WindowsByStyleJsonKey]);
        Assert.Equal(ClotheslineRailSoftnessMap.Empty, ClotheslineRailSoftnessCodec.DecodeFrom(macScalar));

        // 未知形态键在 Windows 映射内保留不丢
        var withUnknownStyle = JsonNode.Parse("""
        {
            "windowsClotheslineRailSoftnessByStyle": {
                "standard": 0.60,
                "futureTheme": 0.42
            }
        }
        """) as JsonObject;
        ClotheslineRailSoftnessCodec.WriteTo(withUnknownStyle!, ClotheslineRailSoftnessMap.Empty.With(ThemeStyle.Standard, 0.70));
        Assert.Equal(0.70, withUnknownStyle!["windowsClotheslineRailSoftnessByStyle"]!["standard"]!.GetValue<double>(), 6);
        Assert.Equal(0.42, withUnknownStyle["windowsClotheslineRailSoftnessByStyle"]!["futureTheme"]!.GetValue<double>(), 6);

        var clampedHigh = ClotheslineRailSoftnessCodec.DecodeFrom(
            JsonNode.Parse("""{"clotheslineRailSoftness": 5.0}""") as JsonObject);
        foreach (var style in ThemeStyles.All)
        {
            Assert.Equal(1.0, clampedHigh.Get(style), 6);
        }

        var clampedLow = ClotheslineRailSoftnessCodec.DecodeFrom(
            JsonNode.Parse("""{"clotheslineRailSoftness": -2.0}""") as JsonObject);
        foreach (var style in ThemeStyles.All)
        {
            Assert.Equal(0.0, clampedLow.Get(style), 6);
        }

        // 3. 兼容并自动迁移早期预览版写入的 clotheslineRailSoftness 对象格式
        var messy = JsonNode.Parse("""
        {
            "clotheslineRailSoftness": {
                "standard": 1.8,
                "pixel": -0.4,
                "cyberpunk": "bad",
                "unknownStyle": 0.5,
                "glass": null
            }
        }
        """) as JsonObject;
        var decodedMessy = ClotheslineRailSoftnessCodec.DecodeFrom(messy);
        Assert.Equal(1.0, decodedMessy.Get(ThemeStyle.Standard), 6);
        Assert.Equal(0.0, decodedMessy.Get(ThemeStyle.Pixel), 6);
        Assert.Equal(0.0, decodedMessy.Get(ThemeStyle.Cyberpunk), 6);
        Assert.Equal(0.15, decodedMessy.Get(ThemeStyle.Glass), 6);
        ClotheslineRailSoftnessCodec.WriteTo(messy!, decodedMessy);
        Assert.Null(messy![ClotheslineRailSoftnessCodec.JsonKey]);
        Assert.NotNull(messy[ClotheslineRailSoftnessCodec.WindowsByStyleJsonKey]);
        Assert.Equal(ClotheslineRailSoftnessMap.Empty, ClotheslineRailSoftnessCodec.Decode(JsonNode.Parse("[1, 2, 3]")));
    }

    [Fact]
    public void QuadraticCatenaryCurveIsSymmetricWithMidpointMaxAndNinetyPercentTilt()
    {
        const double maxSag = 20.0;
        const double viewportWidth = 1200.0;
        var anchor = ClotheslineRailSoftness.AnchorInset;

        // 端点垂度为 0，中点达到最大垂度 maxSag
        Assert.Equal(0.0, ClotheslineRailSoftness.RailSagY(0.0, maxSag), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.RailSagY(1.0, maxSag), 9);
        Assert.Equal(maxSag, ClotheslineRailSoftness.RailSagY(0.5, maxSag), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.CatenaryOffsetY(anchor, viewportWidth, maxSag), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.CatenaryOffsetY(viewportWidth - anchor, viewportWidth, maxSag), 9);
        Assert.Equal(maxSag, ClotheslineRailSoftness.CatenaryOffsetY(viewportWidth * 0.5, viewportWidth, maxSag), 6);

        // 二次悬链严格左右对称：RailSagY(u) == RailSagY(1 - u)
        foreach (var u in new[] { 0.1, 0.25, 0.37 })
        {
            var expected = 4.0 * maxSag * u * (1.0 - u);
            Assert.Equal(expected, ClotheslineRailSoftness.RailSagY(u, maxSag), 9);
            Assert.Equal(
                ClotheslineRailSoftness.RailSagY(u, maxSag),
                ClotheslineRailSoftness.RailSagY(1.0 - u, maxSag),
                9);
        }
        Assert.Equal(
            ClotheslineRailSoftness.CatenaryOffsetY(300.0, viewportWidth, maxSag),
            ClotheslineRailSoftness.CatenaryOffsetY(viewportWidth - 300.0, viewportWidth, maxSag),
            9);

        // 切线倾角：左半为正、中点为 0、右半为负，左右反对称，卡片倾角严格乘以 0.90 因子
        var leftSlope = ClotheslineRailSoftness.RailSlopeAngleDeg(0.2, maxSag, viewportWidth);
        var midSlope = ClotheslineRailSoftness.RailSlopeAngleDeg(0.5, maxSag, viewportWidth);
        var rightSlope = ClotheslineRailSoftness.RailSlopeAngleDeg(0.8, maxSag, viewportWidth);
        Assert.True(leftSlope > 0);
        Assert.Equal(0.0, midSlope, 9);
        Assert.True(rightSlope < 0);
        Assert.Equal(-leftSlope, rightSlope, 9);
        Assert.Equal(leftSlope * 0.90, ClotheslineRailSoftness.CardTiltAngleDeg(0.2, maxSag, viewportWidth), 9);
        Assert.Equal(
            ClotheslineRailSoftness.CatenarySlopeDegrees(220.0, viewportWidth, maxSag) * 0.90,
            ClotheslineRailSoftness.CardTiltAngleAtX(220.0, viewportWidth, maxSag),
            9);
    }

    [Fact]
    public void DragLiftUnloadsRailSagByEighteenPercent()
    {
        var fullSag = ClotheslineRailSoftness.ViewportSag(1.0, isAnyCardLifted: false);
        var liftedSag = ClotheslineRailSoftness.ViewportSag(1.0, isAnyCardLifted: true);
        Assert.Equal(ClotheslineRailSoftness.MaxSag, fullSag, 9);
        Assert.Equal(fullSag * 0.82, liftedSag, 9);

        var partialFull = ClotheslineRailSoftness.ViewportSag(0.35, isAnyCardLifted: false);
        var partialLifted = ClotheslineRailSoftness.ViewportSag(0.35, isAnyCardLifted: true);
        Assert.Equal(partialFull * 0.82, partialLifted, 9);

        Assert.Equal(0.0, ClotheslineRailSoftness.ViewportSag(0.0, isAnyCardLifted: false), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.ViewportSag(0.0, isAnyCardLifted: true), 9);
    }

    [Fact]
    public void ScrollSwingKickRespectsThresholdsSeedVarianceClampAndReduceMotion()
    {
        // 微小速度或微小位移不触发
        Assert.Equal(0.0, ClotheslineRailSoftness.ScrollStopKickDegrees(40, 50, 0.5), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.ScrollStopKickDegrees(500, 4, 0.5), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.ScrollSwingKick(80, seed: 1, reduceMotion: false), 9);

        // ReduceMotion 开启时恒返回 0
        Assert.Equal(0.0, ClotheslineRailSoftness.ScrollSwingKick(2400, seed: 3, reduceMotion: true, softness: 1.0, totalTravelPx: 500), 9);
        Assert.Equal(0.0, ClotheslineRailSoftness.ScrollSwingKick(double.NaN, seed: 3, reduceMotion: false), 9);

        // 方向对称、随速度与软度增强、不同种子存在确定性差异
        var slowRight = ClotheslineRailSoftness.ScrollSwingKick(300, seed: 0, reduceMotion: false, softness: 0.5, totalTravelPx: 120);
        var fastRight = ClotheslineRailSoftness.ScrollSwingKick(2000, seed: 0, reduceMotion: false, softness: 0.5, totalTravelPx: 400);
        var fastLeft = ClotheslineRailSoftness.ScrollSwingKick(-2000, seed: 0, reduceMotion: false, softness: 0.5, totalTravelPx: -400);
        var fastSoft = ClotheslineRailSoftness.ScrollSwingKick(2400, seed: 6, reduceMotion: false, softness: 1.0, totalTravelPx: 500);
        var fastFirm = ClotheslineRailSoftness.ScrollSwingKick(2400, seed: 6, reduceMotion: false, softness: 0.0, totalTravelPx: 500);

        Assert.True(slowRight > 0 && slowRight <= 1.6);
        Assert.True(fastRight > slowRight);
        Assert.Equal(-fastRight, fastLeft, 9);
        Assert.True(fastSoft > fastFirm);

        // 极速滚动严格限幅
        var extreme = ClotheslineRailSoftness.ScrollSwingKick(999_999, seed: 6, reduceMotion: false, softness: 1.0, totalTravelPx: 10_000);
        Assert.InRange(extreme, 0.0, ClotheslineRailSoftness.MaxScrollSwingKickDegrees);

        // 不同 seed 产生差异化倍率（seed % 7 不同）
        var kickSeed0 = ClotheslineRailSoftness.ScrollSwingKick(1800, seed: 0, reduceMotion: false, softness: 0.5, totalTravelPx: 300);
        var kickSeed6 = ClotheslineRailSoftness.ScrollSwingKick(1800, seed: 6, reduceMotion: false, softness: 0.5, totalTravelPx: 300);
        Assert.True(kickSeed6 > kickSeed0);
        Assert.Equal(kickSeed6, ClotheslineRailSoftness.ScrollSwingKick(1800, seed: 6, reduceMotion: false, softness: 0.5, totalTravelPx: 300), 9);
    }

    [Fact]
    public void FastenerRasterizerProducesValidPremultipliedBgraBitmapsForAllFiveStyles()
    {
        var styles = new[]
        {
            ThemeStyle.Standard,
            ThemeStyle.Glass,
            ThemeStyle.Cyberpunk,
            ThemeStyle.Pixel,
            ThemeStyle.Brutalism,
        };

        var unselectedSnapshots = new Dictionary<ThemeStyle, byte[]>();

        foreach (var style in styles)
        {
            foreach (var scale in new[] { 1.0, 1.5, 2.0 })
            {
                var bucket = ClotheslineFastenerRasterizer.DpiBucket(scale);
                var expectedW = (int)Math.Round(ClotheslineHardware.FastenerBitmapWidthDip * (bucket / 100.0));
                var expectedH = (int)Math.Round(ClotheslineHardware.FastenerBitmapHeightDip * (bucket / 100.0));

                var normal = ClotheslineFastenerRasterizer.Render(SampleTokens(style, selected: false), scale);
                var selected = ClotheslineFastenerRasterizer.Render(SampleTokens(style, selected: true), scale);

                Assert.Equal(expectedW, normal.Width);
                Assert.Equal(expectedH, normal.Height);
                Assert.Equal(expectedW * expectedH * 4, normal.BgraPixels.Length);
                Assert.Equal(expectedW, selected.Width);
                Assert.Equal(expectedH, selected.Height);
                Assert.Equal(expectedW * expectedH * 4, selected.BgraPixels.Length);

                var normalVisible = AssertValidPremultipliedBgra(normal.BgraPixels);
                var selectedVisible = AssertValidPremultipliedBgra(selected.BgraPixels);
                Assert.True(normalVisible > 40, $"Expected visible pixels for {style} unselected at {scale}x");
                Assert.True(selectedVisible > 40, $"Expected visible pixels for {style} selected at {scale}x");
                Assert.False(normal.BgraPixels.AsSpan().SequenceEqual(selected.BgraPixels),
                    $"Selected and unselected fasteners should differ visually for {style}");

                if (Math.Abs(scale - 1.0) < 1e-6)
                {
                    unselectedSnapshots[style] = normal.BgraPixels;
                }
            }
        }

        // 5 套主题悬挂件各自拥有独特像素轮廓
        for (var i = 0; i < styles.Length; i++)
        {
            for (var j = i + 1; j < styles.Length; j++)
            {
                Assert.False(
                    unselectedSnapshots[styles[i]].AsSpan().SequenceEqual(unselectedSnapshots[styles[j]]),
                    $"Fasteners for {styles[i]} and {styles[j]} should be visually distinct");
            }
        }
    }

    private static int AssertValidPremultipliedBgra(byte[] pixels)
    {
        var nonZeroAlphaCount = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var b = pixels[i];
            var g = pixels[i + 1];
            var r = pixels[i + 2];
            var a = pixels[i + 3];
            Assert.True(b <= a && g <= a && r <= a, $"Premultiplied invariant violated at byte {i}: BGRA=({b},{g},{r},{a})");
            if (a > 0) nonZeroAlphaCount++;
        }
        return nonZeroAlphaCount;
    }

    private static FastenerRenderTokens SampleTokens(ThemeStyle style, bool selected)
    {
        var accent = new Rgba32(0xBB, 0x9A, 0xF7, 0xFF);
        var accentSec = new Rgba32(0x7A, 0xA2, 0xF7, 0xFF);
        var accentFg = new Rgba32(0x10, 0x16, 0x24, 0xFF);
        var primary = selected ? accent : new Rgba32(0xC7, 0xA6, 0x7A, 0xFF);
        var secondary = selected ? accentSec : new Rgba32(0x7A, 0x5E, 0x3C, 0xFF);
        var shadow = style == ThemeStyle.Brutalism ? Rgba32.Transparent : new Rgba32(0, 0, 0, 80);

        return new FastenerRenderTokens(
            Style: ClotheslineHardware.FastenerStyleFor(style),
            HangDropOffset: ClotheslineHardware.HangDropOffset(style),
            IsSelected: selected,
            PrimaryColor: primary,
            SecondaryColor: secondary,
            HighlightColor: new Rgba32(0xFF, 0xFF, 0xFF, 0xB0),
            HardwareColor: selected ? accentFg : new Rgba32(0xD0, 0xD8, 0xE4, 0xFF),
            HardwareAccentColor: selected ? accent : accentSec,
            BorderColor: new Rgba32(0x1E, 0x24, 0x30, 0xE0),
            CavityColor: new Rgba32(0x0B, 0x0E, 0x14, 0xF0),
            ShadowColor: shadow,
            ShadowRadius: style == ThemeStyle.Pixel || style == ThemeStyle.Brutalism ? 0.0 : 1.6,
            ShadowOffsetX: style == ThemeStyle.Pixel ? 2.0 : 0.0,
            ShadowOffsetY: style == ThemeStyle.Brutalism ? 0.0 : 1.5);
    }

    [Fact]
    public void SettingsCodec_RoundTripsClotheslineRailSoftness()
    {
        var original = new AppSettings
        {
            ClotheslineRailSoftness = ClotheslineRailSoftnessMap.Empty
                .With(ThemeStyle.Standard, 0.55)
                .With(ThemeStyle.Pixel, 0.80),
        };
        var bytes = SettingsCodec.Encode(original);
        var decoded = SettingsCodec.Decode(JsonNode.Parse(bytes)!.AsObject());
        Assert.Equal(0.55, decoded.ClotheslineRailSoftness.Get(ThemeStyle.Standard), 6);
        Assert.Equal(0.80, decoded.ClotheslineRailSoftness.Get(ThemeStyle.Pixel), 6);
        Assert.Equal(0.15, decoded.ClotheslineRailSoftness.Get(ThemeStyle.Glass), 6);
    }
}
