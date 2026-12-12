using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Settings;
using Windows.System;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private string _searchQuery = "";
    private bool _suppressSearchTextChanged;
    private TextBox? _searchBox;
    private Border? _searchFrame;
    private FontIcon? _searchIcon;
    private Border? _searchClearButton;
    private Border? _searchShortcutHint;
    private readonly Dictionary<string, FrameworkElement> _searchTargets = new(StringComparer.Ordinal);
    private Border? _highlightedTargetBorder;
    private Brush? _highlightedTargetOriginalBrush;
    private Thickness _highlightedTargetOriginalThickness;
    private UiTimer? _searchHighlightTimer;

    private bool IsSearching => !string.IsNullOrWhiteSpace(_searchQuery);

    private void RegisterSearchTarget(string targetId, FrameworkElement element)
    {
        if (!string.IsNullOrEmpty(targetId))
        {
            _searchTargets[targetId] = element;
        }
    }

    private void ResetSearchTargets()
    {
        ClearSearchTargetHighlight();
        _searchTargets.Clear();
    }

    private void DetachSearchResources()
    {
        ClearSearchTargetHighlight();
        _searchHighlightTimer?.Dispose();
        _searchHighlightTimer = null;
        _searchTargets.Clear();
        _searchBox = null;
        _searchFrame = null;
        _searchIcon = null;
        _searchClearButton = null;
        _searchShortcutHint = null;
    }

    private Border BuildSidebarSearchBox()
    {
        var transparent = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        var corner = Math.Min(7, _palette.ControlCorner);

        var icon = Glyph(Icons.Search, 11.5, _palette.TextMuted);
        icon.VerticalAlignment = VerticalAlignment.Center;
        _searchIcon = icon;

        var box = new TextBox
        {
            Text = _searchQuery,
            PlaceholderText = L("搜索设置…", "Search…"),
            FontSize = 12.5,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2, 0, 2),
            MinHeight = 0,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            SelectionHighlightColor = Palette.Brush(_palette.Accent),
        };
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            box.Resources["TextControlBackground" + state] = transparent;
            box.Resources["TextControlBorderBrush" + state] = transparent;
            box.Resources["TextControlForeground" + state] = Palette.Brush(_palette.TextPrimary);
            box.Resources["TextControlPlaceholderForeground" + state] = Palette.Brush(_palette.TextMuted);
        }
        AutomationProperties.SetName(box, L("搜索设置", "Search Settings"));
        _searchBox = box;

        var clearIcon = Glyph(Icons.Close, 9.5, _palette.TextMuted);
        var clearButton = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(Math.Min(5, _palette.ControlCorner)),
            Background = transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible,
            Child = clearIcon,
        };
        clearButton.PointerEntered += (_, _) =>
        {
            clearButton.Background = Palette.Brush(_palette.BgHover);
            clearIcon.Foreground = Palette.Brush(_palette.TextPrimary);
        };
        clearButton.PointerExited += (_, _) =>
        {
            clearButton.Background = transparent;
            clearIcon.Foreground = Palette.Brush(_palette.TextMuted);
        };
        clearButton.Tapped += (_, args) =>
        {
            args.Handled = true;
            ClearSearch(restoreSection: true);
        };
        ToolTipService.SetToolTip(clearButton, L("清除搜索 (Esc)", "Clear Search (Esc)"));
        AutomationProperties.SetName(clearButton, L("清除搜索", "Clear Search"));
        _searchClearButton = clearButton;

        var hintLabel = Label("Ctrl+F", 9.5, _palette.TextDim, FontWeights.Medium);
        hintLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        hintLabel.VerticalAlignment = VerticalAlignment.Center;
        var hintBadge = new Border
        {
            Padding = new Thickness(5, 1, 5, 1),
            CornerRadius = new CornerRadius(Math.Min(4, _palette.ControlCorner)),
            Background = Palette.Brush(_palette.BgElevated, 0.75),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Visible : Visibility.Collapsed,
            Child = hintLabel,
        };
        _searchShortcutHint = hintBadge;

        var trailing = new Grid { VerticalAlignment = VerticalAlignment.Center };
        trailing.Children.Add(hintBadge);
        trailing.Children.Add(clearButton);

        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(icon);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        Grid.SetColumn(trailing, 2);
        row.Children.Add(trailing);

        var frame = new Border
        {
            Height = 30,
            Margin = new Thickness(12, 0, 12, 6),
            Padding = new Thickness(9, 0, 7, 0),
            CornerRadius = new CornerRadius(corner),
            Background = Palette.Brush(_palette.BgHighlight),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            Child = row,
        };
        _searchFrame = frame;

        void UpdateAffordances()
        {
            var hasText = !string.IsNullOrEmpty(box.Text);
            var focused = box.FocusState != FocusState.Unfocused;
            clearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
            hintBadge.Visibility = !hasText && !focused ? Visibility.Visible : Visibility.Collapsed;
            frame.BorderBrush = Palette.Brush(focused ? Palette.Alpha(_palette.Accent, 0.55) : _palette.BorderSubtle);
            icon.Foreground = Palette.Brush(focused ? _palette.Accent : _palette.TextMuted);
        }

        box.GotFocus += (_, _) => UpdateAffordances();
        box.LostFocus += (_, _) => UpdateAffordances();
        box.TextChanged += (_, _) =>
        {
            if (_suppressSearchTextChanged || _closed) return;
            var wasSearching = IsSearching;
            _searchQuery = box.Text;
            UpdateAffordances();
            if (IsSearching)
            {
                if (!wasSearching)
                {
                    UpdateSidebarSelectionForSearch();
                }
                RenderSearchResults();
            }
            else if (wasSearching)
            {
                UpdateSidebarSelectionForSearch();
                ShowSection(_section, forceSidebarSync: false);
            }
        };
        box.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter && IsSearching)
            {
                var matches = SettingsSearchCatalog.Search(_searchQuery);
                if (matches.Count > 0)
                {
                    args.Handled = true;
                    JumpToSearchResult(matches[0]);
                }
            }
        };
        frame.Tapped += (_, _) => box.Focus(FocusState.Pointer);

        UpdateAffordances();
        return frame;
    }

    private void FocusSearchBox()
    {
        if (_closed || _searchBox is null) return;
        _searchBox.Focus(FocusState.Keyboard);
        _searchBox.SelectAll();
    }

    private void ClearSearch(bool restoreSection)
    {
        var wasSearching = IsSearching;
        _searchQuery = "";
        if (_searchBox is not null)
        {
            _suppressSearchTextChanged = true;
            try
            {
                _searchBox.Text = "";
            }
            finally
            {
                _suppressSearchTextChanged = false;
            }
            var focused = _searchBox.FocusState != FocusState.Unfocused;
            if (_searchClearButton is not null) _searchClearButton.Visibility = Visibility.Collapsed;
            if (_searchShortcutHint is not null) _searchShortcutHint.Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        }
        if (restoreSection && wasSearching)
        {
            UpdateSidebarSelectionForSearch();
            ShowSection(_section, forceSidebarSync: false);
        }
    }

    private void RenderSearchResults()
    {
        if (_closed) return;
        _detachPage?.Invoke();
        _detachPage = null;
        ResetSearchTargets();
        _usage = null;
        _pendingFocusAdvanced = null;
        _opacitySlider = null;
        _opacityValueLabel = null;
        _opacityResetButton = null;

        var trimmed = _searchQuery.Trim();
        var matches = SettingsSearchCatalog.Search(trimmed);

        var page = new StackPanel { Spacing = 18, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch };
        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        headerRow.Children.Add(Label(L("搜索结果", "Search Results"), 22, _palette.TextPrimary, FontWeights.SemiBold));
        var countLabel = Label(L($"{matches.Count} 项", $"{matches.Count} matches"), 11, _palette.TextMuted, FontWeights.Medium);
        countLabel.VerticalAlignment = VerticalAlignment.Bottom;
        countLabel.Margin = new Thickness(0, 0, 0, 3);
        headerRow.Children.Add(countLabel);
        page.Children.Add(headerRow);

        if (matches.Count == 0)
        {
            var badgeIcon = Glyph(Icons.Search, 20, _palette.Accent);
            var badge = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(Math.Min(12, _palette.CardCorner)),
                Background = Palette.Brush(_palette.Accent, 0.14),
                BorderBrush = Palette.Brush(_palette.Accent, 0.32),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = badgeIcon,
            };
            var emptyTitle = Label(
                L($"未找到与「{trimmed}」匹配的设置项", $"No settings matching \"{trimmed}\""),
                14,
                _palette.TextPrimary,
                FontWeights.SemiBold);
            emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
            emptyTitle.TextAlignment = TextAlignment.Center;
            emptyTitle.TextWrapping = TextWrapping.Wrap;

            var emptyHint = Label(
                L("试试搜索“毛玻璃”“透明度”“PP-OCRv6”“翻译”“自动运镜”或“配额”", "Try searching for \"opacity\", \"backdrop\", \"PP-OCRv6\", \"translation\", or \"budget\""),
                11,
                _palette.TextMuted,
                FontWeights.Medium);
            emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
            emptyHint.TextAlignment = TextAlignment.Center;
            emptyHint.TextWrapping = TextWrapping.Wrap;

            var clearBtn = ActionButton(L("清除搜索", "Clear Search"), accent: false, () => ClearSearch(restoreSection: true));
            clearBtn.HorizontalAlignment = HorizontalAlignment.Center;
            clearBtn.Margin = new Thickness(0, 4, 0, 0);

            var emptyStack = new StackPanel
            {
                Spacing = 10,
                Padding = new Thickness(20, 34, 20, 34),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            emptyStack.Children.Add(badge);
            emptyStack.Children.Add(emptyTitle);
            emptyStack.Children.Add(emptyHint);
            emptyStack.Children.Add(clearBtn);
            page.Children.Add(Card(emptyStack));
        }
        else
        {
            var list = new StackPanel();
            for (var i = 0; i < matches.Count; i++)
            {
                if (i > 0)
                {
                    list.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(14, 0, 0, 0),
                        Background = Palette.Brush(_palette.BorderSubtle),
                    });
                }
                list.Children.Add(BuildSearchResultRow(matches[i]));
            }
            page.Children.Add(Card(list));
        }

        _detail.Content = page;
        _detail.ChangeView(null, 0, null, disableAnimation: true);
    }

    private Border BuildSearchResultRow(SettingsSearchEntry entry)
    {
        var section = Array.Find(Sections, s => string.Equals(s.Key, entry.SectionId, StringComparison.OrdinalIgnoreCase))
            ?? Sections[0];

        var iconBox = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
            Background = Palette.Brush(_palette.Accent, 0.12),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Glyph(section.Glyph, 12.5, _palette.Accent),
        };

        var titleLabel = Label(entry.Title, 13, _palette.TextPrimary, FontWeights.Medium);
        titleLabel.VerticalAlignment = VerticalAlignment.Center;

        var breadcrumb = Label($"{entry.SectionTitle} › {entry.GroupTitle}", 10.5, _palette.TextMuted, FontWeights.Medium);
        breadcrumb.VerticalAlignment = VerticalAlignment.Center;

        var topLine = new Grid { ColumnSpacing = 8 };
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topLine.Children.Add(titleLabel);
        Grid.SetColumn(breadcrumb, 1);
        topLine.Children.Add(breadcrumb);

        var summaryLabel = Label(entry.Summary, 11, _palette.TextMuted, FontWeights.Medium);

        var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(topLine);
        textStack.Children.Add(summaryLabel);

        var chevron = Glyph(Icons.ChevronRight, 10, _palette.TextDim);
        chevron.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(iconBox);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(chevron);

        var transparent = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        var row = new Border
        {
            Padding = new Thickness(14, 10, 14, 10),
            Background = transparent,
            Child = grid,
        };
        row.PointerEntered += (_, _) =>
        {
            row.Background = Palette.Brush(_palette.BgHover, 0.65);
            chevron.Foreground = Palette.Brush(_palette.Accent);
        };
        row.PointerExited += (_, _) =>
        {
            row.Background = transparent;
            chevron.Foreground = Palette.Brush(_palette.TextDim);
        };
        row.Tapped += (_, args) =>
        {
            args.Handled = true;
            JumpToSearchResult(entry);
        };
        AutomationProperties.SetName(row, entry.Title);
        return row;
    }

    private void JumpToSearchResult(SettingsSearchEntry entry)
    {
        ClearSearch(restoreSection: false);
        if (entry.ExpandSoundEvents)
        {
            _soundEventsExpanded = true;
        }
        if (entry.ExpandHistoryTabs)
        {
            _expandHistoryTabsEditor = true;
        }
        if (entry.ExpandAdvanced)
        {
            _expandedAdvancedSections.Add(entry.SectionId);
        }

        var index = Array.FindIndex(Sections, s => s.Key.Equals(entry.SectionId, StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = 0;
        ShowSection(index, focusAdvanced: entry.ExpandAdvanced, targetId: entry.TargetId, forceSidebarSync: true);
    }

    private void HighlightAndBringTargetIntoView(string targetId)
    {
        if (!_searchTargets.TryGetValue(targetId, out var target)) return;
        ScheduleBringIntoView(target);

        var targetBorder = target as Border;
        if (targetBorder is null && target is StackPanel stack)
        {
            foreach (var child in stack.Children)
            {
                if (child is Border border)
                {
                    targetBorder = border;
                    break;
                }
            }
        }
        if (targetBorder is null) return;

        ClearSearchTargetHighlight();
        _highlightedTargetBorder = targetBorder;
        _highlightedTargetOriginalBrush = targetBorder.BorderBrush;
        _highlightedTargetOriginalThickness = targetBorder.BorderThickness;
        targetBorder.BorderBrush = Palette.Brush(_palette.Accent);
        targetBorder.BorderThickness = new Thickness(Math.Max(1.5, targetBorder.BorderThickness.Left));

        _searchHighlightTimer?.Dispose();
        _searchHighlightTimer = new UiTimer(DispatcherQueue, TimeSpan.FromMilliseconds(1300), ClearSearchTargetHighlight);
        _searchHighlightTimer.Restart();
    }

    private void ClearSearchTargetHighlight()
    {
        _searchHighlightTimer?.Stop();
        if (_highlightedTargetBorder is { } border)
        {
            border.BorderBrush = _highlightedTargetOriginalBrush;
            border.BorderThickness = _highlightedTargetOriginalThickness;
        }
        _highlightedTargetBorder = null;
        _highlightedTargetOriginalBrush = null;
    }
}
