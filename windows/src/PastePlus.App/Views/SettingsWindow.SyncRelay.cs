using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Sync;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>「同步」页里的集市（中继服务器），以及新设备经过它加入时的核对（mac SettingsPanelView+SyncRelay.swift）。</summary>
public sealed partial class SettingsWindow
{
    private enum MarketChoice { None, Official, Own }

    /// <summary>正在填哪个集市，以及打开编辑那一刻的地址和码；没有在填时为 null。</summary>
    private (MarketChoice Choice, string Address, string Code)? _syncMarketDraft;
    /// <summary>刚才那一次为什么没成。</summary>
    private string? _syncMarketError;
    /// <summary>正在问服务器行不行。</summary>
    private bool _syncMarketIsAsking;

    private StackPanel BuildSyncRelay(SyncPart part)
    {
        var current = _sync.Status.Relay.Address is not { Length: > 0 } address ? MarketChoice.None
            : SyncMarket.IsOfficial(address) ? MarketChoice.Official : MarketChoice.Own;
        var list = new StackPanel();
        if (current != MarketChoice.None)
        {
            list.Children.Add(BuildSyncMarket(part, current));
            list.Children.Add(BuildSyncMarketForm(part, current));
        }
        else if (SyncMarket.OfficialAddress is not null)
        {
            list.Children.Add(BuildSyncOfficialMarket(part));
            list.Children.Add(BuildSyncMarketForm(part, MarketChoice.Official));
        }
        if (current != MarketChoice.Own)
        {
            var isFirst = list.Children.Count == 0;
            // 官方的到期以后，也可以改用自己的服务器。
            list.Children.Add(part.Nested(
                () => current == MarketChoice.None || _syncMarketDraft?.Choice == MarketChoice.Own || _sync.Status.Relay.State == SyncRelayState.Expired ? true : null,
                own => BuildSyncOwnMarket(own, isFirst)));
        }
        var group = Group(
            L("不在同一 Wi-Fi 也能同步", "Sync Across Different Networks"),
            L("在一台电脑上设置好，其他电脑会自动跟上。内容全程加密，服务器看不到。",
                "Set it up on one computer and the others follow. Everything is encrypted, so the server can't read it."),
            list);
        RegisterSearchTarget("sync_relay", group);
        return group;
    }

    /// <summary>还没有用官方的：免费试用、输入开通码，停用过的可以重新开启。</summary>
    private Grid BuildSyncOfficialMarket(SyncPart part)
    {
        var pitch = SyncDetail("");
        part.OnRefresh(() => pitch.Text = SyncMarket.Pitch(_sync.Status, IsSyncOn));
        var actions = part.Nested(
            () => _syncMarketDraft?.Choice == MarketChoice.Official ? null : (_sync.Status.Relay.IsPaused, _sync.Status.Relay.HasTried),
            row =>
            {
                var relay = _sync.Status.Relay;
                if (relay.IsPaused) return SyncAskButton(row, L("重新开启", "Turn Back On"), () => AskSyncMarket(isOfficial: true, _sync.ResumeRelayAsync));
                var enter = SyncMarketButton(row, L("输入开通码", "Enter Code"), accent: relay.HasTried, () => EditSyncMarket(MarketChoice.Official));
                return relay.HasTried ? enter
                    : Buttons(enter, SyncAskButton(row, L("免费试用", "Free Trial"), () => AskSyncMarket(isOfficial: true, _sync.StartTrialAsync)));
            });
        return SyncMarketRow(
            new SyncMarketTile(_palette, isOfficial: true).Element, new StackPanel { Spacing = 3, Children = { SyncMarketName(SyncMarket.OfficialName), pitch } }, actions);
    }

