using System.Text;
using System.Text.Json.Nodes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using Xunit;

namespace PastePlus.Tests;

public sealed class BlurSpotlightTests
{
    [Fact]
    public void LegacySettingsAndUnknownEnumsDecodeSafelyAndPreserveUnknownKeys()
    {
        var legacyJson = """
        {
            "schemaVersion": 1,
            "futureTopKey": "keepMe",
            "screenshotStyle": {
                "cornerRadius": 12,
                "futureStyleKey": 42
            }
        }
        """;
        var root = SettingsCodec.Parse(Encoding.UTF8.GetBytes(legacyJson));
        var decoded = SettingsCodec.Decode(root);

        Assert.Equal(MosaicStyle.Pixelate, decoded.ScreenshotMosaicStyle);
        Assert.Equal(CaptureAnnotation.DefaultSpotlightOpacity, decoded.ScreenshotSpotlightOpacity);
        Assert.Equal(CaptureAnnotation.DefaultSpotlightCornerRadius, decoded.ScreenshotSpotlightCornerRadius);

        // 未知枚举值与越界数值安全回落/夹紧。
        var unknownJson = """
        {
            "schemaVersion": 1,
            "screenshotStyle": {
                "mosaicStyle": "futureGlass",
                "lastAnnotationTool": "futureTool",
                "spotlightOpacity": 5.0,
                "spotlightCornerRadius": -15
            }
        }
        """;
        var fallback = SettingsCodec.Decode(SettingsCodec.Parse(Encoding.UTF8.GetBytes(unknownJson)));
        Assert.Equal(MosaicStyle.Pixelate, fallback.ScreenshotMosaicStyle);
        Assert.Equal(CaptureTool.Rectangle, fallback.ScreenshotLastAnnotationTool);
        Assert.Equal(CaptureAnnotation.MaxSpotlightOpacity, fallback.ScreenshotSpotlightOpacity);
        Assert.Equal(CaptureAnnotation.MinSpotlightCornerRadius, fallback.ScreenshotSpotlightCornerRadius);

        // 写回时保留未知键并完整往返新字段。
        var updated = decoded with
        {
            ScreenshotMosaicStyle = MosaicStyle.GaussianBlur,
            ScreenshotSpotlightOpacity = 0.72,
            ScreenshotSpotlightCornerRadius = 16,
            ScreenshotLastAnnotationTool = CaptureTool.Spotlight,
        };
        var encodedBytes = SettingsCodec.Encode(updated, root);
        var reparsed = SettingsCodec.Parse(encodedBytes);
        Assert.Equal("keepMe", reparsed["futureTopKey"]?.GetValue<string>());
        Assert.Equal(42, reparsed["screenshotStyle"]?["futureStyleKey"]?.GetValue<int>());
        Assert.Equal("gaussianBlur", reparsed["screenshotStyle"]?["mosaicStyle"]?.GetValue<string>());
        Assert.Equal("spotlight", reparsed["screenshotStyle"]?["lastAnnotationTool"]?.GetValue<string>());

        var roundTripped = SettingsCodec.Decode(reparsed);
        Assert.Equal(MosaicStyle.GaussianBlur, roundTripped.ScreenshotMosaicStyle);
        Assert.Equal(0.72, roundTripped.ScreenshotSpotlightOpacity, 3);
        Assert.Equal(16, roundTripped.ScreenshotSpotlightCornerRadius, 3);
        Assert.Equal(CaptureTool.Spotlight, roundTripped.ScreenshotLastAnnotationTool);
    }

