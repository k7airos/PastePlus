namespace PastePlus.Core.Presentation;

/// <summary>单块显示器的虚拟桌面物理坐标、DPI 缩放与对应的冻结帧尺寸。</summary>
public readonly record struct MonitorSurface(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    double Scale,
    int FrameWidth = -1,
    int FrameHeight = -1)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public double EffectiveScale => double.IsFinite(Scale) && Scale > 0 ? Scale : 1.0;
    public int EffectiveFrameWidth => FrameWidth > 0 ? FrameWidth : Width;
    public int EffectiveFrameHeight => FrameHeight > 0 ? FrameHeight : Height;
}

/// <summary>跨屏选区在单块显示器上的裁剪切片与目标合成矩形。</summary>
public readonly record struct MonitorSlice(
    int MonitorIndex,
    CaptureRegion VirtualIntersection,
    CaptureRegion SourceRect,
    CaptureRegion DestRect,
    double Scale);

/// <summary>虚拟桌面选区映射到单块显示器上的 DIP 矩形与跨屏裁切边界标志。</summary>
public readonly record struct LocalMonitorSelection(
    bool Intersects,
    double DipX,
    double DipY,
    double DipWidth,
    double DipHeight,
    bool ClipsLeft,
    bool ClipsTop,
    bool ClipsRight,
    bool ClipsBottom);

/// <summary>跨屏选区的执行计划：单屏时直接走零拷贝快路径，多屏时列出所有参与合成的切片。</summary>
public sealed record MultiMonitorSelectionPlan(
    CaptureRegion VirtualSelection,
    bool IsSingleMonitor,
    int PrimaryMonitorIndex,
    IReadOnlyList<MonitorSlice> Slices,
    int CompositeWidth,
    int CompositeHeight)
{
    public bool IsValid => Slices.Count > 0 && CompositeWidth >= 2 && CompositeHeight >= 2;
}

/// <summary>多显示器虚拟桌面选区计算、各屏 DIP 投影与跨屏切片合成（纯 Core，可在 macOS 上测试）。</summary>
public static class MultiMonitorRegion
{
    public const long MaxCompositePixels = 80_000_000;

    public static (int X, int Y, int Width, int Height) VirtualBounds(IReadOnlyList<MonitorSurface> monitors)
    {
        if (monitors is null || monitors.Count == 0) return (0, 0, 0, 0);
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;
        foreach (var monitor in monitors)
        {
            if (monitor.Width <= 0 || monitor.Height <= 0) continue;
            if (monitor.X < minX) minX = monitor.X;
            if (monitor.Y < minY) minY = monitor.Y;
            if (monitor.Right > maxX) maxX = monitor.Right;
            if (monitor.Bottom > maxY) maxY = monitor.Bottom;
        }
        if (minX >= maxX || minY >= maxY) return (0, 0, 0, 0);
        return (minX, minY, maxX - minX, maxY - minY);
    }

    public static CaptureRegion FromDrag(int startX, int startY, int endX, int endY, IReadOnlyList<MonitorSurface> monitors)
    {
        var bounds = VirtualBounds(monitors);
        if (bounds.Width <= 0 || bounds.Height <= 0) return default;
        var left = Math.Clamp(Math.Min(startX, endX), bounds.X, bounds.X + bounds.Width);
        var top = Math.Clamp(Math.Min(startY, endY), bounds.Y, bounds.Y + bounds.Height);
        var right = Math.Clamp(Math.Max(startX, endX), bounds.X, bounds.X + bounds.Width);
        var bottom = Math.Clamp(Math.Max(startY, endY), bounds.Y, bounds.Y + bounds.Height);
        return new CaptureRegion(left, top, right - left, bottom - top);
    }

