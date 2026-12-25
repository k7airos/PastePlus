namespace PastePlus.Core.Presentation;

public readonly record struct CaptureExportPadding(int Left, int Top, int Right, int Bottom)
{
    public bool HasAny => Left > 0 || Top > 0 || Right > 0 || Bottom > 0;
}

/// <summary>
/// 导出带标注截图时按标注几何估算可能超出选区边界的像素余量，并负责将渲染结果精确裁回选区尺寸。
/// 避免 WinUI RenderTargetBitmap 因视觉子树超出容器而被缩小或裁切。
/// </summary>
public static class CaptureExportLayout
{
    public const int MaxSidePadding = 400;

    public static CaptureExportPadding ComputePadding(IReadOnlyList<CaptureAnnotation> annotations, int regionWidth, int regionHeight)
    {
        if (regionWidth <= 0 || regionHeight <= 0 || annotations.Count == 0)
            return default;

        var minX = 0.0;
        var minY = 0.0;
        var maxX = (double)regionWidth;
        var maxY = (double)regionHeight;

        void Include(double x, double y, double margin = 0)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(margin))
                return;
            var pad = Math.Max(0, margin);
            if (x - pad < minX) minX = x - pad;
            if (y - pad < minY) minY = y - pad;
            if (x + pad > maxX) maxX = x + pad;
            if (y + pad > maxY) maxY = y + pad;
        }

        void IncludeEndpoints(CaptureAnnotation annotation, double margin)
        {
            Include(annotation.Start.X * regionWidth, annotation.Start.Y * regionHeight, margin);
            Include(annotation.End.X * regionWidth, annotation.End.Y * regionHeight, margin);
        }

        foreach (var annotation in annotations)
        {
            switch (annotation.Tool)
            {
                case CaptureTool.StepStamp:
                    Include(annotation.Start.X * regionWidth, annotation.Start.Y * regionHeight, annotation.StepStampRadius() + 2);
                    break;

                case CaptureTool.Mosaic:
                case CaptureTool.Spotlight:
                case CaptureTool.Eraser:
                    break;

                case CaptureTool.Text:
                    IncludeEndpoints(annotation, 4);
                    break;

                case CaptureTool.Rectangle:
                case CaptureTool.Ellipse:
                    IncludeEndpoints(annotation, Math.Max(2, annotation.Size * 0.5 + 1));
                    break;

                case CaptureTool.Highlighter:
                    if (annotation.HighlighterStyle == HighlighterStyle.Rectangle)
                    {
                        IncludeEndpoints(annotation, 1);
                    }
                    else
                    {
                        var highlighterMargin = annotation.Size * 0.5 + 2;
                        foreach (var point in annotation.Points)
                            Include(point.X * regionWidth, point.Y * regionHeight, highlighterMargin);
                    }
                    break;

                case CaptureTool.Pen:
                {
                    var penMargin = annotation.Size * 0.5 + (annotation.LineStyle == "wavy" ? annotation.Size * 1.2 : 0) + 2;
                    foreach (var point in annotation.Points)
                        Include(point.X * regionWidth, point.Y * regionHeight, penMargin);
                    break;
                }

                case CaptureTool.Line:
                {
                    var lineMargin = annotation.Size * 0.5 + (annotation.LineStyle == "wavy" ? annotation.Size * 1.2 : 0) + 2;
                    IncludeEndpoints(annotation, lineMargin);
                    break;
                }

                case CaptureTool.Arrow:
                {
                    var arrowMargin = annotation.Size * 0.5 + 2;
                    IncludeEndpoints(annotation, arrowMargin);
                    CaptureAnnotation arrowForHead;
                    if (annotation.Curvature != 0)
                    {
                        var curve = annotation.CurvePoints();
                        foreach (var point in curve)
                            Include(point.X * regionWidth, point.Y * regionHeight, arrowMargin);
                        if (curve.Length >= 2)
                        {
                            var tangent = curve[^2];
                            var deltaX = (annotation.End.X - tangent.X) * regionWidth;
                            var deltaY = (annotation.End.Y - tangent.Y) * regionHeight;
                            var tangentLength = Math.Max(0.001, Math.Sqrt(deltaX * deltaX + deltaY * deltaY));
                            var chordX = (annotation.End.X - annotation.Start.X) * regionWidth;
                            var chordY = (annotation.End.Y - annotation.Start.Y) * regionHeight;
                            var chord = Math.Sqrt(chordX * chordX + chordY * chordY);
                            arrowForHead = annotation with
                            {
                                Start = new CapturePoint(
                                    annotation.End.X - deltaX / tangentLength * chord / regionWidth,
                                    annotation.End.Y - deltaY / tangentLength * chord / regionHeight),
                            };
                        }
                        else
                        {
                            arrowForHead = annotation;
                        }
                    }
                    else
                    {
                        arrowForHead = annotation;
                    }

                    if (arrowForHead.ArrowHead(regionWidth, regionHeight) is { } head)
                    {
                        Include(head.Left.X, head.Left.Y, 2);
                        Include(head.Right.X, head.Right.Y, 2);
                        Include(head.Shaft.X, head.Shaft.Y, 2);
                    }
                    break;
                }
            }

            if (annotation.Tool is not (CaptureTool.Text or CaptureTool.StepStamp) && annotation.SequenceNumber is not null)
            {
                var badge = CaptureSequenceBadge.For(annotation, regionWidth, regionHeight);
                Include(badge.CenterX, badge.CenterY, badge.Radius + 2);
            }
        }

        return new CaptureExportPadding(
            Left: ClampPadding(-minX),
            Top: ClampPadding(-minY),
            Right: ClampPadding(maxX - regionWidth),
            Bottom: ClampPadding(maxY - regionHeight));
    }

    private static int ClampPadding(double overhang) =>
        Math.Clamp((int)Math.Ceiling(Math.Max(0, overhang)), 0, MaxSidePadding);

    public static byte[] CropBgraPixels(byte[] source, int sourceWidth, int sourceHeight, int cropX, int cropY, int cropWidth, int cropHeight)
    {
        if (sourceWidth < 1 || sourceHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (cropWidth < 1 || cropHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(cropWidth));
        if (source.Length != checked(sourceWidth * sourceHeight * 4))
            throw new ArgumentException("像素缓冲区尺寸不匹配", nameof(source));

        var result = new byte[checked(cropWidth * cropHeight * 4)];
        if (cropX >= 0 && cropY >= 0
            && (long)cropX + cropWidth <= sourceWidth
            && (long)cropY + cropHeight <= sourceHeight)
        {
            var rowBytes = cropWidth * 4;
            for (var row = 0; row < cropHeight; row++)
            {
                var srcOffset = ((cropY + row) * sourceWidth + cropX) * 4;
                Buffer.BlockCopy(source, srcOffset, result, row * rowBytes, rowBytes);
            }
            return result;
        }

        for (var row = 0; row < cropHeight; row++)
        {
            var srcY = Math.Clamp(cropY + row, 0, sourceHeight - 1);
            var srcRowBase = srcY * sourceWidth;
            var dstRowBase = row * cropWidth;
            for (var column = 0; column < cropWidth; column++)
            {
                var srcX = Math.Clamp(cropX + column, 0, sourceWidth - 1);
                var srcOffset = (srcRowBase + srcX) * 4;
                var dstOffset = (dstRowBase + column) * 4;
                result[dstOffset] = source[srcOffset];
                result[dstOffset + 1] = source[srcOffset + 1];
                result[dstOffset + 2] = source[srcOffset + 2];
                result[dstOffset + 3] = source[srcOffset + 3];
            }
        }
        return result;
    }

    /// <summary>
    /// 按真实绘制层级重排标注：马赛克/模糊最底层，其次聚光灯，再荧光笔（前景标注下层），最后前景标注；
    /// 涂抹还原（RestoreMask）按真实顺序分段遮罩并刷新。
    /// </summary>
    public static List<CaptureAnnotation> OrderAnnotationsForRender(
        IEnumerable<CaptureAnnotation> source,
        Func<CaptureAnnotation, CaptureAnnotation?>? transform = null,
        CaptureAnnotation? draft = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new List<CaptureAnnotation>();
        var mosaics = new List<CaptureAnnotation>();
        var spotlights = new List<CaptureAnnotation>();
        var under = new List<CaptureAnnotation>();
        var fore = new List<CaptureAnnotation>();

        void FlushSegment()
        {
            if (mosaics.Count > 0)
            {
                result.AddRange(mosaics);
                mosaics.Clear();
            }
            if (spotlights.Count > 0)
            {
                result.AddRange(spotlights);
                spotlights.Clear();
            }
            if (under.Count > 0)
            {
                result.AddRange(under);
                under.Clear();
            }
            if (fore.Count > 0)
            {
                result.AddRange(fore);
                fore.Clear();
            }
        }

        void Route(CaptureAnnotation item)
        {
            if (item.Tool == CaptureTool.Eraser && item.EraserMode == EraserMode.RestoreMask)
            {
                FlushSegment();
                result.Add(item);
                return;
            }
            if (item.Tool == CaptureTool.Mosaic) mosaics.Add(item);
            else if (item.Tool == CaptureTool.Spotlight) spotlights.Add(item);
            else if (item.Tool == CaptureTool.Highlighter) under.Add(item);
            else fore.Add(item);
        }

        foreach (var annotation in source)
        {
            var resolved = transform is null ? annotation : transform(annotation);
            if (resolved is not null) Route(resolved);
        }
        if (draft is not null) Route(draft);
        FlushSegment();
        return result;
    }

    /// <summary>双线性重采样预乘或直通 BGRA8 缓冲至精确目标尺寸；尺寸一致时零拷贝返回。</summary>
    public static byte[] ResampleBgraPixels(byte[] source, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (sourceWidth < 1 || sourceHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (targetWidth < 1 || targetHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (source.Length != checked(sourceWidth * sourceHeight * 4))
            throw new ArgumentException("像素缓冲区尺寸不匹配", nameof(source));
        if (sourceWidth == targetWidth && sourceHeight == targetHeight)
            return source;

        var result = new byte[checked(targetWidth * targetHeight * 4)];
        var scaleX = (double)sourceWidth / targetWidth;
        var scaleY = (double)sourceHeight / targetHeight;

        for (var y = 0; y < targetHeight; y++)
        {
            var sy = Math.Clamp((y + 0.5) * scaleY - 0.5, 0, sourceHeight - 1);
            var y0 = (int)Math.Floor(sy);
            var y1 = Math.Min(sourceHeight - 1, y0 + 1);
            var fy = sy - y0;
            var row0 = y0 * sourceWidth;
            var row1 = y1 * sourceWidth;
            var dstRow = y * targetWidth;

            for (var x = 0; x < targetWidth; x++)
            {
                var sx = Math.Clamp((x + 0.5) * scaleX - 0.5, 0, sourceWidth - 1);
                var x0 = (int)Math.Floor(sx);
                var x1 = Math.Min(sourceWidth - 1, x0 + 1);
                var fx = sx - x0;

                var w00 = (1.0 - fx) * (1.0 - fy);
                var w10 = fx * (1.0 - fy);
                var w01 = (1.0 - fx) * fy;
                var w11 = fx * fy;

                var i00 = (row0 + x0) * 4;
                var i10 = (row0 + x1) * 4;
                var i01 = (row1 + x0) * 4;
                var i11 = (row1 + x1) * 4;
                var dst = (dstRow + x) * 4;

                for (var c = 0; c < 4; c++)
                {
                    var sample = source[i00 + c] * w00 + source[i10 + c] * w10 + source[i01 + c] * w01 + source[i11 + c] * w11;
                    result[dst + c] = (byte)Math.Clamp((int)Math.Round(sample), 0, 255);
                }
            }
        }

        return result;
    }

    /// <summary>将 GDI 抓屏得到的 32 位 BGRA 缓冲统一标为不透明（Alpha=255），免去中间 PNG 编解码往返。</summary>
    public static void SetOpaqueAlphaInPlace(byte[] bgraPixels)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);
        if ((bgraPixels.Length & 3) != 0)
            throw new ArgumentException("像素缓冲区长度必须是 4 的倍数", nameof(bgraPixels));
        for (var offset = 3; offset < bgraPixels.Length; offset += 4)
            bgraPixels[offset] = 255;
    }

    /// <summary>
    /// 将 WinUI RenderTargetBitmap 输出的预乘 BGRA8 原地转换为直通（Straight）BGRA8；
    /// 若全部像素均为完全不透明（Alpha=255），返回 true 以便下游直接走整行拷贝快路径。
    /// </summary>
    public static bool UnpremultiplyBgraInPlace(byte[] bgraPixels)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);
        if ((bgraPixels.Length & 3) != 0)
            throw new ArgumentException("像素缓冲区长度必须是 4 的倍数", nameof(bgraPixels));

        var allOpaque = true;
        for (var offset = 0; offset < bgraPixels.Length; offset += 4)
        {
            var alpha = bgraPixels[offset + 3];
            if (alpha == 255) continue;
            allOpaque = false;
            if (alpha == 0)
            {
                bgraPixels[offset] = 0;
                bgraPixels[offset + 1] = 0;
                bgraPixels[offset + 2] = 0;
                continue;
            }
            var half = alpha >> 1;
            bgraPixels[offset] = (byte)Math.Min(255, (bgraPixels[offset] * 255 + half) / alpha);
            bgraPixels[offset + 1] = (byte)Math.Min(255, (bgraPixels[offset + 1] * 255 + half) / alpha);
            bgraPixels[offset + 2] = (byte)Math.Min(255, (bgraPixels[offset + 2] * 255 + half) / alpha);
        }
        return allOpaque;
    }

    /// <summary>统一解析普通导出与贴图导出的最终样式参数（贴图只保留圆角，不保留外边距、背景色与截图阴影）。</summary>
    public static ScreenshotOutput ResolveOutputStyle(bool forPin, double radius, int padding, bool shadow, uint background) =>
        forPin
            ? new ScreenshotOutput(radius, Padding: 0, Shadow: false, Background: 0)
            : new ScreenshotOutput(radius, padding, shadow, background);

    /// <summary>单遍直接对直通 BGRA8 应用圆角/外边距/阴影；样式为空操作时零拷贝直接复用原缓冲。</summary>
    public static (byte[] Pixels, int Width, int Height) ApplyOutputDirect(
        byte[] straightBgra,
        int width,
        int height,
        ScreenshotOutput output,
        double scale,
        bool sourceOpaque)
    {
        ArgumentNullException.ThrowIfNull(straightBgra);
        ArgumentNullException.ThrowIfNull(output);
        if (width < 1 || height < 1 || straightBgra.Length != checked(width * height * 4))
            throw new ArgumentException("截图像素尺寸不匹配", nameof(straightBgra));
        if (scale <= 0 || !double.IsFinite(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), "缩放比例必须大于 0");
        if (output.IsIdentity)
            return (straightBgra, width, height);
        return output.Apply(straightBgra, width, height, scale, sourceOpaque);
    }
}