    [Fact]
    public void GaussianBlurHasNoDarkEdgeHaloSmoothsContrastSeamAndSupportsRestoreEraser()
    {
        // 1. 纯白图大半径高斯模糊，边界与四角无暗边晕。
        const int w = 64, h = 64;
        var white = MakeSolidBgra(w, h, r: 255, g: 255, b: 255);
        var blurredWhite = CaptureAnnotationRenderer.RenderGaussianBlurRegion(white, w, h, 0, 0, 0, 0, w, h, sigmaPixels: 18.0);
        (int X, int Y)[] edges = [(0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1), (w / 2, 0), (0, h / 2), (w / 2, h / 2)];
        foreach (var (px, py) in edges)
        {
            var (r, g, b, a) = PixelAt(blurredWhite, w, px, py);
            Assert.True(r >= 254 && g >= 254 && b >= 254 && a == 255, $"纯白图边界 ({px},{py}) 不应出现暗边晕: rgba=({r},{g},{b},{a})");
        }

        // 2. 黑白分界图：左侧黑 (0,0,0)、右侧白 (255,255,255)，模糊后分界平滑过渡，且还原橡皮擦可恢复锐利原图。
        const int sw = 120, sh = 80;
        var split = new byte[sw * sh * 4];
        for (var y = 0; y < sh; y++)
        for (var x = 0; x < sw; x++)
        {
            var v = (byte)(x < sw / 2 ? 0 : 255);
            var idx = (y * sw + x) * 4;
            split[idx] = v;
            split[idx + 1] = v;
            split[idx + 2] = v;
            split[idx + 3] = 255;
        }

        var blur = new CaptureAnnotation(CaptureTool.Mosaic, new(0.2, 0.1), new(0.8, 0.9), 0, Size: 4.0)
        {
            MosaicStyle = MosaicStyle.GaussianBlur,
        };
        var restore = new CaptureAnnotation(CaptureTool.Eraser, new(0.35, 0.75), new(0.65, 0.75), 0, Size: 16.0)
        {
            EraserMode = EraserMode.RestoreMask,
            Points = [new(0.35, 0.75), new(0.65, 0.75)],
        };

        var rendered = CaptureAnnotationRenderer.Render(split, sw, sh, [blur, restore]);

        // 上半段（y=24）在黑白分界附近平滑过渡。
        var leftBlur = PixelAt(rendered, sw, sw / 2 - 2, 24).R;
        var rightBlur = PixelAt(rendered, sw, sw / 2 + 2, 24).R;
        Assert.InRange(leftBlur, (byte)20, (byte)235);
        Assert.InRange(rightBlur, (byte)20, (byte)235);
        Assert.True(leftBlur < rightBlur);

        // 模糊框外保持原始锐利像素。
        Assert.Equal((byte)0, PixelAt(rendered, sw, 5, 24).R);
        Assert.Equal((byte)255, PixelAt(rendered, sw, sw - 5, 24).R);

        // 下半段被还原橡皮擦涂抹处（y=60）恢复原始锐利黑/白。
        Assert.True(PixelAt(rendered, sw, sw / 2 - 2, 60).R <= 5);
        Assert.True(PixelAt(rendered, sw, sw / 2 + 2, 60).R >= 250);
    }

