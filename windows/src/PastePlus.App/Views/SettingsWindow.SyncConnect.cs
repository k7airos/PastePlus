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

/// <summary>
/// 连接另一台电脑：两台都点同一个按钮，就能看到对方。不在同一个 Wi-Fi 时换成连接码（mac SettingsPanelView+SyncConnect.swift）。
/// </summary>
public sealed partial class SettingsWindow
{
    /// <summary>找了一会儿还没有找到，多半不在同一个网络。</summary>
    private bool _syncIsTakingLong;
    /// <summary>这一步已经要过连接码了，不重复要。</summary>
    private bool _syncInviteIsAsked;
    private string _syncTypedCode = "";

    // ───────────── 就在旁边 ─────────────

    private StackPanel BuildSyncNearby(SyncPart part)
    {
        var instruction = SyncMessage("");
        // 首次监听端口时 Windows 会弹出防火墙询问，mac 没有这一步。
        var firewall = SyncText(L("Windows 问要不要放行 PastePlus 时，点「允许」", "If Windows asks about PastePlus and the firewall, choose Allow"));
        part.OnRefresh(() =>
        {
            instruction.Text = _sync.Nearby.Count == 0
                ? L("在另一台电脑上也打开这一页，点「连接另一台电脑」", "Open this page on the other computer and click Connect Another Computer there too")
                : L("找到了，点一下就连", "Found it. Click to connect");
            firewall.Visibility = _sync.Nearby.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        });
        var other = part.Nested(() => _syncIsTakingLong && _sync.Nearby.Count == 0, _ =>
        {
            var isStuck = _syncIsTakingLong && _sync.Nearby.Count == 0;
            var button = ActionButton(isStuck ? L("没找到？换个方式连接", "Not found? Try another way") : L("不在同一个 Wi-Fi", "On a different network"), accent: isStuck, () => SetSyncStep(SyncStep.Remote));
            button.HorizontalAlignment = HorizontalAlignment.Left;
            return button;
        });
        var content = new StackPanel { Spacing = 14, Children = { new StackPanel { Spacing = 4, Children = { instruction, firewall } }, SyncLine(other, SyncCancelButton()) } };
        RepeatWhileShown(content, TimeSpan.FromSeconds(8), () =>
        {
            if (_syncIsTakingLong) return;
            _syncIsTakingLong = true;
            _renderSync?.Invoke();
        });
        return content;
    }

    private Button SyncCancelButton() => ActionButton(L("取消", "Cancel"), accent: false, StopConnectingSync);

    // ───────────── 不在同一个 Wi-Fi ─────────────

    private enum SyncRemoteState { Offer, Making, Changing }

    private StackPanel BuildSyncRemote(SyncPart part)
    {
        var others = ActionButton(L("其他方式", "Other Ways"), accent: false, () => { });
        var menu = new MenuFlyout();
        var own = new MenuFlyoutItem { Text = L("用自己的服务器…", "Use Your Own Server…") };
        own.Click += (_, _) => EditSyncMarket(MarketChoice.Own);
        var recovery = new MenuFlyoutItem { Text = L("用备用钥匙加入…", "Join with the Spare Key…") };
        recovery.Click += (_, _) =>
        {
            _syncUsesRecoveryCode = true;
            StopConnectingSync();
        };
        menu.Items.Add(own);
        menu.Items.Add(recovery);
        menu.Opening += (_, _) =>
        {
            own.Text = IsUsingOwnServer ? L("更改服务器…", "Change Server…") : L("用自己的服务器…", "Use Your Own Server…");
            recovery.Visibility = IsSyncAlone ? Visibility.Visible : Visibility.Collapsed;
        };
        others.Flyout = menu;
        var back = ActionButton(L("就在旁边", "It's Nearby"), accent: false, () => SetSyncStep(SyncStep.Nearby));
        back.HorizontalAlignment = HorizontalAlignment.Left;
        var footer = SyncLine(back, Buttons(others, SyncCancelButton()));
        // 换服务器的表单自己带着「取消」。
        part.OnRefresh(() => footer.Visibility = RemoteState() is SyncRemoteState.Changing ? Visibility.Collapsed : Visibility.Visible);

        return new StackPanel
        {
            Spacing = 14,
            Children =
            {
                part.Nested(() => IsSyncAlone && RemoteState() is SyncRemoteState.Offer ? true : null, body => BuildSyncCodeEntry(body, dividerAfter: true)),
                part.Nested(RemoteState, body => RemoteState() switch
                {
                    SyncInvite invite => BuildSyncInvite(body, invite),
                    SyncRemoteState.Changing => BuildSyncServerChange(body),
                    SyncRemoteState.Making => SyncBusy(L("正在生成连接码…", "Getting a connection code…"), _palette.TextPrimary),
                    _ => BuildSyncOffer(body),
                }),
                part.Nested(() => IsSyncAlone && RemoteState() is SyncInvite or SyncRemoteState.Making ? true : null, body => BuildSyncCodeEntry(body, dividerAfter: false)),
                footer,
            },
        };

        object RemoteState() => _syncMarketDraft?.Choice == MarketChoice.Own && _sync.Status.Relay.Address.Length > 0 ? SyncRemoteState.Changing
            : _sync.Status.Invite?.Invite is { } invite ? invite
            : _sync.Status.Relay is { State: SyncRelayState.Online } or { State: SyncRelayState.Connecting, Address.Length: > 0 } ? SyncRemoteState.Making : SyncRemoteState.Offer;
    }

