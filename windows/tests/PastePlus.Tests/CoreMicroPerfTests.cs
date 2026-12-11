using PastePlus.Core.Presentation;
using PastePlus.Core.Recording;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

/// <summary>v0.23 核心微优化回归测试：自动运镜单调指针、空间索引同面积 tie-break、标签归一化零分配与长截图降采样等价性。</summary>
public sealed class CoreMicroPerfTests
{
    [Fact]
    public void AutoZoomMonotonicCursorPositionMatchesBinarySearchBitExact()
    {
        var samples = new List<RecordingCursorSample>
        {
            new(0.20, 0.15, 0.20),
            new(0.50, 0.25, 0.30),
            new(0.50, 0.28, 0.33), // 重复时间戳
            new(0.95, 1.20, 0.40), // 超出选区
            new(1.30, 0.60, 0.55),
            new(1.85, 0.72, 0.68),
            new(2.40, -0.05, 0.70), // 超出选区
            new(2.75, 0.45, 0.50),
            new(3.60, 0.80, 0.75),
        };

        var cursorIndex = 0;
        const int fps = 60;
        const double duration = 4.2;
        var frameCount = (int)Math.Ceiling(duration * fps) + 2;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var time = Math.Min(frame / (double)fps, duration);
            var expected = RecordingAutoZoom.CursorPosition(samples, time);
            var actual = RecordingAutoZoom.MonotonicCursorPosition(samples, ref cursorIndex, time);
            Assert.Equal(expected.HasValue, actual.HasValue);
            if (expected is { } e && actual is { } a)
            {
                Assert.Equal(BitConverter.DoubleToInt64Bits(e.X), BitConverter.DoubleToInt64Bits(a.X));
                Assert.Equal(BitConverter.DoubleToInt64Bits(e.Y), BitConverter.DoubleToInt64Bits(a.Y));
            }
        }

        // 边界防护：空列表与越界初始索引不抛异常。
        var emptyIndex = 0;
        Assert.Null(RecordingAutoZoom.MonotonicCursorPosition([], ref emptyIndex, 1.0));
        var negativeIndex = -3;
        Assert.Equal(RecordingAutoZoom.CursorPosition(samples, 0.10), RecordingAutoZoom.MonotonicCursorPosition(samples, ref negativeIndex, 0.10));
        var pastEndIndex = samples.Count + 5;
        Assert.Equal(RecordingAutoZoom.CursorPosition(samples, 5.0), RecordingAutoZoom.MonotonicCursorPosition(samples, ref pastEndIndex, 5.0));

