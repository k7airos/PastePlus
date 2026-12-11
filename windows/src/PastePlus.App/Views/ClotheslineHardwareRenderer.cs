using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace PastePlus.App.Views;

/// <summary>
/// 晾衣架 5 套主题定制横杆渲染器与悬挂件预烘焙位图共享缓存（对齐 macOS <c>dfaec04</c> + <c>d85b1ed</c>）。
/// <list type="bullet">
/// <item>悬挂件：按 <c>(ThemeStyle, PaletteId, Selected, DpiBucket)</c> 预烘焙为共享 <see cref="WriteableBitmap"/>，
/// 全部卡片共享同一份位图，彻底避免 20+ 卡片各自重复矢量重绘；提供 <see cref="ClearCache"/> 供隐藏 2s 空闲回收调用。</item>
/// <item>视口横杆：使用双缓冲 WinUI <see cref="PathGeometry"/> + <see cref="QuadraticBezierSegment"/>，
/// 零 Win2D/SkiaSharp 依赖、零原生对象高频分配，随悬链下垂实时更新。</item>
/// </list>
/// </summary>
internal static class ClotheslineHardwareRenderer
{
    private readonly record struct FastenerCacheKey(
        ThemeStyle Style,
        ThemePaletteId PaletteId,
        bool Selected,
        int DpiBucket,
        byte BgBaseAlpha,
        byte BgElevatedAlpha,
        byte BgHighlightAlpha,
        byte BgHoverAlpha);

    private const int MaxCacheEntries = 32;
    private static readonly Dictionary<FastenerCacheKey, WriteableBitmap> FastenerCache = [];

    /// <summary>获取共享预烘焙悬挂件位图；命中缓存时直接复用，零重复栅格化。</summary>
    public static WriteableBitmap GetFastenerBitmap(Palette palette, bool selected, double scale)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var bucket = ClotheslineFastenerRasterizer.DpiBucket(scale);
        var key = new FastenerCacheKey(
            palette.Style,
            palette.PaletteId,
            selected,
            bucket,
            palette.BgBase.A,
            palette.BgElevated.A,
            palette.BgHighlight.A,
            palette.BgHover.A);
        if (FastenerCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        if (FastenerCache.Count >= MaxCacheEntries)
        {
            FastenerCache.Clear();
        }

        var tokens = ResolveFastenerTokens(palette, selected);
        var rendered = ClotheslineFastenerRasterizer.RenderForBucket(tokens, bucket);
        var bitmap = new WriteableBitmap(rendered.Width, rendered.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(rendered.BgraPixels, 0, rendered.BgraPixels.Length);
        }
        bitmap.Invalidate();
        FastenerCache[key] = bitmap;
        return bitmap;
    }

    /// <summary>清空共享悬挂件位图缓存（供隐藏 2s 空闲内存回收与窗口销毁调用）。</summary>
    public static void ClearCache() => FastenerCache.Clear();

