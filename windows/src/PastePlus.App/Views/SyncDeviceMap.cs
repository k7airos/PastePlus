using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Sync;
using Windows.Foundation;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace PastePlus.App.Views;

/// <summary>
/// 同步页的主画面：左边是这台电脑，右边是其他设备，中间的线就是它们之间的连接，经过早早集市的会穿过它（mac SyncDeviceMap.swift）。
/// 状态一直在变，所以只在设备有增减时重建，其他时候原地更新，动画才不会断。
/// </summary>
internal sealed class SyncDeviceMap
{
    private const double OwnWidth = 134;
    /// <summary>名字后面的箭头占的宽度。</summary>
    private const double ChevronSpace = 14;

    private readonly Palette _palette;
    private readonly Actions _actions;
    private static bool Animates => Motion.AnimationsEnabled;
    private readonly Canvas _lines = new() { IsHitTestVisible = false };
    /// <summary>早早集市站在线的上面，要能点。</summary>
    private readonly Canvas _stops = new();
    private readonly Grid _layout;
    private readonly StackPanel _others = new() { Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly SyncDeviceTile _own;
    private readonly TextBlock _ownName;
    private readonly TextBlock _ownCaption;
    private readonly FontIcon _ownChevron;
    private readonly Button _ownButton;
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    /// <summary>附近找到的电脑。</summary>
    private readonly Dictionary<string, (Border Tile, SyncLinkLine Line)> _found = new(StringComparer.Ordinal);
    private readonly Grid _vacantTile;
    private readonly TextBlock _vacantCaption;
    private readonly StackPanel _vacancy;
    private readonly SyncSearchWaves _waves;
    private readonly SyncLinkLine _vacantLine;
    private readonly Button _add;
    private readonly SyncMarketStop _stop;
    private SyncStatus _status = SyncStatus.Empty;
    private bool _isOn;
    private bool _suggestsMarket;
    private string? _shown;

    /// <summary>图上点了什么要做什么。</summary>
    /// <param name="Editor">改名、换颜色和移除的小卡片，参数是设备的编号。</param>
    /// <param name="Remove">从右键菜单移除。</param>
    /// <param name="Meet">连接附近找到的那台。</param>
    /// <param name="Market">早早集市的小卡片。</param>
    /// <param name="Suggestion">点了线上那个空位。</param>
    public sealed record Actions(Func<string, Flyout> Editor, Action<SyncDeviceStatus> Remove, Action<string> Meet, Action Add, Func<Flyout> Market, Action Suggestion);

    /// <summary>右边的一台设备。</summary>
    private sealed record Row(SyncDeviceTile Tile, TextBlock Name, TextBlock Detail, SyncLinkLine Line, SyncRouteBadge Badge, Button Element)
    {
        public required SyncDeviceStatus Device { get; set; }
    }

    public SyncDeviceMap(Palette palette, Actions actions)
    {
        (_palette, _actions) = (palette, actions);
        _own = new SyncDeviceTile(palette, SyncPlatform.Windows, 44, Animates);
        _ownName = Name("");
        // 两边留一样宽，名字才能对准图标的正中。
        _ownName.MaxWidth = OwnWidth - ChevronSpace * 2;
        _ownName.Margin = new Thickness(ChevronSpace, 0, 0, 0);
        _ownCaption = Label("", 11, palette.TextMuted, FontWeights.Medium);
        _ownCaption.HorizontalAlignment = HorizontalAlignment.Center;
        _ownChevron = Chevron();
        var ownTitle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _ownName, _ownChevron } };
        _ownButton = DeviceButton(() => _status.DeviceId, _own, _ownChevron, new StackPanel
        {
            Width = OwnWidth, Spacing = 8, Children = { _own.Element, new StackPanel { Spacing = 1, Children = { ownTitle, _ownCaption } } },
        }, remove: null);

        // 还没有其他设备时，右边留一个空位，和这台电脑左右对称。
        _waves = new SyncSearchWaves(palette, 44);
        _vacantTile = EmptyTile(Icons.Laptop, 44);
        _vacantTile.Children.Insert(0, _waves.Element);
        var vacantTitle = Label(L("另一台电脑", "Another computer"), 13, palette.TextMuted, FontWeights.Medium);
        _vacantCaption = Label(" ", 11, palette.TextMuted, FontWeights.Medium);
        vacantTitle.HorizontalAlignment = _vacantCaption.HorizontalAlignment = HorizontalAlignment.Center;
        _vacancy = new StackPanel { Width = OwnWidth, Spacing = 8, Children = { _vacantTile, new StackPanel { Spacing = 1, Children = { vacantTitle, _vacantCaption } } } };
        _vacantLine = new SyncLinkLine(palette, _lines, Animates, () => { });

        var addTitle = Label(L("添加电脑", "Add a Computer"), 13, palette.TextSecondary);
        addTitle.VerticalAlignment = VerticalAlignment.Center;
        _add = PlainButton(palette, Line(EmptyTile(PlusGlyph, 38), addTitle));
        AutomationProperties.SetName(_add, addTitle.Text);
        _add.Click += (_, _) => _actions.Add();

        _stop = new SyncMarketStop(palette, Animates);
        _stops.Children.Add(_stop.Element);
        _stop.Element.Click += (_, _) =>
        {
            if (_suggestsMarket) _actions.Suggestion();
            else _actions.Market().ShowAt(_stop.Element);
        };

