using PastePlus.Core.Recording;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace PastePlus.Native.Recording;

/// <summary>
/// 把点击波纹和按键提示画到输出帧上（mac ScreenRecordCompositor.drawOverlays）：
/// 波纹按选区逻辑像素换算到输出像素，左键用强调色实线、右键白色虚线，中间一点淡淡的填充；
/// 按键标签贴在左下角，深色圆角底、白色等宽字，并按 (文案, 字号/缩放, 配色) 缓存预渲染 BGRA 胶囊像素，避免每帧重复光栅化。
/// <para>线程模型：本类为单线程渲染器，由录制合成线程独占调用，不支持并发重入。</para>
/// </summary>
internal sealed unsafe class OverlayRenderer : IDisposable
{
    private const int MaxKeyPillCacheEntries = 64;
    private const long MaxKeyPillCacheBytes = 16L * 1024 * 1024;
    private const long MaxKeyPillPixelCount = 4_000_000;

    private readonly record struct KeyPillPalette(
        byte FillR, byte FillG, byte FillB, byte FillAlpha,
        byte StrokeR, byte StrokeG, byte StrokeB, byte StrokeAlpha,
        byte TextR, byte TextG, byte TextB);

    private readonly record struct KeyPillCacheKey(
        string Label,
        int FontSize,
        int PadXQuarterPx,
        int PadYQuarterPx,
        KeyPillPalette Palette);

    private sealed class CachedKeyPill(byte[] pixels, int pixelWidth, int pixelHeight, double layoutWidth, double layoutHeight)
    {
        public byte[] Pixels { get; } = pixels;
        public int PixelWidth { get; } = pixelWidth;
        public int PixelHeight { get; } = pixelHeight;
        public double LayoutWidth { get; } = layoutWidth;
        public double LayoutHeight { get; } = layoutHeight;
    }

    private static readonly KeyPillPalette DefaultPillPalette = new(
        FillR: 20, FillG: 20, FillB: 20, FillAlpha: 199,
        StrokeR: 255, StrokeG: 255, StrokeB: 255, StrokeAlpha: 46,
        TextR: 255, TextG: 255, TextB: 255);

    private readonly byte _accentR, _accentG, _accentB;
    private readonly Dictionary<KeyPillCacheKey, LinkedListNode<(KeyPillCacheKey Key, CachedKeyPill Pill)>> _keyPillCache = [];
    private readonly LinkedList<(KeyPillCacheKey Key, CachedKeyPill Pill)> _keyPillLru = [];
    private long _keyPillCacheBytes;
    private HFONT _font;
    private int _fontSize;

    /// <param name="accent">强调色 0xRRGGBB。</param>
    public OverlayRenderer(uint accent)
    {
        _accentR = (byte)(accent >> 16);
        _accentG = (byte)(accent >> 8);
        _accentB = (byte)accent;
    }

