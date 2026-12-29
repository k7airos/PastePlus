using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Presentation;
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
    private FrameworkElement? _searchClearButton;
    private Border? _searchShortcutHint;
    private readonly Dictionary<string, FrameworkElement> _searchTargets = new(StringComparer.Ordinal);
    private Action? _restoreHighlight;
    private UiTimer? _searchHighlightTimer;
    private readonly ImeCompositionTracker _ime = new();
    private readonly List<(SurfaceButton Row, SettingsSearchEntry Entry)> _searchRows = [];
    private int _searchActive;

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
        _searchRows.Clear();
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

        var icon = Glyph(Icons.Search, 12, _palette.TextMuted);
        icon.VerticalAlignment = VerticalAlignment.Center;
        _searchIcon = icon;

        var box = new TextBox
        {
            Text = _searchQuery,
            PlaceholderText = L("搜索设置…", "Search…"),
            FontSize = 13,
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

        var clearButton = InteractiveSurfaceButton(_palette, Glyph(Icons.Close, 10, _palette.TextMuted), () => ClearSearch(restoreSection: true),
            tone: SurfaceButtonTone.Ghost,
            width: 24,
            height: 24,
            cornerRadius: Math.Min(5, _palette.ControlCorner),
            automationName: L("清除搜索", "Clear Search"),
            tooltip: L("清除搜索 (Esc)", "Clear Search (Esc)"));
        clearButton.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;
        _searchClearButton = clearButton;

        var hintLabel = Label("Ctrl+F", 10, _palette.TextMuted, FontWeights.Medium);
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
            Height = 32,
            Margin = new Thickness(12, 12, 12, 8),
            Padding = new Thickness(9, 0, 4, 0),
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
        frame.Tapped += (_, _) => box.Focus(FocusState.Pointer);

        UpdateAffordances();
        return frame;
    }

    /// <summary>↑↓ 在结果间移动（焦点留在搜索框），Enter 跳过去；Esc 先清空搜索回到原分区，再按一次离开搜索框。</summary>
    private void HandleSearchKey(KeyRoutedEventArgs args)
    {
        var inSearch = _searchBox is not null && _root.XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), _searchBox);
        if (args.Key == VirtualKey.Escape)
        {
            if (IsSearching || !string.IsNullOrEmpty(_searchBox?.Text))
            {
                ClearSearch(restoreSection: true);
                args.Handled = true;
            }
            else if (inSearch)
            {
                _detail.Focus(FocusState.Programmatic);
                args.Handled = true;
            }
            return;
        }
        if (!inSearch || !IsSearching || _searchRows.Count == 0) return;
        switch (args.Key)
        {
            case VirtualKey.Down or VirtualKey.Up:
                _searchActive = SettingsSearchNavigation.Move(_searchActive, _searchRows.Count, args.Key == VirtualKey.Down ? 1 : -1);
                PaintSearchSelection();
                _searchRows[_searchActive].Row.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                break;
            case VirtualKey.Enter:
                JumpToSearchResult(_searchRows[_searchActive].Entry);
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    private void PaintSearchSelection()
    {
        for (var index = 0; index < _searchRows.Count; index++) _searchRows[index].Row.SetSelected(index == _searchActive);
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

        var page = new StackPanel { Spacing = 20, MaxWidth = SettingsLayout.ColumnMaxWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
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
                    list.Children.Add(SettingsDivider());
                }
                var row = BuildSearchResultRow(matches[i]);
                _searchRows.Add((row, matches[i]));
                list.Children.Add(row);
            }
            page.Children.Add(Card(list));
        }
        _searchActive = 0;
        PaintSearchSelection();

        _detail.Content = page;
        _detail.ChangeView(null, 0, null, disableAnimation: true);
    }

    private SurfaceButton BuildSearchResultRow(SettingsSearchEntry entry)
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
            Child = new LineIcon(section.Icon, 12, Palette.Brush(_palette.Accent)),
        };

        var titleLabel = Label(entry.Title, 13, _palette.TextPrimary, FontWeights.Medium);
        titleLabel.VerticalAlignment = VerticalAlignment.Center;

        var breadcrumb = Label($"{entry.SectionTitle} › {entry.GroupTitle}", 11, _palette.TextMuted, FontWeights.Medium);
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

        var transparent = Color.FromArgb(0, 0, 0, 0);
        var row = InteractiveSurfaceButton(_palette, grid, () => JumpToSearchResult(entry),
            minHeight: SettingsLayout.TallRowMinHeight,
            cornerRadius: _palette.ControlCorner,
            padding: new Thickness(SettingsLayout.RowInset, SettingsLayout.RowPadding, SettingsLayout.RowInset, SettingsLayout.RowPadding),
            pressScale: 1,
            automationName: entry.Title,
            contentHorizontalAlignment: HorizontalAlignment.Stretch,
            customPainter: (palette, hover, _, selected) => (selected ? palette.SelectedFill : hover ? palette.BgHover : transparent, transparent, 0),
            stateHook: (palette, hover, _, selected) => chevron.Foreground = Palette.Brush(hover || selected ? palette.Accent : palette.TextDim));
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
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

        ClearSearchTargetHighlight();
        // 设置组高亮它的卡片；单行、按钮这类目标直接高亮自己。
        var element = target is StackPanel stack && stack.Children.OfType<Border>().FirstOrDefault() is { } card ? card : target;
        _restoreHighlight = Highlight(element);
        if (_restoreHighlight is null) return;

        _searchHighlightTimer?.Dispose();
        _searchHighlightTimer = new UiTimer(DispatcherQueue, TimeSpan.FromMilliseconds(1300), ClearSearchTargetHighlight);
        _searchHighlightTimer.Restart();
    }

    /// <summary>Accent 12% 底色加 1.5 描边；返回还原方法。</summary>
    private Action? Highlight(FrameworkElement element)
    {
        var stroke = Palette.Brush(_palette.Accent, 0.60);
        var fill = Palette.Brush(_palette.Accent, 0.12);
        var thickness = new Thickness(1.5);
        switch (element)
        {
            case Border border:
                var (borderBack, borderBrush, borderWidth) = (border.Background, border.BorderBrush, border.BorderThickness);
                // 卡片保留自己的底色，强调色叠在上面。
                border.Background = Palette.Brush(Palette.OpaqueComposite(Palette.Alpha(_palette.Accent, 0.12), Palette.OpaqueComposite(_palette.BgElevated, _palette.BgBase)));
                border.BorderBrush = stroke;
                border.BorderThickness = thickness;
                return () => (border.Background, border.BorderBrush, border.BorderThickness) = (borderBack, borderBrush, borderWidth);
            case Grid grid:
                var (gridBack, gridBrush, gridWidth, gridCorner) = (grid.Background, grid.BorderBrush, grid.BorderThickness, grid.CornerRadius);
                (grid.Background, grid.BorderBrush, grid.BorderThickness, grid.CornerRadius) = (fill, stroke, thickness, new CornerRadius(_palette.ControlCorner));
                return () => (grid.Background, grid.BorderBrush, grid.BorderThickness, grid.CornerRadius) = (gridBack, gridBrush, gridWidth, gridCorner);
            case StackPanel panel:
                var (panelBack, panelBrush, panelWidth, panelCorner) = (panel.Background, panel.BorderBrush, panel.BorderThickness, panel.CornerRadius);
                (panel.Background, panel.BorderBrush, panel.BorderThickness, panel.CornerRadius) = (fill, stroke, thickness, new CornerRadius(_palette.ControlCorner));
                return () => (panel.Background, panel.BorderBrush, panel.BorderThickness, panel.CornerRadius) = (panelBack, panelBrush, panelWidth, panelCorner);
            case Control control:
                var (oldBrush, oldWidth) = (control.BorderBrush, control.BorderThickness);
                control.BorderBrush = stroke;
                control.BorderThickness = thickness;
                return () => (control.BorderBrush, control.BorderThickness) = (oldBrush, oldWidth);
            default:
                return null;
        }
    }

    private void ClearSearchTargetHighlight()
    {
        _searchHighlightTimer?.Stop();
        _restoreHighlight?.Invoke();
        _restoreHighlight = null;
    }
}