    [Fact]
    public void SingleMultiAndOverlappingSpotlightsRenderUnifiedDimMaskBelowForegrounds()
    {
        const int w = 120, h = 100;
        const byte baseR = 200, baseG = 160, baseB = 120;
        const double opacity = 0.55;
        var expectedDimR = (byte)Math.Round(baseR * (1.0 - opacity)); // 90
        var expectedDimG = (byte)Math.Round(baseG * (1.0 - opacity)); // 72
        var expectedDimB = (byte)Math.Round(baseB * (1.0 - opacity)); // 54
        var source = MakeSolidBgra(w, h, baseR, baseG, baseB);

        // 1. 单焦点聚光灯（带圆角）
        var focus1 = new CaptureAnnotation(CaptureTool.Spotlight, new(0.1, 0.15), new(0.45, 0.65), 0, 3, CornerRadius: 12)
        {
            SpotlightOpacity = opacity,
        };
        var single = CaptureAnnotationRenderer.Render(source, w, h, [focus1]);
        AssertPixelClose(PixelAt(single, w, 32, 40), (baseR, baseG, baseB), 1);
        AssertPixelClose(PixelAt(single, w, 100, 80), (expectedDimR, expectedDimG, expectedDimB), 2);
        // 大圆角外角像素应被压暗
        Assert.True(PixelAt(single, w, 12, 15).R < 120);

        // 2. 双分离焦点聚光灯 + 前景纯红矩形（位于暗区之上）
        var focus2 = new CaptureAnnotation(CaptureTool.Spotlight, new(0.55, 0.15), new(0.90, 0.65), 0, 3, CornerRadius: 8)
        {
            SpotlightOpacity = opacity,
        };
        var fgRect = new CaptureAnnotation(CaptureTool.Rectangle, new(0.10, 0.78), new(0.90, 0.92), 0xFF0000u, Size: 8);
        var multi = CaptureAnnotationRenderer.Render(source, w, h, [focus1, focus2, fgRect]);

        AssertPixelClose(PixelAt(multi, w, 32, 40), (baseR, baseG, baseB), 1);
        AssertPixelClose(PixelAt(multi, w, 86, 40), (baseR, baseG, baseB), 1);
        // 两焦点之间必须是单层压暗 (90,72,54)，绝不叠加变黑为 (40,32,24)
        AssertPixelClose(PixelAt(multi, w, 60, 40), (expectedDimR, expectedDimG, expectedDimB), 2);
        // 前景红框上边缘位于暗区之上，必须保持全亮红 (255,0,0)
        var fgPixel = PixelAt(multi, w, 60, 80);
        Assert.True(fgPixel.R >= 250 && fgPixel.G <= 5 && fgPixel.B <= 5, $"前景标注应叠在聚光灯之上，实际 ({fgPixel.R},{fgPixel.G},{fgPixel.B})");

        // 3. 重叠双焦点聚光灯：交集区域保持原色（无反黑伪影），外部仍单层压暗
        var overlap1 = new CaptureAnnotation(CaptureTool.Spotlight, new(0.15, 0.2), new(0.65, 0.7), 0, 3, CornerRadius: 6)
        {
            SpotlightOpacity = opacity,
        };
        var overlap2 = new CaptureAnnotation(CaptureTool.Spotlight, new(0.35, 0.3), new(0.85, 0.8), 0, 3, CornerRadius: 6)
        {
            SpotlightOpacity = opacity,
        };
        Assert.True(CaptureAnnotationRenderer.HasOverlappingSpotlights([overlap1, overlap2]));
        var overlap = CaptureAnnotationRenderer.Render(source, w, h, [overlap1, overlap2]);
        AssertPixelClose(PixelAt(overlap, w, 60, 50), (baseR, baseG, baseB), 1);
        AssertPixelClose(PixelAt(overlap, w, 5, 5), (expectedDimR, expectedDimG, expectedDimB), 2);
    }

    [Fact]
    public void SpotlightSupportsMoveResizeAndRejectsRecolorOrSequence()
    {
        var spotlight = new CaptureAnnotation(CaptureTool.Spotlight, new(0.2, 0.2), new(0.7, 0.7), 0, 3, CornerRadius: 10)
        {
            SpotlightOpacity = 0.6,
        };
        Assert.True(spotlight.IsValid);
        Assert.False(CaptureAnnotation.SupportsSequenceNumber(CaptureTool.Spotlight));
        Assert.False(CaptureAnnotation.SupportsRecolor(CaptureTool.Spotlight));
        Assert.True(CaptureAnnotation.SupportsResize(CaptureTool.Spotlight));

        var doc = new CaptureDocument();
        doc.Add(spotlight);
        Assert.False(doc.Recolor(spotlight.Id, 0x00FF00u));

        // 命中测试与缩放手柄
        Assert.True(spotlight.Hits(new(0.45, 0.45), 400, 200, 4));
        var edges = spotlight.HitResizeEdges(0.7 * 400, 0.7 * 200, 400, 200);
        Assert.Equal(CaptureResizeHitTest.BottomRight, edges);

        var resized = spotlight.Resized(edges, 0.9, 0.85);
        Assert.Equal(0.2, resized.Start.X, 6);
        Assert.Equal(0.2, resized.Start.Y, 6);
        Assert.Equal(0.9, resized.End.X, 6);
        Assert.Equal(0.85, resized.End.Y, 6);

        // 替换与撤销/重做
        doc.Replace(resized);
        Assert.Equal(0.9, doc.Annotations[0].End.X, 6);
        doc.Undo();
        Assert.Equal(0.7, doc.Annotations[0].End.X, 6);
        doc.Redo();
        Assert.Equal(0.9, doc.Annotations[0].End.X, 6);
    }