    private StackPanel BuildSyncOwnMarket(SyncPart part, bool isFirst)
    {
        var list = new StackPanel();
        if (!isFirst) list.Children.Add(SettingsDivider());
        var texts = new StackPanel
        {
            Spacing = 3,
            Children = { SyncMarketName(SyncMarket.OwnName), SyncDetail(L("有服务器的话，可以自己搭一个，一直免费", "Host it yourself if you have a server. Always free")) },
        };
        list.Children.Add(SyncMarketRow(
            new SyncMarketTile(_palette, isOfficial: false).Element, texts,
            part.Nested(() => _syncMarketDraft?.Choice == MarketChoice.Own ? null : true,
                row => SyncMarketButton(row, L("设置…", "Set Up…"), accent: false, () => EditSyncMarket(MarketChoice.Own)))));
        list.Children.Add(BuildSyncMarketForm(part, MarketChoice.Own));
        return list;
    }

    /// <summary>正在用的集市。状态一直在变，所以原地更新。</summary>
    private Grid BuildSyncMarket(SyncPart part, MarketChoice current)
    {
        var tile = new SyncMarketTile(_palette, current == MarketChoice.Official);
        var (name, summary) = (SyncMarketName(""), SyncDetail(""));
        var shares = part.Nested(() => IsSyncOn && _sync.Status.Relay is { State: SyncRelayState.Online, Usage: { } usage } ? usage : null, _ => BuildSyncShares(_sync.Status.Relay.Usage!));
        part.OnRefresh(() =>
        {
            var status = _sync.Status;
            name.Text = SyncMarket.NameOf(status.Relay);
            summary.Text = SyncMarket.Summary(status.Relay, IsSyncOn, status.HasNetwork, status.Devices.Count(device => device.Connection == SyncConnection.Relay));
            tile.Update(!IsSyncOn || !status.HasNetwork ? SyncDeviceLight.Off : status.Relay.State switch
            {
                SyncRelayState.Online when status.Relay.Exhaustion is null => SyncDeviceLight.On,
                SyncRelayState.Online or SyncRelayState.Off or SyncRelayState.Connecting => SyncDeviceLight.Waiting,
                _ => SyncDeviceLight.Off,
            });
        });
        var actions = part.Nested(
            () => _syncMarketDraft?.Choice == current ? null : (SyncMarket.ChangeTitle(_sync.Status.Relay), _sync.Status.Relay.State == SyncRelayState.Expired),
            row =>
            {
                var leave = SyncMarketButton(row, L("停用…", "Turn Off…"), accent: false, ConfirmLeavingMarket);
                return SyncMarket.ChangeTitle(_sync.Status.Relay) is not { } change ? leave
                    : Buttons(SyncMarketButton(row, change, accent: _sync.Status.Relay.State == SyncRelayState.Expired, () => EditSyncMarket(current)), leave);
            });
        return SyncMarketRow(tile.Element, new StackPanel { Spacing = 3, Children = { name, summary, shares } }, actions);
    }

    private Button SyncMarketButton(SyncPart part, string title, bool accent, Action action)
    {
        var button = ActionButton(title, accent, action);
        part.OnRefresh(() => button.IsEnabled = IsSyncOn && !_syncMarketIsAsking);
        return button;
    }

