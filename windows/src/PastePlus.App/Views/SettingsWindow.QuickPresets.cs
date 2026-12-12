using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

        var presets = _settings.Current.ScreenshotQuickPresets;
        if (presets.Count == 0)
        {
            var emptyPresetsGroup = Group(
                L("快速截图预设", "Quick Capture Presets"),
                footnote,
                Row(
                    L("快速截图预设", "Quick Capture Presets"),
                    L("为常用的复制、钉图、静默保存或识字绑定独立快捷键。", "Bind dedicated global shortcuts for direct copy, pin, silent save, or OCR."),
                    ActionButton(L("添加预设", "Add Preset"), accent: false, () =>
                    {
                        _settings.Update(s => s with { ScreenshotQuickPresets = [.. s.ScreenshotQuickPresets, new ScreenshotQuickPreset()] });
                        ShowSection(_section);
                    })));
            RegisterSearchTarget("screenshot_quick_presets", emptyPresetsGroup);
            page.Children.Add(emptyPresetsGroup);
            return;
        }

        var status = Label("", 12, _palette.TextMuted, FontWeights.SemiBold);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(4, 0, 4, 0);
        status.Visibility = Visibility.Collapsed;
        if (_presetHotKeyStatus is { } pending)
        {
            status.Text = pending;
            status.Foreground = Palette.Brush(_presetHotKeyStatusColor);
            status.Visibility = Visibility.Visible;
            _presetHotKeyStatus = null;
        }

        var firstPresetGroup = true;
        foreach (var preset in presets)
        {
            var title = GroupTitle(preset.DisplayTitle);
            void Change(Func<ScreenshotQuickPreset, ScreenshotQuickPreset> change)
            {
                _settings.Update(settings => settings with
                {
                    ScreenshotQuickPresets = settings.ScreenshotQuickPresets
                        .Select(item => item.Id == preset.Id ? change(item) : item)
                        .ToArray(),
                });
                if (_settings.Current.ScreenshotQuickPresets.FirstOrDefault(item => item.Id == preset.Id) is { } updated)
                    title.Text = updated.DisplayTitle;
            }

            var nameBox = new TextBox
            {
                Text = preset.Name,
                PlaceholderText = L("预设名称", "Preset name"),
                Width = 180,
                VerticalAlignment = VerticalAlignment.Center,
            };
            nameBox.TextChanged += (_, _) => Change(item => item with { Name = nameBox.Text });

            var slot = new HotKeySlot(HotKeySlotKind.ScreenshotQuickPreset, preset.Id);
            var hotKeyBox = new HotKeyBox(preset.EffectiveHotKey);
            hotKeyBox.Changed += (_, key) =>
            {
                var result = HotKeyAssignment.Assign(_settings.Current, slot, key);
                if (result.BlockedBy is { } blocker)
                {
                    hotKeyBox.SetValue(HotKeyAssignment.Get(_settings.Current, slot));
                    _presetHotKeyStatus = L($"{key} 已用作「{blocker.Title}」快捷键，不能重复使用。", $"{key} is already assigned to {blocker.Title} and cannot be reused.");
                    _presetHotKeyStatusColor = _palette.Danger;
                    status.Text = _presetHotKeyStatus;
                    status.Foreground = Palette.Brush(_presetHotKeyStatusColor);
                    status.Visibility = Visibility.Visible;
                    _presetHotKeyStatus = null;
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
                ShowSection(_section);
            };

            var dirPicker = FolderPickerControl(
                preset.SaveDirectoryPath ?? "",
                L("选择预设保存位置", "Choose Preset Save Folder"),
                () => _settings.Current.ScreenshotQuickPresets.FirstOrDefault(item => item.Id == preset.Id)?.SaveDirectoryPath ?? "",
                path => Change(item => item with { SaveDirectoryPath = string.IsNullOrWhiteSpace(path) ? null : path }));
            var saveDirRow = Row(L("保存位置", "Save Location"), L("留空则使用默认图片导出位置。", "Leave unset to use the default export location."), dirPicker);

            var actionIndex = preset.Action switch
            {
                ScreenshotPostSelectionAction.Pin => 1,
                ScreenshotPostSelectionAction.Save => 2,
                ScreenshotPostSelectionAction.Ocr => 3,
                _ => 0,
            };
            StackPanel group = null!;
            var actionRow = Row(L("动作", "Action"), null, Segmented([L("复制", "Copy"), L("钉图", "Pin"), L("保存", "Save"), "OCR"], actionIndex, index =>
            {
                var nextAction = index switch
                {
                    1 => ScreenshotPostSelectionAction.Pin,
                    2 => ScreenshotPostSelectionAction.Save,
                    3 => ScreenshotPostSelectionAction.Ocr,
                    _ => ScreenshotPostSelectionAction.Copy,
                };
                Change(item => item with { Action = nextAction });
                SetGroupRowVisibility(group, saveDirRow, nextAction == ScreenshotPostSelectionAction.Save);
            }));

            var styleRow = Row(
                L("应用输出样式", "Apply Output Style"),
                L("保留圆角、间距与阴影；关闭则导出原始选区。", "Keep corner radius, padding, and shadow; off exports the raw crop."),
                Toggle(preset.ApplyStyle, on => Change(item => item with { ApplyStyle = on })));

            var remove = ActionButton(L("删除预设", "Remove"), accent: false, () =>
            {
                _settings.Update(s => s with
                {
                    ScreenshotQuickPresets = s.ScreenshotQuickPresets.Where(item => item.Id != preset.Id).ToArray(),
                });
                ShowSection(_section);
            });

            group = Group(
                preset.DisplayTitle,
                null,
                Row(L("名称", "Name"), null, nameBox),
                actionRow,
                styleRow,
                saveDirRow,
                Row(L("快捷键", "Shortcut"), null, hotKeyBox.Element),
                Row(L("移除此预设", "Remove Preset"), null, remove));
            group.Children[0] = title;
            SetGroupRowVisibility(group, saveDirRow, preset.Action == ScreenshotPostSelectionAction.Save);
            if (firstPresetGroup)
            {
                RegisterSearchTarget("screenshot_quick_presets", group);
                firstPresetGroup = false;
            }
            page.Children.Add(group);
        }

        page.Children.Add(status);
        page.Children.Add(ActionButton(L("添加预设", "Add Preset"), accent: false, () =>
        {
            _settings.Update(s => s with { ScreenshotQuickPresets = [.. s.ScreenshotQuickPresets, new ScreenshotQuickPreset()] });
            ShowSection(_section);
        }));
        page.Children.Add(Footnote(footnote));
    }
}
