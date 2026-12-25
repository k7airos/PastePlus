using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Settings;
using Windows.Foundation;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 截图工具条、录屏设置和录屏浮条共用的外观，对应 mac 版 ScreenshotToolbarChrome 及同文件里的按钮样式：
/// 按 6 套主题分别映射底板、描边、芯片、按钮与阴影。
/// </summary>
internal sealed class CaptureChrome
{
    public CaptureChrome(Palette palette)
    {
        Palette = palette;
        Tips = new CaptureTooltips(this);
    }

    public Palette Palette { get; }

    /// <summary>截图浮层里统一用的提示气泡。</summary>
    public CaptureTooltips Tips { get; }

    private bool Light => !Palette.IsDark;

    private static Color Opaque(Color color) => Color.FromArgb(0xFF, color.R, color.G, color.B);

    /// <summary>mac ScreenshotToolbarChrome.panelFill（覆盖亮/暗流光玻璃、报刊白纸、绯樱和纸等全部 9 套配色）。</summary>
    public Color PanelFill => Palette.Style switch
    {
        ThemeStyle.Brutalism => Opaque(Palette.BgBase),
        ThemeStyle.Pixel => Opaque(Palette.BgSidebar),
        ThemeStyle.Cyberpunk => Palette.Alpha(Opaque(Palette.BgSidebar), 0.98),
        ThemeStyle.Glass => Palette.Alpha(
            Light
                ? Palette.OpaqueComposite(Palette.BgElevated, Palette.BgBase)
                : Color.FromArgb(0xFF, 0x1A, 0x24, 0x38),
            ThemeSurfaceOpacity.EffectiveAlpha(0.78, Palette.SurfaceOpacity, ThemeStyle.Glass)),
        _ => Light ? Palette.Alpha(Opaque(Palette.BgElevated), 0.96) : Color.FromArgb(245, 31, 33, 41),
    };

    /// <summary>录屏设置面板底色。</summary>
    public Color SettingsFill => Palette.Style switch
    {
        ThemeStyle.Brutalism => Opaque(Palette.BgBase),
        ThemeStyle.Pixel or ThemeStyle.Cyberpunk => Opaque(Palette.BgElevated),
        ThemeStyle.Glass => Light
            ? Palette.OpaqueComposite(Palette.BgElevated, Palette.BgBase)
            : Color.FromArgb(0xFF, 0x18, 0x23, 0x36),
        _ => Light ? Opaque(Palette.BgElevated) : Color.FromArgb(255, 36, 38, 46),
    };

    public Color PanelStroke => Palette.Style switch
    {
        ThemeStyle.Brutalism => Palette.TextPrimary,
        ThemeStyle.Pixel => Palette.Border,
        ThemeStyle.Cyberpunk => Palette.Alpha(Palette.AccentSecondary, 0.64),
        ThemeStyle.Glass => Light ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(36, 255, 255, 255),
        _ => Light ? Palette.Alpha(Palette.Border, 0.85) : Color.FromArgb(36, 255, 255, 255),
    };

    public Color ChipFill => Palette.Style switch
    {
        ThemeStyle.Brutalism or ThemeStyle.Pixel => Opaque(Palette.BgHighlight),
        ThemeStyle.Cyberpunk => Palette.Alpha(Opaque(Palette.BgHighlight), 0.90),
        ThemeStyle.Glass => Light
            ? Palette.Alpha(
                Palette.OpaqueComposite(Palette.BgHighlight, Palette.BgBase),
                ThemeSurfaceOpacity.EffectiveAlpha(0.50, Palette.SurfaceOpacity, ThemeStyle.Glass))
            : Color.FromArgb(26, 255, 255, 255),
        _ => Light ? Opaque(Palette.BgHighlight) : Color.FromArgb(26, 255, 255, 255),
    };

    public Color LabelColor => Palette.Style switch
    {
        ThemeStyle.Brutalism or ThemeStyle.Pixel or ThemeStyle.Cyberpunk or ThemeStyle.Glass => Palette.TextPrimary,
        _ => Light ? Palette.TextPrimary : Color.FromArgb(235, 255, 255, 255),
    };

    public Color LabelMuted => Palette.Style switch
    {
        ThemeStyle.Brutalism or ThemeStyle.Pixel or ThemeStyle.Cyberpunk or ThemeStyle.Glass => Palette.TextMuted,
        _ => Light ? Palette.TextMuted : Color.FromArgb(184, 255, 255, 255),
    };

