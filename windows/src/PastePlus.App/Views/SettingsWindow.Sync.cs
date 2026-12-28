using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Native.Windowing;
using PastePlus.Sync;
using Windows.System;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 设置 › 同步（mac SettingsPanelView+Sync.swift）。最上面一张图就是全部状态：这台电脑、其他电脑，和它们之间怎么连着。
/// 图下面一次只说一件事：点哪里开始、正在找、核对数字，或者连不上时下一步做什么。
/// </summary>
public sealed partial class SettingsWindow
{
    private enum SyncStep { Nearby, Remote }

    /// <summary>正在加另一台电脑，用户走到了哪一步。</summary>
    private SyncStep? _syncChosenStep;
    private bool _syncUsesRecoveryCode;
    private bool _syncShowsMore;
    /// <summary>刷新正显示着的「同步」页，不在这一页时为 null。</summary>
    private Action? _renderSync;

    /// <summary>
    /// 页面里的一块。同步状态随时会变，所以只重建内容有变化的那几块，免得输入框丢掉焦点和还没提交的文字，动画也不会断。
    /// </summary>
    private sealed class SyncPart(Func<object?> state, Func<SyncPart, FrameworkElement> build)
    {
        private readonly List<Action> _updates = [];
        private object? _shown;

        public StackPanel Host { get; } = new() { Visibility = Visibility.Collapsed };

        /// <summary><paramref name="state"/> 返回 null 时整块收起。</summary>
        public void Render()
        {
            var next = state();
            if (!Equals(next, _shown))
            {
                _shown = next;
                _updates.Clear();
                Host.Children.Clear();
                if (next is not null) Host.Children.Add(build(this));
                Host.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
            }
            foreach (var update in _updates) update();
        }

        /// <summary>这一块建好以后，每次刷新都要做的事。</summary>
        public void OnRefresh(Action update) => _updates.Add(update);

        /// <summary>这一块里面单独重建的一小块。</summary>
        public StackPanel Nested(Func<object?> innerState, Func<SyncPart, FrameworkElement> innerBuild)
        {
            var part = new SyncPart(innerState, innerBuild);
            OnRefresh(part.Render);
            return part.Host;
        }
    }

    private void BuildSync(StackPanel page)
    {
        var parts = new List<SyncPart>();
        SyncDeviceMap? map = null;
        void Render()
        {
            foreach (var part in parts) part.Render();
            _renderSyncDetail?.Invoke();
        }
        _renderSync = Render;
        void Add(Func<object?> state, Func<SyncPart, FrameworkElement> build)
        {
            var part = new SyncPart(state, build);
            parts.Add(part);
            page.Children.Add(part.Host);
        }

        Add(() => _sync.Failure is null && _sync.Status.Issues.Count == 0 ? null : (_sync.Failure, string.Join(",", _sync.Status.Issues)), _ => BuildSyncProblems());
        Add(() => _sync.Status.JoinRequests.Count == 0 && _sync.Status.JoinWaits.Count == 0 ? null
            : string.Join(",", _sync.Status.JoinRequests.Select(request => request.Id + request.Digits + request.Name).Concat(_sync.Status.JoinWaits.Select(wait => wait.Digits + wait.Name))), _ => BuildSyncApprovals());
        Add(() => true, part => BuildSyncStage(part, out map));
        Add(() => _syncUsesRecoveryCode ? true : null, _ => BuildSyncRecoveryJoin());
        Add(() => _sync.Status.IsConfigured && !IsSyncAlone ? IsSyncOn : null, _ => BuildSyncClipboardOptions());
        Add(() => _sync.Status.IsConfigured ? true : null, BuildSyncMore);
        BuildSyncSecurity(page);

        var count = _sync.Status.Devices.Count;
        void Refresh()
        {
            // 另一台凭连接码进来了，或者这台加入了那一组。
            if (_sync.Status.Devices.Count > count) (_syncChosenStep, _syncUsesRecoveryCode) = (null, false);
            count = _sync.Status.Devices.Count;
            PrepareSyncInvite();
            Render();
        }
        EventHandler onChanged = (_, _) =>
        {
            try { Refresh(); }
            catch (Exception error) { Log.Error("刷新同步设置失败", error); }
        };
        EventHandler<AppSettings> onSettings = (_, _) => onChanged(null, EventArgs.Empty);
        EventHandler<SyncPulse> onCarried = (_, pulse) => map?.Show(pulse);
        _openSyncMarket = () => map?.OpenMarket();
        _sync.Changed += onChanged;
        _settings.Changed += onSettings;
        _sync.Carried += onCarried;
        _sync.WatchConnections(true);
        if (CurrentSyncStep == SyncStep.Nearby && IsSyncAlone) _sync.BrowseForNearbyDevices(true);
        _detachPage += () =>
        {
            _sync.Changed -= onChanged;
            _settings.Changed -= onSettings;
            _sync.Carried -= onCarried;
            _sync.WatchConnections(false);
            // 离开这一页就不再寻找附近的电脑。等另一台来连的窗口留着：用户多半是走到那边去了。
            _sync.BrowseForNearbyDevices(false);
            _syncUsesRecoveryCode = _syncShowsMore = false;
            if (_sync.Pairing is not SyncPairingState.Hosting) _syncChosenStep = null;
            (_syncMarketDraft, _syncMarketError) = (null, null);
            (_renderSync, _openSyncMarket) = (null, null);
            if (_sync.Pairing is SyncPairingState.Finished) _sync.CancelPairing();
        };
        Refresh();
    }