        _layout = new Grid();
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_others, 1);
        _layout.Children.Add(_ownButton);
        _layout.Children.Add(_others);
        Element = new Grid { Children = { _lines, _layout, _stops } };
        // 一行里的说明换行、设备增减都会让位置变，线要跟着走。
        Element.SizeChanged += (_, _) => PlaceLines();
        _layout.SizeChanged += (_, _) => PlaceLines();
        _others.SizeChanged += (_, _) => PlaceLines();
        // 离开这一页后不留着还在跑的动画。
        Element.Unloaded += (_, _) =>
        {
            foreach (var row in _rows.Values) row.Line.Stop();
            foreach (var (_, line) in _found.Values) line.Stop();
            _vacantLine.Stop();
            _waves.IsMoving = false;
        };
    }

    public Grid Element { get; }

    /// <param name="isOn">这台电脑开着同步。还没有开始时也算。</param>
    /// <param name="isWaiting">正等着另一台电脑来连，或者用恢复码加入后还在找。</param>
    /// <param name="nearby">正在找时，附近找到的电脑。</param>
    /// <param name="suggestsMarket">有电脑连不上、又还没有用早早集市，在线上画出一个空位。</param>
    /// <param name="canAdd">显示「添加电脑」。</param>
    public void Update(SyncStatus status, bool isOn, bool isWaiting, IReadOnlyList<SyncNearbyDevice> nearby, bool suggestsMarket, bool canAdd)
    {
        (_status, _isOn, _suggestsMarket) = (status, isOn, suggestsMarket);
        var ownColor = Palette.GroupColor(status.DeviceColor);
        var ownName = status.DeviceName.Length > 0 ? status.DeviceName : Environment.MachineName;
        _own.Update(ownColor, isOn && status.HasNetwork ? SyncDeviceLight.On : SyncDeviceLight.Off);
        _ownCaption.Text = status.HasNetwork ? L("这台电脑", "This computer") : L("没有网络", "No network");
        _ownName.Text = ownName;
        // 还没有开始同步时，名字和颜色都改不了。
        _ownChevron.Opacity = status.IsConfigured ? 1 : 0;
        _ownButton.IsHitTestVisible = _ownButton.IsTabStop = status.IsConfigured;
        Describe(_ownButton, ownName);

        if (status.Devices.Count > 0) nearby = [];
        var isPaired = status.Devices.Count == 0 && nearby.Count == 0;
        var showsAdd = canAdd && status.Devices.Count > 0;
        var shown = string.Join('|', status.Devices.Select(device => device.Id).Append(showsAdd ? "+" : "").Concat(nearby.Select(device => device.Id + device.Name)));
        if (shown != _shown)
        {
            _shown = shown;
            Rebuild(status.Devices, nearby, showsAdd);
        }
        _add.IsEnabled = isOn;

        var showsStop = status.Relay.Address.Length > 0 || suggestsMarket;
        _layout.HorizontalAlignment = isPaired ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        _layout.ColumnDefinitions[1].Width = isPaired ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _layout.ColumnSpacing = showsStop ? 124 : isPaired ? 88 : 64;
        _layout.Padding = isPaired ? new Thickness(16, 20, 16, 20) : new Thickness(8, 20, 16, 20);
        Element.MinHeight = showsStop ? 176 : 0;
        _ownButton.VerticalAlignment = _others.VerticalAlignment = _layout.VerticalAlignment = VerticalAlignment.Center;

        foreach (var device in status.Devices)
        {
            var row = _rows[device.Id];
            var color = Palette.GroupColor(device.Color);
            row.Device = device;
            row.Tile.Update(color, device.IsConnected ? SyncDeviceLight.On : device.Connection == SyncConnection.Connecting ? SyncDeviceLight.Waiting : SyncDeviceLight.Off);
            row.Name.Text = device.Name;
            Describe(row.Element, device.Name);
            row.Badge.Update(isOn ? device.Connection : SyncConnection.Offline);
            row.Line.Update(isOn && device.IsConnected, isOn && device.Connection == SyncConnection.Connecting, ownColor, color);
        }
        foreach (var (_, line) in _found.Values) line.Update(isConnected: false, isConnecting: true, ownColor, ownColor);
        _vacantCaption.Text = isWaiting ? L("正在等它…", "Waiting…") : " ";
        _vacantLine.IsVisible = isPaired;
        _vacantLine.Update(isConnected: false, isConnecting: isPaired && isWaiting, ownColor, ownColor);
        _waves.IsMoving = isPaired && isWaiting && Animates;
        _stop.Update(
            status, isOn, showsStop, suggestsMarket, isInUse: IsMarketInUse,
            isSlow: status.Devices.Any(device => device is { Connection: SyncConnection.Relay, Slowness: not null }));
        RefreshTimes();
        // 换了一条路，但大小没有变，线也要重新摆。
        PlaceLines();
    }

    /// <summary>「刚刚还连着」「5 分钟前」会随时间变化。</summary>
    public void RefreshTimes()
    {
        foreach (var row in _rows.Values) row.Detail.Text = _isOn ? Describe(row.Device, _status.Relay) : L("没有连接", "Not connected");
    }

    /// <summary>有一份内容正在走：一个点沿着连线移动，到了那头荡开一圈。经过早早集市时它跳一下。</summary>
    public void Show(SyncPulse pulse)
    {
        if (!Animates || !_rows.TryGetValue(pulse.DeviceId, out var row)) return;
        var target = pulse.IsOutgoing ? row.Tile : _own;
        row.Line.Carry(pulse.IsOutgoing, Palette.GroupColor(pulse.IsOutgoing ? _status.DeviceColor : row.Device.Color), target.Ripple);
        if (row.Device.Connection == SyncConnection.Relay) _stop.Bounce();
    }

    private void Rebuild(IReadOnlyList<SyncDeviceStatus> devices, IReadOnlyList<SyncNearbyDevice> nearby, bool showsAdd)
    {
        // 还在的设备沿用原来的一行，新来的那台才有连上的动画。
        var kept = new Dictionary<string, Row>(_rows, StringComparer.Ordinal);
        _rows.Clear();
        _others.Children.Clear();
        foreach (var (_, line) in _found.Values) line.Remove();
        _found.Clear();
        foreach (var device in devices)
        {
            if (!kept.Remove(device.Id, out var row)) row = Build(device);
            _rows[device.Id] = row;
            _others.Children.Add(row.Element);
        }
        foreach (var row in kept.Values)
        {
            row.Line.Remove();
            _lines.Children.Remove(row.Badge.Element);
        }
        foreach (var device in nearby) _others.Children.Add(BuildFound(device));
        if (devices.Count == 0 && nearby.Count == 0) _others.Children.Add(_vacancy);
        if (showsAdd) _others.Children.Add(_add);
    }

    private Row Build(SyncDeviceStatus device)
    {
        var tile = new SyncDeviceTile(_palette, device.Platform, 38, Animates);
        var (name, detail) = (Name(device.Name), Detail(""));
        var chevron = Chevron();
        // 名字太长时自己截短，箭头一直跟在后面。
        var title = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(chevron, 1);
        title.Children.Add(name);
        title.Children.Add(chevron);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
        var button = DeviceButton(() => device.Id, tile, chevron, Line(tile.Element, texts), () => _actions.Remove(_rows[device.Id].Device));
        var line = new SyncLinkLine(_palette, _lines, Animates, tile.Ripple);
        // 后加的在上面，盖住连线的中段。
        var badge = new SyncRouteBadge(_palette, Animates);
        _lines.Children.Add(badge.Element);
        return new Row(tile, name, detail, line, badge, button) { Device = device };
    }

    /// <summary>附近找到的电脑，点一下就连。</summary>
    private Button BuildFound(SyncNearbyDevice device)
    {
        var tile = new SyncDeviceTile(_palette, device.Platform, 38, Animates);
        tile.Update(_palette.Accent, SyncDeviceLight.Waiting);
        // 图标放大时外面这层不动，连线照着它画。
        var frame = new Border { Child = tile.Element, VerticalAlignment = VerticalAlignment.Center };
        var name = Name(device.Name);
        name.VerticalAlignment = VerticalAlignment.Center;
        var title = Label(L("连接", "Connect"), 12, _palette.AccentForeground, FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        var pill = new Border
        {
            Height = 28, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(_palette.ControlCorner), Background = Palette.Brush(_palette.Accent),
            VerticalAlignment = VerticalAlignment.Center, Child = title,
        };
        var content = Line(frame, name);
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pill, 2);
        content.Children.Add(pill);
        var button = PlainButton(_palette, content);
        (button.HorizontalAlignment, button.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch);
        AutomationProperties.SetName(button, L($"连接 {device.Name}", $"Connect to {device.Name}"));
        button.PointerEntered += (_, _) => tile.IsRaised = true;
        button.PointerExited += (_, _) => tile.IsRaised = false;
        button.Click += (_, _) => _actions.Meet(device.Id);
        _found[device.Id] = (frame, new SyncLinkLine(_palette, _lines, Animates, () => { }));
        return button;
    }

    /// <summary>设备本身就是按钮：点它，旁边弹出改名、换颜色和移除的小卡片；右键也有同样的操作。</summary>
    private Button DeviceButton(Func<string> id, SyncDeviceTile tile, FontIcon chevron, FrameworkElement content, Action? remove)
    {
        var button = PlainButton(_palette, content);
        (button.HorizontalAlignment, button.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Center);
        var (isHovered, isOpen) = (false, false);
        Flyout? shown = null;
        void Paint()
        {
            var isLit = isHovered || isOpen;
            chevron.Foreground = Palette.Brush(isLit ? _palette.TextPrimary : _palette.TextDim);
            tile.IsRaised = isLit;
        }
        void Open()
        {
            if (isOpen || button.XamlRoot is null) return;
            shown = _actions.Editor(id());
            shown.Closed += (_, _) =>
            {
                (isOpen, shown) = (false, null);
                Paint();
            };
            isOpen = true;
            Paint();
            shown.ShowAt(button);
        }
        button.PointerEntered += (_, _) => { isHovered = true; Paint(); };
        button.PointerExited += (_, _) => { isHovered = false; Paint(); };
        button.Click += (_, _) => Open();
        // 设备在别处被移除，或者离开了这一页。
        button.Unloaded += (_, _) => shown?.Hide();

        var menu = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = L("改名、换颜色…", "Rename or Change Color…") };
        // 等菜单收起来再弹出小卡片。
        edit.Click += (_, _) => button.DispatcherQueue.TryEnqueue(Open);
        menu.Items.Add(edit);
        if (remove is not null)
        {
            var item = new MenuFlyoutItem { Text = L("移除…", "Remove…") };
            item.Click += (_, _) => button.DispatcherQueue.TryEnqueue(() => remove());
            menu.Items.Add(item);
            menu.Opening += (_, _) => item.IsEnabled = _isOn;
        }
        button.ContextFlyout = menu;
        return button;
    }

    private static void Describe(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        var action = L("改名、换颜色", "Rename or Change Color");
        AutomationProperties.SetHelpText(button, action);
        ToolTipService.SetToolTip(button, $"{name}\n{action}");
    }

    /// <summary>跟在名字后面，表示点了会展开。</summary>
    private FontIcon Chevron()
    {
        var chevron = Glyph(Icons.ChevronDown, 10, _palette.TextDim);
        (chevron.Margin, chevron.Width, chevron.VerticalAlignment) = (new Thickness(5, 1, 0, 0), ChevronSpace - 5, VerticalAlignment.Center);
        AutomationProperties.SetAccessibilityView(chevron, AccessibilityView.Raw);
        return chevron;
    }

    /// <summary>有设备正经过它。只有这台电脑时也站在线上，等另一台过来。</summary>
    private bool IsMarketInUse => _suggestsMarket || _status.Devices.Count == 0 || _status.Devices.Any(IsRelayed);

    private bool IsRelayed(SyncDeviceStatus device) => device.Connection == (_suggestsMarket ? SyncConnection.Offline : SyncConnection.Relay);

    private void PlaceLines()
    {
        if (_own.Element.ActualWidth == 0 || _own.Element.XamlRoot is null) return;
        var own = Bounds(_own.Element);
        var tiles = _rows.ToDictionary(row => row.Key, row => (FrameworkElement)row.Value.Tile.Element, StringComparer.Ordinal);
        foreach (var (id, found) in _found) tiles[id] = found.Tile;
        if (tiles.Count == 0) tiles[""] = _vacantTile;
        // 刚换上的几行还没有排好，等下一次。
        if (tiles.Values.Any(tile => tile.ActualWidth == 0 || tile.XamlRoot is null)) return;
        var places = tiles.ToDictionary(tile => tile.Key, tile => Bounds(tile.Value), StringComparer.Ordinal);

        Rect? stop = null;
        if (_stop.IsShown)
        {
            // 在用时站到连线上，平时退到下面。
            var ownMiddle = own.Top + own.Height / 2;
            var users = _status.Devices.Where(IsRelayed).Select(device => places[device.Id].Top + places[device.Id].Height / 2).ToArray();
            var line = users.Length == 0 ? ownMiddle : (ownMiddle + users.Average()) / 2;
            var middle = IsMarketInUse ? line : Math.Max(ownMiddle + 62, Element.ActualHeight - SyncPassCard.Height / 2 - 26);
            stop = new Rect((own.Right + places.Values.First().Left - SyncPassCard.Width) / 2, middle - SyncPassCard.Height / 2, SyncPassCard.Width, SyncPassCard.Height);
            _stop.Place(new Point(stop.Value.X, stop.Value.Y));
        }
        foreach (var (id, row) in _rows)
        {
            row.Line.Place(own, places[id], IsRelayed(row.Device) ? stop : null);
            row.Badge.Place(row.Line.PointAt(0.5));
        }
        foreach (var (id, found) in _found) found.Line.Place(own, places[id], stop);
        if (_rows.Count + _found.Count == 0) _vacantLine.Place(own, places[""], stop);
    }

    private Rect Bounds(FrameworkElement tile) => tile.TransformToVisual(_lines).TransformBounds(new Rect(0, 0, tile.ActualWidth, tile.ActualHeight));

    private TextBlock Name(string text) => Label(text, 13, _palette.TextPrimary, FontWeights.Medium);

    private TextBlock Detail(string text)
    {
        var label = Label(text, 11, _palette.TextMuted, FontWeights.Medium);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    private static Grid Line(FrameworkElement tile, FrameworkElement texts)
    {
        var line = new Grid { ColumnSpacing = 12, MinHeight = 44 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.Children.Add(tile);
        Grid.SetColumn(texts, 1);
        line.Children.Add(texts);
        return line;
    }

    /// <summary>虚线框的空位。</summary>
    private Grid EmptyTile(string glyph, double side)
    {
        var corner = SyncDeviceTile.Corner(_palette, side);
        return new Grid
        {
            Width = side, Height = side, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Rectangle { RadiusX = corner, RadiusY = corner, Stroke = Palette.Brush(_palette.TextDim, 0.6), StrokeThickness = 1.2, StrokeDashArray = [3.3, 3.3] },
                Centered(Glyph(glyph, side * 0.42, _palette.TextDim)),
            },
        };
    }

    internal const string PlusGlyph = "\uE710";

    private static FrameworkElement Centered(FrameworkElement element)
    {
        (element.HorizontalAlignment, element.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        return element;
    }

    private static string Describe(SyncDeviceStatus device, SyncRelayStatus market)
    {
        switch (device.Connection)
        {
            // 走的是哪条路，连线上已经画出来了。
            case SyncConnection.Lan: return L("同一 Wi-Fi", "Same Wi-Fi");
            case SyncConnection.Tailscale: return "Tailscale";
            case SyncConnection.Relay:
                return device.Slowness is { } slowness ? SyncMarket.Explain(slowness) : L($"通过{SyncMarket.NameOf(market)}", $"Through {SyncMarket.NameOf(market)}");
            case SyncConnection.Other: return L("已连接", "Connected");
            case SyncConnection.Connecting: return L("正在连接…", "Connecting…");
            case SyncConnection.Stopped: return L("那边关了同步，或者退出了 PastePlus", "Sync is off there, or PastePlus isn't running");
            default:
                if (device.LastSeen is not { } lastSeen) return L("还没有连上过", "Not connected yet");
                var now = DateTimeOffset.UtcNow;
                if (now - lastSeen < TimeSpan.FromMinutes(1)) return L("离线 · 刚刚还连着", "Offline · Connected moments ago");
                var ago = TimeLabel.Format(lastSeen, now);
                return L($"离线 · 上次连接：{ago}", $"Offline · Last connected {ago}");
        }
    }
}

internal enum SyncDeviceLight { On, Waiting, Off }

/// <summary>直连时连线中间的小图标，说明走的是哪种网络。</summary>
internal sealed class SyncRouteBadge
{
    private const double Side = 24;

    private readonly FontIcon _glyph;

    public SyncRouteBadge(Palette palette, bool animates)
    {
        _glyph = Glyph(Icons.Wifi, 11, palette.TextSecondary);
        (_glyph.HorizontalAlignment, _glyph.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        Element = new Border
        {
            Width = Side, Height = Side, CornerRadius = new CornerRadius(Side / 2), BorderThickness = new Thickness(1), Opacity = 0, Child = _glyph,
            BorderBrush = Palette.Brush(palette.TextSecondary, 0.35), Background = Palette.Brush(Palette.OpaqueComposite(palette.BgElevated, palette.BgBase)),
        };
        if (animates) Element.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromSeconds(0.3) };
        AutomationProperties.SetAccessibilityView(Element, AccessibilityView.Raw);
    }

    public Border Element { get; }

    public void Update(SyncConnection connection)
    {
        var glyph = connection switch { SyncConnection.Lan => Icons.Wifi, SyncConnection.Tailscale => Icons.Network, SyncConnection.Other => Icons.Link, _ => null };
        if (glyph is not null) _glyph.Glyph = glyph;
        Element.Opacity = glyph is null ? 0 : 1;
    }

    public void Place(Point center)
    {
        Canvas.SetLeft(Element, center.X - Side / 2);
        Canvas.SetTop(Element, center.Y - Side / 2);
    }
}

/// <summary>正在找另一台电脑：一圈一圈荡开。</summary>
internal sealed class SyncSearchWaves
{
    private readonly Storyboard _story = new() { RepeatBehavior = RepeatBehavior.Forever };
    private bool _isMoving;

    public SyncSearchWaves(Palette palette, double side)
    {
        Element = new Grid { IsHitTestVisible = false };
        const double period = 2;
        for (var index = 0; index < 2; index++)
        {
            var scale = new ScaleTransform();
            var wave = new Border
            {
                CornerRadius = new CornerRadius(SyncDeviceTile.Corner(palette, side)), BorderThickness = new Thickness(1.5), BorderBrush = Palette.Brush(palette.Accent), Opacity = 0,
                RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 0.5),
            };
            Element.Children.Add(wave);
            // 第二圈晚半拍：从中间开始，走到头再从头接上。
            var offset = index / 2.0;
            Add(scale, "ScaleX", offset, 1, 1.6);
            Add(scale, "ScaleY", offset, 1, 1.6);
            Add(wave, "Opacity", offset, 0.55, 0);
        }

        void Add(DependencyObject target, string property, double offset, double from, double to)
        {
            double At(double progress) => from + (to - from) * progress;
            var animation = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromSeconds(period)) };
            void Key(double time, double progress, bool jumps = false)
            {
                var at = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time * period));
                animation.KeyFrames.Add(jumps ? new DiscreteDoubleKeyFrame { KeyTime = at, Value = At(progress) } : new LinearDoubleKeyFrame { KeyTime = at, Value = At(progress) });
            }
            Key(0, offset, jumps: true);
            Key(1 - offset, 1);
            if (offset > 0)
            {
                Key(1 - offset, 0, jumps: true);
                Key(1, offset);
            }
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            _story.Children.Add(animation);
        }
    }

    public Grid Element { get; }

    public bool IsMoving
    {
        set
        {
            if (_isMoving == value) return;
            _isMoving = value;
            if (value) _story.Begin(); else _story.Stop();
        }
    }
}