    public Color ButtonFill => Palette.Style switch
    {
        ThemeStyle.Brutalism or ThemeStyle.Pixel or ThemeStyle.Cyberpunk => Opaque(Palette.BgHighlight),
        ThemeStyle.Glass => Light
            ? Palette.Alpha(Palette.OpaqueComposite(Palette.BgHighlight, Palette.BgBase), 0.62)
            : Color.FromArgb(31, 255, 255, 255),
        _ => Light ? Opaque(Palette.BgHighlight) : Color.FromArgb(31, 255, 255, 255),
    };

    public Color ButtonPressed => Palette.Style switch
    {
        ThemeStyle.Brutalism or ThemeStyle.Pixel or ThemeStyle.Cyberpunk => Opaque(Palette.BgHover),
        ThemeStyle.Glass => Light
            ? Palette.Alpha(Palette.OpaqueComposite(Palette.BgHover, Palette.BgBase), 0.82)
            : Color.FromArgb(51, 255, 255, 255),
        _ => Light ? Opaque(Palette.BgHover) : Color.FromArgb(51, 255, 255, 255),
    };

    public Color TrackIdle => Light ? Color.FromArgb(31, 0, 0, 0) : Color.FromArgb(41, 255, 255, 255);
    public Color SwatchRing => Light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(71, 255, 255, 255);
    public Color SwatchRingSelected => Light ? Color.FromArgb(140, 0, 0, 0) : Color.FromArgb(255, 255, 255, 255);
    /// <summary>浅色主题阴影要轻：mac 取 min(0.16, 常规 × 0.35)。</summary>
    public double ShadowOpacity(double regular) => Light ? Math.Min(0.16, regular * 0.35) : regular;

    /// <summary>浮层底板：按主题圆角，描边 panelStroke，带主题阴影。</summary>
    public Grid Panel(UIElement content, Thickness padding, double radius = 12, Color? fill = null)
    {
        var effectiveRadius = Palette.Style == ThemeStyle.Cyberpunk
            ? Math.Min(radius, Palette.CardCorner)
            : (Palette.CardCorner == 0 ? 0 : radius);
        var panelFill = fill ?? PanelFill;
        var surface = new Border
        {
            Padding = padding,
            CornerRadius = new CornerRadius(effectiveRadius),
            Background = Palette.Brush(panelFill),
            BorderBrush = Palette.Brush(PanelStroke),
            BorderThickness = new Thickness(1),
            Child = content,
        };
        var shadowHost = new Border();
        Palette.ApplyShadow(
            new RoundedShadow(shadowHost, (float)effectiveRadius),
            Palette,
            panelFill,
            radius: 14,
            opacity: Palette.ElevatedShadowOpacity <= 0 ? 0 : ShadowOpacity(0.45),
            offsetY: 6);
        var host = new Grid();
        host.Children.Add(shadowHost);
        host.Children.Add(surface);
        return host;
    }

