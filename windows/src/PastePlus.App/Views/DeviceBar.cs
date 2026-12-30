using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Native.Windowing;
using PastePlus.Sync;
using Windows.Graphics;
using Windows.Graphics.Imaging;

namespace PastePlus.App.Views;

/// <summary>能把记录拖出去或发出去的面板。</summary>
internal interface IDeviceBarHost
{
    Palette Palette { get; }
    /// <summary>面板开着。</summary>
    bool IsPanelShown { get; }
    /// <summary>面板在屏幕上的位置（物理像素）。</summary>
    RectInt32 PanelFrame { get; }
    /// <summary>工具栏在屏幕上的位置（物理像素），设备栏出现在这里。</summary>
    RectInt32 ToolbarFrame { get; }
    /// <summary>托盘的小面板，设备平分整个宽度。</summary>
    bool IsCompact { get; }
    /// <summary>面板是透明的，后面直接是别的应用。</summary>
    bool IsTransparent { get; }
    /// <summary>工具栏让开，或者回来。</summary>
    void CoverToolbar(bool isCovered);
    /// <summary>显示这条记录的卡片或一行，没有显示时为 null。</summary>
    FrameworkElement? CardOf(Guid record);
    RectInt32 ScreenRectFor(FrameworkElement element);
}

/// <summary>正被拎着的内容。</summary>
internal sealed record RecordLift(IReadOnlyList<ClipboardRecord> Records, LiftedCard? Card = null, SoftwareBitmap? Held = null, ImageSource? Source = null);

/// <summary>松手以后的归宿。</summary>
internal enum DeviceBarDrop
{
    /// <summary>不是在设备上松的手。</summary>
    Elsewhere,
    Sent,
    /// <summary>停在现在收不到的设备上。</summary>
    Refused,
}

/// <summary>
/// 「设备栏」：拖起卡片或按 ↑ / Ctrl+↑ 时盖在历史面板工具栏上的一排设备。三种历史面板共用。
/// 对应 mac 的 DeviceBar，只在界面线程上使用。
/// </summary>
internal sealed class DeviceBar : IDisposable
{
    private sealed record Choice(IReadOnlyList<ClipboardRecord> Records, Action? OnSent);

    private readonly SyncController _sync;
    private readonly EventHandler _devicesChanged;
    private volatile DeviceBarWindow? _window;
#if PASTEPLUS_DEBUG_TOOLS
    internal DeviceBarWindow? DebugWindow => _window;
#endif
    private volatile IDeviceBarHost? _host;
    private IDeviceBarHost? _covered;
    private RecordLift? _lift;
    private volatile Choice? _choice;
    private DeviceBarDrop _drop;
    private int _hovered = -1;
    private string? _lastDeviceId;
    /// <summary>设备栏上正在显示进度的那次发送。</summary>
    private OutgoingDelivery? _current;
    private double _releasedAt;
    /// <summary>每次出现或收起都加一，晚到的收尾动作据此作废。</summary>
    private int _generation;
    private bool _isLeaving;
    private bool _isDisposed;

    public DeviceBar(SyncController sync)
    {
        _sync = sync;
        _lastDeviceId = LoadLastDeviceId();
        _devicesChanged = (_, _) => RefreshDevices();
        _sync.DevicesChanged += _devicesChanged;
        _sync.Outgoing.Changed += DidProgress;
        _sync.Outgoing.Finished += DidFinish;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _generation++;
        _choice = null;
        _sync.DevicesChanged -= _devicesChanged;
        _sync.Outgoing.Changed -= DidProgress;
        _sync.Outgoing.Finished -= DidFinish;
        _window?.Close();
        _window = null;
    }

    public SyncController Sync => _sync;

    /// <summary>有没有可以发送的同步设备（线程安全、零分配，供非激活键盘钩子调用）。</summary>
    public bool IsAvailable
    {
        get
        {
            var status = _sync.Status;
            return status.IsRunning && status.Devices.Count > 0;
        }
    }