    /// <summary>要等服务器回话的按钮。等的时候转圈，宽度不变。</summary>
    /// <param name="fields">填完整了才能点。</param>
    private Grid SyncAskButton(SyncPart part, string title, Action action, SyncMarketFields? fields = null)
    {
        var button = ActionButton(title, accent: true, action);
        var (label, spinner) = ((UIElement)button.Content, SyncSpinner());
        spinner.HorizontalAlignment = HorizontalAlignment.Center;
        void Update()
        {
            button.IsEnabled = IsSyncOn && !_syncMarketIsAsking && fields?.IsComplete != false;
            label.Opacity = _syncMarketIsAsking ? 0 : 1;
            spinner.IsActive = _syncMarketIsAsking;
            spinner.Visibility = _syncMarketIsAsking ? Visibility.Visible : Visibility.Collapsed;
        }
        part.OnRefresh(Update);
        if (fields is not null) fields.Changed += Update;
        return new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { button, spinner } };
    }

    private static Grid SyncMarketRow(FrameworkElement tile, FrameworkElement texts, FrameworkElement action)
    {
        var line = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 12, 16, 12) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        texts.VerticalAlignment = action.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(action, 2);
        line.Children.Add(tile);
        line.Children.Add(texts);
        line.Children.Add(action);
        return line;
    }

    private TextBlock SyncMarketName(string text)
    {
        var name = Label(text, 13, _palette.TextPrimary, FontWeights.Medium);
        name.TextWrapping = TextWrapping.Wrap;
        return name;
    }

    /// <summary>今天和这个月的流量用了多少。服务器没有设上限就不显示。</summary>
    private StackPanel BuildSyncShares(SyncRelayUsage usage)
    {
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 5, 0, 0) };
        if (usage.DayLimit > 0) list.Children.Add(Share(L("今日流量", "Data today"), usage.Day, usage.DayLimit));
        if (usage.MonthLimit > 0) list.Children.Add(Share(L("本月流量", "Data this month"), usage.Month, usage.MonthLimit));
        if (list.Children.Count == 0) list.Visibility = Visibility.Collapsed;
        return list;

        Grid Share(string title, long used, long limit)
        {
            var bar = new ProgressBar
            {
                Maximum = 1, Value = Math.Min(1, used / (double)limit), VerticalAlignment = VerticalAlignment.Center,
                Foreground = Palette.Brush(used >= limit ? _palette.Warning : _palette.Accent), Background = Palette.Brush(_palette.BgHighlight),
            };
            AutomationProperties.SetName(bar, title);
            var amount = SyncDetail(SyncMarket.Share(used, limit));
            amount.TextWrapping = TextWrapping.NoWrap;
            var line = new Grid { ColumnSpacing = 10 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(amount, 2);
            line.Children.Add(SyncDetail(title));
            line.Children.Add(bar);
            line.Children.Add(amount);
            return line;
        }
    }

    private async void EditSyncMarket(MarketChoice choice)
    {
        try
        {
            var relay = _sync.Status.Relay;
            var isCurrent = relay.Address.Length > 0 && SyncMarket.IsOfficial(relay.Address) == (choice == MarketChoice.Official);
            var settings = isCurrent ? await _sync.RelaySettingsAsync() : null;
            // 官方的只在码不对时留着，好让人改；续费要填的是新的。刚复制了一个就直接用它。
            var code = choice == MarketChoice.Own || SyncMarket.IsRefused(relay) && relay.State != SyncRelayState.Expired ? settings?.Code : null;
            if (choice == MarketChoice.Official) code = SyncMarket.CodeIn(await _sync.CopiedTextAsync()) ?? code;
            if (_closed || _renderSync is null) return;
            ShowSyncMarketEditor((choice, choice == MarketChoice.Own ? settings?.Address ?? "" : "", code ?? ""));
        }
        catch (Exception error) { Log.Error("读取集市设置失败", error); }
    }

    private void ShowSyncMarketEditor((MarketChoice, string, string)? draft)
    {
        (_syncMarketDraft, _syncMarketError) = (draft, null);
        _renderSync?.Invoke();
    }

    /// <summary>先问过服务器，它说行才算数。</summary>
    private async void AskSyncMarket(bool isOfficial, Func<Task<SyncRelayState?>> question)
    {
        if (_syncMarketIsAsking) return;
        (_syncMarketIsAsking, _syncMarketError) = (true, null);
        _renderSync?.Invoke();
        try
        {
            var problem = await question();
            // 已经离开这一页的话，不用再说了。
            if (problem is null || _renderSync is null) _syncMarketDraft = null;
            else _syncMarketError = SyncMarket.Refuse(problem.Value, isOfficial);
        }
        catch (Exception error) { Log.Error("设置集市失败", error); }
        _syncMarketIsAsking = false;
        if (!_closed) _renderSync?.Invoke();
    }

    private void ConfirmLeavingMarket() => ConfirmIrreversible(
        L($"停用「{SyncMarket.NameOf(_sync.Status.Relay)}」？", $"Turn off “{SyncMarket.NameOf(_sync.Status.Relay)}”?"),
        L("所有设备都会停用。之后要连同一个 Wi-Fi，或者用 Tailscale 才能同步。",
            "It turns off on all your devices. After that, they only sync on the same network or through Tailscale."),
        L("停用", "Turn Off"),
        async () =>
        {
            try { await _sync.LeaveRelayAsync(); }
            catch (Exception error) { Log.Error("停用集市失败", error); }
        });

    /// <summary>写在它那一行的下面。没有在填时，只说刚才为什么没成。</summary>
    private StackPanel BuildSyncMarketForm(SyncPart part, MarketChoice choice) => part.Nested(
        () => _syncMarketDraft is { } draft ? draft.Choice == choice ? draft : null : choice != MarketChoice.Own ? _syncMarketError : null,
        form =>
        {
            var error = SyncErrorText();
            error.Margin = new Thickness(0);
            form.OnRefresh(() => ShowSyncError(error, _syncMarketError));
            var content = new StackPanel { Spacing = 10, Margin = new Thickness(66, 0, 16, 14) };
            if (_syncMarketDraft is not { } draft)
            {
                content.Children.Add(error);
                return content;
            }
            var fields = new SyncMarketFields(draft.Address, draft.Code);
            fields.Show(choice);
            void Save()
            {
                if (_syncMarketIsAsking || !fields.IsComplete) return;
                if (fields.Settings is { } chosen)
                {
                    AskSyncMarket(choice == MarketChoice.Official, () => _sync.UseRelayAsync(chosen.Address, chosen.Code));
                    return;
                }
                _syncMarketError = SyncMarketFields.InvalidAddress;
                _renderSync?.Invoke();
            }
            foreach (var input in fields.Inputs)
            {
                OnEnter(input, Save);
                form.OnRefresh(() => input.IsEnabled = !_syncMarketIsAsking);
            }
            FrameworkElement help = new Border();
            if (choice == MarketChoice.Own) help = SyncMarketLink(L("搭建方法", "How to Set It Up"), SyncMarket.HostingPage);
            else if (SyncMarket.ShopPage is { } shop) help = SyncMarketLink(L("购买开通码", "Buy a Code"), shop);
            help.HorizontalAlignment = HorizontalAlignment.Left;
            content.Children.Add(fields.Element);
            content.Children.Add(error);
            content.Children.Add(SyncLine(help, Buttons(
                SyncMarketButton(form, L("取消", "Cancel"), accent: false, () => ShowSyncMarketEditor(null)),
                SyncAskButton(form, choice == MarketChoice.Own ? L("保存", "Save") : L("开通", "Activate"), Save, fields))));
            return content;
        });

    /// <summary>地址和邀请码，加入同步时和设置里用的是同一组输入框。官方集市只要填开通码。</summary>
    private sealed class SyncMarketFields
    {
        private readonly TextBox _address;
        private readonly TextBox _code;
        private MarketChoice _choice;

        public SyncMarketFields(string address, string code)
        {
            _address = new TextBox { Text = address, PlaceholderText = L("地址，例如 relay.example.com", "Address, e.g. relay.example.com") };
            AutomationProperties.SetName(_address, L("服务器地址", "Server address"));
            _code = new TextBox { Text = code, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
            Element = new Grid { ColumnSpacing = 8 };
            Element.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Element.Children.Add(_address);
            Element.Children.Add(_code);
            foreach (var input in Inputs) input.TextChanged += (_, _) => Changed?.Invoke();
        }

        public Grid Element { get; }
        public IReadOnlyList<TextBox> Inputs => [_address, _code];
        public event Action? Changed;

        public bool IsComplete => _choice switch
        {
            MarketChoice.Official => _code.Text.Trim().Length > 0,
            MarketChoice.Own => _address.Text.Trim().Length > 0,
            _ => false,
        };

        public void Show(MarketChoice choice)
        {
            _choice = choice;
            Element.Visibility = choice == MarketChoice.None ? Visibility.Collapsed : Visibility.Visible;
            _address.Visibility = choice == MarketChoice.Own ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumn(_code, choice == MarketChoice.Own ? 1 : 0);
            _code.Width = choice == MarketChoice.Own ? SettingsLayout.StandardSlot : double.NaN;
            _code.PlaceholderText = choice == MarketChoice.Own ? L("邀请码", "Invite code") : L("开通码", "Activation code");
            AutomationProperties.SetName(_code, _code.PlaceholderText);
            Changed?.Invoke();
        }

        /// <summary>地址不对时是 null。</summary>
        public (string Address, string Code)? Settings
        {
            get
            {
                var address = _choice == MarketChoice.Official ? SyncMarket.OfficialAddress : SyncRelayAddress.Parse(_address.Text)?.Text;
                return address is null ? null : (address, _code.Text.Trim());
            }
        }

        public static string InvalidAddress =>
            L("服务器地址不对，要以 https 开头。家里的服务器可以用 http。", "Invalid server address. Use an https address; http is only allowed on your own network.");
    }

    /// <summary>给不在同一 Wi-Fi 的电脑一个连接码，在那边输入就能加入。</summary>
    private StackPanel BuildSyncInvite(SyncPart part) => part.Nested(
        () => _sync.Status.Invite is { } open ? open.Invite : _sync.Status.Relay.State == SyncRelayState.Online ? true : _sync.Status.Relay.Address.Length == 0 ? false : null,
        _ =>
        {
            if (_sync.Status.Invite?.Invite is not { } invite)
            {
                return _sync.Status.Relay.State != SyncRelayState.Online
                    ? SyncText(L("不在同一 Wi-Fi 的话，先设置好下面的「不在同一 Wi-Fi 也能同步」。", "On another network? First set up “Sync Across Different Networks” below."))
                    : SyncLine(
                        SyncText(L("不在同一 Wi-Fi？用连接码添加，不用两台都在手边。", "On another network? Use a connection code. You don't need both computers at hand.")),
                        ActionButton(L("生成连接码", "Get a Code"), accent: false, _sync.CreateInvite));
            }
            var text = invite.Text(SyncMarket.OfficialAddress);
            var code = Label(text, 20, _palette.TextPrimary, FontWeights.SemiBold);
            code.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            code.TextWrapping = TextWrapping.Wrap;
            code.IsTextSelectionEnabled = true;
            AutomationProperties.SetName(code, L("连接码", "Connection Code"));
            Button copy = null!;
            copy = ActionButton(L("复制", "Copy"), accent: true, async () =>
            {
                try
                {
                    if (!_sync.CopySecret(text)) return;
                    SetButtonText(copy, L("已复制", "Copied"));
                    await Task.Delay(1500);
                    if (!_closed) SetButtonText(copy, L("复制", "Copy"));
                }
                catch (Exception error) { Log.Error("复制连接码失败", error); }
            });
            return new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    SyncLine(code, copy),
                    SyncText(L("在另一台电脑上点「加入已有的设备」，输入这个连接码。24 小时内有效，只能用一次，别发给其他人。",
                        "On the other computer, click Join Existing Devices and enter this code. It works once within 24 hours. Don't share it with anyone else.")),
                },
            };
        });

    /// <summary>新设备经过中继加入时，要先在已有的设备上核对数字、点同意。</summary>
    private StackPanel BuildSyncApprovals()
    {
        var list = new StackPanel { Spacing = 20 };
        foreach (var request in _sync.Status.JoinRequests)
        {
            list.Children.Add(SyncDigitsGroup(
                L("有新设备想加入同步", "A New Device Wants to Join"), request.Digits,
                L($"「{request.Name}」上也是这个数字吗？不是你在操作的话，请拒绝。", $"Does “{request.Name}” show the same number? If this isn't you, decline."),
                Buttons(
                    ActionButton(L("拒绝", "Decline"), accent: false, () => _sync.Answer(request, approves: false)),
                    ActionButton(L("数字一样，同意", "They Match, Allow"), accent: true, () => _sync.Answer(request, approves: true)))));
        }
        if (_sync.Status.JoinWaits.Count > 0)
        {
            var wait = _sync.Status.JoinWaits[0];
            list.Children.Add(SyncDigitsGroup(
                L("等待同意", "Waiting for Approval"), wait.Digits,
                L($"请在「{wait.Name}」上打开「设置 › 同步」，核对数字后点「同意」。", $"On “{wait.Name}”, open Settings › Sync, compare the numbers, then allow this computer."),
                Buttons(SyncSpinner())));
        }
        return list;
    }
}