    public TextBlock Text(string text, double size, Color color, bool semibold = true)
    {
        var label = Label(text, size, color, semibold ? FontWeights.SemiBold : FontWeights.Medium);
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    public Rectangle Divider() => new() { Width = 1, Height = 16, Fill = Palette.Brush(PanelStroke), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>工具按钮：28×28 圆形，图标 15；选中时填强调色。</summary>
    public CaptureButton ToolButton(string glyph, string title, Action action) =>
        new(this, Glyph(glyph, 15, LabelColor), title, action, square: true);

    /// <summary>鼠标指针按钮（mac cursorarrow）。图标字体里没有稳妥的指针字形，直接画。</summary>
    public CaptureButton PointerButton(string title, Action action)
    {
        var arrow = new Microsoft.UI.Xaml.Shapes.Polygon { Width = 10, Height = 15, Fill = Palette.Brush(LabelColor) };
        foreach (var (x, y) in new (double, double)[] { (0, 0), (0, 12.5), (3, 9.8), (5, 14.5), (7.2, 13.5), (5.2, 9), (9.5, 9) })
            arrow.Points.Add(new Windows.Foundation.Point(x, y));
        return new(this, arrow, title, action, square: true);
    }

    /// <summary>文字/符号工具按钮：28×28，支持主题/选中反色。</summary>
    public CaptureButton TextToolButton(string text, string title, Action action, double size = 14) =>
        new(this, Text(text, size, LabelColor), title, action, square: true);

    /// <summary>带文字的胶囊按钮（“取消”“开始录制”“停止”）。</summary>
    public CaptureButton TextButton(string text, string title, Action action, string? glyph = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (glyph is not null) content.Children.Add(Glyph(glyph, 12, LabelColor));
        content.Children.Add(Text(text, 12, LabelColor));
        return new CaptureButton(this, content, title, action, square: false);
    }

    /// <summary>小胶囊底（mac screenshotChipSurface）：左右 6、上下 3。</summary>
    public Border Chip(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) row.Children.Add(child);
        return new Border
        {
            Height = 28,
            Padding = new Thickness(7, 0, 7, 0),
            CornerRadius = new CornerRadius(Palette.CardCorner == 0 ? 0 : Math.Min(11, Palette.PillCorner)),
            Background = Palette.Brush(ChipFill),
            Child = row,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>带图标和标题的滑块胶囊。数值槽固定 34 宽，拖动时不抖。</summary>
    public Border SliderChip(string glyph, string title, double minimum, double maximum, double value, double width, Action<double> changed, Func<double, string>? format = null)
    {
        var slider = new CompactSlider(this, minimum, maximum, value, width, title);
        var parts = new List<UIElement> { Glyph(glyph, 11, LabelColor), Text(title, 11, LabelColor) };
        if (format is not null)
        {
            var number = Text(format(value), 11, LabelColor);
            number.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            number.MinWidth = 34;
            number.TextAlignment = TextAlignment.Right;
            parts.Add(number);
            slider.Changed += next => number.Text = format(next);
        }
        slider.Changed += changed;
        parts.Add(slider.Element);
        var chip = Chip([.. parts]);
        Tips.Set(chip, title);
        return chip;
    }

    public Border ToggleChip(UIElement lead, string title, bool value, Action<bool> changed, string tooltip)
    {
        var toggle = new CompactToggle(this, value, title);
        toggle.Changed += changed;
        var chip = Chip(lead, Text(title, 11, LabelColor), toggle.Element);
        Tips.Set(chip, tooltip);
        return chip;
    }

    /// <summary>录屏设置里的单选胶囊（mac ScreenshotChoiceButtonStyle）。</summary>
    public ChoiceGroup Choices(string[] titles, int selected, Action<int> changed, double horizontalPadding = 10) =>
        new(this, titles, selected, changed, horizontalPadding);
}

/// <summary>
/// 截图浮层里的按钮：真实可聚焦的 <see cref="SurfaceButton"/>（Tab、空格、回车、读屏都可用）。
/// 常态是主题按钮底；悬停加强调色描边；选中是淡强调底加描边；只有 <see cref="Primary"/> 是实底。
/// </summary>
internal sealed class CaptureButton
{
    private readonly CaptureChrome _chrome;
    private readonly FrameworkElement _content;
    private bool _primary;

    public CaptureButton(CaptureChrome chrome, FrameworkElement content, string title, Action action, bool square)
    {
        _chrome = chrome;
        _content = content;
        Element = InteractiveSurfaceButton(
            chrome.Palette,
            content,
            action,
            width: square ? 28 : null,
            height: 28,
            minWidth: 28,
            cornerRadius: chrome.Palette.CardCorner == 0 ? 0 : Math.Min(14, chrome.Palette.PillCorner),
            padding: new Thickness(square ? 0 : 10, 0, square ? 0 : 10, 0),
            pressScale: square ? Palette.IconPressScale : Palette.CapsulePressScale,
            automationName: title,
            customPainter: PaintSurface,
            stateHook: PaintContent);
        // 双击按钮不能落到画布上变成“双击选区复制”。
        Element.DoubleTapped += (_, args) => args.Handled = true;
        chrome.Tips.Set(Element, title);
    }

    public SurfaceButton Element { get; }

    public FrameworkElement Content => _content;

    public bool Selected
    {
        get => Element.Selected;
        set => Element.Selected = value;
    }

    /// <summary>实底主按钮，一个浮层里最多一颗。</summary>
    public bool Primary
    {
        get => _primary;
        set { _primary = value; Element.RefreshVisuals(); }
    }

    public bool Enabled
    {
        get => Element.IsEnabled;
        set => Element.IsEnabled = value;
    }

    public void SetTooltip(string? title)
    {
        _chrome.Tips.Set(Element, title);
        if (title is not null) AutomationProperties.SetName(Element, title);
    }

    public void SetText(string text)
    {
        var label = _content switch
        {
            TextBlock block => block,
            Panel panel => panel.Children.OfType<TextBlock>().LastOrDefault(),
            _ => null,
        };
        if (label is not null) label.Text = text;
    }

    private (Color Fill, Color Border, double BorderWidth) PaintSurface(Palette palette, bool hover, bool pressed, bool selected)
    {
        if (_primary)
        {
            var solid = hover || pressed ? Palette.SolidButtonFill(palette.Accent, palette.AccentForeground, pressed) : palette.Accent;
            return (solid, palette.Accent, 1.5);
        }
        if (selected)
            return (Palette.Alpha(palette.Accent, pressed ? 0.28 : hover ? 0.22 : 0.14), palette.Accent, 1.5);
        if (pressed) return (_chrome.ButtonPressed, Palette.Alpha(palette.Accent, 0.64), 1.5);
        if (hover) return (_chrome.ButtonPressed, Palette.Alpha(palette.Accent, 0.48), 1.5);
        // 描边宽度固定，状态切换时不跳。
        return (_chrome.ButtonFill, Color.FromArgb(0, 0, 0, 0), 1.5);
    }

    private void PaintContent(Palette palette, bool hover, bool pressed, bool selected)
    {
        var text = Palette.Brush(_primary ? palette.AccentForeground : _chrome.LabelColor);
        var icon = Palette.Brush(_primary ? palette.AccentForeground : selected ? palette.Accent : _chrome.LabelColor);
        Recolor(_content, icon, text, iconOnly: _content is not Panel);
    }

    private static void Recolor(UIElement element, Brush icon, Brush text, bool iconOnly)
    {
        switch (element)
        {
            case FontIcon glyph: glyph.Foreground = icon; break;
            // 单个字符当图标用（步数图章、AI 星标）时跟图标同色。
            case TextBlock block: block.Foreground = iconOnly ? icon : text; break;
            case Microsoft.UI.Xaml.Shapes.Polygon shape: shape.Fill = icon; break;
            case Panel panel: foreach (var child in panel.Children) Recolor(child, icon, text, iconOnly); break;
        }
    }
}

/// <summary>
/// 紧凑滑块：3 像素轨道、12 像素圆点、24 像素热区；点按或拖动设值，聚焦后方向键步进。
/// </summary>
internal sealed class CompactSlider
{
    private readonly double _minimum;
    private readonly double _maximum;
    private readonly double _width;
    private readonly Rectangle _fill;
    private readonly Ellipse _knob;
    private readonly string _title;
    private double _value;
    private bool _dragging;

    public CompactSlider(CaptureChrome chrome, double minimum, double maximum, double value, double width, string title = "")
    {
        _minimum = minimum;
        _maximum = maximum;
        _width = width;
        _title = title;
        var track = new Rectangle { Width = width, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Palette.Brush(chrome.TrackIdle) };
        _fill = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Palette.Brush(chrome.Palette.Accent) };
        _knob = new Ellipse { Width = 12, Height = 12, Fill = Palette.Brush(Color.FromArgb(255, 255, 255, 255)), Stroke = Palette.Brush(Color.FromArgb(72, 0, 0, 0)), StrokeThickness = 1 };
        Canvas.SetTop(track, 10.5); Canvas.SetTop(_fill, 10.5); Canvas.SetTop(_knob, 6);
        var canvas = new Canvas { Width = width, Height = 24, Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)) };
        canvas.Children.Add(track);
        canvas.Children.Add(_fill);
        canvas.Children.Add(_knob);
        var host = new ContentControl
        {
            Content = canvas, IsTabStop = true, UseSystemFocusVisuals = true, AllowFocusOnInteraction = false,
            MinWidth = 0, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center,
        };
        ApplyFocusVisual(host, chrome.Palette);
        canvas.PointerPressed += (_, args) =>
        {
            _dragging = true;
            canvas.CapturePointer(args.Pointer);
            Set(FromX(args.GetCurrentPoint(canvas).Position.X));
            args.Handled = true;
        };
        canvas.PointerMoved += (_, args) => { if (_dragging) { Set(FromX(args.GetCurrentPoint(canvas).Position.X)); args.Handled = true; } };
        canvas.PointerReleased += (_, args) => { _dragging = false; canvas.ReleasePointerCapture(args.Pointer); args.Handled = true; };
        canvas.PointerCaptureLost += (_, _) => _dragging = false;
        canvas.DoubleTapped += (_, args) => args.Handled = true;
        canvas.Tapped += (_, args) => args.Handled = true;
        host.KeyDown += (_, args) =>
        {
            var step = Math.Max(1, Math.Round((_maximum - _minimum) / 50));
            double next;
            switch (args.Key)
            {
                case Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Down: next = _value - step; break;
                case Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Up: next = _value + step; break;
                case Windows.System.VirtualKey.Home: next = _minimum; break;
                case Windows.System.VirtualKey.End: next = _maximum; break;
                default: return;
            }
            Set(Math.Clamp(next, _minimum, _maximum));
            args.Handled = true;
        };
        Element = host;
        _value = Math.Clamp(value, minimum, maximum);
        Layout();
    }