        // 端到端运镜轨迹：含指针持续移动跟随与重复时间戳。
        var telemetry = new RecordingTelemetry(
            samples,
            [
                new(0.40, RecordingInputKind.MouseDown, 0.25, 0.30, RecordingMouseButton.Left),
                new(0.45, RecordingInputKind.MouseUp, 0.25, 0.30, RecordingMouseButton.Left),
                new(1.50, RecordingInputKind.MouseDown, 0.65, 0.60, RecordingMouseButton.Left),
                new(1.55, RecordingInputKind.MouseUp, 0.65, 0.60, RecordingMouseButton.Left),
            ],
            duration,
            1280,
            720);
        var plan = RecordingAutoZoom.Plan(telemetry, RecordingZoomIntensity.Standard, fps);
        Assert.False(plan.IsIdentity);
        Assert.Equal((int)Math.Ceiling(duration * fps) + 1, plan.Track.Keyframes.Count);
        Assert.All(plan.Track.Keyframes, kf =>
        {
            Assert.True(double.IsFinite(kf.Scale) && kf.Scale >= 1.0);
            Assert.True(double.IsFinite(kf.CenterX) && double.IsFinite(kf.CenterY));
        });
    }

    [Fact]
    public void SpatialIndexPrefersLeafRoleOverContainerOnSameAreaAndDepth()
    {
        var windowBounds = new CaptureRegion(0, 0, 1200, 800);
        var sharedRect = new CaptureRegion(200, 200, 120, 40);
        var index = new CaptureSpatialIndex();

        // 刻意按低优先级到高优先级插入，验证排序由 RoleRank 决定而非插入顺序。
        index.AddRange(1,
        [
            new CachedCaptureElement(sharedRect, CaptureElementKind.LeafText, Depth: 3, IsTerminalLeaf: true),
            new CachedCaptureElement(sharedRect, CaptureElementKind.Container, Depth: 3),
            new CachedCaptureElement(sharedRect, CaptureElementKind.Other, Depth: 3),
            new CachedCaptureElement(sharedRect, CaptureElementKind.Preferred, Depth: 3, IsTerminalLeaf: true),
        ]);

        var result = index.LookupWindow(1, windowBounds, 240, 220);
        Assert.Equal(
            [CaptureElementKind.Preferred, CaptureElementKind.Other, CaptureElementKind.Container, CaptureElementKind.LeafText],
            result.Candidates.Select(c => c.Kind));
        Assert.Equal(sharedRect, result.Preferred);

        // 更深层级依然优先于浅层级（Depth 优先于 RoleRank）。
        var deeperContainer = new CaptureRegion(500, 200, 120, 40);
        index.AddRange(1,
        [
            new CachedCaptureElement(deeperContainer, CaptureElementKind.Preferred, Depth: 2, IsTerminalLeaf: true),
            new CachedCaptureElement(deeperContainer, CaptureElementKind.Container, Depth: 4),
        ]);
        var depthResult = index.LookupWindow(1, windowBounds, 540, 220);
        Assert.Equal([4, 2], depthResult.Candidates.Select(c => c.Depth));
    }

    [Fact]
    public void SpatialIndexPrefersSmallerPerimeterOnSameAreaDepthAndRole()
    {
        var windowBounds = new CaptureRegion(0, 0, 1200, 800);
        var wideFlat = new CaptureRegion(160, 190, 80, 20);     // 面积 1600，半周长 100
        var mediumRect = new CaptureRegion(175, 184, 50, 32);   // 面积 1600，半周长 82
        var compactSquare = new CaptureRegion(180, 180, 40, 40); // 面积 1600，半周长 80

        var index = new CaptureSpatialIndex();
        index.AddRange(1,
        [
            new CachedCaptureElement(wideFlat, CaptureElementKind.Preferred, Depth: 3, IsTerminalLeaf: true),
            new CachedCaptureElement(mediumRect, CaptureElementKind.Preferred, Depth: 3, IsTerminalLeaf: true),
            new CachedCaptureElement(compactSquare, CaptureElementKind.Preferred, Depth: 3, IsTerminalLeaf: true),
        ]);

        var result = index.LookupWindow(1, windowBounds, 200, 200);
        Assert.Equal([compactSquare, mediumRect, wideFlat], result.Candidates.Select(c => c.Bounds));
        Assert.Equal(compactSquare, result.Preferred);
    }

    [Fact]
    public void HistoryTabSettingsNormalizeReturnsSameReferenceWithZeroAllocations()
    {
        var defaults = HistoryTabSettings.Default;
        var custom = HistoryTabSettings.Create(
            order: [HistoryTab.Todos, HistoryTab.All, HistoryTab.Favorites, HistoryTab.Image, HistoryTab.Text, HistoryTab.Link, HistoryTab.QrCodes],
            hidden: [HistoryTab.Link, HistoryTab.QrCodes]);

        // 预热 JIT，确保后续测量只反映方法自身分配。
        Assert.Same(defaults, defaults.Normalize());
        Assert.Same(custom, custom.Normalize());

        var beforeDefault = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 64; i++)
        {
            var normalized = defaults.Normalize();
            if (!ReferenceEquals(defaults, normalized))
                Assert.Fail("Normalized default instance must return the original reference.");
        }
        var defaultAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeDefault;
        Assert.Equal(0, defaultAllocated);

        var beforeCustom = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 64; i++)
        {
            var normalized = custom.Normalize();
            if (!ReferenceEquals(custom, normalized))
                Assert.Fail("Normalized custom instance must return the original reference.");
        }
        var customAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeCustom;
        Assert.Equal(0, customAllocated);

        // 无隐藏项时 VisibleTabs 与 Order 保持一致且不破坏其他行为。
        Assert.Equal(defaults.Order, defaults.VisibleTabs);
        var unhidden = custom.SetVisible(HistoryTab.Link, true).SetVisible(HistoryTab.QrCodes, true);
        Assert.Empty(unhidden.Hidden);
        Assert.Equal(unhidden.Order, unhidden.VisibleTabs);
        Assert.Same(unhidden, unhidden.Normalize());
    }

    [Fact]
    public void ScrollingCaptureDownsamplingFeaturesAndPreviewMatchReferenceBitExact()
    {
        var cases = new[]
        {
            (Width: 333, Height: 77, TargetWidth: ScrollingCapturePolicy.FeatureDownsampleWidth),
            (Width: 96, Height: 40, TargetWidth: 96),
            (Width: 37, Height: 25, TargetWidth: 96),
            (Width: 500, Height: 18, TargetWidth: 300), // 超过 stackalloc 阈值（256）
            (Width: 5, Height: 12, TargetWidth: 96),    // 宽度小于 FeatureBandCount（8）
        };

        var rng = new Random(2026);
        foreach (var (width, height, targetWidth) in cases)
        {
            var source = new byte[width * height * 4];
            rng.NextBytes(source);

            var actual = ScrollingPixels.Registration(source, width, height, targetWidth);
            var expected = ReferenceRegistration(source, width, height, targetWidth);
            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.Equal(expected.Bgra, actual.Bgra);

            var actualFeatures = ScrollingRowFeatures.Make(actual);
            var expectedFeatures = ReferenceRowFeatures(actual);
            Assert.Equal(expectedFeatures.Height, actualFeatures.Height);
            Assert.Equal(expectedFeatures.Bands, actualFeatures.Bands);
            Assert.Equal(expectedFeatures.Values, actualFeatures.Values);
            Assert.Equal(expectedFeatures.Weights, actualFeatures.Weights);
        }

        // 退化尺寸不越界。
        var empty = ScrollingPixels.Registration(ReadOnlySpan<byte>.Empty, 0, 10);
        Assert.Equal(0, empty.Width);
        Assert.Empty(empty.Bgra);

        // 多段拼接 + 固定底栏：验证 StationaryBottomRowCount 与 Preview 逐像素等价。
        const int pageWidth = 180;
        const int viewHeight = 240;
        const int footerHeight = 28;
        var page = MakePatternedPage(pageWidth, 900);
        var session = new ScrollingCaptureSession(pageWidth, viewHeight);
        foreach (var offset in new[] { 0, 45, 95, 148, 210 })
            session.Accept(MakeFrameWithFooter(page, pageWidth, viewHeight, footerHeight, offset));

        var composed = session.Compose(out var composedHeight);
        var (previewPixels, previewWidth, previewHeight) = session.Preview(120, 160);
        var expectedPreview = ReferencePreview(composed, pageWidth, composedHeight, 120, 160);
        Assert.Equal(expectedPreview.Width, previewWidth);
        Assert.Equal(expectedPreview.Height, previewHeight);
        Assert.Equal(expectedPreview.Pixels, previewPixels);

        // 固定底栏检测：有纹理返回正确行数，纯空白返回 0。
        var prevReg = ScrollingPixels.Registration(MakeFrameWithFooter(page, pageWidth, viewHeight, footerHeight, 0), pageWidth, viewHeight);
        var nextReg = ScrollingPixels.Registration(MakeFrameWithFooter(page, pageWidth, viewHeight, footerHeight, 60), pageWidth, viewHeight);
        Assert.Equal(footerHeight, ScrollingOverlap.StationaryBottomRowCount(prevReg, nextReg));

        var blankPrev = new ScrollingPixels(40, 60, Enumerable.Repeat((byte)240, 40 * 60 * 4).ToArray());
        var blankNext = new ScrollingPixels(40, 60, Enumerable.Repeat((byte)240, 40 * 60 * 4).ToArray());
        Assert.Equal(0, ScrollingOverlap.StationaryBottomRowCount(blankPrev, blankNext));

        // 零宽度/零高度退化输入不除零、不抛异常。
        var zeroWidth = new ScrollingPixels(0, 20, Array.Empty<byte>());
        Assert.Equal(0, ScrollingOverlap.StationaryBottomRowCount(zeroWidth, zeroWidth));

        // 极小图（1×1 / 2×2）、bands > 32、宽预览（> 256）边界验证。
        foreach (var (w, h) in new[] { (1, 1), (2, 2) })
        {
            var tinyPixels = new byte[w * h * 4];
            rng.NextBytes(tinyPixels);
            var tinyReg = ScrollingPixels.Registration(tinyPixels, w, h);
            var actualTiny = ScrollingRowFeatures.Make(tinyReg, bands: 40);
            var expectedTiny = ReferenceRowFeatures(tinyReg, bands: 40);
            Assert.Equal(expectedTiny.Values, actualTiny.Values);
            Assert.Equal(expectedTiny.Weights, actualTiny.Weights);
        }

        var wideSession = new ScrollingCaptureSession(320, 120);
        var widePage = MakePatternedPage(320, 320);
        wideSession.Accept(MakeFrameWithFooter(widePage, 320, 120, 0, 0));
        var wideComposed = wideSession.Compose(out var wideHeight);
        var (widePrevPx, widePrevW, widePrevH) = wideSession.Preview(300, 200);
        var expectedWidePrev = ReferencePreview(wideComposed, 320, wideHeight, 300, 200);
        Assert.Equal(expectedWidePrev.Width, widePrevW);
        Assert.Equal(expectedWidePrev.Height, widePrevH);
        Assert.Equal(expectedWidePrev.Pixels, widePrevPx);
    }

    [Fact]
    public void MonotonicCursorPositionRecoversFromOutOfOrderIndexAndCaptureIndexHandlesLargeTieBuckets()
    {
        var samples = new List<RecordingCursorSample>
        {
            new(0.0, 0.1, 0.2),
            new(0.5, 0.4, 0.5),
            new(1.0, 0.8, 0.9),
        };

        // 传入越界或滞后于目标时间的游标索引时应自动回退并与二分查找严格等价。
        var index = samples.Count;
        var atEarly = RecordingAutoZoom.MonotonicCursorPosition(samples, ref index, 0.25);
        var expectedEarly = RecordingAutoZoom.CursorPosition(samples, 0.25);
        Assert.Equal(expectedEarly, atEarly);

        index = 2;
        var atZero = RecordingAutoZoom.MonotonicCursorPosition(samples, ref index, 0.0);
        Assert.Equal(RecordingAutoZoom.CursorPosition(samples, 0.0), atZero);

        // 超过 16 个四键相同的候选框（不同位置但同面积/同周长/同深度/同角色，验证 CaptureSpatialIndex 动态排序稳定性）。
        var windowBounds = new CaptureRegion(0, 0, 800, 600);
        var index2d = new CaptureSpatialIndex();
        var many = new List<CachedCaptureElement>();
        for (var i = 0; i < 24; i++)
        {
            many.Add(new CachedCaptureElement(
                new CaptureRegion(100 + i, 100 + i, 200, 200),
                CaptureElementKind.Preferred,
                Depth: 3,
                IsTerminalLeaf: true));
        }
        index2d.AddRange(1, many);
        var result = index2d.LookupWindow(1, windowBounds, 150, 150);
        Assert.Equal(24, result.Candidates.Count);
        Assert.NotNull(result.Preferred);
    }

    private static ScrollingPixels ReferenceRegistration(ReadOnlySpan<byte> bgra, int width, int height, int targetWidth)
    {
        var w = Math.Min(width, targetWidth);
        var result = new byte[w * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = y * width * 4;
            for (var x = 0; x < w; x++)
            {
                var source = row + Math.Min(width - 1, x * width / w) * 4;
                var target = (y * w + x) * 4;
                result[target] = bgra[source];
                result[target + 1] = bgra[source + 1];
                result[target + 2] = bgra[source + 2];
                result[target + 3] = 255;
            }
        }
        return new(w, height, result);
    }

    private static (int Height, int Bands, double[] Values, double[] Weights) ReferenceRowFeatures(ScrollingPixels buffer, int bands = ScrollingCapturePolicy.FeatureBandCount)
    {
        var h = buffer.Height;
        var w = buffer.Width;
        var bandCount = Math.Max(2, bands);
        var values = new double[h * bandCount];
        var weights = new double[h];
        var bandWidth = Math.Max(1, w / bandCount);
        var pixels = buffer.Bgra;
        for (var y = 0; y < h; y++)
        {
            var rowBase = y * w * 4;
            double rowSum = 0, rowSumSquares = 0, rowCount = 0;
            for (var band = 0; band < bandCount; band++)
            {
                var x0 = band * bandWidth;
                var x1 = band == bandCount - 1 ? w : Math.Min(w, x0 + bandWidth);
                double sum = 0, n = 0;
                var step = Math.Max(1, (x1 - x0) / 8);
                for (var x = x0; x < x1; x += step)
                {
                    var i = rowBase + x * 4;
                    var luminance = 0.299 * pixels[i + 2] + 0.587 * pixels[i + 1] + 0.114 * pixels[i];
                    sum += luminance;
                    n++;
                    rowSum += luminance;
                    rowSumSquares += luminance * luminance;
                    rowCount++;
                }
                values[y * bandCount + band] = n > 0 ? sum / n : 0;
            }
            if (rowCount > 1)
            {
                var mean = rowSum / rowCount;
                weights[y] = Math.Min(1, Math.Max(0, rowSumSquares / rowCount - mean * mean) / 400);
            }
        }
        return (h, bandCount, values, weights);
    }

    private static (byte[] Pixels, int Width, int Height) ReferencePreview(byte[] composed, int sourceWidth, int sourceHeight, int maximumWidth, int maximumHeight)
    {
        var scale = Math.Min(1, Math.Min(maximumWidth / (double)sourceWidth, maximumHeight / (double)Math.Max(1, sourceHeight)));
        var width = Math.Max(1, (int)(sourceWidth * scale));
        var height = Math.Max(1, (int)(sourceHeight * scale));
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
        {
            var sourceRow = Math.Clamp(row * sourceHeight / height, 0, sourceHeight - 1);
            for (var column = 0; column < width; column++)
            {
                var src = (sourceRow * sourceWidth + column * sourceWidth / width) * 4;
                var dst = (row * width + column) * 4;
                pixels[dst] = composed[src];
                pixels[dst + 1] = composed[src + 1];
                pixels[dst + 2] = composed[src + 2];
                pixels[dst + 3] = 255;
            }
        }
        return (pixels, width, height);
    }

    private static byte[] MakePatternedPage(int width, int height)
    {
        var random = new Random(77);
        var page = new byte[width * height * 4];
        var y = 0;
        while (y < height)
        {
            var rows = 10 + random.Next(24);
            var bg = (byte)(215 + random.Next(35));
            var start = random.Next(4, 36);
            var len = random.Next(32, width - start);
            var inkB = (byte)random.Next(15, 110);
            var inkG = (byte)random.Next(15, 110);
            var inkR = (byte)random.Next(15, 110);
            var phase = random.Next(500);
            for (var row = 0; row < rows && y < height; row++, y++)
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                var isInk = row > 1 && row < rows - 1 && x >= start && x < start + len && (x * 5 + phase + row * 3) % 9 > 2;
                page[o] = isInk ? inkB : bg;
                page[o + 1] = isInk ? inkG : bg;
                page[o + 2] = isInk ? inkR : bg;
                page[o + 3] = 255;
            }
        }
        return page;
    }

    private static byte[] MakeFrameWithFooter(byte[] page, int width, int viewHeight, int footerHeight, int offset)
    {
        var frame = new byte[width * viewHeight * 4];
        Buffer.BlockCopy(page, offset * width * 4, frame, 0, frame.Length);
        for (var y = viewHeight - footerHeight; y < viewHeight; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            var badge = x % 24 < 10 && y > viewHeight - footerHeight + 6 && y < viewHeight - 6;
            frame[i] = (byte)(badge ? 240 : 28);
            frame[i + 1] = (byte)(badge ? 130 : 30);
            frame[i + 2] = (byte)(badge ? 30 : 34);
            frame[i + 3] = 255;
        }
        return frame;
    }
}