/// <summary>早早集市的共享卡站在两台电脑之间，内容经过时跳一下。还没有用时是一个虚线空位。</summary>
internal sealed class SyncMarketStop
{
    private readonly Palette _palette;
    private readonly bool _animates;
    private readonly SyncPassCard _card;
    private readonly Grid _suggestion;
    private readonly Border _alert;
    private readonly TextBlock _name;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _position = new();
    private Point? _place;

    public SyncMarketStop(Palette palette, bool animates)
    {
        (_palette, _animates) = (palette, animates);
        _card = new SyncPassCard(palette, animates);
        var surface = Palette.Brush(Palette.OpaqueComposite(palette.BgElevated, palette.BgBase));
        _suggestion = new Grid
        {
            Children =
            {
                new Rectangle
                {
                    RadiusX = SyncPassCard.Corner(palette), RadiusY = SyncPassCard.Corner(palette), Fill = surface,
                    Stroke = Palette.Brush(palette.Accent, 0.7), StrokeThickness = 1.5, StrokeDashArray = [2.7, 2.7],
                },
                Centered(Glyph(Icons.Market, 20, palette.Accent)),
                new Border
                {
                    Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Palette.Brush(palette.Accent), Margin = new Thickness(0, 0, -5, -5),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Child = Centered(Glyph(SyncDeviceMap.PlusGlyph, 9, palette.AccentForeground)),
                },
            },
        };
        _alert = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Palette.Brush(palette.Warning), BorderBrush = surface, BorderThickness = new Thickness(1.5),
            Margin = new Thickness(0, -6, -6, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Child = Centered(Label("!", 11, palette.BgBase, FontWeights.Bold)),
        };
        var icon = new Grid
        {
            Width = SyncPassCard.Width, Height = SyncPassCard.Height, RenderTransform = _scale, RenderTransformOrigin = new Point(0.5, 0.5), Children = { _card.Element, _suggestion, _alert },
        };
        _name = Label("", 11, palette.TextMuted, FontWeights.Medium);
        (_name.HorizontalAlignment, _name.Margin) = (HorizontalAlignment.Center, new Thickness(-30, 4, -30, 0));
        Element = PlainButton(palette, new StackPanel { Width = SyncPassCard.Width, Children = { icon, _name } });
        Element.RenderTransform = _position;
        Element.Visibility = Visibility.Collapsed;
        // 光标移上去，卡片朝着它倾斜。
        Element.PointerEntered += (_, _) => _card.Stir();
        Element.PointerMoved += (_, args) => _card.Lean(args.GetCurrentPoint(icon).Position);
        Element.PointerExited += (_, _) => _card.Lean(null);
        Element.Unloaded += (_, _) => _card.IsBusy = false;
    }

