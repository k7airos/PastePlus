using System.IO;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PastePlus.App.Services;

/// <summary>已完成裁切、缩放与可选模糊烘焙的 BGRA8 预乘背景位图缓存项。</summary>
public sealed record PanelBackdropRenderedBitmap(
    PanelBackdropCacheKey Key,
    byte[] BgraPixels,
    int PixelWidth,
    int PixelHeight,
    int SourcePixelWidth,
    int SourcePixelHeight);

/// <summary>
/// 管理自定义面板背景图的本地归档（<c>&lt;dataDir&gt;\custom-backdrop\source.&lt;ext&gt;</c>）与按视口尺寸预处理的 BGRA8 像素缓存。
/// 与 macOS <c>PanelBackdropImageStore.swift</c> 对齐：
/// 所有解码、裁切、缩放与模糊烘焙都在后台线程通过 WIC 完成，避免原图 4K/8K 驻留内存；
/// 面板与设置页各自维护轻量缓存键，窗口隐藏或空闲时可调用 <see cref="ClearCache"/> 立即释放像素缓冲。
/// </summary>
public sealed class PanelBackdropImageStore : IDisposable
{
    private const long MaxSourceFileBytes = 256L * 1024 * 1024;
    private const int MinViewportEdge = 8;

    private readonly AppPaths _paths;
    private readonly object _gate = new();

    private PanelBackdropSettings _settings = PanelBackdropSettings.Default;
    private PanelBackdropRenderedBitmap? _cachedBitmap;
    private PanelBackdropCacheKey? _cachedKey;
    private PanelBackdropCacheKey? _inFlightKey;
    private CancellationTokenSource? _renderCts;
    private (int Width, int Height) _lastViewportPixels;
    private double _lastDisplayScale = 1.0;

    private PanelBackdropRenderedBitmap? _previewBitmap;
    private PanelBackdropCacheKey? _previewCachedKey;
    private PanelBackdropCacheKey? _previewInFlightKey;
    private CancellationTokenSource? _previewCts;
    private (int Width, int Height) _lastPreviewPixels;
    private double _lastPreviewScale = 1.0;

    private (int Width, int Height)? _sourcePixelSize;
    private bool _isRendering;
    private string? _lastErrorMessage;
    private long _cacheVersion;
    private bool _disposed;