    public ContentControl Element { get; }

    public event Action<double>? Changed;

    private double FromX(double x) => _minimum + (_maximum - _minimum) * Math.Clamp(x / _width, 0, 1);

    private void Set(double next)
    {
        if (Math.Abs(next - _value) < 1e-9) return;
        _value = next;
        Layout();
        Changed?.Invoke(next);
    }

    private void Layout()
    {
        var fraction = _maximum == _minimum ? 0 : (_value - _minimum) / (_maximum - _minimum);
        _fill.Width = Math.Max(3, _width * fraction);
        Canvas.SetLeft(_knob, _width * fraction - 6);
        AutomationProperties.SetName(Element, $"{_title} {Math.Round(_value):0}".Trim());
    }
}

/// <summary>28×16 胶囊开关（热区 24 高），可 Tab 聚焦，空格或回车切换。</summary>
internal sealed class CompactToggle
{
    private readonly CaptureChrome _chrome;
    private readonly Border _track;
    private readonly Ellipse _knob;
    private bool _value;

    public CompactToggle(CaptureChrome chrome, bool value, string title)
    {
        _chrome = chrome;
        _value = value;
        _knob = new Ellipse { Width = 12, Height = 12, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        _track = new Border { Width = 28, Height = 16, CornerRadius = new CornerRadius(8), Child = _knob, VerticalAlignment = VerticalAlignment.Center };
        Element = InteractiveSurfaceButton(
            chrome.Palette,
            _track,
            () =>
            {
                Value = !_value;
                Changed?.Invoke(_value);
            },
            tone: SurfaceButtonTone.Ghost,
            width: 28,
            height: 24,
            cornerRadius: 8,
            pressScale: 1,
            automationName: title,
            customPainter: (_, _, _, _) => (Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 0),
            stateHook: (_, _, _, _) => { });
        Element.VerticalAlignment = VerticalAlignment.Center;
        Element.DoubleTapped += (_, args) => args.Handled = true;
        Paint();
    }

    public SurfaceButton Element { get; }

    public event Action<bool>? Changed;

    public bool Value
    {
        get => _value;
        set { _value = value; Paint(); }
    }

    private void Paint()
    {
        _track.Background = Palette.Brush(_value ? _chrome.Palette.Accent : _chrome.TrackIdle);
        _knob.Fill = Palette.Brush(_value ? _chrome.Palette.AccentForeground : Color.FromArgb(255, 255, 255, 255));
        _knob.HorizontalAlignment = _value ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        AutomationProperties.SetHelpText(Element, _value ? L("已开启", "On") : L("已关闭", "Off"));
    }
}

/// <summary>一组互斥的胶囊选项，选中项是淡强调底加描边。</summary>
internal sealed class ChoiceGroup
{
    private readonly CaptureChrome _chrome;
    private readonly List<(SurfaceButton Chip, TextBlock Text)> _items = [];
    private readonly bool[] _itemEnabled;
    private int _selected;
    private bool _enabled = true;