    /// <summary>当前面板是否正在用键盘选设备（线程安全）。</summary>
    public bool IsChoosing(IDeviceBarHost host) => _choice is not null && ReferenceEquals(_host, host);

    /// <summary>当前设备栏可用数字键直选的台数（最多 9，线程安全）。</summary>
    public int NumberedCount => _window is { IsShown: true } w ? Math.Min(w.ChipCount, 9) : 0;

    /// <summary>面板打开后先把窗口准备好，拎起第一张卡片或按上键时设备就能马上出现。</summary>
    public void Prepare()
    {
        try
        {
            if (IsAvailable && !_isDisposed) EnsureWindow();
        }
        catch (Exception error)
        {
            Log.Error("没能备好设备栏", error);
        }
    }

    private DeviceBarWindow EnsureWindow() => _window ??= new DeviceBarWindow
    {
        Hover = Hover,
        Drop = Release,
        Clicked = OnChipClicked,
    };

    // ───────────── 拖拽 ─────────────

    /// <summary>卡片刚被拎起来：工具栏让开，设备一个接一个出现。</summary>
    public void BeginDrag(RecordLift lift, IDeviceBarHost host, bool isFromPopup)
    {
        HandOver();
        (_lift, _drop, _hovered) = (lift, DeviceBarDrop.Elsewhere, -1);
        var targets = _sync.DeliveryTargets;
        if (targets.Count == 0)
        {
            Close();
            return;
        }
        Present(targets, host, lift.Records.Count, acceptsDrops: true, host.IsTransparent || isFromPopup, flight: null, isKeyboard: false);
        _window!.HeldPicture = lift.Held;
    }

    /// <summary>屏幕上的这一点在设备栏里。</summary>
    public bool Contains(int x, int y) => _window?.Contains(x, y) == true;

    /// <summary>拖拽结束。没有发出去的话，工具栏在这里回来。</summary>
    public DeviceBarDrop EndDrag(int x, int y, bool isCancelled)
    {
        _lift = null;
        if (_drop == DeviceBarDrop.Sent) return DeviceBarDrop.Sent;
        SetHovered(-1);
        var index = isCancelled || _isLeaving ? -1 : _window?.ChipAtScreen(x, y) ?? -1;
        if (index < 0 || _window!.Chips[index].Obstacle is null)
        {
            Close();
            return DeviceBarDrop.Elsewhere;
        }
        var chip = _window.Chips[index];
        _window.StopReceiving();
        chip.Refuse();
        _window.Announce(L($"{chip.Name}现在收不到，{chip.Obstacle}", $"{chip.Name} can't receive right now. {chip.Obstacle}"));
        CloseLater(DeviceBarTiming.Refusal);
        return DeviceBarDrop.Refused;
    }

    private bool Hover(int index)
    {
        if (_lift is null || _drop == DeviceBarDrop.Sent) index = -1;
        SetHovered(index);
        return index >= 0 && _window!.Chips[index].Obstacle is null;
    }

    private void SetHovered(int index)
    {
        if (_window is not { } window) return;
        if (index < 0 || index >= window.Chips.Count || window.Chips[index].Obstacle is not null) index = -1;
        if (_hovered == index) return;
        _hovered = index;
        window.SetLit(index);
    }

    private bool Release(int index)
    {
        if (_lift is not { } lift || _window is not { } window || index < 0 || window.Chips[index] is not { Obstacle: null } chip) return false;
        _drop = DeviceBarDrop.Sent;
        Remember(chip.DeviceId);
        Follow(_sync.Send(lift.Records, chip.DeviceId));
        if (lift is { Source: { } picture, Held: { } held })
        {
            var (x, y) = WindowHelper.CursorPosition();
            window.Fly(picture, new RectInt32(x, y, held.PixelWidth, held.PixelHeight), chip);
        }
        return true;
    }