    /// <summary>还没有开始时，看上去和开着一样。</summary>
    private bool IsSyncOn => !_sync.Status.IsConfigured || _settings.Current.Sync.IsEnabled;

    private bool IsSyncAlone => _sync.Status.Devices.Count == 0;

    /// <summary>离开又回来时，还在等的那一步接着显示。</summary>
    private SyncStep? CurrentSyncStep => _syncChosenStep
        ?? (_sync.Status.Invite is not null ? SyncStep.Remote : _sync.Pairing is SyncPairingState.Hosting ? SyncStep.Nearby : null);

    // ───────────── 主画面 ─────────────

    private StackPanel BuildSyncStage(SyncPart part, out SyncDeviceMap map)
    {
        var devices = new SyncDeviceMap(_palette, new SyncDeviceMap.Actions(
            BuildSyncEditor, ConfirmRemoving, _sync.PairWithNearby, () => ConnectSync(), BuildSyncMarketDetail, () => EditSyncMarket(MarketChoice.Official)));
        map = devices;
        part.OnRefresh(() => devices.Update(
            _sync.Status, IsSyncOn,
            isWaiting: _sync.Pairing is SyncPairingState.Hosting || _sync.Status.Invite is not null || CurrentSyncStep == SyncStep.Nearby || IsSyncOn && _sync.Status.IsLookingForDevices,
            nearby: CurrentSyncStep == SyncStep.Nearby ? _sync.Nearby : [],
            suggestsMarket: CurrentSyncGuide is (SyncGuide.Unreachable, _),
            hasTicket: _syncHasNewTicket && _renderSyncDetail is null,
            canAdd: CurrentSyncStep is null && !IsSyncPairing));
        RepeatWhileShown(devices.Element, TimeSpan.FromSeconds(30), devices.RefreshTimes);

        var group = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                GroupHeader(L("我的电脑", "My Computers"), showNewBadge: !_sync.Status.IsConfigured && IsFeatureUnseen(FeatureBadgeCatalog.DeviceSyncId)),
                Card(new StackPanel
                {
                    Children =
                    {
                        part.Nested(() => _sync.Status.IsConfigured && (!IsSyncAlone || !IsSyncOn) ? true : null, BuildSyncSwitch),
                        devices.Element,
                        part.Nested(SyncStageState, BuildSyncStageAction),
                    },
                }),
            },
        };
        RegisterSearchTarget("sync_enabled", group);
        RegisterSearchTarget("sync_devices", group);
        RegisterSearchTarget("sync_relay", group);
        return group;
    }

    private StackPanel BuildSyncSwitch(SyncPart part)
    {
        // 开关本身不随状态重建，只更新下面的说明，否则拨动的动画会被打断。
        var summary = SyncDetail("");
        part.OnRefresh(() => summary.Text = SyncSummary());
        var row = Row(L("同步剪贴板", "Sync Clipboard"), null, Toggle(IsSyncOn, on => UpdateSync(sync => sync with { IsEnabled = on })));
        ((StackPanel)row.Children[0]).Children.Add(summary);
        return new StackPanel { Children = { row, SettingsDivider() } };
    }

    /// <summary>图下面现在说的是哪一件事，什么都不用说时为 null。</summary>
    private object? SyncStageState()
    {
        if (!IsSyncOn) return null;
        if (IsSyncPairing) return _sync.Pairing;
        if (CurrentSyncStep is { } step) return step;
        if (IsSyncAlone && !_sync.Status.IsLookingForDevices && _sync.Status.JoinWaits.Count == 0) return "start";
        return CurrentSyncGuide;
    }

    private StackPanel BuildSyncStageAction(SyncPart part)
    {
        if (!IsSyncPairing && CurrentSyncStep is null && CurrentSyncGuide is null) return BuildSyncStart();
        var content = IsSyncPairing ? BuildSyncPairing()
            : CurrentSyncStep switch
            {
                SyncStep.Nearby => BuildSyncNearby(part),
                SyncStep.Remote => BuildSyncRemote(part),
                _ => BuildSyncGuide(part, CurrentSyncGuide!.Value),
            };
        content.Padding = new Thickness(16);
        return new StackPanel { Children = { SettingsDivider(), content } };
    }

    /// <summary>只有一个按钮，两台电脑都点它。</summary>
    private StackPanel BuildSyncStart()
    {
        var button = ActionButton(L("连接另一台电脑", "Connect Another Computer"), accent: true, () => ConnectSync());
        var hint = SyncText(L("在一台上复制，另一台马上就能粘贴。Mac 和 Windows 都行", "Copy on one, paste on the other. Works with Mac and Windows"));
        button.HorizontalAlignment = hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.TextAlignment = TextAlignment.Center;
        return new StackPanel { Spacing = 8, Padding = new Thickness(16, 0, 16, 18), Children = { button, hint } };
    }

    /// <summary>正在配对的每一步都在图的下面。等另一台来连时，说明写在连接的那一块里。</summary>
    private bool IsSyncPairing => _sync.Pairing switch
    {
        SyncPairingState.Idle or SyncPairingState.Hosting => false,
        // 给出去的连接码还有效，等不到附近的也不算失败。
        SyncPairingState.Failed(SyncPairingFailure.Expired) => _sync.Status.Invite is null,
        _ => true,
    };

    private void SetSyncStep(SyncStep? step)
    {
        (_syncChosenStep, _syncIsTakingLong, _syncInviteIsAsked) = (step, false, false);
        PrepareSyncInvite();
        _renderSync?.Invoke();
    }

    private void ConnectSync(SyncStep step = SyncStep.Nearby)
    {
        (_syncMarketDraft, _syncMarketError, _syncUsesRecoveryCode, _syncTypedCode) = (null, null, false, "");
        _sync.MeetAnotherComputer();
        SetSyncStep(step);
        FillWithCopiedInvite();
    }

    private void StopConnectingSync()
    {
        (_syncMarketDraft, _syncMarketError) = (null, null);
        _sync.StopMeeting();
        SetSyncStep(null);
    }

    // ───────────── 下一步做什么 ─────────────

    /// <summary>图下面的一句话。都正常时没有。</summary>
    private enum SyncGuide
    {
        /// <summary>早早集市要用户处理：到期、停用。</summary>
        Market,
        /// <summary>流量用完，等它恢复就行。</summary>
        Note,
        /// <summary>有电脑连不上，也还没有用早早集市。</summary>
        Unreachable,
        Waiting,
    }

    private (SyncGuide Kind, string Text)? CurrentSyncGuide
    {
        get
        {
            var status = _sync.Status;
            if (!IsSyncOn || !status.IsConfigured || !status.HasNetwork || CurrentSyncStep is not null || IsSyncPairing) return null;
            if (status.JoinWaits.Count > 0) return (SyncGuide.Waiting, L($"到「{status.JoinWaits[0].Name}」上点「同意」就好", $"Click Allow on “{status.JoinWaits[0].Name}”"));
            if (IsSyncAlone) return status.IsLookingForDevices ? (SyncGuide.Waiting, L("正在找其他电脑，请确认它们开着", "Looking for your other computers. Make sure they're on")) : null;
            var relay = status.Relay;
            if (SyncMarket.Trouble(relay) is { } trouble) return (SyncMarket.NeedsPass(relay) ? SyncGuide.Market : SyncGuide.Note, trouble);
            return relay.Address.Length == 0 && SyncMarket.OfficialAddress is not null && status.Devices.FirstOrDefault(device => device.Connection == SyncConnection.Offline) is { } device
                ? (SyncGuide.Unreachable, device.Name) : null;
        }
    }

    private StackPanel BuildSyncGuide(SyncPart part, (SyncGuide Kind, string Text) guide)
    {
        var content = new StackPanel { Spacing = 10 };
        switch (guide.Kind)
        {
            case SyncGuide.Waiting:
                content.Children.Add(SyncBusy(guide.Text, _palette.TextPrimary));
                break;
            case SyncGuide.Unreachable:
                content.Children.Add(SyncMessage(L($"连不上「{guide.Text}」？", $"Can't reach “{guide.Text}”?")));
                content.Children.Add(SyncText(L(
                    $"在同一个 Wi-Fi 下，打开那台上的 PastePlus 就会连上。不在一起的话，用{SyncMarket.OfficialName}就能连。",
                    $"On the same network, just open PastePlus over there. Otherwise {SyncMarket.OfficialName} connects you.")));
                content.Children.Add(BuildSyncMarketJoin(part));
                break;
            default:
                content.Children.Add(SyncMessage(guide.Text));
                if (guide.Kind == SyncGuide.Market) content.Children.Add(BuildSyncMarketJoin(part, isRenewing: true));
                break;
        }
        return content;
    }

    private TextBlock SyncMessage(string text)
    {
        var label = Label(text, 13, _palette.TextPrimary, FontWeights.Medium);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    // ───────────── 用备用钥匙加入 ─────────────

    private StackPanel BuildSyncRecoveryJoin()
    {
        var error = SyncErrorText();
        return new StackPanel { Spacing = 8, Children = { BuildSyncRecoveryCodeForm(error), error } };
    }

    private StackPanel BuildSyncRecoveryCodeForm(TextBlock error)
    {
        var code = new TextBox { PlaceholderText = "XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX", FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
        AutomationProperties.SetName(code, L("备用钥匙", "Spare Key"));
        var address = new TextBox { PlaceholderText = L("另一台的地址（同一 Wi-Fi 可以不填）", "Address of the other computer (optional on the same network)") };
        AutomationProperties.SetName(address, L("另一台的地址", "Address of the other computer"));
        var market = new SyncMarketFields("", "");
        market.Show(MarketChoice.None);
        MarketChoice[] choices = SyncMarket.OfficialAddress is null ? [MarketChoice.None, MarketChoice.Own] : [MarketChoice.None, MarketChoice.Official, MarketChoice.Own];
        var choice = MarketChoice.None;
        var picker = Choice([.. choices.Select(item => item switch
        {
            MarketChoice.Official => SyncMarket.OfficialName,
            MarketChoice.Own => SyncMarket.OwnName,
            _ => L("同一 Wi-Fi", "Same Wi-Fi"),
        })], 0, index => market.Show(choice = choices[index]), width: SettingsLayout.StandardSlot);
        AutomationProperties.SetName(picker, L("连接方式", "Connect through"));
        void Join()
        {
            ShowSyncError(error, null);
            SyncEndpoint? endpoint = null;
            if (address.Text.Trim().Length > 0 && (endpoint = ParseSyncAddress(address.Text, error)) is null) return;
            var chosen = market.Settings;
            if (choice != MarketChoice.None && chosen is null)
            {
                ShowSyncError(error, SyncMarketFields.InvalidAddress);
                return;
            }
            try
            {
                _ = SyncSpaceKey.FromRecoveryCode(code.Text);
                // 自己先建了一个，还没有别的电脑：那个不要了。
                if (_sync.Status.IsConfigured && IsSyncAlone) _sync.LeaveSpace();
                _sync.JoinSpace(code.Text, endpoint, choice == MarketChoice.None ? null : chosen);
            }
            catch (SyncCodeException problem)
            {
                ShowSyncError(error, problem.Error == SyncCodeError.WrongLength
                    ? L("备用钥匙应该有 32 个字符，请检查有没有漏掉。", "A spare key has 32 characters. Check if some are missing.")
                    : L("备用钥匙不对，请逐字核对。", "This spare key isn't valid. Check it character by character."));
            }
        }
        var join = ActionButton(L("加入", "Join"), accent: true, Join);
        join.IsEnabled = false;
        void Check() => join.IsEnabled = code.Text.Trim().Length > 0 && (choice == MarketChoice.None || market.IsComplete);
        code.TextChanged += (_, _) => Check();
        market.Changed += Check;
        foreach (var input in new[] { code, address }.Concat(market.Inputs)) OnEnter(input, () => { if (join.IsEnabled) Join(); });

        var cancel = ActionButton(L("取消", "Cancel"), accent: false, () =>
        {
            _syncUsesRecoveryCode = false;
            _renderSync?.Invoke();
        });
        var note = SyncDetail(L("不在同一 Wi-Fi 时，选那台电脑正在用的服务器。", "On different networks, choose the server that computer uses."));
        var question = Label(L("连接方式", "Connect through"), 13, _palette.TextSecondary);
        question.VerticalAlignment = VerticalAlignment.Center;
        return Group(
            L("用备用钥匙加入", "Join with the Spare Key"),
            L("备用钥匙在已经同步的电脑上，「设置 › 同步 › 更多」里。", "Find it on a computer that already syncs, in Settings › Sync › More."),
            new StackPanel { Spacing = 10, Padding = new Thickness(16), Children = { code, address, SyncLine(question, picker), market.Element, SyncLine(note, Buttons(cancel, join)) } });
    }

    /// <summary>格式不对时在 <paramref name="error"/> 里说明并返回 null。</summary>
    private SyncEndpoint? ParseSyncAddress(string text, TextBlock error)
    {
        var endpoint = SyncEndpoint.Parse(text);
        ShowSyncError(error, endpoint is null
            ? L("地址格式不对。可以填 IP 地址，或 Tailscale 里的设备域名。", "Invalid address. Enter an IP address or a Tailscale device name.")
            : null);
        return endpoint;
    }

    // ───────────── 已经开始同步 ─────────────

    private StackPanel BuildSyncProblems()
    {
        var list = new StackPanel { Spacing = 8 };
        void Add(string text)
        {
            var banner = BuildInlineHintBanner(text, warning: true);
            banner.Margin = new Thickness(0);
            list.Children.Add(banner);
        }
        if (_sync.Failure is { } failure) Add(L($"同步打不开：{failure}", $"Sync can't start: {failure}"));
        foreach (var issue in _sync.Status.Issues)
        {
            Add(issue switch
            {
                SyncIssue.Removed => L("这台电脑已被其他设备移出同步。需要的话可以重新加入。", "This computer was removed from sync by another device. You can join again."),
                SyncIssue.OutdatedCode => L("这把备用钥匙已经换过了，请在其他设备上查看新的。", "This spare key has been replaced. Get the new one from another device."),
                SyncIssue.Declined => L("另一台电脑没有同意加入。需要的话，过一分钟再试。", "The other computer declined. You can try again in a minute."),
                SyncIssue.CannotSave => L("同步信息没能保存到这台电脑上，正在重试。现在退出 PastePlus 的话，可能要重新加入。",
                    "Sync details couldn't be saved on this computer. Retrying. If you quit PastePlus now, you may have to join again."),
                _ => L("无法接受其他设备的连接，正在重试。", "Can't accept connections from other devices. Retrying."),
            });
        }
        return list;
    }

    private void UpdateSync(Func<SyncSettings, SyncSettings> change) => _settings.Update(settings => settings with { Sync = change(settings.Sync) });

    private string SyncSummary()
    {
        if (!IsSyncOn) return L("已关闭，不会连接任何电脑", "Off. No computers are connected");
        var status = _sync.Status;
        if (!status.HasNetwork) return L("这台电脑没有网络，联网后自动继续", "This computer is offline. Sync continues once it's back");
        var online = status.Devices.Count(device => device.IsConnected);
        if (online > 0) return L($"已连接 {online} 台", online == 1 ? "1 computer connected" : $"{online} computers connected");
        return status.Devices.Any(device => device.Connection == SyncConnection.Connecting) ? L("正在连接…", "Connecting…") : L("其他电脑都不在线", "Other computers are offline");
    }

    private void ConfirmRemoving(SyncDeviceStatus device) => ConfirmIrreversible(
        L($"移除「{device.Name}」？", $"Remove “{device.Name}”?"),
        L("它会收不到之后的内容，备用钥匙也会更换。已经同步到它上面的内容收不回来。",
          "It won't receive anything new, and the spare key will change. Content already synced to it can't be taken back."),
        L("移除", "Remove"),
        () => _sync.Remove(device.Id));

    /// <summary>设备和早早集市点开后的小卡片。</summary>
    private Flyout SyncFlyout()
    {
        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, Palette.Brush(Palette.OpaqueComposite(_palette.BgElevated, _palette.BgBase))));
        presenter.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Brush(_palette.Border)));
        presenter.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(_palette.CardCorner)));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(14)));
        return new Flyout { Placement = FlyoutPlacementMode.Bottom, FlyoutPresenterStyle = presenter };
    }

    /// <summary>点设备弹出的小卡片。颜色点了就生效，名字在收起时改好，按 Esc 不改。</summary>
    private Flyout BuildSyncEditor(string id)
    {
        var device = _sync.Status.Devices.FirstOrDefault(device => device.Id == id);
        var name = device?.Name ?? _sync.Status.DeviceName;
        var input = new TextBox { Text = name };
        AutomationProperties.SetName(input, L("设备名称", "Device Name"));
        input.Loaded += (_, _) =>
        {
            input.Focus(FocusState.Programmatic);
            input.SelectAll();
        };
        var swatches = new PaletteSwatches(_palette, SyncDeviceColor.Count, device?.Color ?? _sync.Status.DeviceColor, color => _sync.SetColor(id, color));

        var flyout = SyncFlyout();
        var isCanceled = false;
        void Cancel()
        {
            isCanceled = true;
            flyout.Hide();
        }

        var buttons = new Grid();
        if (device is not null && IsSyncOn)
        {
            var remove = PlainButton(_palette, Label(L("移除这台设备", "Remove This Device"), 12, _palette.Danger, FontWeights.Medium));
            remove.VerticalAlignment = VerticalAlignment.Center;
            remove.Click += (_, _) =>
            {
                Cancel();
                DispatcherQueue.TryEnqueue(() => ConfirmRemoving(device));
            };
            buttons.Children.Add(remove);
        }
        var done = ActionButton(L("完成", "Done"), accent: true, flyout.Hide);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(done);

        // 7 种颜色正好占满一行。
        var panel = new StackPanel { Spacing = 12, Width = 216, RequestedTheme = _palette.ElementTheme, Children = { input, swatches.Element, buttons } };
        ApplySystemControlTheme(panel, _palette);
        OnEnter(input, flyout.Hide);
        panel.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Escape) return;
            args.Handled = true;
            Cancel();
        };
        flyout.Closed += (_, _) =>
        {
            if (!isCanceled && input.Text.Trim() != name) _sync.Rename(id, input.Text);
        };
        flyout.Content = panel;
        return flyout;
    }

    // ───────────── 更多 ─────────────

    /// <summary>平时用不到的都收在这里。</summary>
    private Border BuildSyncMore(SyncPart part)
    {
        var chevron = Glyph(Icons.ChevronDown, 11, _palette.TextMuted);
        var turn = new RotateTransform();
        (chevron.RenderTransform, chevron.RenderTransformOrigin) = (turn, new Windows.Foundation.Point(0.5, 0.5));
        var title = Label(L("更多", "More"), 13, _palette.TextPrimary, FontWeights.Medium);
        var line = SyncLine(title, chevron);
        (line.MinHeight, line.Padding) = (SettingsLayout.RowMinHeight, new Thickness(16, 0, 16, 0));
        var button = PlainButton(_palette, line);
        (button.HorizontalAlignment, button.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch);
        button.Click += (_, _) =>
        {
            _syncShowsMore = !_syncShowsMore;
            _renderSync?.Invoke();
        };
        part.OnRefresh(() =>
        {
            turn.Angle = _syncShowsMore ? 180 : 0;
            AutomationProperties.SetName(button, _syncShowsMore ? L("更多，已展开", "More, expanded") : L("更多，已收起", "More, collapsed"));
        });
        var card = Card(new StackPanel { Children = { button, part.Nested(() => _syncShowsMore ? true : null, BuildSyncMoreRows) } });
        RegisterSearchTarget("sync_recovery", card);
        RegisterSearchTarget("sync_network", card);
        return card;
    }

    private StackPanel BuildSyncMoreRows(SyncPart part)
    {
        var error = SyncErrorText();
        error.Margin = new Thickness(16, 0, 16, 10);
        return new StackPanel
        {
            Children =
            {
                SettingsDivider(),
                // 移除设备会更换恢复码，所以设备有增减时重建这一块，免得还显示着旧的。
                part.Nested(() => string.Join(",", _sync.Status.Devices.Select(device => device.Id)), _ => BuildSyncRecovery()),
                SettingsDivider(),
                SyncInputRow(L("用地址连接", "Connect by Address"), L("连接", "Connect"), text =>
                {
                    if (ParseSyncAddress(text, error) is not { } endpoint) return false;
                    if (IsSyncAlone) _sync.PairAt(endpoint); else _sync.Connect(endpoint);
                    return true;
                }),
                error,
                part.Nested(() => _sync.Status.Relay.Address.Length == 0 ? true : null, BuildSyncOwnServer),
                SettingsDivider(),
                BuildSyncLeaving(),
            },
        };
    }

    private StackPanel BuildSyncOwnServer(SyncPart part) => new()
    {
        Children =
        {
            SettingsDivider(),
            Row(L("用自己的服务器", "Use Your Own Server"), L("自己搭一个，一直免费", "Host it yourself. Always free"), part.Nested(() => _syncMarketDraft?.Choice == MarketChoice.Own ? null : true, set =>
            {
                var button = ActionButton(L("设置…", "Set Up…"), accent: false, () => EditSyncMarket(MarketChoice.Own));
                set.OnRefresh(() => button.IsEnabled = IsSyncOn);
                return button;
            })),
            part.Nested(() => _syncMarketDraft?.Choice == MarketChoice.Own && CurrentSyncStep is null ? true : null,
                form => new Border { Padding = new Thickness(16, 0, 16, 14), Child = BuildSyncMarketJoin(form) }),
        },
    };

    private StackPanel BuildSyncClipboardOptions()
    {
        var current = _settings.Current.Sync;
        FrameworkElement Enabled(FrameworkElement row)
        {
            if (IsSyncOn) return row;
            row.Opacity = Palette.DisabledOpacity;
            row.IsHitTestVisible = false;
            return row;
        }
        int[] limits = [.. SyncSettings.AutomaticLimitOptions.Append(current.AutomaticLimitMB).Distinct().Order()];
        var limit = Row(
            L("自动接收的大小上限", "Receive Automatically Up To"),
            L("更大的内容会先问你", "You're asked about larger items"),
            Choice([.. limits.Select(value => value >= 1000 ? $"{value / 1000} GB" : $"{value} MB")], Array.IndexOf(limits, current.AutomaticLimitMB),
                index => UpdateSync(sync => sync with { AutomaticLimitMB = limits[index] }),
                width: SettingsLayout.CompactSlot));
        var group = Group(
            L("实时剪贴板", "Realtime Clipboard"),
            L("密码管理器等标记为机密的内容不会发送。暂停剪贴板监听时，这台电脑的复制也不会发送。",
              "Content marked confidential, such as from password managers, is never sent. Nothing is sent while clipboard monitoring is paused."),
            Enabled(Row(L("把这台电脑的复制发给其他设备", "Send Copies to Other Devices"),
                L("关掉后，仍可以用「发送到设备」单独传", "When off, use Send to Device instead"), Toggle(current.SendsClipboard, on => UpdateSync(sync => sync with { SendsClipboard = on })))),
            Enabled(Row(L("接收其他设备的复制", "Receive Copies from Other Devices"), null, Toggle(current.ReceivesClipboard, on => UpdateSync(sync => sync with { ReceivesClipboard = on })))),
            Enabled(limit),
            Row(L("收到的文件", "Received Files"), L("保留 7 天，最多占用 2 GB", "Kept 7 days, up to 2 GB"),
                ActionButton(L("打开", "Open"), accent: false, ShowReceivedFiles),
                help: L("收藏了的会一直保留。", "Favorites are always kept.")));
        RegisterSearchTarget("sync_send", group);
        RegisterSearchTarget("sync_limit", limit);
        return group;
    }

    private void ShowReceivedFiles()
    {
        if (_sync.ReceivedDirectory is not { } directory) return;
        try
        {
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error)
        {
            Log.Error("打开收到的文件失败", error);
        }
    }

    private StackPanel BuildSyncRecovery()
    {
        var code = Label("", 13, _palette.TextPrimary, FontWeights.Medium);
        code.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        code.TextWrapping = TextWrapping.Wrap;
        code.IsTextSelectionEnabled = true;
        code.Margin = new Thickness(16, 0, 16, 10);
        code.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(code, L("备用钥匙", "Spare Key"));

        Button show = null!, copy = null!;
        show = ActionButton(L("显示", "Show"), accent: false, async () =>
        {
            try
            {
                var value = code.Visibility == Visibility.Visible ? null : await _sync.RecoveryCodeAsync();
                code.Text = value ?? "";
                code.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
                SetButtonText(show, value is null ? L("显示", "Show") : L("隐藏", "Hide"));
            }
            catch (Exception error) { Log.Error("显示恢复码失败", error); }
        });
        copy = ActionButton(L("复制", "Copy"), accent: false, async () =>
        {
            try
            {
                if (await _sync.RecoveryCodeAsync() is not { } value || !_sync.CopySecret(value)) return;
                SetButtonText(copy, L("已复制", "Copied"));
                await Task.Delay(1500);
                if (!_closed) SetButtonText(copy, L("复制", "Copy"));
            }
            catch (Exception error) { Log.Error("复制恢复码失败", error); }
        });
        var row = Row(L("备用钥匙", "Spare Key"), L("连接码用不了时，新电脑用它加入。只给自己用，不要给别人", "For when connection codes won't work. Keep it to yourself"), Buttons(show, copy));
        return new StackPanel { Children = { row, code } };
    }

    private Grid BuildSyncLeaving() => Row(
        L("退出同步", "Leave Sync"), L("只影响这台电脑，历史记录都会保留", "Only affects this computer. Your history is kept"),
        ActionButton(L("退出…", "Leave…"), accent: false, () => ConfirmIrreversible(
            L("退出同步？", "Leave sync?"),
            _sync.Status.Devices.Count == 0
                ? L("这是唯一的设备，退出后备用钥匙作废。", "This is the only device, so the spare key will stop working.")
                : L("这台电脑会忘掉同步密钥和设备名单，其他设备之间照常同步。",
                    "This computer will forget the sync key and device list. Other devices keep syncing with each other."),
            L("退出同步", "Leave Sync"),
            () => _sync.LeaveSpace())));

    /// <summary>说明太长，设置页里只留入口。</summary>
    private void BuildSyncSecurity(StackPanel page)
    {
        var security = Card(Row(
            L("安全与隐私", "Security & Privacy"), L("全程加密，服务器看不到内容", "End-to-end encrypted. The server can't read it"),
            SyncMarketLink(L("查看说明", "Learn More"), SyncMarket.SecurityPage)));
        RegisterSearchTarget("sync_security", security);
        page.Children.Add(security);
    }

    /// <summary>在浏览器里打开说明。</summary>
    private FrameworkElement SyncMarketLink(string title, string url)
    {
        var button = ActionButton(title, accent: false, () => ExternalLinks.Open(new Uri(url)));
        ToolTipService.SetToolTip(button, url);
        return button;
    }

    // ───────────── 小部件 ─────────────

    private TextBlock SyncText(string text)
    {
        var label = Label(text, 12, _palette.TextMuted);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    private TextBlock SyncDetail(string text)
    {
        var label = Label(text, 11, _palette.TextMuted, FontWeights.Medium);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    private TextBlock SyncErrorText()
    {
        var label = Label("", 11, _palette.Danger, FontWeights.Medium);
        label.TextWrapping = TextWrapping.Wrap;
        label.Margin = new Thickness(4, 0, 4, 0);
        label.Visibility = Visibility.Collapsed;
        return label;
    }

    private static void ShowSyncError(TextBlock label, string? text)
    {
        label.Text = text ?? "";
        label.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private ProgressRing SyncSpinner() => new()
    {
        Width = 16, Height = 16, MinWidth = 0, MinHeight = 0, IsActive = true, Foreground = Palette.Brush(_palette.Accent), VerticalAlignment = VerticalAlignment.Center,
    };

    private Grid SyncBusy(string text, Color color) => SyncBusy(Label(text, 13, color, FontWeights.Medium));

    private Grid SyncBusy(TextBlock label) => SyncIconAndText(SyncSpinner(), label);

    private Grid SyncIconText(string glyph, Color color, string text) => SyncIconAndText(Glyph(glyph, 14, color), Label(text, 13, _palette.TextPrimary));

    private static Grid SyncIconAndText(FrameworkElement icon, TextBlock label)
    {
        icon.VerticalAlignment = VerticalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextWrapping = TextWrapping.Wrap;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(icon);
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        return row;
    }

    /// <summary>左边内容占满，右边放按钮。</summary>
    private static Grid SyncLine(FrameworkElement content, FrameworkElement trailing)
    {
        content.VerticalAlignment = VerticalAlignment.Center;
        trailing.VerticalAlignment = VerticalAlignment.Center;
        var line = new Grid { ColumnSpacing = 12 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(content);
        Grid.SetColumn(trailing, 1);
        line.Children.Add(trailing);
        return line;
    }

    /// <param name="submit">返回 true 表示已经处理，清空输入框。</param>
    private Grid SyncInputRow(string title, string action, Func<string, bool> submit, string? prompt = null)
    {
        var input = new TextBox { Width = prompt is null ? 160 : SettingsLayout.StandardSlot, PlaceholderText = prompt ?? L("例如 100.64.0.3", "e.g. 100.64.0.3") };
        AutomationProperties.SetName(input, title);
        void Submit()
        {
            if (submit(input.Text)) input.Text = "";
        }
        var button = ActionButton(action, accent: false, Submit);
        button.IsEnabled = false;
        input.TextChanged += (_, _) => button.IsEnabled = input.Text.Trim().Length > 0;
        OnEnter(input, () => { if (button.IsEnabled) Submit(); });
        return Row(title, null, Buttons(input, button));
    }

    private static void OnEnter(TextBox input, Action action) => input.KeyDown += (_, args) =>
    {
        if (args.Key != VirtualKey.Enter) return;
        args.Handled = true;
        action();
    };

    /// <summary>元素显示期间定时执行，移出界面后停下。</summary>
    private void RepeatWhileShown(FrameworkElement element, TimeSpan interval, Action tick)
    {
        UiTimer? timer = null;
        element.Loaded += (_, _) =>
        {
            timer?.Dispose();
            timer = new UiTimer(DispatcherQueue, interval, tick, repeating: true);
            timer.Start();
        };
        element.Unloaded += (_, _) => timer?.Dispose();
    }
}