    public ChoiceGroup(CaptureChrome chrome, string[] titles, int selected, Action<int> changed, double horizontalPadding)
    {
        _chrome = chrome;
        _selected = selected;
        _itemEnabled = new bool[titles.Length];
        Array.Fill(_itemEnabled, true);
        Element = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (var index = 0; index < titles.Length; index++)
        {
            var itemIndex = index;
            var text = chrome.Text(titles[index], 11, chrome.LabelMuted);
            var chip = InteractiveSurfaceButton(
                chrome.Palette,
                text,
                () =>
                {
                    Selected = itemIndex;
                    changed(itemIndex);
                },
                height: 24,
                minWidth: 24,
                cornerRadius: chrome.Palette.CardCorner == 0 ? 0 : Math.Min(11, chrome.Palette.PillCorner),
                padding: new Thickness(horizontalPadding, 0, horizontalPadding, 0),
                automationName: titles[index],
                customPainter: (palette, hover, pressed, on) => on
                    ? (Palette.Alpha(palette.Accent, pressed ? 0.28 : hover ? 0.22 : 0.14), palette.Accent, 1.5)
                    : (hover || pressed ? chrome.ButtonPressed : chrome.ButtonFill,
                        hover || pressed ? Palette.Alpha(palette.Accent, 0.48) : Color.FromArgb(0, 0, 0, 0), 1.5),
                stateHook: (_, hover, _, on) => text.Foreground = Palette.Brush(on || hover ? chrome.LabelColor : chrome.LabelMuted));
            chip.DoubleTapped += (_, args) => args.Handled = true;
            _items.Add((chip, text));
            Element.Children.Add(chip);
        }
        Paint();
    }