    /// <summary>
    /// 在 <paramref name="surface"/> 上画叠加层。<paramref name="pointsWidth"/> / <paramref name="pointsHeight"/> 是选区的逻辑尺寸；
    /// <paramref name="mapPoint"/> 把选区逻辑坐标映射到输出像素（自动运镜时随镜头移动），为 null 时按比例直接缩放。
    /// </summary>
    public void Draw(ScreenGrabber.Surface surface, double pointsWidth, double pointsHeight,
        IReadOnlyList<(RecordingClickPulse Pulse, double Progress)> pulses, IReadOnlyList<(RecordingKeyChip Chip, double Opacity)> keys,
        Func<double, double, (double X, double Y)>? mapPoint = null)
    {
        if (pulses.Count == 0 && keys.Count == 0) return;
        if (surface.Width <= 0 || surface.Height <= 0 || surface.Pixels.IsEmpty) return;
        if (!double.IsFinite(pointsWidth) || !double.IsFinite(pointsHeight)) return;
        var scaleX = surface.Width / Math.Max(pointsWidth, 1);
        var scaleY = surface.Height / Math.Max(pointsHeight, 1);
        var average = (scaleX + scaleY) / 2;
        var canvas = new FrameCanvas(surface.Pixels, surface.Width, surface.Height, surface.Stride);

        foreach (var (pulse, progress) in pulses)
        {
            var (x, y) = mapPoint?.Invoke(pulse.X, pulse.Y) ?? (pulse.X * scaleX, pulse.Y * scaleY);
            var radius = RecordingClickPulse.RingRadius(progress) * average;
            var opacity = RecordingClickPulse.RingOpacity(progress);
            var lineWidth = Math.Max(2, 2.5 * average);
            if (pulse.Button == RecordingMouseButton.Left)
                canvas.StrokeCircle(x, y, radius, lineWidth, _accentR, _accentG, _accentB, opacity);
            else
                canvas.StrokeCircle(x, y, radius, lineWidth, 255, 255, 255, opacity * 0.85, dash: (4 * average, 3 * average));
            canvas.FillCircle(x, y, radius * 0.35, _accentR, _accentG, _accentB, opacity * 0.25);
        }

        if (keys.Count == 0) return;
        var layout = RecordingKeyHud.Layout(pointsWidth, pointsHeight);
        var chipHeight = layout.ChipHeight * average;
        var fontSize = (int)Math.Round(Math.Clamp(chipHeight * 0.55, 11, 18));
        var padXQuarter = Math.Max(1, (int)Math.Round(8 * average * 4));
        var padYQuarter = Math.Max(1, (int)Math.Round(4 * average * 4));
        var cursorX = layout.OriginX * scaleX;
        var bottom = surface.Height - layout.OriginYFromBottom * scaleY;

        foreach (var (chip, opacity) in keys)
        {
            if (string.IsNullOrEmpty(chip.Label)) continue;
            var pill = GetOrRenderKeyPill(surface.Dc, chip.Label, fontSize, padXQuarter, padYQuarter, DefaultPillPalette);
            if (pill is null) continue;
            var top = bottom - pill.LayoutHeight;
            BlitPremultiplied(surface.Pixels, surface.Width, surface.Height, surface.Stride,
                pill, (int)Math.Round(cursorX), (int)Math.Round(top), opacity);
            cursorX += pill.LayoutWidth + layout.Spacing * average;
        }
    }

    internal void ClearKeyPillCache()
    {
        _keyPillCache.Clear();
        _keyPillLru.Clear();
        _keyPillCacheBytes = 0;
    }

    private CachedKeyPill? GetOrRenderKeyPill(HDC measureDc, string label, int fontSize, int padXQuarterPx, int padYQuarterPx, KeyPillPalette palette)
    {
        var key = new KeyPillCacheKey(label, fontSize, padXQuarterPx, padYQuarterPx, palette);
        if (_keyPillCache.TryGetValue(key, out var existing))
        {
            if (!ReferenceEquals(existing, _keyPillLru.Last))
            {
                _keyPillLru.Remove(existing);
                _keyPillLru.AddLast(existing);
            }
            return existing.Value.Pill;
        }

        var rendered = RenderKeyPill(measureDc, label, fontSize, padXQuarterPx / 4.0, padYQuarterPx / 4.0, palette);
        if (rendered is null) return null;

        var pillBytes = rendered.Pixels.Length;
        if (pillBytes <= MaxKeyPillCacheBytes)
        {
            while ((_keyPillCache.Count >= MaxKeyPillCacheEntries || _keyPillCacheBytes + pillBytes > MaxKeyPillCacheBytes)
                && _keyPillLru.First is { } oldest)
            {
                _keyPillLru.RemoveFirst();
                _keyPillCache.Remove(oldest.Value.Key);
                _keyPillCacheBytes -= oldest.Value.Pill.Pixels.Length;
            }
            var node = _keyPillLru.AddLast((key, rendered));
            _keyPillCache[key] = node;
            _keyPillCacheBytes += pillBytes;
        }
        return rendered;
    }

