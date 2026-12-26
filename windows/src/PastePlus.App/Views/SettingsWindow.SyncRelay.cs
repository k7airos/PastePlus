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

    /// <summary>正在填哪个集市，以及打开编辑那一刻的地址和入场码；没有在填时为 null。</summary>
    private (MarketChoice Choice, string Address, string Code)? _syncMarketDraft;

    private StackPanel BuildSyncRelay(SyncPart part)
    {
        var rows = new List<FrameworkElement>();
        if (_sync.Status.Relay.Address.Length > 0)
        {
            rows.Add(BuildSyncMarket(part));
        }
        else
        {
            if (SyncMarket.OfficialAddress is not null)
            {
                rows.Add(SyncMarketOption(MarketChoice.Official, SyncMarket.OfficialName, L("开箱即用。内测期间需要入场码", "Ready to use. An entry code is needed during the beta"), L("加入…", "Join…")));
            }
            rows.Add(SyncMarketOption(MarketChoice.Own, SyncMarket.OwnName,
                L("自己架一台中继服务器，内容只经过你的机器", "Run your own relay server, so content only passes through your machine"), L("设置…", "Set Up…")));
        }
        var group = Group(
            L("集市 · 中继服务器", "Market · Relay Server"),
            L("两台电脑不在同一个网络时，到集市碰面。内容在你的电脑上加密后才出门，集市打不开；别人看不到你，也看不到你的内容。在一台电脑上加入，其他电脑会自动跟上。",
                "When your computers aren't on the same network, they meet at the market. Content is encrypted before it leaves your computer, so the market can't open it, and nobody else can see you or your content. Join on one computer and the others follow."),
            [.. rows]);
        RegisterSearchTarget("sync_relay", group);
        return group;
    }

    private StackPanel SyncMarketOption(MarketChoice choice, string title, string detail, string action)
    {
        FrameworkElement button = new Border();
        if (_syncMarketDraft?.Choice != choice)
        {
            var open = ActionButton(action, accent: choice == MarketChoice.Official, () => EditSyncMarket(choice));
            open.IsEnabled = IsSyncOn;
            button = open;
        }
        var texts = new StackPanel { Spacing = 3, Children = { SyncMarketName(title), SyncDetail(detail) } };
        return SyncMarketRow(new SyncMarketTile(_palette, choice == MarketChoice.Official).Element, texts, button, _syncMarketDraft?.Choice == choice);
    }

    /// <summary>已经加入的集市。状态一直在变，所以原地更新。</summary>
    private StackPanel BuildSyncMarket(SyncPart part)
    {
        var isOfficial = SyncMarket.IsOfficial(_sync.Status.Relay.Address);
        var tile = new SyncMarketTile(_palette, isOfficial);
        var (name, summary) = (SyncMarketName(""), SyncDetail(""));
        var shares = part.Nested(() => IsSyncOn && _sync.Status.Relay is { State: SyncRelayState.Online, Usage: { } usage } ? usage : null, _ => BuildSyncShares(_sync.Status.Relay.Usage!));
        part.OnRefresh(() =>
        {
            var status = _sync.Status;
            name.Text = SyncMarket.NameOf(status.Relay);
            var state = SyncMarket.Describe(status.Relay, IsSyncOn, status.HasNetwork, status.Devices.Count(device => device.Connection == SyncConnection.Relay));
            summary.Text = isOfficial ? state : $"{state}\n{status.Relay.Address.Replace("https://", "", StringComparison.Ordinal)}";
            tile.Update(!IsSyncOn || !status.HasNetwork ? SyncDeviceLight.Off : status.Relay.State switch
            {
                SyncRelayState.Online when status.Relay.Exhaustion is null => SyncDeviceLight.On,
                SyncRelayState.Online or SyncRelayState.Off or SyncRelayState.Connecting => SyncDeviceLight.Waiting,
                _ => SyncDeviceLight.Off,
            });
        });
        FrameworkElement actions = _syncMarketDraft is not null ? new Border() : part.Nested(() => (IsSyncOn, SyncMarket.IsRefused(_sync.Status.Relay)), _ =>
        {
            var leave = ActionButton(L("离开…", "Leave…"), accent: false, ConfirmLeavingMarket);
            leave.IsEnabled = IsSyncOn;
            // 官方集市的地址改不了，只有入场码出了问题才需要重填。
            if (isOfficial && !SyncMarket.IsRefused(_sync.Status.Relay)) return leave;
            var change = ActionButton(L("更改…", "Change…"), accent: false, () => EditSyncMarket(isOfficial ? MarketChoice.Official : MarketChoice.Own));
            change.IsEnabled = IsSyncOn;
            return Buttons(change, leave);
        });
        return SyncMarketRow(tile.Element, new StackPanel { Spacing = 3, Children = { name, summary, shares } }, actions, _syncMarketDraft is not null);
    }

    private StackPanel SyncMarketRow(FrameworkElement tile, FrameworkElement texts, FrameworkElement action, bool isEditing)
    {
        var line = new Grid { ColumnSpacing = 12 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        texts.VerticalAlignment = action.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(action, 2);
        line.Children.Add(tile);
        line.Children.Add(texts);
        line.Children.Add(action);
        var row = new StackPanel { Spacing = 10, Padding = new Thickness(16, 12, 16, 12), Children = { line } };
        if (isEditing && _syncMarketDraft is { } draft) BuildSyncMarketEditor(row, draft);
        return row;
    }

    private TextBlock SyncMarketName(string text)
    {
        var name = Label(text, 13, _palette.TextPrimary, FontWeights.Medium);
        name.TextWrapping = TextWrapping.Wrap;
        return name;
    }

    /// <summary>今天和这个月的份额用了多少。服务器没有设上限就不显示。</summary>
    private StackPanel BuildSyncShares(SyncRelayUsage usage)
    {
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 5, 0, 0) };
        if (usage.DayLimit > 0) list.Children.Add(Share(L("今天的份额", "Today's share"), usage.Day, usage.DayLimit));
        if (usage.MonthLimit > 0) list.Children.Add(Share(L("本月的份额", "This month's share"), usage.Month, usage.MonthLimit));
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
            var current = _sync.Status.Relay.Address.Length > 0 ? await _sync.RelaySettingsAsync() : null;
            if (_closed) return;
            ShowSyncMarketEditor((choice, choice == MarketChoice.Own ? current?.Address ?? "" : "", current?.Code ?? ""));
        }
        catch (Exception error) { Log.Error("读取集市设置失败", error); }
    }

    private void ShowSyncMarketEditor((MarketChoice, string, string)? draft)
    {
        _syncMarketDraft = draft;
        _renderSync?.Invoke();
    }

    private void ConfirmLeavingMarket() => ConfirmIrreversible(
        L($"离开「{SyncMarket.NameOf(_sync.Status.Relay)}」？", $"Leave “{SyncMarket.NameOf(_sync.Status.Relay)}”?"),
        L("你的所有设备都会一起离开。之后只有在同一个网络里，或者用 Tailscale 等工具时才能同步。",
            "All your devices leave together. After that, they only sync on the same network or through tools like Tailscale."),
        L("离开", "Leave"),
        () => _sync.SetRelay("", ""));

    private void BuildSyncMarketEditor(StackPanel content, (MarketChoice Choice, string Address, string Code) draft)
    {
        var error = SyncErrorText();
        var fields = new SyncMarketFields(draft.Address, draft.Code);
        fields.Show(draft.Choice);
        void Save()
        {
            if (!fields.IsComplete || fields.Parse(error) is not { } chosen) return;
            _sync.SetRelay(chosen.Address, chosen.Code);
            ShowSyncMarketEditor(null);
        }
        var save = ActionButton(_sync.Status.Relay.Address.Length > 0 ? L("保存", "Save") : L("加入", "Join"), accent: true, Save);
        save.IsEnabled = fields.IsComplete;
        fields.Changed += () => save.IsEnabled = fields.IsComplete;
        foreach (var input in fields.Inputs) OnEnter(input, Save);
        content.Children.Add(fields.Element);
        content.Children.Add(error);
        content.Children.Add(SyncLine(new Border(), Buttons(ActionButton(L("取消", "Cancel"), accent: false, () => ShowSyncMarketEditor(null)), save)));
    }

    /// <summary>地址和入场码，加入同步时和设置里用的是同一组输入框。官方集市只要填入场码。</summary>
    private sealed class SyncMarketFields
    {
        private readonly TextBox _address;
        private readonly TextBox _code;
        private MarketChoice _choice;

        public SyncMarketFields(string address, string code)
        {
            _address = new TextBox { Text = address, PlaceholderText = L("地址，例如 relay.example.com", "Address, e.g. relay.example.com") };
            AutomationProperties.SetName(_address, L("集市的地址", "Market address"));
            _code = new TextBox { Text = code, PlaceholderText = L("入场码", "Entry code"), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
            AutomationProperties.SetName(_code, L("入场码", "Entry code"));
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
            Changed?.Invoke();
        }

        /// <summary>地址不对时在 <paramref name="error"/> 里说明并返回 null。</summary>
        public (string Address, string Code)? Parse(TextBlock error)
        {
            var address = _choice == MarketChoice.Official ? SyncMarket.OfficialAddress : SyncRelayAddress.Parse(_address.Text)?.Text;
            ShowSyncError(error, address is null
                ? L("集市地址不对。请填 https 开头的地址，家里的服务器可以用 http。", "Invalid market address. Use an https address; http is only allowed on your own network.")
                : null);
            return address is null ? null : (address, _code.Text.Trim());
        }
    }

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