    public StackPanel Element { get; }

    public int Selected
    {
        get => _selected;
        set { _selected = value; Paint(); }
    }

    public bool Enabled
    {
        get => _enabled;
        set { _enabled = value; Paint(); }
    }

    public void SetItemEnabled(int index, bool enabled)
    {
        if ((uint)index >= (uint)_itemEnabled.Length) return;
        _itemEnabled[index] = enabled;
        Paint();
    }

    public void SetItemTooltip(int index, string? tooltip)
    {
        if ((uint)index >= (uint)_items.Count) return;
        _chrome.Tips.Set(_items[index].Chip, tooltip);
    }

    private void Paint()
    {
        for (var index = 0; index < _items.Count; index++)
        {
            _items[index].Chip.IsEnabled = _enabled && _itemEnabled[index];
            _items[index].Chip.Selected = index == _selected && _itemEnabled[index];
        }
    }
}

/// <summary>
/// 截图浮层里的提示气泡：第一次停 500ms；气泡刚收起的 300ms 内换到别的按钮只等 100ms；键盘聚焦也弹。
/// WinUI 的系统提示改不了延迟，所以自己画。
/// </summary>
internal sealed class CaptureTooltips
{
    private const int FirstDelay = 500;
    private const int NextDelay = 100;
    private const int Grace = 300;

    private readonly CaptureChrome _chrome;
    private readonly ConditionalWeakTable<FrameworkElement, StrongBox<string?>> _titles = new();
    private Popup? _popup;
    private FrameworkElement? _target;
    private int _generation;
    private long _closedAt = long.MinValue / 2;

    public CaptureTooltips(CaptureChrome chrome) => _chrome = chrome;

    public bool IsOpen => _popup is { IsOpen: true };

    /// <summary>给控件挂提示文字；再次调用只换文字，null 表示不提示。</summary>
    public void Set(FrameworkElement target, string? title)
    {
        if (_titles.TryGetValue(target, out var box))
        {
            box.Value = title;
            if (ReferenceEquals(_target, target)) Hide(target);
            return;
        }
        _titles.Add(target, new StrongBox<string?>(title));
        target.PointerEntered += (_, _) => Schedule(target);
        target.PointerExited += (_, _) => Hide(target);
        // 按钮自己会吃掉按下事件，要连已处理的一起收。
        target.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Hide(target)), true);
        target.GotFocus += (_, _) => { if (target is Control { FocusState: FocusState.Keyboard }) Schedule(target); };
        target.LostFocus += (_, _) => Hide(target);
        target.Unloaded += (_, _) => Hide(target);
    }

    public void HideAll()
    {
        _generation++;
        _target = null;
        if (_popup is null) return;
        _popup.IsOpen = false;
        _popup = null;
        _closedAt = Environment.TickCount64;
    }

    private void Hide(FrameworkElement target)
    {
        if (ReferenceEquals(_target, target)) HideAll();
    }

    private async void Schedule(FrameworkElement target)
    {
        try
        {
            var delay = _popup is not null || Environment.TickCount64 - _closedAt < Grace ? NextDelay : FirstDelay;
            HideAll();
            _target = target;
            var generation = _generation;
            await Task.Delay(delay);
            if (generation != _generation || !_titles.TryGetValue(target, out var box) || box.Value is not { Length: > 0 } title) return;
            Show(target, title);
        }
        catch (Exception error)
        {
            Core.Diagnostics.Log.Error("显示截图提示气泡失败", error);
        }
    }

    private void Show(FrameworkElement target, string title)
    {
        if (target.XamlRoot is not { } root || !target.IsLoaded) return;
        var label = _chrome.Text(title, 11, _chrome.LabelColor, semibold: false);
        label.TextWrapping = TextWrapping.Wrap;
        var bubble = new Border
        {
            Padding = new Thickness(8, 4, 8, 4),
            MaxWidth = 320,
            CornerRadius = new CornerRadius(_chrome.Palette.CardCorner == 0 ? 0 : 6),
            Background = Palette.Brush(Palette.Alpha(_chrome.SettingsFill, 1)),
            BorderBrush = Palette.Brush(_chrome.PanelStroke),
            BorderThickness = new Thickness(1),
            Child = label,
        };
        bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = bubble.DesiredSize;
        var origin = target.TransformToVisual(null).TransformPoint(new Point(0, 0));
        var x = Math.Clamp(origin.X + (target.ActualWidth - size.Width) / 2, 4, Math.Max(4, root.Size.Width - size.Width - 4));
        var y = origin.Y - size.Height - 6;
        if (y < 4) y = origin.Y + target.ActualHeight + 6;
        _popup = new Popup { XamlRoot = root, Child = bubble, IsHitTestVisible = false, HorizontalOffset = x, VerticalOffset = y };
        _popup.IsOpen = true;
    }
}

