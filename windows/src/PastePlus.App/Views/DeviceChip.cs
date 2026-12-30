using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Sync;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 设备栏上的一台设备（对齐 macOS b2c5792 简化后的 DeviceBarChip）：
/// 设备自己不画框也没有阴影，高亮由外层共享的滑块统一承载；图标为浅底无描边、无状态灯，
/// 发送中亮进度圈，送到/失败后进度圈收掉，只剩实底的对勾或叹号。
/// </summary>
internal sealed class DeviceChip
{
    private const double NameSize = 12;
    private const double HintSize = 10;

    private readonly Palette _palette;
    private readonly DeviceBarStyle _style;
    private readonly int _count;
    private readonly bool _isKeyboard;
    private readonly int? _number;
    /// <summary>出现和摇晃。</summary>
    private readonly CompositeTransform _move = new();
    private readonly ScaleTransform _bump = new();
    private readonly ScaleTransform _resultZoom = new();
    private readonly Grid _body;
    private readonly Border _iconSurface;
    private readonly FontIcon _iconGlyph;
    private readonly Border _ripple;
    private readonly ScaleTransform _rippleScale = new();
    private readonly DeviceRing _ring;
    private readonly Border _result;
    private readonly FontIcon _resultGlyph;
    private readonly TextBlock _name;
    private readonly TextBlock _hint;
    private readonly TextBlock? _numberLabel;

    private Color _color;
    private bool _isLit;
    private bool _isRefused;
    private bool _hasLanded;
    private OutgoingDelivery? _delivery;
    private OutgoingPhase? _outcome;

