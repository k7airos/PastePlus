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

/// <summary>「同步」页里的集市（中继服务器）：开通、三环的小卡片，以及新设备经过它加入时的核对（mac SettingsPanelView+SyncRelay.swift）。</summary>
public sealed partial class SettingsWindow
{
    private enum MarketChoice { None, Official, Own }

    /// <summary>正在填哪个集市，以及打开编辑那一刻的地址和码；没有在填时为 null。</summary>
    private (MarketChoice Choice, string Address, string Code)? _syncMarketDraft;
    /// <summary>刚才那一次为什么没成。</summary>
    private string? _syncMarketError;
    /// <summary>正在问服务器行不行。</summary>
    private bool _syncMarketIsAsking;

    /// <summary>开通用的按钮和输入框。平时只有一两个按钮，点「输入开通码」才展开。</summary>
    /// <param name="isRenewing">已经在用，这次是续费或者换码。</param>
    private StackPanel BuildSyncMarketJoin(SyncPart part, bool isRenewing = false)
    {
        var error = SyncErrorText();
        error.Margin = new Thickness(0);
        part.OnRefresh(() => ShowSyncError(error, _syncMarketError));
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                part.Nested(
                    () => _syncMarketDraft is { } draft ? draft : (_sync.Status.Relay.IsPaused, _sync.Status.Relay.HasTried),
                    form => _syncMarketDraft is { } draft ? BuildSyncMarketForm(form, draft) : BuildSyncMarketChoices(form, isRenewing)),
                error,
            },
        };
    }

    private StackPanel BuildSyncMarketChoices(SyncPart part, bool isRenewing)
    {
        var relay = _sync.Status.Relay;
        var enter = SyncMarketButton(part, L("输入开通码", "Enter Code"), accent: relay.HasTried && !relay.IsPaused || isRenewing, () => EditSyncMarket(MarketChoice.Official));
        if (relay.IsPaused) return Buttons(SyncAskButton(part, L("重新开启", "Turn Back On"), () => AskSyncMarket(isOfficial: true, _sync.ResumeRelayAsync)), enter);
        return relay.HasTried || isRenewing ? Buttons(enter)
            : Buttons(SyncAskButton(part, L("免费试用", "Free Trial"), () => AskSyncMarket(isOfficial: true, _sync.StartTrialAsync)), enter);
    }

    private StackPanel BuildSyncMarketForm(SyncPart form, (MarketChoice Choice, string Address, string Code) draft)
    {
        var fields = new SyncMarketFields(draft.Address, draft.Code);
        fields.Show(draft.Choice);
        void Save()
        {
            if (_syncMarketIsAsking || !fields.IsComplete) return;
            if (fields.Settings is { } chosen)
            {
                AskSyncMarket(draft.Choice == MarketChoice.Official, () => _sync.UseRelayAsync(chosen.Address, chosen.Code));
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
        if (draft.Choice == MarketChoice.Own) help = SyncMarketLink(L("搭建方法", "How to Set It Up"), SyncMarket.HostingPage);
        else if (SyncMarket.ShopPage is { } shop) help = SyncMarketLink(L("去购买", "Buy a Code"), shop);
        help.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                fields.Element,
                SyncLine(help, Buttons(
                    SyncMarketButton(form, L("取消", "Cancel"), accent: false, () => ShowSyncMarketEditor(null)),
                    SyncAskButton(form, L("开通", "Activate"), Save, fields))),
            },
        };
    }

    /// <summary>点开早早集市看到的小卡片：三环各是多少，续费和停用也在这里。</summary>
    private Flyout BuildSyncMarketDetail()
    {
        var flyout = SyncFlyout();
        var part = new SyncPart(() => (_sync.Status.Relay, _syncMarketDraft is null), detail => BuildSyncMarketDetail(detail, flyout));
        var panel = new Border { Width = 244, RequestedTheme = _palette.ElementTheme, Child = part.Host };
        ApplySystemControlTheme(panel, _palette);
        flyout.Content = panel;
        _renderSyncDetail = () =>
        {
            // 别的电脑上停用了。
            if (_sync.Status.Relay.Address.Length == 0) flyout.Hide(); else part.Render();
        };
        flyout.Closed += (_, _) =>
        {
            _renderSyncDetail = null;
            ShowSyncMarketEditor(null);
        };
        part.Render();
        return flyout;
    }

    private StackPanel BuildSyncMarketDetail(SyncPart part, Flyout flyout)
    {
        var relay = _sync.Status.Relay;
        var isOfficial = SyncMarket.IsOfficial(relay.Address);
        var name = Label(SyncMarket.NameOf(relay), 13, _palette.TextPrimary, FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var content = new StackPanel { Spacing = 12, Children = { relay.Plan?.IsTrial == true ? SyncLine(name, SyncDetail(L("试用中", "Trial"))) : name } };
        // 一切正常时什么也不说。
        var note = SyncMarket.HasFailed(relay) ? SyncMarket.Explain(relay.State, isOfficial)
            : relay.Exhaustion is { } exhaustion ? SyncMarket.Explain(exhaustion)
            : isOfficial ? null : relay.Address.Replace("https://", "", StringComparison.Ordinal);
        if (note is not null) content.Children.Add(SyncDetail(note));

        var gauges = new StackPanel { Spacing = 8 };
        foreach (var gauge in SyncMarket.Gauges(relay))
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(gauge.IsLow ? _palette.Warning : Palette.GroupColor(gauge.Color)) };
            gauges.Children.Add(SyncLine(SyncIconAndText(dot, Label(gauge.Title, 13, _palette.TextSecondary)), Label(gauge.Text, 13, _palette.TextPrimary)));
        }
        if (gauges.Children.Count > 0) content.Children.Add(gauges);

        if (_syncMarketDraft is not null)
        {
            content.Children.Add(BuildSyncMarketJoin(part, isRenewing: true));
            return content;
        }
        var leave = PlainButton(_palette, Label(L("停用", "Turn Off"), 12, _palette.TextMuted, FontWeights.Medium));
        leave.VerticalAlignment = VerticalAlignment.Center;
        leave.Click += (_, _) =>
        {
            flyout.Hide();
            DispatcherQueue.TryEnqueue(ConfirmLeavingMarket);
        };
        var change = !isOfficial ? L("更改…", "Change…")
            : relay.Plan is { } plan ? plan.IsTrial ? L("开通", "Get a Plan") : L("续费", "Renew")
            : SyncMarket.HasFailed(relay) ? L("输入开通码", "Enter Code") : null;
        var actions = new Grid { Children = { leave } };
        if (change is not null)
        {
            var button = SyncMarketButton(part, change, accent: isOfficial, () => EditSyncMarket(isOfficial ? MarketChoice.Official : MarketChoice.Own));
            button.HorizontalAlignment = HorizontalAlignment.Right;
            actions.Children.Add(button);
        }
        content.Children.Add(actions);
        return content;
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

    private async void EditSyncMarket(MarketChoice choice)
    {
        try
        {
            var relay = _sync.Status.Relay;
            var isCurrent = relay.Address.Length > 0 && SyncMarket.IsOfficial(relay.Address) == (choice == MarketChoice.Official);
            var settings = isCurrent ? await _sync.RelaySettingsAsync() : null;
            // 刚复制了一个开通码就直接用它。
            var code = choice == MarketChoice.Own ? settings?.Code : SyncMarket.CodeIn(await _sync.CopiedTextAsync());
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

    /// <summary>刷新正开着的早早集市小卡片，没有打开时为 null。</summary>
    private Action? _renderSyncDetail;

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