/// <summary>圆角矩形几何。WinUI 的 RectangleGeometry 没有圆角，遮罩挖洞要自己拼路径。</summary>
internal static class RoundedGeometry
{
    public static PathFigure Figure(Rect rect, double radius)
    {
        var r = Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2));
        var figure = new PathFigure { StartPoint = new Point(rect.Left + r, rect.Top), IsClosed = true, IsFilled = true };
        void Line(double x, double y) => figure.Segments.Add(new LineSegment { Point = new Point(x, y) });
        void Arc(double x, double y)
        {
            if (r > 0) figure.Segments.Add(new ArcSegment { Point = new Point(x, y), Size = new Size(r, r), SweepDirection = SweepDirection.Clockwise });
        }
        Line(rect.Right - r, rect.Top); Arc(rect.Right, rect.Top + r);
        Line(rect.Right, rect.Bottom - r); Arc(rect.Right - r, rect.Bottom);
        Line(rect.Left + r, rect.Bottom); Arc(rect.Left, rect.Bottom - r);
        Line(rect.Left, rect.Top + r); Arc(rect.Left + r, rect.Top);
        return figure;
    }

    /// <summary>外框减去内框（奇偶填充），用来画选区外的遮罩和边距那一圈。</summary>
    public static PathGeometry Ring(Rect outer, double outerRadius, Rect inner, double innerRadius)
    {
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        geometry.Figures.Add(Figure(outer, outerRadius));
        if (inner.Width > 0 && inner.Height > 0) geometry.Figures.Add(Figure(inner, innerRadius));
        return geometry;
    }
}

/// <summary>
/// 双缓冲的圆角环形几何（外框减内框，奇偶填充）。悬停吸附框每帧都在动，以前每帧新建一整套
/// PathGeometry / PathFigure / 线段（二十来个 WinRT 对象）再换掉遮罩，UI 线程分配和 GC 跟着涨。
/// 这里固定两份几何轮流用：改的永远是当前没挂在 Path 上的那份，改完再赋给 Path.Data，
/// 属性一换 WinUI 必定重绘（不依赖已挂上的几何在原地改顶点后能否触发失效）；几何没变时什么都不做。
/// 内框为空时把内框图形整个拿掉，不留 0×0 的退化闭合图形。
/// </summary>
internal sealed class MutableRingGeometry
{
    private readonly Buffer[] _buffers = [new(), new()];
    private int _front = -1;
    private (Rect Outer, double OuterRadius, Rect Inner, double InnerRadius, bool HasInner) _last;

    /// <summary>最近一次更新后应该挂在 Path.Data 上的几何。</summary>
    public PathGeometry? Current => _front >= 0 ? _buffers[_front].Geometry : null;