    public DeviceChip(Palette palette, SyncDeviceStatus device, DeviceBarLayout layout, DeviceChipFrame frame, int count, bool isKeyboard, int? number)
    {
        (_palette, _style, _count, _isKeyboard, _number, Frame, DeviceId) = (palette, layout.Style, count, isKeyboard, number, frame, device.Id);
        var side = layout.IconSize;
        var iconCorner = SyncDeviceTile.Corner(palette, side);
        var iconRadius = new CornerRadius(iconCorner);

        _iconGlyph = Glyph(device.Platform == SyncPlatform.Mac ? Icons.Laptop : Icons.Desktop, Math.Round(side * 0.45), palette.TextPrimary);
        (_iconGlyph.HorizontalAlignment, _iconGlyph.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        _iconSurface = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = iconRadius,
            Child = _iconGlyph,
            RenderTransform = _bump,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        _ripple = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = iconRadius,
            BorderThickness = new Thickness(1.5),
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransform = _rippleScale,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        _ring = new DeviceRing(palette, side);
        _resultGlyph = Glyph(Icons.Check, Math.Round(side * 0.5), palette.SuccessForeground);
        (_resultGlyph.HorizontalAlignment, _resultGlyph.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        _result = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = iconRadius,
            Child = _resultGlyph,
            Opacity = 0,
            RenderTransform = _resultZoom,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        var icon = new Grid { Width = side, Height = side, Children = { _iconSurface, _ripple, _ring.Element, _result } };

        var isTile = _style == DeviceBarStyle.Tiles;
        _name = Label("", isTile ? 11 : NameSize, palette.TextPrimary, FontWeights.SemiBold);
        _hint = Label("", isTile ? 10 : HintSize, palette.TextMuted, FontWeights.Medium);
        foreach (var label in new[] { _name, _hint })
        {
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            if (isTile) label.TextAlignment = TextAlignment.Center;
        }

        FrameworkElement content;
        if (isTile)
        {
            content = new StackPanel { Spacing = 2, Padding = new Thickness(4, 6, 4, 0), Children = { icon, new StackPanel { Children = { _name, _hint } } } };
        }
        else
        {
            var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _name, _hint } };
            var rightPad = number.HasValue ? 22 : 8;
            var row = new Grid { ColumnSpacing = 9, Padding = new Thickness(_style == DeviceBarStyle.Strip ? 7 : 9, 0, rightPad, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(texts, 1);
            row.Children.Add(icon);
            row.Children.Add(texts);
            content = row;
        }

        _body = new Grid { Children = { content } };
        if (number is { } num)
        {
            // 只写数字，不套键帽框（Design System §6.1）。
            _numberLabel = new TextBlock
            {
                Text = num.ToString(),
                FontSize = 10,
                FontWeight = FontWeights.Medium,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                Foreground = Palette.Brush(palette.TextMuted),
                IsHitTestVisible = false,
                HorizontalAlignment = isTile ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = isTile ? VerticalAlignment.Top : VerticalAlignment.Center,
                Margin = isTile ? new Thickness(7, 5, 0, 0) : new Thickness(0, 0, 9, 0),
            };
            _body.Children.Add(_numberLabel);
        }

        Element = new Grid { Width = frame.Width, Height = frame.Height, RenderTransform = _move, Opacity = 0, Children = { _body } };
        Canvas.SetLeft(Element, frame.X);
        Canvas.SetTop(Element, frame.Y);
        Refresh(device);
    }

    public Grid Element { get; }
    public DeviceChipFrame Frame { get; }
    public string DeviceId { get; }
    public string Name { get; private set; } = "";
    /// <summary>不能发过去的原因。能发时为 null。</summary>
    public string? Obstacle { get; private set; }

    public static string RestHint(bool isKeyboard) => isKeyboard ? L("可以发送", "Ready") : L("拖到这里发送", "Drop here to send");

    public static string LitHint(int count, bool isKeyboard) => (isKeyboard, count > 1) switch
    {
        (true, true) => L($"回车发送 {count} 条", $"Enter to send {count}"),
        (true, false) => L("回车发送", "Enter to send"),
        (false, true) => L($"松手发送 {count} 条", $"Release to send {count}"),
        (false, false) => L("松手发送", "Release to send"),
    };

    /// <summary>完整写出名字和每一步的提示需要的宽度。拖拽途中宽度不变，设备不会挪位置。</summary>
    public static double IdealWidth(SyncDeviceStatus device, int count, bool isKeyboard)
    {
        string[] hints = OutgoingDeliveries.Obstacle(device) is { } reason
            ? [reason]
            : [RestHint(isKeyboard), LitHint(count, isKeyboard), L("正在发送 100%", "Sending 100%")];
        var widest = Math.Max(Measure(device.Name, NameSize, FontWeights.SemiBold), hints.Max(hint => Measure(hint, HintSize, FontWeights.Medium)));
        return Math.Ceiling(widest) + 7 + 26 + 9 + 14 + (isKeyboard ? 14 : 0);

        static double Measure(string text, double size, FontWeight weight)
        {
            var label = Label(text, size, default, weight);
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width;
        }
    }

    // ───────────── 每一步 ─────────────

    /// <summary>一个接一个出现。</summary>
    public void Appear(int index)
    {
        if (!Motion.IsEnabled)
        {
            Motion.To(Element, "Opacity", 1, 0.15);
            return;
        }
        var delay = index * 0.05;
        Motion.To(_move, "TranslateY", 0, 0.32, Motion.Spring(0.6), from: 8, delay);
        Motion.To(Element, "Opacity", 1, 0.18, delay: delay);
    }

    /// <summary>一起离开。</summary>
    public void Leave()
    {
        if (Motion.IsEnabled) Motion.To(_move, "TranslateY", 8, 0.16, Motion.In);
        Motion.To(Element, "Opacity", 0, 0.16, Motion.In);
    }

    /// <summary>拖着或键盘选设备时设备上线或离线。只更新能不能发，位置不变。</summary>
    public void Refresh(SyncDeviceStatus device)
    {
        Name = device.Name;
        Obstacle = OutgoingDeliveries.Obstacle(device);
        _color = Palette.GroupColor(device.Color);
        Paint();
    }

    public void SetLit(bool isLit)
    {
        if (_isLit == isLit) return;
        _isLit = isLit;
        if (isLit) _isRefused = false;
        Paint();
    }

    /// <summary>在收不到的设备上松手或回车：摇一摇，原因写在它上面。</summary>
    public void Refuse()
    {
        _isRefused = true;
        Shake();
        Paint();
    }

    /// <summary>发出以后，只剩收到的那台是亮的，其余降到 0.35。</summary>
    public void Follow(OutgoingDelivery delivery)
    {
        if (_numberLabel is not null) _numberLabel.Opacity = 0;
        if (delivery.DeviceId != DeviceId)
        {
            Motion.To(_body, "Opacity", 0.35, 0.18);
            return;
        }
        _delivery = delivery;
        _isLit = false;
        Paint();
    }

    /// <summary>卡片进了图标：图标被顶一下，荡开一圈，开始走进度。</summary>
    public void Land()
    {
        if (_delivery is not { } delivery || _hasLanded) return;
        _hasLanded = true;
        _ring.Appear(_color, delivery);
        PlayRipple();
        if (!Motion.IsEnabled) return;
        Motion.Through(_bump, "ScaleX", (0, 1), (0.1, 1.16), (0.34, 1));
        Motion.Through(_bump, "ScaleY", (0, 1), (0.1, 1.16), (0.34, 1));
    }

    public void Progress()
    {
        if (_delivery is not { } delivery || _outcome is not null) return;
        _ring.Update(delivery);
        SetHint(Hint(), HintColor(), isFading: false);
    }

    /// <summary>有了结果，进度圈收掉，图标换成实底对勾或叹号。</summary>
    public void Finish(OutgoingPhase outcome)
    {
        _outcome = outcome;
        var (fill, ink, glyph) = outcome switch
        {
            OutgoingPhase.Delivered => (_palette.Success, _palette.SuccessForeground, Icons.Check),
            OutgoingPhase.Failed => (_palette.DangerFill, _palette.DangerForeground, Icons.Warning),
            _ => (default(Color), default(Color), ""),
        };
        if (glyph.Length > 0)
        {
            _resultGlyph.Glyph = glyph;
            _resultGlyph.Foreground = Palette.Brush(ink);
            _result.Background = Palette.Brush(fill);
            // 对勾和叹号自己是实底的，外面进度圈收掉（Design System §6.1）。
            _ring.FadeOut();
            Motion.To(_iconSurface, "Opacity", 0, 0.12);
            Motion.To(_result, "Opacity", 1, 0.14);
            if (Motion.IsEnabled)
            {
                Motion.To(_resultZoom, "ScaleX", 1, 0.3, Motion.Spring(0.9), from: 0.5);
                Motion.To(_resultZoom, "ScaleY", 1, 0.3, Motion.Spring(0.9), from: 0.5);
            }
        }
        if (outcome == OutgoingPhase.Failed) Shake();
        Paint();
    }

    /// <summary>进度平滑地走，每一帧调用一次。</summary>
    public bool Step() => _ring.Step();

    private void Shake()
    {
        if (Motion.IsEnabled) Motion.Through(_move, "TranslateX", (0.06, -6), (0.14, 6), (0.21, -4), (0.28, 3), (0.34, 0));
    }

    private void PlayRipple()
    {
        if (!Motion.IsEnabled) return;
        _ripple.BorderBrush = Palette.Brush(_color);
        Motion.To(_rippleScale, "ScaleX", 1.6, 0.55, Motion.Out, from: 1);
        Motion.To(_rippleScale, "ScaleY", 1.6, 0.55, Motion.Out, from: 1);
        Motion.To(_ripple, "Opacity", 0, 0.55, Motion.Out, from: 0.65);
    }

    // ───────────── 样子 ─────────────

    private void Paint()
    {
        var isReady = Obstacle is null || _delivery is not null;
        var iconTint = isReady ? _color : Desaturate(_color);
        _iconGlyph.Foreground = Palette.Brush(iconTint);
        _iconSurface.Background = Palette.Brush(iconTint, 0.18);
        if (_outcome is null) _iconSurface.Opacity = isReady ? 1 : 0.6;

        _name.Text = Name;
        _name.Foreground = Palette.Brush(isReady ? _palette.TextPrimary : _palette.TextMuted);

        if (_numberLabel is not null)
        {
            _numberLabel.Foreground = Palette.Brush(_isLit ? _palette.TextPrimary : _palette.TextMuted);
            _numberLabel.Opacity = _delivery is null && Obstacle is null ? 1 : 0;
        }

        SetHint(Hint(), HintColor(), isFading: true);
        AutomationProperties.SetName(Element, $"{Name}{L("，", ", ")}{Obstacle ?? L("可以发送", "ready")}");
    }

    private static Color Desaturate(Color color)
    {
        var gray = (byte)(0.299 * color.R + 0.587 * color.G + 0.114 * color.B);
        return Color.FromArgb(color.A,
            (byte)(gray + (color.R - gray) * 0.2),
            (byte)(gray + (color.G - gray) * 0.2),
            (byte)(gray + (color.B - gray) * 0.2));
    }

    private void SetHint(string text, Color color, bool isFading)
    {
        _hint.Foreground = Palette.Brush(color);
        if (_hint.Text == text) return;
        var isFirst = _hint.Text.Length == 0;
        _hint.Text = text;
        ToolTipService.SetToolTip(_hint, null);
        if (isFading && !isFirst) Motion.To(_hint, "Opacity", 1, 0.16, from: 0.1);
    }

    private string Hint()
    {
        var isTile = _style == DeviceBarStyle.Tiles;
        switch (_outcome)
        {
            case OutgoingPhase.Delivered: return L("已送到", "Delivered");
            case OutgoingPhase.Cancelled: return L("已取消", "Cancelled");
            // 叹号已经说了没送到，地方留给原因（对齐 macOS b2c5792）。
            case OutgoingPhase.Failed: return isTile ? L("没有送到", "Not delivered") : (_delivery?.Failure ?? L("没有送到", "Not delivered"));
        }
        if (_delivery is { } delivery)
        {
            if (delivery.Phase == OutgoingPhase.Waiting) return L("等它连上…", "Waiting…");
            if (delivery.Phase == OutgoingPhase.Paused) return L("等流量恢复", "Waiting for data");
            if (isTile) return delivery.Percent ?? L("发送中", "Sending");
            return delivery.Percent is { } percent ? L($"正在发送 {percent}", $"Sending {percent}") : L("正在发送", "Sending");
        }
        if (Obstacle is { } obstacle) return obstacle;
        if (isTile && !_isKeyboard) return _isLit ? L("松手发送", "Release") : L("拖到这里", "Drop here");
        if (isTile && _isLit) return L("回车发送", "Enter");
        return _isLit ? LitHint(_count, _isKeyboard) : RestHint(_isKeyboard);
    }

    private Color HintColor()
    {
        if (_outcome == OutgoingPhase.Failed) return _palette.Danger;
        if (_outcome == OutgoingPhase.Delivered) return _palette.Success;
        if (_isRefused) return _palette.Warning;
        return _isLit && Obstacle is null && _delivery is null ? _palette.TextPrimary : _palette.TextMuted;
    }
}

/// <summary>图标外面的一圈进度。</summary>
internal sealed class DeviceRing
{
    private const double Gap = 3.5;

    private readonly double _side;
    private readonly double _corner;
    private readonly Border _track;
    private readonly Polyline _done;
    private double _target;
    private double _shown;

    public DeviceRing(Palette palette, double icon)
    {
        _side = icon + Gap * 2;
        // 方角主题里图标是方的，进度圈跟着方。
        _corner = palette.ControlCorner > 0 ? SyncDeviceTile.Corner(palette, icon) + Gap : 0;
        // 描边以路径为中心，底圈往外让出半条线，两圈才重合。
        _track = new Border { Margin = new Thickness(-1), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(_corner + (_corner > 0 ? 1 : 0)), Opacity = 0.2 };
        _done = new Polyline { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        Element = new Grid { Width = _side, Height = _side, Margin = new Thickness(-Gap), Opacity = 0, IsHitTestVisible = false, Children = { _track, _done } };
    }

    public Grid Element { get; }

    public void Appear(Color color, OutgoingDelivery delivery)
    {
        SetColor(color);
        Update(delivery);
        Draw();
        Motion.To(Element, "Opacity", 1, 0.14);
    }

    public void FadeOut() => Motion.To(Element, "Opacity", 0, 0.18);

    public void SetColor(Color color)
    {
        _track.BorderBrush = Palette.Brush(color);
        _done.Stroke = Palette.Brush(color);
    }

    public void Update(OutgoingDelivery delivery)
    {
        // 一开始就有一小段，看得出已经在走。
        _target = Math.Max(_target, delivery.Phase == OutgoingPhase.Delivered ? 1 : Math.Max(0.07, delivery.Fraction));
        _done.Opacity = delivery.Phase is OutgoingPhase.Waiting or OutgoingPhase.Paused ? 0.4 : 1;
    }

    public bool Step()
    {
        if (_shown >= _target) return false;
        _shown = Motion.IsEnabled && _target - _shown > 0.004 ? _shown + (_target - _shown) * 0.22 : _target;
        Draw();
        return _shown < _target;
    }

    private void Draw()
    {
        var points = new PointCollection();
        foreach (var (x, y) in DeviceBarRing.Points(_side, _corner, _shown)) points.Add(new Point(x, y));
        _done.Points = points;
    }
}