    public PanelBackdropImageStore(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    /// <summary>配置、主面板缓存位图或错误状态变更时触发（可能在后台线程触发，UI 订阅方请通过 DispatcherQueue 派发）。</summary>
    public event EventHandler? Changed;

    /// <summary>设置页预览条位图就绪或清空时触发，与主面板隔离，避免设置页重绘触发面板刷新。</summary>
    public event EventHandler? PreviewChanged;

    public string BackdropDirectory => Path.Combine(_paths.Root, PanelBackdropPolicy.FolderName);

    public PanelBackdropSettings Settings { get { lock (_gate) return _settings; } }

    public PanelBackdropRenderedBitmap? CachedBitmap { get { lock (_gate) return _cachedBitmap; } }

    public PanelBackdropRenderedBitmap? PreviewBitmap { get { lock (_gate) return _previewBitmap; } }

    public (int Width, int Height)? SourcePixelSize { get { lock (_gate) return _sourcePixelSize; } }

    public bool IsRendering { get { lock (_gate) return _isRendering; } }

    public string? LastErrorMessage { get { lock (_gate) return _lastErrorMessage; } }

    public long CacheVersion { get { lock (_gate) return _cacheVersion; } }

    public bool IsActive
    {
        get
        {
            lock (_gate) return _settings.IsActive && _cachedBitmap is not null;
        }
    }

    /// <summary>同步最新配置；若视口或预览尺寸已登记则按需触发后台重渲染。</summary>
    public void UpdateSettings(PanelBackdropSettings next)
    {
        var clamped = (next ?? PanelBackdropSettings.Default).Clamped();
        (int Width, int Height) viewportToPrepare = default;
        double viewportScale = 1.0;
        (int Width, int Height) previewToPrepare = default;
        double previewScale = 1.0;
        var previewCleared = false;

        lock (_gate)
        {
            if (_disposed || clamped == _settings) return;
            _settings = clamped;
            _lastErrorMessage = null;
            _cacheVersion++;

            if (!clamped.HasImage)
            {
                CancelAndClearLocked(clearPreview: true, clearSourceSize: true);
                previewCleared = true;
            }
            else
            {
                if (clamped.IsEnabled)
                {
                    if (_lastViewportPixels.Width >= MinViewportEdge && _lastViewportPixels.Height >= MinViewportEdge)
                    {
                        viewportToPrepare = _lastViewportPixels;
                        viewportScale = _lastDisplayScale;
                    }
                }
                else
                {
                    CancelAndClearLocked(clearPreview: false, clearSourceSize: false);
                }

                if (_lastPreviewPixels.Width >= MinViewportEdge && _lastPreviewPixels.Height >= MinViewportEdge)
                {
                    previewToPrepare = _lastPreviewPixels;
                    previewScale = _lastPreviewScale;
                }
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        if (previewCleared) PreviewChanged?.Invoke(this, EventArgs.Empty);

        if (viewportToPrepare.Width >= MinViewportEdge && viewportToPrepare.Height >= MinViewportEdge)
            Prepare(viewportToPrepare.Width, viewportToPrepare.Height, viewportScale);

        if (previewToPrepare.Width >= MinViewportEdge && previewToPrepare.Height >= MinViewportEdge)
            PrepareSettingsPreview(previewToPrepare.Width, previewToPrepare.Height, previewScale);
    }

    /// <summary>
    /// 确保主面板背景位图与当前配置和视口像素尺寸一致。
    /// 缓存键命中时 O(1) 立即返回，不会在呼出或滚动时重复解码。
    /// </summary>
    public void Prepare(int pixelWidth, int pixelHeight, double displayScale = 1.0)
    {
        if (pixelWidth < MinViewportEdge || pixelHeight < MinViewportEdge) return;
        var scale = double.IsFinite(displayScale) ? Math.Max(1.0, displayScale) : 1.0;

        string sourcePath;
        PanelBackdropCacheKey key;
        double verticalPosition;
        double blurPixels;
        CancellationToken token;

        lock (_gate)
        {
            if (_disposed) return;
            _lastViewportPixels = (pixelWidth, pixelHeight);
            _lastDisplayScale = scale;

            if (!_settings.IsActive || ResolveArchivePath(_settings.ImageFileName) is not { } resolvedPath)
            {
                var hadBitmap = _cachedBitmap is not null || _isRendering;
                CancelAndClearLocked(clearPreview: false, clearSourceSize: false);
                if (hadBitmap)
                {
                    _cacheVersion++;
                    goto NotifyCleared;
                }
                return;
            }

            key = PanelBackdropCacheKey.From(_settings, pixelWidth, pixelHeight);
            if (_cachedKey == key && _cachedBitmap is not null) return;
            if (_inFlightKey == key) return;

            _renderCts?.Cancel();
            _renderCts?.Dispose();
            _renderCts = new CancellationTokenSource();
            token = _renderCts.Token;
            _inFlightKey = key;
            _isRendering = true;
            sourcePath = resolvedPath;
            verticalPosition = _settings.VerticalPosition;
            blurPixels = _settings.BlurRadius * scale;
        }

        _ = RunRenderAsync(sourcePath, key, verticalPosition, blurPixels, isPreview: false, token);
        return;

    NotifyCleared:
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>为设置页外观预览条异步准备轻量裁剪位图。</summary>
    public void PrepareSettingsPreview(int pixelWidth, int pixelHeight, double displayScale = 1.0)
    {
        if (pixelWidth < MinViewportEdge || pixelHeight < MinViewportEdge) return;
        var scale = double.IsFinite(displayScale) ? Math.Max(1.0, displayScale) : 1.0;

        string sourcePath;
        PanelBackdropCacheKey key;
        double verticalPosition;
        double blurPixels;
        CancellationToken token;

        lock (_gate)
        {
            if (_disposed) return;
            _lastPreviewPixels = (pixelWidth, pixelHeight);
            _lastPreviewScale = scale;

            if (!_settings.HasImage || ResolveArchivePath(_settings.ImageFileName) is not { } resolvedPath)
            {
                var hadPreview = _previewBitmap is not null;
                CancelPreviewLocked();
                if (hadPreview) goto NotifyPreviewCleared;
                return;
            }

            key = PanelBackdropCacheKey.From(_settings, pixelWidth, pixelHeight);
            if (_previewCachedKey == key && _previewBitmap is not null) return;
            if (_previewInFlightKey == key) return;

            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _previewCts = new CancellationTokenSource();
            token = _previewCts.Token;
            _previewInFlightKey = key;
            sourcePath = resolvedPath;
            verticalPosition = _settings.VerticalPosition;
            blurPixels = _settings.BlurRadius * scale;
        }

        _ = RunRenderAsync(sourcePath, key, verticalPosition, blurPixels, isPreview: true, token);
        return;

    NotifyPreviewCleared:
        PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 校验并将用户选中的图片复制到 <c>&lt;dataDir&gt;\custom-backdrop\source.&lt;ext&gt;</c>，
    /// 清理旧的 <c>source.*</c> 归档文件，返回更新后的设置；失败时记录 <see cref="LastErrorMessage"/> 并返回 null。
    /// </summary>
    public async Task<PanelBackdropSettings?> ImportImageAsync(
        string sourcePath,
        PanelBackdropSettings currentSettings,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;

        var result = await Task.Run(async () =>
        {
            if (!File.Exists(sourcePath))
            {
                return (Success: false, FileName: (string?)null, Size: (0, 0), Error: L(
                    "所选图片文件不存在，请重新选择。",
                    "The selected image file does not exist."));
            }

            var fileInfo = new FileInfo(sourcePath);
            if (fileInfo.Length <= 0 || fileInfo.Length > MaxSourceFileBytes)
            {
                return (Success: false, FileName: (string?)null, Size: (0, 0), Error: L(
                    "无法读取该图片文件，请选择常见图片格式（PNG / JPG / WebP / BMP）。",
                    "Could not read this image. Choose PNG, JPG, WebP, or BMP."));
            }

            (int Width, int Height)? decodedSize;
            try
            {
                decodedSize = await TryProbeImageSizeAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                decodedSize = null;
            }

            if (decodedSize is null)
            {
                return (Success: false, FileName: (string?)null, Size: (0, 0), Error: L(
                    "无法读取该图片文件，请选择常见图片格式（PNG / JPG / WebP / BMP）。",
                    "Could not read this image. Choose PNG, JPG, WebP, or BMP."));
            }

            var dir = BackdropDirectory;
            var targetFileName = PanelBackdropPolicy.SanitizedSourceFileName(Path.GetExtension(sourcePath));
            var destinationPath = Path.Combine(dir, targetFileName);
            var tempPath = Path.Combine(dir, $".importing-{Guid.NewGuid():N}-{targetFileName}");

            try
            {
                Directory.CreateDirectory(dir);
                File.Copy(sourcePath, tempPath, overwrite: true);
                DeleteExistingSourceFiles(dir);
                File.Move(tempPath, destinationPath, overwrite: true);
                return (Success: true, FileName: (string?)targetFileName, Size: decodedSize.Value, Error: (string?)null);
            }
            catch (Exception error)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                Log.Error("保存面板背景图失败", error);
                return (Success: false, FileName: (string?)null, Size: (0, 0), Error: L(
                    $"保存背景图片失败：{error.Message}",
                    $"Failed to save backdrop image: {error.Message}"));
            }
        }, cancellationToken).ConfigureAwait(false);

        if (!result.Success || result.FileName is null)
        {
            lock (_gate)
            {
                if (_disposed) return null;
                _lastErrorMessage = result.Error;
                _cacheVersion++;
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }

        var updated = (currentSettings ?? PanelBackdropSettings.Default).Clamped() with
        {
            IsEnabled = true,
            ImageFileName = result.FileName,
            ImageRevision = Math.Max(0, (currentSettings ?? PanelBackdropSettings.Default).ImageRevision) + 1,
        };

        lock (_gate)
        {
            if (_disposed) return updated;
            _sourcePixelSize = result.Size;
            _lastErrorMessage = null;
        }

        UpdateSettings(updated);
        return updated;
    }

    /// <summary>删除归档的背景图并停用自定义背景。</summary>
    public PanelBackdropSettings RemoveImage(PanelBackdropSettings currentSettings)
    {
        try
        {
            DeleteExistingSourceFiles(BackdropDirectory);
        }
        catch (Exception error)
        {
            Log.Warn($"清理旧面板背景图失败：{error.Message}");
        }

        var baseline = (currentSettings ?? PanelBackdropSettings.Default).Clamped();
        var updated = baseline with
        {
            IsEnabled = false,
            ImageFileName = null,
            ImageRevision = baseline.ImageRevision + 1,
        };

        lock (_gate)
        {
            if (!_disposed)
            {
                _lastErrorMessage = null;
                _sourcePixelSize = null;
            }
        }

        UpdateSettings(updated);
        return updated;
    }

    /// <summary>离开设置外观页或关闭设置窗口时释放预览条位图。</summary>
    public void ClearSettingsPreview()
    {
        bool hadPreview;
        lock (_gate)
        {
            hadPreview = _previewBitmap is not null || _previewInFlightKey is not null;
            CancelPreviewLocked();
        }
        if (hadPreview) PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>空闲内存回收或停用背景时释放全部内存像素缓冲（保留当前设置，下次 Prepare 按需重建）。</summary>
    public void ClearCache()
    {
        bool hadMain;
        bool hadPreview;
        lock (_gate)
        {
            hadMain = _cachedBitmap is not null || _inFlightKey is not null || _isRendering;
            hadPreview = _previewBitmap is not null || _previewInFlightKey is not null;
            CancelAndClearLocked(clearPreview: true, clearSourceSize: false);
            if (hadMain || hadPreview) _cacheVersion++;
        }
        if (hadMain) Changed?.Invoke(this, EventArgs.Empty);
        if (hadPreview) PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            CancelAndClearLocked(clearPreview: true, clearSourceSize: true);
        }
    }

    /// <summary>
    /// 从已缓存的整面板背景位图中裁剪出单张卡片或悬浮工具条对应的视口锁定区域（O(卡片像素)，零文件 I/O）。
    /// 超出源图边界的坐标自动钳位到边缘像素，避免倾斜卡片边缘出现黑边。
    /// </summary>
    public static byte[] CropRenderedSlice(PanelBackdropRenderedBitmap rendered, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        var targetW = Math.Max(1, width);
        var targetH = Math.Max(1, height);
        var output = new byte[checked(targetW * targetH * 4)];
        var src = rendered.BgraPixels;
        var srcW = rendered.PixelWidth;
        var srcH = rendered.PixelHeight;
        if (srcW <= 0 || srcH <= 0 || src.Length < srcW * srcH * 4) return output;

        var srcStride = srcW * 4;
        var dstStride = targetW * 4;
        for (var row = 0; row < targetH; row++)
        {
            var sy = Math.Clamp(y + row, 0, srcH - 1);
            var dstRowOffset = row * dstStride;
            var srcRowOffset = sy * srcStride;
            for (var col = 0; col < targetW; col++)
            {
                var sx = Math.Clamp(x + col, 0, srcW - 1);
                var sIdx = srcRowOffset + sx * 4;
                var dIdx = dstRowOffset + col * 4;
                output[dIdx] = src[sIdx];
                output[dIdx + 1] = src[sIdx + 1];
                output[dIdx + 2] = src[sIdx + 2];
                output[dIdx + 3] = src[sIdx + 3];
            }
        }
        return output;
    }

    /// <summary>将不透明主题遮罩色按 <paramref name="scrimOpacity"/> 混合到 BGRA8 像素缓冲中，供晾衣架单卡直接作为圆角画刷绘制。</summary>
    public static void CompositeScrimBgra(byte[] bgraPixels, byte scrimR, byte scrimG, byte scrimB, double scrimOpacity)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);
        var alpha = Math.Clamp(double.IsFinite(scrimOpacity) ? scrimOpacity : 1.0, 0.0, 1.0);
        var inv = 1.0 - alpha;
        var sr = scrimR * alpha;
        var sg = scrimG * alpha;
        var sb = scrimB * alpha;

        for (var i = 0; i + 3 < bgraPixels.Length; i += 4)
        {
            var srcA = bgraPixels[i + 3];
            double bgB = bgraPixels[i];
            double bgG = bgraPixels[i + 1];
            double bgR = bgraPixels[i + 2];
            if (srcA < 255)
            {
                // 半透明 PNG 先预合成到主题色底上，避免透明区域发黑。
                var missing = 1.0 - srcA / 255.0;
                bgB += scrimB * missing;
                bgG += scrimG * missing;
                bgR += scrimR * missing;
            }
            bgraPixels[i] = (byte)Math.Clamp((int)Math.Round(sb + bgB * inv), 0, 255);
            bgraPixels[i + 1] = (byte)Math.Clamp((int)Math.Round(sg + bgG * inv), 0, 255);
            bgraPixels[i + 2] = (byte)Math.Clamp((int)Math.Round(sr + bgR * inv), 0, 255);
            bgraPixels[i + 3] = 255;
        }
    }

    private string? ResolveArchivePath(string? fileName)
    {
        if (!PanelBackdropPolicy.IsValidArchiveFileName(fileName)) return null;
        return Path.Combine(BackdropDirectory, fileName!);
    }

    private static void DeleteExistingSourceFiles(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "source.*"))
        {
            try { File.Delete(file); } catch { }
        }
    }

    private void CancelAndClearLocked(bool clearPreview, bool clearSourceSize)
    {
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;
        _inFlightKey = null;
        _cachedKey = null;
        _cachedBitmap = null;
        _isRendering = false;

        if (clearPreview) CancelPreviewLocked();
        if (clearSourceSize) _sourcePixelSize = null;
    }

    private void CancelPreviewLocked()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
        _previewInFlightKey = null;
        _previewCachedKey = null;
        _previewBitmap = null;
    }

