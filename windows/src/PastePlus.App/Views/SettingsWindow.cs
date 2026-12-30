using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Records;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;
using PastePlus.Native.Lifecycle;
using PastePlus.Native.Input;
using PastePlus.Native.Windowing;
using PastePlus.Updates;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 设置窗口，布局对应 mac 版 SettingsPanelView：左侧精简侧栏（置顶搜索、分区导航、单行版本号与帮助菜单页脚），
/// 右侧是分区标题和一组组“设置卡片”。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private const long MB = 1024 * 1024;
    private const int WindowWidth = SettingsLayout.WindowWidth;
    private const int WindowHeight = SettingsLayout.WindowHeight;
    private const int SidebarWidth = SettingsLayout.SidebarWidth;
    private const double SettingsNavHeight = 32;
    /// <summary>设置行里路径最多显示的字数，超过从中间省略。</summary>
    private const int PathCharacters = 40;

    private enum SidebarGroup { Preferences, Features, System }

    private sealed record Section(string Key, SidebarGroup Group, string TitleZh, string TitleEn, string Icon)
    {
        public string Title => L(TitleZh, TitleEn);
    }

    // 3 组 10 分区：偏好（通用、外观、快捷键）、功能（面板、历史与存储、同步、截图、录屏、AI 与 Agent）、系统（关于与支持）。
    // 快速操作已并入「快捷键 › 高级设置」；Windows 不需要 mac 的「权限」分区。
    private static readonly Section[] Sections =
    [
        new("general", SidebarGroup.Preferences, "通用", "General", LineIcons.Settings),
        new("theme", SidebarGroup.Preferences, "外观", "Appearance", LineIcons.Palette),
        new("hotkeys", SidebarGroup.Preferences, "快捷键", "Shortcuts", LineIcons.Keyboard),
        new("panels", SidebarGroup.Features, "面板", "Panels", LineIcons.Panels),
        new("storage", SidebarGroup.Features, "历史与存储", "History & Storage", LineIcons.Storage),
        new("sync", SidebarGroup.Features, "同步", "Sync", LineIcons.Sync),
        new("screenshot", SidebarGroup.Features, "截图", "Screenshot", LineIcons.Capture),
        new("recording", SidebarGroup.Features, "录屏", "Recording", LineIcons.Video),
        new("agents", SidebarGroup.Features, "AI 与 Agent", "AI & Agents", LineIcons.Sparkles),
        new("support", SidebarGroup.System, "关于与支持", "About & Support", LineIcons.Help),
    ];

    private readonly SettingsService _settings;
    private readonly HistoryService _history;
    private readonly UpdateService? _updates;
    private readonly SyncController _sync;
    private readonly AppPaths _paths;
    private readonly Action _restartForUpdate;
    private readonly Action<string> _moveData;
    private readonly Grid _root = new();
    private Palette _palette = Palette.Paper;
    private ThemeColorSelection? _renderedColorSelection;
    private Grid? _sidebar;
    private readonly List<Action> _navSelectionUpdaters = [];
    private Slider? _opacitySlider;
    private TextBlock? _opacityValueLabel;
    private Border? _opacityResetButton;
    private bool _updatingOpacitySlider;
    private readonly SurfaceOpacityEditState _opacityEditState = new();
    private readonly Debouncer _opacityCommitDebouncer;
    private ScrollViewer _detail = null!;
    private int _section;
    private Action? _detachPage;
    private Action? _pendingFocusAdvanced;
    private (bool IsPaletteChip, ThemeStyle Style, ThemeColorSelection Selection)? _pendingThemeKeyboardFocus;
    private UiTimer? _versionTimer;
    private bool _closed;
    private readonly Action _quit;

    /// <param name="restartForUpdate">由 App 提供：先关闭托盘图标和数据库，再重启完成更新。</param>
    /// <param name="moveData">由 App 提供：记下新的数据位置并重启，重启后在打开数据库之前移动数据。</param>
    /// <param name="quit">由 App 提供：退出应用（托盘图标隐藏后从通用页退出）。</param>
    public SettingsWindow(SettingsService settings, HistoryService history, UpdateService? updates, SyncController sync, AppPaths paths, Action restartForUpdate, Action<string> moveData, Action quit)
    {
        _quit = quit;
        _restartForUpdate = restartForUpdate;
        _moveData = moveData;
        _settings = settings;
        _history = history;
        _updates = updates;
        _sync = sync;
        _paths = paths;
        _opacityCommitDebouncer = new Debouncer(DispatcherQueue, TimeSpan.FromMilliseconds(150), CommitPendingOpacity);
        Content = _root;
        // 输入法组词时一律不拦；确认框打开时键盘只归它；然后是撤销（Ctrl+Z）、搜索（Ctrl+F、↑↓、Enter、Esc）。
        _ime.Attach(_root);
        _root.PreviewKeyDown += (_, args) =>
        {
            if (_root.XamlRoot is { } xamlRoot && _ime.IsComposing(FocusManager.GetFocusedElement(xamlRoot))) return;
            var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
            if (HandleOverlayKey(args, ctrl)) return;
            if (args.Key == VirtualKey.F && ctrl)
            {
                FocusSearchBox();
                args.Handled = true;
                return;
            }
            HandleSearchKey(args);
        };

        // 记录数随复制、删除、清理变化，“历史与存储”页的统计要跟着刷新。
        EventHandler onHistoryChanged = (_, _) => DispatcherQueue.TryEnqueue(UpdateUsage);
        _history.Changed += onHistoryChanged;
        this.WhenClosed(() =>
        {
            _closed = true;
            FlushPendingOpacity(allowWhenClosed: true);
            DismissViewedBadges();
            _history.Changed -= onHistoryChanged;
            _detachPage?.Invoke();
            _detachPage = null;
            DetachSearchResources();
            _navSelectionUpdaters.Clear();
            _sidebar = null;
            _opacitySlider = null;
            _opacityValueLabel = null;
            _opacityResetButton = null;
            _pendingThemeKeyboardFocus = null;
            _opacityCommitDebouncer.Dispose();
            _versionTimer?.Dispose();
            _versionTimer = null;
            _noticeTimer?.Dispose();
            _noticeTimer = null;
            _noticeUndo = null;
        });

        Title = L("PastePlus 设置", "PastePlus Settings");
        PlaceOnDisplay(CursorDisplay(), WindowWidth, WindowHeight);
        AppWindow.SetIcon(AppInfo.IconPath);
    }

    private nint Hwnd => Win32Interop.GetWindowFromWindowId(AppWindow.Id);

    /// <summary>设置窗口是否就是用户正在用的前台窗口。</summary>
    public bool IsInUse => WindowHelper.IsForeground(Hwnd);

    /// <summary>
    /// 最小化或被别的窗口挡住时带回最前。在哪块屏幕上点设置，就在哪块屏幕上打开：
    /// 窗口开在别的屏幕时移过来，已经在这块屏幕上就留在用户摆好的位置。
    /// </summary>
    public void BringForward()
    {
        var presenter = AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped
            ? AppWindow.Presenter.As<OverlappedPresenter>()
            : null;
        if (presenter?.State == OverlappedPresenterState.Minimized) presenter.Restore();
        var display = CursorDisplay();
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).DisplayId.Value != display.DisplayId.Value)
        {
            var maximized = presenter?.State == OverlappedPresenterState.Maximized;
            if (maximized) presenter!.Restore();
            var scale = WindowHelper.ScaleFor(Hwnd);
            PlaceOnDisplay(display, AppWindow.Size.Width / scale, AppWindow.Size.Height / scale);
            if (maximized) presenter!.Maximize();
        }
        WindowHelper.BringToForeground(Hwnd);
    }

    public void ApplyTheme(AppSettings settings)
    {
        if (_closed) return;
        var style = settings.ThemeStyle;
        var committedOpacity = settings.SurfaceOpacityFor(style);
        if (!_opacityEditState.SyncExternal(style, committedOpacity))
        {
            // 用户正在拖动同一形态的不透明度滑块，保留实时本地预览并避免回写拉扯滑块。
            return;
        }
        var palette = Palette.For(settings);
        var sameSelection = _renderedColorSelection == settings.ThemeColorSelection;
        if (_root.Children.Count > 0 && sameSelection && palette == _palette) return;
        if (_root.Children.Count > 0
            && sameSelection
            && palette.Style == _palette.Style
            && palette.PaletteId == _palette.PaletteId
            && palette.IsDark == _palette.IsDark)
        {
            ApplyOpacityInPlace(palette, updateSliderValue: true);
            return;
        }
        _opacityCommitDebouncer.Stop();
        _palette = palette;
        _renderedColorSelection = settings.ThemeColorSelection;
        Build();
        WindowHelper.UseDarkTitleBar(Hwnd, _palette.IsDark);
    }

    public void ApplyTheme(AppTheme _) => ApplyTheme(_settings.Current);

    private void ApplyOpacityInPlace(Palette palette, bool updateSliderValue)
    {
        _palette = palette;
        ApplyWindowBackdrop(this, _root, _palette);
        if (_sidebar is not null) SetSolidBackground(_sidebar, _palette.BgSidebar);
        var opacity = _palette.SurfaceOpacity;
        var isCustom = Math.Abs(opacity - ThemeSurfaceOpacity.DefaultOpacity(_palette.Style)) >= 0.005;
        if (_opacityValueLabel is not null) _opacityValueLabel.Text = FormatSurfaceOpacity(opacity);
        if (_opacityResetButton is not null)
        {
            SetResetButtonEnabled(_opacityResetButton, isCustom);
        }
        if (updateSliderValue && _opacitySlider is not null)
        {
            var targetValue = Math.Round(opacity * 100);
            if (Math.Abs(_opacitySlider.Value - targetValue) > 1e-6)
            {
                _updatingOpacitySlider = true;
                try { _opacitySlider.Value = targetValue; }
                finally { _updatingOpacitySlider = false; }
            }
        }
    }

    private void CommitPendingOpacity() => CommitPendingOpacity(allowWhenClosed: false);

    private void CommitPendingOpacity(bool allowWhenClosed)
    {
        if (_closed && !allowWhenClosed) return;
        if (!_opacityEditState.TryTakeCommit(out var style, out var opacity)) return;
        _settings.Update(s => s.WithSurfaceOpacity(style, opacity));
    }

    private void FlushPendingOpacity(bool allowWhenClosed = false)
    {
        _opacityCommitDebouncer.Stop();
        CommitPendingOpacity(allowWhenClosed);
    }

    public void ApplyLanguage()
    {
        if (_closed) return;
        Title = L("PastePlus 设置", "PastePlus Settings");
        Build();
    }

    /// <summary>按分区名打开（命令行 <c>--settings 录屏</c> 或 <c>--settings recording</c>）；找不到就停在当前页。</summary>
    public void ShowSection(string title)
    {
        var trimmed = title.Trim();
        var expandAdvanced = false;
        var targetKey = trimmed.ToLowerInvariant() switch
        {
            "theme" or "主题" or "主題" or "appearance" or "外观" or "外觀" => "theme",
            "quick-actions" or "自定义快捷键" or "快速操作" => "hotkeys",
            "shortcuts" => "hotkeys",
            "ai" or "agent" => "agents",
            "history" => "storage",
            "about" or "updates" or "diagnostics" or "诊断" or "診斷" => "support",
            _ => null,
        };
        if (trimmed.Equals("quick-actions", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("自定义快捷键", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("快速操作", StringComparison.OrdinalIgnoreCase))
        {
            _expandedAdvancedSections.Add("hotkeys");
            expandAdvanced = true;
        }
        var index = targetKey is not null
            ? Array.FindIndex(Sections, section => section.Key.Equals(targetKey, StringComparison.OrdinalIgnoreCase))
            : Array.FindIndex(Sections, section =>
                section.Key.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || section.Title.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || section.TitleZh.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || section.TitleEn.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            ClearSearch(restoreSection: false);
            ShowSection(index, focusAdvanced: expandAdvanced, forceSidebarSync: true);
        }
    }

    /// <summary>托盘“检查更新”打开设置时，直接显示“关于与支持”页里的更新卡片。</summary>
    public void ShowUpdates()
    {
        ShowSection("support");
        if (_updates is not null) _ = _updates.CheckAndDownloadAsync();
    }

    private static DisplayArea CursorDisplay()
    {
        var (x, y) = WindowHelper.CursorPosition();
        return DisplayArea.GetFromPoint(new PointInt32(x, y), DisplayAreaFallback.Nearest);
    }

    /// <summary>放到指定屏幕中间。宽高是与缩放无关的尺寸，按那块屏幕的缩放换算，放不下时缩到工作区以内。</summary>
    private void PlaceOnDisplay(DisplayArea display, double width, double height)
    {
        var area = display.WorkArea;
        // 先移过去，才能读到那块屏幕的缩放比例。
        AppWindow.Move(new PointInt32(area.X, area.Y));
        var scale = Math.Max(0.5, WindowHelper.ScaleFor(Hwnd));
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped)
        {
            var presenter = AppWindow.Presenter.As<OverlappedPresenter>();
            presenter.PreferredMinimumWidth = (int)(SettingsLayout.MinimumWidth * scale);
            presenter.PreferredMinimumHeight = (int)(SettingsLayout.MinimumHeight * scale);
        }
        var frame = SettingsLayout.CenteredFrame(area.X, area.Y, area.Width, area.Height, width, height, scale);
        AppWindow.MoveAndResize(new RectInt32(frame.X, frame.Y, frame.Width, frame.Height));
    }

    // ───────────── 框架 ─────────────

    private void Build()
    {
        _renderedColorSelection = _settings.Current.ThemeColorSelection;
        _sidebar = null;
        _opacitySlider = null;
        _opacityValueLabel = null;
        _opacityResetButton = null;
        _root.Children.Clear();
        _clearDialog = null;
        _confirmDialog = null;
        _root.ColumnDefinitions.Clear();
        _root.Resources.Clear();
        _root.RequestedTheme = _palette.ElementTheme;
        ApplyWindowBackdrop(this, _root, _palette);
        // 轻量样式：开关、勾选框、强调按钮等系统控件的强调色换成主题的 accent。
        ApplySystemControlTheme(_root, _palette);
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarWidth) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var divider = new Border { Background = Palette.Brush(_palette.Border) };
        Grid.SetColumn(divider, 1);
        // 可以聚焦：搜索框第二次按 Esc 时焦点移到这里。
        _detail = new ScrollViewer { Padding = new Thickness(24, 24, 24, 28), IsTabStop = true };
        Grid.SetColumn(_detail, 2);
        _sidebar = BuildSidebar();
        _root.Children.Add(_sidebar);
        _root.Children.Add(divider);
        _root.Children.Add(_detail);
        // 换主题会重建界面，还没过期的撤销条继续留着。
        if (_notice is not null) _root.Children.Add(_notice);
        if (IsSearching)
        {
            UpdateSidebarSelectionForSearch();
            RenderSearchResults();
        }
        else
        {
            ShowSection(_section);
        }
    }

    private void UpdateSidebarSelectionForSearch()
    {
        foreach (var update in _navSelectionUpdaters)
        {
            update();
        }
    }

    private Grid BuildSidebar()
    {
        _navSelectionUpdaters.Clear();
        var sidebar = new Grid { Background = new SolidColorBrush(_palette.BgSidebar) };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        sidebar.Children.Add(BuildSidebarSearchBox());

        var nav = new StackPanel { Spacing = 2, Padding = new Thickness(10, 2, 10, 8) };
        SidebarGroup? lastGroup = null;
        for (var i = 0; i < Sections.Length; i++)
        {
            var section = Sections[i];
            if (lastGroup != section.Group)
            {
                var headerText = section.Group switch
                {
                    SidebarGroup.Preferences => L("偏好", "Preferences"),
                    SidebarGroup.Features => L("功能", "Features"),
                    _ => L("系统", "System"),
                };
                var header = Label(headerText, 10, _palette.TextMuted, FontWeights.SemiBold);
                header.Margin = new Thickness(10, lastGroup is null ? 2 : 12, 10, 2);
                nav.Children.Add(header);
                lastGroup = section.Group;
            }
            nav.Children.Add(NavItem(i));
        }
        var navScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = nav,
        };
        Grid.SetRow(navScroller, 1);
        sidebar.Children.Add(navScroller);

        var footer = BuildSidebarFooter();
        Grid.SetRow(footer, 2);
        sidebar.Children.Add(footer);
        return sidebar;
    }

    private Grid BuildSidebarFooter()
    {
        var transparent = Palette.Brush(Color.FromArgb(0, 0, 0, 0));

        var versionText = Label(AppInfo.VersionLabel, 11, _palette.TextMuted, FontWeights.Medium);
        versionText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        versionText.VerticalAlignment = VerticalAlignment.Center;

        Border? betaBadge = null;
        var pillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pillContent.Children.Add(versionText);
        if (AppInfo.IsBeta)
        {
            var betaLabel = Label("BETA", 10, _palette.TextPrimary, FontWeights.Bold);
            betaLabel.VerticalAlignment = VerticalAlignment.Center;
            betaBadge = new Border
            {
                Padding = new Thickness(5, 1, 5, 1),
                CornerRadius = new CornerRadius(Math.Min(6, _palette.PillCorner)),
                Background = Palette.Brush(_palette.Accent, 0.14),
                VerticalAlignment = VerticalAlignment.Center,
                Child = betaLabel,
            };
            pillContent.Children.Add(betaBadge);
        }

        var copied = false;
        SurfaceButton versionPill = null!;
        void PaintLabel(bool highlighted)
        {
            versionText.Text = copied ? L("已复制版本号", "Copied Version") : AppInfo.VersionLabel;
            versionText.Foreground = Palette.Brush(copied ? _palette.Accent : highlighted ? _palette.TextPrimary : _palette.TextMuted);
            if (betaBadge is not null) betaBadge.Visibility = copied ? Visibility.Collapsed : Visibility.Visible;
        }
        void Copy()
        {
            try
            {
                var data = new DataPackage();
                data.SetText(AppInfo.VersionLabel);
                Clipboard.SetContent(data);
                copied = true;
                PaintLabel(highlighted: false);
                _versionTimer?.Restart();
            }
            catch (Exception error) { Log.Error("复制版本号失败", error); }
        }
        versionPill = InteractiveSurfaceButton(_palette, pillContent, Copy,
            tone: SurfaceButtonTone.Ghost,
            minHeight: 24,
            cornerRadius: Math.Min(6, _palette.ControlCorner),
            padding: new Thickness(6, 4, 6, 4),
            automationName: L($"版本 {AppInfo.VersionLabel}", $"Version {AppInfo.VersionLabel}"),
            tooltip: L("点击复制版本号", "Click to copy version"),
            stateHook: (_, hover, _, _) => PaintLabel(hover));
        versionPill.HorizontalAlignment = HorizontalAlignment.Left;
        versionPill.VerticalAlignment = VerticalAlignment.Center;
        PaintLabel(highlighted: false);
        _versionTimer?.Dispose();
        _versionTimer = new UiTimer(DispatcherQueue, TimeSpan.FromSeconds(1.3), () =>
        {
            copied = false;
            PaintLabel(highlighted: false);
        });

        return new Grid
        {
            Padding = new Thickness(12, 8, 12, 12),
            Children = { versionPill },
        };
    }

    private SurfaceButton NavItem(int index)
    {
        var section = Sections[index];
        var hasUnseenBadge = HasUnseenSectionBadge(section.Key)
            || (section.Key == "support" && _updates?.State.Status is UpdateStatus.Available or UpdateStatus.ReadyToRestart);
        var navCorner = Math.Min(7, _palette.ControlCorner);
        var icon = new LineIcon(section.Icon, 14, Palette.Brush(_palette.TextMuted)) { Margin = new Thickness(2) };
        var text = Label(section.Title, 13, _palette.TextSecondary, FontWeights.Normal);
        text.VerticalAlignment = VerticalAlignment.Center;

        var content = new Grid { ColumnSpacing = 9, VerticalAlignment = VerticalAlignment.Center };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(icon);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        // BETA 标记和“有新功能”的小圆点可以同时出现。
        var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (section.Key is "agents" or "sync") marks.Children.Add(NewBadgePill("BETA"));
        if (hasUnseenBadge) marks.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Palette.Brush(_palette.Accent), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(marks, 2);
        content.Children.Add(marks);

        var showStyleBar = _palette.Style is ThemeStyle.Cyberpunk or ThemeStyle.Brutalism;
        var barRadius = Math.Min(_palette.AccentBarWidth / 2, _palette.ControlCorner);
        var selectionBar = new Rectangle
        {
            Width = _palette.AccentBarWidth,
            Height = 15,
            RadiusX = barRadius,
            RadiusY = barRadius,
            Fill = AccentGradient(_palette),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-7, 0, 0, 0),
        };
        var layout = new Grid();
        layout.Children.Add(selectionBar);
        layout.Children.Add(content);

        var transparent = Color.FromArgb(0, 0, 0, 0);
        // 常态和选中都不描边：选中是强调色底加字重，悬停是浅底。
        var item = InteractiveSurfaceButton(_palette, layout, () =>
            {
                ClearSearch(restoreSection: false);
                ShowSection(index, forceSidebarSync: true);
            },
            minHeight: SettingsNavHeight,
            cornerRadius: navCorner,
            padding: new Thickness(10, 4, 10, 4),
            automationName: section.Title,
            contentHorizontalAlignment: HorizontalAlignment.Stretch,
            customPainter: (palette, hover, _, selected) => (selected ? palette.SelectedFill : hover ? palette.BgHighlight : transparent, transparent, 0),
            stateHook: (_, _, _, _) => { });
        // 系统按钮默认靠左、按内容定宽；选中底和点击范围要占满整行。
        item.HorizontalAlignment = HorizontalAlignment.Stretch;
        void Paint()
        {
            var selected = !IsSearching && index == _section;
            icon.Foreground = Palette.Brush(selected ? _palette.Accent : _palette.TextMuted);
            text.Foreground = Palette.Brush(selected ? _palette.TextPrimary : _palette.TextSecondary);
            text.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            selectionBar.Visibility = selected && showStyleBar ? Visibility.Visible : Visibility.Collapsed;
            item.SetSelected(selected);
        }
        _navSelectionUpdaters.Add(Paint);
        Paint();
        return item;
    }

    private void ShowSection(int index, bool focusAdvanced = false, string? targetId = null, bool forceSidebarSync = false)
    {
        var sectionChanged = index != _section && _root.Children.Count > 0;
        if (sectionChanged)
        {
            FlushPendingOpacity();
            DismissViewedBadges();
            _pendingThemeKeyboardFocus = null;
        }
        _section = index;
        if ((sectionChanged || forceSidebarSync) && _root.Children.Count > 0)
        {
            // 侧栏的选中状态（及看过即消红点）跟着变：只重建侧栏。
            _root.Children.RemoveAt(0);
            _sidebar = BuildSidebar();
            _root.Children.Insert(0, _sidebar);
        }
        _detachPage?.Invoke();
        _detachPage = null;
        ResetSearchTargets();
        _pendingFocusAdvanced = null;
        _opacitySlider = null;
        _opacityValueLabel = null;
        _opacityResetButton = null;

        var section = Sections[index];
        MarkCurrentSectionViewed(section.Key);
        var page = new StackPanel { Spacing = 20, MaxWidth = SettingsLayout.ColumnMaxWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
        var heading = Label(section.Title, 22, _palette.TextPrimary, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 2);
        if (section.Key is "agents" or "sync")
        {
            var beta = NewBadgePill("BETA");
            beta.VerticalAlignment = VerticalAlignment.Center;
            page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { heading, beta } });
        }
        else page.Children.Add(heading);
        switch (section.Key)
        {
            case "general": BuildGeneral(page); break;
            case "theme": BuildTheme(page); break;
            case "screenshot": BuildScreenshot(page); break;
            case "panels": BuildPanels(page); break;
            case "storage": BuildStorage(page); break;
            case "sync": BuildSync(page); break;
            case "recording": BuildRecording(page); break;
            case "hotkeys": BuildHotKeys(page); break;
            case "agents": BuildAgents(page); break;
            case "support": BuildSupport(page); break;
        }
        _detail.Content = page;
        if (!string.IsNullOrEmpty(targetId) && _searchTargets.ContainsKey(targetId))
        {
            HighlightAndBringTargetIntoView(targetId);
        }
        else if (focusAdvanced && _pendingFocusAdvanced is not null)
        {
            _pendingFocusAdvanced();
        }
        else
        {
            _detail.ChangeView(null, 0, null, disableAnimation: true);
        }
    }

    // ───────────── 各分区 ─────────────

    private void BuildGeneral(StackPanel page)
    {
        var current = _settings.Current;

        Border? topBanner = null;
        void RemoveTopBanner()
        {
            if (topBanner is not null)
            {
                page.Children.Remove(topBanner);
                topBanner = null;
            }
        }
        if (!current.Guidance.QuickStartDismissed)
        {
            topBanner = BuildQuickStartBanner(current, RemoveTopBanner);
            page.Children.Add(topBanner);
        }
        else if (current.Guidance.ShouldShowUpdateBanner(AppInfo.Version))
        {
            topBanner = BuildUpdateMicroBanner(AppInfo.Version, RemoveTopBanner);
            page.Children.Add(topBanner);
        }

        PastePlus.Core.Localization.AppLanguage[] languageOptions =
        [
            PastePlus.Core.Localization.AppLanguage.System,
            PastePlus.Core.Localization.AppLanguage.ZhHans,
            PastePlus.Core.Localization.AppLanguage.ZhHant,
            PastePlus.Core.Localization.AppLanguage.En,
        ];
        var selectedLanguageIndex = Math.Max(0, Array.IndexOf(languageOptions, current.Language));

        // 与 mac 通用页相同：有「打开设置」快捷键才能隐藏图标；隐藏后在这里退出。
        var openSettingsKey = current.OpenSettingsHotKey;
        Grid quitRow = Row(L("退出 PastePlus", "Quit PastePlus"), L("图标隐藏后，从这里退出应用", "With the icon hidden, quit the app from here"),
            ActionButton(L("退出", "Quit"), accent: false, _quit));
        StackPanel basicGroup = null!;
        var trayToggle = Toggle(current.ShowTrayIcon, on =>
        {
            _settings.Update(s => s with { ShowTrayIcon = on });
            SetGroupRowVisibility(basicGroup, quitRow, !_settings.Current.ShowTrayIcon);
        });
        trayToggle.IsEnabled = openSettingsKey.IsAssigned;
        FrameworkElement trayControl = trayToggle;
        if (!openSettingsKey.IsAssigned)
        {
            var setShortcut = ActionButton(L("设置快捷键 →", "Set Shortcut →"), accent: false, () =>
                ShowSection(Array.FindIndex(Sections, section => section.Key == "hotkeys"), targetId: "open_settings_shortcut", forceSidebarSync: true));
            setShortcut.VerticalAlignment = VerticalAlignment.Center;
            trayControl = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { setShortcut, trayToggle } };
        }
        var trayRow = Row(L("显示托盘图标", "Show Tray Icon"),
            openSettingsKey.IsAssigned
                ? L($"关闭后按 {openSettingsKey} 打开设置，也可以从历史面板进入", $"When off, press {openSettingsKey} to open Settings, or open it from the history panel")
                : L("要隐藏图标，先给「打开设置」设一个快捷键", "To hide the icon, set a shortcut for Open Settings first"),
            trayControl);

        basicGroup = Group(L("基本", "Basic"), null,
            Row(L("语言", "Language"), null,
                Segmented([L("跟随系统", "System"), "简体中文", "繁體中文", "English"], selectedLanguageIndex,
                    index => _settings.Update(s => s with { Language = languageOptions[index] }),
                    minItemWidth: 48,
                    commitAfterSlide: true),
                help: L("默认跟随系统语言，可随时切换简繁中文或英文。", "Follows system language by default; switch anytime.")),
            Row(L("开机自动启动", "Launch at Startup"), null, Toggle(AutoStart.IsEnabled, on =>
            {
                try { AutoStart.SetEnabled(on); }
                catch (Exception error) { Log.Error("设置开机自启失败", error); }
            }), help: L("登录 Windows 后在托盘中静默运行。", "Start silently in the system tray when you sign in to Windows.")),
            trayRow,
            quitRow);
        SetGroupRowVisibility(basicGroup, quitRow, !current.ShowTrayIcon);
        RegisterSearchTarget("show_menu_bar_icon", trayRow);
        RegisterSearchTarget("general_basic", basicGroup);
        page.Children.Add(basicGroup);

        BuildSoundFeedbackGroup(page);

        var exportRow = FolderRow(
            L("图片与下载位置", "Images & Downloads"),
            current.ExportDirectoryPath,
            L("选择图片与下载保存位置", "Choose Images & Downloads Folder"),
            () => _settings.Current.ExportDirectoryPath,
            path => _settings.Update(s => s with { ExportDirectoryPath = path }));
        var imageFormatRow = RowWithBadge(
            L("图片导出格式", "Image Export Format"),
            null,
            Segmented(
                ["PNG", "JPEG"],
                current.ImageExportFormat == ImageExportFormat.Jpeg ? 1 : 0,
                index => _settings.Update(s => s with { ImageExportFormat = index == 1 ? ImageExportFormat.Jpeg : ImageExportFormat.Png })),
            showNewBadge: IsFeatureUnseen(FeatureBadgeCatalog.ImageExportFormatId),
            help: L("仅用于保存或下载图片（截图、钉图、拼图、历史下载），不影响复制粘贴。", "Applies only when saving or downloading images (screenshots, pins, collages, history downloads); copy and paste are unchanged."));
        RegisterSearchTarget("image_export_format", imageFormatRow);
        var fileSavingGroup = GroupWithHelp(
            L("文件保存", "File Saving"),
            L("应用于截图保存、钉图保存、历史下载、拼图与二维码导出；不影响剪贴板复制粘贴。", "Applies to saved screenshots, pins, history downloads, collages, and QR exports; clipboard copy & paste are unaffected."),
            null,
            exportRow,
            imageFormatRow,
            BuildMarkdownExportRow(current));
        RegisterSearchTarget("general_file_saving", fileSavingGroup);
        page.Children.Add(fileSavingGroup);
    }

    /// <summary>选文件夹的一行：当前路径写在标题下面（从中间省略），右边是恢复默认和“更改…”。</summary>
    private Grid FolderRow(
        string title,
        string initialPath,
        string pickerTitle,
        Func<string> currentPath,
        Action<string> applyPath,
        string? help = null)
    {
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var row = Row(title, " ", controls, help: help);
        var detail = DetailOf(row);

        Border resetButton = null!;
        void Refresh(string configured)
        {
            var custom = !string.IsNullOrWhiteSpace(configured);
            if (detail is not null)
            {
                detail.Text = custom ? SettingsLayout.MiddleTruncate(configured, PathCharacters) : L("默认（下载）", "Default (Downloads)");
                ToolTipService.SetToolTip(detail, custom ? configured : ExportPaths.SystemDownloads());
            }
            resetButton.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        }

        resetButton = IconButton(_palette, Icons.Refresh, L("恢复默认（下载）", "Reset to Default (Downloads)"), () =>
        {
            applyPath("");
            Refresh("");
        });
        AutomationProperties.SetName(resetButton, L("恢复默认（下载）", "Reset to Default (Downloads)"));

        var changeButton = ActionButton(L("更改…", "Change…"), accent: false, () =>
        {
            try
            {
                var start = currentPath() is { Length: > 0 } saved ? saved : ExportPaths.SystemDownloads();
                if (FolderDialog.Choose(Hwnd, pickerTitle, start, L("保存到这里", "Save Here")) is not { } picked) return;
                applyPath(picked);
                Refresh(picked);
            }
            catch (Exception error)
            {
                Log.Error("选择保存位置失败", error);
                ShowError(L($"无法打开文件夹选择框：{error.Message}", $"Unable to open folder picker: {error.Message}"));
            }
        });

        changeButton.MinWidth = 88;
        controls.Children.Add(resetButton);
        controls.Children.Add(changeButton);
        Refresh(initialPath);
        return row;
    }

    private void BuildTheme(StackPanel page)
    {
        var current = _settings.Current;
        var currentStyle = current.ThemeStyle;
        var currentSelection = current.ThemeColorSelection;
        var systemPrefersDark = Palette.SystemPrefersDark();

        // 第一层：5 张主题形态卡片（默认现代 / 流光玻璃 / 赛博朋克 / 像素背包 / 粗野主义）
        var styleCards = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        var styleCardViews = new List<SurfaceButton>(Palette.Styles.Count);
        var selectedStyleIndex = -1;
        for (var i = 0; i < Palette.Styles.Count; i++)
        {
            var info = Palette.Styles[i];
            var rememberedSelection = current.ColorSelectionFor(info.Style);
            var previewPalette = Palette.For(
                info.Style,
                rememberedSelection,
                ThemeSurfaceOpacity.DefaultOpacity(info.Style),
                systemPrefersDark);
            var isSelectedStyle = currentStyle == info.Style;
            if (isSelectedStyle) selectedStyleIndex = i;
            var card = ThemeStyleCard(info, previewPalette, selected: isSelectedStyle);
            styleCardViews.Add(card);
            styleCards.Children.Add(card);
        }
        var styleColumns = BindResponsiveGrid(styleCards, styleCardViews, wideBreakpoint: 460, wideColumns: 3, narrowColumns: 2);
        BindSingleSelectGroup(styleCardViews, selectedStyleIndex, styleColumns, nextIndex =>
        {
            var targetStyle = Palette.Styles[nextIndex].Style;
            if (_settings.Current.ThemeStyle == targetStyle)
            {
                styleCardViews[nextIndex].Focus(FocusState.Keyboard);
                return;
            }
            _pendingThemeKeyboardFocus = (IsPaletteChip: false, Style: targetStyle, Selection: default);
            SwitchThemeStyleDeferred(targetStyle);
        });

        var styleGroup = new StackPanel { Spacing = 8 };
        styleGroup.Children.Add(GroupHeader(L("主题形态", "Theme Style")));
        styleGroup.Children.Add(styleCards);
        RegisterSearchTarget("theme_style", styleGroup);
        page.Children.Add(styleGroup);

        // 第二层：当前形态的配色胶囊（平铺无外框，支持跟随系统 + 该形态内全部配色，基于真实 SurfaceButton 支持键盘与焦点环）
        var availablePalettes = currentStyle.AvailablePalettes();
        var chipViews = new List<SurfaceButton>(availablePalettes.Count + 1);
        var chipSelections = new List<ThemeColorSelection>(availablePalettes.Count + 1);
        if (availablePalettes.Count > 1)
        {
            var chips = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            var selectedChipIndex = -1;

            if (currentStyle.TryGetSystemPalettes(out var lightId, out var darkId))
            {
                var lightDef = Palette.ForPalette(lightId);
                var darkDef = Palette.ForPalette(darkId);
                if (currentSelection.IsSystem) selectedChipIndex = chipViews.Count;
                var systemChip = ThemePaletteChip(
                    L("跟随系统", "System"),
                    selected: currentSelection.IsSystem,
                    BuildSplitPaletteSwatch(lightDef, darkDef),
                    ThemeColorSelection.System);
                chipViews.Add(systemChip);
                chipSelections.Add(ThemeColorSelection.System);
                chips.Children.Add(systemChip);
            }

            foreach (var paletteId in availablePalettes)
            {
                var sample = Palette.ForPalette(paletteId);
                var selection = ThemeColorSelection.Of(paletteId);
                var isSelectedChip = currentSelection == selection;
                if (isSelectedChip) selectedChipIndex = chipViews.Count;
                var chip = ThemePaletteChip(
                    sample.DisplayName,
                    selected: isSelectedChip,
                    BuildSolidPaletteSwatch(sample),
                    selection);
                chipViews.Add(chip);
                chipSelections.Add(selection);
                chips.Children.Add(chip);
            }

            var chipColumns = BindResponsiveGrid(chips, chipViews, wideBreakpoint: 440, wideColumns: Math.Min(4, chipViews.Count), narrowColumns: 2);
            BindSingleSelectGroup(chipViews, selectedChipIndex, chipColumns, nextIndex =>
            {
                var targetSelection = chipSelections[nextIndex];
                if (_settings.Current.ThemeColorSelection == targetSelection)
                {
                    chipViews[nextIndex].Focus(FocusState.Keyboard);
                    return;
                }
                _pendingThemeKeyboardFocus = (IsPaletteChip: true, Style: currentStyle, Selection: targetSelection);
                SwitchThemePaletteDeferred(targetSelection);
            });

            var paletteGroup = new StackPanel { Spacing = 8 };
            paletteGroup.Children.Add(GroupHeader(L("配色方案", "Color Scheme")));
            paletteGroup.Children.Add(chips);
            RegisterSearchTarget("theme_palette", paletteGroup);
            page.Children.Add(paletteGroup);
        }

        // 第三层：合并「表面不透明度」与「晾衣杆软硬度」为「质感与物理」分组卡片（对齐 macOS afdc061）
        var opacity = current.CurrentSurfaceOpacity;
        var isCustomOpacity = current.IsCustomSurfaceOpacity;
        _opacityEditState.SyncExternal(currentStyle, opacity);

        var slider = new Slider
        {
            Minimum = 50,
            Maximum = 100,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 10,
            Width = 136,
            Value = Math.Round(opacity * 100),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // 保留 theme-switch-regression.ps1 依赖的 UIA 名称（^不透明度$|^Opacity$）
        AutomationProperties.SetName(slider, L("不透明度", "Opacity"));
        slider.ValueChanged += (_, e) =>
        {
            if (_updatingOpacitySlider || _closed) return;
            var latest = _settings.Current;
            var activeStyle = latest.ThemeStyle;
            if (!_opacityEditState.TryStagePercent(activeStyle, e.NewValue, out var stepped)) return;
            // 拖动时只做本窗口原地画刷预览，避免高频落盘与跨窗口反复重建导致面板闪烁；
            // 停顿 150ms 或松开鼠标/按键后再统一持久化并刷新其它面板。
            ApplyOpacityInPlace(Palette.For(activeStyle, latest.ThemeColorSelection, stepped), updateSliderValue: false);
            _opacityCommitDebouncer.Restart();
        };
        slider.PointerCaptureLost += (_, _) => FlushPendingOpacity();
        slider.KeyUp += (_, _) => FlushPendingOpacity();

        var valueLabel = Label(FormatSurfaceOpacity(opacity), 11, _palette.TextSecondary, FontWeights.Medium);

        var resetButton = SliderResetButton(L("恢复默认", "Reset to Default"), () =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed) return;
                _opacityCommitDebouncer.Stop();
                _opacityEditState.CancelPending();
                _settings.Update(s => s.ResetSurfaceOpacity(s.ThemeStyle));
            }));
        // 保留 theme-switch-regression.ps1 依赖的 UIA 名称（^恢复默认$|^Reset to Default$）
        AutomationProperties.SetName(resetButton, L("恢复默认", "Reset to Default"));
        SetResetButtonEnabled(resetButton, isCustomOpacity);

        _opacitySlider = slider;
        _opacityValueLabel = valueLabel;
        _opacityResetButton = resetButton;

        var control = SliderSlot(slider, valueLabel, resetButton);

        var opacityRow = Row(
            L("表面不透明度", "Surface Opacity"),
            null,
            control,
            help: L(
                "非晾衣架面板在半透明时自动呈现原生系统毛玻璃，各形态独立记忆。",
                "Non-clothesline panels enable native frosted glass when translucent; saved per style."));
        var surfaceGroup = Group(L("面板质感", "Panel Surface"), null, opacityRow);
        RegisterSearchTarget("theme_opacity", surfaceGroup);
        page.Children.Add(surfaceGroup);

        BuildPanelBackdropGroup(
            page,
            _settings.Current.PanelBackdrop,
            next => _settings.Update(s => s with { PanelBackdrop = next }));

        if (_pendingThemeKeyboardFocus is { } focusTarget)
        {
            _pendingThemeKeyboardFocus = null;
            if (focusTarget.IsPaletteChip && focusTarget.Style == currentStyle)
            {
                var chipIdx = chipSelections.IndexOf(focusTarget.Selection);
                if (chipIdx >= 0 && chipIdx < chipViews.Count) FocusKeyboardWhenReady(chipViews[chipIdx]);
            }
            else if (!focusTarget.IsPaletteChip)
            {
                var styleIdx = -1;
                for (var i = 0; i < Palette.Styles.Count; i++)
                {
                    if (Palette.Styles[i].Style == focusTarget.Style)
                    {
                        styleIdx = i;
                        break;
                    }
                }
                if (styleIdx >= 0 && styleIdx < styleCardViews.Count) FocusKeyboardWhenReady(styleCardViews[styleIdx]);
            }
        }
    }

    private Func<int> BindResponsiveGrid(Grid grid, IReadOnlyList<FrameworkElement> items, double wideBreakpoint, int wideColumns, int narrowColumns)
    {
        var currentColumns = 0;
        void Layout(double width)
        {
            var columns = Math.Max(1, width >= wideBreakpoint ? wideColumns : narrowColumns);
            if (columns == currentColumns) return;
            currentColumns = columns;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var column = 0; column < columns; column++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            var rows = (items.Count + columns - 1) / columns;
            for (var row = 0; row < rows; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            for (var index = 0; index < items.Count; index++)
            {
                Grid.SetRow(items[index], index / columns);
                Grid.SetColumn(items[index], index % columns);
            }
        }
        var initialWidth = _detail.ActualWidth > 0 ? _detail.ActualWidth - 56 : WindowWidth - SidebarWidth - 56;
        Layout(initialWidth);
        grid.SizeChanged += (_, args) => Layout(args.NewSize.Width);
        return () => Math.Max(1, currentColumns);
    }

    private static string FormatSurfaceOpacity(double opacity) =>
        $"{(int)Math.Round(ThemeSurfaceOpacity.ClampedOpacity(opacity) * 100)}%";

    private void SwitchThemeStyleDeferred(ThemeStyle targetStyle)
    {
        // 延后到下一次消息循环再切形态，避免在 Click / PreviewKeyDown 冒泡期间销毁当前按钮与父容器。
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            if (_settings.Current.ThemeStyle == targetStyle) return;
            FlushPendingOpacity();
            _settings.Update(s => s with { ThemeStyle = targetStyle });
        });
    }

    private void SwitchThemePaletteDeferred(ThemeColorSelection selection)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            if (_settings.Current.ThemeColorSelection == selection) return;
            FlushPendingOpacity();
            _settings.Update(s => s.WithThemeColorSelection(selection));
        });
    }

    /// <summary>第一层主题形态卡片：三个色块 + 勾选徽章 + 形态名称/副标题 + 预览条；基于真实 SurfaceButton 支持键盘 Tab/方向键与焦点环。</summary>
    private SurfaceButton ThemeStyleCard(Palette.StyleInfo info, Palette sample, bool selected)
    {
        var swatchCorner = Math.Min(4, sample.ControlCorner);
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var color in new[] { sample.Accent, sample.AccentSecondary, sample.BgHighlight })
        {
            swatches.Children.Add(new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(swatchCorner),
                Background = Palette.Brush(color),
                BorderBrush = Palette.Brush(sample.Border),
                BorderThickness = new Thickness(1),
            });
        }

        var badge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(Math.Min(6, sample.ControlCorner)),
            Background = Palette.Brush(selected ? sample.Accent : sample.BgHighlight),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = selected
                ? Glyph(Icons.Check, 10, sample.AccentForeground)
                : new Ellipse { Width = 5, Height = 5, Fill = Palette.Brush(sample.TextDim) },
        };
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.Children.Add(swatches);
        Grid.SetColumn(badge, 1);
        topRow.Children.Add(badge);

        var nameLabel = Label(info.DisplayName, 14, sample.TextPrimary, FontWeights.SemiBold);
        if (sample.UsesMonospaceLabels) nameLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        var subtitleLabel = Label(info.DisplaySubtitle, 11, sample.TextMuted, FontWeights.Medium);
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(nameLabel);
        titles.Children.Add(subtitleLabel);

        var stripCorner = Math.Min(2, sample.ControlCorner);
        var preview = new Grid { Height = 4, ColumnSpacing = 4 };
        preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        preview.Children.Add(new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(stripCorner),
            Background = Palette.Brush(sample.Accent),
        });
        var strip = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(stripCorner),
            Background = Palette.Brush(sample.BgHighlight),
        };
        Grid.SetColumn(strip, 1);
        preview.Children.Add(strip);

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(topRow);
        content.Children.Add(titles);
        content.Children.Add(preview);
        var baseBorder = selected ? Palette.Brush(sample.Accent) : Palette.CardBorderBrush(sample, false, false);
        var card = new Border
        {
            MinHeight = 86,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(sample.CardCorner),
            Background = sample.Style == ThemeStyle.Glass
                ? Palette.GlassWindowBackdropBrush(sample, hasNativeAcrylic: false)
                : Palette.Brush(Color.FromArgb(0xFF, sample.BgBase.R, sample.BgBase.G, sample.BgBase.B)),
            BorderBrush = baseBorder,
            BorderThickness = new Thickness(selected ? sample.SelectionBorderWidth : 1),
            Child = content,
        };

        var transparent = Color.FromArgb(0, 0, 0, 0);
        SurfaceButton button = null!;
        button = InteractiveSurfaceButton(
            _palette,
            card,
            () =>
            {
                if (_settings.Current.ThemeStyle == info.Style) return;
                if (button.FocusState != FocusState.Unfocused)
                {
                    _pendingThemeKeyboardFocus = (IsPaletteChip: false, Style: info.Style, Selection: default);
                }
                SwitchThemeStyleDeferred(info.Style);
            },
            tone: SurfaceButtonTone.Ghost,
            cornerRadius: sample.CardCorner,
            padding: new Thickness(0),
            pressScale: Palette.CapsulePressScale,
            // 保留 theme-switch-regression.ps1 依赖的精确 UIA 名称（如 ^流光玻璃$|^Liquid Glass$）；选中态通过 UIA SelectionItem / ItemStatus 暴露。
            automationName: info.DisplayName,
            tooltip: selected
                ? L("当前主题形态", "Current theme style")
                : L($"切换到{info.DisplayName}", $"Switch to {info.DisplayName}"),
            selected: selected,
            contentHorizontalAlignment: HorizontalAlignment.Stretch,
            contentVerticalAlignment: VerticalAlignment.Stretch,
            customPainter: (_, _, _, _) => (transparent, transparent, 0),
            stateHook: (_, hover, pressed, isSelected) =>
            {
                card.BorderBrush = isSelected
                    ? Palette.Brush(sample.Accent)
                    : hover || pressed
                        ? Palette.Brush(sample.Accent, 0.55)
                        : baseBorder;
            });
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        return button;
    }

    /// <summary>第二层配色方案胶囊：左侧色块 + 配色名 + 右侧勾选，基于真实 SurfaceButton 支持键盘 Tab/方向键与焦点环。</summary>
    private SurfaceButton ThemePaletteChip(string title, bool selected, FrameworkElement swatch, ThemeColorSelection selection)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        swatch.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(swatch);

        var label = Label(title, 12, selected ? _palette.TextPrimary : _palette.TextSecondary, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        if (selected)
        {
            var check = Glyph(Icons.Check, 10, _palette.Accent);
            check.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(check, 2);
            row.Children.Add(check);
        }

        SurfaceButton button = null!;
        button = InteractiveSurfaceButton(
            _palette,
            row,
            () =>
            {
                if (_settings.Current.ThemeColorSelection == selection) return;
                if (button.FocusState != FocusState.Unfocused)
                {
                    _pendingThemeKeyboardFocus = (IsPaletteChip: true, Style: _settings.Current.ThemeStyle, Selection: selection);
                }
                SwitchThemePaletteDeferred(selection);
            },
            minHeight: 36,
            cornerRadius: _palette.ControlCorner,
            padding: new Thickness(10, 7, 10, 7),
            pressScale: Palette.CapsulePressScale,
            // 保留 theme-switch-regression.ps1 依赖的精确 UIA 名称（如 ^晨雾微光$|^Morning Paper$）；选中态通过 UIA SelectionItem / ItemStatus 暴露。
            automationName: title,
            selected: selected,
            contentHorizontalAlignment: HorizontalAlignment.Stretch,
            customPainter: (palette, hover, pressed, isSelected) => isSelected
                ? (palette.SelectedFill, palette.Accent, palette.SelectionBorderWidth)
                : (pressed ? palette.PressedFill : hover ? palette.BgHover : palette.BgHighlight,
                    hover || pressed ? palette.Border : palette.BorderSubtle, 1),
            stateHook: (palette, hover, _, isSelected) =>
            {
                label.Foreground = Palette.Brush(isSelected || hover ? palette.TextPrimary : palette.TextSecondary);
            });
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        return button;
    }

    private Border BuildSolidPaletteSwatch(Palette sample)
    {
        var dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        dots.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Palette.Brush(sample.Accent) });
        dots.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = Palette.Brush(sample.AccentSecondary) });
        return new Border
        {
            Width = 24,
            Height = 18,
            CornerRadius = new CornerRadius(Math.Min(5, _palette.ControlCorner)),
            Background = Palette.Brush(Color.FromArgb(0xFF, sample.BgBase.R, sample.BgBase.G, sample.BgBase.B)),
            BorderBrush = Palette.Brush(_palette.Border, 0.65),
            BorderThickness = new Thickness(1),
            Child = dots,
        };
    }

    private Border BuildSplitPaletteSwatch(Palette lightDef, Palette darkDef)
    {
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new Border
        {
            Background = Palette.Brush(Color.FromArgb(0xFF, lightDef.BgBase.R, lightDef.BgBase.G, lightDef.BgBase.B)),
            Child = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = Palette.Brush(lightDef.Accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var right = new Border
        {
            Background = Palette.Brush(Color.FromArgb(0xFF, darkDef.BgBase.R, darkDef.BgBase.G, darkDef.BgBase.B)),
            Child = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = Palette.Brush(darkDef.Accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(right, 1);
        split.Children.Add(left);
        split.Children.Add(right);

        return new Border
        {
            Width = 24,
            Height = 18,
            CornerRadius = new CornerRadius(Math.Min(5, _palette.ControlCorner)),
            BorderBrush = Palette.Brush(_palette.Border, 0.65),
            BorderThickness = new Thickness(1),
            Child = split,
        };
    }

    private void BuildHotKeys(StackPanel page)
    {
        var current = _settings.Current;
        var status = Label("", 12, _palette.TextMuted, FontWeights.SemiBold);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(4, 0, 4, 0);
        status.Visibility = Visibility.Collapsed;

        // 单独的 Print Screen 默认归 Windows 截图工具，提示用户去系统设置里关闭；这里不替用户改系统设置。
        var printScreenHint = BuildInlineHintBanner(
            L("Print Screen 目前由 Windows 截图工具使用。关闭系统设置里的「使用 Print Screen 键打开屏幕捕获」，再重启 PastePlus 即可生效 →", "Windows Snipping Tool currently uses Print Screen. Turn off \"Use the Print screen key to open screen capture\" in Windows Settings, then restart PastePlus →"),
            warning: true,
            onClick: SystemPrintScreenKey.OpenSystemSettings);
        printScreenHint.Margin = new Thickness(0);
        void RefreshPrintScreenHint()
        {
            var latest = _settings.Current;
            var used = HotKeyAssignment.Slots(latest).Any(slot => slot.IsGlobal && HotKeyAssignment.Get(latest, slot).IsBarePrintScreen);
            printScreenHint.Visibility = used && SystemPrintScreenKey.IsTakenBySystem ? Visibility.Visible : Visibility.Collapsed;
        }
        RefreshPrintScreenHint();

        Action? refreshAnnotationOverrideHint = null;
        // 与 mac 相同：后设置的生效，同一作用域内原来所在的位置自动清空；截图快捷键不能被占用。
        FrameworkElement Box(HotKeySlot slot, bool allowsSingleKey = false)
        {
            var box = new HotKeyBox(HotKeyAssignment.Get(_settings.Current, slot), allowsSingleKey, allowsPrintScreen: slot.IsGlobal, palette: _palette);
            // 录到不能用的按键时，原因写在框外的状态行里。
            box.Rejected += (_, reason) => ShowStatus(reason, _palette.Danger);
            box.Changed += (_, key) =>
            {
                var result = HotKeyAssignment.Assign(_settings.Current, slot, key);
                if (result.BlockedBy is { } blocker)
                {
                    box.SetValue(HotKeyAssignment.Get(_settings.Current, slot));
                    ShowStatus(L($"{key} 已用作「{blocker.Title}」快捷键，不能重复使用。", $"{key} is already assigned to {blocker.Title} and cannot be reused."), _palette.Danger);
                    return;
                }
                _settings.Update(_ => result.Settings);
                refreshAnnotationOverrideHint?.Invoke();
                RefreshPrintScreenHint();
                var toolConflict = slot.IsScreenshotPanelSlot
                    ? HotKeyAssignment.ConflictingAnnotationToolTitle(key)
                    : null;
                if (result.Cleared.Count == 0)
                {
                    if (toolConflict is not null)
                    {
                        ShowStatus(L(
                            $"{key} 已设为「{slot.Title}」，截图时将优先执行该动作（覆盖标注工具「{toolConflict}」的默认单键）。",
                            $"Assigned {key} to {slot.Title}. During capture it takes priority over the default {toolConflict} tool key."), _palette.Warning);
                    }
                    else
                    {
                        status.Visibility = Visibility.Collapsed;
                    }
                    return;
                }
                var titles = string.Join(L("、", ", "), result.Cleared.Select(other => L($"「{HotKeyAssignment.Title(_settings.Current, other)}」", HotKeyAssignment.Title(_settings.Current, other))));
                _hotKeyStatus = toolConflict is not null
                    ? L(
                        $"{key} 改给了「{slot.Title}」，已清除{titles}上的相同快捷键；截图时将优先执行该动作（覆盖标注工具「{toolConflict}」的默认单键）。",
                        $"Assigned {key} to {slot.Title} and cleared it from {titles}. During capture it takes priority over the default {toolConflict} tool key.")
                    : L($"{key} 改给了「{slot.Title}」，已清除{titles}上的相同快捷键。", $"Assigned {key} to {slot.Title} and cleared it from {titles}.");
                _hotKeyStatusColor = _palette.Warning;
                ShowSection(_section); // 刷新被清空的那几行
            };
            return box.Element;
        }
        void ShowStatus(string text, Windows.UI.Color color)
        {
            _hotKeyStatus = text;
            _hotKeyStatusColor = color;
            status.Text = text;
            status.Foreground = Palette.Brush(color);
            status.Visibility = Visibility.Visible;
        }
        if (_hotKeyStatus is { } pending)
        {
            status.Text = pending;
            status.Foreground = Palette.Brush(_hotKeyStatusColor);
            status.Visibility = Visibility.Visible;
            _hotKeyStatus = null;
        }

        var winVRow = Row(
            L("用 Win+V 打开历史面板", "Open History with Win+V"),
            L("代替系统剪贴板历史", "Replaces Windows clipboard history"),
            Toggle(current.TakeOverWinV, on => _settings.Update(s => s with { TakeOverWinV = on })),
            help: L("关闭后立即恢复系统剪贴板历史；上面的快捷键照常可用。Win+V 由系统保留，打开后 PastePlus 会在后台监听键盘来接管它，只处理 Win+V，不记录任何按键。以管理员身份运行的窗口在前台时，仍会打开系统剪贴板。个别安全软件可能会提示。", "Turn off to restore Windows clipboard history at once; the shortcut above keeps working. Windows reserves Win+V, so PastePlus listens to the keyboard in the background to take it over. It only handles Win+V and never records keystrokes. When an app running as administrator is in front, Windows clipboard history still opens. Some security software may show a notice."));
        RegisterSearchTarget("win_v_takeover", winVRow);
        var clipboardShortcutsGroup = Group(L("全局 · 剪贴板", "Global · Clipboard"), null,
            Row(L("打开历史面板", "Open History"), null, Box(HotKeySlot.History)),
            winVRow,
            Row(L("粘贴为纯文本", "Paste as Plain Text"), null, Box(HotKeySlot.PastePlainText),
                help: L("将当前系统剪贴板中的文本去除样式后直接粘贴到前台应用。", "Strip styling from the current clipboard text and paste directly into the frontmost app.")),
            Row(L("顺序粘贴下一项", "Paste Next in Queue"), null, Box(HotKeySlot.PasteQueueNext),
                help: L("从历史多选创建的粘贴队列里弹出下一项并粘贴到当前应用。", "Pop and paste the next item from an active sequential paste queue.")));
        RegisterSearchTarget("global_shortcuts", clipboardShortcutsGroup);
        page.Children.Add(clipboardShortcutsGroup);

        var captureShortcutsGroup = Group(L("全局 · 截图与录屏", "Global · Capture & Recording"), null,
            Row(L("区域截图", "Screenshot"), null, Box(HotKeySlot.Screenshot)),
            Row(L("识别文字", "OCR"), null, Box(HotKeySlot.Ocr)),
            Row(L("截图翻译（直接翻译）", "Screenshot Translate (Direct)"), null, Box(HotKeySlot.Translate)),
            Row(L("区域录屏（直接录屏）", "Record Region (Direct)"), null, Box(HotKeySlot.Record)),
            Row(L("切换贴图穿透", "Toggle Pin Click-Through"), null, Box(HotKeySlot.PinClickThroughToggle),
                help: L("切换所有已打开贴图的鼠标点击穿透状态（默认 Ctrl+Alt+Shift+P）。", "Toggle mouse click-through for all open pins (default Ctrl+Alt+Shift+P).")));
        RegisterSearchTarget("global_shortcuts_capture", captureShortcutsGroup);
        page.Children.Add(captureShortcutsGroup);
        page.Children.Add(printScreenHint);

        var openSettingsRow = Row(L("打开设置", "Open Settings"),
            L("在任何应用里打开这个窗口，再按一次收起", "Opens this window from any app; press again to close it"),
            Box(HotKeySlot.OpenSettings));
        RegisterSearchTarget("open_settings_shortcut", openSettingsRow);
        page.Children.Add(Group(
            L("全局 · 待办与拼图", "Global · Todos & Collage"),
            L("F1–F24 与 Print Screen 支持单键绑定，按 Backspace 清空。", "F1–F24 and Print Screen work solo; press Backspace to clear."),
            Row(L("待办", "Todos"), null, Box(HotKeySlot.Todo)),
            Row(L("拼图", "Collage"), null, Box(HotKeySlot.Collage)),
            openSettingsRow));
        if (current.ScreenshotQuickPresets.Count > 0)
        {
            var presetRows = current.ScreenshotQuickPresets
                .Select(preset => (FrameworkElement)Row(preset.DisplayTitle, null, Box(new HotKeySlot(HotKeySlotKind.ScreenshotQuickPreset, preset.Id))))
                .ToArray();
            page.Children.Add(Group(L("快速截图预设快捷键", "Quick Capture Preset Shortcuts"), null, presetRows));
        }
        page.Children.Add(BuildInlineHintBanner(
            L("在「截图」页管理快速截图预设的动作、输出样式与保存位置 →", "Manage quick capture preset actions, styling, and save locations in Screenshot →"),
            onClick: () => ShowSection("screenshot")));
        page.Children.Add(status);

        var defaults = new AppSettings();
        var shortcutsCustomizedCount =
            (current.PinHotKey != defaults.PinHotKey ? 1 : 0)
            + (current.FavoriteHotKey != defaults.FavoriteHotKey ? 1 : 0)
            + (current.PinDoubleClickAction != defaults.PinDoubleClickAction ? 1 : 0)
            + (current.CopyHotKey != defaults.CopyHotKey ? 1 : 0)
            + (current.ScreenshotSaveHotKey != defaults.ScreenshotSaveHotKey ? 1 : 0)
            + (current.ScreenshotLongCaptureHotKey != defaults.ScreenshotLongCaptureHotKey ? 1 : 0)
            + (current.ScreenshotOcrHotKey != defaults.ScreenshotOcrHotKey ? 1 : 0)
            + (current.ScreenshotTranslateHotKey != defaults.ScreenshotTranslateHotKey ? 1 : 0)
            + (current.ScreenshotRecordHotKey != defaults.ScreenshotRecordHotKey ? 1 : 0)
            + (current.ScreenshotColorPickerHotKey != defaults.ScreenshotColorPickerHotKey ? 1 : 0)
            + (current.PreviousRegionHotKey != defaults.PreviousRegionHotKey ? 1 : 0)
            + (current.NextRegionHotKey != defaults.NextRegionHotKey ? 1 : 0)
            + current.QuickActions.Count;

        bool HasAnyCustomShortcutSetting(AppSettings s) =>
            s.HistoryHotKey != defaults.HistoryHotKey
            || s.ScreenshotHotKey != defaults.ScreenshotHotKey
            || s.OcrHotKey != defaults.OcrHotKey
            || s.TranslateHotKey != defaults.TranslateHotKey
            || s.RecordHotKey != defaults.RecordHotKey
            || s.TodoHotKey != defaults.TodoHotKey
            || s.CollageHotKey != defaults.CollageHotKey
            || s.PinClickThroughToggleHotKey != defaults.PinClickThroughToggleHotKey
            || s.PasteQueueNextHotKey != defaults.PasteQueueNextHotKey
            || s.PastePlainTextHotKey != defaults.PastePlainTextHotKey
            || s.OpenSettingsHotKey != defaults.OpenSettingsHotKey
            || s.PinHotKey != defaults.PinHotKey
            || s.FavoriteHotKey != defaults.FavoriteHotKey
            || s.PinDoubleClickAction != defaults.PinDoubleClickAction
            || s.CopyHotKey != defaults.CopyHotKey
            || s.ScreenshotSaveHotKey != defaults.ScreenshotSaveHotKey
            || s.ScreenshotLongCaptureHotKey != defaults.ScreenshotLongCaptureHotKey
            || s.ScreenshotOcrHotKey != defaults.ScreenshotOcrHotKey
            || s.ScreenshotTranslateHotKey != defaults.ScreenshotTranslateHotKey
            || s.ScreenshotRecordHotKey != defaults.ScreenshotRecordHotKey
            || s.ScreenshotColorPickerHotKey != defaults.ScreenshotColorPickerHotKey
            || s.PreviousRegionHotKey != defaults.PreviousRegionHotKey
            || s.NextRegionHotKey != defaults.NextRegionHotKey;

        page.Children.Add(BuildAdvancedDrawer(
            "hotkeys",
            null,
            shortcutsCustomizedCount,
            () =>
            {
                var latest = _settings.Current;
                var advanced = new StackPanel { Spacing = 20 };

                var inPanelGroup = GroupWithHelp(
                    L("面板内快捷键", "In-Panel Shortcuts"),
                    L("只在历史面板或截图标注时生效。", "Active inside the history panel or screenshot annotation."),
                    null,
                    Row(L("钉到屏幕", "Pin to Screen"), null, Box(HotKeySlot.Pin)),
                    Row(L("收藏／取消收藏", "Star / Unstar"), null, Box(HotKeySlot.Favorite)));
                RegisterSearchTarget("in_panel_shortcuts", inPanelGroup);
                advanced.Children.Add(inPanelGroup);

                Button? resetDefaultsButton = null;
                var pinDoubleClickActions = PinDoubleClickPolicy.All;
                var pinDoubleClickIndex = Math.Max(0, Array.IndexOf(pinDoubleClickActions, latest.PinDoubleClickAction));
                var pinDoubleClickChoice = Choice(
                    pinDoubleClickActions.Select(action => action.DisplayTitle()).ToArray(),
                    pinDoubleClickIndex,
                    index =>
                    {
                        _settings.Update(s => s with { PinDoubleClickAction = pinDoubleClickActions[index] });
                        if (resetDefaultsButton is not null)
                        {
                            resetDefaultsButton.Visibility = HasAnyCustomShortcutSetting(_settings.Current)
                                ? Visibility.Visible
                                : Visibility.Collapsed;
                        }
                    });
                AutomationProperties.SetName(pinDoubleClickChoice, L("钉图双击动作", "Pin Double-Click Action"));
                var pinDoubleClickRow = Row(
                    L("双击", "Double-Click"),
                    L("左键双击钉图时执行的动作，右键菜单会同步标注", "Action on double-clicking a pin; shown in its context menu"),
                    pinDoubleClickChoice);
                var pinGroup = Group(L("钉图", "Pins"), null, pinDoubleClickRow);
                RegisterSearchTarget("shortcuts_pin_double_click", pinDoubleClickRow);
                advanced.Children.Add(pinGroup);

                var annotationConflictBanner = BuildInlineHintBanner("", warning: true);
                annotationConflictBanner.Margin = new Thickness(16, 10, 16, 10);
                var annotationConflictLabel = annotationConflictBanner.Child is Grid conflictGrid && conflictGrid.Children.Count > 1
                    ? conflictGrid.Children[1] as TextBlock
                    : null;
                StackPanel screenshotPanelGroup = null!;
                void RefreshAnnotationConflictBanner()
                {
                    var latest = _settings.Current;
                    var overrides = new List<string>();
                    foreach (var panelSlot in new[]
                    {
                        HotKeySlot.Copy,
                        HotKeySlot.ScreenshotSave,
                        HotKeySlot.ScreenshotLongCapture,
                        HotKeySlot.ScreenshotOcr,
                        HotKeySlot.ScreenshotTranslate,
                        HotKeySlot.ScreenshotRecord,
                        HotKeySlot.ScreenshotColorPicker,
                        HotKeySlot.PreviousRegion,
                        HotKeySlot.NextRegion,
                    })
                    {
                        var assigned = HotKeyAssignment.Get(latest, panelSlot);
                        if (HotKeyAssignment.ConflictingAnnotationToolTitle(assigned) is { } toolTitle)
                        {
                            overrides.Add(L($"{panelSlot.Title}（{assigned} 覆盖「{toolTitle}」）", $"{panelSlot.Title} ({assigned} overrides {toolTitle})"));
                        }
                    }
                    if (overrides.Count == 0)
                    {
                        SetGroupRowVisibility(screenshotPanelGroup, annotationConflictBanner, false);
                        return;
                    }
                    if (annotationConflictLabel is not null)
                    {
                        annotationConflictLabel.Text = L(
                            $"以下快捷键与标注工具默认单键重合，截图时优先执行上方动作：{string.Join("、", overrides)}。",
                            $"These shortcuts override default annotation tool keys and take priority during capture: {string.Join(", ", overrides)}.");
                    }
                    SetGroupRowVisibility(screenshotPanelGroup, annotationConflictBanner, true);
                }

                screenshotPanelGroup = GroupWithBadge(
                    L("截图面板快捷键", "Screenshot Panel Shortcuts"),
                    null,
                    showNewBadge: IsFeatureUnseen(FeatureBadgeCatalog.ScreenshotPanelShortcutsId),
                    help: L(
                        "仅在截图面板出现后生效（复制、保存、长截图、OCR、翻译、录屏与取色需先框选区域）；输入文字标注时单键快捷键会自动暂停，避免误触。支持单键或组合键，Backspace / Delete 清除，Esc 取消。",
                        "Only active after the screenshot panel appears (Copy, Save, Long Screenshot, OCR, Translate, Record, and Color Picker require an active selection). Single-key shortcuts pause while typing text annotations. Supports single keys or shortcuts; Backspace / Delete to clear, Esc to cancel."),
                    Row(L("复制", "Copy"), null, Box(HotKeySlot.Copy)),
                    Row(L("保存图片", "Save Screenshot"), null, Box(HotKeySlot.ScreenshotSave, allowsSingleKey: true)),
                    Row(L("长截图", "Long Screenshot"), null, Box(HotKeySlot.ScreenshotLongCapture, allowsSingleKey: true)),
                    Row(L("文字识别（OCR）", "OCR Text"), null, Box(HotKeySlot.ScreenshotOcr, allowsSingleKey: true)),
                    Row(L("翻译选区文字", "Translate Text"), null, Box(HotKeySlot.ScreenshotTranslate, allowsSingleKey: true)),
                    Row(L("区域录屏", "Record Region"), null, Box(HotKeySlot.ScreenshotRecord, allowsSingleKey: true)),
                    Row(L("取色器", "Color Picker"), null, Box(HotKeySlot.ScreenshotColorPicker, allowsSingleKey: true)),
                    Row(L("上一截图区域", "Prev Region"), null, Box(HotKeySlot.PreviousRegion, allowsSingleKey: true)),
                    Row(L("下一截图区域", "Next Region"), null, Box(HotKeySlot.NextRegion, allowsSingleKey: true)),
                    annotationConflictBanner);
                refreshAnnotationOverrideHint = RefreshAnnotationConflictBanner;
                RefreshAnnotationConflictBanner();
                advanced.Children.Add(screenshotPanelGroup);

                BuildQuickActions(advanced);

                var builtinGroup = Group(L("历史面板内的固定按键", "Built-in History Controls"), null,
                    ShortcutRow(L("粘贴选中的记录", "Paste selected item"), L("Enter / 双击", "Enter / Double-click")),
                    ShortcutRow(L("去除格式并粘贴", "Strip formatting & paste"), L("Shift+Enter / Shift+双击", "Shift+Enter / Shift+Double-click")),
                    ShortcutRow(L("选择上一条 / 下一条", "Select previous / next"), "← → / ↑ ↓"),
                    ShortcutRow(L("搜索", "Search"), "Ctrl+F"),
                    ShortcutRow(L("切换筛选", "Switch filter"), "Tab / Ctrl+1–7"),
                    ShortcutRow(L("删除选中的记录", "Delete selected item"), "Shift+Delete / Ctrl+Backspace"),
                    ShortcutRow(L("清空搜索 / 关闭面板", "Clear search / Close panel"), "Esc"));
                RegisterSearchTarget("builtin_shortcuts", builtinGroup);
                advanced.Children.Add(builtinGroup);

                resetDefaultsButton = ActionButton(L("恢复默认快捷键", "Reset to Defaults"), accent: false, () =>
                {
                    _settings.Update(s => s with
                    {
                        HistoryHotKey = defaults.HistoryHotKey,
                        ScreenshotHotKey = defaults.ScreenshotHotKey,
                        OcrHotKey = defaults.OcrHotKey,
                        TranslateHotKey = defaults.TranslateHotKey,
                        RecordHotKey = defaults.RecordHotKey,
                        TodoHotKey = defaults.TodoHotKey,
                        CollageHotKey = defaults.CollageHotKey,
                        PinClickThroughToggleHotKey = defaults.PinClickThroughToggleHotKey,
                        PasteQueueNextHotKey = defaults.PasteQueueNextHotKey,
                        PastePlainTextHotKey = defaults.PastePlainTextHotKey,
                        OpenSettingsHotKey = defaults.OpenSettingsHotKey,
                        PinHotKey = defaults.PinHotKey,
                        FavoriteHotKey = defaults.FavoriteHotKey,
                        PinDoubleClickAction = defaults.PinDoubleClickAction,
                        CopyHotKey = defaults.CopyHotKey,
                        ScreenshotSaveHotKey = defaults.ScreenshotSaveHotKey,
                        ScreenshotLongCaptureHotKey = defaults.ScreenshotLongCaptureHotKey,
                        ScreenshotOcrHotKey = defaults.ScreenshotOcrHotKey,
                        ScreenshotTranslateHotKey = defaults.ScreenshotTranslateHotKey,
                        ScreenshotRecordHotKey = defaults.ScreenshotRecordHotKey,
                        ScreenshotColorPickerHotKey = defaults.ScreenshotColorPickerHotKey,
                        PreviousRegionHotKey = defaults.PreviousRegionHotKey,
                        NextRegionHotKey = defaults.NextRegionHotKey,
                    });
                    _hotKeyStatus = L("已恢复默认快捷键。", "Shortcuts reset to defaults.");
                    _hotKeyStatusColor = _palette.Success;
                    ShowSection(_section, focusAdvanced: true);
                });
                resetDefaultsButton.Visibility = HasAnyCustomShortcutSetting(latest)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                advanced.Children.Add(resetDefaultsButton);

                return advanced;
            },
            out var expandHotKeysAdvanced));
        _pendingFocusAdvanced = expandHotKeysAdvanced;
    }

    private string? _hotKeyStatus;
    private Windows.UI.Color _hotKeyStatusColor;

    private void BuildScreenshot(StackPanel page)
    {
        var current = _settings.Current;
        var afterGroup = Group(
            L("选区后动作", "After Selection"),
            L("直出模式下松手前按住 Alt 可临时进入标注。", "Hold Alt before releasing to annotate instead."),
            Row(
                L("默认动作", "Default Action"),
                null,
                Choice(
                    [L("标注", "Annotate"), L("复制", "Copy"), L("钉图", "Pin"), L("保存", "Save"), "OCR"],
                    (int)current.ScreenshotPostSelectionAction,
                    index => _settings.Update(settings => settings with { ScreenshotPostSelectionAction = (ScreenshotPostSelectionAction)index }))),
            Row(L("包含鼠标指针", "Include Mouse Pointer"), null,
                Toggle(current.ScreenshotShowsCursor, value => _settings.Update(settings => settings with { ScreenshotShowsCursor = value })),
                help: L("把开始截图时的指针画进截图，截图工具栏上可以随时开关。松手直接复制、钉图、保存等不出现工具栏的方式按这里执行。长截图和录屏不受影响。", "Draws the pointer from when the capture started into the screenshot; the capture toolbar can switch it at any time. Actions without a toolbar (copy, pin or save on mouse-up) follow this setting. Scrolling capture and recording are unaffected.")));
        RegisterSearchTarget("screenshot_after", afterGroup);
        page.Children.Add(afterGroup);

        var radius = Number((long)current.ScreenshotOutputRadius, 0, 200);
        var padding = Number(current.ScreenshotPadding, 0, 120);
        radius.ValueChanged += (_, _) => { if (double.IsFinite(radius.Value)) _settings.Update(settings => settings with { ScreenshotOutputRadius = radius.Value }); };
        padding.ValueChanged += (_, _) => { if (double.IsFinite(padding.Value)) _settings.Update(settings => settings with { ScreenshotPadding = (int)padding.Value }); };
        var styleGroup = GroupWithHelp(
            L("输出样式", "Output Style"),
            L("复制、保存共用；钉图仅保留圆角，不保留外边距，改用主题色阴影。", "Applies to copy and save; pins keep corner radius without outer padding and use a tinted shadow."),
            null,
            Row(L("圆角", "Corner Radius"), null, radius), Row(L("外边距", "Padding"), null, padding),
            Row(L("阴影", "Shadow"), null, Toggle(current.ScreenshotShadow, value => _settings.Update(settings => settings with { ScreenshotShadow = value })),
                help: L("随外边距缩放，外边距为 0 时自动隐藏。", "Scales with padding; hidden at 0 px.")),
            Row(L("边距背景", "Padding Background"), null, Segmented([L("透明", "Transparent"), L("白色", "White"), L("深色", "Dark")], current.ScreenshotBackground == 0 ? 0 : current.ScreenshotBackground == 0xFFFFFFFF ? 1 : 2,
                index => _settings.Update(settings => settings with { ScreenshotBackground = index switch { 1 => 0xFFFFFFFF, 2 => 0xFF14141A, _ => 0u } }))));
        RegisterSearchTarget("screenshot_style", styleGroup);
        page.Children.Add(styleGroup);

        var pinsGroup = Group(L("截图记忆", "Capture Memory"), null,
            Row(L("记住屏幕", "Remember Screen"), L("保留最近 5 次截图与标注", "Keeps last 5 captures and annotations"), Toggle(current.ScreenshotMemory, value =>
            {
                _settings.Update(settings => settings with { ScreenshotMemory = value });
                if (!value)
                {
                    try { Services.CaptureMemory.Clear(); }
                    catch (Exception error) { Log.Error("清理截图记忆失败", error); }
                }
            })),
            Row(L("启动时恢复贴图", "Restore Pins on Launch"), null,
                Toggle(current.RestorePinsOnLaunch, value => _settings.Update(settings => settings with { RestorePinsOnLaunch = value })),
                help: L("重新打开 PastePlus 时自动恢复上次未关闭的贴图（点击穿透始终默认关闭）。", "Automatically restore previously open pins on relaunch (click-through always resets to off).")));
        RegisterSearchTarget("screenshot_pins", pinsGroup);
        page.Children.Add(pinsGroup);

        page.Children.Add(BuildOcrGroup());

        page.Children.Add(BuildTranslationGroup());

        BuildQuickPresets(page);

        var defaults = new AppSettings();
        var screenshotCustomizedCount =
            (CaptureElementPolicy.ClampSnapDelayMs(current.ScreenshotElementSnapDelayMs) != defaults.ScreenshotElementSnapDelayMs ? 1 : 0)
            + (!current.ScreenshotRememberLastAnnotationTool ? 1 : 0)
            + (current.ScreenshotDefaultAnnotationTool != defaults.ScreenshotDefaultAnnotationTool ? 1 : 0)
            + (current.ScreenshotRenumber != defaults.ScreenshotRenumber ? 1 : 0)
            + (current.ScreenshotNumberedAnnotations != defaults.ScreenshotNumberedAnnotations ? 1 : 0)
            + (current.ScreenshotHdrToneMapping != defaults.ScreenshotHdrToneMapping ? 1 : 0)
            + (current.ScreenshotCaptureOccludedWindows != defaults.ScreenshotCaptureOccludedWindows ? 1 : 0);

        page.Children.Add(BuildAdvancedDrawer(
            "screenshot",
            null,
            screenshotCustomizedCount,
            () =>
            {
                var latest = _settings.Current;
                var advanced = new StackPanel { Spacing = 20 };

                var initialDelay = CaptureElementPolicy.ClampSnapDelayMs(latest.ScreenshotElementSnapDelayMs);
                var delaySlider = new Slider
                {
                    Minimum = CaptureElementPolicy.MinimumSnapDelayMs,
                    Maximum = CaptureElementPolicy.MaximumSnapDelayMs,
                    StepFrequency = CaptureElementPolicy.SnapDelayStepMs,
                    TickFrequency = CaptureElementPolicy.SnapDelayStepMs,
                    Value = initialDelay,
                    IsThumbToolTipEnabled = false,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetName(delaySlider, L("元素吸附延迟", "Element Snap Delay"));
                var delayLabel = new TextBlock
                {
                    Text = $"{initialDelay} ms",
                    FontSize = 11,
                    Foreground = Palette.Brush(_palette.TextSecondary),
                };
                var resetDelay = SliderResetButton(
                    L($"恢复默认（{CaptureElementPolicy.DefaultSnapDelayMs} ms，即时吸附）", $"Reset to default ({CaptureElementPolicy.DefaultSnapDelayMs} ms, instant)"), () =>
                {
                    delaySlider.Value = CaptureElementPolicy.DefaultSnapDelayMs;
                });
                void SyncResetDelay(int ms)
                {
                    var isDefault = ms == CaptureElementPolicy.DefaultSnapDelayMs;
                    SetResetButtonEnabled(resetDelay, !isDefault);
                }
                SyncResetDelay(initialDelay);
                delaySlider.ValueChanged += (_, args) =>
                {
                    if (!double.IsFinite(args.NewValue)) return;
                    var snapped = CaptureElementPolicy.ClampSnapDelayMs((int)Math.Round(args.NewValue / CaptureElementPolicy.SnapDelayStepMs) * CaptureElementPolicy.SnapDelayStepMs);
                    delayLabel.Text = $"{snapped} ms";
                    SyncResetDelay(snapped);
                    _settings.Update(settings => settings with { ScreenshotElementSnapDelayMs = snapped });
                };
                var delayControls = SliderSlot(delaySlider, delayLabel, resetDelay);

                var snapGroup = GroupWithHelp(
                    L("选区与画面", "Selection & Image"),
                    L("滚动鼠标滚轮可逐级放大或缩小吸附范围。", "Scroll the mouse wheel to step up or down the snap hierarchy."),
                    null,
                    Row(L("元素吸附延迟", "Element Snap Delay"), null, delayControls,
                        help: L("0 ms 为即时吸附界面元素，调大需悬停更久（窗口切换始终即时）。", "0 ms snaps immediately to UI elements; higher waits longer (window changes stay instant).")),
                    Row(
                        L("穿透截取被遮挡窗口", "Capture Occluded Windows"),
                        null,
                        Toggle(latest.ScreenshotCaptureOccludedWindows, value => _settings.Update(settings => settings with { ScreenshotCaptureOccludedWindows = value })),
                        help: L("自动吸附到下方窗口或其元素时，悬停透视预览并截取该窗口无遮挡的实际画面（不改变系统窗口顺序，手动框选仍截视觉合成画面）。", "When snapping to a lower window or its elements, preview and capture the window's unoccluded content without reordering system windows (manual marquee drag still captures the visual composite).")),
                    Row(L("HDR 色调映射", "HDR Tone Mapping"), null,
                        Toggle(latest.ScreenshotHdrToneMapping, value => _settings.Update(settings => settings with { ScreenshotHdrToneMapping = value })),
                        help: L("画面里有 HDR 视频或照片时平滑压缩高光，避免过曝，整张图会略暗；其他画面按原始像素截取。", "Compresses highlights when HDR video or photos are on screen, slightly darkening the shot; other screens are captured pixel-exact.")));
                RegisterSearchTarget("screenshot_snap", snapGroup);
                advanced.Children.Add(snapGroup);

                (CaptureTool Tool, string Title)[] toolChoices =
                [
                    (CaptureTool.Rectangle, L("矩形", "Rectangle")),
                    (CaptureTool.Ellipse, L("椭圆", "Ellipse")),
                    (CaptureTool.Line, L("直线", "Line")),
                    (CaptureTool.Arrow, L("箭头", "Arrow")),
                    (CaptureTool.Pen, L("画笔", "Pen")),
                    (CaptureTool.Highlighter, L("荧光笔", "Highlighter")),
                    (CaptureTool.Mosaic, L("马赛克", "Mosaic")),
                    (CaptureTool.Text, L("文字", "Text")),
                    (CaptureTool.StepStamp, L("步数图章", "Step Stamp")),
                ];
                var defaultToolIndex = Math.Max(0, Array.FindIndex(toolChoices, item => item.Tool == latest.ScreenshotDefaultAnnotationTool));
                var defaultToolRow = Row(L("默认标注工具", "Default Tool"), null, Choice(
                    toolChoices.Select(item => item.Title).ToArray(),
                    defaultToolIndex,
                    index => _settings.Update(settings => settings with { ScreenshotDefaultAnnotationTool = toolChoices[index].Tool })));
                var annotationsGroup = Group(L("标注习惯", "Annotations"), null,
                    Row(L("记住上次工具", "Remember Last Tool"), null, Toggle(latest.ScreenshotRememberLastAnnotationTool, value =>
                    {
                        _settings.Update(settings => settings with { ScreenshotRememberLastAnnotationTool = value });
                        ShowSection(_section, focusAdvanced: true);
                    })),
                    defaultToolRow,
                    Row(L("编号自动重排", "Auto-Renumber"), null,
                        Toggle(latest.ScreenshotRenumber, value => _settings.Update(settings => settings with { ScreenshotRenumber = value })),
                        help: L("删除带编号标注后自动顺延补齐序号。", "Closes numbering gaps after deleting a numbered item.")),
                    Row(L("标注序号", "Sequence Numbers"), null,
                        Toggle(latest.ScreenshotNumberedAnnotations, value => _settings.Update(settings => settings with { ScreenshotNumberedAnnotations = value })),
                        help: L("文字和图形共用连续编号。", "Share sequential numbering across text and shapes.")));
                SetGroupRowVisibility(annotationsGroup, defaultToolRow, !latest.ScreenshotRememberLastAnnotationTool);
                RegisterSearchTarget("screenshot_annotations", annotationsGroup);
                advanced.Children.Add(annotationsGroup);

                return advanced;
            },
            out var expandScreenshotAdvanced));
        _pendingFocusAdvanced = expandScreenshotAdvanced;
    }

    // ───────────── 设置卡片 ─────────────

    /// <summary>一组设置：卡片外上方是组标题，卡片里是若干行，行间有 0.5pt hairline 分隔线，卡片外下方是可选脚注。</summary>
    private StackPanel Group(string title, string? footnote, params FrameworkElement[] rows) =>
        GroupWithBadge(title, footnote, showNewBadge: false, help: null, rows);

    private StackPanel GroupWithHelp(string title, string? help, string? footnote, params FrameworkElement[] rows) =>
        GroupWithBadge(title, footnote, showNewBadge: false, help: help, rows);

    private StackPanel GroupWithBadge(string title, string? footnote, bool showNewBadge, string? help = null, params FrameworkElement[] rows)
    {
        var list = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) list.Children.Add(SettingsDivider());
            list.Children.Add(rows[i]);
        }
        var group = new StackPanel { Spacing = 8 };
        group.Children.Add(GroupHeader(title, help: help, showNewBadge: showNewBadge));
        group.Children.Add(Card(list));
        if (footnote is not null) group.Children.Add(Footnote(footnote));
        return group;
    }

    private Border SettingsDivider(double horizontalMargin = 16) => new()
    {
        Height = _palette.Style == ThemeStyle.Brutalism || _palette.UsesHardShadow ? 1 : 0.5,
        Margin = new Thickness(horizontalMargin, 0, horizontalMargin, 0),
        Background = Palette.Brush(_palette.Border, 0.8),
    };

    private Border Card(UIElement content) => new()
    {
        CornerRadius = new CornerRadius(_palette.CardCorner),
        Background = Palette.Brush(_palette.BgElevated),
        BorderBrush = Palette.Brush(_palette.Border),
        BorderThickness = new Thickness(1),
        Child = content,
    };

    private TextBlock GroupTitle(string title)
    {
        var label = Label(title, 12, _palette.TextSecondary, FontWeights.SemiBold);
        label.Margin = new Thickness(2, 0, 2, 0);
        return label;
    }

    private FrameworkElement GroupHeader(string title, string? help = null, bool showNewBadge = false)
    {
        if (!showNewBadge && string.IsNullOrWhiteSpace(help))
        {
            return GroupTitle(title);
        }
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(2, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = Label(title, 12, _palette.TextSecondary, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(label);
        if (showNewBadge) header.Children.Add(NewBadgePill());
        if (!string.IsNullOrWhiteSpace(help)) header.Children.Add(HelpBadge(help));
        return header;
    }

    /// <summary>问号帮助按钮（24×24，可用 Tab 聚焦）：悬停看提示，点击或回车弹出说明气泡。长说明都收在这里。</summary>
    private SurfaceButton HelpBadge(string helpText)
    {
        var icon = Glyph(Icons.Help, 10, _palette.TextMuted);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;

        var ring = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Palette.Brush(_palette.TextMuted),
            Child = icon,
        };

        var flyoutOpen = false;
        var hovered = false;
        void Paint()
        {
            var color = flyoutOpen ? _palette.Accent : hovered ? _palette.TextPrimary : _palette.TextMuted;
            icon.Foreground = Palette.Brush(color);
            ring.BorderBrush = Palette.Brush(color);
        }

        SurfaceButton badge = null!;
        badge = InteractiveSurfaceButton(_palette, ring, () =>
            {
                var popText = Label(helpText, 12, _palette.TextPrimary, FontWeights.Normal);
                popText.TextWrapping = TextWrapping.Wrap;
                popText.MaxWidth = 260;
                popText.LineHeight = 16;
                var flyout = new Flyout { Content = popText };
                flyout.Opened += (_, _) => { flyoutOpen = true; Paint(); };
                flyout.Closed += (_, _) => { flyoutOpen = false; Paint(); };
                flyout.ShowAt(badge);
            },
            tone: SurfaceButtonTone.Ghost,
            width: 24,
            height: 24,
            cornerRadius: 12,
            automationName: L("说明", "Help"),
            stateHook: (_, hover, _, _) => { hovered = hover; Paint(); });
        // 命中区 24×24，但不把标题行撑高。
        badge.Margin = new Thickness(0, -3, 0, -3);
        badge.VerticalAlignment = VerticalAlignment.Center;

        var tipText = Label(helpText, 12, _palette.TextPrimary, FontWeights.Normal);
        tipText.TextWrapping = TextWrapping.Wrap;
        tipText.MaxWidth = 260;
        tipText.LineHeight = 16;
        ToolTipService.SetToolTip(badge, new ToolTip { Content = tipText });
        AutomationProperties.SetHelpText(badge, helpText);
        return badge;
    }

    private TextBlock Footnote(string text)
    {
        var label = Label(text, 12, _palette.TextMuted);
        label.LineHeight = 16;
        label.TextWrapping = TextWrapping.Wrap;
        label.Margin = new Thickness(4, 0, 4, 0);
        return label;
    }

    /// <summary>
    /// 一行设置：左边标题（含可选 NEW 徽章和 ? 帮助）和最多一行说明，右边控件。
    /// 单行最矮 44、带说明 56，左右内边距一律 16。说明放不下就省略并挂在提示里；更长的解释放 <paramref name="help"/>。
    /// </summary>
    private Grid Row(string title, string? description, FrameworkElement control, string? help = null, bool showNewBadge = false)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var titleLabel = Label(title, 13, _palette.TextPrimary, FontWeights.Normal);
        titleLabel.VerticalAlignment = VerticalAlignment.Center;
        if (showNewBadge || !string.IsNullOrWhiteSpace(help))
        {
            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            titleRow.Children.Add(titleLabel);
            if (showNewBadge) titleRow.Children.Add(NewBadgePill());
            if (!string.IsNullOrWhiteSpace(help)) titleRow.Children.Add(HelpBadge(help));
            text.Children.Add(titleRow);
        }
        else
        {
            titleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(titleLabel);
        }
        if (description is not null)
        {
            var detail = Label(description, 12, _palette.TextMuted, FontWeights.Normal);
            detail.LineHeight = 16;
            detail.MaxLines = 1;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(detail, description);
            text.Children.Add(detail);
        }
        var row = new Grid
        {
            ColumnSpacing = 16,
            MinHeight = description is null ? SettingsLayout.RowMinHeight : SettingsLayout.TallRowMinHeight,
            Padding = new Thickness(SettingsLayout.RowInset, SettingsLayout.RowPadding, SettingsLayout.RowInset, SettingsLayout.RowPadding),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
    }

    /// <summary><see cref="Row"/> 里的那行说明；要跟着状态改字的地方用。</summary>
    private static TextBlock? DetailOf(Grid row) =>
        row.Children[0] is StackPanel { Children.Count: > 1 } text ? text.Children[1] as TextBlock : null;

    /// <summary>滑块复合控件：136 轨道 + 44 读数 + 24 重置，正好一个宽槽。</summary>
    private static StackPanel SliderSlot(Slider slider, TextBlock value, FrameworkElement reset)
    {
        slider.Width = SettingsLayout.SliderTrackWidth;
        slider.MinWidth = 0;
        slider.VerticalAlignment = VerticalAlignment.Center;
        value.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        value.MinWidth = SettingsLayout.SliderValueWidth;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        var control = new StackPanel { Orientation = Orientation.Horizontal, Spacing = SettingsLayout.SlotSpacing, VerticalAlignment = VerticalAlignment.Center };
        control.Children.Add(slider);
        control.Children.Add(value);
        control.Children.Add(reset);
        return control;
    }

    private Border SliderResetButton(string tooltip, Action reset) =>
        IconButton(_palette, Icons.Refresh, tooltip, reset, size: SettingsLayout.SliderResetSize, iconSize: 11);

    private Button Choice(string[] titles, int selected, Action<int> changed, double width = SettingsLayout.StandardSlot) =>
        Choice(titles, selected, changed, out _, width);

    /// <summary>下拉选择（超过 4 项时代替分段选择）：按钮上是当前值，菜单里打勾。</summary>
    /// <param name="select">只改显示、不触发 <paramref name="changed"/>，给“值从别处改了”用。</param>
    private Button Choice(string[] titles, int selected, Action<int> changed, out Action<int> select, double width = SettingsLayout.StandardSlot)
    {
        selected = Math.Clamp(selected, 0, titles.Length - 1);
        var text = Label(titles[selected], 12, _palette.TextPrimary, FontWeights.SemiBold);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.VerticalAlignment = VerticalAlignment.Center;
        var chevron = Glyph(Icons.ChevronDown, 10, _palette.TextMuted);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(text);
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);

        var button = ActionButton("", accent: false, () => { });
        button.Content = content;
        button.Width = width;
        button.Padding = new Thickness(12, 0, 10, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(button, titles[selected]);
        ToolTipService.SetToolTip(button, titles[selected]);

        var menu = new MenuFlyout();
        var current = selected;
        void Select(int index)
        {
            index = Math.Clamp(index, 0, titles.Length - 1);
            // 调用方另外起了名字（例如“翻译引擎”）就不改。
            if (AutomationProperties.GetName(button) == titles[current]) AutomationProperties.SetName(button, titles[index]);
            current = index;
            text.Text = titles[index];
            ToolTipService.SetToolTip(button, titles[index]);
            for (var other = 0; other < menu.Items.Count; other++)
                if (menu.Items[other] is ToggleMenuFlyoutItem entry) entry.IsChecked = other == index;
        }
        for (var index = 0; index < titles.Length; index++)
        {
            var option = index;
            var item = new ToggleMenuFlyoutItem { Text = titles[index], IsChecked = index == selected };
            item.Click += (_, _) => { Select(option); changed(option); };
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        select = Select;
        return button;
    }

    private Grid ShortcutRow(string title, string keys)
    {
        var chip = new Border
        {
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
            Background = Palette.Brush(_palette.BgHighlight),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            Child = Label(keys, 11, _palette.TextSecondary, FontWeights.SemiBold),
        };
        return Row(title, null, chip);
    }

    /// <summary>
    /// 分段选择（mac 版 SettingsSegmentedPicker）：外框 bgHighlight、圆角跟随 ControlCorner；每段 11pt semibold，
    /// 选中段 bgElevated 底、accent@0.38 描边。
    /// </summary>
    private static void SetGroupRowVisibility(StackPanel group, FrameworkElement row, bool visible)
    {
        if (group.Children.Count > 1 && group.Children[1] is Border card && card.Child is Panel list)
        {
            var idx = list.Children.IndexOf(row);
            var state = visible ? Visibility.Visible : Visibility.Collapsed;
            row.Visibility = state;
            if (idx > 0 && list.Children[idx - 1] is Border divider) divider.Visibility = state;
        }
    }

    private Border Segmented(string[] titles, int selected, Action<int> changed, double minItemWidth = 56, bool commitAfterSlide = false) =>
        CreateSegmented(_palette, titles, selected, changed, minItemWidth, commitAfterSlide).Root;

    private static ToggleSwitch Toggle(bool value, Action<bool> changed)
    {
        // 不显示“开 / 关”文字，只留开关本身。
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    private static NumberBox Number(long value, long minimum, long maximum, double width = SettingsLayout.CompactSlot) => new()
    {
        Value = value,
        Minimum = minimum,
        Maximum = maximum,
        Width = width,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        SmallChange = 1,
    };

    /// <summary>按钮：普通为 bgHighlight 底 + border 描边；强调为 accent 底。</summary>
    private Button ActionButton(string text, bool accent, Action action)
    {
        var button = new Button
        {
            Content = SingleLineContent(text),
            MinHeight = SettingsLayout.ControlHeight,
            Padding = new Thickness(12, 0, 12, 0),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CornerRadius = new CornerRadius(_palette.ControlCorner),
            BorderThickness = new Thickness(1),
        };
        // 轻量样式：按钮模板在悬停、按下时会换用这些资源，直接设 Background 会在悬停时被系统颜色覆盖。
        var background = accent ? _palette.Accent : _palette.BgHighlight;
        var hover = accent
            ? Palette.SolidButtonFill(_palette.Accent, _palette.AccentForeground, pressed: false)
            : _palette.BgHover;
        var pressed = accent
            ? Palette.SolidButtonFill(_palette.Accent, _palette.AccentForeground, pressed: true)
            : Palette.Alpha(hover, 0.82);
        var foreground = Palette.Brush(accent ? _palette.AccentForeground : _palette.TextPrimary);
        var border = Palette.Brush(accent ? Palette.Alpha(_palette.Accent, 0.72) : _palette.Border);
        button.Resources["ButtonBackground"] = Palette.Brush(background);
        button.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(hover);
        button.Resources["ButtonBackgroundPressed"] = Palette.Brush(pressed);
        button.Resources["ButtonBackgroundDisabled"] = Palette.Brush(background, Palette.DisabledOpacity);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            button.Resources["ButtonForeground" + state] = foreground;
            button.Resources["ButtonBorderBrush" + state] = border;
        }
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>mailto 不能附带文件：打开邮件草稿，同时在资源管理器里打开日志文件夹（mac 在非 Mail 客户端时也是这样）。</summary>
    private async void SendFeedback()
    {
        try
        {
            var version = AppInfo.VersionLabel;
            var uri = FeedbackMail.MailtoUri(FeedbackMail.Subject(version), FeedbackMail.Body(version, Environment.OSVersion.Version.ToString()));
            Directory.CreateDirectory(_paths.Logs);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.Logs}\"") { UseShellExecute = true });
            if (!await Windows.System.Launcher.LaunchUriAsync(uri)) Log.Warn("没有可用的邮件应用");
        }
        catch (Exception error)
        {
            Log.Error("打开反馈邮件失败", error);
        }
    }

    private void ChangeDataLocation()
    {
        string? picked;
        try
        {
            picked = FolderDialog.Choose(Hwnd, L("选择数据位置", "Choose Data Folder"), System.IO.Path.GetDirectoryName(_paths.Root));
        }
        catch (Exception error)
        {
            Log.Error("打开文件夹选择框失败", error);
            ShowError(L($"无法打开文件夹选择框：{error.Message}", $"Unable to open folder picker: {error.Message}"));
            return;
        }
        if (picked is null) return;

        var target = FolderLocations.Resolve(picked, FolderLocations.DataFolderName);
        if (FolderLocations.MoveProblem(_paths.Root, target) is { } problem)
        {
            ShowWarning(L("无法使用这个位置：", "Cannot use this folder: ") + problem);
            return;
        }
        if (!FolderLocations.CanWrite(target, out var reason))
        {
            ShowWarning(L($"没有写入 {target} 的权限（{reason}）。请换一个文件夹，不要选 Program Files 等系统目录。", $"No write permission for {target} ({reason}). Choose another folder outside protected system directories."));
            return;
        }
        ConfirmIrreversible(
            L("更改数据位置？", "Change Data Location?"),
            L($"PastePlus 会重启，并把现有数据移动到：\n{target}\n\n移动完成后原来的文件夹会被删除。数据较多时需要等一会儿，期间请不要关机。",
              $"PastePlus will restart and move existing data to:\n{target}\n\nThe old folder will be removed after moving. Please do not shut down while moving."),
            L("移动数据", "Move Data"),
            () =>
            {
                Log.Info($"请求把数据移动到 {target}");
                _moveData(target);
            });
    }

    private Button OpenFolderButton(string path) => ActionButton(L("打开", "Open"), accent: false, () =>
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception error)
        {
            Log.Error("打开目录失败", error);
        }
    });
}
