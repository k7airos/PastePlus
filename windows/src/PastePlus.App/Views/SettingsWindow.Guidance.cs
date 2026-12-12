using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.App.Services;
using PastePlus.Core.Settings;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private readonly HashSet<string> _expandedAdvancedSections = new(StringComparer.Ordinal);
    private readonly HashSet<string> _viewedBasicSections = new(StringComparer.Ordinal);
    private readonly HashSet<string> _viewedAdvancedSections = new(StringComparer.Ordinal);
    private bool _expandHistoryTabsEditor;
    private FrameworkElement? _pendingBringIntoView;

    private bool HasUnseenSectionBadge(string sectionKey) =>
        _settings.Current.Guidance.HasUnseenFeature(sectionKey);

    private bool IsFeatureUnseen(string featureId) =>
        _settings.Current.Guidance.IsFeatureUnseen(featureId);

    private void MarkCurrentSectionViewed(string sectionKey)
    {
        _viewedBasicSections.Add(sectionKey);
        if (_expandedAdvancedSections.Contains(sectionKey))
        {
            _viewedAdvancedSections.Add(sectionKey);
        }
    }

    /// <summary>离开当前分区或关闭设置窗口时，“看过即消”已浏览的新功能提示。</summary>
    private void DismissViewedBadges()
    {
        if (_viewedBasicSections.Count == 0 && _viewedAdvancedSections.Count == 0) return;

        var guidance = _settings.Current.Guidance;
        var toDismiss = new List<string>();
        foreach (var sectionKey in _viewedBasicSections)
        {
            toDismiss.AddRange(guidance.UnseenFeatureIds(sectionKey, isAdvanced: false));
        }
        foreach (var sectionKey in _viewedAdvancedSections)
        {
            toDismiss.AddRange(guidance.UnseenFeatureIds(sectionKey, isAdvanced: true));
        }
        _viewedBasicSections.Clear();
        _viewedAdvancedSections.Clear();

        if (toDismiss.Count > 0)
        {
            _settings.Update(s => s with { Guidance = s.Guidance.MarkFeaturesSeen(toDismiss) });
        }
    }

    private void ScheduleBringIntoView(FrameworkElement target)
    {
        _pendingBringIntoView = target;
        void Bring()
        {
            if (_closed || !ReferenceEquals(_pendingBringIntoView, target)) return;
            _pendingBringIntoView = null;
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.35 });
            if (target is Control control && control.IsTabStop)
            {
                control.Focus(FocusState.Programmatic);
            }
        }
        if (target.IsLoaded)
        {
            DispatcherQueue.TryEnqueue(Bring);
        }
        else
        {
            RoutedEventHandler? onLoaded = null;
            onLoaded = (_, _) =>
            {
                target.Loaded -= onLoaded;
                DispatcherQueue.TryEnqueue(Bring);
            };
            target.Loaded += onLoaded;
        }
    }

    private Border NewBadgePill(string? text = null)
    {
        var label = Label(text ?? "NEW", 10, _palette.Accent, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Padding = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(Math.Min(6, _palette.PillCorner)),
            Background = Palette.Brush(_palette.Accent, 0.14),
            BorderBrush = Palette.Brush(_palette.Accent, 0.45),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    private Border CustomizedCountPill(int count)
    {
        var label = Label(L($"已自定义 {count} 项", $"{count} customized"), 10, _palette.TextSecondary, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Padding = new Thickness(7, 1, 7, 1),
            CornerRadius = new CornerRadius(Math.Min(6, _palette.PillCorner)),
            Background = Palette.Brush(_palette.BgHighlight),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    private Button LinkActionButton(string text, Color foreground, Action action, string? tooltip = null)
    {
        var label = Label(text, 11, foreground, FontWeights.SemiBold);
        label.TextWrapping = TextWrapping.Wrap;
        var transparent = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(2, 1, 2, 1),
            MinHeight = 0,
            MinWidth = 0,
            BorderThickness = new Thickness(0),
            Background = transparent,
            CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            FocusVisualPrimaryBrush = Palette.Brush(_palette.Accent),
        };
        button.Resources["ButtonBackground"] = transparent;
        button.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(foreground, 0.10);
        button.Resources["ButtonBackgroundPressed"] = Palette.Brush(foreground, 0.16);
        button.Resources["ButtonBorderBrush"] = transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = transparent;
        button.Resources["ButtonBorderBrushPressed"] = transparent;
        button.Resources["ButtonForeground"] = Palette.Brush(foreground);
        button.Resources["ButtonForegroundPointerOver"] = Palette.Brush(foreground);
        button.Resources["ButtonForegroundPressed"] = Palette.Brush(foreground);
        if (!string.IsNullOrEmpty(tooltip)) ToolTipService.SetToolTip(button, tooltip);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    private Grid RowWithBadge(string title, string? description, FrameworkElement control, bool showNewBadge)
    {
        if (!showNewBadge) return Row(title, description, control);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(Label(title, 13, _palette.TextPrimary, FontWeights.Medium));
        titleRow.Children.Add(NewBadgePill());

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(titleRow);
        if (description is not null)
        {
            var detail = Label(description, 11, _palette.TextMuted, FontWeights.Medium);
            detail.TextWrapping = TextWrapping.Wrap;
            text.Children.Add(detail);
        }

        var row = new Grid { ColumnSpacing = 16, MinHeight = 46, Padding = new Thickness(14, 9, 14, 9) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
    }

    private Border BuildQuickStartBanner(AppSettings current, Action onDismissed)
    {
        var historyKey = current.HistoryHotKey.IsAssigned ? current.HistoryHotKey.ToString() : "Ctrl+Alt+V";
        var screenshotKey = current.ScreenshotHotKey.IsAssigned ? current.ScreenshotHotKey.ToString() : "Ctrl+Alt+S";

        var title = Label(L("快速上手", "Quick Start"), 14, _palette.TextPrimary, FontWeights.SemiBold);
        var dismiss = ActionButton(L("知道了", "Got it"), accent: true, () =>
        {
            _settings.Update(s => s with { Guidance = s.Guidance.DismissQuickStart() });
            onDismissed();
        });
        AutomationProperties.SetName(dismiss, L("知道了", "Got it"));

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        Grid.SetColumn(dismiss, 1);
        header.Children.Add(dismiss);

        FrameworkElement TipLine(string glyph, string chipText, string bodyText)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var icon = Glyph(glyph, 12, _palette.Accent);
            icon.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(icon);

            if (!string.IsNullOrEmpty(chipText))
            {
                var chip = new Border
                {
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
                    Background = Palette.Brush(_palette.BgHighlight),
                    BorderBrush = Palette.Brush(_palette.BorderSubtle),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Label(chipText, 11, _palette.TextSecondary, FontWeights.SemiBold),
                };
                if (chip.Child is TextBlock chipLabel) chipLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                line.Children.Add(chip);
            }

            var body = Label(bodyText, 12, _palette.TextSecondary, FontWeights.Medium);
            body.TextWrapping = TextWrapping.Wrap;
            body.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(body);
            return line;
        }

        var tips = new StackPanel { Spacing = 8 };
        tips.Children.Add(TipLine(Icons.History, historyKey, L("呼出剪贴板历史，支持搜索与收藏", "Open clipboard history to search and star items")));
        tips.Children.Add(TipLine(Icons.Image, screenshotKey, L("框选截图、标注、OCR 识别与录屏", "Capture a region, annotate, OCR, or record screen")));
        tips.Children.Add(TipLine(Icons.Info, "", L("点击系统托盘图标可打开紧凑面板；选择记录后将自动粘贴回原窗口。", "Click the tray icon for the compact panel; selecting an item auto-pastes into your active window.")));

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(header);
        stack.Children.Add(tips);

        return new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(_palette.CardCorner),
            Background = Palette.Brush(_palette.BgElevated),
            BorderBrush = Palette.Brush(_palette.Accent, 0.38),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private Border BuildUpdateMicroBanner(string currentVersion, Action onDismissed)
    {
        var normalizedVersion = SettingsGuidance.NormalizeVersion(currentVersion);
        var messageText = normalizedVersion == "0.15.2"
            ? L(
                $"已更新至 v{normalizedVersion}：焕新精简设置界面、高级选项折叠与新功能引导",
                $"Updated to v{normalizedVersion}: streamlined Settings layout, collapsible Advanced options & guidance")
            : L(
                $"已更新至 v{normalizedVersion}",
                $"Updated to v{normalizedVersion}");

        var icon = Glyph(Icons.Info, 13, _palette.Accent);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var message = Label(messageText, 12, _palette.TextPrimary, FontWeights.Medium);
        message.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(message, messageText);

        var releaseNotesLink = LinkActionButton(
            L("查看更新说明 ↗", "Release Notes ↗"),
            _palette.Accent,
            () => ExternalLinks.Open(UpdateConfig.ChangelogUri(normalizedVersion)),
            L("在浏览器中查看本次更新详情", "View release notes in browser"));

        var closeButton = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = Glyph(Icons.Close, 10, _palette.TextMuted),
            FocusVisualPrimaryBrush = Palette.Brush(_palette.Accent),
        };
        closeButton.Resources["ButtonBackground"] = Palette.Brush(_palette.BgHighlight);
        closeButton.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(_palette.BgHover);
        closeButton.Resources["ButtonBackgroundPressed"] = Palette.Brush(_palette.PressedFill);
        closeButton.Resources["ButtonBorderBrush"] = Palette.Brush(_palette.BorderSubtle);
        closeButton.Resources["ButtonBorderBrushPointerOver"] = Palette.Brush(_palette.Accent, 0.48);
        ToolTipService.SetToolTip(closeButton, L("关闭", "Dismiss"));
        AutomationProperties.SetName(closeButton, L("关闭更新提示", "Dismiss update banner"));
        closeButton.Click += (_, _) =>
        {
            _settings.Update(s => s with { Guidance = s.Guidance.DismissUpdateBanner(normalizedVersion) });
            onDismissed();
        };

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(icon);
        Grid.SetColumn(message, 1);
        grid.Children.Add(message);
        Grid.SetColumn(releaseNotesLink, 2);
        grid.Children.Add(releaseNotesLink);
        Grid.SetColumn(closeButton, 3);
        grid.Children.Add(closeButton);

        return new Border
        {
            Padding = new Thickness(12, 9, 10, 9),
            CornerRadius = new CornerRadius(_palette.CardCorner),
            Background = Palette.Brush(_palette.SelectedFill),
            BorderBrush = Palette.Brush(_palette.Accent, 0.38),
            BorderThickness = new Thickness(1),
            Child = grid,
        };
    }

    private Border BuildInlineHintBanner(string text, bool warning = false, Action? onClick = null)
    {
        var icon = Glyph(warning ? Icons.Warning : Icons.Info, 12, warning ? _palette.Warning : _palette.Accent);
        icon.VerticalAlignment = VerticalAlignment.Center;

        FrameworkElement body;
        if (onClick is not null)
        {
            body = LinkActionButton(text, warning ? _palette.Warning : _palette.Accent, onClick);
        }
        else
        {
            var label = Label(text, 11, _palette.TextSecondary, FontWeights.Medium);
            label.TextWrapping = TextWrapping.Wrap;
            label.VerticalAlignment = VerticalAlignment.Center;
            body = label;
        }

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(icon);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);

        return new Border
        {
            Margin = new Thickness(14, 0, 14, 10),
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = new CornerRadius(_palette.ControlCorner),
            Background = Palette.Brush(warning ? _palette.Warning : _palette.BgHighlight, warning ? 0.14 : 1.0),
            BorderBrush = Palette.Brush(warning ? Palette.Alpha(_palette.Warning, 0.42) : _palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    private StackPanel BuildAdvancedDrawer(
        string sectionKey,
        string summary,
        int customizedCount,
        Func<StackPanel> buildContent,
        out Action expandAndFocus)
    {
        var expanded = _expandedAdvancedSections.Contains(sectionKey);
        var hasUnseenAdvanced = _settings.Current.Guidance.HasUnseenFeature(sectionKey, isAdvanced: true);

        var chevron = Glyph(expanded ? Icons.ChevronDown : Icons.ChevronRight, 11, _palette.TextMuted);
        chevron.VerticalAlignment = VerticalAlignment.Center;

        var title = Label(L("高级设置", "Advanced"), 13, _palette.TextPrimary, FontWeights.SemiBold);
        var summaryLabel = Label(summary, 11, _palette.TextMuted, FontWeights.Medium);
        summaryLabel.TextWrapping = TextWrapping.Wrap;

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(title);
        titleStack.Children.Add(summaryLabel);

        var headerGrid = new Grid { ColumnSpacing = 10 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(chevron);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        if (hasUnseenAdvanced)
        {
            var pill = NewBadgePill(L("含新功能 · NEW", "NEW"));
            Grid.SetColumn(pill, 2);
            headerGrid.Children.Add(pill);
        }
        else if (customizedCount > 0)
        {
            var pill = CustomizedCountPill(customizedCount);
            Grid.SetColumn(pill, 2);
            headerGrid.Children.Add(pill);
        }

        var headerButton = new Button
        {
            Content = headerGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 11, 14, 11),
            CornerRadius = new CornerRadius(_palette.CardCorner),
            BorderThickness = new Thickness(1),
            FocusVisualPrimaryBrush = Palette.Brush(_palette.Accent),
        };
        void PaintHeader(bool isExpanded)
        {
            headerButton.Resources["ButtonBackground"] = Palette.Brush(_palette.BgElevated);
            headerButton.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(_palette.BgHighlight);
            headerButton.Resources["ButtonBackgroundPressed"] = Palette.Brush(_palette.BgHover);
            headerButton.Resources["ButtonBorderBrush"] = Palette.Brush(isExpanded ? Palette.Alpha(_palette.Accent, 0.35) : _palette.BorderSubtle);
            headerButton.Resources["ButtonBorderBrushPointerOver"] = Palette.Brush(_palette.Accent, 0.40);
            headerButton.Resources["ButtonBorderBrushPressed"] = Palette.Brush(_palette.Accent, 0.48);
        }
        PaintHeader(expanded);
        AutomationProperties.SetName(headerButton, L("高级设置", "Advanced"));

        var contentHost = new StackPanel
        {
            Spacing = 20,
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed,
        };

        void EnsureBuilt()
        {
            if (contentHost.Children.Count == 0)
            {
                contentHost.Children.Add(buildContent());
            }
        }

        if (expanded)
        {
            EnsureBuilt();
            _viewedAdvancedSections.Add(sectionKey);
        }

        void SetExpanded(bool nextExpanded)
        {
            expanded = nextExpanded;
            if (expanded)
            {
                _expandedAdvancedSections.Add(sectionKey);
                _viewedAdvancedSections.Add(sectionKey);
                EnsureBuilt();
            }
            else
            {
                _expandedAdvancedSections.Remove(sectionKey);
            }
            chevron.Glyph = expanded ? Icons.ChevronDown : Icons.ChevronRight;
            contentHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            PaintHeader(expanded);
        }

        headerButton.Click += (_, _) => SetExpanded(!expanded);

        var drawer = new StackPanel { Spacing = 0 };
        drawer.Children.Add(headerButton);
        drawer.Children.Add(contentHost);

        expandAndFocus = () =>
        {
            if (!expanded) SetExpanded(true);
            ScheduleBringIntoView(headerButton);
        };
        return drawer;
    }
}
