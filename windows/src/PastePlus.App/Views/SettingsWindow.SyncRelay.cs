using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Sync;
using Windows.Foundation;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>「同步」页里的集市（中继服务器）：开通、上网卡的小卡片，以及新设备经过它加入时的核对（mac SettingsPanelView+SyncRelay.swift）。</summary>
public sealed partial class SettingsWindow
{
    private enum MarketChoice { None, Official, Own }

    /// <summary>正在填哪个集市，以及打开编辑那一刻的地址和码。</summary>
    /// <param name="AsksPurpose">已经在用一张买来的卡，要问新填的这一张是给它续费，还是换掉它。</param>
    private sealed record MarketDraft(MarketChoice Choice, string Address, string Code, bool AsksPurpose);

    /// <summary>没有在填时为 null。</summary>
    private MarketDraft? _syncMarketDraft;
    /// <summary>续费会把两张卡并成一张，以后分不开，所以要用户选了才算。</summary>
    private bool _syncMarketRenews;
    /// <summary>刚才那一次为什么没成。</summary>
    private string? _syncMarketError;
    /// <summary>正在问服务器行不行。</summary>
    private bool _syncMarketIsAsking;

    /// <summary>开通用的按钮和输入框。平时只有一两个按钮，点「我有上网卡」才展开。</summary>
    /// <param name="isRenewing">已经在用，这次是续费或者换码。</param>
    /// <param name="takesOwnServer">别处正在填自己的服务器时，这里不跟着变，免得同一份表单出现两次。</param>
    private StackPanel BuildSyncMarketJoin(SyncPart part, bool isRenewing = false, bool takesOwnServer = true)
    {
        MarketDraft? Draft() => _syncMarketDraft is { } draft && (takesOwnServer || draft.Choice != MarketChoice.Own) ? draft : null;
        var error = SyncErrorText();
        error.Margin = new Thickness(0);
        part.OnRefresh(() => ShowSyncError(error, takesOwnServer || _syncMarketDraft?.Choice != MarketChoice.Own ? _syncMarketError : null));
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                part.Nested(
                    () => Draft() is { } draft ? draft : (_sync.Status.Relay.IsPaused, _sync.Status.Relay.HasTried),
                    form => Draft() is { } draft ? BuildSyncMarketForm(form, draft) : BuildSyncMarketChoices(form, isRenewing)),
                error,
            },
        };
    }

    private StackPanel BuildSyncMarketChoices(SyncPart part, bool isRenewing)
    {
        var relay = _sync.Status.Relay;
        var enter = SyncMarketButton(part, isRenewing ? L("输入卡号", "Enter Pass") : L("我有上网卡", "I Have a Pass"), accent: relay.HasTried && !relay.IsPaused || isRenewing, () => EditSyncMarket(MarketChoice.Official));
        if (relay.IsPaused) return Buttons(SyncAskButton(part, L("重新开启", "Turn Back On"), () => AskSyncMarket(isOfficial: true, _sync.ResumeRelayAsync)), enter);
        return relay.HasTried || isRenewing ? Buttons(enter)
            : Buttons(SyncAskButton(part, L("免费试用", "Free Trial"), () => AskSyncMarket(isOfficial: true, _sync.StartTrialAsync, printsTicket: true)), enter);
    }

    /// <summary>回车就保存，等服务器回话时不能改。返回的是保存。</summary>
    private Action BindSyncMarketFields(SyncPart part, SyncMarketFields fields, MarketChoice choice)
    {
        foreach (var input in fields.Inputs)
        {
            OnEnter(input, Save);
            part.OnRefresh(() => input.IsEnabled = !_syncMarketIsAsking);
        }
        return Save;

        void Save()
        {
            if (_syncMarketIsAsking || !fields.IsComplete) return;
            if (fields.Settings is { } chosen)
            {
                var isRenewal = _syncMarketRenews;
                void Start() => AskSyncMarket(choice == MarketChoice.Official, () => _sync.UseRelayAsync(chosen.Address, chosen.Code, isRenewal), printsTicket: choice == MarketChoice.Official);
                if (choice == MarketChoice.Own && SyncMarket.IsOfficial(_sync.Status.Relay.Address)) ConfirmOwnServer(Start); else Start();
                return;
            }
            _syncMarketError = SyncMarketFields.InvalidAddress;
            _renderSync?.Invoke();
        }
    }

    private StackPanel BuildSyncMarketForm(SyncPart form, MarketDraft draft)
    {
        var fields = new SyncMarketFields(draft.Address, draft.Code);
        fields.Show(draft.Choice);
        var save = BindSyncMarketFields(form, fields, draft.Choice);
        FrameworkElement help = new Border();
        if (draft.Choice == MarketChoice.Own) help = SyncMarketLink(L("搭建方法", "How to Set It Up"), SyncMarket.HostingPage);
        else if (SyncMarket.ShopPage is { } shop) help = SyncMarketLink(L("买上网卡", "Buy a Pass"), shop);
        help.HorizontalAlignment = HorizontalAlignment.Left;
        var content = new StackPanel { Spacing = 10 };
        var promise = SyncDetail("");
        if (draft.AsksPurpose) content.Children.Add(BuildSyncMarketPurpose(form, promise));
        content.Children.Add(fields.Element);
        if (draft.Choice == MarketChoice.Official)
        {
            promise.Text = SyncMarketPromise(draft);
            content.Children.Add(promise);
        }
        content.Children.Add(SyncLine(help, Buttons(
            SyncMarketButton(form, L("取消", "Cancel"), accent: false, () => ShowSyncMarketEditor(null)),
            SyncAskButton(form, SyncMarketAction(draft.Choice), save, fields))));
        return content;
    }

    private string SyncMarketAction(MarketChoice choice) =>
        choice != MarketChoice.Own || _sync.Status.Relay.Address.Length == 0 ? L("开通", "Activate")
            : SyncMarket.IsOfficial(_sync.Status.Relay.Address) ? L("切换", "Switch") : L("保存", "Save");

    /// <summary>点开早早集市看到的小卡片：谁在用这张卡、流量和期限各剩多少，续费和停用也在这里。</summary>
    /// <remarks>填卡号时在原地换成另一页，不比原来矮，底下的按钮留在同一个地方。</remarks>
    private Flyout BuildSyncMarketDetail()
    {
        // 点开看到的是它自己的样子，不接着填别处的表单。
        if (_syncMarketDraft?.Choice == MarketChoice.Own && SyncMarket.IsOfficial(_sync.Status.Relay.Address)) ShowSyncMarketEditor(null);
        var flyout = SyncFlyout();
        var height = 0.0;
        var part = new SyncPart(() => _syncMarketDraft is { } draft ? draft : _sync.Status.Relay, detail =>
        {
            if (_syncMarketDraft is { } draft) return BuildSyncMarketEntry(detail, draft, height);
            var overview = BuildSyncMarketOverview(detail, flyout);
            overview.SizeChanged += (_, args) => height = args.NewSize.Height;
            return overview;
        });
        var panel = new Border { Width = 252, RequestedTheme = _palette.ElementTheme, Child = part.Host };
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

    private StackPanel BuildSyncMarketOverview(SyncPart part, Flyout flyout)
    {
        var relay = _sync.Status.Relay;
        var isOfficial = SyncMarket.IsOfficial(relay.Address);
        // 买来的才能分给别人。
        var isShareable = isOfficial && relay.State == SyncRelayState.Online && relay.Plan?.IsTrial != true;
        var content = new StackPanel { Spacing = 12, Children = { BuildSyncTicket(relay, isOfficial, out var free) } };
        if (SyncMarket.Seats(relay) is { } seats)
        {
            var count = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Label(seats.Text, 13, _palette.TextPrimary) } };
            if (seats.Others > 0 && seats.Mine.Count > 0) count.Children.Add(Label(L($"{seats.Others} 台是别人的", $"{seats.Others} not yours"), 13, _palette.TextMuted));
            content.Children.Add(isShareable ? SyncLine(count, BuildSyncPassCopy(free)) : count);
        }

        var leave = ActionButton(L("停用", "Turn Off"), accent: false, () =>
        {
            flyout.Hide();
            DispatcherQueue.TryEnqueue(ConfirmLeavingMarket);
        });
        content.Children.Add(SyncMarketChange() is { } change
            ? SyncButtonPair(leave, SyncMarketButton(part, change, accent: false, () => EditSyncMarket(isOfficial ? MarketChoice.Official : MarketChoice.Own)))
            : SyncButtonPair(leave));
        return content;
    }

    private string? SyncMarketChange()
    {
        var relay = _sync.Status.Relay;
        return !SyncMarket.IsOfficial(relay.Address) ? L("更改…", "Change…")
            : relay.Plan is { } plan ? plan.IsTrial ? L("用上网卡", "Use a Pass") : L("续费", "Renew")
            : SyncMarket.HasFailed(relay) ? L("输入卡号", "Enter Pass") : null;
    }

    /// <summary>小卡片里填卡号的那一页。</summary>
    private Grid BuildSyncMarketEntry(SyncPart part, MarketDraft draft, double height)
    {
        var isOfficial = draft.Choice == MarketChoice.Official;
        var fields = new SyncMarketFields(draft.Address, draft.Code, isStacked: true);
        fields.Show(draft.Choice);
        var save = BindSyncMarketFields(part, fields, draft.Choice);
        var hint = SyncDetail(SyncMarketPromise(draft));
        FrameworkElement title = draft.AsksPurpose ? BuildSyncMarketPurpose(part, hint)
            : Label(isOfficial ? SyncMarketChange() ?? L("输入卡号", "Enter Pass") : L("更改服务器", "Change Server"), 13, _palette.TextPrimary, FontWeights.SemiBold);
        var link = !isOfficial ? SyncTextLink(L("搭建方法", "How to Set It Up"), () => ExternalLinks.Open(new Uri(SyncMarket.HostingPage)))
            : SyncMarket.ShopPage is { } shop ? SyncTextLink(L("买上网卡", "Buy a Pass"), () => ExternalLinks.Open(new Uri(shop))) : null;
        var error = SyncErrorText();
        error.Margin = new Thickness(0);
        part.OnRefresh(() =>
        {
            ShowSyncError(error, _syncMarketError);
            hint.Visibility = isOfficial && _syncMarketError is null ? Visibility.Visible : Visibility.Collapsed;
        });
        var buttons = SyncButtonPair(
            SyncMarketButton(part, L("取消", "Cancel"), accent: false, () => ShowSyncMarketEditor(null)),
            SyncAskButton(part, isOfficial ? L("开通", "Activate") : L("保存", "Save"), save, fields));
        Grid.SetRow(buttons, 1);
        return new Grid
        {
            MinHeight = height, RowSpacing = 12,
            RowDefinitions = { new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }, new RowDefinition { Height = GridLength.Auto } },
            Children =
            {
                new StackPanel { Spacing = 12, Children = { link is null ? title : SyncLine(title, link), fields.Element, new StackPanel { Children = { hint, error } } } },
                buttons,
            },
        };
    }

    /// <summary>新填的这一张是给现在这张续费，还是换掉它。选了以后，下面的说明跟着变。</summary>
    private Border BuildSyncMarketPurpose(SyncPart part, TextBlock promise)
    {
        var picker = Segmented([L("续费", "Renew"), L("换一张", "Switch")], _syncMarketRenews ? 0 : 1, index =>
        {
            _syncMarketRenews = index == 0;
            promise.Text = SyncMarket.Promise(_syncMarketRenews, plan: null);
        });
        picker.HorizontalAlignment = HorizontalAlignment.Left;
        part.OnRefresh(() => picker.IsHitTestVisible = !_syncMarketIsAsking);
        return picker;
    }

    private string SyncMarketPromise(MarketDraft draft) => SyncMarket.Promise(draft.AsksPurpose ? _syncMarketRenews : null, _sync.Status.Relay.Plan);

    /// <summary>底下的按钮一样宽，占满一行。</summary>
    private static Grid SyncButtonPair(params FrameworkElement[] buttons)
    {
        var row = new Grid { ColumnSpacing = 8 };
        foreach (var (index, button) in buttons.Index())
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            // 会转圈的按钮外面多一层。
            if ((button as Button ?? (button as Grid)?.Children.OfType<Button>().FirstOrDefault()) is { } inner)
            {
                (inner.HorizontalAlignment, inner.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Center);
            }
            Grid.SetColumn(button, index);
            row.Children.Add(button);
        }
        return row;
    }

    private Button SyncTextLink(string title, Action action)
    {
        var link = PlainButton(_palette, Label(title, 12, _palette.Accent, FontWeights.Medium));
        link.VerticalAlignment = VerticalAlignment.Center;
        link.Click += (_, _) => action();
        return link;
    }

    /// <summary>刚开通或者续上的，从出票口里打出来；平时就挂在那里。</summary>
    /// <param name="free">下一个空位的撕条，坐满了时为 null。</param>
    private StackPanel BuildSyncTicket(SyncRelayStatus relay, bool isOfficial, out FrameworkElement? free)
    {
        var name = Label(isOfficial ? L($"{SyncMarket.OfficialName}上网卡", $"{SyncMarket.OfficialName} Net Pass") : SyncMarket.NameOf(relay), 15, SyncTicket.Ink, FontWeights.Bold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var heading = new StackPanel { Spacing = 3, Children = { relay.Plan?.IsTrial == true ? SyncLine(name, Label(L("试用", "Trial"), 11, SyncTicket.Faded)) : name } };
        // 一切正常时什么也不说。
        if ((SyncMarket.Trouble(relay) ?? (isOfficial ? null : relay.Address.Replace("https://", "", StringComparison.Ordinal))) is { } note)
        {
            var text = Label(note, 11, SyncTicket.Faded);
            text.TextWrapping = TextWrapping.Wrap;
            heading.Children.Add(text);
        }
        var face = new StackPanel { Spacing = 10, Margin = new Thickness(12, 14, 12, 12), Children = { heading } };
        // 上面小字说是什么，下面大字是还剩多少。
        if (SyncMarket.Gauges(relay) is { Count: > 0 } gauges)
        {
            var figures = new Grid { ColumnSpacing = 8 };
            foreach (var (index, gauge) in gauges.Index())
            {
                figures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var value = Label(gauge.Text, 15, gauge.IsLow ? SyncTicket.Warning : SyncTicket.Ink, FontWeights.SemiBold);
                value.TextTrimming = TextTrimming.CharacterEllipsis;
                var figure = new StackPanel { Spacing = 2, Children = { Label(gauge.Title, 11, SyncTicket.Faded), value } };
                Grid.SetColumn(figure, index);
                figures.Children.Add(figure);
            }
            face.Children.Add(SyncTicket.Cut());
            face.Children.Add(figures);
        }

        var seats = SyncMarket.Seats(relay) is { FitsInRow: true } seating ? seating : null;
        var paper = new StackPanel { Children = { SyncTicket.Piece(face, teeth: seats is null ? 22 : 0, isTop: true, hasNotches: seats is not null) } };
        free = null;
        if (seats is not null) paper.Children.Add(BuildSyncSeats(seats, out free));

        // 只裁掉出票口以上的，撕起来的那条要露在外面。
        var tray = new Grid { Margin = new Thickness(6, -4, 6, 0), Children = { paper } };
        tray.SizeChanged += (_, args) => tray.Clip = new RectangleGeometry { Rect = new Rect(-20, 0, args.NewSize.Width + 40, args.NewSize.Height + 20) };
        if (_syncHasNewTicket)
        {
            // 续费后要重新登录，等它连上了再打。
            if (relay.State == SyncRelayState.Connecting) paper.Opacity = 0;
            else (_syncHasNewTicket, _syncTicketStart) = (false, Environment.TickCount64);
        }
        var elapsed = (Environment.TickCount64 - _syncTicketStart) / 1000.0;
        if (!_syncHasNewTicket && _syncTicketStart > 0 && elapsed < SyncTicket.Seconds && Motion.AnimationsEnabled) SyncTicket.Feed(paper, elapsed);
        var slot = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = Palette.Brush(SyncTicket.Slot) };
        if (_palette.IsDark) (slot.BorderBrush, slot.BorderThickness) = (Palette.Brush(_palette.TextMuted, 0.45), new Thickness(1));
        return new StackPanel { Children = { slot, tray } };
    }

    /// <summary>刚开通或者续上，那张票还没有打印给用户看过。</summary>
    private bool _syncHasNewTicket;
    /// <summary>这张票什么时候开始打的。打到一半状态变了要重建，接着打完。</summary>
    private long _syncTicketStart;

    /// <summary>一条撕条是一个位子：自己的电脑、朋友的、空着的。</summary>
    private Grid BuildSyncSeats(SyncMarket.Seating seats, out FrameworkElement? free)
    {
        const double side = 30;
        var status = _sync.Status;
        var row = new Grid();
        free = null;
        for (var index = 0; index < seats.Limit; index++)
        {
            FrameworkElement seat;
            string name;
            if (index < seats.Mine.Count)
            {
                var device = status.Devices.FirstOrDefault(device => device.Id == seats.Mine[index]);
                var tile = new SyncDeviceTile(_palette, device?.Platform ?? SyncPlatform.Windows, side, animates: false);
                tile.Update(Palette.GroupColor(device?.Color ?? status.DeviceColor), SyncDeviceLight.On);
                (seat, name) = (tile.Element, device?.Name ?? status.DeviceName);
            }
            else if (index < seats.Used)
            {
                var person = Glyph(Icons.Person, 13, SyncTicket.Faded);
                (person.HorizontalAlignment, person.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
                seat = new Border { Width = side, Height = side, CornerRadius = new CornerRadius(side * 0.29), Background = Palette.Brush(SyncTicket.Ink, 0.1), Child = person };
                name = L("别人的电脑", "Someone else's computer");
            }
            else
            {
                var computer = Glyph(Icons.Desktop, 15, SyncTicket.Faded);
                (computer.HorizontalAlignment, computer.VerticalAlignment, computer.Opacity) = (HorizontalAlignment.Center, VerticalAlignment.Center, 0.45);
                seat = new Border { Width = side, Height = side, Background = Palette.Brush(SyncTicket.Paper), Child = computer };
                name = L("空着", "Free");
            }
            ToolTipService.SetToolTip(seat, name);
            AutomationProperties.SetAccessibilityView(seat, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            seat.HorizontalAlignment = HorizontalAlignment.Center;
            var number = Label(L($"{index + 1} 号机", $"Seat {index + 1}"), 11, index < seats.Used ? SyncTicket.Ink : SyncTicket.Faded, FontWeights.Medium);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            var isFirst = index == 0;
            var stub = SyncTicket.Piece(
                new StackPanel { Spacing = 6, Padding = new Thickness(0, 9, 0, 13), Children = { number, seat } },
                teeth: seats.Limit > 4 ? 4 : 6, isTop: false, hasNotches: true, hasLeft: isFirst, hasRight: index == seats.Limit - 1);
            if (!isFirst)
            {
                var cut = SyncTicket.Cut(isVertical: true);
                cut.Margin = new Thickness(0, 0, 0, 5);
                stub.Children.Add(cut);
            }
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(stub, index);
            row.Children.Add(stub);
            if (index == seats.Used) free = stub;
        }
        var line = SyncTicket.Cut();
        line.Margin = new Thickness(6, 0, 6, 0);
        Grid.SetColumnSpan(line, seats.Limit);
        row.Children.Add(line);
        return row;
    }

    /// <summary>把卡号给朋友，就像撕下一条给他。</summary>
    private static void TearSyncSeat(FrameworkElement? seat, bool isTorn)
    {
        if (seat is null || !Motion.AnimationsEnabled) return;
        if (seat.RenderTransform is not CompositeTransform turn)
        {
            seat.RenderTransform = turn = new CompositeTransform();
            seat.RenderTransformOrigin = new Point(0.5, 0);
        }
        Motion.To(turn, "Rotation", isTorn ? 6 : 0, 0.22);
        Motion.To(turn, "TranslateX", isTorn ? 2 : 0, 0.22);
        Motion.To(turn, "TranslateY", isTorn ? 6 : 0, 0.22);
    }

    /// <param name="free">下一个空位，复制以后像要给出去一样翘起来。</param>
    private Button BuildSyncPassCopy(FrameworkElement? free)
    {
        var text = Label(L("复制卡号", "Copy Pass"), 12, _palette.Accent, FontWeights.Medium);
        var button = PlainButton(_palette, text);
        button.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(button, L("发给朋友就能一起用，互相看不到内容", "Send it to a friend to share. You can't see each other's content"));
        button.Click += async (_, _) =>
        {
            try
            {
                if (await _sync.RelaySettingsAsync() is not { Code: { Length: > 0 } code } || !_sync.CopySecret(code)) return;
                text.Text = L("已复制", "Copied");
                TearSyncSeat(free, isTorn: true);
                await Task.Delay(1500);
                if (_closed) return;
                text.Text = L("复制卡号", "Copy Pass");
                TearSyncSeat(free, isTorn: false);
            }
            catch (Exception error) { Log.Error("复制卡号失败", error); }
        };
        return button;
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
            // 刚复制了一个卡号就直接用它。复制的是现在这张的话，是要发给朋友。
            var code = choice == MarketChoice.Own ? settings?.Code : SyncMarket.CodeIn(await _sync.CopiedTextAsync()) is { } copied && copied != settings?.Code ? copied : null;
            if (_closed || _renderSync is null) return;
            var suggestion = isCurrent && choice == MarketChoice.Official ? SyncMarket.SuggestsRenewal(relay) : null;
            _syncMarketRenews = suggestion == true;
            ShowSyncMarketEditor(new MarketDraft(choice, choice == MarketChoice.Own ? settings?.Address ?? "" : "", code ?? "", AsksPurpose: suggestion is not null));
        }
        catch (Exception error) { Log.Error("读取集市设置失败", error); }
    }

    private void ShowSyncMarketEditor(MarketDraft? draft)
    {
        (_syncMarketDraft, _syncMarketError) = (draft, null);
        _renderSync?.Invoke();
    }

    /// <summary>先问过服务器，它说行才算数。</summary>
    private async void AskSyncMarket(bool isOfficial, Func<Task<SyncRelayState?>> question, bool printsTicket = false)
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
            if (problem is null && printsTicket) ShowSyncTicket();
        }
        catch (Exception error) { Log.Error("设置集市失败", error); }
        _syncMarketIsAsking = false;
        if (!_closed) _renderSync?.Invoke();
    }

    /// <summary>打开早早集市的小卡片，不在同步页时为 null。</summary>
    private Action? _openSyncMarket;

    /// <summary>打一张新票。正在添加电脑时不弹出来挡住下一步，图标下面会露出一截票，点开再看。</summary>
    private async void ShowSyncTicket()
    {
        _syncHasNewTicket = true;
        if (_renderSyncDetail is not null || CurrentSyncStep is not null) return;
        // 等图标在线上站好。
        await Task.Delay(600);
        if (!_closed && _syncHasNewTicket && _renderSyncDetail is null && CurrentSyncStep is null) _openSyncMarket?.Invoke();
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

    /// <summary>开着的电脑会自动跟过来；没开的还停在原来那边，要到同一个 Wi-Fi 下才知道。</summary>
    private void ConfirmOwnServer(Action start) => ConfirmIrreversible(
        L("换成自己的服务器？", "Switch to your own server?"),
        L("所有电脑都会跟着换，请先让它们都开着、连着网。", "All your computers switch too, so make sure they're on and online first. ")
            + (_sync.Status.Relay.Plan?.IsTrial == true
                ? L("换走以后，剩下的试用不能再用。", "You won't be able to go back to the free trial.")
                : L("上网卡不会作废，想换回来要重新填卡号，请先存好。", "Your pass stays valid. Save its number first, as you'll need it to switch back.")),
        L("切换", "Switch"),
        start,
        ConfirmationTone.Warning);

    /// <summary>地址和邀请码，加入同步时和设置里用的是同一组输入框。官方集市只要填卡号。</summary>
    private sealed class SyncMarketFields
    {
        private readonly TextBox _address;
        private readonly TextBox _code;
        private readonly bool _isStacked;
        private MarketChoice _choice;

        /// <param name="isStacked">放在窄的地方，两个输入框上下排。</param>
        public SyncMarketFields(string address, string code, bool isStacked = false)
        {
            _isStacked = isStacked;
            _address = new TextBox { Text = address, PlaceholderText = L("地址，例如 relay.example.com", "Address, e.g. relay.example.com") };
            AutomationProperties.SetName(_address, L("服务器地址", "Server address"));
            _code = new TextBox { Text = code, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
            Element = new Grid { ColumnSpacing = isStacked ? 0 : 8, RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto } } };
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
            var isBeside = choice == MarketChoice.Own && !_isStacked;
            Grid.SetColumn(_code, isBeside ? 1 : 0);
            Grid.SetRow(_code, choice == MarketChoice.Own && _isStacked ? 1 : 0);
            // 上面没有地址时，不留行距。
            if (_isStacked) Element.RowSpacing = choice == MarketChoice.Own ? 8 : 0;
            _code.Width = isBeside ? SettingsLayout.StandardSlot : double.NaN;
            _code.PlaceholderText = choice == MarketChoice.Own ? L("邀请码", "Invite code") : L("上网卡卡号", "Net Pass");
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
                L($"「{request.Name}」上也是这个数字吗？不是你在操作的话，请拒绝。同意后，它会和你的全部电脑互相看到，新复制的内容自动同步。", $"Does “{request.Name}” show the same number? If this isn't you, decline. Once allowed, it and all your computers can see each other, and new copies sync automatically."),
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