    // ───────────── 键盘 ─────────────

    /// <summary>
    /// 面板先把按键交过来：
    /// - 还没打开时：按 ↑（横排面板）或 Ctrl+↑ 打开设备栏；
    /// - 已经打开时：←/→ 换设备，Enter 发送，1..N 直接发给对应设备，↓/Esc 关闭，其他键收起并放行给面板。
    /// </summary>
    public bool HandleKey(
        uint keyCode,
        uint modifiers,
        bool isRepeat,
        IDeviceBarHost host,
        bool takesPlainUp,
        Func<IReadOnlyList<ClipboardRecord>> records,
        Action? onSent = null)
    {
        if (!IsChoosing(host))
        {
            if (isRepeat || !IsAvailable || !host.IsPanelShown || !DeviceBarKeys.Opens(keyCode, modifiers, takesPlainUp))
                return false;
            var toSend = records();
            if (toSend.Count == 0) return false;
            Choose(toSend, host, onSent);
            return true;
        }

        var action = DeviceBarKeys.Action(keyCode, modifiers, NumberedCount);
        switch (action.Kind)
        {
            case DeviceBarKeyActionKind.Previous:
                StepChoice(-1);
                return true;
            case DeviceBarKeyActionKind.Next:
                StepChoice(1);
                return true;
            case DeviceBarKeyActionKind.Send:
                if (!isRepeat) _ = SendChoiceAsync(_hovered >= 0 ? _hovered : 0);
                return true;
            case DeviceBarKeyActionKind.SendTo:
                if (!isRepeat) _ = SendChoiceAsync(action.Index);
                return true;
            case DeviceBarKeyActionKind.Close:
                Close();
                return true;
            case DeviceBarKeyActionKind.Ignore:
                return true;
            default:
                Close();
                return false;
        }
    }

    /// <summary>选中的内容变了，再发就不是刚才那条了，收起键盘设备栏。</summary>
    public void SelectionChanged(IDeviceBarHost host, Func<IReadOnlyList<ClipboardRecord>> records)
    {
        if (!IsChoosing(host) || _choice is not { } choice) return;
        var current = records();
        if (current.Count == choice.Records.Count && current.Select(r => r.Id).SequenceEqual(choice.Records.Select(r => r.Id))) return;
        Close();
    }

    private void Choose(IReadOnlyList<ClipboardRecord> records, IDeviceBarHost host, Action? onSent)
    {
        HandOver();
        (_lift, _drop, _hovered) = (null, DeviceBarDrop.Elsewhere, -1);
        Present(_sync.DeliveryTargets, host, records.Count, acceptsDrops: true, hasBackdrop: host.IsTransparent, flight: null, isKeyboard: true);
        _choice = new Choice(records, onSent);
        FocusInitial();
    }

    private void FocusInitial()
    {
        if (_window is not { Chips.Count: > 0 } window) return;
        var ready = window.Chips.Select(c => c.Obstacle is null).ToArray();
        int? lastIndex = _lastDeviceId is null ? null : window.Chips.ToList().FindIndex(c => c.DeviceId == _lastDeviceId);
        if (lastIndex < 0) lastIndex = null;
        FocusChoice(DeviceBarKeys.Initial(ready, lastIndex));
    }

    private void StepChoice(int offset)
    {
        if (_window is not { Chips.Count: > 0 } window) return;
        var ready = window.Chips.Select(c => c.Obstacle is null).ToArray();
        int? current = _hovered >= 0 ? _hovered : null;
        FocusChoice(DeviceBarKeys.Step(current, offset, ready));
    }

    private void FocusChoice(int? index)
    {
        if (_window is not { } window) return;
        if (index is not { } idx || idx < 0 || idx >= window.Chips.Count)
        {
            SetHovered(-1);
            return;
        }
        if (_hovered == idx) return;
        _hovered = idx;
        window.SetLit(idx);
        var chip = window.Chips[idx];
        window.Announce(L($"发送到{chip.Name}，按回车发送", $"Send to {chip.Name}. Press Enter to send"));
    }

