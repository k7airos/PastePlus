using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class CaptureExportLayoutTests
{
    [Fact]
    public void InteriorAnnotationsRequireZeroPadding()
    {
        var annotations = new[]
        {
            new CaptureAnnotation(CaptureTool.Rectangle, new(0.11, 0.31), new(0.32, 0.72), 0xFF3B30, 3),
            new CaptureAnnotation(CaptureTool.Rectangle, new(0.28, 0.25), new(0.45, 0.49), 0xFF3B30, 3),
            new CaptureAnnotation(CaptureTool.Rectangle, new(0.48, 0.25), new(0.73, 0.56), 0xFF3B30, 3),
            new CaptureAnnotation(CaptureTool.Rectangle, new(0.48, 0.66), new(0.65, 0.81), 0xFF3B30, 3),
        };

        var padding = CaptureExportLayout.ComputePadding(annotations, 913, 430);
        Assert.False(padding.HasAny);
        Assert.Equal(default, padding);
    }

    [Fact]
    public void EdgeStepStampsAndBadgesExpandRequiredSides()
    {
        var topLeftStamp = new CaptureAnnotation(CaptureTool.StepStamp, new(0.0, 0.0), new(0.0, 0.0), 0xFF3B30, 4, SequenceNumber: 1);
        var bottomRightStamp = new CaptureAnnotation(CaptureTool.StepStamp, new(1.0, 1.0), new(1.0, 1.0), 0xFF3B30, 6, SequenceNumber: 2);
        var leftEdgeNumberedRect = new CaptureAnnotation(CaptureTool.Rectangle, new(0.0, 0.5), new(0.4, 0.8), 0xFF3B30, 3, SequenceNumber: 3);

        var padding = CaptureExportLayout.ComputePadding([topLeftStamp, bottomRightStamp, leftEdgeNumberedRect], 400, 300);

        Assert.True(padding.HasAny);
        Assert.True(padding.Left >= (int)Math.Ceiling(topLeftStamp.StepStampRadius() + 2));
        Assert.True(padding.Top >= (int)Math.Ceiling(topLeftStamp.StepStampRadius() + 2));
        Assert.True(padding.Right >= (int)Math.Ceiling(bottomRightStamp.StepStampRadius() + 2));
        Assert.True(padding.Bottom >= (int)Math.Ceiling(bottomRightStamp.StepStampRadius() + 2));
    }

    [Fact]
    public void CurvedArrowHighlighterWavyLineAndMosaicPaddingBehavior()
    {
        var curvedArrow = new CaptureAnnotation(CaptureTool.Arrow, new(0.2, 0.02), new(0.8, 0.02), 0xFF3B30, 4)
        {
            Curvature = 0.3,
        };
        var arrowPadding = CaptureExportLayout.ComputePadding([curvedArrow], 500, 200);
        Assert.True(arrowPadding.Top > 0);
        Assert.Equal(0, arrowPadding.Left);

        var freehandHighlighter = new CaptureAnnotation(CaptureTool.Highlighter, new(0.99, 0.5), new(0.99, 0.6), 0xFFD60A, 18)
        {
            HighlighterStyle = HighlighterStyle.Freehand,
            Points = [new(0.995, 0.5), new(0.998, 0.6)],
        };
        var highlighterPadding = CaptureExportLayout.ComputePadding([freehandHighlighter], 400, 300);
        Assert.True(highlighterPadding.Right >= 9);

        var wavyPen = new CaptureAnnotation(CaptureTool.Pen, new(0.0, 0.99), new(0.2, 0.99), 0xFF3B30, 10)
        {
            LineStyle = "wavy",
            Points = [new(0.0, 0.99), new(0.2, 0.99)],
        };
        var wavyLine = new CaptureAnnotation(CaptureTool.Line, new(0.0, 0.01), new(0.2, 0.01), 0xFF3B30, 10)
        {
            LineStyle = "wavy",
        };
        var wavyPadding = CaptureExportLayout.ComputePadding([wavyPen, wavyLine], 400, 300);
        Assert.True(wavyPadding.Left >= 19);
        Assert.True(wavyPadding.Top >= 15);
        Assert.True(wavyPadding.Bottom >= 15);

        var mosaic = new CaptureAnnotation(CaptureTool.Mosaic, new(0.0, 0.0), new(1.0, 1.0), 0, 20);
        var eraser = new CaptureAnnotation(CaptureTool.Eraser, new(0.0, 0.0), new(1.0, 1.0), 0, 48)
        {
            EraserMode = EraserMode.RestoreMask,
            Points = [new(0.0, 0.0), new(1.0, 1.0)],
        };
        Assert.Equal(default, CaptureExportLayout.ComputePadding([mosaic, eraser], 400, 300));
    }

    [Fact]
    public void PaddingIsClampedToMaxSidePadding()
    {
        var hugeStamp = new CaptureAnnotation(CaptureTool.StepStamp, new(0.0, 0.0), new(0.0, 0.0), 0xFF3B30, 1000, SequenceNumber: 1);
        var padding = CaptureExportLayout.ComputePadding([hugeStamp], 400, 300);
        Assert.Equal(CaptureExportLayout.MaxSidePadding, padding.Left);
        Assert.Equal(CaptureExportLayout.MaxSidePadding, padding.Top);
    }

    [Fact]
    public void CropBgraPixelsSupportsFullInnerAndClampedBoundaries()
    {
        const int width = 6, height = 5;
        var source = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = (y * width + x) * 4;
            source[offset] = (byte)(x * 10 + y);
            source[offset + 1] = (byte)(y * 20);
            source[offset + 2] = (byte)(x * 30);
            source[offset + 3] = 255;
        }

        // Exact full copy
        var full = CaptureExportLayout.CropBgraPixels(source, width, height, 0, 0, width, height);
        Assert.Equal(source, full);

        // Inner crop
        var inner = CaptureExportLayout.CropBgraPixels(source, width, height, 2, 1, 3, 2);
        Assert.Equal(3 * 2 * 4, inner.Length);
        Assert.Equal((byte)(2 * 10 + 1), inner[0]);
        Assert.Equal((byte)(4 * 10 + 2), inner[(1 * 3 + 2) * 4]);

        // Slightly larger target than source (simulating 1px RenderTargetBitmap rounding) clamps border pixels
        var padded = CaptureExportLayout.CropBgraPixels(source, width, height, 0, 0, width + 1, height + 1);
        Assert.Equal((width + 1) * (height + 1) * 4, padded.Length);
        Assert.Equal(source[((height - 1) * width + (width - 1)) * 4], padded[(height * (width + 1) + width) * 4]);
    }

    [Fact]
    public void OrderAnnotationsForRenderPlacesHighlightersUnderSegmentAndFlushesAtRestoreMask()
    {
        var line1 = new CaptureAnnotation(CaptureTool.Line, new(0.1, 0.1), new(0.5, 0.1), 0xFF0000, 3);
        var hl1 = new CaptureAnnotation(CaptureTool.Highlighter, new(0.1, 0.2), new(0.5, 0.3), 0xFFD60A, 18);
        var restore = new CaptureAnnotation(CaptureTool.Eraser, new(0.2, 0.2), new(0.3, 0.3), 0, 20)
        {
            EraserMode = EraserMode.RestoreMask,
            Points = [new(0.2, 0.2)],
        };
        var rect2 = new CaptureAnnotation(CaptureTool.Rectangle, new(0.2, 0.4), new(0.6, 0.8), 0x00FF00, 3);
        var hl2 = new CaptureAnnotation(CaptureTool.Highlighter, new(0.2, 0.5), new(0.6, 0.6), 0xFFD60A, 18);

        var ordered = CaptureExportLayout.OrderAnnotationsForRender([line1, hl1, restore, rect2, hl2]);

        Assert.Equal([hl1, line1, restore, hl2, rect2], ordered);
    }

    [Fact]
    public void ResampleBgraPixelsScalesCleanlyAndPreservesExactMatch()
    {
        var source = new byte[4 * 4 * 4];
        for (var i = 0; i < source.Length; i += 4)
        {
            source[i] = 10;
            source[i + 1] = 120;
            source[i + 2] = 220;
            source[i + 3] = 255;
        }

        var identity = CaptureExportLayout.ResampleBgraPixels(source, 4, 4, 4, 4);
        Assert.Same(source, identity);

        var upscaled = CaptureExportLayout.ResampleBgraPixels(source, 4, 4, 8, 6);
        Assert.Equal(8 * 6 * 4, upscaled.Length);
        Assert.Equal((byte)10, upscaled[0]);
        Assert.Equal((byte)120, upscaled[1]);
        Assert.Equal((byte)220, upscaled[2]);
        Assert.Equal((byte)255, upscaled[3]);
    }
}
