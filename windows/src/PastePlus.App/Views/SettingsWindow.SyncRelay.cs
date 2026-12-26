using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Sync;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>「同步」页里的中继服务器，以及新设备经过中继加入时的核对（mac SettingsPanelView+SyncRelay.swift）。</summary>
public sealed partial class SettingsWindow
{
    /// <summary>正在编辑中继时，打开编辑那一刻的设置；没有在编辑时为 null。</summary>
    private SyncRelaySettings? _syncRelayDraft;

    private StackPanel BuildSyncRelay(SyncPart part)
    {
        var name = Label("", 13, _palette.TextPrimary, FontWeights.Medium);
        name.TextWrapping = TextWrapping.Wrap;
        var summary = SyncDetail("");
        part.OnRefresh(() =>
        {
            var address = _sync.Status.Relay.Address;
            name.Text = address.Length == 0 ? L("还没有设置", "Not Set Up") : address.Replace("https://", "", StringComparison.Ordinal);
            summary.Text = SyncRelaySummary();
        });
        var texts = new StackPanel { Spacing = 3, Children = { name, summary } };
        var content = new StackPanel { Spacing = 10, Padding = new Thickness(16, 10, 16, 10) };
        if (_syncRelayDraft is { } draft)
        {
            content.Children.Add(texts);
            BuildSyncRelayEditor(content, draft);
        }
        else
        {
            content.Children.Add(SyncLine(texts, part.Nested(() => _sync.Status.Relay.Address.Length > 0, _ =>
            {
                var button = ActionButton(_sync.Status.Relay.Address.Length > 0 ? L("更改…", "Change…") : L("设置…", "Set Up…"), accent: false, EditSyncRelay);
                button.IsEnabled = IsSyncOn;
                return button;
            })));
        }
        var group = Group(
            L("中继服务器", "Relay Server"),
            L("两台电脑连不上彼此时，由它转发。内容在你的电脑上加密，它看不到；能直接连上时不会用它。在一台电脑上设置好，其他电脑会自动跟上。",
              "Passes content along when your computers can't reach each other. Content is encrypted on your computers, so the relay can't read it, and it isn't used when a direct connection works. Set it up on one computer and the others follow."),
            content);
        RegisterSearchTarget("sync_relay", group);
        return group;
    }

    private async void EditSyncRelay()
    {
        try
        {
            var current = await _sync.RelaySettingsAsync();
            if (_closed) return;
            ShowSyncRelayEditor(current ?? new SyncRelaySettings("", "", ChangedAt: 0));
        }
        catch (Exception error) { Log.Error("读取中继设置失败", error); }
    }

    private void ShowSyncRelayEditor(SyncRelaySettings? draft)
    {
        _syncRelayDraft = draft;
        _renderSync?.Invoke();
    }

    private void BuildSyncRelayEditor(StackPanel content, SyncRelaySettings draft)
    {
        var error = SyncErrorText();
        var (address, code) = SyncRelayFields(draft.Address, draft.Code);
        void Save()
        {
            if (ParseSyncRelay(address.Text, error) is not { } parsed) return;
            _sync.SetRelay(parsed.Text, code.Text.Trim());
            ShowSyncRelayEditor(null);
        }
        var save = ActionButton(L("保存", "Save"), accent: true, Save);
        save.IsEnabled = draft.Address.Length > 0;
        address.TextChanged += (_, _) => save.IsEnabled = address.Text.Trim().Length > 0;
        foreach (var input in new[] { address, code }) OnEnter(input, () => { if (save.IsEnabled) Save(); });

        FrameworkElement stop = new Border();
        if (draft.Address.Length > 0)
        {
            stop = Buttons(ActionButton(L("停用", "Stop Using"), accent: false, () =>
            {
                _sync.SetRelay("", "");
                ShowSyncRelayEditor(null);
            }));
        }
        content.Children.Add(SyncRelayRow(address, code));
        content.Children.Add(error);
        content.Children.Add(SyncLine(stop, Buttons(ActionButton(L("取消", "Cancel"), accent: false, () => ShowSyncRelayEditor(null)), save)));
    }

    /// <summary>地址和准入码，加入时和设置里用的是同一组输入框。</summary>
    private static (TextBox Address, TextBox Code) SyncRelayFields(string address, string code)
    {
        var addressInput = new TextBox { Text = address, PlaceholderText = L("中继地址，例如 relay.example.com", "Relay address, e.g. relay.example.com") };
        AutomationProperties.SetName(addressInput, L("中继地址", "Relay address"));
        var codeInput = new TextBox
        {
            Text = code, PlaceholderText = L("准入码", "Access code"), Width = SettingsLayout.StandardSlot,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
        };
        AutomationProperties.SetName(codeInput, L("准入码", "Access code"));
        return (addressInput, codeInput);
    }

    private static Grid SyncRelayRow(TextBox address, TextBox code)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(address);
        Grid.SetColumn(code, 1);
        row.Children.Add(code);
        return row;
    }

    /// <summary>地址不对时在 <paramref name="error"/> 里说明并返回 null。</summary>
    private static SyncRelayAddress? ParseSyncRelay(string text, TextBlock error)
    {
        var address = SyncRelayAddress.Parse(text);
        ShowSyncError(error, address is null
            ? L("中继地址不对。请填 https 开头的地址，家里的服务器可以用 http。", "Invalid relay address. Use an https address; http is only allowed on your own network.")
            : null);
        return address;
    }

    private string SyncRelaySummary()
    {
        var relay = _sync.Status.Relay;
        if (relay.Address.Length == 0) return L("在外面时不用组网工具也能同步", "Sync away from home without a VPN tool");
        if (!IsSyncOn) return L("已关闭", "Off");
        var count = _sync.Status.Devices.Count(device => device.Connection == SyncConnection.Relay);
        return relay.State switch
        {
            SyncRelayState.Online when relay.IsQuotaUsedUp => L("今天的流量用完了，文字照常，大内容要等明天或直接连上",
                "Today's traffic is used up. Text still syncs; larger items wait for tomorrow or a direct connection"),
            SyncRelayState.Online when count > 0 => L($"正在使用，{count} 台设备经过它连接", count == 1 ? "In use by 1 device" : $"In use by {count} devices"),
            SyncRelayState.Online => L("已就绪，直接连不上时使用", "Ready for when a direct connection fails"),
            SyncRelayState.Unreachable => L("连不上这台服务器，正在重试", "Can't reach this server. Retrying"),
            SyncRelayState.AccessDenied => L("准入码不对，或者已经停用、到期", "The access code is wrong, disabled or expired"),
            SyncRelayState.TooManyDevices => L("这个准入码同时在线的设备太多", "Too many devices are online with this access code"),
            SyncRelayState.Incompatible => L("地址和服务器登记的不一致，或者两边版本不同", "The address doesn't match the server's, or the versions differ"),
            SyncRelayState.Busy => L("服务器正忙，稍后重试", "The server is busy. Trying again later"),
            _ => L("正在连接…", "Connecting…"),
        };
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