    private async Task RunRenderAsync(
        string sourcePath,
        PanelBackdropCacheKey key,
        double verticalPosition,
        double blurPixels,
        bool isPreview,
        CancellationToken cancellationToken)
    {
        PanelBackdropRenderedBitmap? rendered = null;
        try
        {
            rendered = await Task.Run(
                () => DecodeCropAndBlurAsync(sourcePath, key, verticalPosition, blurPixels, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error)
        {
            Log.Warn($"预处理面板背景图失败：{error.Message}");
            rendered = null;
        }

        if (cancellationToken.IsCancellationRequested) return;

        var notifyMain = false;
        var notifyPreview = false;

        lock (_gate)
        {
            if (_disposed) return;

            if (isPreview)
            {
                if (_previewInFlightKey != key) return;
                _previewInFlightKey = null;
                if (rendered is not null)
                {
                    _previewBitmap = rendered;
                    _previewCachedKey = key;
                    _sourcePixelSize = (rendered.SourcePixelWidth, rendered.SourcePixelHeight);
                }
                else
                {
                    _previewBitmap = null;
                    _previewCachedKey = null;
                }
                notifyPreview = true;
            }
            else
            {
                if (_inFlightKey != key) return;
                _inFlightKey = null;
                _isRendering = false;
                if (rendered is not null)
                {
                    _cachedBitmap = rendered;
                    _cachedKey = key;
                    _sourcePixelSize = (rendered.SourcePixelWidth, rendered.SourcePixelHeight);
                }
                else
                {
                    _cachedBitmap = null;
                    _cachedKey = null;
                }
                _cacheVersion++;
                notifyMain = true;
            }
        }

        if (notifyMain) Changed?.Invoke(this, EventArgs.Empty);
        if (notifyPreview) PreviewChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<(int Width, int Height)?> TryProbeImageSizeAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var randomAccess = stream.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(randomAccess);
        var width = (int)decoder.OrientedPixelWidth;
        var height = (int)decoder.OrientedPixelHeight;
        return width > 0 && height > 0 ? (width, height) : null;
    }

    private static async Task<PanelBackdropRenderedBitmap?> DecodeCropAndBlurAsync(
        string sourcePath,
        PanelBackdropCacheKey key,
        double verticalPosition,
        double blurPixels,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(sourcePath)) return null;
        cancellationToken.ThrowIfCancellationRequested();

        using var fileStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var randomAccess = fileStream.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(randomAccess);

        var sourceWidth = (int)decoder.OrientedPixelWidth;
        var sourceHeight = (int)decoder.OrientedPixelHeight;
        var rawWidth = (int)decoder.PixelWidth;
        var rawHeight = (int)decoder.PixelHeight;
        if (sourceWidth <= 0 || sourceHeight <= 0 || rawWidth <= 0 || rawHeight <= 0) return null;

        // 解码阶段先做等比降采样，防止 4K/8K/50MP 原图完整解压进内存。
        // 统一等比缩放 rawWidth/rawHeight 再由 WIC 自动应用 EXIF 旋转，避免旋转与 Bounds 坐标错位。
        var initialCrop = PanelBackdropPolicy.AspectFillCropRect(
            sourceWidth, sourceHeight, key.PixelWidth, key.PixelHeight, verticalPosition);
        if (initialCrop.IsEmpty) return null;

        var neededScale = Math.Max(key.PixelWidth / initialCrop.Width, key.PixelHeight / initialCrop.Height);
        var decodeScale = neededScale < 1.0 ? Math.Min(1.0, neededScale * 1.25) : 1.0;
        var maxEdgeCeiling = Math.Max(4096, Math.Max(key.PixelWidth, key.PixelHeight) * 2);
        var rawMaxEdge = Math.Max(rawWidth, rawHeight);
        if (rawMaxEdge * decodeScale > maxEdgeCeiling)
        {
            decodeScale = (double)maxEdgeCeiling / rawMaxEdge;
        }

        var transform = new BitmapTransform
        {
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        if (decodeScale < 0.999)
        {
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(rawWidth * decodeScale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(rawHeight * decodeScale));
        }

        cancellationToken.ThrowIfCancellationRequested();
        byte[] decodedPixels;
        int decodedWidth;
        int decodedHeight;
        using (var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb))
        {
            decodedWidth = bitmap.PixelWidth;
            decodedHeight = bitmap.PixelHeight;
            if (decodedWidth <= 0 || decodedHeight <= 0) return null;
            var byteCount = checked((uint)(decodedWidth * decodedHeight * 4));
            var buffer = new Windows.Storage.Streams.Buffer(byteCount);
            bitmap.CopyToBuffer(buffer);
            using var reader = DataReader.FromBuffer(buffer);
            decodedPixels = new byte[buffer.Length];
            reader.ReadBytes(decodedPixels);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var crop = PanelBackdropPolicy.AspectFillCropRect(
            decodedWidth, decodedHeight, key.PixelWidth, key.PixelHeight, verticalPosition);
        if (crop.IsEmpty) return null;

        var scaled = CropAndScaleBilinearBgra(
            decodedPixels, decodedWidth, decodedHeight,
            crop, key.PixelWidth, key.PixelHeight);

        if (blurPixels > 0.05)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApplyGaussianApproxBlurBgra(scaled, key.PixelWidth, key.PixelHeight, blurPixels);
        }

        return new PanelBackdropRenderedBitmap(key, scaled, key.PixelWidth, key.PixelHeight, sourceWidth, sourceHeight);
    }

    private static byte[] CropAndScaleBilinearBgra(
        byte[] src,
        int srcWidth,
        int srcHeight,
        PanelBackdropCropRect crop,
        int dstWidth,
        int dstHeight)
    {
        var dst = new byte[checked(dstWidth * dstHeight * 4)];
        var maxX = srcWidth - 1;
        var maxY = srcHeight - 1;
        var srcStride = srcWidth * 4;
        var dstStride = dstWidth * 4;
        var scaleX = crop.Width / dstWidth;
        var scaleY = crop.Height / dstHeight;

        for (var y = 0; y < dstHeight; y++)
        {
            var sy = Math.Clamp(crop.Y + (y + 0.5) * scaleY - 0.5, 0.0, maxY);
            var y0 = (int)Math.Floor(sy);
            var y1 = Math.Min(y0 + 1, maxY);
            var fy = sy - y0;
            var fy0 = 1.0 - fy;
            var row0 = y0 * srcStride;
            var row1 = y1 * srcStride;
            var dstRow = y * dstStride;

            for (var x = 0; x < dstWidth; x++)
            {
                var sx = Math.Clamp(crop.X + (x + 0.5) * scaleX - 0.5, 0.0, maxX);
                var x0 = (int)Math.Floor(sx);
                var x1 = Math.Min(x0 + 1, maxX);
                var fx = sx - x0;
                var fx0 = 1.0 - fx;

                var w00 = fx0 * fy0;
                var w10 = fx * fy0;
                var w01 = fx0 * fy;
                var w11 = fx * fy;

                var i00 = row0 + x0 * 4;
                var i10 = row0 + x1 * 4;
                var i01 = row1 + x0 * 4;
                var i11 = row1 + x1 * 4;
                var di = dstRow + x * 4;

                dst[di] = (byte)Math.Clamp((int)Math.Round(src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11), 0, 255);
                dst[di + 1] = (byte)Math.Clamp((int)Math.Round(src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11), 0, 255);
                dst[di + 2] = (byte)Math.Clamp((int)Math.Round(src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11), 0, 255);
                dst[di + 3] = (byte)Math.Clamp((int)Math.Round(src[i00 + 3] * w00 + src[i10 + 3] * w10 + src[i01 + 3] * w01 + src[i11 + 3] * w11), 0, 255);
            }
        }
        return dst;
    }

    /// <summary>
    /// 3 趟可分离盒式模糊近似高斯模糊（O(W×H)，与模糊半径无关，零外部依赖、100% Native AOT 安全）。
    /// </summary>
    private static void ApplyGaussianApproxBlurBgra(byte[] pixels, int width, int height, double sigma)
    {
        if (width < 2 || height < 2 || sigma <= 0.05) return;

        // Kovesi 3-pass box blur radius derivation.
        var clampedSigma = Math.Min(sigma, 64.0);
        var wIdeal = Math.Sqrt((12.0 * clampedSigma * clampedSigma / 3.0) + 1.0);
        var wl = (int)Math.Floor(wIdeal);
        if ((wl & 1) == 0) wl--;
        var wu = wl + 2;
        var mIdeal = (12.0 * clampedSigma * clampedSigma - 3.0 * wl * wl - 12.0 * wl - 9.0) / (-4.0 * wl - 4.0);
        var m = (int)Math.Round(mIdeal);

        var scratch = new byte[pixels.Length];
        for (var pass = 0; pass < 3; pass++)
        {
            var boxWidth = pass < m ? wl : wu;
            var radius = Math.Max(0, (boxWidth - 1) / 2);
            if (radius <= 0) continue;
            BoxBlurHorizontal(pixels, scratch, width, height, radius);
            BoxBlurVertical(scratch, pixels, width, height, radius);
        }
    }

    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int width, int height, int radius)
    {
        var window = radius * 2 + 1;
        var inv = 1.0 / window;
        var stride = width * 4;

        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            int sumB = 0, sumG = 0, sumR = 0, sumA = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var idx = row + Math.Clamp(k, 0, width - 1) * 4;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
                sumA += src[idx + 3];
            }