    public static MultiMonitorSelectionPlan Plan(
        IReadOnlyList<MonitorSurface> monitors,
        CaptureRegion virtualSelection,
        int? preferredMonitorIndex = null,
        double? targetScale = null)
    {
        if (monitors is null || monitors.Count == 0 || !virtualSelection.IsValid)
            return new MultiMonitorSelectionPlan(default, false, -1, Array.Empty<MonitorSlice>(), 0, 0);

        var selLeft = virtualSelection.X;
        var selTop = virtualSelection.Y;
        var selRight = virtualSelection.X + virtualSelection.Width;
        var selBottom = virtualSelection.Y + virtualSelection.Height;

        var rawSlices = new List<(MonitorSurface Monitor, CaptureRegion Intersection, CaptureRegion Source)>();
        foreach (var monitor in monitors)
        {
            if (monitor.Width <= 0 || monitor.Height <= 0) continue;
            var ix0 = Math.Max(selLeft, monitor.X);
            var iy0 = Math.Max(selTop, monitor.Y);
            var ix1 = Math.Min(selRight, monitor.Right);
            var iy1 = Math.Min(selBottom, monitor.Bottom);
            if (ix1 <= ix0 || iy1 <= iy0) continue;

            var intersection = new CaptureRegion(ix0, iy0, ix1 - ix0, iy1 - iy0);
            var source = MapToSourcePixels(monitor, intersection);
            if (source.Width <= 0 || source.Height <= 0) continue;
            rawSlices.Add((monitor, intersection, source));
        }

        if (rawSlices.Count == 0)
            return new MultiMonitorSelectionPlan(default, false, -1, Array.Empty<MonitorSlice>(), 0, 0);

        // 单屏快路径：只与一块屏相交时直接沿用该屏帧，零合成内存分配。
        if (rawSlices.Count == 1)
        {
            var only = rawSlices[0];
            if (!only.Intersection.IsValid)
                return new MultiMonitorSelectionPlan(default, false, -1, Array.Empty<MonitorSlice>(), 0, 0);
            var singleSlice = new MonitorSlice(
                only.Monitor.Index,
                only.Intersection,
                only.Source,
                new CaptureRegion(0, 0, only.Source.Width, only.Source.Height),
                only.Monitor.EffectiveScale);
            return new MultiMonitorSelectionPlan(
                only.Intersection,
                IsSingleMonitor: true,
                only.Monitor.Index,
                [singleSlice],
                only.Source.Width,
                only.Source.Height);
        }

        var useTargetScale = targetScale is { } normScale && double.IsFinite(normScale) && normScale > 0;
        var scaleFactor = useTargetScale ? targetScale!.Value : 1.0;

        var compositeWidth = useTargetScale
            ? Math.Max(2, (int)Math.Round(virtualSelection.Width * scaleFactor))
            : virtualSelection.Width;
        var compositeHeight = useTargetScale
            ? Math.Max(2, (int)Math.Round(virtualSelection.Height * scaleFactor))
            : virtualSelection.Height;

        var slices = new List<MonitorSlice>(rawSlices.Count);
        foreach (var (monitor, intersection, source) in rawSlices)
        {
            var relX = intersection.X - selLeft;
            var relY = intersection.Y - selTop;
            CaptureRegion dest;
            if (useTargetScale)
            {
                var dx0 = (int)Math.Round(relX * scaleFactor);
                var dy0 = (int)Math.Round(relY * scaleFactor);
                var dx1 = (int)Math.Round((relX + intersection.Width) * scaleFactor);
                var dy1 = (int)Math.Round((relY + intersection.Height) * scaleFactor);
                dest = new CaptureRegion(dx0, dy0, Math.Max(1, dx1 - dx0), Math.Max(1, dy1 - dy0));
            }
            else
            {
                dest = new CaptureRegion(relX, relY, intersection.Width, intersection.Height);
            }
            slices.Add(new MonitorSlice(monitor.Index, intersection, source, dest, monitor.EffectiveScale));
        }

        var primaryIndex = ResolvePrimaryMonitorIndex(slices, virtualSelection, preferredMonitorIndex);
        return new MultiMonitorSelectionPlan(
            virtualSelection,
            IsSingleMonitor: false,
            primaryIndex,
            slices,
            compositeWidth,
            compositeHeight);
    }

    public static LocalMonitorSelection ToLocalDipRect(CaptureRegion? virtualSelection, MonitorSurface monitor)
    {
        if (virtualSelection is not { IsValid: true } selection || monitor.Width <= 0 || monitor.Height <= 0)
            return new LocalMonitorSelection(false, 0, 0, 0, 0, false, false, false, false);

        var ix0 = Math.Max(selection.X, monitor.X);
        var iy0 = Math.Max(selection.Y, monitor.Y);
        var ix1 = Math.Min(selection.X + selection.Width, monitor.Right);
        var iy1 = Math.Min(selection.Y + selection.Height, monitor.Bottom);
        if (ix1 <= ix0 || iy1 <= iy0)
            return new LocalMonitorSelection(false, 0, 0, 0, 0, false, false, false, false);

        var scale = monitor.EffectiveScale;
        return new LocalMonitorSelection(
            Intersects: true,
            DipX: (ix0 - monitor.X) / scale,
            DipY: (iy0 - monitor.Y) / scale,
            DipWidth: (ix1 - ix0) / scale,
            DipHeight: (iy1 - iy0) / scale,
            ClipsLeft: selection.X < monitor.X,
            ClipsTop: selection.Y < monitor.Y,
            ClipsRight: selection.X + selection.Width > monitor.Right,
            ClipsBottom: selection.Y + selection.Height > monitor.Bottom);
    }