    /// <summary>几何有变化时更新后台那份并返回 true，调用方随后把 <see cref="Current"/> 赋给 Path.Data。</summary>
    public bool Update(Rect outer, double outerRadius, Rect inner, double innerRadius)
    {
        var hasInner = inner.Width > 0 && inner.Height > 0;
        var key = (outer, Clamp(outerRadius, outer), hasInner ? inner : new Rect(0, 0, 0, 0), hasInner ? Clamp(innerRadius, inner) : 0, hasInner);
        if (_front >= 0 && key == _last) return false;
        _last = key;
        var back = _front == 0 ? 1 : 0;
        _buffers[back].Set(key.Item1, key.Item2, key.Item3, key.Item4, hasInner);
        _front = back;
        return true;
    }

    private static double Clamp(double radius, Rect rect) => Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2));

    private sealed class Buffer
    {
        private readonly RoundedFigure _outer = new();
        private readonly RoundedFigure _inner = new();
        private bool _innerAttached;

        public Buffer()
        {
            Geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
            Geometry.Figures.Add(_outer.Figure);
        }

        public PathGeometry Geometry { get; }

        public void Set(Rect outer, double outerRadius, Rect inner, double innerRadius, bool hasInner)
        {
            _outer.Set(outer, outerRadius);
            if (hasInner)
            {
                _inner.Set(inner, innerRadius);
                if (!_innerAttached) { Geometry.Figures.Add(_inner.Figure); _innerAttached = true; }
            }
            else if (_innerAttached)
            {
                Geometry.Figures.Remove(_inner.Figure);
                _innerAttached = false;
            }
        }
    }

    /// <summary>四条边 + 四段圆角；圆角为 0 时圆弧两端重合，按规范不绘制。</summary>
    private sealed class RoundedFigure
    {
        private readonly LineSegment[] _lines = [new(), new(), new(), new()];
        private readonly ArcSegment[] _arcs = [new(), new(), new(), new()];

        public RoundedFigure()
        {
            Figure = new PathFigure { IsClosed = true, IsFilled = true };
            for (var index = 0; index < 4; index++)
            {
                _arcs[index].SweepDirection = SweepDirection.Clockwise;
                Figure.Segments.Add(_lines[index]);
                Figure.Segments.Add(_arcs[index]);
            }
        }

        public PathFigure Figure { get; }

        public void Set(Rect rect, double r)
        {
            var size = new Size(r, r);
            Figure.StartPoint = new Point(rect.Left + r, rect.Top);
            _lines[0].Point = new Point(rect.Right - r, rect.Top); _arcs[0].Point = new Point(rect.Right, rect.Top + r);
            _lines[1].Point = new Point(rect.Right, rect.Bottom - r); _arcs[1].Point = new Point(rect.Right - r, rect.Bottom);
            _lines[2].Point = new Point(rect.Left + r, rect.Bottom); _arcs[2].Point = new Point(rect.Left, rect.Bottom - r);
            _lines[3].Point = new Point(rect.Left, rect.Top + r); _arcs[3].Point = new Point(rect.Left + r, rect.Top);
            for (var index = 0; index < 4; index++) _arcs[index].Size = size;
        }
    }
}

/// <summary>支持按交互状态动态切换光标的 Canvas（仅形状变化时更新 ProtectedCursor）。</summary>
internal sealed partial class CursorCanvas : Canvas
{
    private readonly Dictionary<InputSystemCursorShape, InputSystemCursor> _cursors = [];
    private InputSystemCursorShape? _currentShape;

    public void SetCursor(InputSystemCursorShape shape)
    {
        if (_currentShape == shape) return;
        _currentShape = shape;
        if (!_cursors.TryGetValue(shape, out var cursor))
        {
            cursor = InputSystemCursor.Create(shape);
            _cursors[shape] = cursor;
        }
        ProtectedCursor = cursor;
    }
}

/// <summary>支持按交互状态动态切换光标的 Grid（Border 为 sealed，无法继承）。</summary>
internal sealed partial class CursorGrid : Grid
{
    private readonly Dictionary<InputSystemCursorShape, InputSystemCursor> _cursors = [];
    private InputSystemCursorShape? _currentShape;

    public void SetCursor(InputSystemCursorShape shape)
    {
        if (_currentShape == shape) return;
        _currentShape = shape;
        if (!_cursors.TryGetValue(shape, out var cursor))
        {
            cursor = InputSystemCursor.Create(shape);
            _cursors[shape] = cursor;
        }
        ProtectedCursor = cursor;
    }
}