            for (var x = 0; x < width; x++)
            {
                var di = row + x * 4;
                dst[di] = (byte)Math.Clamp((int)(sumB * inv + 0.5), 0, 255);
                dst[di + 1] = (byte)Math.Clamp((int)(sumG * inv + 0.5), 0, 255);
                dst[di + 2] = (byte)Math.Clamp((int)(sumR * inv + 0.5), 0, 255);
                dst[di + 3] = (byte)Math.Clamp((int)(sumA * inv + 0.5), 0, 255);

                var removeIdx = row + Math.Clamp(x - radius, 0, width - 1) * 4;
                var addIdx = row + Math.Clamp(x + radius + 1, 0, width - 1) * 4;
                sumB += src[addIdx] - src[removeIdx];
                sumG += src[addIdx + 1] - src[removeIdx + 1];
                sumR += src[addIdx + 2] - src[removeIdx + 2];
                sumA += src[addIdx + 3] - src[removeIdx + 3];
            }
        }
    }

    private static void BoxBlurVertical(byte[] src, byte[] dst, int width, int height, int radius)
    {
        var window = radius * 2 + 1;
        var inv = 1.0 / window;
        var stride = width * 4;

        for (var x = 0; x < width; x++)
        {
            var col = x * 4;
            int sumB = 0, sumG = 0, sumR = 0, sumA = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var idx = Math.Clamp(k, 0, height - 1) * stride + col;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
                sumA += src[idx + 3];
            }

            for (var y = 0; y < height; y++)
            {
                var di = y * stride + col;
                dst[di] = (byte)Math.Clamp((int)(sumB * inv + 0.5), 0, 255);
                dst[di + 1] = (byte)Math.Clamp((int)(sumG * inv + 0.5), 0, 255);
                dst[di + 2] = (byte)Math.Clamp((int)(sumR * inv + 0.5), 0, 255);
                dst[di + 3] = (byte)Math.Clamp((int)(sumA * inv + 0.5), 0, 255);

                var removeIdx = Math.Clamp(y - radius, 0, height - 1) * stride + col;
                var addIdx = Math.Clamp(y + radius + 1, 0, height - 1) * stride + col;
                sumB += src[addIdx] - src[removeIdx];
                sumG += src[addIdx + 1] - src[removeIdx + 1];
                sumR += src[addIdx + 2] - src[removeIdx + 2];
                sumA += src[addIdx + 3] - src[removeIdx + 3];
            }
        }
    }
}
