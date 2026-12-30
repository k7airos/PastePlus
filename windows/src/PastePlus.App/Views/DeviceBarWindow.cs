using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Native.Windowing;
using PastePlus.Sync;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace PastePlus.App.Views;

/// <summary>
/// 设备栏的窗口（对齐 macOS b2c5792 简化视觉）：
/// 整排设备共用一块底与一块滑动高亮，设备自身无外框。不抢焦点，支持拖拽投放和键盘/点击选择。
/// </summary>
internal sealed class DeviceBarWindow : Window
{
    /// <summary>设备栏本身，坐标和 <see cref="DeviceBarLayout"/> 一致。</summary>
    private readonly Canvas _bar = new();
    private readonly Canvas _root = new() { Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)), AllowDrop = true };
    private readonly Image _card = new() { Stretch = Stretch.Fill, Opacity = 0, IsHitTestVisible = false };
    private readonly UiTimer _frames;
    private readonly List<DeviceChip> _chips = [];
    private Border? _backdrop;
    private Border? _highlight;
    private TranslateTransform? _highlightMove;
    private Palette _palette = Palette.Paper;
    private DeviceBarLayout _layout = DeviceBarLayout.Strip([], 0, 0);
    private RectInt32 _screen;
    private double _scale = 1;
    private sealed record ScreenBoundsSnapshot(int Left, int Top, int Right, int Bottom);

    private bool _isHeld;
    private bool _highlightPlaced;
    private bool _isSending;
    private int _litIndex = -1;
    private volatile bool _isShown;
    private volatile int _chipCount;
    private volatile ScreenBoundsSnapshot? _screenSnapshot;

    public DeviceBarWindow()
    {
        Title = L("PastePlus 发送到设备", "PastePlus Send to Device");
        _root.Children.Add(_bar);
        AutomationProperties.SetName(_bar, L("可以发送到的设备", "Devices to send to"));
        Content = _root;
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        AppWindow.SetPresenter(presenter);
        WindowChrome.HideFromSwitchers(this);
        FloatingWindow.Prepare(this);
        WindowHelper.PreventActivation(Hwnd);

        _frames = new UiTimer(DispatcherQueue, TimeSpan.FromMilliseconds(16), Step, repeating: true);
        _root.DragEnter += (_, args) => Track(args, isEntering: true);
        _root.DragOver += (_, args) => Track(args, isEntering: false);
        _root.DragLeave += (_, _) => Hover?.Invoke(-1);
        _root.Drop += (_, args) =>
        {
            args.AcceptedOperation = Drop?.Invoke(ChipAt(args)) == true ? DataPackageOperation.Copy : DataPackageOperation.None;
        };
        _bar.PointerPressed += (_, args) =>
        {
            var point = args.GetCurrentPoint(_bar);
            if (!point.Properties.IsLeftButtonPressed) return;
            var index = _layout.ChipAt(point.Position.X, point.Position.Y);
            if (index >= 0) Clicked?.Invoke(index);
        };
        this.WhenClosed(() =>
        {
            _isShown = false;
            _chipCount = 0;
            _screenSnapshot = null;
            _frames.Dispose();
            Content = null;
        });
    }

    /// <summary>拎着卡片停在第几台设备上，不在任何一台上时是 -1。返回松手能不能发。</summary>
    public Func<int, bool>? Hover { get; set; }

    /// <summary>在第几台设备上松了手。返回收不收。</summary>
    public Func<int, bool>? Drop { get; set; }

    /// <summary>用键盘打开后，鼠标直接点了第几台设备。</summary>
    public Action<int>? Clicked { get; set; }

    /// <summary>停到设备上时卡片换成的小图，不挡住设备的名字。</summary>
    public SoftwareBitmap? HeldPicture { get; set; }

    public IReadOnlyList<DeviceChip> Chips => _chips;

    /// <summary>供非激活键盘/鼠标低级钩子线程安全读取，不访问 UI 线程专属的 AppWindow。</summary>
    public bool IsShown => _isShown;

    public int ChipCount => _chipCount;

    private nint Hwnd => Win32Interop.GetWindowFromWindowId(AppWindow.Id);

    /// <summary>屏幕上的这一点（物理像素）落在设备栏上（线程安全）。</summary>
    public bool Contains(int x, int y) =>
        _isShown && _screenSnapshot is { } r && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    public int ChipAtScreen(int x, int y) => Contains(x, y) ? _layout.ChipAt((x - _screen.X) / _scale, (y - _screen.Y) / _scale) : -1;

    // ───────────── 出现和收起 ─────────────

    public void Present(
        Palette palette,
        IReadOnlyList<SyncDeviceStatus> devices,
        int count,
        RectInt32 toolbar,
        bool isCompact,
        bool acceptsDrops,
        bool hasBackdrop,
        RectInt32? flight,
        bool isKeyboard = false)
    {
        _palette = palette;
        // 先挪到那块屏幕上，才能按它的缩放换算大小。
        AppWindow.Move(new PointInt32(toolbar.X, toolbar.Y));
        _scale = Math.Max(0.5, WindowHelper.ScaleFor(Hwnd));
        _layout = isCompact
            ? DeviceBarLayout.Shared(devices.Count, toolbar.Width / _scale, toolbar.Height / _scale)
            : DeviceBarLayout.Strip([.. devices.Select(device => DeviceChip.IdealWidth(device, count, isKeyboard))], toolbar.Width / _scale, 36);
        _screen = new RectInt32(
            (int)Math.Round(toolbar.X + (toolbar.Width - _layout.Width * _scale) / 2),
            (int)Math.Round(toolbar.Y + (toolbar.Height - _layout.Height * _scale) / 2),
            (int)Math.Ceiling(_layout.Width * _scale),
            (int)Math.Ceiling(_layout.Height * _scale));
        // 松手后卡片在光标的右下方，从那里飞进图标，窗口要大到装得下它。
        var margin = (int)(130 * _scale);
        var area = Union(_screen, flight ?? new RectInt32(_screen.X, _screen.Y, _screen.Width + margin, _screen.Height + margin));
        var outer = WindowHelper.OuterRectForClient(Hwnd, area.X, area.Y, area.Width, area.Height);
        AppWindow.MoveAndResize(new RectInt32(outer.X, outer.Y, outer.Width, outer.Height));

        _frames.Stop();
        _root.RequestedTheme = palette.ElementTheme;
        Canvas.SetLeft(_bar, (_screen.X - area.X) / _scale);
        Canvas.SetTop(_bar, (_screen.Y - area.Y) / _scale);
        Build(palette, devices, count, hasBackdrop, isKeyboard);

        _screenSnapshot = new ScreenBoundsSnapshot(_screen.X, _screen.Y, _screen.X + _screen.Width, _screen.Y + _screen.Height);
        _chipCount = _chips.Count;
        _isShown = _chips.Count > 0;

        TransparentWindow.SetMouseTransparent(Hwnd, !acceptsDrops);
        AppWindow.Show(activateWindow: false);
        WindowHelper.RaiseTopmost(Hwnd);
        // 拖着或键盘选设备时只有设备这一块接收鼠标，旁边留给下面的面板和应用。
        if (acceptsDrops) LimitTo(_screen, area); else FloatingWindow.ClipToClient(this);
    }

    private static RectInt32 Union(RectInt32 a, RectInt32 b)
    {
        var (x, y) = (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        return new RectInt32(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
    }

    private void LimitTo(RectInt32 part, RectInt32 area)
    {
        var (left, top, _, _) = WindowHelper.ClientRectInWindow(Hwnd);
        TransparentWindow.SetHitRegion(Hwnd, [(left + part.X - area.X, top + part.Y - area.Y, part.Width, part.Height)]);
    }

    private void Build(Palette palette, IReadOnlyList<SyncDeviceStatus> devices, int count, bool hasBackdrop, bool isKeyboard)
    {
        _bar.Children.Clear();
        _chips.Clear();
        _backdrop = null;
        _highlight = null;
        _highlightMove = null;
        _highlightPlaced = false;
        _isSending = false;
        _litIndex = -1;

        if (_layout.Chips.Count > 0)
        {
            var (first, last) = (_layout.Chips[0], _layout.Chips[^1]);
            // 所有设备共用一块底，比设备外扩 4（Design System §6.1）。
            var baseColor = Palette.OpaqueComposite(palette.BgElevated, palette.BgBase);
            var fill = hasBackdrop ? baseColor : Palette.OpaqueComposite(palette.BgHover, baseColor);
            var backdropCorner = palette.ControlCorner > 0 ? palette.ControlCorner + 4 : 0;
            _backdrop = new Border
            {
                Width = last.Right - first.X + 8,
                Height = first.Height + 8,
                CornerRadius = new CornerRadius(backdropCorner),
                Background = Palette.Brush(fill),
                BorderBrush = hasBackdrop ? Palette.Brush(palette.Border) : null,
                BorderThickness = new Thickness(hasBackdrop ? 1 : 0),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(_backdrop, first.X - 4);
            Canvas.SetTop(_backdrop, first.Y - 4);
            _bar.Children.Add(_backdrop);
            Motion.To(_backdrop, "Opacity", 1, 0.16);

            // 整排只有一块高亮滑块：挑设备时带描边，发出后收掉描边改淡底。
            _highlightMove = new TranslateTransform();
            _highlight = new Border
            {
                CornerRadius = new CornerRadius(palette.ControlCorner),
                Background = Palette.Brush(palette.Accent, 0.14),
                BorderBrush = Palette.Brush(palette.Accent),
                BorderThickness = new Thickness(palette.SelectionBorderWidth),
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransform = _highlightMove,
            };
            _bar.Children.Add(_highlight);
        }

        var showNumbers = isKeyboard && _layout.Chips.Count > 1;
        var numbered = Math.Min(_layout.Chips.Count, 9);
        for (var index = 0; index < _layout.Chips.Count; index++)
        {
            int? num = showNumbers && index < numbered ? index + 1 : null;
            var chip = new DeviceChip(palette, devices[index], _layout, _layout.Chips[index], count, isKeyboard, num);
            _chips.Add(chip);
            _bar.Children.Add(chip.Element);
            chip.Appear(index);
        }
        // 每次用新的，上一次飞行的动画不会留在上面。
        _card.Source = null;
    }

    /// <summary>更新亮着的那一台设备（拖拽悬停和键盘选中用同一种高亮滑块）。</summary>
    public void SetLit(int index)
    {
        if (_isSending) return;
        if (index < 0 || index >= _chips.Count || _chips[index].Obstacle is not null) index = -1;
        if (_litIndex == index) return;
        _litIndex = index;
        for (var i = 0; i < _chips.Count; i++) _chips[i].SetLit(i == index);
        UpdateHighlight(index, isChoosing: true, tint: _palette.Accent);
    }

    private void UpdateHighlight(int index, bool isChoosing, Color tint)
    {
        if (_highlight is null || _highlightMove is null) return;
        if (index < 0 || index >= _chips.Count)
        {
            Motion.To(_highlight, "Opacity", 0, 0.14);
            return;
        }
        var frame = _chips[index].Frame;
        _highlight.Background = Palette.Brush(tint, isChoosing ? 0.14 : 0.10);
        _highlight.BorderBrush = Palette.Brush(isChoosing ? _palette.Accent : Color.FromArgb(0, 0, 0, 0));
        _highlight.BorderThickness = new Thickness(isChoosing ? _palette.SelectionBorderWidth : 0);
        _highlight.Width = frame.Width;
        _highlight.Height = frame.Height;
        if (!_highlightPlaced || !Motion.IsEnabled)
        {
            _highlightMove.X = frame.X;
            _highlightMove.Y = frame.Y;
            _highlightPlaced = true;
        }
        else
        {
            Motion.To(_highlightMove, "X", frame.X, 0.22, Motion.Out);
            Motion.To(_highlightMove, "Y", frame.Y, 0.22, Motion.Out);
        }
        Motion.To(_highlight, "Opacity", 1, 0.16);
    }

    public void Leave()
    {
        StopReceiving();
        if (_backdrop is not null) Motion.To(_backdrop, "Opacity", 0, 0.16, Motion.In);
        if (_highlight is not null) Motion.To(_highlight, "Opacity", 0, 0.16, Motion.In);
        foreach (var chip in _chips) chip.Leave();
    }

    public void HideNow()
    {
        _isShown = false;
        _chipCount = 0;
        _screenSnapshot = null;
        _frames.Stop();
        AppWindow.Hide();
        TransparentWindow.SetMouseTransparent(Hwnd, false);
        _bar.Children.Clear();
        _chips.Clear();
        _backdrop = null;
        _highlight = null;
        _highlightMove = null;
        _highlightPlaced = false;
        _isSending = false;
        _litIndex = -1;
        (HeldPicture, _card.Source) = (null, null);
    }

    /// <summary>已经松手或已发起发送，鼠标和拖放都让给下面的窗口。</summary>
    public void StopReceiving() => TransparentWindow.SetMouseTransparent(Hwnd, true);

    // ───────────── 拖拽 ─────────────

    private int ChipAt(DragEventArgs args)
    {
        var point = args.GetPosition(_bar);
        return _layout.ChipAt(point.X, point.Y);
    }

    private void Track(DragEventArgs args, bool isEntering)
    {
        var chip = ChipAt(args);
        var canDrop = Hover?.Invoke(chip) == true;
        args.AcceptedOperation = canDrop ? DataPackageOperation.Copy : DataPackageOperation.None;
        args.Handled = true;
        if (args.DragUIOverride is not { } ui) return;
        // 设备上已经写着「松手发送」，不用系统再说一遍。
        (ui.IsCaptionVisible, ui.IsGlyphVisible) = (false, false);
        if (isEntering) _isHeld = false;
        if (_isHeld || chip < 0 || HeldPicture is not { } picture) return;
        _isHeld = true;
        ui.SetContentFromSoftwareBitmap(picture, new Point(0, 0));
    }

    // ───────────── 飞行和进度 ─────────────

    public void Fly(ImageSource picture, RectInt32 from, DeviceChip chip)
    {
        FloatingWindow.ClipToClient(this);
        if (!Motion.IsEnabled) return;
        var icon = _layout.Icon(chip.Frame);
        var move = new CompositeTransform();
        var (width, height) = (from.Width / _scale, from.Height / _scale);
        (_card.Source, _card.Width, _card.Height) = (picture, width, height);
        (_card.RenderTransform, _card.RenderTransformOrigin) = (move, new Point(0.5, 0.5));
        Canvas.SetZIndex(_card, 2);
        if (_card.Parent is null) _bar.Children.Add(_card);
        var (startX, startY) = ((from.X - _screen.X) / _scale, (from.Y - _screen.Y) / _scale);
        Canvas.SetLeft(_card, startX);
        Canvas.SetTop(_card, startY);
        var seconds = DeviceBarTiming.Flight.TotalSeconds;
        Motion.To(move, "TranslateX", icon.X + icon.Width / 2 - startX - width / 2, seconds, new SineEase { EasingMode = EasingMode.EaseInOut });
        Motion.To(move, "TranslateY", icon.Y + icon.Height / 2 - startY - height / 2, seconds, Motion.In);
        var scale = Math.Max((icon.Width - 10) / Math.Max(width, height), 0.05);
        Motion.To(move, "ScaleX", scale, seconds, Motion.In);
        Motion.To(move, "ScaleY", scale, seconds, Motion.In);
        Motion.Through(_card, "Opacity", (0, 1), (seconds * 0.8, 1), (seconds, 0));
    }

    public void Follow(OutgoingDelivery delivery)
    {
        _isSending = true;
        StopReceiving();
        var targetIndex = _chips.FindIndex(c => c.DeviceId == delivery.DeviceId);
        _litIndex = targetIndex;
        foreach (var chip in _chips) chip.Follow(delivery);
        UpdateHighlight(targetIndex, isChoosing: false, tint: _palette.Accent);
    }

    public void ShowResultHighlight(OutgoingPhase phase)
    {
        if (_litIndex < 0) return;
        var tint = phase switch
        {
            OutgoingPhase.Delivered => _palette.Success,
            OutgoingPhase.Failed => _palette.Danger,
            _ => _palette.Accent,
        };
        UpdateHighlight(_litIndex, isChoosing: false, tint: tint);
    }

    /// <summary>进度变了，圈要接着走。</summary>
    public void Animate()
    {
        if (IsShown && !_frames.IsRunning) _frames.Start();
    }

    private void Step()
    {
        var isMoving = false;
        foreach (var chip in _chips) isMoving |= chip.Step();
        if (!isMoving) _frames.Stop();
    }

    /// <summary>旁白用户看不到打勾，读出来。</summary>
    public void Announce(string text) => FrameworkElementAutomationPeer.CreatePeerForElement(_bar)?.RaiseNotificationEvent(
        AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "PastePlus.DeviceBar");
}
