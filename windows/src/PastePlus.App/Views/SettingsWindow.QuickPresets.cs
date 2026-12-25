using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private string? _presetHotKeyStatus;
    private Windows.UI.Color _presetHotKeyStatusColor;

    private void BuildQuickPresets(StackPanel page)
    {
        var footnote = L(
            "每个预设都会注册独立的全局快捷键；框选松开后立即执行对应动作（按住 Alt 松开可临时进入标注）。",
            "Each preset registers its own global shortcut and executes immediately on selection release (hold Alt on release to enter annotation mode).");

        var status = RuleStatus();
        if (_presetHotKeyStatus is { } pending)
        {
            ShowRuleStatus(status, pending, _presetHotKeyStatusColor);
            _presetHotKeyStatus = null;
        }

        var add = ActionButton(L("添加预设", "Add Preset"), accent: false, () =>
        {
            _settings.Update(s => s with { ScreenshotQuickPresets = [.. s.ScreenshotQuickPresets, new ScreenshotQuickPreset()] });
            RebuildSectionKeepingScroll();
        });

        var rows = _settings.Current.ScreenshotQuickPresets.Select(preset => BuildQuickPresetRule(preset, status)).ToList();
        if (rows.Count == 0) rows.Add(Row(L("暂无预设", "No presets yet"), null, new Grid()));

        var group = GroupWithAccessory(L("快速截图预设", "Quick Capture Presets"), footnote, add, [.. rows]);
        group.Children.Add(status);
        RegisterSearchTarget("screenshot_quick_presets", group);
        page.Children.Add(group);
    }

    /// <summary>一条预设：名称、动作、删除一行，输出样式和快捷键一行；选了「保存」再多一行保存位置。</summary>
    private FrameworkElement BuildQuickPresetRule(ScreenshotQuickPreset preset, TextBlock status)
    {
        void Change(Func<ScreenshotQuickPreset, ScreenshotQuickPreset> change) => _settings.Update(settings => settings with
        {
            ScreenshotQuickPresets = settings.ScreenshotQuickPresets
                .Select(item => item.Id == preset.Id ? change(item) : item)
                .ToArray(),
        });

        var nameBox = new TextBox
        {
            Text = preset.Name,
            PlaceholderText = L("预设名称", "Preset name"),
        };
        AutomationProperties.SetName(nameBox, L("名称", "Name"));
        nameBox.TextChanged += (_, _) => Change(item => item with { Name = nameBox.Text });

        var slot = new HotKeySlot(HotKeySlotKind.ScreenshotQuickPreset, preset.Id);
        var hotKeyBox = new HotKeyBox(preset.EffectiveHotKey, palette: _palette, width: HotKeyBox.CompactRuleWidth);
        hotKeyBox.Rejected += (_, reason) => ShowRuleStatus(status, reason, _palette.Danger);
        hotKeyBox.Changed += (_, key) =>
        {
            var result = HotKeyAssignment.Assign(_settings.Current, slot, key);
            if (result.BlockedBy is { } blocker)
            {
                hotKeyBox.SetValue(HotKeyAssignment.Get(_settings.Current, slot));
                ShowRuleStatus(status, L($"{key} 已用作「{blocker.Title}」快捷键，不能重复使用。", $"{key} is already assigned to {blocker.Title} and cannot be reused."), _palette.Danger);
                return;
            }
            _settings.Update(_ => result.Settings);
            if (result.Cleared.Count == 0)
            {
                status.Visibility = Visibility.Collapsed;
                return;
            }
            var titles = string.Join(L("、", ", "), result.Cleared.Select(other => L($"「{HotKeyAssignment.Title(_settings.Current, other)}」", HotKeyAssignment.Title(_settings.Current, other))));
            _presetHotKeyStatus = L($"{key} 改给了「{HotKeyAssignment.Title(_settings.Current, slot)}」，已清除{titles}上的相同快捷键。", $"Assigned {key} to {HotKeyAssignment.Title(_settings.Current, slot)} and cleared it from {titles}.");
            _presetHotKeyStatusColor = _palette.Warning;
            RebuildSectionKeepingScroll();
        };

        var saveDirRow = FolderRow(
            L("保存位置", "Save Location"),
            preset.SaveDirectoryPath ?? "",
            L("选择预设保存位置", "Choose Preset Save Folder"),
            () => _settings.Current.ScreenshotQuickPresets.FirstOrDefault(item => item.Id == preset.Id)?.SaveDirectoryPath ?? "",
            path => Change(item => item with { SaveDirectoryPath = string.IsNullOrWhiteSpace(path) ? null : path }),
            help: L("留空则使用默认图片导出位置。", "Leave unset to use the default export location."));
        saveDirRow.Visibility = preset.Action == ScreenshotPostSelectionAction.Save ? Visibility.Visible : Visibility.Collapsed;

        var actionIndex = preset.Action switch
        {
            ScreenshotPostSelectionAction.Pin => 1,
            ScreenshotPostSelectionAction.Save => 2,
            ScreenshotPostSelectionAction.Ocr => 3,
            _ => 0,
        };
        var action = Choice([L("复制", "Copy"), L("钉图", "Pin"), L("保存", "Save"), "OCR"], actionIndex, index =>
        {
            var nextAction = index switch
            {
                1 => ScreenshotPostSelectionAction.Pin,
                2 => ScreenshotPostSelectionAction.Save,
                3 => ScreenshotPostSelectionAction.Ocr,
                _ => ScreenshotPostSelectionAction.Copy,
            };
            Change(item => item with { Action = nextAction });
            saveDirRow.Visibility = nextAction == ScreenshotPostSelectionAction.Save ? Visibility.Visible : Visibility.Collapsed;
        }, SettingsLayout.CompactSlot);
        AutomationProperties.SetName(action, L("动作", "Action"));

        var remove = RemoveRuleButton(L("删除预设", "Remove Preset"), () =>
        {
            var index = _settings.Current.ScreenshotQuickPresets.ToList().FindIndex(item => item.Id == preset.Id);
            if (index < 0) return;
            var removed = _settings.Current.ScreenshotQuickPresets[index];
            _settings.Update(s => s with
            {
                ScreenshotQuickPresets = s.ScreenshotQuickPresets.Where(item => item.Id != preset.Id).ToArray(),
            });
            RebuildSectionKeepingScroll();
            ShowUndo(L("已删除快速截图预设", "Capture preset removed"), () =>
            {
                _settings.Update(s =>
                {
                    var list = s.ScreenshotQuickPresets.ToList();
                    list.Insert(Math.Min(index, list.Count), removed);
                    return s with { ScreenshotQuickPresets = [.. list] };
                });
                RebuildSectionKeepingScroll();
            });
        });

        var top = new Grid { ColumnSpacing = SettingsLayout.SlotSpacing };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(nameBox);
        Grid.SetColumn(action, 1);
        top.Children.Add(action);

        var style = Toggle(preset.ApplyStyle, on => Change(item => item with { ApplyStyle = on }));
        AutomationProperties.SetName(style, L("应用输出样式", "Apply Output Style"));
        var styleLabel = Label(L("应用输出样式", "Apply Output Style"), 12, _palette.TextSecondary);
        styleLabel.VerticalAlignment = VerticalAlignment.Center;
        var styleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        styleLine.Children.Add(styleLabel);
        styleLine.Children.Add(HelpBadge(L("保留圆角、间距与阴影；关闭则导出原始选区。", "Keep corner radius, padding, and shadow; off exports the raw crop.")));
        style.Margin = new Thickness(4, 0, 0, 0);
        styleLine.Children.Add(style);

        var block = new StackPanel();
        block.Children.Add(RuleRow(top, remove, styleLine, hotKeyBox.Element));
        block.Children.Add(saveDirRow);
        return block;
    }
}