    public static int FindSizeOwnerMonitorIndex(IReadOnlyList<MonitorSurface> monitors, CaptureRegion virtualSelection, int? fallbackMonitorIndex = null)
    {
        if (monitors is null || monitors.Count == 0 || !virtualSelection.IsValid) return -1;
        var topLeftX = virtualSelection.X;
        var topLeftY = virtualSelection.Y;
        foreach (var monitor in monitors)
        {
            if (topLeftX >= monitor.X && topLeftX < monitor.Right && topLeftY >= monitor.Y && topLeftY < monitor.Bottom)
                return monitor.Index;
        }
        if (fallbackMonitorIndex is { } preferred)
        {
            foreach (var monitor in monitors)
            {
                if (monitor.Index != preferred) continue;
                if (Intersects(monitor, virtualSelection)) return monitor.Index;
            }
        }
        foreach (var monitor in monitors)
        {
            if (Intersects(monitor, virtualSelection)) return monitor.Index;
        }
        return -1;
    }

    public static byte[] Composite(
        MultiMonitorSelectionPlan plan,
        Func<int, byte[]> framePixelsProvider,
        Func<int, int> frameWidthProvider,
        Func<int, int> frameHeightProvider)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(framePixelsProvider);
        ArgumentNullException.ThrowIfNull(frameWidthProvider);
        ArgumentNullException.ThrowIfNull(frameHeightProvider);

        if (!plan.IsValid)
            throw new ArgumentException("Invalid multi-monitor selection plan.", nameof(plan));

        var totalPixels = (long)plan.CompositeWidth * plan.CompositeHeight;
        if (totalPixels <= 0 || totalPixels > MaxCompositePixels)
            throw new InvalidOperationException(L("截图过大，请减小跨屏选区范围", "Cross-monitor selection is too large. Reduce the selection size."));

