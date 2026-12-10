using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Native.Windowing;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class HistoryWindow
{
    private Grid? _backdropLayer;
    private Image? _backdropImage;
    private Border? _backdropScrim;
    private SolidColorBrush? _backdropScrimBrush;
    private PanelBackdropImageStore? _backdropStore;
    private EventHandler? _backdropStoreChanged;
    private PanelBackdropSettings _backdropSettings = PanelBackdropSettings.Default;
    private Palette? _backdropPalette;
    private bool? _backdropReduceTransparencyOverride;
    private PanelBackdropCacheKey? _backdropAppliedKey;
    private int _backdropApplyGeneration;
    private bool _backdropActiveInCardBar;

    /// <summary>
    /// 同步历史面板的自定义背景图层级：
    /// <list type="bullet">
    /// <item>卡片栏模式：在 <c>_root</c> 最底层（index 0）放置背景图 <see cref="Image"/> 与主题可读性 scrim，
    /// 并同步压制窗口 <see cref="DesktopAcrylicBackdrop"/>（对齐 macOS <c>fcaf7ec</c> 语义），确保背景图清晰可见。</item>
    /// <item>晾衣架模式：保持 <c>_root</c> 全透明，仅按当前视口尺寸预热共享背景位图供单卡与工具条切片。</item>
    /// <item>停用或开启系统减弱透明度时：移除背景图层、清空位图引用并恢复默认窗口背景，零残影、零内存泄漏。</item>
    /// </list>
    /// </summary>
    internal void ApplyPanelBackdrop(
        PanelBackdropSettings settings,
        PanelBackdropImageStore store,
        Palette palette,
        bool? reduceTransparencyOverride = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(palette);
        if (_destroying) return;

        var clamped = (settings ?? PanelBackdropSettings.Default).Clamped();
        var reduceTransparency = reduceTransparencyOverride ?? IsBackdropReduceTransparencyEnabled();
        _backdropSettings = clamped;
        _backdropPalette = palette;
        _backdropReduceTransparencyOverride = reduceTransparencyOverride;

        if (!clamped.IsActive || reduceTransparency)
        {
            ClearPanelBackdrop(palette, store, clearStoreCache: false);
            return;
        }

        AttachBackdropStore(store);
        store.UpdateSettings(clamped);

        if (_clothesline)
        {
            RemoveCardBarBackdropLayer();
            RefreshPanelBackdropViewport(clamped, store);
            return;
        }

        // 对齐 macOS fcaf7ec：自定义背景图激活时暂停原生窗口亚克力，防止毛玻璃层遮挡或引入额外离屏混合开销。
        SuppressWindowAcrylicForBackdrop(palette);
        EnsureCardBarBackdropLayer();
        UpdateCardBarScrims(clamped, palette, reduceTransparency);
        _backdropActiveInCardBar = true;

        RefreshPanelBackdropViewport(clamped, store);
        SyncCardBarBackdropImageAsync(store);
    }

    /// <summary>在窗口显示、换屏或尺寸变化后按当前视口像素尺寸预热共享背景位图。</summary>
    public void RefreshPanelBackdropViewport(PanelBackdropSettings settings, PanelBackdropImageStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (_destroying) return;
        var clamped = (settings ?? PanelBackdropSettings.Default).Clamped();
        if (!clamped.IsActive) return;

        var (pixelW, pixelH) = ResolveBackdropViewportPixels();
        if (pixelW < 8 || pixelH < 8) return;
        store.Prepare(pixelW, pixelH, Math.Max(1.0, _scale));
    }

    /// <summary>
    /// 停用或卸载历史面板背景图：移除底层节点、释放 <see cref="Image.Source"/>、退订存储事件，
    /// 并在卡片栏模式下恢复主题原有的窗口背景材质（含流光玻璃的亚克力）。
    /// </summary>
    internal void ClearPanelBackdrop(
        Palette palette,
        PanelBackdropImageStore? store = null,
        bool clearStoreCache = false,
        bool releaseStoreReference = false)
    {
        ArgumentNullException.ThrowIfNull(palette);

        var targetStore = store ?? _backdropStore;
        _backdropApplyGeneration++;
        _backdropAppliedKey = null;
        _backdropSettings = PanelBackdropSettings.Default;
        _backdropPalette = null;
        _backdropReduceTransparencyOverride = null;
        DetachBackdropStore(releaseStoreReference);

        var wasActiveInCardBar = _backdropActiveInCardBar;
        _backdropActiveInCardBar = false;
        RemoveCardBarBackdropLayer();

        if (!_clothesline && !_destroying)
        {
            RestoreCardBarHeaderBackground(palette);
            if (wasActiveInCardBar)
            {
                ApplyWindowBackdrop(this, _root, palette, useElevatedRoot: false, manageWindowCorners: true);
            }
        }
        else if (_clothesline && !_destroying)
        {
            if (_toolbarCollapsed is not null)
                _toolbarCollapsed.Background = Palette.CardSurfaceBrush(palette, selected: false);
            if (_toolbarExpanded is not null)
                _toolbarExpanded.Background = Palette.CardSurfaceBrush(palette, selected: false);
        }

        if (clearStoreCache)
        {
            targetStore?.ClearCache();
        }
    }

    /// <summary>
    /// 为标准卡片栏内的单张卡片生成与背景图协同的半透明底色画刷（对应 macOS <c>cardBarCardScrimOpacity</c>）。
    /// 停用或减弱透明度时回落到主题默认 <see cref="Palette.CardSurfaceBrush"/>。
    /// </summary>
    internal static Brush CreateCardBarCardBackdropBrush(
        PanelBackdropSettings settings,
        Palette palette,
        bool highlighted = false,
        bool? reduceTransparencyOverride = null)
    {
        ArgumentNullException.ThrowIfNull(palette);
        var clamped = (settings ?? PanelBackdropSettings.Default).Clamped();
        var reduceTransparency = reduceTransparencyOverride ?? IsBackdropReduceTransparencyEnabled();
        if (!clamped.IsActive || reduceTransparency)
        {
            return Palette.CardSurfaceBrush(palette, highlighted);
        }

        var scrimOpacity = PanelBackdropPolicy.CardBarCardScrimOpacity(
            clamped.ImageIntensity, palette.IsDark, reduceTransparency);
        var baseColor = StripAlpha(palette.BgElevated);
        if (highlighted)
        {
            baseColor = BlendOpaque(baseColor, StripAlpha(palette.Accent), 0.10);
        }
        return Palette.Brush(baseColor, scrimOpacity);
    }

    /// <summary>
    /// 为晾衣架单卡或悬浮工具条生成视口锁定的背景切片 <see cref="ImageBrush"/>（含主题可读性 scrim）。
    /// 直接赋给 <see cref="Border.Background"/> 即可自动按圆角裁切，无需改写卡片内部视觉树；
    /// 未启用、减弱透明度或位图尚未就绪时返回 null。
    /// </summary>
    internal async Task<Brush?> CreateClotheslineCardBackdropBrushAsync(
        PanelBackdropSettings settings,
        PanelBackdropImageStore store,
        Palette palette,
        Rect cardRectInRoot,
        bool? reduceTransparencyOverride = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(palette);
        if (_destroying) return null;

        var clamped = (settings ?? PanelBackdropSettings.Default).Clamped();
        var reduceTransparency = reduceTransparencyOverride ?? IsBackdropReduceTransparencyEnabled();
        if (!clamped.IsActive || reduceTransparency) return null;
        if (cardRectInRoot.Width < 1 || cardRectInRoot.Height < 1) return null;

        var rendered = store.CachedBitmap;
        if (rendered is null) return null;

        var scale = Math.Max(1.0, _scale);
        var px = (int)Math.Round(cardRectInRoot.X * scale);
        var py = (int)Math.Round(cardRectInRoot.Y * scale);
        var pw = Math.Max(1, (int)Math.Round(cardRectInRoot.Width * scale));
        var ph = Math.Max(1, (int)Math.Round(cardRectInRoot.Height * scale));

        var scrimColor = StripAlpha(palette.BgElevated);
        var scrimOpacity = PanelBackdropPolicy.ClotheslineCardScrimOpacity(
            clamped.ImageIntensity, palette.IsDark, reduceTransparency);

        var slicePixels = PanelBackdropImageStore.CropRenderedSlice(rendered, px, py, pw, ph);
        PanelBackdropImageStore.CompositeScrimBgra(slicePixels, scrimColor.R, scrimColor.G, scrimColor.B, scrimOpacity);

        var source = await ImageRendering.FromPixelsAsync(slicePixels, pw, ph, premultipliedAlpha: true);
        if (_destroying) return null;

        return new ImageBrush
        {
            ImageSource = source,
            Stretch = Stretch.Fill,
        };
    }

    /// <summary>将晾衣架单卡或悬浮工具条的背景更新为视口锁定切片；背景图不可用时平滑回落到主题表面。</summary>
    internal async Task ApplyClotheslineCardBackdropAsync(
        Border cardElement,
        PanelBackdropSettings settings,
        PanelBackdropImageStore store,
        Palette palette,
        Rect cardRectInRoot,
        bool selected = false,
        bool? reduceTransparencyOverride = null)
    {
        ArgumentNullException.ThrowIfNull(cardElement);
        var brush = await CreateClotheslineCardBackdropBrushAsync(
            settings, store, palette, cardRectInRoot, reduceTransparencyOverride);
        if (_destroying) return;
        cardElement.Background = brush ?? Palette.CardSurfaceBrush(palette, selected);
    }

    /// <summary>停用或回收晾衣架单卡背景图：移除 <see cref="ImageBrush"/> 防止残影与位图驻留。</summary>
    internal static void ClearClotheslineCardBackdrop(Border cardElement, Palette palette, bool selected = false)
    {
        ArgumentNullException.ThrowIfNull(cardElement);
        ArgumentNullException.ThrowIfNull(palette);
        cardElement.Background = Palette.CardSurfaceBrush(palette, selected);
    }

    private void AttachBackdropStore(PanelBackdropImageStore store)
    {
        if (ReferenceEquals(_backdropStore, store) && _backdropStoreChanged is not null) return;
        DetachBackdropStore();
        _backdropStore = store;
        _backdropStoreChanged = (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_destroying || !ReferenceEquals(_backdropStore, store)) return;
            var activePalette = _backdropPalette ?? _palette;
            var reduceTransparency = _backdropReduceTransparencyOverride ?? IsBackdropReduceTransparencyEnabled();
            if (!_backdropSettings.IsActive || reduceTransparency)
            {
                ClearPanelBackdrop(activePalette, store, clearStoreCache: false);
                return;
            }
            if (!_clothesline && _backdropActiveInCardBar)
            {
                UpdateCardBarScrims(_backdropSettings, activePalette, reduceTransparency);
                SyncCardBarBackdropImageAsync(store);
            }
        });
        store.Changed += _backdropStoreChanged;
    }

    private void DetachBackdropStore(bool releaseStoreReference = false)
    {
        if (_backdropStore is { } store && _backdropStoreChanged is not null)
        {
            store.Changed -= _backdropStoreChanged;
        }
        _backdropStoreChanged = null;
        if (releaseStoreReference)
        {
            _backdropStore = null;
        }
    }

    private void SuppressWindowAcrylicForBackdrop(Palette palette)
    {
        if (SystemBackdrop is DesktopAcrylicBackdrop)
        {
            try
            {
                SystemBackdrop = null;
            }
            catch
            {
                // 窗口销毁或系统不支持时忽略。
            }
        }
        // 使用独立 SolidColorBrush 避免污染 Palette.Brush 线程缓存。
        _root.Background = new SolidColorBrush(StripAlpha(palette.BgBase));
        WindowHelper.SetRoundedCorners(Hwnd, palette.PanelCorner > 0);
    }

    private void EnsureCardBarBackdropLayer()
    {
        if (_backdropLayer is not null && _root.Children.Contains(_backdropLayer))
        {
            if (_root.Children.IndexOf(_backdropLayer) != 0)
            {
                _root.Children.Remove(_backdropLayer);
                _root.Children.Insert(0, _backdropLayer);
            }
            return;
        }

        _backdropAppliedKey = null;
        _backdropImage = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        _backdropScrimBrush = new SolidColorBrush(StripAlpha((_backdropPalette ?? _palette).BgBase));
        _backdropScrim = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = _backdropScrimBrush,
            IsHitTestVisible = false,
        };

        _backdropLayer = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        _backdropLayer.Children.Add(_backdropImage);
        _backdropLayer.Children.Add(_backdropScrim);
        if (_root.RowDefinitions.Count > 1)
        {
            Grid.SetRowSpan(_backdropLayer, _root.RowDefinitions.Count);
        }

        // 严格插在 _root 最底层（index 0），保证位于 header、divider、_body 卡片和浮层之下。
        _root.Children.Insert(0, _backdropLayer);
    }

    private void RemoveCardBarBackdropLayer()
    {
        if (_backdropImage is not null)
        {
            _backdropImage.Source = null;
            _backdropImage = null;
        }
        _backdropScrim = null;
        _backdropScrimBrush = null;
        if (_backdropLayer is not null)
        {
            _root.Children.Remove(_backdropLayer);
            _backdropLayer = null;
        }
    }

    private void UpdateCardBarScrims(PanelBackdropSettings settings, Palette palette, bool reduceTransparency)
    {
        if (_backdropScrim is not null)
        {
            var panelScrimOpacity = PanelBackdropPolicy.CardBarPanelScrimOpacity(
                settings.ImageIntensity, palette.IsDark, reduceTransparency);
            var scrimColor = StripAlpha(palette.BgBase);
            if (_backdropScrimBrush is null)
            {
                _backdropScrimBrush = new SolidColorBrush(scrimColor);
                _backdropScrim.Background = _backdropScrimBrush;
            }
            else if (_backdropScrimBrush.Color != scrimColor)
            {
                _backdropScrimBrush.Color = scrimColor;
            }
            _backdropScrim.Opacity = panelScrimOpacity;
        }

        if (FindCardBarHeaderHost() is { } headerHost)
        {
            var headerScrimOpacity = PanelBackdropPolicy.ScrimOpacity(
                settings.ImageIntensity, palette.IsDark, reduceTransparency);
            headerHost.Background = Palette.Brush(StripAlpha(palette.BgElevated), headerScrimOpacity);
        }
    }

    private void RestoreCardBarHeaderBackground(Palette palette)
    {
        if (FindCardBarHeaderHost() is { } headerHost)
        {
            headerHost.Background = Palette.Brush(palette.BgElevated);
        }
    }

    private Grid? FindCardBarHeaderHost()
    {
        foreach (var child in _root.Children)
        {
            if (child is Grid grid && !ReferenceEquals(grid, _backdropLayer) && !ReferenceEquals(grid, _body) && Grid.GetRow(grid) == 0)
            {
                return grid;
            }
        }
        return null;
    }

    private async void SyncCardBarBackdropImageAsync(PanelBackdropImageStore store)
    {
        var image = _backdropImage;
        if (_destroying || image is null) return;

        var rendered = store.CachedBitmap;
        if (rendered is null)
        {
            _backdropAppliedKey = null;
            image.Source = null;
            return;
        }

        if (_backdropAppliedKey == rendered.Key && image.Source is not null) return;

        var generation = ++_backdropApplyGeneration;
        try
        {
            var source = await ImageRendering.FromPixelsAsync(
                rendered.BgraPixels, rendered.PixelWidth, rendered.PixelHeight, premultipliedAlpha: true);
            if (_destroying || generation != _backdropApplyGeneration || !ReferenceEquals(_backdropImage, image))
                return;

            image.Source = source;
            _backdropAppliedKey = rendered.Key;
        }
        catch (Exception error)
        {
            Log.Warn($"应用历史面板背景位图失败：{error.Message}");
        }
    }

    private (int Width, int Height) ResolveBackdropViewportPixels()
    {
        var scale = Math.Max(1.0, _scale);
        if (_root.ActualWidth >= 8 && _root.ActualHeight >= 8)
        {
            return ((int)Math.Round(_root.ActualWidth * scale), (int)Math.Round(_root.ActualHeight * scale));
        }
        if (_frame.Width >= 8 && _frame.Height >= 8)
        {
            return (_frame.Width, _frame.Height);
        }
        var fallbackHeight = (int)Math.Round((HeaderHeight + 1 + HistoryCard.Size + 2 * CardStripPadding) * scale);
        return ((int)Math.Round(1280 * scale), fallbackHeight);
    }

    private static Color StripAlpha(Color color) => Color.FromArgb(0xFF, color.R, color.G, color.B);

    private static Color BlendOpaque(Color baseColor, Color overlay, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromArgb(
            0xFF,
            (byte)Math.Clamp((int)Math.Round(baseColor.R + (overlay.R - baseColor.R) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(baseColor.G + (overlay.G - baseColor.G) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(baseColor.B + (overlay.B - baseColor.B) * t), 0, 255));
    }

    private static bool IsBackdropReduceTransparencyEnabled()
    {
        try
        {
            return !new UISettings().AdvancedEffectsEnabled;
        }
        catch
        {
            return false;
        }
    }
}