    /// <summary>将当前主题 <see cref="Palette"/> 映射为 5 套悬挂件语义令牌（与 macOS <c>PanelDesign.Clothesline.fastenerTokens</c> 1:1 对齐）。</summary>
    public static FastenerRenderTokens ResolveFastenerTokens(Palette p, bool isSelected)
    {
        var style = ClotheslineHardware.FastenerStyleFor(p.Style);
        var hangDrop = ClotheslineHardware.HangDropOffset(p.Style);
        var isDark = p.IsDark;

        static Rgba32 ToRgba(Color c) => new(c.R, c.G, c.B, c.A);
        static Rgba32 Rgb(double r, double g, double b, double a = 1.0) => new(
            (byte)Math.Clamp((int)Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round(b * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a * 255.0), 0, 255));
        static Rgba32 White(double a) => Rgb(1.0, 1.0, 1.0, a);
        static Rgba32 Black(double a) => Rgb(0.0, 0.0, 0.0, a);
        static Rgba32 Gray(double w, double a = 1.0) => Rgb(w, w, w, a);

        var accent = ToRgba(p.Accent);
        var accentSecondary = ToRgba(p.AccentSecondary);
        var accentForeground = ToRgba(p.AccentForeground);
        var bgBase = ToRgba(p.BgBase);
        var bgElevated = ToRgba(p.BgElevated);
        var bgHighlight = ToRgba(p.BgHighlight);
        var bgHover = ToRgba(p.BgHover);
        var border = ToRgba(p.Border);
        var borderSubtle = ToRgba(p.BorderSubtle);
        var textPrimary = ToRgba(p.TextPrimary);
        var warning = ToRgba(p.Warning);

        return style switch
        {
            ClotheslineFastenerStyle.KnottedCord => new FastenerRenderTokens(
                Style: style,
                HangDropOffset: hangDrop,
                IsSelected: isSelected,
                PrimaryColor: isSelected ? accent : (isDark ? Rgb(0.78, 0.65, 0.48) : Rgb(0.68, 0.52, 0.34)),
                SecondaryColor: isSelected ? accent.WithAlpha(0.68) : (isDark ? Rgb(0.52, 0.41, 0.28) : Rgb(0.48, 0.35, 0.21)),
                HighlightColor: White(isSelected ? 0.55 : (isDark ? 0.28 : 0.42)),
                HardwareColor: isSelected ? accent : (isDark ? Gray(0.74) : Gray(0.46)),
                HardwareAccentColor: isSelected ? accentForeground : White(0.65),
                BorderColor: Black(isDark ? 0.52 : 0.30),
                CavityColor: bgBase.WithAlpha(0.92),
                ShadowColor: Black(isSelected ? 0.34 : 0.24),
                ShadowRadius: 1.6,
                ShadowOffsetX: 0.0,
                ShadowOffsetY: 1.2),

            ClotheslineFastenerStyle.DualCables => new FastenerRenderTokens(
                Style: style,
                HangDropOffset: hangDrop,
                IsSelected: isSelected,
                PrimaryColor: isSelected ? accent : (isDark ? White(0.58) : Gray(0.42, 0.65)),
                SecondaryColor: isSelected ? accentSecondary : (isDark ? White(0.26) : White(0.88)),
                HighlightColor: White(isSelected ? 0.85 : (isDark ? 0.65 : 0.96)),
                HardwareColor: isSelected ? accent : (isDark ? White(0.45) : Gray(0.55)),
                HardwareAccentColor: isSelected ? accentSecondary : accent.WithAlpha(0.55),
                BorderColor: isSelected ? White(0.75) : (isDark ? White(0.32) : Black(0.22)),
                CavityColor: Black(isDark ? 0.55 : 0.22),
                ShadowColor: Black(isSelected ? 0.26 : 0.16),
                ShadowRadius: 2.0,
                ShadowOffsetX: 0.0,
                ShadowOffsetY: 1.0),

            ClotheslineFastenerStyle.TacticalLanyard => new FastenerRenderTokens(
                Style: style,
                HangDropOffset: hangDrop,
                IsSelected: isSelected,
                PrimaryColor: isSelected ? accent : bgHover,
                SecondaryColor: isSelected ? accent.WithAlpha(0.76) : bgBase,
                HighlightColor: isSelected ? accentForeground : accentSecondary,
                HardwareColor: isSelected ? accentForeground : accentSecondary,
                HardwareAccentColor: isSelected ? accentForeground : accent,
                BorderColor: isSelected ? accent : accentSecondary.WithAlpha(0.85),
                CavityColor: bgBase,
                ShadowColor: Black(isSelected ? 0.44 : 0.34),
                ShadowRadius: 2.0,
                ShadowOffsetX: 0.0,
                ShadowOffsetY: 1.5),

            ClotheslineFastenerStyle.PixelHook => new FastenerRenderTokens(
                Style: style,
                HangDropOffset: hangDrop,
                IsSelected: isSelected,
                PrimaryColor: isSelected ? accent : bgHover,
                SecondaryColor: isSelected ? warning : bgHighlight,
                HighlightColor: isSelected ? White(0.55) : borderSubtle,
                HardwareColor: isSelected ? accentForeground : accentSecondary,
                HardwareAccentColor: isSelected ? accent : accentSecondary,
                BorderColor: border,
                CavityColor: bgBase,
                ShadowColor: border,
                ShadowRadius: 0.0,
                ShadowOffsetX: 2.0,
                ShadowOffsetY: 2.0),

            ClotheslineFastenerStyle.BrutalTack => new FastenerRenderTokens(
                Style: style,
                HangDropOffset: hangDrop,
                IsSelected: isSelected,
                PrimaryColor: isSelected ? accent : bgElevated,
                SecondaryColor: isSelected ? accentForeground : bgHighlight,
                HighlightColor: isSelected ? accentForeground : textPrimary,
                HardwareColor: isSelected ? accentForeground : textPrimary,
                HardwareAccentColor: accent,
                BorderColor: textPrimary,
                CavityColor: textPrimary,
                ShadowColor: Rgba32.Transparent,
                ShadowRadius: 0.0,
                ShadowOffsetX: 0.0,
                ShadowOffsetY: 0.0),

            _ => ResolveFastenerTokens(Palette.Ink, isSelected),
        };
    }