    private void OnChipClicked(int index)
    {
        if (_choice is null || _window is not { } window || index < 0 || index >= window.Chips.Count) return;
        if (window.Chips[index].Obstacle is null) FocusChoice(index);
        _ = SendChoiceAsync(index);
    }

    private async Task SendChoiceAsync(int index)
    {
        if (_choice is not { } choice || _host is not { } host || _window is not { } window || index < 0 || index >= window.Chips.Count) return;
        var chip = window.Chips[index];
        if (chip.Obstacle is { } obstacle)
        {
            chip.Refuse();
            window.Announce($"{chip.Name}{L("，", ", ")}{obstacle}");
            return;
        }
        _choice = null;
        window.StopReceiving();
        Remember(chip.DeviceId);
        var card = host.IsPanelShown ? await SnapshotAsync(choice.Records, host) : null;
        if (_isDisposed || !ReferenceEquals(_window, window)) return;
        Follow(_sync.Send(choice.Records, chip.DeviceId));
        if (card is { } found) window.Fly(found.Source, found.Frame, chip);
        choice.OnSent?.Invoke();
    }

    // ───────────── 右键、按钮和快捷键 ─────────────

    /// <summary>不经过拖拽直接发送。面板开着时卡片自己飞到工具栏上的设备里，否则进度显示在屏幕角落。</summary>
    public async void Send(IReadOnlyList<ClipboardRecord> records, string deviceId, IDeviceBarHost? host)
    {
        try
        {
            if (records.Count == 0 || _isDisposed || _sync.DeliveryTargets.FirstOrDefault(device => device.Id == deviceId) is not { } target) return;
            if (OutgoingDeliveries.Obstacle(target) is { } reason)
            {
                _sync.Hud.Show(L($"「{target.Name}」现在收不到", $"“{target.Name}” can't receive right now"), reason, SyncHudIcon.Warning);
                return;
            }
            var card = host is { IsPanelShown: true } ? await SnapshotAsync(records, host) : null;
            HandOver();
            Remember(deviceId);
            var delivery = _sync.Send(records, deviceId);
            if (host is not { IsPanelShown: true })
            {
                _sync.Hud.Follow(delivery);
                return;
            }
            Present([target], host, records.Count, acceptsDrops: false, host.IsTransparent, card?.Frame, isKeyboard: false);
            Follow(delivery);
            if (card is { } found) _window!.Fly(found.Source, found.Frame, _window.Chips[0]);
        }
        catch (Exception error)
        {
            Log.Error("发送到设备失败", error);
        }
    }

    /// <summary>用快捷键发送。没有指定设备时发给排在最前面的那台。</summary>
    public void SendFromShortcut(ClipboardRecord record, string? deviceId, IDeviceBarHost? host)
    {
        if (_sync.DeliveryTargets.FirstOrDefault(device => deviceId is null || device.Id == deviceId) is { } target)
        {
            Send([record], target.Id, host);
            return;
        }
        if (deviceId is null || !_sync.Status.IsRunning)
        {
            _sync.Hud.Show(L("还没有可以发送的设备", "No device to send to"), L("请先在「设置 → 同步」里加入一台", "Add one in Settings → Sync first"), SyncHudIcon.Warning);
        }
        else
        {
            _sync.Hud.Show(L("那台设备已经不在同步里了", "That device is no longer syncing"), L("请在「设置 → 快捷键」里换一台", "Choose another one in Settings → Shortcuts"), SyncHudIcon.Warning);
        }
    }