        var output = new byte[checked((int)totalPixels * 4)];
        foreach (var slice in plan.Slices)
        {
            var srcPixels = framePixelsProvider(slice.MonitorIndex);
            var srcStrideWidth = frameWidthProvider(slice.MonitorIndex);
            var srcTotalHeight = frameHeightProvider(slice.MonitorIndex);
            if (srcPixels.Length < checked(srcStrideWidth * srcTotalHeight * 4)) continue;

            var src = slice.SourceRect;
            var dst = slice.DestRect;
            if (src.Width <= 0 || src.Height <= 0 || dst.Width <= 0 || dst.Height <= 0) continue;

            if (src.Width == dst.Width && src.Height == dst.Height)
            {
                var copyRows = Math.Min(src.Height, Math.Min(srcTotalHeight - src.Y, plan.CompositeHeight - dst.Y));
                var copyCols = Math.Min(src.Width, Math.Min(srcStrideWidth - src.X, plan.CompositeWidth - dst.X));
                if (copyRows <= 0 || copyCols <= 0) continue;
                var rowBytes = copyCols * 4;
                for (var row = 0; row < copyRows; row++)
                {
                    var srcOff = ((src.Y + row) * srcStrideWidth + src.X) * 4;
                    var dstOff = ((dst.Y + row) * plan.CompositeWidth + dst.X) * 4;
                    Buffer.BlockCopy(srcPixels, srcOff, output, dstOff, rowBytes);
                }
            }
            else
            {
                BlitBilinear(
                    srcPixels, srcStrideWidth, srcTotalHeight, src,
                    output, plan.CompositeWidth, plan.CompositeHeight, dst);
            }
        }
        return output;
    }

    private static void BlitBilinear(
        byte[] srcPixels, int srcStrideWidth, int srcTotalHeight, CaptureRegion src,
        byte[] dstPixels, int dstStrideWidth, int dstTotalHeight, CaptureRegion dst)
    {
        var maxSrcX = src.X + src.Width - 1;
        var maxSrcY = src.Y + src.Height - 1;
        var scaleX = src.Width / (double)dst.Width;
        var scaleY = src.Height / (double)dst.Height;

        var dstEndY = Math.Min(dst.Y + dst.Height, dstTotalHeight);
        var dstEndX = Math.Min(dst.X + dst.Width, dstStrideWidth);

        for (var dy = Math.Max(0, dst.Y); dy < dstEndY; dy++)
        {
            var fy = src.Y + (dy - dst.Y + 0.5) * scaleY - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(fy), src.Y, maxSrcY);
            var y1 = Math.Clamp(y0 + 1, src.Y, maxSrcY);
            var wy1 = Math.Clamp(fy - y0, 0.0, 1.0);
            var wy0 = 1.0 - wy1;
            var row0 = Math.Clamp(y0, 0, srcTotalHeight - 1) * srcStrideWidth;
            var row1 = Math.Clamp(y1, 0, srcTotalHeight - 1) * srcStrideWidth;
            var dstRow = dy * dstStrideWidth;

            for (var dx = Math.Max(0, dst.X); dx < dstEndX; dx++)
            {
                var fx = src.X + (dx - dst.X + 0.5) * scaleX - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(fx), src.X, maxSrcX);
                var x1 = Math.Clamp(x0 + 1, src.X, maxSrcX);
                var wx1 = Math.Clamp(fx - x0, 0.0, 1.0);
                var wx0 = 1.0 - wx1;

                var i00 = (row0 + Math.Clamp(x0, 0, srcStrideWidth - 1)) * 4;
                var i10 = (row0 + Math.Clamp(x1, 0, srcStrideWidth - 1)) * 4;
                var i01 = (row1 + Math.Clamp(x0, 0, srcStrideWidth - 1)) * 4;
                var i11 = (row1 + Math.Clamp(x1, 0, srcStrideWidth - 1)) * 4;

                var w00 = wx0 * wy0;
                var w10 = wx1 * wy0;
                var w01 = wx0 * wy1;
                var w11 = wx1 * wy1;

                var dstOff = (dstRow + dx) * 4;
                for (var c = 0; c < 4; c++)
                {
                    var value = srcPixels[i00 + c] * w00
                        + srcPixels[i10 + c] * w10
                        + srcPixels[i01 + c] * w01
                        + srcPixels[i11 + c] * w11;
                    dstPixels[dstOff + c] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                }
            }
        }
    }

    private static CaptureRegion MapToSourcePixels(MonitorSurface monitor, CaptureRegion intersection)
    {
        var frameW = monitor.EffectiveFrameWidth;
        var frameH = monitor.EffectiveFrameHeight;
        if (frameW == monitor.Width && frameH == monitor.Height)
        {
            return new CaptureRegion(
                intersection.X - monitor.X,
                intersection.Y - monitor.Y,
                intersection.Width,
                intersection.Height);
        }

        var scaleX = frameW / (double)monitor.Width;
        var scaleY = frameH / (double)monitor.Height;
        var sx0 = Math.Clamp((int)Math.Floor((intersection.X - monitor.X) * scaleX), 0, frameW);
        var sy0 = Math.Clamp((int)Math.Floor((intersection.Y - monitor.Y) * scaleY), 0, frameH);
        var sx1 = Math.Clamp((int)Math.Ceiling((intersection.X + intersection.Width - monitor.X) * scaleX), sx0, frameW);
        var sy1 = Math.Clamp((int)Math.Ceiling((intersection.Y + intersection.Height - monitor.Y) * scaleY), sy0, frameH);
        return new CaptureRegion(sx0, sy0, sx1 - sx0, sy1 - sy0);
    }

    private static bool Intersects(MonitorSurface monitor, CaptureRegion selection) =>
        selection.X < monitor.Right && selection.X + selection.Width > monitor.X
        && selection.Y < monitor.Bottom && selection.Y + selection.Height > monitor.Y;

    private static int ResolvePrimaryMonitorIndex(IReadOnlyList<MonitorSlice> slices, CaptureRegion virtualSelection, int? preferredMonitorIndex)
    {
        if (preferredMonitorIndex is { } preferred)
        {
            foreach (var slice in slices)
            {
                if (slice.MonitorIndex == preferred) return preferred;
            }
        }
        var bestIndex = slices[0].MonitorIndex;
        long bestArea = -1;
        foreach (var slice in slices)
        {
            if (virtualSelection.X >= slice.VirtualIntersection.X
                && virtualSelection.X < slice.VirtualIntersection.X + slice.VirtualIntersection.Width
                && virtualSelection.Y >= slice.VirtualIntersection.Y
                && virtualSelection.Y < slice.VirtualIntersection.Y + slice.VirtualIntersection.Height)
            {
                return slice.MonitorIndex;
            }
            var area = (long)slice.VirtualIntersection.Width * slice.VirtualIntersection.Height;
            if (area > bestArea)
            {
                bestArea = area;
                bestIndex = slice.MonitorIndex;
            }
        }
        return bestIndex;
    }
}
