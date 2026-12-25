using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using PastePlus.Sync;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    /// <summary>
    /// 沿用 mac 的规则编辑方式：动作、来源、序号和快捷键独立配置（合并到快捷键 › 高级设置）。
    /// 所有规则在一张卡片里，每条两行：上面三个下拉和删除，下面设备（发送到设备时）和快捷键。
    /// </summary>
    private void BuildQuickActions(StackPanel page)
    {
        var footnote = L(
            "从完整历史按序号取记录，不受面板筛选影响。快捷键默认未设置；可使用 Ctrl+Alt+1–5。下载保存原始内容，重名时自动避让。",
            "Picks items by position from full history, independent of panel filters. Shortcuts are unset by default; Ctrl+Alt+1–5 is recommended. Download saves the original content without overwriting existing files.");
        var status = RuleStatus();

        var add = ActionButton(L("添加规则", "Add Rule"), false, () =>
        {
            _expandedAdvancedSections.Add("hotkeys");
            _settings.Update(settings => settings with { QuickActions = [.. settings.QuickActions, new QuickActionBinding()] });
            RebuildSectionKeepingScroll();
        });

        var rows = _settings.Current.QuickActions.Select(binding => BuildQuickActionRule(binding, status)).ToList();
        if (rows.Count == 0) rows.Add(Row(L("还没有规则", "No rules yet"), null, new Grid()));

        var group = GroupWithAccessory(L("自定义快捷键", "Custom Shortcuts"), footnote, add, [.. rows]);
        group.Children.Add(status);
        RegisterSearchTarget("quick_actions", group);
        page.Children.Add(group);
    }

    private FrameworkElement BuildQuickActionRule(QuickActionBinding binding, TextBlock status)
    {
        void Change(Func<QuickActionBinding, QuickActionBinding> change) => _settings.Update(settings => settings with
        {
            QuickActions = settings.QuickActions.Select(item => item.Id == binding.Id ? change(item) : item).ToArray(),
        });

        // 没有加入同步时不列「发送到设备」，除非已经选了它。
        var devices = _sync.Status.Devices;
        string[] actions = [L("粘贴", "Paste"), L("下载", "Download"), L("钉图", "Pin"), L("发送到 AI", "Send to AI")];
        if (devices.Count > 0 || binding.Action == QuickAction.SendToDevice) actions = [.. actions, L("发送到设备", "Send to Device")];

        var action = Choice(actions, (int)binding.Action, index =>
        {
            var hadDevice = _settings.Current.QuickActions.FirstOrDefault(item => item.Id == binding.Id)?.Action == QuickAction.SendToDevice;
            Change(item => item with { Action = (QuickAction)index });
            if (hadDevice == ((QuickAction)index == QuickAction.SendToDevice)) return;
            // 设备下拉跟着出现或消失。
            _expandedAdvancedSections.Add("hotkeys");
            RebuildSectionKeepingScroll();
        }, SettingsLayout.CompactSlot);
        AutomationProperties.SetName(action, L("动作", "Action"));
        var source = Choice([L("全部", "All"), L("文本", "Text"), L("图片", "Images"), L("收藏", "Starred")], (int)binding.Source,
            index => Change(item => item with { Source = (QuickActionSource)index }), RuleSourceWidth);
        AutomationProperties.SetName(source, L("来源", "Source"));
        var position = Choice([L("第 1 项", "#1"), L("第 2 项", "#2"), L("第 3 项", "#3"), L("第 4 项", "#4"), L("第 5 项", "#5")], binding.Position - 1,
            index => Change(item => item with { Position = index + 1 }), RulePositionWidth);
        AutomationProperties.SetName(position, L("序号", "Position"));

        var hotKey = new HotKeyBox(binding.HotKey, palette: _palette, width: HotKeyBox.CompactRuleWidth);
        hotKey.Changed += (_, key) =>
        {
            status.Visibility = Visibility.Collapsed;
            Change(item => item with { HotKey = key });
        };
        hotKey.Rejected += (_, reason) => ShowRuleStatus(status, reason, _palette.Danger);

        var remove = RemoveRuleButton(L("删除规则", "Remove Rule"), () =>
        {
            var index = _settings.Current.QuickActions.ToList().FindIndex(item => item.Id == binding.Id);
            if (index < 0) return;
            var removed = _settings.Current.QuickActions[index];
            _expandedAdvancedSections.Add("hotkeys");
            _settings.Update(settings => settings with { QuickActions = settings.QuickActions.Where(item => item.Id != binding.Id).ToArray() });
            RebuildSectionKeepingScroll();
            ShowUndo(L("已删除自定义快捷键规则", "Custom shortcut removed"), () =>
            {
                _expandedAdvancedSections.Add("hotkeys");
                _settings.Update(settings =>
                {
                    var list = settings.QuickActions.ToList();
                    list.Insert(Math.Min(index, list.Count), removed);
                    return settings with { QuickActions = [.. list] };
                });
                RebuildSectionKeepingScroll();
            });
        });

        FrameworkElement? device = null;
        if (binding.Action == QuickAction.SendToDevice)
        {
            var choice = DeviceChoice(devices, binding.DeviceId, id => Change(item => item with { DeviceId = id }));
            AutomationProperties.SetName(choice, L("设备", "Device"));
            if (devices.Count == 0) ToolTipService.SetToolTip(choice, L("请先在「同步」里加入一台设备", "Add a device in Sync first"));
            device = choice;
        }

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = SettingsLayout.SlotSpacing, Children = { action, source, position } };
        return RuleRow(top, remove, device, hotKey.Element);
    }

    private const double RuleSourceWidth = 104;
    private const double RulePositionWidth = 92;

    /// <summary>发给哪一台设备。没有选过时就是排在最前面的那台。</summary>
    private Button DeviceChoice(IReadOnlyList<SyncDeviceStatus> devices, string? chosen, Action<string> changed)
    {
        var current = chosen is null ? 0 : devices.ToList().FindIndex(device => device.Id == chosen);
        string[] names = [.. devices.Select(device => device.Name)];
        var button = names.Length > 0 ? Choice(names, Math.Max(0, current), index => changed(devices[index].Id)) : ActionButton("", false, () => { });
        // 选过的那台已经不在同步里了。
        if (current < 0 || names.Length == 0)
        {
            button.Content = SingleLineContent(L("请选择设备", "Choose a device"));
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
        }
        button.Width = SettingsLayout.StandardSlot;
        button.IsEnabled = names.Length > 0;
        return button;
    }

    // ───────────── 规则卡片（快速操作和快速截图预设共用） ─────────────

    /// <summary>卡片里的一条规则：两行，右上角删除，右下角快捷键框。</summary>
    private static Grid RuleRow(FrameworkElement topLeft, FrameworkElement topRight, FrameworkElement? bottomLeft, FrameworkElement bottomRight)
    {
        var grid = new Grid
        {
            ColumnSpacing = SettingsLayout.SlotSpacing,
            RowSpacing = SettingsLayout.SlotSpacing,
            MinHeight = SettingsLayout.TallRowMinHeight,
            Padding = new Thickness(SettingsLayout.RowInset, SettingsLayout.RowPadding, SettingsLayout.RowInset, SettingsLayout.RowPadding),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Place(FrameworkElement? element, int row, int column, HorizontalAlignment alignment)
        {
            if (element is null) return;
            element.HorizontalAlignment = alignment;
            element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
        Place(topLeft, 0, 0, HorizontalAlignment.Stretch);
        Place(topRight, 0, 1, HorizontalAlignment.Right);
        Place(bottomLeft, 1, 0, HorizontalAlignment.Left);
        Place(bottomRight, 1, 1, HorizontalAlignment.Right);
        return grid;
    }

    private Border RemoveRuleButton(string name, Action action)
    {
        var button = IconButton(_palette, Icons.Delete, name, action);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>组标题右边带一个按钮（添加规则 / 添加预设）的设置组。</summary>
    private StackPanel GroupWithAccessory(string title, string help, Button accessory, FrameworkElement[] rows)
    {
        var group = GroupWithHelp(title, help, null, rows);
        var header = (FrameworkElement)group.Children[0];
        group.Children.RemoveAt(0);
        header.VerticalAlignment = VerticalAlignment.Center;
        var line = new Grid { ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(header);
        Grid.SetColumn(accessory, 1);
        line.Children.Add(accessory);
        group.Children.Insert(0, line);
        return group;
    }

    private TextBlock RuleStatus()
    {
        var status = Label("", 12, _palette.TextMuted, FontWeights.SemiBold);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(4, 0, 4, 0);
        status.Visibility = Visibility.Collapsed;
        return status;
    }

    private static void ShowRuleStatus(TextBlock status, string message, Windows.UI.Color color)
    {
        status.Text = message;
        status.Foreground = Palette.Brush(color);
        status.Visibility = Visibility.Visible;
    }

    /// <summary>重建当前分区但停在原来的滚动位置（增删规则、撤销删除）。</summary>
    private void RebuildSectionKeepingScroll()
    {
        if (_closed || IsSearching) return;
        var offset = _detail.VerticalOffset;
        ShowSection(_section);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed) _detail.ChangeView(null, offset, null, disableAnimation: true);
        });
    }
}