    public Button Element { get; }

    public bool IsShown { get; private set; }

    public void Update(SyncStatus status, bool isOn, bool isShown, bool isSuggestion, bool isInUse, bool isSlow)
    {
        var relay = status.Relay;
        IsShown = isShown;
        Element.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        if (!isShown)
        {
            // 下次出现时直接在该在的地方，不从旧位置滑过去。
            _place = null;
            _card.IsBusy = false;
            return;
        }
        var hasProblem = !isSuggestion && (SyncMarket.HasFailed(relay) || relay.Exhaustion is not null);
        var name = isSuggestion ? SyncMarket.OfficialName : SyncMarket.NameOf(relay);
        var gauges = isSuggestion ? [] : SyncMarket.Gauges(relay);
        _name.Text = name;
        _suggestion.Visibility = isSuggestion ? Visibility.Visible : Visibility.Collapsed;
        _card.Element.Visibility = isSuggestion ? Visibility.Collapsed : Visibility.Visible;
        _alert.Visibility = isOn && hasProblem ? Visibility.Visible : Visibility.Collapsed;
        var colors = (relay.OnlineDevices ?? []).Select(id => Palette.GroupColor(status.Devices.FirstOrDefault(device => device.Id == id)?.Color ?? status.DeviceColor)).ToArray();
        _card.Update(relay, colors, isOn, isSlow ? _palette.Warning : hasProblem ? _palette.TextMuted : _palette.TextPrimary, isPale: !isOn || SyncMarket.HasFailed(relay));
        _card.IsBusy = isOn && !isSuggestion && relay.State == SyncRelayState.Connecting;
        // 待命时淡一些，但底色不透，免得连线透出来。
        _card.Element.Opacity = isInUse || hasProblem ? 1 : 0.8;
        Element.IsEnabled = isOn;
        AutomationProperties.SetName(Element, string.Join(L("，", ", "), 
            gauges.Select(gauge => $"{gauge.Title} {gauge.Text}").Prepend(isSuggestion ? null : SyncMarket.Seats(relay)?.Text).Prepend(name).OfType<string>()));
        ToolTipService.SetToolTip(Element, isSuggestion ? L("用它就能连上", "Use it to connect") : L("看看谁在用、还剩多少", "See who's using it and what's left"));
    }