    private void Remember(string deviceId)
    {
        _lastDeviceId = deviceId;
        try
        {
            var dir = AppPaths.Default?.Sync;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "last-device.id"), deviceId);
        }
        catch { }
    }

    private static string? LoadLastDeviceId()
    {
        try
        {
            var dir = AppPaths.Default?.Sync;
            if (string.IsNullOrEmpty(dir)) return null;
            var path = Path.Combine(dir, "last-device.id");
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path).Trim();
            return text.Length > 0 ? text : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(ImageSource Source, RectInt32 Frame)?> SnapshotAsync(IReadOnlyList<ClipboardRecord> records, IDeviceBarHost host)
    {
        if (!Motion.IsEnabled || records.Select(record => host.CardOf(record.Id)).FirstOrDefault(element => element is not null) is not { } element) return null;
        try
        {
            var (card, panel) = (host.ScreenRectFor(element), host.PanelFrame);
            var (centerX, centerY) = (card.X + card.Width / 2, card.Y + card.Height / 2);
            if (centerX < panel.X || centerX > panel.X + panel.Width || centerY < panel.Y || centerY > panel.Y + panel.Height) return null;
            if (await RecordDrag.LiftAsync(element, records.Count, host.Palette) is not { } lifted) return null;
            var (width, height) = (lifted.Picture.Width, lifted.Picture.Height);
            var source = await ImageRendering.FromPixelsAsync(lifted.Picture.Pixels, width, height, premultipliedAlpha: true);
            return (source, new RectInt32(centerX - width / 2, centerY - height / 2, width, height));
        }
        catch (Exception error)
        {
            Log.Warn($"画不出要发送的卡片：{error.GetType().Name}");
            return null;
        }
    }

    // ───────────── 发送以后 ─────────────

    private void Follow(OutgoingDelivery delivery)
    {
        (_current, _releasedAt) = (delivery, SyncClock.Now);
        _hovered = -1;
        _window!.Follow(delivery);
        var mine = ++_generation;
        SyncHud.RunLater(DeviceBarTiming.Flight, () =>
        {
            if (ReferenceEquals(_current, delivery)) Land(delivery);
        });
        SyncHud.RunLater(DeviceBarTiming.Patience, () =>
        {
            if (_generation != mine || !ReferenceEquals(_current, delivery) || delivery.Phase.IsFinished()) return;
            HandOver();
            Close();
        });
        if (delivery.Phase.IsFinished()) DidFinish(delivery);
    }

    private void Land(OutgoingDelivery delivery)
    {
        if (_window?.Chips.FirstOrDefault(chip => chip.DeviceId == delivery.DeviceId) is not { } chip) return;
        chip.Land();
        _window.Animate();
    }

    private void DidProgress(OutgoingDelivery delivery)
    {
        if (!ReferenceEquals(delivery, _current) || delivery.Phase.IsFinished() || _window is not { } window) return;
        foreach (var chip in window.Chips) chip.Progress();
        window.Animate();
    }

    private void DidFinish(OutgoingDelivery delivery)
    {
        if (!ReferenceEquals(delivery, _current))
        {
            _sync.Hud.DidFinish(delivery, IsAnyPanelShown?.Invoke() == true);
            return;
        }
        if (delivery is { Phase: OutgoingPhase.Failed, Count: > 1 }) _sync.Hud.DidFinish(delivery, isPanelVisible: true);
        var mine = ++_generation;
        var wait = Math.Max(0, DeviceBarTiming.Flight.TotalSeconds + 0.32 - (SyncClock.Now - _releasedAt));
        SyncHud.RunLater(TimeSpan.FromSeconds(wait), () =>
        {
            if (_generation != mine || _window?.Chips.FirstOrDefault(chip => chip.DeviceId == delivery.DeviceId) is not { } chip) return;
            Land(delivery);
            chip.Finish(delivery.Phase);
            _window.ShowResultHighlight(delivery.Phase);
            if (delivery.Phase == OutgoingPhase.Delivered) _window.Announce(L($"已送到{chip.Name}", $"Delivered to {chip.Name}"));
            else if (delivery.Phase == OutgoingPhase.Failed) _window.Announce(L($"没有送到{chip.Name}，{delivery.Failure}", $"Not delivered to {chip.Name}. {delivery.Failure}"));
            CloseLater(delivery.Phase switch
            {
                OutgoingPhase.Failed => DeviceBarTiming.Failure,
                OutgoingPhase.Cancelled => TimeSpan.FromSeconds(0.4),
                _ => DeviceBarTiming.Success,
            });
        });
    }

    public Func<bool>? IsAnyPanelShown { get; set; }

    private void HandOver()
    {
        _choice = null;
        if (_current is not { } delivery) return;
        _current = null;
        _sync.Outgoing.ShowOnCards(delivery);
    }

    // ───────────── 出现和收起 ─────────────

    private void Present(IReadOnlyList<SyncDeviceStatus> devices, IDeviceBarHost host, int count, bool acceptsDrops, bool hasBackdrop, RectInt32? flight, bool isKeyboard)
    {
        _generation++;
        _isLeaving = false;
        _host = host;
        EnsureWindow().Present(host.Palette, devices, count, host.ToolbarFrame, host.IsCompact, acceptsDrops, hasBackdrop, flight, isKeyboard);
        Cover(host);
    }

    private void Cover(IDeviceBarHost? host)
    {
        if (ReferenceEquals(_covered, host)) return;
        _covered?.CoverToolbar(false);
        _covered = host;
        host?.CoverToolbar(true);
    }

    private void RefreshDevices()
    {
        if (_window is not { IsShown: true } window || _isLeaving) return;
        foreach (var device in _sync.Status.Devices) window.Chips.FirstOrDefault(chip => chip.DeviceId == device.Id)?.Refresh(device);
        // 打开时一台都收不到，后来有了就亮起它。已经选好的不替人换。
        if (_choice is not null && _hovered < 0) FocusInitial();
    }

    private void CloseLater(TimeSpan delay)
    {
        var mine = ++_generation;
        SyncHud.RunLater(delay, () =>
        {
            if (_generation != mine) return;
            _current = null;
            Close();
        });
    }

    private void Close()
    {
        var mine = ++_generation;
        _choice = null;
        Cover(null);
        if (_window is not { IsShown: true } window || _isLeaving) return;
        _isLeaving = true;
        _hovered = -1;
        window.Leave();
        SyncHud.RunLater(TimeSpan.FromSeconds(0.2), () =>
        {
            if (_generation == mine) HideWindow();
        });
    }

    private void HideWindow()
    {
        _isLeaving = false;
        _hovered = -1;
        _window?.HideNow();
    }

    /// <summary>面板切换为输入/弹窗态时收起键盘设备栏。</summary>
    public void CloseIfChoosing(IDeviceBarHost host)
    {
        if (IsChoosing(host)) Close();
    }

    public void HostDidHide(IDeviceBarHost host)
    {
        if (!ReferenceEquals(_host, host)) return;
        _host = null;
        HandOver();
        _lift = null;
        _generation++;
        Cover(null);
        HideWindow();
    }
}

/// <summary>工具栏给设备栏让位：淡出时略微上移，回来时淡入。</summary>
internal static class ToolbarCover
{
    public static void Set(UIElement toolbar, bool isCovered)
    {
        toolbar.IsHitTestVisible = !isCovered;
        var seconds = isCovered ? 0.16 : 0.26;
        Motion.To(toolbar, "Opacity", isCovered ? 0 : 1, seconds);
        if (!Motion.IsEnabled) return;
        if (toolbar.RenderTransform is not Microsoft.UI.Xaml.Media.TranslateTransform move) toolbar.RenderTransform = move = new Microsoft.UI.Xaml.Media.TranslateTransform();
        Motion.To(move, "Y", isCovered ? -5 : 0, seconds);
    }
}
