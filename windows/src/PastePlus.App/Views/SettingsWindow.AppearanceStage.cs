using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private const double AppearanceStageHeight = 104;

    private Border? _stageOuterFrame;
    private Border? _stageWallpaperLayer;
    private Border? _stagePanelBorder;
    private Image? _stageBackdropImage;
    private Border? _stageBackdropScrim;
    private Border? _stageFilterPill;
    private Ellipse? _stageFilterDot;
    private TextBlock? _stageFilterLabel;
    private Border? _stageStatusChip;
    private TextBlock? _stageStatusLabel;
    private Border? _stageSelectedCard;
    private Rectangle? _stageSelectedRail;
    private Border? _stageSelectedLine1;
    private Border? _stageSelectedLine2;
    private Border? _stageNormalCard;
    private Rectangle? _stageNormalRail;
    private Border? _stageNormalLine1;
    private Border? _stageNormalLine2;
    private Border? _stageNormalThumb;

    private void DetachAppearanceStage()
    {
        _stageOuterFrame = null;
        _stageWallpaperLayer = null;
        _stagePanelBorder = null;
        if (_stageBackdropImage is not null)
        {
            _stageBackdropImage.Source = null;
            _stageBackdropImage = null;
        }
        _stageBackdropScrim = null;
        _stageFilterPill = null;
        _stageFilterDot = null;
        _stageFilterLabel = null;
        _stageStatusChip = null;
        _stageStatusLabel = null;
        _stageSelectedCard = null;
        _stageSelectedRail = null;
        _stageSelectedLine1 = null;
        _stageSelectedLine2 = null;
        _stageNormalCard = null;
        _stageNormalRail = null;
        _stageNormalLine1 = null;
        _stageNormalLine2 = null;
        _stageNormalThumb = null;
    }

    /// <summary>
    /// 在外观页顶部构建紧凑的实时预览舞台（高度 104 epx），原地响应主题形态、配色、
    /// 150ms 防抖不透明度滑块与面板背景图滑块，不重建视觉树且避免与 UIA 控件名称冲突。
    /// </summary>
    private void BuildAppearanceStage(StackPanel page)
    {
        DetachAppearanceStage();
        _detachPage += DetachAppearanceStage;

        // 模拟桌面背景纹理，让 50%–100% 表面不透明度拖动时有直观透视对比。
        _stageWallpaperLayer = new Border
        {
            IsHitTestVisible = false,
        };

        _stageBackdropImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _stageBackdropScrim = new Border
        {
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        // 迷你顶部工具条
        _stageFilterDot = new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        _stageFilterLabel = Label(L("全部", "All"), 10, _palette.TextPrimary, FontWeights.SemiBold);
        _stageFilterLabel.VerticalAlignment = VerticalAlignment.Center;
        var filterContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        filterContent.Children.Add(_stageFilterDot);
        filterContent.Children.Add(_stageFilterLabel);

        _stageFilterPill = new Border
        {
            Height = 20,
            Padding = new Thickness(7, 0, 7, 0),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = filterContent,
        };

        _stageStatusLabel = Label("", 10, _palette.TextSecondary, FontWeights.Medium);
        _stageStatusLabel.VerticalAlignment = VerticalAlignment.Center;
        _stageStatusChip = new Border
        {
            Height = 20,
            Padding = new Thickness(8, 0, 8, 0),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = _stageStatusLabel,
        };

        var miniTopBar = new Grid();
        miniTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        miniTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        miniTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        miniTopBar.Children.Add(_stageFilterPill);
        Grid.SetColumn(_stageStatusChip, 2);
        miniTopBar.Children.Add(_stageStatusChip);

        // 迷你卡片 1（选中态）
        _stageSelectedRail = new Rectangle
        {
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _stageSelectedLine1 = new Border { Height = 5, Width = 96, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2.5) };
        _stageSelectedLine2 = new Border { Height = 4, Width = 68, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2) };
        var selectedLines = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        selectedLines.Children.Add(_stageSelectedLine1);
        selectedLines.Children.Add(_stageSelectedLine2);
        var selectedContent = new Grid { ColumnSpacing = 8 };
        selectedContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        selectedContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        selectedContent.Children.Add(_stageSelectedRail);
        Grid.SetColumn(selectedLines, 1);
        selectedContent.Children.Add(selectedLines);

        _stageSelectedCard = new Border
        {
            Padding = new Thickness(8, 8, 10, 8),
            Child = selectedContent,
        };

        // 迷你卡片 2（常态）
        _stageNormalRail = new Rectangle
        {
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.55,
        };
        _stageNormalLine1 = new Border { Height = 5, Width = 78, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2.5) };
        _stageNormalLine2 = new Border { Height = 4, Width = 54, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2) };
        var normalLines = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        normalLines.Children.Add(_stageNormalLine1);
        normalLines.Children.Add(_stageNormalLine2);

        _stageNormalThumb = new Border
        {
            Width = 28,
            Height = 24,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var normalContent = new Grid { ColumnSpacing = 8 };
        normalContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        normalContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        normalContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        normalContent.Children.Add(_stageNormalRail);
        Grid.SetColumn(normalLines, 1);
        normalContent.Children.Add(normalLines);
        Grid.SetColumn(_stageNormalThumb, 2);
        normalContent.Children.Add(_stageNormalThumb);

        _stageNormalCard = new Border
        {
            Padding = new Thickness(8, 8, 8, 8),
            BorderThickness = new Thickness(1),
            Child = normalContent,
        };

        var cardsGrid = new Grid { ColumnSpacing = 10 };
        cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardsGrid.Children.Add(_stageSelectedCard);
        Grid.SetColumn(_stageNormalCard, 1);
        cardsGrid.Children.Add(_stageNormalCard);

        var panelContent = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(10, 9, 10, 9),
        };
        panelContent.Children.Add(miniTopBar);
        panelContent.Children.Add(cardsGrid);

        var panelLayers = new Grid();
        panelLayers.Children.Add(_stageBackdropImage);
        panelLayers.Children.Add(_stageBackdropScrim);
        panelLayers.Children.Add(panelContent);

        _stagePanelBorder = new Border
        {
            Margin = new Thickness(10, 8, 10, 8),
            BorderThickness = new Thickness(1),
            Child = panelLayers,
        };

        var stageRoot = new Grid
        {
            Height = AppearanceStageHeight,
            IsHitTestVisible = false,
        };
        stageRoot.Children.Add(_stageWallpaperLayer);
        stageRoot.Children.Add(_stagePanelBorder);

        _stageOuterFrame = new Border
        {
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = stageRoot,
        };
        // 仅作视觉预览装饰，避免 UIA 匹配到内部状态胶囊文字。
        AutomationProperties.SetAccessibilityView(_stageOuterFrame, AccessibilityView.Raw);

        UpdateAppearanceStage(_palette, _settings.Current.PanelBackdrop);
        page.Children.Add(_stageOuterFrame);
    }

    private void UpdateAppearanceStage(Palette palette, PanelBackdropSettings? backdropOverride = null)
    {
        if (_closed || _stageOuterFrame is null || _stagePanelBorder is null) return;

        var backdrop = (backdropOverride ?? _settings.Current.PanelBackdrop).Clamped();
        var reduceTransparency = IsSystemReduceTransparencyEnabled();
        var showBackdrop = backdrop.IsActive && !reduceTransparency;

        _stageOuterFrame.CornerRadius = new CornerRadius(palette.CardCorner);
        _stageOuterFrame.BorderBrush = Palette.Brush(palette.BorderSubtle);

        if (_stageWallpaperLayer is not null)
        {
            _stageWallpaperLayer.CornerRadius = new CornerRadius(Math.Max(0, palette.CardCorner - 1));
            _stageWallpaperLayer.Background = BuildStageWallpaperBrush(palette);
        }

        var panelCorner = Math.Min(12, palette.PanelCorner);
        _stagePanelBorder.CornerRadius = new CornerRadius(panelCorner);
        _stagePanelBorder.BorderBrush = Palette.CardBorderBrush(palette, selected: false, hover: false);
        _stagePanelBorder.Background = BuildStagePanelSurfaceBrush(palette);

        if (_stageBackdropImage is not null && _stageBackdropScrim is not null)
        {
            var hasSource = _stageBackdropImage.Source is not null;
            _stageBackdropImage.Visibility = showBackdrop && hasSource ? Visibility.Visible : Visibility.Collapsed;
            _stageBackdropScrim.Visibility = showBackdrop && hasSource ? Visibility.Visible : Visibility.Collapsed;
            _stageBackdropScrim.Background = Palette.Brush(OpaqueColor(palette.BgBase));
            _stageBackdropScrim.Opacity = showBackdrop
                ? PanelBackdropPolicy.ScrimOpacity(backdrop.ImageIntensity, palette.IsDark, reduceTransparency)
                : 0;
        }

        var styleMeta = Palette.StyleMetadata(palette.Style);
        var opacityPct = (int)Math.Round(ThemeSurfaceOpacity.ClampedOpacity(palette.SurfaceOpacity) * 100);
        if (_stageFilterPill is not null && _stageFilterDot is not null && _stageFilterLabel is not null)
        {
            _stageFilterPill.CornerRadius = new CornerRadius(Math.Min(10, palette.PillCorner));
            _stageFilterPill.Background = Palette.Brush(palette.SelectedFill);
            _stageFilterPill.BorderBrush = Palette.Brush(Palette.Alpha(palette.Accent, 0.54));
            _stageFilterDot.Fill = Palette.Brush(palette.KindText);
            _stageFilterLabel.Foreground = Palette.Brush(palette.TextPrimary);
        }

        if (_stageStatusChip is not null && _stageStatusLabel is not null)
        {
            _stageStatusChip.CornerRadius = new CornerRadius(Math.Min(10, palette.PillCorner));
            _stageStatusChip.Background = Palette.Brush(palette.BgHighlight);
            _stageStatusChip.BorderBrush = Palette.Brush(palette.BorderSubtle);
            _stageStatusLabel.Text = $"{styleMeta.DisplayName} · {palette.DisplayName} · {opacityPct}%";
            _stageStatusLabel.Foreground = Palette.Brush(palette.TextSecondary);
            if (palette.UsesMonospaceLabels)
            {
                _stageStatusLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            }
        }

        var miniCardCorner = Math.Min(8, palette.CardCorner);
        var railRadius = Math.Min(palette.AccentBarWidth / 2, palette.ControlCorner);
        if (_stageSelectedCard is not null && _stageSelectedRail is not null && _stageSelectedLine1 is not null && _stageSelectedLine2 is not null)
        {
            _stageSelectedCard.CornerRadius = new CornerRadius(miniCardCorner);
            _stageSelectedCard.Background = Palette.CardSurfaceBrush(palette, selected: true);
            _stageSelectedCard.BorderBrush = Palette.CardBorderBrush(palette, selected: true, hover: false);
            _stageSelectedCard.BorderThickness = new Thickness(palette.SelectionBorderWidth);
            _stageSelectedRail.Width = palette.AccentBarWidth;
            _stageSelectedRail.RadiusX = railRadius;
            _stageSelectedRail.RadiusY = railRadius;
            _stageSelectedRail.Fill = AccentGradient(palette);
            _stageSelectedLine1.Background = Palette.Brush(palette.TextPrimary, 0.85);
            _stageSelectedLine2.Background = Palette.Brush(palette.TextMuted, 0.65);
        }

        if (_stageNormalCard is not null && _stageNormalRail is not null && _stageNormalLine1 is not null && _stageNormalLine2 is not null && _stageNormalThumb is not null)
        {
            _stageNormalCard.CornerRadius = new CornerRadius(miniCardCorner);
            _stageNormalCard.Background = Palette.CardSurfaceBrush(palette, selected: false);
            _stageNormalCard.BorderBrush = Palette.CardBorderBrush(palette, selected: false, hover: false);
            _stageNormalRail.Width = palette.AccentBarWidth;
            _stageNormalRail.RadiusX = railRadius;
            _stageNormalRail.RadiusY = railRadius;
            _stageNormalRail.Fill = Palette.Brush(palette.KindLink);
            _stageNormalLine1.Background = Palette.Brush(palette.TextSecondary, 0.78);
            _stageNormalLine2.Background = Palette.Brush(palette.TextMuted, 0.55);
            _stageNormalThumb.CornerRadius = new CornerRadius(Math.Min(4, palette.ControlCorner));
            _stageNormalThumb.Background = Palette.Brush(palette.KindImage, 0.22);
            _stageNormalThumb.BorderBrush = Palette.Brush(palette.KindImage, 0.45);
            _stageNormalThumb.BorderThickness = new Thickness(1);
        }
    }

    private void UpdateAppearanceStageBackdropImage(ImageSource? source)
    {
        if (_closed || _stageBackdropImage is null) return;
        _stageBackdropImage.Source = source;
        UpdateAppearanceStage(_palette, _backdropDraft);
    }

    private static Brush BuildStagePanelSurfaceBrush(Palette palette)
    {
        if (palette.Style != ThemeStyle.Glass)
        {
            return Palette.Brush(palette.BgBase);
        }
        var alpha = (byte)Math.Clamp(
            Math.Round(ThemeSurfaceOpacity.EffectiveAlpha(0.72, palette.SurfaceOpacity, ThemeStyle.Glass) * 255.0),
            0,
            255);
        var (stop0, stop1, stop2) = Palette.GlassWindowBackdropColors(palette, hasNativeAcrylic: false);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(alpha, stop0.R, stop0.G, stop0.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(alpha, stop1.R, stop1.G, stop1.B), Offset = 0.55 },
                new GradientStop { Color = Color.FromArgb(alpha, stop2.R, stop2.G, stop2.B), Offset = 1 },
            },
        };
    }

    private static LinearGradientBrush BuildStageWallpaperBrush(Palette palette)
    {
        var accentSoft = Palette.Alpha(palette.Accent, palette.IsDark ? 0.28 : 0.22);
        var secondarySoft = Palette.Alpha(palette.AccentSecondary, palette.IsDark ? 0.24 : 0.18);
        var mid = Palette.Alpha(palette.BgHighlight, 0.9);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = accentSoft, Offset = 0 },
                new GradientStop { Color = mid, Offset = 0.5 },
                new GradientStop { Color = secondarySoft, Offset = 1 },
            },
        };
    }
}