    internal static Color GrayColor(double white, double alpha = 1.0)
    {
        var w = (byte)Math.Clamp((int)Math.Round(white * 255.0), 0, 255);
        var a = (byte)Math.Clamp((int)Math.Round(alpha * 255.0), 0, 255);
        return Color.FromArgb(a, w, w, w);
    }

    internal static Color WhiteColor(double alpha) => GrayColor(1.0, alpha);
    internal static Color BlackColor(double alpha) => GrayColor(0.0, alpha);
}

/// <summary>
/// 视口级单根连续悬链横杆 + 5 套主题专属端帽（固定在视口层，不随卡片滚动）。
/// 使用二次贝塞尔精确表达 <c>y(u) = 4 * sag * u * (1 - u)</c>（控制点 <c>y = 2 * sag</c>），
/// 双缓冲复用 <see cref="PathGeometry"/>，每次下垂更新零视觉树重建。
/// </summary>
internal sealed class ClotheslineViewportRailView
{
    private readonly Palette _palette;
    private readonly ClotheslineRailStyle _railStyle;
    private readonly double _thickness;
    private readonly double _topOffset;
    private readonly double _shadowHeight;
    private readonly Canvas _canvas;

    // 连续弧线样式的双缓冲几何（按样式按需初始化）
    private readonly List<RibbonLayer> _ribbons = [];
    private readonly List<CurveLayer> _curves = [];

    // 刻度/加强筋/像素铁链等离散图元的双缓冲路径
    private readonly List<TiledRectLayer> _tiledLayers = [];

    private double _lastWidth = -1;
    private double _lastSag = -1;
    private double _lastPixelChainWidth = -1;
    private double _lastPixelChainQuantizedSag = double.NaN;

    public ClotheslineViewportRailView(Palette palette)
    {
        _palette = palette;
        _railStyle = ClotheslineHardware.RailStyleFor(palette.Style);
        _thickness = ClotheslineHardware.RodVisualThickness(palette.Style);
        _topOffset = ClotheslineHardware.RodTopOffset(palette.Style);
        _shadowHeight = ClotheslineHardware.RodShadowHeight(palette.Style);

        var canvasHeight = ClotheslineRailSoftness.MaxSag + 6.0 + _thickness + _shadowHeight + 2.0;
        _canvas = new Canvas
        {
            Height = canvasHeight,
            Margin = new Thickness(0, _topOffset, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        BuildRailLayers();

        var (_, finialH) = ClotheslineHardware.FinialSize(palette.Style);
        var finialTop = ClotheslineHardware.RodCenterY - finialH * 0.5;
        var leftFinial = BuildFinial(isLeading: true);
        leftFinial.HorizontalAlignment = HorizontalAlignment.Left;
        leftFinial.VerticalAlignment = VerticalAlignment.Top;
        leftFinial.Margin = new Thickness(4, finialTop, 0, 0);

        var rightFinial = BuildFinial(isLeading: false);
        rightFinial.HorizontalAlignment = HorizontalAlignment.Right;
        rightFinial.VerticalAlignment = VerticalAlignment.Top;
        rightFinial.Margin = new Thickness(0, finialTop, 4, 0);

        Root = new Grid
        {
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = Math.Max(ClotheslineLayout.RailHeight, _topOffset + canvasHeight),
            IsHitTestVisible = false,
        };
        Root.Children.Add(_canvas);
        Root.Children.Add(leftFinial);
        Root.Children.Add(rightFinial);
    }

    public Grid Root { get; }

    /// <summary>更新视口宽度与中心悬链下垂深度（DIP）。无实质变化时跳过重绘。</summary>
    public void Update(double viewportWidth, double sag)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= ClotheslineRailSoftness.AnchorInset * 2.0 + 2.0)
        {
            return;
        }
        var clampedSag = double.IsFinite(sag) ? Math.Clamp(sag, 0.0, ClotheslineRailSoftness.MaxSag + 6.0) : 0.0;
        if (Math.Abs(viewportWidth - _lastWidth) < 0.5 && Math.Abs(clampedSag - _lastSag) < 0.05)
        {
            return;
        }
        _lastWidth = viewportWidth;
        _lastSag = clampedSag;

        var startX = ClotheslineRailSoftness.AnchorInset;
        var endX = viewportWidth - ClotheslineRailSoftness.AnchorInset;

        foreach (var ribbon in _ribbons)
        {
            ribbon.Update(startX, endX, clampedSag);
        }
        foreach (var curve in _curves)
        {
            curve.Update(startX, endX, clampedSag);
        }

        if (_railStyle == ClotheslineRailStyle.CyberTrack)
        {
            UpdateCyberTrackDetails(viewportWidth, startX, endX, clampedSag);
        }
        else if (_railStyle == ClotheslineRailStyle.PixelChain)
        {
            UpdatePixelChain(viewportWidth, startX, endX, clampedSag);
        }
        else if (_railStyle == ClotheslineRailStyle.BrutalBeam)
        {
            UpdateBrutalRibs(viewportWidth, startX, endX, clampedSag);
        }
    }