    public void Place(Point corner)
    {
        if (_place == corner) return;
        var isFirst = _place is null;
        _place = corner;
        var seconds = isFirst || !_animates ? 0 : 0.45;
        Motion.To(_position, "X", corner.X, seconds);
        Motion.To(_position, "Y", corner.Y, seconds);
    }

    /// <summary>内容走到一半正好经过它。</summary>
    public void Bounce()
    {
        foreach (var property in new[] { "ScaleX", "ScaleY" }) Motion.Through(_scale, property, (0.3, 1), (0.44, 1.08), (0.8, 1));
        _card.Stir(delay: 0.3);
    }

    private static FrameworkElement Centered(FrameworkElement element)
    {
        (element.HorizontalAlignment, element.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        return element;
    }
}

/// <summary>
/// 早早集市的共享卡：水位是流量还剩多少，格子是几台电脑在用，右上角是还能用几天（mac SyncPassCard）。
/// 光标移上去会跟着倾斜，内容经过时水面晃一下。
/// </summary>
internal sealed class SyncPassCard
{
    public const double Width = 92;
    public const double Height = 60;
    /// <summary>一个波有多宽。水面比卡片宽出两个波，往左挪也不会露出头。</summary>
    private const double Wave = 76;

    private readonly Palette _palette;
    private readonly bool _animates;
    private readonly Border _face;
    private readonly FontIcon _glyph;
    private readonly TextBlock _time;
    private readonly TextBlock _count;
    private readonly StackPanel _seats = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly Grid _water;
    private readonly (Path Path, TranslateTransform Drift)[] _waves;
    private readonly TranslateTransform _level = new() { Y = Height };
    private readonly PlaneProjection _lean = new();
    private Storyboard? _flowing;
    private double _shownLevel;
    private string? _drawn;

