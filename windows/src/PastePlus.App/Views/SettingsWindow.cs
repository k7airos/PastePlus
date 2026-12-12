using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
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
using PastePlus.Native.Windowing;
using PastePlus.Updates;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.UI;
using WinRT;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 设置窗口，布局对应 mac 版 SettingsPanelView：左侧 178 宽的侧栏（品牌、分区、版本号），
/// 右侧是分区标题和一组组“设置卡片”。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private const long MB = 1024 * 1024;
    private const double WindowWidth = 760;
    private const double WindowHeight = 560;
    private const double SidebarWidth = 196;

    private enum SidebarGroup { Preferences, Features, System }

    private sealed record Section(string Key, SidebarGroup Group, string TitleZh, string TitleEn, string SubtitleZh, string SubtitleEn, string Glyph, Color Tint)
    {
        public string Title => L(TitleZh, TitleEn);
        public string Subtitle => L(SubtitleZh, SubtitleEn);
    }

    // 3 组 7 分区：偏好（通用、外观、快捷键）、功能（历史与存储、截图、录屏）、系统（诊断）。
    // 快速操作已并入「快捷键 › 高级设置」；Windows 不需要 mac 的「权限」分区。
    private static readonly Section[] Sections =
    [
        new("general", SidebarGroup.Preferences, "通用", "General", "启动、语言、监听、文件保存与软件更新。", "Startup, language, monitoring, file saving, and updates.", Icons.Settings, Rgb(0x0A84FF)),
        new("theme", SidebarGroup.Preferences, "外观", "Appearance", "选择面板配色与透明效果。", "Choose panel appearance and translucency.", Icons.Palette, Rgb(0xAF52DE)),
        new("hotkeys", SidebarGroup.Preferences, "快捷键", "Shortcuts", "全局、面板内快捷键与快速操作。", "Global, in-panel shortcuts, and quick actions.", Icons.Keyboard, Rgb(0x30B0C7)),
        new("storage", SidebarGroup.Features, "历史与存储", "History & Storage", "控制历史记录的数量、容量与保留时间。", "Manage history limits, storage, and retention.", Icons.Storage, Rgb(0xFF9500)),
        new("screenshot", SidebarGroup.Features, "截图", "Screenshot", "输出样式、标注与选区记忆。", "Output style, annotations, and region memory.", Icons.Image, Rgb(0x30B0C7)),
        new("recording", SidebarGroup.Features, "录屏", "Recording", "录制参数、画面叠加、声音与自动运镜。", "Capture settings, overlays, audio, and auto-zoom.", Icons.Record, Rgb(0xFF3B30)),
        new("diagnostics", SidebarGroup.System, "诊断", "Diagnostics", "导出运行日志，协助排查问题。", "Export diagnostic logs and send feedback.", Icons.Diagnostic, Rgb(0x34C759)),
    ];

    private readonly SettingsService _settings;
    private readonly HistoryService _history;
    private readonly UpdateService? _updates;
    private readonly AppPaths _paths;
    private readonly Action _restartForUpdate;
    private readonly Action<string> _moveData;
    private readonly Grid _root = new();
    private Palette _palette = Palette.Paper;
    private ThemeColorSelection? _renderedColorSelection;
    private Grid? _sidebar;
    private Slider? _opacitySlider;
    private TextBlock? _opacityValueLabel;
    private Border? _opacityResetButton;
    private bool _updatingOpacitySlider;
    private readonly SurfaceOpacityEditState _opacityEditState = new();
    private readonly Debouncer _opacityCommitDebouncer;
    private ScrollViewer _detail = null!;
    private int _section;
    private TextBlock? _usage;
    private Border? _usageBudgetHint;
    private Action? _detachPage;
    private Action? _pendingFocusAdvanced;
    private DeleteConfirmationView? _clearDialog;
    private UiTimer? _versionTimer;
    private bool _closed;

    /// <param name="restartForUpdate">由 App 提供：先关闭托盘图标和数据库，再重启完成更新。</param>
    /// <param name="moveData">由 App 提供：记下新的数据位置并重启，重启后在打开数据库之前移动数据。</param>
    public SettingsWindow(SettingsService settings, HistoryService history, UpdateService? updates, AppPaths paths, Action restartForUpdate, Action<string> moveData)
    {
        _restartForUpdate = restartForUpdate;
        _moveData = moveData;
        _settings = settings;
        _history = history;
        _updates = updates;
        _paths = paths;
        _opacityCommitDebouncer = new Debouncer(DispatcherQueue, TimeSpan.FromMilliseconds(150), CommitPendingOpacity);
        Content = _root;
        // 清空历史的确认框打开时，方向键、Tab、Enter、Esc 先交给它。
        _root.PreviewKeyDown += (_, args) =>
        {
            if (_clearDialog?.HandleKey(args.Key) == true) args.Handled = true;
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
            _usage = null;
            _usageBudgetHint = null;
            _sidebar = null;
            _opacitySlider = null;
            _opacityValueLabel = null;
            _opacityResetButton = null;
            _opacityCommitDebouncer.Dispose();
            _versionTimer?.Dispose();
            _versionTimer = null;
        });

        Title = L("PastePlus 设置", "PastePlus Settings");
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped)
        {
            var presenter = AppWindow.Presenter.As<OverlappedPresenter>();
            var scale = Math.Max(0.5, WindowHelper.ScaleFor(Hwnd));
            presenter.PreferredMinimumWidth = (int)(660 * scale);
            presenter.PreferredMinimumHeight = (int)(420 * scale);
        }
        PlaceOnCurrentDisplay();
        AppWindow.SetIcon(AppInfo.IconPath);
    }

    private nint Hwnd => Win32Interop.GetWindowFromWindowId(AppWindow.Id);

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
            _opacityResetButton.Opacity = isCustom ? 1 : 0.42;
            _opacityResetButton.IsHitTestVisible = isCustom;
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
            "theme" or "主题" or "appearance" or "外观" => "theme",
            "quick-actions" or "快速操作" => "hotkeys",
            "shortcuts" => "hotkeys",
            "history" => "storage",
            _ => null,
        };
        if (trimmed.Equals("quick-actions", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("快速操作", StringComparison.OrdinalIgnoreCase))
        {
            _expandedAdvancedSections.Add("hotkeys");
            expandAdvanced = true;
        }
        var index = targetKey is not null
            ? Array.FindIndex(Sections, section => section.Key.Equals(targetKey, StringComparison.OrdinalIgnoreCase))
            : Array.FindIndex(Sections, section =>
                section.Key.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || section.TitleZh.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || section.TitleEn.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            ShowSection(index, focusAdvanced: expandAdvanced);
        }
    }

    /// <summary>托盘“检查更新”打开设置时，直接显示“通用”页里的更新卡片。</summary>
    public void ShowUpdates()
    {
        ShowSection(0);
        if (_updates is not null) _ = _updates.CheckAndDownloadAsync();
    }

    /// <summary>按显示器缩放换算窗口尺寸，屏幕较小时缩到工作区以内，并居中。</summary>
    private void PlaceOnCurrentDisplay()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var scale = WindowHelper.ScaleFor(Hwnd);
        var width = Math.Min((int)(WindowWidth * scale), area.Width);
        var height = Math.Min((int)(WindowHeight * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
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
        _detail = new ScrollViewer { Padding = new Thickness(28, 24, 28, 26) };
        Grid.SetColumn(_detail, 2);
        _sidebar = BuildSidebar();
        _root.Children.Add(_sidebar);
        _root.Children.Add(divider);
        _root.Children.Add(_detail);
        ShowSection(_section);
    }

    private Grid BuildSidebar()
    {
        var sidebar = new Grid { Background = new SolidColorBrush(_palette.BgSidebar) };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(14, 18, 14, 12) };
        brand.Children.Add(new Image { Width = 18, Height = 18, Source = new BitmapImage(new Uri(AppInfo.IconPath)) });
        brand.Children.Add(Label("PastePlus", 14, _palette.TextPrimary, FontWeights.SemiBold));
        sidebar.Children.Add(brand);

        var nav = new StackPanel { Spacing = 3, Padding = new Thickness(10, 0, 10, 8) };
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
                header.Margin = new Thickness(10, lastGroup is null ? 2 : 10, 10, 2);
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

        // 版本号：点击复制，方便反馈问题时附上。
        var version = Label(AppInfo.VersionLabel, 11, _palette.TextMuted, FontWeights.Medium);
        version.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        var footer = new StackPanel { Spacing = 4, Padding = new Thickness(14, 8, 14, 14) };
        footer.Children.Add(Label(L("版本", "Version"), 10, _palette.TextMuted, FontWeights.SemiBold));
        if (AppInfo.IsBeta)
        {
            var versionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            versionRow.Children.Add(version);
            versionRow.Children.Add(NewBadgePill("BETA"));
            footer.Children.Add(versionRow);
        }
        else
        {
            footer.Children.Add(version);
        }
        ToolTipService.SetToolTip(version, L("点击复制版本号", "Click to copy version"));
        _versionTimer?.Dispose();
        _versionTimer = new UiTimer(DispatcherQueue, TimeSpan.FromSeconds(1.5), () => version.Text = AppInfo.VersionLabel);
        version.Tapped += (_, _) =>
        {
            try
            {
                var data = new DataPackage();
                data.SetText(AppInfo.VersionLabel);
                Clipboard.SetContent(data);
                version.Text = L("已复制", "Copied");
                _versionTimer?.Restart();
            }
            catch (Exception error) { Log.Error("复制版本号失败", error); }
        };

        var userGuideLink = LinkActionButton(
            L("使用指南 ↗", "User Guide ↗"),
            _palette.Accent,
            () => ExternalLinks.Open(UpdateConfig.UserGuideUri()),
            L("在浏览器中打开 PastePlus 使用指南", "Open PastePlus user guide in your browser"));
        userGuideLink.Margin = new Thickness(0, 2, 0, 0);
        footer.Children.Add(userGuideLink);

        var changelogLink = LinkActionButton(
            L("更新日志 ↗", "Release Notes ↗"),
            _palette.Accent,
            () => ExternalLinks.Open(UpdateConfig.ChangelogUri(AppInfo.Version)),
            L("在浏览器中查看本次及历史更新内容", "View current and past release notes in your browser"));
        footer.Children.Add(changelogLink);

        Grid.SetRow(footer, 2);
        sidebar.Children.Add(footer);
        return sidebar;
    }

    private Border NavItem(int index)
    {
        var section = Sections[index];
        var selected = index == _section;
        var hasUnseenBadge = HasUnseenSectionBadge(section.Key);
        var navOuterCorner = Math.Min(8, _palette.ControlCorner);
        var navIconCorner = Math.Max(0, Math.Min(6, navOuterCorner - 2));
        var icon = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(navIconCorner),
            Background = Palette.Brush(selected ? section.Tint : Color.FromArgb(0, 0, 0, 0)),
            Child = Glyph(section.Glyph, 13, selected ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : _palette.TextMuted),
        };
        var text = Label(section.Title, 13, selected ? _palette.TextPrimary : _palette.TextMuted, selected ? FontWeights.SemiBold : FontWeights.Medium);
        text.VerticalAlignment = VerticalAlignment.Center;

        var content = new Grid { ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(icon);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        if (hasUnseenBadge)
        {
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = Palette.Brush(_palette.Accent),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dot, 2);
            content.Children.Add(dot);
        }

        var layout = new Grid();
        if (selected)
        {
            var barRadius = Math.Min(_palette.AccentBarWidth / 2, _palette.ControlCorner);
            layout.Children.Add(new Rectangle
            {
                Width = _palette.AccentBarWidth,
                Height = 18,
                RadiusX = barRadius,
                RadiusY = barRadius,
                Fill = AccentGradient(_palette),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-6, 0, 0, 0),
            });
        }
        layout.Children.Add(content);

        var item = new Border
        {
            MinHeight = 32,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(navOuterCorner),
            BorderThickness = new Thickness(1),
            Child = layout,
        };
        void Paint(bool hover)
        {
            item.Background = Palette.Brush(selected ? _palette.SelectedFill : hover ? _palette.BgHighlight : Color.FromArgb(0, 0, 0, 0));
            item.BorderBrush = Palette.Brush(selected ? Palette.Alpha(_palette.Accent, 0.40) : hover ? Palette.Alpha(_palette.Accent, 0.28) : Color.FromArgb(0, 0, 0, 0));
        }
        Paint(false);
        item.PointerEntered += (_, _) => Paint(true);
        item.PointerExited += (_, _) => Paint(false);
        item.Tapped += (_, _) => ShowSection(index);
        return item;
    }

    private void ShowSection(int index, bool focusAdvanced = false)
    {
        var sectionChanged = index != _section && _root.Children.Count > 0;
        if (sectionChanged)
        {
            FlushPendingOpacity();
            DismissViewedBadges();
        }
        _section = index;
        if (sectionChanged)
        {
            // 侧栏的选中状态（及看过即消红点）跟着变：只重建侧栏。
            _root.Children.RemoveAt(0);
            _sidebar = BuildSidebar();
            _root.Children.Insert(0, _sidebar);
        }
        _detachPage?.Invoke();
        _detachPage = null;
        _usage = null;
        _usageBudgetHint = null;
        _pendingFocusAdvanced = null;
        _opacitySlider = null;
        _opacityValueLabel = null;
        _opacityResetButton = null;

        var section = Sections[index];
        MarkCurrentSectionViewed(section.Key);
        var page = new StackPanel { Spacing = 20, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch };
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(Label(section.Title, 22, _palette.TextPrimary, FontWeights.SemiBold));
        heading.Children.Add(Label(section.Subtitle, 11, _palette.TextMuted, FontWeights.Medium));
        page.Children.Add(heading);
        switch (section.Key)
        {
            case "general": BuildGeneral(page); break;
            case "theme": BuildTheme(page); break;
            case "screenshot": BuildScreenshot(page); break;
            case "storage": BuildStorage(page); break;
            case "recording": BuildRecording(page); break;
            case "hotkeys": BuildHotKeys(page); break;
            case "diagnostics": BuildDiagnostics(page); break;
        }
        _detail.Content = page;
        if (focusAdvanced && _pendingFocusAdvanced is not null)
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

        page.Children.Add(Group(L("基本", "Basic"), null,
            Row(L("语言", "Language"), L("默认跟随系统语言，可随时切换中英文。", "Follows system language by default; switch anytime."),
                Segmented([L("跟随系统", "System"), "简体中文", "English"], (int)current.Language,
                    index => _settings.Update(s => s with { Language = (PastePlus.Core.Localization.AppLanguage)index }),
                    commitAfterSlide: true)),
            Row(L("开机自动启动", "Launch at Startup"), L("登录 Windows 后在托盘中静默运行。", "Start silently in the system tray when you sign in to Windows."), Toggle(AutoStart.IsEnabled, on =>
            {
                try { AutoStart.SetEnabled(on); }
                catch (Exception error) { Log.Error("设置开机自启失败", error); }
            })),
            Row(L("暂停监听剪贴板", "Pause Clipboard Monitoring"), L("开启后，新复制的内容不会保存到历史。", "When enabled, newly copied items will not be saved to history."),
                Toggle(current.IsMonitoringPaused, on => _settings.Update(s => s with { IsMonitoringPaused = on })))));

        var placement = Row(L("历史面板位置", "History Panel Position"), L("只对卡片栏和晾衣架生效。", "Applies to Card Bar and Clothesline styles only."),
            Segmented([L("底部", "Bottom"), L("顶部", "Top")], (int)current.HistoryPanelPlacement,
                index => _settings.Update(s => s with { HistoryPanelPlacement = (HistoryPanelPlacement)index })));
        var clotheslineHint = BuildInlineHintBanner(
            L("晾衣架支持把卡片直接拖进其他应用；光标移到屏幕底部或顶部即可呼出悬浮工具条。", "Drag cards directly into other apps in Clothesline mode; move your pointer near the edge to show the toolbar."));
        StackPanel layoutGroup = null!;
        void SyncLayoutHints(HistoryPanelStyle style)
        {
            SetGroupRowVisibility(layoutGroup, placement, style != HistoryPanelStyle.Cursor);
            clotheslineHint.Visibility = style == HistoryPanelStyle.Clothesline ? Visibility.Visible : Visibility.Collapsed;
        }
        layoutGroup = Group(L("面板布局", "Panel Layout"), null,
            Row(L("历史面板形态", "History Panel Style"), L("晾衣架：透明背景，卡片夹在横杆上，可以拖到其他应用里粘贴。跟随光标：在鼠标旁弹出紧凑面板，可直接搜索、Tab 切换分类、方向键选择。", "Clothesline: transparent bar where cards clip onto a rail and can be dragged into other apps. At Cursor: compact panel near the pointer with search, Tab switching, and arrow navigation."),
                Segmented([L("卡片栏", "Card Bar"), L("晾衣架", "Clothesline"), L("跟随光标", "At Cursor")], (int)current.HistoryPanelStyle, index =>
                {
                    var nextStyle = (HistoryPanelStyle)index;
                    _settings.Update(s => s with { HistoryPanelStyle = nextStyle });
                    SyncLayoutHints(nextStyle);
                })),
            placement,
            clotheslineHint);
        SyncLayoutHints(current.HistoryPanelStyle);
        page.Children.Add(layoutGroup);

        BuildSoundFeedbackGroup(page);

        Action expandGeneralAdvanced = null!;
        var exportControl = FolderPickerControl(
            current.ExportDirectoryPath,
            L("选择图片与下载保存位置", "Choose Images & Downloads Folder"),
            () => _settings.Current.ExportDirectoryPath,
            path => _settings.Update(s => s with { ExportDirectoryPath = path }));
        string ExportHintText(ImageExportFormat format) =>
            format == ImageExportFormat.Jpeg
                ? L("当前图片默认保存为 JPEG，可在高级设置切换格式 →", "Currently saving images as JPEG; switch format in Advanced →")
                : L("默认保存为 PNG，可在高级设置切换 JPEG →", "Saves as PNG by default; switch to JPEG in Advanced →");
        var exportHint = BuildInlineHintBanner(
            ExportHintText(current.ImageExportFormat),
            onClick: () => expandGeneralAdvanced());
        var exportHintButton = exportHint.Child is Grid hintGrid && hintGrid.Children.Count > 1
            ? hintGrid.Children[1] as Button
            : null;
        page.Children.Add(Group(L("文件保存", "File Saving"), null,
            Row(
                L("图片与下载位置", "Images & Downloads"),
                L("用于截图保存、钉图保存、历史下载、拼图与二维码导出。", "Used for screenshots, pinned images, downloads, collages, and QR exports."),
                exportControl),
            exportHint,
            BuildMarkdownExportRow(current)));

        // 软件更新（Basic）
        Grid? installRow = null;
        if (_updates is null)
        {
            page.Children.Add(Group(L("更新", "Updates"), null,
                Row(L("软件更新", "Software Updates"), L("这个版本没有配置自动更新。", "Automatic updates are not configured in this build."), new TextBlock())));
        }
        else
        {
            var status = Label("", 11, _palette.TextMuted, FontWeights.Medium);
            status.TextWrapping = TextWrapping.Wrap;
            status.VerticalAlignment = VerticalAlignment.Center;
            var button = ActionButton(L("检查更新", "Check Now"), accent: false, () => { });

            var notesHeading = Label("", 12, _palette.TextPrimary, FontWeights.SemiBold);
            var notesOpenWeb = LinkActionButton(L("在网页查看 ↗", "View on Web ↗"), _palette.Accent, () => { });
            string? notesVersion = null;
            notesOpenWeb.Click += (_, _) => ExternalLinks.Open(UpdateConfig.ChangelogUri(notesVersion ?? AppInfo.Version));
            var notesHeader = new Grid();
            notesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            notesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(notesOpenWeb, 1);
            notesHeader.Children.Add(notesHeading);
            notesHeader.Children.Add(notesOpenWeb);

            var notesContent = new StackPanel { Spacing = 8 };
            var notesScroller = new ScrollViewer
            {
                MaxHeight = 180,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = notesContent,
            };
            var notesInner = new StackPanel { Spacing = 8 };
            notesInner.Children.Add(notesHeader);
            notesInner.Children.Add(notesScroller);
            var notesBox = new Border
            {
                Margin = new Thickness(14, 0, 14, 12),
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(_palette.ControlCorner),
                Background = Palette.Brush(_palette.BgHighlight),
                BorderBrush = Palette.Brush(_palette.Border),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                Child = notesInner,
            };

            void Refresh(UpdateState state)
            {
                status.Text = state.Status switch
                {
                    UpdateStatus.Unavailable => state.Message ?? L("不可用", "Unavailable"),
                    UpdateStatus.Checking => L("正在检查…", "Checking…"),
                    UpdateStatus.Downloading => state.Download is { } download
                        ? L($"正在下载 v{state.Version}：{download.Describe()}", $"Downloading v{state.Version}: {download.Describe()}")
                        : L($"正在下载 v{state.Version}（{state.Progress}%）", $"Downloading v{state.Version} ({state.Progress}%)"),
                    UpdateStatus.UpToDate => L("已是最新版本", "You're up to date"),
                    UpdateStatus.Available => L($"v{state.Version} 可以更新了", $"v{state.Version} is available"),
                    UpdateStatus.ReadyToRestart => _settings.Current.AutoInstallUpdates
                        ? L($"v{state.Version} 已下载。点「立即安装」马上更新，或在面板、钉图都关闭后自动安装。", $"v{state.Version} downloaded. Click Install Now or it will install automatically when PastePlus is idle.")
                        : L($"v{state.Version} 已下载，重启后完成更新", $"v{state.Version} downloaded. Restart to finish updating."),
                    UpdateStatus.Failed => L($"更新失败：{state.Message}", $"Update failed: {state.Message}"),
                    _ => "",
                };
                SetButtonText(button, state.Status switch
                {
                    UpdateStatus.ReadyToRestart => L("立即安装", "Install Now"),
                    UpdateStatus.Available => L("下载并安装", "Download"),
                    _ => L("检查更新", "Check Now"),
                });
                button.IsEnabled = state.Status is not (UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.Unavailable);

                var sections = state.Status is UpdateStatus.Available or UpdateStatus.ReadyToRestart
                    ? ReleaseNotesParser.ParseMarkdown(state.Message)
                    : [];
                notesContent.Children.Clear();
                if (sections.Count > 0)
                {
                    notesVersion = state.Version;
                    notesHeading.Text = string.IsNullOrWhiteSpace(state.Version)
                        ? L("新版本更新内容", "What's New")
                        : L($"v{state.Version} 更新内容", $"What's New in v{state.Version}");
                    foreach (var section in sections)
                    {
                        var block = new StackPanel { Spacing = 3 };
                        block.Children.Add(Label(section.Title, 11, _palette.Accent, FontWeights.SemiBold));
                        foreach (var item in section.Items)
                        {
                            var line = Label($"• {item}", 11, _palette.TextSecondary);
                            line.TextWrapping = TextWrapping.Wrap;
                            block.Children.Add(line);
                        }
                        notesContent.Children.Add(block);
                    }
                    notesBox.Visibility = Visibility.Visible;
                }
                else
                {
                    notesVersion = null;
                    notesBox.Visibility = Visibility.Collapsed;
                }
            }
            Refresh(_updates.State);
            EventHandler<UpdateState> onChanged = (_, state) => DispatcherQueue.TryEnqueue(() => Refresh(state));
            _updates.StateChanged += onChanged;
            var previousDetach = _detachPage;
            _detachPage = () =>
            {
                previousDetach?.Invoke();
                _updates.StateChanged -= onChanged;
            };
            button.Click += async (_, _) =>
            {
                try
                {
                    if (_updates.State.Status == UpdateStatus.ReadyToRestart) _restartForUpdate();
                    else await _updates.CheckAndDownloadAsync();
                }
                catch (Exception error) { Log.Error("检查更新失败", error); }
            };
            var autoCheck = Toggle(current.AutoCheckUpdates, on =>
            {
                _settings.Update(s => s with { AutoCheckUpdates = on });
                if (installRow is not null) { installRow.Opacity = on ? 1 : 0.56; installRow.IsHitTestVisible = on; }
            });
            page.Children.Add(Group(L("更新", "Updates"), null,
                Row(L("软件更新", "Software Updates"), null, button),
                new Border { Padding = new Thickness(14, 0, 14, 9), Child = status },
                notesBox,
                Row(L("自动检查更新", "Auto-Check Updates"), L("每小时检查一次，发现新版本时发送系统通知。", "Checks hourly and sends a notification when a new version is available."), autoCheck)));
        }

        var defaults = new AppSettings();
        var generalCustomizedCount =
            (current.AutoHidePanels != defaults.AutoHidePanels ? 1 : 0)
            + (current.TodoPanelOnLeft != defaults.TodoPanelOnLeft ? 1 : 0)
            + (current.HistoryTabs != HistoryTabSettings.Default || current.OpenTodoInHistoryPanel ? 1 : 0)
            + (current.ImageExportFormat != defaults.ImageExportFormat ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(current.Recording.Directory) ? 1 : 0)
            + (current.Recording.AskOutputPath != defaults.Recording.AskOutputPath ? 1 : 0)
            + (_updates is not null && current.AutoInstallUpdates != defaults.AutoInstallUpdates ? 1 : 0)
            + (_updates is not null && current.ReceiveBetaUpdates != defaults.ReceiveBetaUpdates ? 1 : 0);

        page.Children.Add(BuildAdvancedDrawer(
            "general",
            L("交互细节、历史标签栏、导出格式与录屏保存位置", "Interaction details, history tabs, export format, and recording paths"),
            generalCustomizedCount,
            () =>
            {
                var latest = _settings.Current;
                var advanced = new StackPanel { Spacing = 20 };

                string TodoPlacementDetail(bool openInHistory) => openInHistory
                    ? L("待办快捷键当前会改为打开历史面板；独立待办面板仍贴靠在屏幕右侧或左侧边缘。", "The Todos shortcut currently opens in History; the standalone Todos panel still docks to the right or left edge.")
                    : L("贴靠在屏幕的右侧或左侧边缘。", "Dock to the right or left edge of the screen.");
                var todoPlacement = Row(L("待办面板位置", "Todos Panel Position"), TodoPlacementDetail(latest.OpenTodoInHistoryPanel),
                    Segmented([L("右侧", "Right"), L("左侧", "Left")], latest.TodoPanelOnLeft ? 1 : 0, index => _settings.Update(s => s with { TodoPanelOnLeft = index == 1 })));
                var todoPlacementDetail = todoPlacement.Children[0] is StackPanel todoTextStack && todoTextStack.Children.Count > 1
                    ? todoTextStack.Children[1] as TextBlock
                    : null;

                advanced.Children.Add(Group(L("面板与交互细节", "Panel & Interaction"), null,
                    Row(L("点击面板外区域时自动隐藏", "Auto-Hide on Click Outside"), null,
                        Toggle(latest.AutoHidePanels, on => _settings.Update(s => s with { AutoHidePanels = on }))),
                    todoPlacement));

                advanced.Children.Add(BuildHistoryTabsGroup(() =>
                {
                    if (todoPlacementDetail is not null)
                    {
                        todoPlacementDetail.Text = TodoPlacementDetail(_settings.Current.OpenTodoInHistoryPanel);
                    }
                }));

                var imageFormatControl = Segmented(
                    ["PNG", "JPEG"],
                    latest.ImageExportFormat == ImageExportFormat.Jpeg ? 1 : 0,
                    index =>
                    {
                        var format = index == 1 ? ImageExportFormat.Jpeg : ImageExportFormat.Png;
                        _settings.Update(s => s with { ImageExportFormat = format });
                        if (exportHintButton is not null) SetButtonText(exportHintButton, ExportHintText(format));
                    });
                var recordingControl = FolderPickerControl(
                    latest.Recording.Directory,
                    L("选择录屏保存位置", "Choose Recording Save Folder"),
                    () => _settings.Current.Recording.Directory,
                    path => _settings.Update(s => s with { Recording = s.Recording with { Directory = path } }));

                advanced.Children.Add(Group(L("更多保存与导出设置", "More Save & Export Settings"), null,
                    RowWithBadge(
                        L("图片导出格式", "Image Export Format"),
                        L("仅用于保存或下载图片（截图、钉图、拼图、历史下载），不影响复制粘贴。", "Applies only when saving or downloading images (screenshots, pins, collages, history downloads); copy and paste are unchanged."),
                        imageFormatControl,
                        showNewBadge: IsFeatureUnseen(FeatureBadgeCatalog.ImageExportFormatId)),
                    Row(
                        L("录屏保存位置", "Recording Save Location"),
                        L("不询问时录完直接保存到这里；询问时也会默认打开此目录。", "Recordings save here when prompt is off, and Save As opens here."),
                        recordingControl),
                    Row(
                        L("录屏每次询问保存位置", "Always Ask for Recordings"),
                        null,
                        Toggle(latest.Recording.AskOutputPath, on => _settings.Update(s => s with { Recording = s.Recording with { AskOutputPath = on } })))));

                if (_updates is not null)
                {
                    installRow = Row(
                        L("自动下载并安装", "Auto-Install Updates"),
                        L("在后台下载新版本，空闲时自动安装并重新打开 PastePlus，完成后发送系统通知。", "Downloads updates in the background and installs when PastePlus is idle, then notifies you after relaunch."),
                        Toggle(latest.AutoInstallUpdates, on => _settings.Update(s => s with { AutoInstallUpdates = on })));
                    installRow.Opacity = _settings.Current.AutoCheckUpdates ? 1 : 0.56;
                    installRow.IsHitTestVisible = _settings.Current.AutoCheckUpdates;
                    var betaRow = Row(
                        L("接收测试版更新", "Receive Beta Updates"),
                        L("提前体验新功能，可能不够稳定；关闭后会在下一个正式版自动切回稳定通道。", "Try new features early; may be less stable. Turning this off returns to stable on the next official release."),
                        Toggle(latest.ReceiveBetaUpdates, on => _settings.Update(s => s with { ReceiveBetaUpdates = on })));
                    advanced.Children.Add(Group(L("更新方式", "Update Behavior"), null, installRow, betaRow));
                }

                return advanced;
            },
            out expandGeneralAdvanced));
        _pendingFocusAdvanced = expandGeneralAdvanced;
    }

    private StackPanel FolderPickerControl(
        string initialPath,
        string pickerTitle,
        Func<string> currentPath,
        Action<string> applyPath)
    {
        var pathLabel = Label("", 11, _palette.TextMuted, FontWeights.Medium);
        pathLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        pathLabel.MaxWidth = 176;
        pathLabel.VerticalAlignment = VerticalAlignment.Center;

        Border resetButton = null!;
        void Refresh(string configured)
        {
            var custom = !string.IsNullOrWhiteSpace(configured);
            pathLabel.Text = custom ? configured : L("默认（下载）", "Default (Downloads)");
            ToolTipService.SetToolTip(pathLabel, custom ? configured : ExportPaths.SystemDownloads());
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
                MessageBoxes.Error(Hwnd, "PastePlus", L($"无法打开文件夹选择框：{error.Message}", $"Unable to open folder picker: {error.Message}"));
            }
        });

        Refresh(initialPath);
        var control = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        control.Children.Add(pathLabel);
        control.Children.Add(changeButton);
        control.Children.Add(resetButton);
        return control;
    }

    private void BuildTheme(StackPanel page)
    {
        var current = _settings.Current;
        var currentStyle = current.ThemeStyle;
        var currentSelection = current.ThemeColorSelection;
        var styleMeta = Palette.StyleMetadata(currentStyle);
        var systemPrefersDark = Palette.SystemPrefersDark();

        // 第一层：5 张主题形态卡片（默认现代 / 流光玻璃 / 赛博朋克 / 像素背包 / 粗野主义）
        var styleCards = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        var styleCardViews = new List<Border>(Palette.Styles.Count);
        foreach (var info in Palette.Styles)
        {
            var rememberedSelection = current.ColorSelectionFor(info.Style);
            var previewPalette = Palette.For(
                info.Style,
                rememberedSelection,
                ThemeSurfaceOpacity.DefaultOpacity(info.Style),
                systemPrefersDark);
            var card = ThemeStyleCard(info, previewPalette, selected: currentStyle == info.Style);
            styleCardViews.Add(card);
            styleCards.Children.Add(card);
        }
        BindResponsiveGrid(styleCards, styleCardViews, wideBreakpoint: 460, wideColumns: 3, narrowColumns: 2);

        var styleGroup = new StackPanel { Spacing = 7 };
        styleGroup.Children.Add(GroupTitle(L("主题形态", "Theme Style")));
        styleGroup.Children.Add(styleCards);
        styleGroup.Children.Add(Footnote(L(
            "选择形态后面板和设置窗口立即切换，每个形态独立记住配色与不透明度。",
            "Panels and Settings update immediately. Each style remembers its own color scheme and opacity.")));
        page.Children.Add(styleGroup);

        // 第二层：当前形态的配色胶囊（支持跟随系统 + 该形态内全部配色，采用纯 Border 杜绝默认 Button 闪烁）
        var availablePalettes = currentStyle.AvailablePalettes();
        if (availablePalettes.Count > 1)
        {
            var chips = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            var chipViews = new List<Border>(availablePalettes.Count + 1);

            if (currentStyle.TryGetSystemPalettes(out var lightId, out var darkId))
            {
                var lightDef = Palette.ForPalette(lightId);
                var darkDef = Palette.ForPalette(darkId);
                var systemChip = ThemePaletteChip(
                    L("跟随系统", "System"),
                    selected: currentSelection.IsSystem,
                    BuildSplitPaletteSwatch(lightDef, darkDef),
                    ThemeColorSelection.System);
                chipViews.Add(systemChip);
                chips.Children.Add(systemChip);
            }

            foreach (var paletteId in availablePalettes)
            {
                var sample = Palette.ForPalette(paletteId);
                var selection = ThemeColorSelection.Of(paletteId);
                var chip = ThemePaletteChip(
                    sample.DisplayName,
                    selected: currentSelection == selection,
                    BuildSolidPaletteSwatch(sample),
                    selection);
                chipViews.Add(chip);
                chips.Children.Add(chip);
            }

            BindResponsiveGrid(chips, chipViews, wideBreakpoint: 440, wideColumns: Math.Min(4, chipViews.Count), narrowColumns: 2);
            var paletteGroup = new StackPanel { Spacing = 7 };
            paletteGroup.Children.Add(GroupTitle(L("配色方案", "Color Scheme")));
            paletteGroup.Children.Add(Card(new Border { Padding = new Thickness(12), Child = chips }));
            page.Children.Add(paletteGroup);
        }

        // 第三层：全 5 套主题形态通用的表面不透明度（50%–100%）防抖滑块 + 百分比读数 + 恢复默认
        var opacity = current.CurrentSurfaceOpacity;
        var isCustomOpacity = current.IsCustomSurfaceOpacity;
        _opacityEditState.SyncExternal(currentStyle, opacity);

        var clearLabel = Label(L("通透", "Clear"), 11, _palette.TextMuted, FontWeights.Medium);
        clearLabel.VerticalAlignment = VerticalAlignment.Center;
        var solidLabel = Label(L("实色", "Solid"), 11, _palette.TextMuted, FontWeights.Medium);
        solidLabel.VerticalAlignment = VerticalAlignment.Center;

        var slider = new Slider
        {
            Minimum = 50,
            Maximum = 100,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 10,
            Width = 136,
            Value = Math.Round(opacity * 100),
            VerticalAlignment = VerticalAlignment.Center,
        };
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

        var valueLabel = Label(FormatSurfaceOpacity(opacity), 11, _palette.TextMuted, FontWeights.Medium);
        valueLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        valueLabel.MinWidth = 36;
        valueLabel.VerticalAlignment = VerticalAlignment.Center;
        valueLabel.TextAlignment = TextAlignment.Right;

        var resetButton = IconButton(_palette, Icons.Refresh, L("恢复默认", "Reset to Default"), () =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed) return;
                _opacityCommitDebouncer.Stop();
                _opacityEditState.CancelPending();
                _settings.Update(s => s.ResetSurfaceOpacity(s.ThemeStyle));
            }));
        AutomationProperties.SetName(resetButton, L("恢复默认", "Reset to Default"));
        resetButton.Opacity = isCustomOpacity ? 1 : 0.42;
        resetButton.IsHitTestVisible = isCustomOpacity;

        _opacitySlider = slider;
        _opacityValueLabel = valueLabel;
        _opacityResetButton = resetButton;

        var control = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        control.Children.Add(clearLabel);
        control.Children.Add(slider);
        control.Children.Add(solidLabel);
        control.Children.Add(valueLabel);
        control.Children.Add(resetButton);

        page.Children.Add(Group(L("不透明度", "Opacity"), null,
            Row(
                L("不透明度", "Opacity"),
                L(
                    $"调节「{styleMeta.DisplayName}」表面不透明度（50%–100%），半透明时自动启用系统毛玻璃。",
                    $"Adjust \"{styleMeta.DisplayName}\" opacity (50%–100%). Enables frosted glass when translucent."),
                control)));

        BuildPanelBackdropGroup(
            page,
            _settings.Current.PanelBackdrop,
            next => _settings.Update(s => s with { PanelBackdrop = next }));

        BuildClotheslineRailSoftnessGroup(
            page,
            _settings.Current.ClotheslineRailSoftness,
            currentStyle,
            next => _settings.Update(s => s with { ClotheslineRailSoftness = next }));
    }

    private void BindResponsiveGrid(Grid grid, List<Border> items, double wideBreakpoint, int wideColumns, int narrowColumns)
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
    }

    private static string FormatSurfaceOpacity(double opacity) =>
        $"{(int)Math.Round(ThemeSurfaceOpacity.ClampedOpacity(opacity) * 100)}%";

    /// <summary>第一层主题形态卡片：三个色块 + 勾选徽章 + 形态名称/副标题 + 预览条；纯 Border 实现，杜绝默认 Button 闪烁。</summary>
    private Border ThemeStyleCard(Palette.StyleInfo info, Palette sample, bool selected)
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
        if (!selected)
        {
            card.PointerEntered += (_, _) => card.BorderBrush = Palette.Brush(sample.Accent, 0.55);
            card.PointerExited += (_, _) => card.BorderBrush = baseBorder;
        }
        ToolTipService.SetToolTip(card, selected
            ? L("当前主题形态", "Current theme style")
            : L($"切换到{info.DisplayName}", $"Switch to {info.DisplayName}"));
        AutomationProperties.SetName(card, info.DisplayName);
        card.Tapped += (_, _) =>
        {
            // 延后到下一次消息循环再切形态，避免在 Tapped 冒泡期间销毁被点击的卡片与父容器。
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed) return;
                if (_settings.Current.ThemeStyle == info.Style) return;
                FlushPendingOpacity();
                _settings.Update(s => s with { ThemeStyle = info.Style });
            });
        };
        return card;
    }

    /// <summary>第二层配色方案胶囊：左侧色块 + 配色名 + 右侧勾选，纯 Border 承接交互避免默认 Button 闪烁。</summary>
    private Border ThemePaletteChip(string title, bool selected, FrameworkElement swatch, ThemeColorSelection selection)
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

        var hovered = false;
        var chip = new Border
        {
            MinHeight = 36,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(_palette.ControlCorner),
            BorderThickness = new Thickness(selected ? _palette.SelectionBorderWidth : 1),
            Child = row,
        };
        void Paint()
        {
            chip.Background = Palette.Brush(selected ? _palette.SelectedFill : hovered ? _palette.BgHover : _palette.BgHighlight);
            chip.BorderBrush = Palette.Brush(selected ? _palette.Accent : hovered ? _palette.Border : _palette.BorderSubtle);
        }
        Paint();
        chip.PointerEntered += (_, _) => { hovered = true; Paint(); };
        chip.PointerExited += (_, _) => { hovered = false; Paint(); };
        AutomationProperties.SetName(chip, title);
        chip.Tapped += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed) return;
                if (_settings.Current.ThemeColorSelection == selection) return;
                FlushPendingOpacity();
                _settings.Update(s => s.WithThemeColorSelection(selection));
            });
        };
        return chip;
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

    private void BuildStorage(StackPanel page)
    {
        var limits = _settings.Current.HistoryLimits;
        _usage = Label("", 13, _palette.TextPrimary, FontWeights.Medium);
        _usage.TextWrapping = TextWrapping.Wrap;
        Action expandStorageAdvanced = null!;
        _usageBudgetHint = BuildInlineHintBanner(
            L("图片磁盘占用接近预算上限，可在高级设置调整存储预算 →", "Image disk usage is nearing your budget; adjust limits in Advanced →"),
            warning: true,
            onClick: () => expandStorageAdvanced());
        _usageBudgetHint.Margin = new Thickness(0, 10, 0, 0);
        _usageBudgetHint.Visibility = Visibility.Collapsed;

        var usageStack = new StackPanel();
        usageStack.Children.Add(_usage);
        usageStack.Children.Add(_usageBudgetHint);
        UpdateUsage();
        var usageCard = Card(new Border { Padding = new Thickness(14, 12, 14, 12), Child = usageStack });
        var usageGroup = new StackPanel { Spacing = 7 };
        usageGroup.Children.Add(GroupTitle(L("当前用量", "Current Usage")));
        usageGroup.Children.Add(usageCard);
        page.Children.Add(usageGroup);

        int[] retentionPresets = [7, 30, 90, 0];
        var initialPresetIndex = Array.IndexOf(retentionPresets, limits.RetentionDays);
        var isCustomRetention = initialPresetIndex < 0;
        var retention = Number(isCustomRetention ? limits.RetentionDays : Math.Max(1, limits.RetentionDays), 0, 3_650);
        var selectedRetentionSegment = isCustomRetention ? 4 : initialPresetIndex;

        var count = Number(limits.MaximumRecordCount, 1, 100_000);
        var textItem = Number(limits.MaximumTextItemBytes / MB, 1, 64);
        var textTotal = Number(limits.MaximumTotalTextBytes / MB, 16, 16_384);
        var imageItem = Number(limits.MaximumImageBytes / MB, 1, 512);
        var imagePixels = Number(limits.MaximumImagePixels / 1_000_000, 1, 250);
        var imageTotal = Number(limits.MaximumImageDiskBytes / (1024 * MB), 1, 1_024);

        StackPanel retentionGroup = null!;
        Grid customRetentionRow = null!;
        var retentionSegmentHost = new Border();
        void RebuildRetentionPicker()
        {
            retentionSegmentHost.Child = Segmented(
                [L("7天", "7d"), L("30天", "30d"), L("90天", "90d"), L("永久", "Forever"), L("自定义", "Custom")],
                selectedRetentionSegment,
                index =>
                {
                    selectedRetentionSegment = index;
                    if (index < retentionPresets.Length)
                    {
                        retention.Value = retentionPresets[index];
                        SetGroupRowVisibility(retentionGroup, customRetentionRow, false);
                    }
                    else
                    {
                        if (!double.IsFinite(retention.Value) || Array.IndexOf(retentionPresets, (int)retention.Value) >= 0)
                        {
                            retention.Value = 14;
                        }
                        SetGroupRowVisibility(retentionGroup, customRetentionRow, true);
                    }
                },
                minItemWidth: 44);
        }
        RebuildRetentionPicker();

        customRetentionRow = Row(
            L("自定义保留时间（天）", "Custom Retention (Days)"),
            L("超过天数的记录会被清理；填 0 表示永久保留。", "Older items are pruned automatically; set 0 to keep forever."),
            retention);
        retentionGroup = Group(
            L("保留与容量", "Retention & Capacity"),
            L("超出预算时从最旧的记录开始清理。", "Oldest items are pruned first when limits are exceeded."),
            Row(L("历史保留时间", "Retention Period"), L("超过所选时间自动清理旧记录。", "Automatically prunes items older than the selected period."), retentionSegmentHost),
            customRetentionRow,
            Row(L("历史记录上限（条）", "Max History Items"), null, count));
        SetGroupRowVisibility(retentionGroup, customRetentionRow, isCustomRetention);
        page.Children.Add(retentionGroup);

        var basicStatus = Label("", 12, _palette.TextMuted, FontWeights.SemiBold);
        basicStatus.TextWrapping = TextWrapping.Wrap;
        basicStatus.VerticalAlignment = VerticalAlignment.Center;
        TextBlock? advancedStatus = null;

        void ShowLimitsStatus(string message, Color color)
        {
            basicStatus.Text = message;
            basicStatus.Foreground = Palette.Brush(color);
            if (advancedStatus is not null)
            {
                advancedStatus.Text = message;
                advancedStatus.Foreground = Palette.Brush(color);
            }
        }

        void ResetLimitsDraft()
        {
            var d = ClipboardHistoryLimits.Default;
            retention.Value = d.RetentionDays;
            selectedRetentionSegment = Array.IndexOf(retentionPresets, d.RetentionDays);
            RebuildRetentionPicker();
            SetGroupRowVisibility(retentionGroup, customRetentionRow, false);
            count.Value = d.MaximumRecordCount;
            textItem.Value = d.MaximumTextItemBytes / MB;
            textTotal.Value = d.MaximumTotalTextBytes / MB;
            imageItem.Value = d.MaximumImageBytes / MB;
            imagePixels.Value = d.MaximumImagePixels / 1_000_000;
            imageTotal.Value = d.MaximumImageDiskBytes / (1024 * MB);
            ShowLimitsStatus("", _palette.TextMuted);
        }

        void ApplyLimitsDraft()
        {
            var effectiveRetention = selectedRetentionSegment < retentionPresets.Length
                ? retentionPresets[selectedRetentionSegment]
                : retention.Value;
            if (!double.IsFinite(effectiveRetention) || !double.IsFinite(count.Value) ||
                !double.IsFinite(textItem.Value) || !double.IsFinite(textTotal.Value) ||
                !double.IsFinite(imageItem.Value) || !double.IsFinite(imagePixels.Value) ||
                !double.IsFinite(imageTotal.Value))
            {
                ShowLimitsStatus(L("请输入有效的数字。", "Please enter valid numbers."), _palette.Danger);
                return;
            }
            var next = new ClipboardHistoryLimits
            {
                RetentionDays = (int)effectiveRetention,
                MaximumRecordCount = (int)count.Value,
                MaximumTextItemBytes = (int)(textItem.Value * MB),
                MaximumTotalTextBytes = (long)textTotal.Value * MB,
                MaximumImageBytes = (long)imageItem.Value * MB,
                MaximumImageDiskBytes = (long)imageTotal.Value * 1024 * MB,
                MaximumImagePixels = (long)imagePixels.Value * 1_000_000,
            };
            if (next.ValidationError() is { } error)
            {
                ShowLimitsStatus(error, _palette.Danger);
                return;
            }
            var result = _settings.Update(s => s with { HistoryLimits = next });
            UpdateUsage();
            ShowLimitsStatus(
                result.RecordCount == 0
                    ? L("已保存。", "Saved.")
                    : L($"已保存，按“{result.Reason}”清理了 {result.RecordCount} 条记录。", $"Saved. Pruned {result.RecordCount} items ({result.Reason})."),
                _palette.Success);
        }

        Grid BuildLimitsActionBar(TextBlock statusLabel)
        {
            var reset = ActionButton(L("恢复默认值", "Reset"), accent: false, ResetLimitsDraft);
            var apply = ActionButton(L("应用预算", "Apply"), accent: true, ApplyLimitsDraft);
            var actions = new Grid { ColumnSpacing = 8 };
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(reset, 1);
            Grid.SetColumn(apply, 2);
            actions.Children.Add(statusLabel);
            actions.Children.Add(reset);
            actions.Children.Add(apply);
            return actions;
        }
        page.Children.Add(BuildLimitsActionBar(basicStatus));

        // 数据位置：Windows 用户常希望数据不占 C 盘。移动在重启后、打开数据库之前进行。
        var openData = OpenFolderButton(_paths.Root);
        var changeData = ActionButton(L("更改…", "Change…"), accent: false, ChangeDataLocation);
        var dataButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dataButtons.Children.Add(openData);
        dataButtons.Children.Add(changeData);
        page.Children.Add(Group(L("数据位置", "Data Location"), L("历史记录、图片、待办、二维码、设置和日志都保存在这个文件夹。更改后 PastePlus 会重启并把现有数据移过去。", "History, images, todos, QR codes, settings, and logs are stored here. PastePlus will restart to move existing data."),
            Row(L("当前位置", "Current Folder"), _paths.Root, dataButtons)));

        // 清空历史（mac 0.18.11）：确认框与历史面板的删除确认相同，默认保留收藏、焦点在取消。
        var clearStatus = Label("", 12, _palette.TextMuted, FontWeights.SemiBold);
        clearStatus.TextWrapping = TextWrapping.Wrap;
        clearStatus.Margin = new Thickness(4, 0, 4, 0);
        clearStatus.Visibility = Visibility.Collapsed;
        page.Children.Add(Group(L("清空", "Clear Data"), null,
            Row(L("清空历史记录", "Clear History"), L("删除剪贴板历史和对应的图片，可选择是否保留收藏；待办和二维码不受影响。", "Removes clipboard history and image files (optionally keeping starred items). Todos and QR codes are untouched."),
                ActionButton(L("清空历史…", "Clear…"), accent: false, () => ShowClearHistoryConfirmation(clearStatus)))));
        page.Children.Add(clearStatus);

        var defaultLimits = ClipboardHistoryLimits.Default;
        var storageCustomizedCount =
            (limits.MaximumTextItemBytes != defaultLimits.MaximumTextItemBytes ? 1 : 0)
            + (limits.MaximumTotalTextBytes != defaultLimits.MaximumTotalTextBytes ? 1 : 0)
            + (limits.MaximumImageBytes != defaultLimits.MaximumImageBytes ? 1 : 0)
            + (limits.MaximumImagePixels != defaultLimits.MaximumImagePixels ? 1 : 0)
            + (limits.MaximumImageDiskBytes != defaultLimits.MaximumImageDiskBytes ? 1 : 0);

        page.Children.Add(BuildAdvancedDrawer(
            "storage",
            L("单条与总量文本、图片像素及磁盘上限预算", "Text, image pixel, and disk usage protection budgets"),
            storageCustomizedCount,
            () =>
            {
                var advanced = new StackPanel { Spacing = 16 };
                var calmNote = BuildInlineHintBanner(
                    L("这些阈值用于保护内存与磁盘不被超大文本或超长截图占满，一般保持默认即可。", "These caps protect memory and disk from oversized text or very long screenshots. Defaults work well for most users."));
                calmNote.Margin = new Thickness(0);
                advanced.Children.Add(calmNote);

                advanced.Children.Add(Group(L("高级存储与内存保护预算", "Advanced Storage & Memory Budgets"), null,
                    Row(L("单条文本上限（MB）", "Max Single Text Size (MB)"), null, textItem),
                    Row(L("文本总量上限（MB）", "Max Total Text Size (MB)"), null, textTotal),
                    Row(L("单张图片上限（MB）", "Max Single Image Size (MB)"), null, imageItem),
                    Row(L("单张图片像素上限（百万像素）", "Max Image Pixels (MP)"), L("超过的图片（例如超长截图）不保存到历史，避免占用大量内存。", "Larger images (e.g., very long screenshots) are skipped to avoid high memory usage."), imagePixels),
                    Row(L("图片磁盘总量（GB）", "Max Image Disk Usage (GB)"), null, imageTotal)));

                advancedStatus = Label(basicStatus.Text, 12, _palette.TextMuted, FontWeights.SemiBold);
                advancedStatus.TextWrapping = TextWrapping.Wrap;
                advancedStatus.VerticalAlignment = VerticalAlignment.Center;
                advanced.Children.Add(BuildLimitsActionBar(advancedStatus));
                return advanced;
            },
            out expandStorageAdvanced));
    }

    private void ShowClearHistoryConfirmation(TextBlock status)
    {
        if (_clearDialog is not null) return;
        var state = new HistoryDeleteConfirmation(HistoryFilter.All, favorites: false, L("全部", "All"));
        _clearDialog = new DeleteConfirmationView(_palette, state, _history.CountRecords, async deletion =>
        {
            CloseClearHistoryConfirmation();
            status.Visibility = Visibility.Visible;
            try
            {
                var removed = await Task.Run(() => _history.DeleteRecords(deletion));
                status.Text = removed > 0
                    ? L($"已清空 {removed} 条记录。", $"Cleared {removed} items.")
                    : L("没有可清空的记录。", "No items to clear.");
                status.Foreground = Palette.Brush(_palette.Success);
                UpdateUsage();
            }
            catch (Exception error)
            {
                Log.Error("清空历史失败", error);
                status.Text = L("清空失败，请检查磁盘空间和文件权限。", "Failed to clear history. Check disk space and file permissions.");
                status.Foreground = Palette.Brush(_palette.Danger);
            }
        }, CloseClearHistoryConfirmation, withScrim: true);
        Grid.SetColumnSpan(_clearDialog.Element, 3);
        _root.Children.Add(_clearDialog.Element);
    }

    private void CloseClearHistoryConfirmation()
    {
        if (_clearDialog is null) return;
        _root.Children.Remove(_clearDialog.Element);
        _clearDialog = null;
    }

    private async void UpdateUsage()
    {
        if (_closed || _usage is not { } target) return; // 当前不在“历史与存储”页
        try
        {
            var usage = await Task.Run(() => _history.Usage());
            if (_closed || !ReferenceEquals(_usage, target)) return;
            target.Text = L(
                $"当前共 {usage.RecordCount} 条记录，文本 {ClipboardRecordFactory.FormatBytes(usage.TextBytes)}，图片 {usage.ImageRecordCount} 张、{ClipboardRecordFactory.FormatBytes(usage.ImageBytes)}。",
                $"{usage.RecordCount} items total · Text {ClipboardRecordFactory.FormatBytes(usage.TextBytes)} · {usage.ImageRecordCount} images ({ClipboardRecordFactory.FormatBytes(usage.ImageBytes)}).");
            if (_usageBudgetHint is { } hint)
            {
                var maxDisk = _settings.Current.HistoryLimits.MaximumImageDiskBytes;
                var over80 = maxDisk > 0 && usage.ImageBytes >= maxDisk * 0.8;
                hint.Visibility = over80 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch (Exception error)
        {
            Log.Error("读取历史用量失败", error);
        }
    }

    private void BuildHotKeys(StackPanel page)
    {
        var current = _settings.Current;
        var status = Label("", 12, _palette.TextMuted, FontWeights.SemiBold);
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(4, 0, 4, 0);
        status.Visibility = Visibility.Collapsed;

        Action? refreshAnnotationOverrideHint = null;
        // 与 mac 相同：后设置的生效，同一作用域内原来所在的位置自动清空；截图快捷键不能被占用。
        FrameworkElement Box(HotKeySlot slot, bool allowsSingleKey = false)
        {
            var box = new HotKeyBox(HotKeyAssignment.Get(_settings.Current, slot), allowsSingleKey);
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

        var todoRoutingHint = BuildInlineHintBanner(
            current.OpenTodoInHistoryPanel && current.HistoryTabs.ContainsTodos
                ? L("待办快捷键当前会在历史面板「待办」标签中打开，可在通用 › 高级设置调整 →", "Todos shortcut currently opens the Todos tab in History; change in General › Advanced →")
                : L("待办快捷键当前会打开独立待办面板，可在通用 › 高级设置改为在历史面板打开 →", "Todos shortcut currently opens the standalone panel; switch to History in General › Advanced →"),
            onClick: () =>
            {
                _expandedAdvancedSections.Add("general");
                ShowSection(0, focusAdvanced: true);
            });

        page.Children.Add(Group(L("全局快捷键", "Global Shortcuts"), L("在任何应用中都可以使用。点击输入框后按下新的组合键；Backspace 清除，Esc 取消。F1–F24 可以单独作为快捷键。", "Works in any app. Click a box and press a new key combination; Backspace to clear, Esc to cancel. F1–F24 can be used alone."),
            Row(L("打开历史面板", "Open History"), null, Box(HotKeySlot.History)),
            Row(L("区域截图", "Screenshot"), null, Box(HotKeySlot.Screenshot)),
            Row(L("识别文字", "OCR"), L("截图后直接识别选区里的文字。", "Capture a region and recognize text immediately."), Box(HotKeySlot.Ocr)),
            Row(L("待办", "Todos"), null, Box(HotKeySlot.Todo)),
            todoRoutingHint,
            Row(L("拼图", "Collage"), null, Box(HotKeySlot.Collage)),
            Row(L("切换贴图穿透", "Toggle Pin Click-Through"), L("切换所有已打开贴图的鼠标点击穿透状态（默认 Ctrl+Alt+Shift+P）。", "Toggle mouse click-through for all open pins (default Ctrl+Alt+Shift+P)."), Box(HotKeySlot.PinClickThroughToggle))));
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
            + (current.CopyHotKey != defaults.CopyHotKey ? 1 : 0)
            + (current.ScreenshotSaveHotKey != defaults.ScreenshotSaveHotKey ? 1 : 0)
            + (current.ScreenshotLongCaptureHotKey != defaults.ScreenshotLongCaptureHotKey ? 1 : 0)
            + (current.ScreenshotOcrHotKey != defaults.ScreenshotOcrHotKey ? 1 : 0)
            + (current.ScreenshotRecordHotKey != defaults.ScreenshotRecordHotKey ? 1 : 0)
            + (current.ScreenshotColorPickerHotKey != defaults.ScreenshotColorPickerHotKey ? 1 : 0)
            + (current.PreviousRegionHotKey != defaults.PreviousRegionHotKey ? 1 : 0)
            + (current.NextRegionHotKey != defaults.NextRegionHotKey ? 1 : 0)
            + current.QuickActions.Count;

        var hasAnyCustomHotKey =
            current.HistoryHotKey != defaults.HistoryHotKey
            || current.ScreenshotHotKey != defaults.ScreenshotHotKey
            || current.OcrHotKey != defaults.OcrHotKey
            || current.TodoHotKey != defaults.TodoHotKey
            || current.CollageHotKey != defaults.CollageHotKey
            || current.PinClickThroughToggleHotKey != defaults.PinClickThroughToggleHotKey
            || current.PinHotKey != defaults.PinHotKey
            || current.FavoriteHotKey != defaults.FavoriteHotKey
            || current.CopyHotKey != defaults.CopyHotKey
            || current.ScreenshotSaveHotKey != defaults.ScreenshotSaveHotKey
            || current.ScreenshotLongCaptureHotKey != defaults.ScreenshotLongCaptureHotKey
            || current.ScreenshotOcrHotKey != defaults.ScreenshotOcrHotKey
            || current.ScreenshotRecordHotKey != defaults.ScreenshotRecordHotKey
            || current.ScreenshotColorPickerHotKey != defaults.ScreenshotColorPickerHotKey
            || current.PreviousRegionHotKey != defaults.PreviousRegionHotKey
            || current.NextRegionHotKey != defaults.NextRegionHotKey;

        page.Children.Add(BuildAdvancedDrawer(
            "hotkeys",
            L("面板内快捷键、截图面板快捷键、快速操作与内置按键", "In-panel shortcuts, screenshot panel shortcuts, quick actions, and built-in controls"),
            shortcutsCustomizedCount,
            () =>
            {
                var advanced = new StackPanel { Spacing = 20 };

                advanced.Children.Add(Group(L("面板内快捷键", "In-Panel Shortcuts"), L("只在历史面板或截图标注时生效。", "Active inside the history panel or screenshot annotation."),
                    Row(L("钉到屏幕", "Pin to Screen"), L("把截图或历史记录钉在屏幕上。", "Pin a screenshot or history item above other windows."), Box(HotKeySlot.Pin)),
                    Row(L("收藏／取消收藏", "Star / Unstar"), L("在历史面板中切换选中记录的收藏状态。", "Toggle star status for the selected item in history."), Box(HotKeySlot.Favorite))));

                var annotationConflictBanner = BuildInlineHintBanner("", warning: true);
                annotationConflictBanner.Margin = new Thickness(14, 10, 14, 10);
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
                    L(
                        "仅在截图面板出现后生效（复制、保存、长截图、OCR、录屏与取色需先框选区域）；输入文字标注时单键快捷键会自动暂停，避免误触。支持单键或组合键，Backspace / Delete 清除，Esc 取消。",
                        "Only active after the screenshot panel appears (Copy, Save, Long Screenshot, OCR, Record, and Color Picker require an active selection). Single-key shortcuts pause while typing text annotations. Supports single keys or shortcuts; Backspace / Delete to clear, Esc to cancel."),
                    showNewBadge: IsFeatureUnseen(FeatureBadgeCatalog.ScreenshotPanelShortcutsId),
                    Row(L("复制", "Copy"), L("截图标注时复制当前画面。", "Copy during screenshot annotation."), Box(HotKeySlot.Copy)),
                    Row(L("保存图片", "Save Screenshot"), L("将当前截图保存为图片文件（默认 Ctrl+S）。", "Save the screenshot as an image file (default Ctrl+S)."), Box(HotKeySlot.ScreenshotSave, allowsSingleKey: true)),
                    Row(L("长截图", "Long Screenshot"), L("滚动选区内容并自动拼接长图（默认 S）。", "Scroll inside the region to stitch a long image (default S)."), Box(HotKeySlot.ScreenshotLongCapture, allowsSingleKey: true)),
                    Row(L("文字识别（OCR）", "OCR Text"), L("识别截图中的文字，支持复制与翻译（默认 Ctrl+O）。", "Recognize text in the capture to copy or translate (default Ctrl+O)."), Box(HotKeySlot.ScreenshotOcr, allowsSingleKey: true)),
                    Row(L("区域录屏", "Record Region"), L("录制选区画面并导出为 MP4 或 GIF（默认 Ctrl+R）。", "Record the selected region as MP4 or GIF (default Ctrl+R)."), Box(HotKeySlot.ScreenshotRecord, allowsSingleKey: true)),
                    Row(L("取色器", "Color Picker"), L("吸取屏幕像素颜色，单击即可复制（默认 C）。", "Sample any pixel color; click to copy (default C)."), Box(HotKeySlot.ScreenshotColorPicker, allowsSingleKey: true)),
                    Row(L("上一截图区域", "Prev Region"), L("截图时切换到之前记住的选区（默认 ,）。", "Cycle back to a previously captured region (default ,)."), Box(HotKeySlot.PreviousRegion, allowsSingleKey: true)),
                    Row(L("下一截图区域", "Next Region"), L("截图时切换到下一次记住的选区（默认 .）。", "Cycle forward to a remembered capture region (default .)."), Box(HotKeySlot.NextRegion, allowsSingleKey: true)),
                    annotationConflictBanner);
                refreshAnnotationOverrideHint = RefreshAnnotationConflictBanner;
                RefreshAnnotationConflictBanner();
                advanced.Children.Add(screenshotPanelGroup);

                BuildQuickActions(advanced);

                advanced.Children.Add(Group(L("历史面板内的固定按键", "Built-in History Controls"), null,
                    ShortcutRow(L("粘贴选中的记录", "Paste selected item"), L("Enter / 双击", "Enter / Double-click")),
                    ShortcutRow(L("选择上一条 / 下一条", "Select previous / next"), "← → / ↑ ↓"),
                    ShortcutRow(L("搜索", "Search"), "Ctrl+F"),
                    ShortcutRow(L("切换筛选", "Switch filter"), "Tab / Ctrl+1–7"),
                    ShortcutRow(L("删除选中的记录", "Delete selected item"), "Shift+Delete / Ctrl+Backspace"),
                    ShortcutRow(L("清空搜索 / 关闭面板", "Clear search / Close panel"), "Esc")));

                if (hasAnyCustomHotKey)
                {
                    advanced.Children.Add(ActionButton(L("恢复默认快捷键", "Reset to Defaults"), accent: false, () =>
                    {
                        _settings.Update(s => s with
                        {
                            HistoryHotKey = defaults.HistoryHotKey,
                            ScreenshotHotKey = defaults.ScreenshotHotKey,
                            OcrHotKey = defaults.OcrHotKey,
                            TodoHotKey = defaults.TodoHotKey,
                            CollageHotKey = defaults.CollageHotKey,
                            PinClickThroughToggleHotKey = defaults.PinClickThroughToggleHotKey,
                            PinHotKey = defaults.PinHotKey,
                            FavoriteHotKey = defaults.FavoriteHotKey,
                            CopyHotKey = defaults.CopyHotKey,
                            ScreenshotSaveHotKey = defaults.ScreenshotSaveHotKey,
                            ScreenshotLongCaptureHotKey = defaults.ScreenshotLongCaptureHotKey,
                            ScreenshotOcrHotKey = defaults.ScreenshotOcrHotKey,
                            ScreenshotRecordHotKey = defaults.ScreenshotRecordHotKey,
                            ScreenshotColorPickerHotKey = defaults.ScreenshotColorPickerHotKey,
                            PreviousRegionHotKey = defaults.PreviousRegionHotKey,
                            NextRegionHotKey = defaults.NextRegionHotKey,
                        });
                        _hotKeyStatus = L("已恢复默认快捷键。", "Shortcuts reset to defaults.");
                        _hotKeyStatusColor = _palette.Success;
                        ShowSection(_section, focusAdvanced: true);
                    }));
                }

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
        page.Children.Add(Group(
            L("选区后动作", "After Selection"),
            L("框选完成松开鼠标时直接执行；按住 Alt 键松开可临时进入完整标注。", "Runs automatically on mouse-up after selecting a region; hold Alt on release to enter full annotation mode."),
            Row(
                L("默认动作", "Default Action"),
                null,
                Segmented(
                    [L("标注", "Annotate"), L("复制", "Copy"), L("钉图", "Pin"), L("保存", "Save"), "OCR"],
                    (int)current.ScreenshotPostSelectionAction,
                    index => _settings.Update(settings => settings with { ScreenshotPostSelectionAction = (ScreenshotPostSelectionAction)index })))));

        var radius = Number((long)current.ScreenshotOutputRadius, 0, 200);
        var padding = Number(current.ScreenshotPadding, 0, 120);
        radius.ValueChanged += (_, _) => { if (double.IsFinite(radius.Value)) _settings.Update(settings => settings with { ScreenshotOutputRadius = radius.Value }); };
        padding.ValueChanged += (_, _) => { if (double.IsFinite(padding.Value)) _settings.Update(settings => settings with { ScreenshotPadding = (int)padding.Value }); };
        page.Children.Add(Group(L("输出样式", "Output Style"), L("复制、保存共用；钉图仅保留圆角，不保留外边距，改用主题色阴影。", "Applies to copy and save; pins keep corner radius without outer padding and use a tinted shadow."),
            Row(L("圆角", "Corner Radius"), null, radius), Row(L("外边距", "Padding"), null, padding),
            Row(L("阴影", "Shadow"), null, Toggle(current.ScreenshotShadow, value => _settings.Update(settings => settings with { ScreenshotShadow = value }))),
            Row(L("边距背景", "Padding Background"), null, Segmented([L("透明", "Transparent"), L("白色", "White"), L("深色", "Dark")], current.ScreenshotBackground == 0 ? 0 : current.ScreenshotBackground == 0xFFFFFFFF ? 1 : 2,
                index => _settings.Update(settings => settings with { ScreenshotBackground = index switch { 1 => 0xFFFFFFFF, 2 => 0xFF14141A, _ => 0u } })))));

        page.Children.Add(Group(L("选区记忆", "Selection Memory"), null,
            Row(L("记住屏幕", "Remember Screen"), L("保留最近五次画面、选区和标注；关闭立即删除。", "Keeps the last 5 captures, selections, and annotations; turning off clears them immediately."), Toggle(current.ScreenshotMemory, value =>
            {
                _settings.Update(settings => settings with { ScreenshotMemory = value });
                if (!value)
                {
                    try { Services.CaptureMemory.Clear(); }
                    catch (Exception error) { Log.Error("清理截图记忆失败", error); }
                }
            }))));

        page.Children.Add(Group(L("贴图", "Pins"), null,
            Row(L("启动时恢复贴图", "Restore Pins on Launch"), L("重新打开 PastePlus 时自动恢复上次未关闭的贴图（点击穿透始终默认关闭）。", "Automatically restore previously open pins on relaunch (click-through always resets to off)."),
                Toggle(current.RestorePinsOnLaunch, value => _settings.Update(settings => settings with { RestorePinsOnLaunch = value })))));

        page.Children.Add(BuildOcrGroup());

        page.Children.Add(BuildTranslationGroup());

        BuildQuickPresets(page);

        page.Children.Add(Footnote(L(
            "圆角、外边距和阴影也可以在截图工具条里直接调。截图工具条提供取色、文字识别、长截图和录屏；OCR 翻译仅在你配置 API 并点击翻译时发起。",
            "Corner radius, padding, and shadow can also be adjusted in the screenshot toolbar, alongside color picker, OCR, scrolling capture, and screen recording. OCR translation runs only when you configure an API and click Translate.")));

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
            L("元素吸附延迟与标注工具习惯", "Element snap delay and annotation behavior"),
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
                    Width = 150,
                    Value = initialDelay,
                    IsThumbToolTipEnabled = false,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetName(delaySlider, L("元素吸附延迟", "Element Snap Delay"));
                var delayLabel = new TextBlock
                {
                    Text = $"{initialDelay} ms",
                    FontSize = 11,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    Foreground = Palette.Brush(_palette.TextSecondary),
                    MinWidth = 48,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var resetDelay = IconButton(_palette, Icons.Refresh,
                    L($"恢复默认（{CaptureElementPolicy.DefaultSnapDelayMs} ms，即时吸附）", $"Reset to default ({CaptureElementPolicy.DefaultSnapDelayMs} ms, instant)"), () =>
                {
                    delaySlider.Value = CaptureElementPolicy.DefaultSnapDelayMs;
                });
                void SyncResetDelay(int ms)
                {
                    var isDefault = ms == CaptureElementPolicy.DefaultSnapDelayMs;
                    resetDelay.Opacity = isDefault ? 0.42 : 1;
                    resetDelay.IsHitTestVisible = !isDefault;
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
                var delayControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                delayControls.Children.Add(delaySlider);
                delayControls.Children.Add(delayLabel);
                delayControls.Children.Add(resetDelay);

                advanced.Children.Add(Group(L("选区与吸附", "Selection & Snapping"), L("0 ms 为即时吸附；调大后，指针停留这段时间才识别更细的控件（窗口切换始终即时）。滚动鼠标滚轮可逐级放大或缩小吸附范围。", "0 ms snaps instantly; larger values wait this long before detecting finer controls (window changes stay instant). Scroll the mouse wheel to step up or down the snap hierarchy."),
                    Row(L("元素吸附延迟", "Element Snap Delay"), null, delayControls),
                    Row(
                        L("穿透截取被遮挡窗口", "Capture Occluded Windows"),
                        L("自动吸附到下方窗口或其元素时，悬停透视预览并截取该窗口无遮挡的实际画面（不改变系统窗口顺序，手动框选仍截视觉合成画面）。", "When snapping to a lower window or its elements, preview and capture the window's unoccluded content without reordering system windows (manual marquee drag still captures the visual composite)."),
                        Toggle(latest.ScreenshotCaptureOccludedWindows, value => _settings.Update(settings => settings with { ScreenshotCaptureOccludedWindows = value })))));

                advanced.Children.Add(Group(L("显示与色彩", "Display & Color"), null,
                    Row(L("HDR 色调映射", "HDR Tone Mapping"), L("在开启 Windows HDR 的显示器上截图时，自动将高动态范围画面映射为标准 sRGB，避免过曝发白。", "Automatically tone-map HDR displays to standard sRGB during capture to prevent blown-out highlights."),
                        Toggle(latest.ScreenshotHdrToneMapping, value => _settings.Update(settings => settings with { ScreenshotHdrToneMapping = value })))));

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
                    Row(L("编号自动重排", "Auto-Renumber"), L("删除中间的序号后补齐后续编号。", "Renumbers remaining badges when an earlier one is deleted."), Toggle(latest.ScreenshotRenumber, value => _settings.Update(settings => settings with { ScreenshotRenumber = value }))),
                    Row(L("标注序号", "Sequence Numbers"), L("文字和图形共用连续编号。", "Share sequential numbering across text and shapes."), Toggle(latest.ScreenshotNumberedAnnotations, value => _settings.Update(settings => settings with { ScreenshotNumberedAnnotations = value }))));
                SetGroupRowVisibility(annotationsGroup, defaultToolRow, !latest.ScreenshotRememberLastAnnotationTool);
                advanced.Children.Add(annotationsGroup);

                return advanced;
            },
            out var expandScreenshotAdvanced));
        _pendingFocusAdvanced = expandScreenshotAdvanced;
    }

    private void BuildDiagnostics(StackPanel page)
    {
        page.Children.Add(Group(L("日志与数据", "Logs & Data"), null,
            Row(L("发送反馈", "Send Feedback"), L("用默认邮件应用给开发者写信，并打开日志文件夹，把日志拖进邮件即可。", "Opens your default email app and the logs folder so you can drag logs into the email."), ActionButton(L("发送反馈", "Send"), accent: false, SendFeedback)),
            Row(L("诊断日志", "Diagnostic Logs"), L("遇到问题时把这里的日志发给开发者。", "Share these logs when reporting an issue."), OpenFolderButton(_paths.Logs)),
            Row(L("数据目录", "Data Directory"), _paths.Root, OpenFolderButton(_paths.Root))));
    }

    // ───────────── 设置卡片 ─────────────

    /// <summary>一组设置：卡片外上方是组标题，卡片里是若干行，行间有细分隔线，卡片外下方是可选脚注。</summary>
    private StackPanel Group(string title, string? footnote, params FrameworkElement[] rows) =>
        GroupWithBadge(title, footnote, showNewBadge: false, rows);

    private StackPanel GroupWithBadge(string title, string? footnote, bool showNewBadge, params FrameworkElement[] rows)
    {
        var list = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) list.Children.Add(new Border { Height = 1, Margin = new Thickness(14, 0, 0, 0), Background = Palette.Brush(_palette.BorderSubtle) });
            list.Children.Add(rows[i]);
        }
        var group = new StackPanel { Spacing = 7 };
        if (showNewBadge)
        {
            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(4, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            titleRow.Children.Add(Label(title, 12, _palette.TextSecondary, FontWeights.SemiBold));
            titleRow.Children.Add(NewBadgePill());
            group.Children.Add(titleRow);
        }
        else
        {
            group.Children.Add(GroupTitle(title));
        }
        group.Children.Add(Card(list));
        if (footnote is not null) group.Children.Add(Footnote(footnote));
        return group;
    }

    private Border Card(UIElement content) => new()
    {
        CornerRadius = new CornerRadius(_palette.CardCorner),
        Background = Palette.Brush(_palette.BgElevated),
        BorderBrush = Palette.Brush(_palette.BorderSubtle),
        BorderThickness = new Thickness(1),
        Child = content,
    };

    private TextBlock GroupTitle(string title)
    {
        var label = Label(title, 12, _palette.TextSecondary, FontWeights.SemiBold);
        label.Margin = new Thickness(4, 0, 4, 0);
        return label;
    }

    private TextBlock Footnote(string text)
    {
        var label = Label(text, 11, _palette.TextMuted);
        label.TextWrapping = TextWrapping.Wrap;
        label.Margin = new Thickness(4, 0, 4, 0);
        return label;
    }

    /// <summary>一行设置：左边标题和说明，右边控件。</summary>
    private Grid Row(string title, string? description, FrameworkElement control)
    {
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(title, 13, _palette.TextPrimary, FontWeights.Medium));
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

    private static NumberBox Number(long value, long minimum, long maximum) => new()
    {
        Value = value,
        Minimum = minimum,
        Maximum = maximum,
        Width = 150,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        SmallChange = 1,
    };

    /// <summary>按钮：普通为 bgHighlight 底 + border 描边；强调为 accent 底。</summary>
    private Button ActionButton(string text, bool accent, Action action)
    {
        var button = new Button
        {
            Content = SingleLineContent(text),
            MinHeight = 32,
            Padding = new Thickness(12, 0, 12, 0),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CornerRadius = new CornerRadius(_palette.ControlCorner),
            BorderThickness = new Thickness(1),
        };
        // 轻量样式：按钮模板在悬停、按下时会换用这些资源，直接设 Background 会在悬停时被系统颜色覆盖。
        var background = accent ? _palette.Accent : _palette.BgHighlight;
        var hover = accent ? Palette.Alpha(_palette.Accent, 0.88) : _palette.BgHover;
        var foreground = Palette.Brush(accent ? _palette.AccentForeground : _palette.TextPrimary);
        var border = Palette.Brush(accent ? Palette.Alpha(_palette.Accent, 0.72) : _palette.Border);
        button.Resources["ButtonBackground"] = Palette.Brush(background);
        button.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(hover);
        button.Resources["ButtonBackgroundPressed"] = Palette.Brush(hover, 0.82);
        button.Resources["ButtonBackgroundDisabled"] = Palette.Brush(background, 0.42);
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
            MessageBoxes.Error(Hwnd, "PastePlus", L($"无法打开文件夹选择框：{error.Message}", $"Unable to open folder picker: {error.Message}"));
            return;
        }
        if (picked is null) return;

        var target = FolderLocations.Resolve(picked, FolderLocations.DataFolderName);
        if (FolderLocations.MoveProblem(_paths.Root, target) is { } problem)
        {
            MessageBoxes.Warn(Hwnd, L("无法使用这个位置", "Cannot Use This Folder"), problem);
            return;
        }
        if (!FolderLocations.CanWrite(target, out var reason))
        {
            MessageBoxes.Warn(Hwnd, L("无法使用这个位置", "Cannot Use This Folder"), L($"没有写入 {target} 的权限（{reason}）。请换一个文件夹，不要选 Program Files 等系统目录。", $"No write permission for {target} ({reason}). Choose another folder outside protected system directories."));
            return;
        }
        if (!MessageBoxes.Confirm(Hwnd, L("更改数据位置", "Change Data Location"),
                L($"PastePlus 会重启，并把现有数据移动到：\n{target}\n\n移动完成后原来的文件夹会被删除。数据较多时需要等一会儿，期间请不要关机。",
                  $"PastePlus will restart and move existing data to:\n{target}\n\nThe old folder will be removed after moving. Please do not shut down while moving.")))
            return;
        Log.Info($"请求把数据移动到 {target}");
        _moveData(target);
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

    private static Color Rgb(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