/// <summary>
/// 后台复制单调顺序门控：遮罩立即收起后，若用户迅速开始下一次截图并复制，
/// 串行执行剪贴板写入且丢弃被更新一次成功复制反超的过期任务，同时保留调用方同步上下文。
/// </summary>
public sealed class CaptureCopyOrderGate
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private long _nextGeneration;
    private long _lastSucceededGeneration;

    public long BeginCopy() => Interlocked.Increment(ref _nextGeneration);

    public long LastSucceededGeneration => Interlocked.Read(ref _lastSucceededGeneration);

    public async Task<bool> RunOrderedAsync(long generation, Func<Task> writeClipboardAsync)
    {
        if (generation <= 0)
            throw new ArgumentOutOfRangeException(nameof(generation));
        ArgumentNullException.ThrowIfNull(writeClipboardAsync);

        await _writeLock.WaitAsync();
        try
        {
            if (generation <= Interlocked.Read(ref _lastSucceededGeneration))
                return false;
            await writeClipboardAsync();
            Interlocked.Exchange(ref _lastSucceededGeneration, generation);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }
}

/// <summary>
/// 管理保存对话框期间的并发预渲染任务：
/// 取消或关闭遮罩时自动取消并吸收未观察异常，确认路径时移交所有权使后续 <c>Dismiss</c> 不会中断落盘。
/// </summary>
public sealed class CaptureSavePrerenderSlot
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task<byte[]>? _task;

    public bool HasActive
    {
        get
        {
            lock (_gate) return _task is not null;
        }
    }

    public void Start(Func<CancellationToken, Task<byte[]>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var cts = new CancellationTokenSource();
        Task<byte[]> task;
        try
        {
            task = factory(cts.Token);
        }
        catch
        {
            cts.Dispose();
            throw;
        }

        CancellationTokenSource? previousCts;
        Task<byte[]>? previousTask;
        lock (_gate)
        {
            previousCts = _cts;
            previousTask = _task;
            _cts = cts;
            _task = task;
        }
        CancelAndDispose(previousCts, previousTask);
    }

    public DetachedSavePrerender? Detach()
    {
        CancellationTokenSource? cts;
        Task<byte[]>? task;
        lock (_gate)
        {
            cts = _cts;
            task = _task;
            _cts = null;
            _task = null;
        }
        return cts is not null && task is not null ? new DetachedSavePrerender(cts, task) : null;
    }

    public void Cancel()
    {
        CancellationTokenSource? cts;
        Task<byte[]>? task;
        lock (_gate)
        {
            cts = _cts;
            task = _task;
            _cts = null;
            _task = null;
        }
        CancelAndDispose(cts, task);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts, Task<byte[]>? task)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        if (task is null)
        {
            cts.Dispose();
            return;
        }
        _ = task.ContinueWith(
            static (completed, state) =>
            {
                _ = completed.Exception;
                ((CancellationTokenSource)state!).Dispose();
            },
            cts,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}

public sealed class DetachedSavePrerender : IDisposable
{
    private CancellationTokenSource? _cts;

    internal DetachedSavePrerender(CancellationTokenSource cts, Task<byte[]> task)
    {
        _cts = cts;
        Task = task;
    }

    public Task<byte[]> Task { get; }

    public void Abort()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        _ = Task.ContinueWith(
            static (completed, state) =>
            {
                _ = completed.Exception;
                ((CancellationTokenSource)state!).Dispose();
            },
            cts,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public void Dispose() => Interlocked.Exchange(ref _cts, null)?.Dispose();
}