    [Fact]
    public void PinPersistenceRoundTripsBlurAndSpotlightAndDecodesLegacyMosaic()
    {
        var blur = new CaptureAnnotation(CaptureTool.Mosaic, new(0.1, 0.1), new(0.4, 0.3), 0xFF3B30u, 4.0)
        {
            MosaicStyle = MosaicStyle.GaussianBlur,
        };
        var spotlight = new CaptureAnnotation(CaptureTool.Spotlight, new(0.5, 0.2), new(0.9, 0.8), 0xFF3B30u, 3.0, CornerRadius: 12)
        {
            SpotlightOpacity = 0.68,
        };
        var entry = new PersistedPinEntry
        {
            ImageFile = "pin-test.png",
            Annotations = [blur, spotlight],
        };
        var manifest = new PinManifest(PinPersistence.SchemaVersion, [entry], []);
        var bytes = PinPersistence.Encode(manifest);
        var json = PinPersistence.Parse(bytes);

        var annotationsJson = json["openPins"]?[0]?["annotations"]?.AsArray();
        Assert.NotNull(annotationsJson);
        Assert.Equal("gaussianBlur", annotationsJson![0]?["mosaicStyle"]?.GetValue<string>());
        Assert.Equal("spotlight", annotationsJson[1]?["tool"]?.GetValue<string>());

        var decoded = PinPersistence.Decode(json);
        Assert.Single(decoded.OpenPins);
        Assert.Equal(2, decoded.OpenPins[0].Annotations.Count);
        Assert.Equal(MosaicStyle.GaussianBlur, decoded.OpenPins[0].Annotations[0].MosaicStyle);
        Assert.Equal(CaptureTool.Spotlight, decoded.OpenPins[0].Annotations[1].Tool);
        Assert.Equal(0.68, decoded.OpenPins[0].Annotations[1].SpotlightOpacity, 3);
        Assert.Equal(12, decoded.OpenPins[0].Annotations[1].CornerRadius, 3);

        // 旧版贴图清单不含 mosaicStyle 键时，应安全回落到 Pixelate。
        annotationsJson[0]!.AsObject().Remove("mosaicStyle");
        var legacyDecoded = PinPersistence.Decode(json);
        Assert.Equal(MosaicStyle.Pixelate, legacyDecoded.OpenPins[0].Annotations[0].MosaicStyle);
    }

    private static byte[] MakeSolidBgra(int width, int height, byte r, byte g, byte b)
    {
        var buffer = new byte[width * height * 4];
        for (var i = 0; i < buffer.Length; i += 4)
        {
            buffer[i] = b;
            buffer[i + 1] = g;
            buffer[i + 2] = r;
            buffer[i + 3] = 255;
        }
        return buffer;
    }

    private static (byte R, byte G, byte B, byte A) PixelAt(byte[] bgra, int width, int x, int y)
    {
        var idx = (y * width + x) * 4;
        return (bgra[idx + 2], bgra[idx + 1], bgra[idx], bgra[idx + 3]);
    }

    private static void AssertPixelClose((byte R, byte G, byte B, byte A) actual, (byte R, byte G, byte B) expected, int tolerance)
    {
        Assert.True(
            Math.Abs(actual.R - expected.R) <= tolerance
            && Math.Abs(actual.G - expected.G) <= tolerance
            && Math.Abs(actual.B - expected.B) <= tolerance,
            $"像素偏差超限: actual=({actual.R},{actual.G},{actual.B}), expected=({expected.R},{expected.G},{expected.B}), tol={tolerance}");
    }
}