    public SyncPassCard(Palette palette, bool animates)
    {
        (_palette, _animates) = (palette, animates);
        _glyph = Glyph(Icons.Market, 13, palette.TextPrimary);
        (_glyph.HorizontalAlignment, _glyph.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
        _time = Label("", 10, palette.TextSecondary, FontWeights.SemiBold);
        (_time.HorizontalAlignment, _time.VerticalAlignment, _time.MaxWidth) = (HorizontalAlignment.Right, VerticalAlignment.Top, Width - 38);
        _count = Label("", 11, palette.TextPrimary, FontWeights.SemiBold);
        _seats.VerticalAlignment = _count.VerticalAlignment = VerticalAlignment.Bottom;
        _waves = [Surface(0.4), Surface(0)];
        _water = new Grid { RenderTransform = _level, Children = { _waves[0].Path, _waves[1].Path } };
        _face = new Border
        {
            CornerRadius = new CornerRadius(Corner(palette)), BorderThickness = new Thickness(1), Background = Palette.Brush(Palette.OpaqueComposite(palette.BgElevated, palette.BgBase)),
            Child = new Grid
            {
                // 水面画得比卡片大，多出来的裁掉。
                Clip = new RectangleGeometry { Rect = new Rect(0, 0, Width, Height) },
                Children = { _water, new Grid { Margin = new Thickness(9, 8, 9, 8), Children = { _glyph, _time, _seats, _count } } },
            },
        };
        Element = new Grid { Width = Width, Height = Height, Projection = _lean, Children = { _face } };
        // 数字写在按钮的名字里。
        AutomationProperties.SetAccessibilityView(Element, AccessibilityView.Raw);
    }

    public Grid Element { get; }

    public static double Corner(Palette palette) => Math.Min(12, palette.ControlCorner * 1.5);

    /// <summary>正在连接：水面一直晃。</summary>
    public bool IsBusy
    {
        set
        {
            if (value == _flowing is not null) return;
            _flowing?.Stop();
            _flowing = null;
            if (!value || !_animates) return;
            _flowing = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
            foreach (var (index, wave) in _waves.Index())
            {
                var animation = new DoubleAnimation { From = 0, To = -Wave, Duration = new Duration(TimeSpan.FromSeconds(index == 0 ? 1.6 : 1.2)), RepeatBehavior = RepeatBehavior.Forever };
                Storyboard.SetTarget(animation, wave.Drift);
                Storyboard.SetTargetProperty(animation, "X");
                _flowing.Children.Add(animation);
            }
            _flowing.Begin();
        }
    }

    public void Update(SyncRelayStatus relay, IReadOnlyList<Color> colors, bool isOn, Color tint, bool isPale)
    {
        var left = isOn ? SyncMarket.DataLeft(relay) : null;
        var isLow = left <= 0.1;
        Color Shade(Color color) => isPale ? SyncDeviceTile.Fade(color) : color;
        _glyph.Glyph = SyncMarket.IsOfficial(relay.Address) ? Icons.Market : Icons.Storage;
        _glyph.Foreground = Palette.Brush(tint);
        var time = isOn ? SyncMarket.Gauges(relay).FirstOrDefault(gauge => gauge.Kind == SyncMarket.GaugeKind.Time) : null;
        _time.Text = time?.Text ?? "";
        _time.Foreground = Palette.Brush(time?.IsLow == true ? _palette.Warning : _palette.TextSecondary);
        _face.BorderBrush = isLow ? Palette.Brush(_palette.Warning, 0.7) : Palette.Brush(_palette.TextSecondary, 0.28);

        var water = Shade(isLow ? _palette.Warning : _palette.Accent);
        (_waves[0].Path.Fill, _waves[1].Path.Fill) = (Palette.Brush(water, 0.16), Palette.Brush(water, 0.24));
        // 满的时候也留出一点，看得见水面。
        var level = left is { } share ? 0.06 + share * 0.86 : isOn && relay.State == SyncRelayState.Connecting ? 0.32 : 0;
        if (Math.Abs(level - _shownLevel) > 0.001)
        {
            var isFirst = _shownLevel == 0;
            _shownLevel = level;
            Motion.To(_level, "Y", Height * (1 - level), _animates ? 0.8 : 0);
            if (isFirst) Stir();
        }

        var seats = SyncMarket.Seats(relay);
        _count.Text = seats is { FitsOnCard: false } ? $"{seats.Used}/{seats.Limit}" : "";
        var drawn = $"{seats?.Used}/{seats?.Limit} {isOn} {isPale} {string.Join(',', colors)}";
        if (_drawn == drawn) return;
        _drawn = drawn;
        _seats.Children.Clear();
        if (seats is not { FitsOnCard: true }) return;
        var width = Math.Min(14, (Width - 20 - 4 * (seats.Limit - 1)) / seats.Limit);
        for (var index = 0; index < seats.Limit; index++)
        {
            var isTaken = isOn && index < seats.Used;
            _seats.Children.Add(new Border
            {
                Width = width, Height = 10, CornerRadius = new CornerRadius(Math.Min(3, _palette.ControlCorner)), BorderThickness = new Thickness(isTaken ? 0 : 1),
                BorderBrush = Palette.Brush(_palette.TextSecondary, 0.55),
                Background = isTaken ? Palette.Brush(Shade(index < colors.Count ? colors[index] : _palette.TextSecondary)) : null,
            });
        }
    }

    /// <summary>水面晃一下，慢慢停住。</summary>
    public void Stir(double delay = 0)
    {
        if (!_animates || _flowing is not null) return;
        foreach (var (index, wave) in _waves.Index()) Motion.To(wave.Drift, "X", -Wave, 1.8 + index * 0.5, from: 0, delay: delay);
    }

    /// <param name="pointer">光标在卡片上的位置，移开后是 null。</param>
    public void Lean(Point? pointer)
    {
        if (!_animates) return;
        Motion.To(_lean, "RotationY", pointer is { } x ? (0.5 - x.X / Width) * 18 : 0, 0.18);
        Motion.To(_lean, "RotationX", pointer is { } y ? (y.Y / Height - 0.5) * 18 : 0, 0.18);
    }

    private static (Path, TranslateTransform) Surface(double shift)
    {
        const double swell = 1.8;
        var figure = new PathFigure { StartPoint = new Point(0, Height * 2), IsClosed = true, IsFilled = true };
        for (var x = 0.0; x <= Wave * 3; x += 4)
        {
            figure.Segments.Add(new LineSegment { Point = new Point(x, Math.Sin((x / Wave + shift) * 2 * Math.PI) * swell) });
        }
        figure.Segments.Add(new LineSegment { Point = new Point(Wave * 3, Height * 2) });
        var drift = new TranslateTransform();
        return (new Path { Data = new PathGeometry { Figures = { figure } }, RenderTransform = drift }, drift);
    }
}

/// <summary>一台设备的图标：底色是它的颜色，右下角的灯表示有没有连着。</summary>
internal sealed class SyncDeviceTile
{
    private readonly Palette _palette;
    private readonly bool _animates;
    private readonly Border _surface;
    private readonly FontIcon _glyph;
    private readonly Ellipse _lamp;
    private readonly Border _ripple;
    private readonly ScaleTransform _scale = new();
    private readonly ScaleTransform _raise = new();
    private SyncDeviceLight? _light;