    private void BuildRailLayers()
    {
        var p = _palette;
        var isDark = p.IsDark;

        switch (_railStyle)
        {
            case ClotheslineRailStyle.BrushedMetal:
            {
                // 悬链弯曲时 RelativeToBoundingBox 垂直渐变会被整段垂度外接盒拉长变形，
                // 改用沿二次悬链等厚贴合的分层实色/半透明带，确保 0%–100% 软硬度下金属明暗与投影一致。
                if (_shadowHeight > 0)
                {
                    AddRibbon(_thickness, _thickness + _shadowHeight * 0.36,
                        Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.16)));
                    AddRibbon(_thickness + _shadowHeight * 0.36, _thickness + _shadowHeight * 0.72,
                        Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.07)));
                }
                AddRibbon(0, _thickness, Palette.Brush(ClotheslineHardwareRenderer.GrayColor(isDark ? 0.56 : 0.80)));
                AddRibbon(0, _thickness * 0.36, Palette.Brush(ClotheslineHardwareRenderer.GrayColor(isDark ? 0.72 : 0.95)));
                AddRibbon(_thickness * 0.66, _thickness, Palette.Brush(ClotheslineHardwareRenderer.GrayColor(isDark ? 0.38 : 0.58)));
                AddCurve(0.4, 0.6, Palette.Brush(ClotheslineHardwareRenderer.WhiteColor(isDark ? 0.45 : 0.85)));
                AddCurve(_thickness - 0.4, 0.6, Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.28)));
                break;
            }

            case ClotheslineRailStyle.GlassTube:
            {
                if (_shadowHeight > 0)
                {
                    AddRibbon(_thickness, _thickness + _shadowHeight * 0.65,
                        Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.20 * 0.42)));
                }
                AddRibbon(0, _thickness, Palette.Brush(p.BgElevated));
                AddRibbon(0, _thickness * 0.38, Palette.Brush(ClotheslineHardwareRenderer.WhiteColor(isDark ? 0.22 : 0.74)));
                AddRibbon(_thickness * 0.66, _thickness, Palette.Brush(isDark
                    ? ClotheslineHardwareRenderer.BlackColor(0.28)
                    : Palette.Alpha(p.Border, 0.44)));
                AddRibbon(0.4, 2.0, Palette.Brush(ClotheslineHardwareRenderer.WhiteColor(isDark ? 0.42 : 0.92)));
                AddRibbon(_thickness - 2.2, _thickness - 0.4, Palette.Brush(p.AccentSecondary, isDark ? 0.24 : 0.16));
                AddCurve(0.4, 0.5, Palette.Brush(ClotheslineHardwareRenderer.WhiteColor(isDark ? 0.42 : 0.92)));
                AddCurve(_thickness - 0.4, 0.5, Palette.Brush(isDark ? ClotheslineHardwareRenderer.BlackColor(0.40) : Palette.Alpha(p.Border, 0.45)));
                break;
            }

            case ClotheslineRailStyle.CyberTrack:
            {
                if (_shadowHeight > 0)
                {
                    AddRibbon(_thickness, _thickness + _shadowHeight * 0.60,
                        Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.34 * 0.65)));
                }
                AddRibbon(0, _thickness, Palette.Brush(p.BgElevated));
                AddRibbon(_thickness * 0.55, _thickness, Palette.Brush(p.BgBase, 0.78));
                AddRibbon(2.5, Math.Max(3.5, _thickness - 2.5), Palette.Brush(p.BgBase, 0.92));
                AddCurve(0.5, 1.0, Palette.Brush(p.AccentSecondary, 0.85));
                AddCurve(_thickness - 0.4, 0.8, Palette.Brush(p.Border));
                // 0: 刻度竖线（border @0.85），1: 中央脉冲短条（accent @0.90）
                AddTiledLayer(Palette.Brush(p.Border, 0.85));
                AddTiledLayer(Palette.Brush(p.Accent, 0.90));
                break;
            }

            case ClotheslineRailStyle.PixelChain:
            {
                // 0: 硬阴影, 1: 链节主体(bgElevated), 2: 顶部高光(borderSubtle),
                // 3: 底部压暗(border), 4: 链环亮面(bgHover), 5: 链环孔洞(bgBase), 6: 连接扣(border)
                AddTiledLayer(Palette.Brush(p.Border, 0.65));
                AddTiledLayer(Palette.Brush(p.BgElevated));
                AddTiledLayer(Palette.Brush(p.BorderSubtle));
                AddTiledLayer(Palette.Brush(p.Border));
                AddTiledLayer(Palette.Brush(p.BgHover));
                AddTiledLayer(Palette.Brush(p.BgBase));
                AddTiledLayer(Palette.Brush(p.Border));
                break;
            }

            case ClotheslineRailStyle.BrutalBeam:
            {
                AddRibbon(1.8, _thickness - 1.8, Palette.Brush(p.BgElevated));
                AddRibbon(0, 2.0, Palette.Brush(p.TextPrimary));
                AddRibbon(_thickness - 2.0, _thickness, Palette.Brush(p.TextPrimary));
                // 0: 垂直加强筋（textPrimary @0.34 / 0.25）
                AddTiledLayer(Palette.Brush(p.TextPrimary, isDark ? 0.34 : 0.25));
                break;
            }
        }
    }

    private void UpdateCyberTrackDetails(double width, double startX, double endX, double sag)
    {
        var ticks = _tiledLayers[0].Begin();
        var dashes = _tiledLayers[1].Begin();
        const double step = 19.0;
        var tickIndex = 0;
        for (var x = startX + 8.0; x < endX - 10.0; x += step)
        {
            var dy = SagAt(x, width, sag);
            ticks.AddRect(x, dy + 2.5, 1.0, 3.0);
            if (tickIndex % 2 == 0 && x + 9.0 < endX)
            {
                var dashY = SagAt(x + 6.0, width, sag) + _thickness * 0.5 - 0.75;
                dashes.AddRect(x + 4.0, dashY, 4.0, 1.5);
            }
            tickIndex++;
        }
        _tiledLayers[0].Commit();
        _tiledLayers[1].Commit();
    }

    private void UpdatePixelChain(double width, double startX, double endX, double sag)
    {
        // 像素链节的垂度按 2 DIP 阶梯量化，0.5 DIP 级别以下的变化几乎不改变像素阶梯，跳过高频弹簧帧重绘。
        var quantizedSag = sag <= 0.05 ? 0.0 : Math.Round(sag * 2.0) * 0.5;
        if (Math.Abs(width - _lastPixelChainWidth) < 0.5 && quantizedSag == _lastPixelChainQuantizedSag)
        {
            return;
        }
        _lastPixelChainWidth = width;
        _lastPixelChainQuantizedSag = quantizedSag;

        var shadow = _tiledLayers[0].Begin();
        var body = _tiledLayers[1].Begin();
        var topHi = _tiledLayers[2].Begin();
        var bottomEdge = _tiledLayers[3].Begin();
        var ringOuter = _tiledLayers[4].Begin();
        var ringHole = _tiledLayers[5].Begin();
        var connector = _tiledLayers[6].Begin();

        // 对连续 4 层（shadow/body/topHi/bottomEdge）按相同量化高度 qy 合并水平游程，减少 ~80% 矩形图元数。
        var hasRun = false;
        var runStartX = 0.0;
        var runWidth = 0.0;
        var runQy = 0.0;

        void FlushContinuousRun()
        {
            if (!hasRun || runWidth <= 0) return;
            if (_shadowHeight > 0)
            {
                shadow.AddRect(runStartX, runQy + _thickness, runWidth, _shadowHeight);
            }
            body.AddRect(runStartX, runQy, runWidth, _thickness);
            topHi.AddRect(runStartX, runQy, runWidth, 2.0);
            bottomEdge.AddRect(runStartX, runQy + _thickness - 2.0, runWidth, 2.0);
        }

        const double period = 10.0;
        for (var x = startX; x < endX; x += period)
        {
            var segW = Math.Min(period, endX - x);
            var centerX = x + segW * 0.5;
            var qy = Math.Round(SagAt(centerX, width, quantizedSag) / 2.0) * 2.0;

            if (!hasRun)
            {
                hasRun = true;
                runStartX = x;
                runWidth = segW;
                runQy = qy;
            }
            else if (qy == runQy)
            {
                runWidth += segW;
            }
            else
            {
                FlushContinuousRun();
                runStartX = x;
                runWidth = segW;
                runQy = qy;
            }

            if (segW >= 8.0)
            {
                ringOuter.AddRect(x, qy + 2.0, 8.0, 4.0);
                ringHole.AddRect(x + 2.0, qy + 3.0, 4.0, 2.0);
                if (segW > 8.0)
                {
                    connector.AddRect(x + 8.0, qy + 2.0, segW - 8.0, 4.0);
                }
            }
        }
        FlushContinuousRun();

        for (var i = 0; i < _tiledLayers.Count; i++)
        {
            _tiledLayers[i].Commit();
        }
    }

    private void UpdateBrutalRibs(double width, double startX, double endX, double sag)
    {
        var ribs = _tiledLayers[0].Begin();
        var ribHeight = Math.Max(0.0, _thickness - 4.0);
        const double step = 19.0;
        for (var x = startX + 8.0; x < endX - 6.0; x += step)
        {
            var dy = SagAt(x + 1.0, width, sag);
            ribs.AddRect(x, dy + 2.0, 2.0, ribHeight);
        }
        _tiledLayers[0].Commit();
    }

    private static double SagAt(double x, double width, double sag) =>
        sag > 0.05 ? ClotheslineRailSoftness.CatenaryOffsetY(x, width, sag) : 0.0;

    private FrameworkElement BuildFinial(bool isLeading)
    {
        var p = _palette;
        var isDark = p.IsDark;
        var (w, h) = ClotheslineHardware.FinialSize(p.Style);

        switch (_railStyle)
        {
            case ClotheslineRailStyle.BrushedMetal:
            {
                var sphere = new Ellipse
                {
                    Width = w,
                    Height = h,
                    Fill = new RadialGradientBrush
                    {
                        Center = new Point(0.35, 0.30),
                        GradientOrigin = new Point(0.35, 0.30),
                        RadiusX = 9.0 / 14.0,
                        RadiusY = 9.0 / 14.0,
                        GradientStops =
                        {
                            new GradientStop { Color = ClotheslineHardwareRenderer.GrayColor(isDark ? 0.76 : 0.98), Offset = 0 },
                            new GradientStop { Color = ClotheslineHardwareRenderer.GrayColor(isDark ? 0.44 : 0.60), Offset = 1 },
                        },
                    },
                    Stroke = Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.25)),
                    StrokeThickness = 0.7,
                };
                var collar = new Rectangle
                {
                    Width = 2.5,
                    Height = 8,
                    Fill = Palette.Brush(ClotheslineHardwareRenderer.BlackColor(0.28)),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, IsHitTestVisible = false };
                if (!isLeading) row.Children.Add(collar);
                row.Children.Add(sphere);
                if (isLeading) row.Children.Add(collar);
                return row;
            }

            case ClotheslineRailStyle.GlassTube:
            {
                var orb = new Ellipse
                {
                    Width = w,
                    Height = h,
                    Fill = new RadialGradientBrush
                    {
                        Center = new Point(0.35, 0.30),
                        GradientOrigin = new Point(0.35, 0.30),
                        RadiusX = 10.0 / 16.0,
                        RadiusY = 10.0 / 16.0,
                        GradientStops =
                        {
                            new GradientStop { Color = isDark ? ClotheslineHardwareRenderer.WhiteColor(0.38) : ClotheslineHardwareRenderer.WhiteColor(0.96), Offset = 0 },
                            new GradientStop { Color = isDark ? p.BgElevated : p.Border, Offset = 1 },
                        },
                    },
                    Stroke = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = ClotheslineHardwareRenderer.WhiteColor(isDark ? 0.48 : 0.96), Offset = 0 },
                            new GradientStop { Color = Palette.Alpha(p.AccentSecondary, 0.35), Offset = 1 },
                        },
                    },
                    StrokeThickness = 1.2,
                };
                var core = new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = Palette.Brush(p.Accent, isDark ? 0.55 : 0.35),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 4),
                };
                var host = new Grid { Width = w, Height = h, IsHitTestVisible = false };
                host.Children.Add(orb);
                host.Children.Add(core);
                return host;
            }

            case ClotheslineRailStyle.CyberTrack:
            {
                var accentBar = new Rectangle
                {
                    Width = 3,
                    Height = h,
                    Fill = Palette.Brush(p.Accent),
                    HorizontalAlignment = isLeading ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                };
                var led = new Ellipse
                {
                    Width = 3.5,
                    Height = 3.5,
                    Fill = Palette.Brush(p.Danger),
                    HorizontalAlignment = isLeading ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = isLeading ? new Thickness(0, 0, 4, 0) : new Thickness(4, 0, 0, 0),
                };
                var content = new Grid();
                content.Children.Add(accentBar);
                content.Children.Add(led);
                return new Border
                {
                    Width = w,
                    Height = h,
                    CornerRadius = new CornerRadius(3),
                    Background = VerticalGradient(p.BgHover, p.BgBase),
                    BorderBrush = Palette.Brush(p.AccentSecondary),
                    BorderThickness = new Thickness(1.1),
                    IsHitTestVisible = false,
                    Child = content,
                };
            }

            case ClotheslineRailStyle.PixelChain:
            {
                var content = new Grid();
                // 2px 像素斜面高光/阴影
                content.Children.Add(new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Top, Fill = Palette.Brush(p.BorderSubtle) });
                content.Children.Add(new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Fill = Palette.Brush(p.Border) });
                content.Children.Add(new Rectangle { Width = 2, HorizontalAlignment = HorizontalAlignment.Left, Fill = Palette.Brush(p.BorderSubtle) });
                content.Children.Add(new Rectangle { Width = 2, HorizontalAlignment = HorizontalAlignment.Right, Fill = Palette.Brush(p.Border) });
                content.Children.Add(new Rectangle
                {
                    Width = 4,
                    Height = 4,
                    Fill = Palette.Brush(p.Accent),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var block = new Border
                {
                    Width = w,
                    Height = h,
                    Background = Palette.Brush(p.BgHighlight),
                    BorderBrush = Palette.Brush(p.Border),
                    BorderThickness = new Thickness(1),
                    Child = content,
                };
                var shadow = new Rectangle
                {
                    Width = w,
                    Height = h,
                    Fill = Palette.Brush(p.Border),
                    Margin = new Thickness(2, 2, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                var host = new Grid { Width = w + 2, Height = h + 2, IsHitTestVisible = false };
                host.Children.Add(shadow);
                block.HorizontalAlignment = HorizontalAlignment.Left;
                block.VerticalAlignment = VerticalAlignment.Top;
                host.Children.Add(block);
                return host;
            }

            case ClotheslineRailStyle.BrutalBeam:
            default:
                return new Border
                {
                    Width = w,
                    Height = h,
                    Background = Palette.Brush(p.Accent),
                    BorderBrush = Palette.Brush(p.TextPrimary),
                    BorderThickness = new Thickness(2),
                    IsHitTestVisible = false,
                };
        }
    }

    private void AddRibbon(double topY, double bottomY, Brush fill)
    {
        var layer = new RibbonLayer(topY, bottomY, fill);
        _ribbons.Add(layer);
        _canvas.Children.Add(layer.Path);
    }

    private void AddCurve(double baseY, double strokeThickness, Brush stroke)
    {
        var layer = new CurveLayer(baseY, strokeThickness, stroke);
        _curves.Add(layer);
        _canvas.Children.Add(layer.Path);
    }

    private void AddTiledLayer(Brush fill)
    {
        var layer = new TiledRectLayer(fill);
        _tiledLayers.Add(layer);
        _canvas.Children.Add(layer.Path);
    }

    private static LinearGradientBrush VerticalGradient(params Color[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
        };
        if (stops.Length == 1)
        {
            brush.GradientStops.Add(new GradientStop { Color = stops[0], Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = stops[0], Offset = 1 });
        }
        else
        {
            for (var i = 0; i < stops.Length; i++)
            {
                brush.GradientStops.Add(new GradientStop
                {
                    Color = stops[i],
                    Offset = i / (double)(stops.Length - 1),
                });
            }
        }
        return brush;
    }

    /// <summary>双缓冲闭合二次悬链带状路径（顶部与底部各 1 段二次贝塞尔，精确等价 4*sag*u*(1-u)）。</summary>
    private sealed class RibbonLayer
    {
        private readonly double _topY;
        private readonly double _bottomY;
        private readonly Buffer[] _buffers = [new(), new()];
        private int _front;

        public RibbonLayer(double topY, double bottomY, Brush fill)
        {
            _topY = topY;
            _bottomY = bottomY;
            Path = new Path { Fill = fill, IsHitTestVisible = false };
        }

        public Path Path { get; }

        public void Update(double startX, double endX, double sag)
        {
            var back = _front == 0 ? 1 : 0;
            _buffers[back].Set(startX, endX, _topY, _bottomY, sag);
            _front = back;
            Path.Data = _buffers[back].Geometry;
        }

        private sealed class Buffer
        {
            private readonly PathFigure _figure;
            private readonly QuadraticBezierSegment _topCurve = new();
            private readonly LineSegment _rightEdge = new();
            private readonly QuadraticBezierSegment _bottomCurve = new();

            public Buffer()
            {
                _figure = new PathFigure { IsClosed = true, IsFilled = true };
                _figure.Segments.Add(_topCurve);
                _figure.Segments.Add(_rightEdge);
                _figure.Segments.Add(_bottomCurve);
                Geometry = new PathGeometry();
                Geometry.Figures.Add(_figure);
            }

            public PathGeometry Geometry { get; }

            public void Set(double startX, double endX, double topY, double bottomY, double sag)
            {
                var midX = (startX + endX) * 0.5;
                var ctrlSag = 2.0 * sag;
                _figure.StartPoint = new Point(startX, topY);
                _topCurve.Point1 = new Point(midX, topY + ctrlSag);
                _topCurve.Point2 = new Point(endX, topY);
                _rightEdge.Point = new Point(endX, bottomY);
                _bottomCurve.Point1 = new Point(midX, bottomY + ctrlSag);
                _bottomCurve.Point2 = new Point(startX, bottomY);
            }
        }
    }

    /// <summary>双缓冲开放二次悬链描边路径。</summary>
    private sealed class CurveLayer
    {
        private readonly double _baseY;
        private readonly Buffer[] _buffers = [new(), new()];
        private int _front;

        public CurveLayer(double baseY, double strokeThickness, Brush stroke)
        {
            _baseY = baseY;
            Path = new Path
            {
                Stroke = stroke,
                StrokeThickness = strokeThickness,
                IsHitTestVisible = false,
            };
        }

        public Path Path { get; }

        public void Update(double startX, double endX, double sag)
        {
            var back = _front == 0 ? 1 : 0;
            _buffers[back].Set(startX, endX, _baseY, sag);
            _front = back;
            Path.Data = _buffers[back].Geometry;
        }

        private sealed class Buffer
        {
            private readonly PathFigure _figure;
            private readonly QuadraticBezierSegment _curve = new();

            public Buffer()
            {
                _figure = new PathFigure { IsClosed = false, IsFilled = false };
                _figure.Segments.Add(_curve);
                Geometry = new PathGeometry();
                Geometry.Figures.Add(_figure);
            }

            public PathGeometry Geometry { get; }

            public void Set(double startX, double endX, double baseY, double sag)
            {
                var midX = (startX + endX) * 0.5;
                _figure.StartPoint = new Point(startX, baseY);
                _curve.Point1 = new Point(midX, baseY + 2.0 * sag);
                _curve.Point2 = new Point(endX, baseY);
            }
        }
    }

    /// <summary>双缓冲离散矩形集合路径（用于赛博刻度、粗野加强筋、像素铁链链节），复用池化 <see cref="RectangleGeometry"/>。</summary>
    private sealed class TiledRectLayer
    {
        private readonly RectBuffer[] _buffers = [new(), new()];
        private int _front;
        private int _pendingBack;

        public TiledRectLayer(Brush fill)
        {
            Path = new Path { Fill = fill, IsHitTestVisible = false };
        }

        public Path Path { get; }

        public RectBuffer Begin()
        {
            _pendingBack = _front == 0 ? 1 : 0;
            var buffer = _buffers[_pendingBack];
            buffer.Reset();
            return buffer;
        }

        public void Commit()
        {
            var buffer = _buffers[_pendingBack];
            buffer.Finish();
            _front = _pendingBack;
            Path.Data = buffer.Group;
        }

        public sealed class RectBuffer
        {
            private readonly List<RectangleGeometry> _pool = [];
            private int _count;

            public GeometryGroup Group { get; } = new() { FillRule = FillRule.Nonzero };

            public void Reset() => _count = 0;

            public void AddRect(double x, double y, double w, double h)
            {
                if (w <= 0 || h <= 0) return;
                RectangleGeometry geom;
                if (_count < _pool.Count)
                {
                    geom = _pool[_count];
                }
                else
                {
                    geom = new RectangleGeometry();
                    _pool.Add(geom);
                }
                geom.Rect = new Rect(x, y, w, h);
                if (_count >= Group.Children.Count)
                {
                    Group.Children.Add(geom);
                }
                _count++;
            }

            public void Finish()
            {
                while (Group.Children.Count > _count)
                {
                    Group.Children.RemoveAt(Group.Children.Count - 1);
                }
            }
        }
    }
}