    private CachedKeyPill? RenderKeyPill(HDC measureDc, string label, int fontSize, double padX, double padY, KeyPillPalette palette)
    {
        EnsureFont(fontSize);
        if (_font.IsNull) return null;
        SIZE size = default;
        var previousMeasureFont = PInvoke.SelectObject(measureDc, _font);
        try
        {
            fixed (char* text = label)
            {
                if (!PInvoke.GetTextExtentPoint32W(measureDc, text, label.Length, &size)) return null;
            }
        }
        finally
        {
            PInvoke.SelectObject(measureDc, previousMeasureFont);
        }

        if (size.Width <= 0 || size.Height <= 0) return null;
        var chipWidth = size.Width + padX * 2;
        var chipHeight = size.Height + padY * 2;
        if (!double.IsFinite(chipWidth) || !double.IsFinite(chipHeight)
            || chipWidth <= 0 || chipHeight <= 0
            || chipWidth > MaxKeyPillPixelCount || chipHeight > MaxKeyPillPixelCount)
        {
            return null;
        }
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(chipWidth));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(chipHeight));
        if ((long)pixelWidth * pixelHeight > MaxKeyPillPixelCount) return null;

        // 在纯黑 32 位 DIB 上以灰度抗锯齿画纯白文字，RGB 通道值即精确的字形 alpha 覆盖率，避开 GDI 写脏 alpha 通道。
        ScreenGrabber.Surface glyphSurface;
        try
        {
            glyphSurface = new ScreenGrabber.Surface(pixelWidth, pixelHeight);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        using var ownedGlyphSurface = glyphSurface;
        glyphSurface.Pixels.Clear();
        var previousGlyphFont = PInvoke.SelectObject(glyphSurface.Dc, _font);
        PInvoke.SetBkMode(glyphSurface.Dc, BACKGROUND_MODE.TRANSPARENT);
        PInvoke.SetTextColor(glyphSurface.Dc, new COLORREF(0x00FFFFFF));
        try
        {
            fixed (char* text = label)
                PInvoke.ExtTextOut(glyphSurface.Dc, (int)Math.Round(padX), (int)Math.Round(padY), 0, null, text, (uint)label.Length, null);
        }
        finally
        {
            PInvoke.SelectObject(glyphSurface.Dc, previousGlyphFont);
            PInvoke.GdiFlush();
        }

        var radius = Math.Clamp(Math.Min(8.0, chipHeight / 2.0), 0.0, Math.Min(chipWidth, chipHeight) / 2.0);
        var centerX = chipWidth / 2.0;
        var centerY = chipHeight / 2.0;
        var halfWidth = chipWidth / 2.0 - radius;
        var halfHeight = chipHeight / 2.0 - radius;
        var fillAlphaNorm = palette.FillAlpha / 255.0;
        var strokeAlphaNorm = palette.StrokeAlpha / 255.0;
        var pixels = new byte[pixelWidth * pixelHeight * 4];
        var glyphPixels = glyphSurface.Pixels;

        for (var row = 0; row < pixelHeight; row++)
        {
            var qy = Math.Abs(row + 0.5 - centerY) - halfHeight;
            var qyPos = Math.Max(qy, 0.0);
            var qySq = qyPos * qyPos;
            var rowOffset = row * pixelWidth * 4;
            for (var column = 0; column < pixelWidth; column++)
            {
                var qx = Math.Abs(column + 0.5 - centerX) - halfWidth;
                var qxPos = Math.Max(qx, 0.0);
                var distance = Math.Sqrt(qxPos * qxPos + qySq) + Math.Min(Math.Max(qx, qy), 0.0) - radius;
                var coverage = Math.Clamp(0.5 - distance, 0.0, 1.0);

                double pmB = 0, pmG = 0, pmR = 0, alpha = 0;
                if (coverage > 0)
                {
                    var fa = coverage * fillAlphaNorm;
                    pmB = palette.FillB * fa;
                    pmG = palette.FillG * fa;
                    pmR = palette.FillR * fa;
                    alpha = fa;

                    var edge = Math.Clamp(1.0 - Math.Abs(distance + 0.5), 0.0, 1.0);
                    if (edge > 0 && strokeAlphaNorm > 0)
                    {
                        var sa = edge * strokeAlphaNorm;
                        var invSa = 1.0 - sa;
                        pmB = palette.StrokeB * sa + pmB * invSa;
                        pmG = palette.StrokeG * sa + pmG * invSa;
                        pmR = palette.StrokeR * sa + pmR * invSa;
                        alpha = sa + alpha * invSa;
                    }
                }

                var offset = rowOffset + column * 4;
                var glyphMask = Math.Max(glyphPixels[offset + 2], Math.Max(glyphPixels[offset + 1], glyphPixels[offset]));
                if (glyphMask > 0)
                {
                    var ta = glyphMask / 255.0;
                    var invTa = 1.0 - ta;
                    pmB = palette.TextB * ta + pmB * invTa;
                    pmG = palette.TextG * ta + pmG * invTa;
                    pmR = palette.TextR * ta + pmR * invTa;
                    alpha = ta + alpha * invTa;
                }

                if (alpha <= 0) continue;
                var outAlpha = (byte)Math.Clamp((int)Math.Round(alpha * 255.0), 0, 255);
                if (outAlpha == 0) continue;
                pixels[offset] = (byte)Math.Clamp((int)Math.Round(pmB), 0, outAlpha);
                pixels[offset + 1] = (byte)Math.Clamp((int)Math.Round(pmG), 0, outAlpha);
                pixels[offset + 2] = (byte)Math.Clamp((int)Math.Round(pmR), 0, outAlpha);
                pixels[offset + 3] = outAlpha;
            }
        }

        return new CachedKeyPill(pixels, pixelWidth, pixelHeight, chipWidth, chipHeight);
    }

    private static void BlitPremultiplied(
        Span<byte> target, int targetWidth, int targetHeight, int targetStride,
        CachedKeyPill pill, int destX, int destY, double opacity)
    {
        var opScale = (int)Math.Round(Math.Clamp(opacity, 0.0, 1.0) * 255.0);
        if (opScale <= 0 || targetWidth <= 0 || targetHeight <= 0 || targetStride < (long)targetWidth * 4) return;
        if ((long)targetStride * targetHeight > target.Length) return;

        var startX = Math.Max(0, -destX);
        var startY = Math.Max(0, -destY);
        var endX = Math.Min(pill.PixelWidth, targetWidth - destX);
        var endY = Math.Min(pill.PixelHeight, targetHeight - destY);
        if (startX >= endX || startY >= endY) return;

        var src = pill.Pixels;
        var srcStride = pill.PixelWidth * 4;
        if (opScale == 255)
        {
            for (var sy = startY; sy < endY; sy++)
            {
                var srcRow = sy * srcStride;
                var dstRow = (destY + sy) * targetStride;
                for (var sx = startX; sx < endX; sx++)
                {
                    var s = srcRow + sx * 4;
                    var alpha = src[s + 3];
                    if (alpha == 0) continue;
                    var d = dstRow + (destX + sx) * 4;
                    if (alpha == 255)
                    {
                        target[d] = src[s];
                        target[d + 1] = src[s + 1];
                        target[d + 2] = src[s + 2];
                        target[d + 3] = 255;
                    }
                    else
                    {
                        var inv = 255 - alpha;
                        target[d] = (byte)Math.Min(255, src[s] + (target[d] * inv + 127) / 255);
                        target[d + 1] = (byte)Math.Min(255, src[s + 1] + (target[d + 1] * inv + 127) / 255);
                        target[d + 2] = (byte)Math.Min(255, src[s + 2] + (target[d + 2] * inv + 127) / 255);
                        target[d + 3] = 255;
                    }
                }
            }
            return;
        }

        for (var sy = startY; sy < endY; sy++)
        {
            var srcRow = sy * srcStride;
            var dstRow = (destY + sy) * targetStride;
            for (var sx = startX; sx < endX; sx++)
            {
                var s = srcRow + sx * 4;
                var srcAlpha = src[s + 3];
                if (srcAlpha == 0) continue;
                var effAlpha = (srcAlpha * opScale + 127) / 255;
                if (effAlpha == 0) continue;
                var inv = 255 - effAlpha;
                var d = dstRow + (destX + sx) * 4;
                target[d] = (byte)Math.Min(255, (src[s] * opScale + 127) / 255 + (target[d] * inv + 127) / 255);
                target[d + 1] = (byte)Math.Min(255, (src[s + 1] * opScale + 127) / 255 + (target[d + 1] * inv + 127) / 255);
                target[d + 2] = (byte)Math.Min(255, (src[s + 2] * opScale + 127) / 255 + (target[d + 2] * inv + 127) / 255);
                target[d + 3] = 255;
            }
        }
    }

    private void EnsureFont(int size)
    {
        if (!_font.IsNull && _fontSize == size) return;
        if (!_font.IsNull) PInvoke.DeleteObject(_font);
        var font = new LOGFONTW
        {
            lfHeight = -size,
            lfWeight = 700,
            lfCharSet = FONT_CHARSET.DEFAULT_CHARSET,
            lfQuality = FONT_QUALITY.ANTIALIASED_QUALITY, // 灰度抗锯齿：ClearType 的彩边会被编码器放大
            lfPitchAndFamily = 1 | 0x30, // FIXED_PITCH | FF_MODERN
        };
        "Consolas".AsSpan().CopyTo(font.lfFaceName.AsSpan());
        _font = PInvoke.CreateFontIndirect(&font);
        _fontSize = size;
    }

    public void Dispose()
    {
        ClearKeyPillCache();
        if (!_font.IsNull) PInvoke.DeleteObject(_font);
        _font = default;
        _fontSize = 0;
    }
}
