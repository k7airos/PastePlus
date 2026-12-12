using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class CaptureAnnotationRendererTests
{
    private static byte[] SolidBgra(int width, int height, byte b = 240, byte g = 240, byte r = 240, byte a = 255)
    {
        var pixels = new byte[checked(width * height * 4)];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = a;
        }
        return pixels;
    }

    private static (byte B, byte G, byte R, byte A) PixelAt(byte[] pixels, int width, int x, int y)
    {
        var offset = (y * width + x) * 4;
        return (pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }

    [Theory]
    [InlineData(120, 80)]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    [InlineData(5120, 1440)]
    public void LongLineAndRectangleAcrossAnyRegionSizeRenderExactDimensionsWithoutGraphicsDeviceLimit(int width, int height)
    {
        var source = SolidBgra(width, height, 250, 250, 250, 0);
        var longLine = new CaptureAnnotation(CaptureTool.Line, new(0.02, 0.25), new(0.98, 0.25), 0xFF3B30u, 6);
        var longRect = new CaptureAnnotation(CaptureTool.Rectangle, new(0.05, 0.4), new(0.95, 0.9), 0x0A84FFu, 5, CornerRadius: 12);

        Assert.False(CaptureAnnotationRenderer.RequiresTextRasterization(longLine));
        Assert.False(CaptureAnnotationRenderer.RequiresTextRasterization(longRect));

        var rendered = CaptureAnnotationRenderer.Render(source, width, height, [longLine, longRect]);

        Assert.Equal(width * height * 4, rendered.Length);

        var lineSample = PixelAt(rendered, width, width / 2, (int)(height * 0.25));
        Assert.Equal((byte)0x30, lineSample.B);
        Assert.Equal((byte)0x3B, lineSample.G);
        Assert.Equal((byte)0xFF, lineSample.R);
        Assert.Equal((byte)255, lineSample.A);

        var rectTopEdge = PixelAt(rendered, width, width / 2, (int)(height * 0.4) + 2);
        Assert.Equal((byte)0xFF, rectTopEdge.B);
        Assert.Equal((byte)0x84, rectTopEdge.G);
        Assert.Equal((byte)0x0A, rectTopEdge.R);
        Assert.Equal((byte)255, rectTopEdge.A);

        // Interior of rectangle must stay background color
        var rectInterior = PixelAt(rendered, width, width / 2, (int)(height * 0.65));
        Assert.Equal((byte)250, rectInterior.R);
        Assert.Equal((byte)255, rectInterior.A);
    }

    [Fact]
    public void EdgeTouchingAndRebasedOutOfBoundsAnnotationsAreClippedCleanly()
    {
        const int width = 200;
        const int height = 150;
        var source = SolidBgra(width, height, 200, 200, 200);

        var edgeLine = new CaptureAnnotation(CaptureTool.Line, new(0.0, 0.0), new(1.0, 1.0), 0xFF0000u, 8);
        var rebasedOutside = new CaptureAnnotation(CaptureTool.Rectangle, new(-0.5, -0.5), new(1.5, 0.5), 0x00FF00u, 6);
        var completelyOffscreen = new CaptureAnnotation(CaptureTool.Line, new(2.0, 2.0), new(3.0, 3.0), 0x0000FFu, 4);

        var rendered = CaptureAnnotationRenderer.Render(source, width, height, [edgeLine, rebasedOutside, completelyOffscreen]);

        Assert.Equal(width * height * 4, rendered.Length);
        var corner = PixelAt(rendered, width, 1, 1);
        Assert.True(corner.R > 200 || corner.G > 200);
        // Bottom edge from rebased rectangle (y = 0.5 * 150 = 75) should be green near bottom of rect
        var bottomEdge = PixelAt(rendered, width, 100, 72);
        Assert.Equal((byte)255, bottomEdge.G);
        Assert.Equal((byte)0, bottomEdge.R);
    }

    [Fact]
    public void DashedAndWavyLinesAndPenStrokesRenderSegmentsAndPreserveSource()
    {
        const int width = 300;
        const int height = 100;
        var source = SolidBgra(width, height, 255, 255, 255);

        var dashedLine = new CaptureAnnotation(CaptureTool.Line, new(0.1, 0.3), new(0.9, 0.3), 0xFF0000u, 4)
        {
            LineStyle = "dashed",
        };
        var wavyLine = new CaptureAnnotation(CaptureTool.Line, new(0.1, 0.7), new(0.9, 0.7), 0x0000FFu, 4)
        {
            LineStyle = "wavy",
        };
        var dashedPen = new CaptureAnnotation(CaptureTool.Pen, new(0.1, 0.5), new(0.9, 0.5), 0x00AA00u, 4)
        {
            LineStyle = "dashed",
            Points = [new(0.1, 0.5), new(0.5, 0.5), new(0.9, 0.5)],
        };

        var rendered = CaptureAnnotationRenderer.Render(source, width, height, [dashedLine, wavyLine, dashedPen]);

        // Verify source array was not mutated
        Assert.Equal((byte)255, source[0]);

        // Dashed line has both red pixels (dash) and white pixels (gap) along y=30
        var hasDash = false;
        var hasGap = false;
        for (var x = 40; x <= 260; x++)
        {
            var p = PixelAt(rendered, width, x, 30);
            if (p.R == 255 && p.G == 0 && p.B == 0) hasDash = true;
            if (p.R == 255 && p.G == 255 && p.B == 255) hasGap = true;
        }
        Assert.True(hasDash);
        Assert.True(hasGap);

        // Wavy line displaces vertically around y=70
        var hasWaveOffset = false;
        for (var x = 40; x <= 260; x++)
        {
            var p = PixelAt(rendered, width, x, 66);
            if (p.B == 255 && p.R < 100) { hasWaveOffset = true; break; }
        }
        Assert.True(hasWaveOffset);
    }

    [Fact]
    public void EllipseArrowHighlighterMosaicAndRestoreMaskRenderInCorrectZOrder()
    {
        const int width = 240;
        const int height = 180;
        var source = SolidBgra(width, height, 240, 240, 240);

        var highlighter = new CaptureAnnotation(CaptureTool.Highlighter, new(0.2, 0.2), new(0.8, 0.2), 0xFFD60Au, 20)
        {
            HighlighterStyle = HighlighterStyle.Freehand,
            Opacity = 0.4,
            Points = [new(0.2, 0.2), new(0.5, 0.2), new(0.8, 0.2)],
        };
        var ellipse = new CaptureAnnotation(CaptureTool.Ellipse, new(0.2, 0.4), new(0.8, 0.8), 0x34C759u, 5);
        var arrow = new CaptureAnnotation(CaptureTool.Arrow, new(0.1, 0.5), new(0.9, 0.5), 0xFF3B30u, 4)
        {
            Curvature = 0.3,
        };
        var mosaic = new CaptureAnnotation(CaptureTool.Mosaic, new(0.0, 0.0), new(0.2, 0.2), 0, 12);
        var restore = new CaptureAnnotation(CaptureTool.Eraser, new(0.45, 0.45), new(0.55, 0.55), 0, 30)
        {
            EraserMode = EraserMode.RestoreMask,
            Points = [new(0.5, 0.5)],
        };

        // Highlighter is routed under foreground even if added after arrow
        var rendered = CaptureAnnotationRenderer.Render(source, width, height, [arrow, ellipse, highlighter, mosaic, restore]);

        // Highlighter blends uniformly without double-darkening at middle vertex (x=120, y=36)
        var hlLeft = PixelAt(rendered, width, 80, 36);
        var hlVertex = PixelAt(rendered, width, 120, 36);
        Assert.Equal(hlLeft, hlVertex);
        Assert.True(hlLeft.R > 240 && hlLeft.B < 240);

        // Ellipse top border at x=120, y=74 (0.4 * 180 = 72, stroke 5 -> 72..77)
        var ellipseTop = PixelAt(rendered, width, 120, 74);
        Assert.Equal((byte)0x59, ellipseTop.B);
        Assert.Equal((byte)0xC7, ellipseTop.G);
        Assert.Equal((byte)0x34, ellipseTop.R);

        // Center (120, 90) was erased by RestoreMask back to original 240,240,240
        var restoredCenter = PixelAt(rendered, width, 120, 90);
        Assert.Equal((byte)240, restoredCenter.R);
        Assert.Equal((byte)240, restoredCenter.G);
        Assert.Equal((byte)240, restoredCenter.B);
    }

    [Fact]
    public void RequiresTextRasterizationDistinguishesVectorShapesFromTextAndBadges()
    {
        var plainLine = new CaptureAnnotation(CaptureTool.Line, new(0.1, 0.1), new(0.9, 0.9), 0xFF3B30u, 4);
        var plainRect = new CaptureAnnotation(CaptureTool.Rectangle, new(0.1, 0.1), new(0.9, 0.9), 0xFF3B30u, 4);
        var numberedLine = plainLine with { SequenceNumber = 1 };
        var stamp = new CaptureAnnotation(CaptureTool.StepStamp, new(0.5, 0.5), new(0.5, 0.5), 0xFF3B30u, 4, SequenceNumber: 1);
        var text = new CaptureAnnotation(CaptureTool.Text, new(0.2, 0.2), new(0.4, 0.3), 0xFF3B30u, 18, "Hello");

        Assert.False(CaptureAnnotationRenderer.RequiresTextRasterization(plainLine));
        Assert.False(CaptureAnnotationRenderer.RequiresTextRasterization(plainRect));
        Assert.True(CaptureAnnotationRenderer.RequiresTextRasterization(numberedLine));
        Assert.True(CaptureAnnotationRenderer.RequiresTextRasterization(stamp));
        Assert.True(CaptureAnnotationRenderer.RequiresTextRasterization(text));
    }
}
