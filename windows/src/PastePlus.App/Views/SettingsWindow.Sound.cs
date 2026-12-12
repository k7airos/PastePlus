using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Settings;
using PastePlus.Native.Audio;
using PastePlus.Native.Windowing;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    // Segoe Fluent Icons / MDL2 Volume 字形（对应 macOS speaker.wave.2）
    private const string SpeakerGlyph = "\uE767";
    private const int SoundVolumeCommitDebounceMs = 150;

    private SoundFeedbackService? _soundFeedback;
    private Debouncer? _soundVolumeCommitDebouncer;
    private double _soundVolumeDraft = SoundFeedbackSettings.DefaultVolume;
    private bool _soundVolumeDirty;
    private bool _soundEventsExpanded;
    private int _soundSectionGeneration;
    private readonly Dictionary<SoundFeedbackEvent, SoundChoice> _lastNonNoneSoundChoices = new();

    /// <summary>由 App 注入全局共享的 <see cref="SoundFeedbackService"/>，供设置页试听与枚举内置音效。</summary>
    internal void SetSoundFeedbackService(SoundFeedbackService? service)
    {
        _soundFeedback = service;
    }

    /// <summary>
    /// 在「设置 › 通用」构建「操作音效」设置卡片（对齐 macOS <c>SettingsPanelView+General.swift</c>）。
    /// </summary>
    private void BuildSoundFeedbackGroup(StackPanel page)
    {
        DetachSoundFeedbackSection();
        var sectionGeneration = ++_soundSectionGeneration;

        var initial = _settings.Current.SoundFeedback.Clamped();
        _soundVolumeDraft = initial.Volume;
        _soundVolumeDirty = false;
        _soundVolumeCommitDebouncer = new Debouncer(
            DispatcherQueue,
            TimeSpan.FromMilliseconds(SoundVolumeCommitDebounceMs),
            CommitPendingSoundVolume);

        var previousDetach = _detachPage;
        _detachPage = () =>
        {
            previousDetach?.Invoke();
            DetachSoundFeedbackSection();
        };

        var systemSounds = _soundFeedback?.GetSystemSounds() ?? SoundPlayer.EnumerateSystemSounds();

        // 1. 启用总开关（附 NEW 徽章）
        var enableToggle = new ToggleSwitch { IsOn = initial.IsEnabled, OnContent = "", OffContent = "", MinWidth = 0 };
        AutomationProperties.SetName(enableToggle, L("启用操作音效", "Enable Sound Feedback"));
        var enableRow = RowWithBadge(
            L("启用操作音效", "Enable Sound Feedback"),
            null,
            enableToggle,
            showNewBadge: IsFeatureUnseen(FeatureBadgeCatalog.SoundFeedbackId));

        // 2. 音量滑块行（150ms 防抖避免拖滑块高频写库）
        var volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 20,
            Width = 150,
            Value = Math.Round(_soundVolumeDraft * 100.0),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(volumeSlider, L("音量", "Volume"));

        var volumeValueLabel = new TextBlock
        {
            Text = FormatSoundVolumePercent(_soundVolumeDraft),
            FontSize = 11,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Foreground = Palette.Brush(_palette.TextSecondary),
            MinWidth = 38,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var updatingVolumeSlider = false;
        Action resetVolumeAction = null!;
        var volumeResetButton = IconButton(
            _palette,
            Icons.Refresh,
            L("恢复默认音量（50%）", "Reset to default volume (50%)"),
            () => resetVolumeAction());
        AutomationProperties.SetName(volumeResetButton, L("恢复默认音量", "Reset Volume"));

        var volumeControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        volumeControls.Children.Add(volumeSlider);
        volumeControls.Children.Add(volumeValueLabel);
        volumeControls.Children.Add(volumeResetButton);

        var volumeRow = Row(
            L("音量", "Volume"),
            L("录屏期间自动静音。", "Automatically muted while recording."),
            volumeControls);

        // 3. 折叠展开头「自定义各事件音色」
        var chevron = Glyph(_soundEventsExpanded ? Icons.ChevronDown : Icons.ChevronRight, 10, _palette.TextSecondary);
        chevron.VerticalAlignment = VerticalAlignment.Center;

        var customizeTitle = Label(L("自定义各事件音色", "Customize Event Sounds"), 12, _palette.TextPrimary, FontWeights.SemiBold);
        customizeTitle.VerticalAlignment = VerticalAlignment.Center;

        var customizedPill = new Border
        {
            Padding = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(Math.Min(6, _palette.PillCorner)),
            Background = Palette.Brush(_palette.Accent, 0.14),
            BorderBrush = Palette.Brush(_palette.Accent, 0.45),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = initial.HasCustomEventSounds ? Visibility.Visible : Visibility.Collapsed,
            Child = Label(L("已自定义", "Customized"), 10, _palette.Accent, FontWeights.SemiBold),
        };

        var disclosureContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        disclosureContent.Children.Add(chevron);
        disclosureContent.Children.Add(customizeTitle);
        disclosureContent.Children.Add(customizedPill);

        var disclosureButton = new Button
        {
            Content = disclosureContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)),
            FocusVisualPrimaryBrush = Palette.Brush(_palette.Accent),
        };
        disclosureButton.Resources["ButtonBackground"] = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        disclosureButton.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(_palette.BgHighlight);
        disclosureButton.Resources["ButtonBackgroundPressed"] = Palette.Brush(_palette.BgHover);
        disclosureButton.Resources["ButtonBorderBrush"] = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        disclosureButton.Resources["ButtonBorderBrushPointerOver"] = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        disclosureButton.Resources["ButtonBorderBrushPressed"] = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        AutomationProperties.SetName(disclosureButton, L("自定义各事件音色", "Customize Event Sounds"));

        // 4. 5 个事件行 + 恢复默认音色
        var eventsPanel = new StackPanel
        {
            Visibility = _soundEventsExpanded ? Visibility.Visible : Visibility.Collapsed,
        };

        var eventRowSyncActions = new List<Action<SoundFeedbackSettings>>();
        Button resetDefaultsButton = null!;

        void SyncSoundUi(SoundFeedbackSettings latest)
        {
            var clamped = latest.Clamped();
            var isCustomVolume = Math.Abs(_soundVolumeDraft - SoundFeedbackSettings.DefaultVolume) > 0.005;
            volumeResetButton.Opacity = isCustomVolume ? 1.0 : 0.42;
            volumeResetButton.IsHitTestVisible = isCustomVolume;
            volumeValueLabel.Text = FormatSoundVolumePercent(_soundVolumeDraft);

            var hasCustomEvents = clamped.HasCustomEventSounds;
            customizedPill.Visibility = hasCustomEvents ? Visibility.Visible : Visibility.Collapsed;
            resetDefaultsButton.IsEnabled = hasCustomEvents;

            foreach (var sync in eventRowSyncActions)
            {
                sync(clamped);
            }
        }

        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            eventsPanel.Children.Add(BuildSoundDivider());

            var currentEvent = ev;
            var initialChoice = initial.ChoiceFor(currentEvent);
            if (!initialChoice.IsNone)
            {
                _lastNonNoneSoundChoices[currentEvent] = initialChoice;
            }

            var updatingToggle = false;
            var eventToggle = new ToggleSwitch
            {
                IsOn = !initialChoice.IsNone,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(eventToggle, currentEvent.DisplayTitle());

            var pickerButton = CreateSoundPickerButton(
                currentEvent,
                initialChoice,
                systemSounds,
                sectionGeneration,
                selectedChoice =>
                {
                    if (_closed || _soundSectionGeneration != sectionGeneration) return;
                    if (!selectedChoice.IsNone)
                    {
                        _lastNonNoneSoundChoices[currentEvent] = selectedChoice;
                    }
                    _settings.Update(s => s with
                    {
                        SoundFeedback = s.SoundFeedback.WithChoice(currentEvent, selectedChoice),
                    });
                    SyncSoundUi(_settings.Current.SoundFeedback);
                });

            var previewButton = IconButton(
                _palette,
                SpeakerGlyph,
                L("试听当前音效", "Preview Sound"),
                () =>
                {
                    var activeChoice = _settings.Current.SoundFeedback.ChoiceFor(currentEvent);
                    if (!activeChoice.IsNone)
                    {
                        _soundFeedback?.Preview(activeChoice, _soundVolumeDraft, currentEvent);
                    }
                });
            AutomationProperties.SetName(previewButton, L($"试听 {currentEvent.DisplayTitle()}", $"Preview {currentEvent.DisplayTitle()}"));

            eventToggle.Toggled += (_, _) =>
            {
                if (updatingToggle) return;
                SoundChoice nextChoice;
                if (eventToggle.IsOn)
                {
                    nextChoice = _lastNonNoneSoundChoices.TryGetValue(currentEvent, out var remembered) && !remembered.IsNone
                        ? remembered
                        : currentEvent.DefaultChoice();
                }
                else
                {
                    var prev = _settings.Current.SoundFeedback.ChoiceFor(currentEvent);
                    if (!prev.IsNone)
                    {
                        _lastNonNoneSoundChoices[currentEvent] = prev;
                    }
                    nextChoice = SoundChoice.None;
                }
                _settings.Update(s => s with
                {
                    SoundFeedback = s.SoundFeedback.WithChoice(currentEvent, nextChoice),
                });
                SyncSoundUi(_settings.Current.SoundFeedback);
            };

            eventRowSyncActions.Add(latest =>
            {
                var choice = latest.ChoiceFor(currentEvent);
                if (!choice.IsNone)
                {
                    _lastNonNoneSoundChoices[currentEvent] = choice;
                }

                var isOn = !choice.IsNone;
                if (eventToggle.IsOn != isOn)
                {
                    updatingToggle = true;
                    try { eventToggle.IsOn = isOn; }
                    finally { updatingToggle = false; }
                }

                SetButtonText(pickerButton, FormatSoundChoiceLabel(choice, systemSounds));
                pickerButton.IsEnabled = isOn;
                pickerButton.Opacity = isOn ? 1.0 : 0.42;

                var canPreview = isOn && _soundVolumeDraft > SoundFeedbackSettings.MinPlayableVolume;
                previewButton.Opacity = canPreview ? 1.0 : 0.42;
                previewButton.IsHitTestVisible = canPreview;
            });

            var rowControls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            rowControls.Children.Add(eventToggle);
            rowControls.Children.Add(pickerButton);
            rowControls.Children.Add(previewButton);

            eventsPanel.Children.Add(Row(currentEvent.DisplayTitle(), null, rowControls));
        }

        eventsPanel.Children.Add(BuildSoundDivider());

        var customHint = Label(
            L("支持 Windows 内置提示音或自定义 .wav 音频文件。", "Supports built-in Windows cues or custom .wav audio files."),
            11,
            _palette.TextMuted,
            FontWeights.Medium);
        customHint.TextWrapping = TextWrapping.Wrap;
        customHint.VerticalAlignment = VerticalAlignment.Center;

        resetDefaultsButton = ActionButton(L("恢复默认音色", "Reset Defaults"), accent: false, () =>
        {
            _lastNonNoneSoundChoices.Clear();
            _settings.Update(s => s with
            {
                SoundFeedback = s.SoundFeedback.WithDefaultEventSounds(),
            });
            SyncSoundUi(_settings.Current.SoundFeedback);
        });
        resetDefaultsButton.IsEnabled = initial.HasCustomEventSounds;

        var bottomRow = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(14, 10, 14, 10),
        };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomRow.Children.Add(customHint);
        Grid.SetColumn(resetDefaultsButton, 1);
        bottomRow.Children.Add(resetDefaultsButton);
        eventsPanel.Children.Add(bottomRow);

        // 5. 组装启用详情区 + 卡片 + 脚注
        var enabledContent = new StackPanel
        {
            Visibility = initial.IsEnabled ? Visibility.Visible : Visibility.Collapsed,
        };
        enabledContent.Children.Add(BuildSoundDivider());
        enabledContent.Children.Add(volumeRow);
        enabledContent.Children.Add(BuildSoundDivider());
        enabledContent.Children.Add(disclosureButton);
        enabledContent.Children.Add(eventsPanel);

        var cardList = new StackPanel();
        cardList.Children.Add(enableRow);
        cardList.Children.Add(enabledContent);

        var footer = Footnote(L(
            "仅在关键操作完成时播放轻柔提示音，录屏期间自动静音。",
            "Plays subtle cues when key actions finish; automatically muted during screen recording."));
        footer.Visibility = initial.IsEnabled ? Visibility.Collapsed : Visibility.Visible;

        var group = new StackPanel { Spacing = 7 };
        group.Children.Add(GroupTitle(L("操作音效", "Sound Feedback")));
        group.Children.Add(Card(cardList));
        group.Children.Add(footer);

        // 事件绑定
        enableToggle.Toggled += (_, _) =>
        {
            var isOn = enableToggle.IsOn;
            enabledContent.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
            footer.Visibility = isOn ? Visibility.Collapsed : Visibility.Visible;
            if (!isOn)
            {
                _soundFeedback?.Stop();
            }
            _settings.Update(s => s with
            {
                SoundFeedback = s.SoundFeedback with { IsEnabled = isOn },
            });
            SyncSoundUi(_settings.Current.SoundFeedback);
        };

        volumeSlider.ValueChanged += (_, args) =>
        {
            if (updatingVolumeSlider || !double.IsFinite(args.NewValue)) return;
            _soundVolumeDraft = SoundFeedbackSettings.ClampVolume(Math.Round(args.NewValue) / 100.0);
            _soundVolumeDirty = true;
            SyncSoundUi(_settings.Current.SoundFeedback);
            _soundVolumeCommitDebouncer?.Restart();
        };

        resetVolumeAction = () =>
        {
            _soundVolumeDraft = SoundFeedbackSettings.DefaultVolume;
            updatingVolumeSlider = true;
            try { volumeSlider.Value = Math.Round(_soundVolumeDraft * 100.0); }
            finally { updatingVolumeSlider = false; }
            _soundVolumeDirty = true;
            _soundVolumeCommitDebouncer?.Stop();
            CommitPendingSoundVolume();
            SyncSoundUi(_settings.Current.SoundFeedback);
        };

        disclosureButton.Click += (_, _) =>
        {
            _soundEventsExpanded = !_soundEventsExpanded;
            chevron.Glyph = _soundEventsExpanded ? Icons.ChevronDown : Icons.ChevronRight;
            eventsPanel.Visibility = _soundEventsExpanded ? Visibility.Visible : Visibility.Collapsed;
        };

        SyncSoundUi(initial);
        RegisterSearchTarget("sound_feedback", group);
        RegisterSearchTarget("sound_events", disclosureButton);
        page.Children.Add(group);
    }

    private Button CreateSoundPickerButton(
        SoundFeedbackEvent ev,
        SoundChoice initialChoice,
        IReadOnlyList<SystemSoundItem> systemSounds,
        int sectionGeneration,
        Action<SoundChoice> onSelected)
    {
        var button = ActionButton(FormatSoundChoiceLabel(initialChoice, systemSounds), accent: false, () => { });
        button.MinWidth = 148;
        button.MaxWidth = 176;
        AutomationProperties.SetName(button, L($"{ev.DisplayTitle()}音色", $"{ev.DisplayTitle()} Sound"));

        var menu = new MenuFlyout();
        var populated = false;
        menu.Opening += (_, _) =>
        {
            if (populated) return;
            populated = true;
            PopulateSoundPickerMenu(menu, systemSounds, sectionGeneration, onSelected);
        };

        button.Flyout = menu;
        return button;
    }

    private void PopulateSoundPickerMenu(
        MenuFlyout menu,
        IReadOnlyList<SystemSoundItem> systemSounds,
        int sectionGeneration,
        Action<SoundChoice> onSelected)
    {
        var curated = systemSounds.Where(static item => item.IsCurated).ToList();
        var others = systemSounds.Where(static item => !item.IsCurated).ToList();

        if (curated.Count > 0)
        {
            foreach (var item in curated)
            {
                var soundName = item.Name;
                var menuItem = new MenuFlyoutItem { Text = item.DisplayName };
                menuItem.Click += (_, _) => onSelected(SoundChoice.System(soundName));
                menu.Items.Add(menuItem);
            }
        }
        else
        {
            // 极端精简系统无 Media 目录时仍保留精选名单供选择/回退
            foreach (var entry in SoundFeedbackCatalog.CuratedWindowsSounds)
            {
                var soundName = entry.Name;
                var menuItem = new MenuFlyoutItem { Text = entry.DisplayName };
                menuItem.Click += (_, _) => onSelected(SoundChoice.System(soundName));
                menu.Items.Add(menuItem);
            }
        }

        if (others.Count > 0)
        {
            var moreSubMenu = new MenuFlyoutSubItem { Text = L("更多系统提示音", "More System Sounds") };
            foreach (var item in others)
            {
                var soundName = item.Name;
                var subItem = new MenuFlyoutItem { Text = item.DisplayName };
                subItem.Click += (_, _) => onSelected(SoundChoice.System(soundName));
                moreSubMenu.Items.Add(subItem);
            }
            menu.Items.Add(moreSubMenu);
        }

        menu.Items.Add(new MenuFlyoutSeparator());

        var chooseCustomItem = new MenuFlyoutItem { Text = L("选择自定义音频 (.wav)…", "Choose Custom Audio (.wav)…") };
        chooseCustomItem.Click += (_, _) =>
        {
            var picked = PickCustomWavSoundFile();
            if (picked is not null && !_closed && _soundSectionGeneration == sectionGeneration)
            {
                onSelected(SoundChoice.UserSound(picked));
            }
        };
        menu.Items.Add(chooseCustomItem);
    }

    private string? PickCustomWavSoundFile()
    {
        if (_closed) return null;
        // 弹窗前先缓存 HWND，防止模态消息循环期间窗口被关闭后再访问 AppWindow.Id 抛异常。
        var ownerHwnd = Hwnd;
        try
        {
            var filters = new (string Label, string Pattern)[]
            {
                (L("WAV 音频文件 (*.wav)", "WAV Audio Files (*.wav)"), "*.wav"),
            };
            var mediaDir = SoundPlayer.WindowsMediaDirectory;
            var initialDir = !string.IsNullOrWhiteSpace(mediaDir) && Directory.Exists(mediaDir)
                ? mediaDir
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

            var picked = OpenFileDialog.Choose(
                ownerHwnd,
                L("选择自定义提示音", "Choose Custom Sound"),
                filters,
                initialDir);
            if (_closed || string.IsNullOrWhiteSpace(picked)) return null;

            if (!SoundPlayer.TryLoadWavBytes(picked, out var bytes)
                || !WavVolumeScaler.TryScale(bytes, SoundFeedbackSettings.DefaultVolume, out _))
            {
                if (!_closed)
                {
                    MessageBoxes.Warn(
                        ownerHwnd,
                        L("无法使用该音频文件", "Cannot Use Audio File"),
                        L("请选择 10 MB 以内的有效 .wav 音频文件。", "Please choose a valid .wav audio file smaller than 10 MB."));
                }
                return null;
            }

            return picked;
        }
        catch (Exception error)
        {
            Log.Error("选择自定义音效文件失败", error);
            if (!_closed)
            {
                MessageBoxes.Error(
                    ownerHwnd,
                    "PastePlus",
                    L($"无法打开文件选择框：{error.Message}", $"Unable to open file picker: {error.Message}"));
            }
            return null;
        }
    }

    private static string FormatSoundChoiceLabel(SoundChoice choice, IReadOnlyList<SystemSoundItem> systemSounds)
    {
        switch (choice.Kind)
        {
            case SoundChoiceKind.None:
                return L("已关闭", "Off");
            case SoundChoiceKind.System:
            {
                var name = choice.Value ?? "";
                if (SoundFeedbackCatalog.FindCurated(name) is { } curated)
                {
                    return curated.DisplayName;
                }
                foreach (var item in systemSounds)
                {
                    if (string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return item.DisplayName;
                    }
                }
                return string.IsNullOrWhiteSpace(name) ? L("默认", "Default") : name;
            }
            case SoundChoiceKind.CoreAudioSystem:
                return L("系统默认（跨平台回退）", "System Default (Fallback)");
            case SoundChoiceKind.UserSound:
                return SoundFeedbackCatalog.FormatUserSoundDisplayName(choice.Value);
            default:
                return L("已关闭", "Off");
        }
    }

    private static string FormatSoundVolumePercent(double volume) =>
        $"{(int)Math.Round(SoundFeedbackSettings.ClampVolume(volume) * 100.0)}%";

    private Border BuildSoundDivider() => new()
    {
        Height = 1,
        Margin = new Thickness(14, 0, 0, 0),
        Background = Palette.Brush(_palette.BorderSubtle),
    };

    private void CommitPendingSoundVolume()
    {
        if (!_soundVolumeDirty) return;
        _soundVolumeDirty = false;
        var committed = SoundFeedbackSettings.ClampVolume(_soundVolumeDraft);
        if (Math.Abs(_settings.Current.SoundFeedback.Volume - committed) <= 0.0001) return;
        _settings.Update(s => s with
        {
            SoundFeedback = s.SoundFeedback with { Volume = committed },
        });
    }

    private void DetachSoundFeedbackSection()
    {
        _soundSectionGeneration++;
        _soundVolumeCommitDebouncer?.Dispose();
        _soundVolumeCommitDebouncer = null;
        CommitPendingSoundVolume();
        _soundFeedback?.Stop();
    }
}