    /// <param name="lamp">右下角的灯有多大。</param>
    public SyncDeviceTile(Palette palette, SyncPlatform platform, double side, bool animates, double lamp = 11)
        : this(palette, platform == SyncPlatform.Mac ? Icons.Laptop : Icons.Desktop, side, animates, lamp)
    {
    }

    public SyncDeviceTile(Palette palette, string glyph, double side, bool animates, double lamp = 11)
    {
        _palette = palette;
        _animates = animates;
        var corner = new CornerRadius(Corner(palette, side));
        _glyph = Glyph(glyph, side * 0.45, palette.TextPrimary);
        (_glyph.HorizontalAlignment, _glyph.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        _surface = new Border { CornerRadius = corner, BorderThickness = new Thickness(1), Child = _glyph };
        _ripple = new Border
        {
            CornerRadius = corner, BorderThickness = new Thickness(1.5), Opacity = 0, IsHitTestVisible = false,
            RenderTransform = _scale, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        _lamp = new Ellipse
        {
            Width = lamp, Height = lamp, Margin = new Thickness(0, 0, -lamp * 0.27, -lamp * 0.27), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Stroke = Palette.Brush(palette.BgElevated), StrokeThickness = 1.5,
        };
        if (animates) _surface.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromSeconds(0.25) };
        Element = new Grid
        {
            Width = side, Height = side, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            // 放大的是里面这一层，连线照着外面这层的位置画，不会跟着动。
            Children = { new Grid { Children = { _surface, _ripple, _lamp }, RenderTransform = _raise, RenderTransformOrigin = new Point(0.5, 0.5) } },
        };
        // 旁边的文字已经说了同样的事。
        AutomationProperties.SetAccessibilityView(Element, AccessibilityView.Raw);
    }

    public Grid Element { get; }

    public bool ShowsLamp { set => _lamp.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    /// <summary>鼠标移到这台设备上，图标稍微放大。</summary>
    public bool IsRaised
    {
        set
        {
            if (!_animates) return;
            Motion.To(_raise, "ScaleX", value ? 1.06 : 1, 0.18);
            Motion.To(_raise, "ScaleY", value ? 1.06 : 1, 0.18);
        }
    }

    public static double Corner(Palette palette, double side) => Math.Min(side * 0.29, palette.ControlCorner);

    public void Update(Color color, SyncDeviceLight light)
    {
        var shown = light == SyncDeviceLight.Off ? Fade(color) : color;
        _glyph.Foreground = Palette.Brush(shown);
        _surface.Background = Palette.Brush(shown, 0.14);
        _surface.BorderBrush = Palette.Brush(shown, 0.28);
        _surface.Opacity = light == SyncDeviceLight.Off ? 0.7 : 1;
        _ripple.BorderBrush = Palette.Brush(color);
        _lamp.Fill = Palette.Brush(light switch { SyncDeviceLight.On => _palette.Success, SyncDeviceLight.Waiting => _palette.Warning, _ => _palette.TextDim });
        _light = light;
    }

    /// <summary>连线画到了，或者有内容送到，荡开一圈。</summary>
    public void Ripple()
    {
        if (!_animates || _light != SyncDeviceLight.On) return;
        var story = new Storyboard();
        Add(_scale, "ScaleX", 1, 1.42);
        Add(_scale, "ScaleY", 1, 1.42);
        Add(_ripple, "Opacity", 0.65, 0);
        story.Begin();

        void Add(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, Duration = new Duration(TimeSpan.FromSeconds(0.6)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            story.Children.Add(animation);
        }
    }

    /// <summary>没连上时颜色淡到接近灰色，仍然认得出是哪种。</summary>
    public static Color Fade(Color color)
    {
        var gray = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
        byte Mix(byte channel) => (byte)(gray + (channel - gray) * 0.25);
        return Color.FromArgb(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }
}

/// <summary>两台设备之间的连线：没连上时是虚线，正在连接时虚线往前走，连上后从这台电脑画过去变成实线。</summary>
internal sealed class SyncLinkLine
{
    private const double Thickness = 2;

    private readonly Canvas _canvas;
    private readonly bool _animates;
    private readonly Action _drawn;
    private readonly Path _dashes;
    private readonly Path _solid;
    private readonly Brush _idle;
    private readonly Brush _busy;
    private Storyboard? _marching;
    private Storyboard? _drawing;
    private Point _start;
    private Point _end;
    /// <summary>中间经过的早早集市。</summary>
    private Rect? _stop;
    private (Color Own, Color Other) _colors;
    private bool? _isConnected;
    private bool _isConnecting;
    private bool _isPlaced;
    /// <summary>连上时线还没有摆好位置，摆好后再画过去。</summary>
    private bool _isDrawingDue;

    /// <param name="drawn">画到了另一台。</param>
    public SyncLinkLine(Palette palette, Canvas canvas, bool animates, Action drawn)
    {
        _drawn = drawn;
        _canvas = canvas;
        _animates = animates;
        _idle = Palette.Brush(palette.TextDim, 0.7);
        _busy = Palette.Brush(palette.Warning);
        _dashes = new Path { StrokeThickness = 1.5, StrokeDashArray = [1, 4], StrokeDashCap = PenLineCap.Round, Stroke = _idle };
        _solid = new Path { StrokeThickness = Thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeDashCap = PenLineCap.Round, Opacity = 0 };
        foreach (var path in new[] { _dashes, _solid })
        {
            if (animates) path.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromSeconds(0.3) };
            canvas.Children.Add(path);
        }
    }

    public bool IsVisible
    {
        set => _dashes.Visibility = _solid.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Update(bool isConnected, bool isConnecting, Color own, Color other)
    {
        if (_colors != (own, other))
        {
            _colors = (own, other);
            PaintSolid();
        }
        if (_isConnecting != isConnecting)
        {
            _isConnecting = isConnecting;
            _dashes.Stroke = isConnecting ? _busy : _idle;
            _marching?.Stop();
            _marching = isConnecting && _animates ? Animate(_dashes, 5, 0, 0.5, null, forever: true) : null;
        }
        if (_isConnected == isConnected) return;
        // 打开页面时就连着的，也从头画一遍，一眼看得出连线。
        _isConnected = isConnected;
        _dashes.Opacity = isConnected ? 0 : 1;
        _solid.Opacity = isConnected ? 1 : 0;
        _isDrawingDue = isConnected && _animates;
        DrawIfDue();
    }

    /// <param name="stop">线要穿过的早早集市。</param>
    public void Place(Rect own, Rect other, Rect? stop)
    {
        var (start, end) = (new Point(own.Right + 9, own.Top + own.Height / 2), new Point(other.Left - 9, other.Top + other.Height / 2));
        if (_isPlaced && start == _start && end == _end && stop == _stop) return;
        // 换了一条路，就从这台电脑重新画过去。
        if (_isPlaced && _isConnected == true && _stop is null != stop is null) _isDrawingDue = _animates;
        (_start, _end, _stop, _isPlaced) = (start, end, stop, true);
        // 一份几何只能给一条线用。
        _dashes.Data = Curve();
        _solid.Data = Curve();
        PaintSolid();
        DrawIfDue();
    }

    /// <summary>一个点沿着线走一趟。</summary>
    public void Carry(bool isOutgoing, Color color, Action arrived)
    {
        if (!_isPlaced) return;
        var position = new TranslateTransform();
        var dot = new Grid
        {
            Width = 16, Height = 16, RenderTransform = position,
            Children = { new Ellipse { Fill = Palette.Brush(color, 0.25) }, new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(color) } },
        };
        DoubleAnimationUsingKeyFrames x = new(), y = new();
        const int steps = 24;
        for (var step = 0; step <= steps; step++)
        {
            var time = (double)step / steps;
            var eased = time * time * (3 - 2 * time);
            var point = PointAt(isOutgoing ? eased : 1 - eased);
            var at = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time * 0.7));
            x.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = at, Value = point.X - 8 });
            y.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = at, Value = point.Y - 8 });
        }
        Storyboard.SetTarget(x, position);
        Storyboard.SetTargetProperty(x, "X");
        Storyboard.SetTarget(y, position);
        Storyboard.SetTargetProperty(y, "Y");
        var story = new Storyboard { Children = { x, y } };
        story.Completed += (_, _) =>
        {
            _canvas.Children.Remove(dot);
            arrived();
        };
        _canvas.Children.Add(dot);
        story.Begin();
    }

    public void Stop()
    {
        _marching?.Stop();
        _drawing?.Stop();
    }

    public void Remove()
    {
        Stop();
        _canvas.Children.Remove(_dashes);
        _canvas.Children.Remove(_solid);
    }

    private void DrawIfDue()
    {
        if (!_isDrawingDue || !_isPlaced) return;
        _isDrawingDue = false;
        // 虚线的一段和整条线一样长，让它从头往前挪，看起来就是画过去的。长度以线宽为单位。
        var length = Length() / Thickness + 1;
        _solid.StrokeDashArray = [length, length];
        _drawing = Animate(_solid, length, 0, 0.6, new CubicEase { EasingMode = EasingMode.EaseInOut }, forever: false);
        _drawing.Completed += (_, _) =>
        {
            _solid.StrokeDashArray = [];
            _drawn();
        };
    }

    private static Storyboard Animate(Path path, double from, double to, double seconds, EasingFunctionBase? easing, bool forever)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = new Duration(TimeSpan.FromSeconds(seconds)), EasingFunction = easing, EnableDependentAnimation = true,
            RepeatBehavior = forever ? RepeatBehavior.Forever : new RepeatBehavior(1),
        };
        Storyboard.SetTarget(animation, path);
        Storyboard.SetTargetProperty(animation, "StrokeDashOffset");
        var story = new Storyboard { Children = { animation } };
        story.Begin();
        return story;
    }

    private void PaintSolid()
    {
        // 两台一样高时线是平的，按外框定位的渐变会失效，所以用绝对坐标。形状上的绝对坐标从它自己的左上角算起，不是画布的。
        _solid.Stroke = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(_end.X - _start.X, 0),
            GradientStops = { new GradientStop { Color = _colors.Own, Offset = 0 }, new GradientStop { Color = _colors.Other, Offset = 1 } },
        };
    }

    private (Point From, Point To)[] Pieces => _stop is not { } stop ? [(_start, _end)]
        : [(_start, new Point(stop.Left - 4, stop.Top + stop.Height / 2)), (new Point(stop.Right + 4, stop.Top + stop.Height / 2), _end)];

    private PathGeometry Curve()
    {
        var geometry = new PathGeometry();
        foreach (var (from, to) in Pieces)
        {
            var middle = (from.X + to.X) / 2;
            geometry.Figures.Add(new PathFigure
            {
                StartPoint = from, IsClosed = false, IsFilled = false,
                Segments = { new BezierSegment { Point1 = new Point(middle, from.Y), Point2 = new Point(middle, to.Y), Point3 = to } },
            });
        }
        return geometry;
    }

    public Point PointAt(double progress)
    {
        var pieces = Pieces;
        var scaled = progress * pieces.Length;
        var index = Math.Min(pieces.Length - 1, (int)scaled);
        var (from, to) = pieces[index];
        var middle = (from.X + to.X) / 2;
        var (t, u) = (scaled - index, 1 - scaled + index);
        var (a, b, c, d) = (u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t);
        return new Point(a * from.X + (b + c) * middle + d * to.X, (a + b) * from.Y + (c + d) * to.Y);
    }

    private double Length()
    {
        var (length, last) = (0.0, _start);
        for (var step = 1; step <= 32; step++)
        {
            var next = PointAt(step / 32.0);
            length += Math.Sqrt((next.X - last.X) * (next.X - last.X) + (next.Y - last.Y) * (next.Y - last.Y));
            last = next;
        }
        return length;
    }
}