    private bool IsUsingOwnServer => _sync.Status.Relay.Address is { Length: > 0 } address && !SyncMarket.IsOfficial(address);

    /// <summary>已经有服务器在用，换成另一台。</summary>
    private StackPanel BuildSyncServerChange(SyncPart part) => new()
    {
        Spacing = 14,
        Children =
        {
            SyncMessage(IsUsingOwnServer ? L("更改服务器", "Change Server") : L("换成自己的服务器", "Switch to Your Own Server")),
            BuildSyncMarketJoin(part),
        },
    };

    /// <summary>还没有服务器可用：在这台上开通。</summary>
    private StackPanel BuildSyncOffer(SyncPart part)
    {
        var problem = SyncDetail("");
        problem.Foreground = Palette.Brush(_palette.Warning);
        part.OnRefresh(() =>
        {
            var trouble = SyncMarket.Trouble(_sync.Status.Relay);
            problem.Visibility = trouble is null ? Visibility.Collapsed : Visibility.Visible;
            problem.Text = trouble ?? "";
        });
        return new StackPanel
        {
            Spacing = 14,
            Children =
            {
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        SyncMessage(IsSyncAlone
                            ? L($"都还没有连接码？在这台上开通{SyncMarket.OfficialName}", $"No code yet? Turn on {SyncMarket.OfficialName} here")
                            : L($"开通{SyncMarket.OfficialName}，在哪都能连", $"Turn on {SyncMarket.OfficialName} to connect from anywhere")),
                        SyncText(L("开通一台就够，其他电脑跟着用", "One computer is enough. The others share it")),
                        problem,
                    },
                },
                BuildSyncMarketJoin(part),
            },
        };
    }

    private StackPanel BuildSyncInvite(SyncPart part, SyncInvite invite)
    {
        var text = invite.Text(SyncMarket.OfficialAddress);
        var code = Label(text, 24, _palette.TextPrimary, FontWeights.SemiBold);
        code.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        code.TextWrapping = TextWrapping.Wrap;
        code.IsTextSelectionEnabled = true;
        AutomationProperties.SetName(code, L("这台电脑的连接码", "This Computer's Connection Code"));
        var copySlot = part.Nested(() => _syncTypedCode.Trim().Length == 0, _ =>
        {
            Button copy = null!;
            copy = ActionButton(L("复制", "Copy"), accent: _syncTypedCode.Trim().Length == 0, async () =>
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
            return copy;
        });
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                SyncMessage(L("在另一台电脑上点「连接另一台电脑 › 不在同一个 Wi-Fi」，填上它", "On the other computer, click Connect Another Computer, then On a different network, and enter this")),
                SyncLine(code, copySlot),
                SyncText(L("24 小时内有效，只能用一次。请只用来连接自己的电脑。", "Works once within 24 hours. Use it only for your own computers. ") + SyncSharingNote),
            },
        };
    }

    /// <summary>另一台已经有连接码的，填上就行，不用在这台上再开通一次。</summary>
    private StackPanel BuildSyncCodeEntry(SyncPart part, bool dividerAfter)
    {
        var error = SyncErrorText();
        error.Margin = new Thickness(0);
        var input = new TextBox { Text = _syncTypedCode, PlaceholderText = L("例如 5E0ZS-H99HH", "e.g. 5E0ZS-H99HH"), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 };
        AutomationProperties.SetName(input, L("连接码", "Connection Code"));
        void Join()
        {
            ShowSyncError(error, null);
            // 填的多半是连接码。填了另一台的地址也行，用 Tailscale 的人会这样连。
            if (SyncInvite.Parse(input.Text, SyncMarket.OfficialAddress) is { } invite)
            {
                if (invite == _sync.Status.Invite?.Invite) ShowSyncError(error, L("这是这台电脑自己的连接码，请在另一台电脑上输入。", "That's this computer's own code. Enter it on the other computer."));
                else _sync.JoinWith(invite);
            }
            else if (!SyncMarket.LooksLikeInvite(input.Text) && input.Text.AsSpan().ContainsAny('.', ':') && SyncEndpoint.Parse(input.Text) is { } endpoint) _sync.PairAt(endpoint);
            else ShowSyncError(error, L("连接码不对。在另一台上点「复制」，整段粘贴过来。", "That code isn't right. Click Copy on the other computer and paste all of it."));
        }
        var button = ActionButton(L("连接", "Connect"), accent: true, Join);
        button.IsEnabled = _syncTypedCode.Trim().Length > 0;
        input.TextChanged += (_, _) =>
        {
            ShowSyncError(error, null);
            var hadCode = _syncTypedCode.Trim().Length > 0;
            _syncTypedCode = input.Text;
            var hasCode = _syncTypedCode.Trim().Length > 0;
            button.IsEnabled = hasCode;
            if (hadCode != hasCode) _renderSync?.Invoke();
        };
        OnEnter(input, () => { if (button.IsEnabled) Join(); });
        var note = SyncText(SyncSharingNote);
        part.OnRefresh(() =>
        {
            if (input.Text != _syncTypedCode) input.Text = _syncTypedCode;
            if (!dividerAfter) note.Visibility = _sync.Status.Invite is null ? Visibility.Visible : Visibility.Collapsed;
        });
        var content = new StackPanel { Spacing = 8 };
        if (!dividerAfter) content.Children.Add(new Border { Padding = new Thickness(0, 0, 0, 6), Child = SettingsDivider(-16) });
        content.Children.Add(SyncMessage(L("另一台上有连接码？填在这里", "Got a code on the other computer? Enter it here")));
        content.Children.Add(SyncLine(input, button));
        content.Children.Add(note);
        content.Children.Add(error);
        if (dividerAfter) content.Children.Add(new Border { Padding = new Thickness(0, 6, 0, 0), Child = SettingsDivider(-16) });
        return content;
    }

    /// <summary>连上服务器就马上有连接码，不用再点一下。</summary>
    private void PrepareSyncInvite()
    {
        if (_sync.Status.Relay.State != SyncRelayState.Online) _syncInviteIsAsked = false;
        else if (CurrentSyncStep == SyncStep.Remote && _sync.Status.Invite is null && !_syncInviteIsAsked)
        {
            _syncInviteIsAsked = true;
            _sync.CreateInvite();
        }
    }

    /// <summary>连接码多半是从另一台发过来、刚刚复制的。</summary>
    private async void FillWithCopiedInvite()
    {
        try
        {
            var copied = (await _sync.CopiedTextAsync() ?? "").Trim();
            var invite = SyncInvite.Parse(copied, SyncMarket.OfficialAddress);
            if (_closed || _renderSync is null || CurrentSyncStep is null || !IsSyncAlone || _syncTypedCode.Length > 0 || invite is null || invite == _sync.Status.Invite?.Invite) return;
            _syncTypedCode = copied;
            SetSyncStep(SyncStep.Remote);
        }
        catch (Exception error) { Log.Error("读取剪贴板上的连接码失败", error); }
    }

    // ───────────── 正在配对 ─────────────

    /// <summary>点头连接之前就说清楚：连上以后，新复制的内容会互相自动同步。</summary>
    private static string SyncSharingNote =>
        L("连上后，两边的全部电脑会互相看到，新复制的内容自动同步。", "Once connected, all computers on both sides can see each other, and new copies sync automatically.");

    /// <summary>连接中、核对数字、连好了，或者没有连上。</summary>
    private StackPanel BuildSyncPairing()
    {
        switch (_sync.Pairing)
        {
            case SyncPairingState.Verifying verifying:
                var question = verifying.IsConfirmed
                    ? L($"再到「{verifying.DeviceName}」上点一次「一样」", $"Now click They Match on “{verifying.DeviceName}” too")
                    : L($"「{verifying.DeviceName}」上也是这个数字吗？", $"Does “{verifying.DeviceName}” show the same number?");
                return SyncDigits(verifying.Digits, question, verifying.IsConfirmed
                    ? Buttons(SyncSpinner(), SyncCancelButton())
                    : Buttons(
                        ActionButton(L("不一样", "They Don't Match"), accent: false, () => _sync.ConfirmPairing(false)),
                        ActionButton(L("一样", "They Match"), accent: true, () => _sync.ConfirmPairing(true))), SyncSharingNote);
            case SyncPairingState.Finished:
                return new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        SyncLine(
                            SyncIconText(Icons.Completed, _palette.Success, L("连上了！在这里复制，到那边粘贴试试", "Connected! Copy something here, then paste it over there")),
                            ActionButton(L("好", "OK"), accent: false, _sync.CancelPairing)),
                        SyncText(L("两边新复制的文字、图片和文件都会自动同步。只想传文件，就在下面关掉自动发送。",
                            "Text, images and files copied on either side now sync automatically. To only send files, turn off automatic sending below.")),
                    },
                };
            case SyncPairingState.Failed(var reason):
                var retry = Buttons(ActionButton(L("算了", "Not Now"), accent: false, StopConnectingSync));
                if (reason != SyncPairingFailure.TooManyAttempts) retry.Children.Add(ActionButton(L("再试一次", "Try Again"), accent: true, () => ConnectSync()));
                FrameworkElement other = new Border();
                if (reason is SyncPairingFailure.CannotConnect or SyncPairingFailure.Expired)
                {
                    other = ActionButton(L("不在同一个 Wi-Fi", "On a different network"), accent: false, () => ConnectSync(SyncStep.Remote));
                    other.HorizontalAlignment = HorizontalAlignment.Left;
                }
                return new StackPanel { Spacing = 12, Children = { SyncIconText(Icons.Warning, _palette.Warning, Explain(reason)), SyncLine(other, retry) } };
            default:
                return new StackPanel { Children = { SyncLine(SyncBusy(L("正在连接…", "Connecting…"), _palette.TextPrimary), SyncCancelButton()) } };
        }
    }

    /// <summary>两台电脑上要核对的 6 位数字，下面是问题和按钮。</summary>
    private StackPanel SyncDigits(string digits, string note, FrameworkElement actions, string? detail = null)
    {
        var number = Label($"{digits[..3]} {digits[3..]}", 34, _palette.TextPrimary, FontWeights.SemiBold);
        number.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        AutomationProperties.SetName(number, string.Join(' ', digits.ToCharArray()));
        var question = Label(note, 13, _palette.TextSecondary);
        question.TextWrapping = TextWrapping.Wrap;
        question.TextAlignment = TextAlignment.Center;
        number.HorizontalAlignment = question.HorizontalAlignment = actions.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = new StackPanel { Spacing = 10, Children = { number, question } };
        if (detail is not null)
        {
            var text = SyncText(detail);
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(text);
        }
        panel.Children.Add(actions);
        return panel;
    }

    private StackPanel SyncDigitsGroup(string title, string digits, string note, FrameworkElement actions)
    {
        var content = SyncDigits(digits, note, actions);
        content.Padding = new Thickness(16);
        return Group(title, null, content);
    }

    private static string Explain(SyncPairingFailure failure) => failure switch
    {
        SyncPairingFailure.CannotConnect => L("没连上。两台电脑可能不在同一个 Wi-Fi", "Couldn't connect. The computers may be on different networks"),
        SyncPairingFailure.CancelledByPeer => L("另一台取消了", "The other computer cancelled"),
        SyncPairingFailure.Expired => L("等了太久，先停下了", "Stopped after waiting too long"),
        SyncPairingFailure.TooManyAttempts => L("失败次数太多，过 10 分钟再试", "Too many failed attempts. Try again in 10 minutes"),
        SyncPairingFailure.UnknownInvite => L("这个连接码不对，或者已经用过。在另一台上重新生成一个", "This code is wrong or already used. Get a new one on the other computer"),
        _ => L("连接断了", "The connection was lost"),
    };
}
