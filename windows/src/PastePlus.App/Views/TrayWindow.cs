using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Platform;
using PastePlus.Core.Presentation;
using PastePlus.Core.Search;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;
using PastePlus.Native.Clipboard;
using PastePlus.Native.Input;
using PastePlus.Native.Shell;
using PastePlus.Native.Windowing;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 托盘紧凑窗口（mac 菜单栏面板），也是「跟随光标」历史形态的面板：
/// 收藏、文本列表与图片网格，复用历史的查询和粘贴服务；支持搜索、Tab 切换分类、方向键选择、
/// 回车粘贴，滚到底部自动加载下一页，右键菜单与右上角按分类删除。
/// </summary>
internal sealed partial class TrayWindow : Window, IDeviceBarHost
{
    /// <summary>托盘紧凑列表的内存窗口上限（收紧至 240 条，仍支持多页向下滚动加载）。</summary>
    private const int MaxLoadedRecords = 240;
    private static readonly TimeSpan BannerDuration = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ActionBannerDuration = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan IdleReclaimDelay = TimeSpan.FromSeconds(2);

    private readonly HistoryService _history;
    private readonly SettingsService _settings;
    private readonly IPasteTarget _pasteTarget;
    private readonly HistoryStore _store;
    private readonly Func<byte[], Task> _copyImage;
    private readonly Func<HistoryTab?>? _lastHistoryTab;
    private readonly Func<bool>? _hasClickThroughPins;
    private readonly Action? _disableAllClickThrough;
    private readonly Func<bool>? _hasRecentlyClosedPin;
    private readonly Func<Task>? _reopenClosedPin;
    private readonly CollectionExportService? _collectionExport;
    private readonly WindowsClipboard? _clipboard;
    private readonly SyncController? _sync;
    private readonly Grid _root = new();
    private readonly Debouncer _searchDelay;
    private readonly UiTimer _bannerTimer;
    private readonly UiTimer _idleReclaimTimer;
    private readonly List<SurfaceButton> _items = [];
    private readonly List<Func<Task>> _activations = [];
    private readonly List<ClipboardRecord?> _itemRecords = [];
    private readonly HashSet<Guid> _loadedIds = [];
    /// <summary>列表里的相对时间（文本行的说明、图片卡片），复用列表时只刷新它们。</summary>
    private readonly List<(SourceBadge Label, ClipboardRecord Record)> _timeLabels = [];
    /// <summary>图片页已改为纯缩略图，这里恒为空；TrayWindow.Drag.cs 仍在读它。</summary>
    private readonly List<HistoryCard> _imageCards = [];
    /// <summary>图片页的缩略图方格，只需刷新提示里的相对时间。</summary>
    private readonly List<(SurfaceButton Tile, ClipboardRecord Record)> _imageTiles = [];
    /// <summary>还没传完的内容。只能看，不在 <see cref="_items"/> 里，键盘选择会跳过。</summary>
    private readonly List<IncomingTrayItem> _incoming = [];
    private readonly List<ClipboardGroupSummary> _groups = [];
    private readonly Dictionary<Guid, int> _groupColorById = [];
    private Dictionary<Guid, List<Guid>> _membership = [];
    /// <summary>当前列表对应的标签和数据版本：重新打开时都没变就直接复用，不再查询、重建。</summary>
    private HistoryTab? _renderedTab;
    private (long History, long Incoming)? _renderedVersion;
    /// <summary>把正在接收的内容插进一页页读出来的记录里。</summary>
    private HistoryTimeline _timeline = null!;
    private Guid? _renderedCollectingGroupId;
    private MenuFlyout? _activeMenu;
    private bool _menuOpen;
    private bool _pendingReload;
    private bool _pendingKeepSelection;
    private bool _suppressSearchChanged;
    private readonly TypedEventHandler<object, Microsoft.UI.Xaml.WindowActivatedEventArgs> _activated;
    private readonly TypedEventHandler<AppWindow, AppWindowClosingEventArgs> _closing;
    private Palette _palette = Palette.Paper;
    private StackPanel _tabs = null!;
    private Border _deleteButton = null!;
    private FrameworkElement? _selectedTabPill;
    private TextBox _search = null!;
    private readonly ImeCompositionTracker _ime = new();
    private StackPanel _buttonRow = null!;
    private StackPanel _collectingHost = null!;
    private Grid _listHost = null!;
    private ScrollViewer _scroller = null!;
    private StackPanel _list = null!;
    private Grid? _imageRow;
    private Border? _banner;
    private DeleteConfirmationView? _deleteDialog;
    private GroupEditorView? _groupEditor;
    private FolderGridWindow? _folderGrid;
#if PASTEPLUS_DEBUG_TOOLS
    internal FolderGridWindow? DebugFolderGridWindow => _folderGrid;
#endif
    private Guid? _editingGroupId;
    private IReadOnlyList<Guid> _groupDraftRecordIds = [];
    private HistoryTab _tab;
    private WindowHandle _target;
    private int _revision;
    private int _loadedCount;
    private bool _hasMore;
    private bool _loadingMore;
    private int _selected;
    /// <summary>键盘操作或快捷键打开时才高亮选中项，纯鼠标使用保持原样（与 mac 一致）。</summary>
    private bool _showSelection;
    private string _appliedSearch = "";
    private bool _acting;
    private bool _idleReclaimed;
    private bool _destroying;
    private bool _nonActivating;
    private volatile bool _hasSearchText;
    private nint _hwnd;
    private volatile nint _folderGridHwnd;
    private NonActivatingPanelInputMonitor? _nonActivatingInput;
    private DateTimeOffset _openedAt;
    private readonly EventHandler _changed;
    private readonly EventHandler _incomingProgressed;
    private readonly EventHandler _devicesChanged;

    public TrayWindow(HistoryService history, SettingsService settings, IPasteTarget pasteTarget, HistoryStore store, Func<byte[], Task> copyImage, Func<HistoryTab?>? lastHistoryTab = null, Func<bool>? hasClickThroughPins = null, Action? disableAllClickThrough = null, Func<bool>? hasRecentlyClosedPin = null, Func<Task>? reopenClosedPin = null, CollectionExportService? collectionExport = null, WindowsClipboard? clipboard = null, SyncController? sync = null, DeviceBar? deviceBar = null, RecordPreviewController? preview = null)
    {
        _history = history;
        _settings = settings;
        _pasteTarget = pasteTarget;
        _store = store; _copyImage = copyImage;
        _lastHistoryTab = lastHistoryTab;
        _hasClickThroughPins = hasClickThroughPins;
        _disableAllClickThrough = disableAllClickThrough;
        _hasRecentlyClosedPin = hasRecentlyClosedPin;
        _reopenClosedPin = reopenClosedPin;
        _collectionExport = collectionExport;
        _clipboard = clipboard;
        _sync = sync;
        _deviceBar = deviceBar;
        _preview = preview;
        _preview?.Attach(this, RecordPreviewPlace.Dropdown);
        _drag = new RecordDrag(history, deviceBar, this);
        _tab = _settings.Current.HistoryTabs.ResolveTab(_lastHistoryTab?.Invoke());
        Content = _root;
        Title = L("PastePlus 托盘", "PastePlus Tray");
        _hwnd = Hwnd;
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        WindowChrome.HideFromSwitchers(this);
        // 像素、粗野主题用直角；换主题时 ApplyWindowBackdrop 会再同步一次。
        WindowHelper.SetCornerPreference(Hwnd, _palette.PanelCorner > 0);
        _activated = (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated
                && !_destroying && !_nonActivating && !_acting && !_menuOpen && !_drag.IsActive
                && _folderGrid?.IsOpen != true && _groupEditor is null && _deleteDialog is null
                && DateTimeOffset.UtcNow - _openedAt > TimeSpan.FromMilliseconds(250))
            {
                var (cx, cy) = WindowHelper.CursorPosition();
                if (_preview?.ContainsScreenPoint(cx, cy, RecordPreviewPlace.Dropdown) == true) return;
                if (_deviceBar?.Contains(cx, cy) == true) return;
                Hide();
            }
        };
        Activated += _activated;
        _closing = (_, args) =>
        {
            if (_destroying) return;
            args.Cancel = true;
            Hide();
        };
        AppWindow.Closing += _closing;
        _searchDelay = new Debouncer(DispatcherQueue, TimeSpan.FromMilliseconds(150), () =>
        {
            if (_search.Text != _appliedSearch) Reload();
        });
        _bannerTimer = new UiTimer(DispatcherQueue, BannerDuration, HideBanner);
        _idleReclaimTimer = new UiTimer(DispatcherQueue, IdleReclaimDelay, ReclaimIdleMemoryIfHidden);
        // PreviewKeyDown 先于输入框处理按键，焦点在搜索框里时方向键、Tab、回车也能操作列表。
        _root.PreviewKeyDown += OnPreviewKeyDown;
        _ime.Attach(_root);
        RecordDragSource.Calm(_root, () => _drag.IsActive);
        BuildChrome();
        _changed = (_, _) => DispatcherQueue.TryEnqueue(() => { if (!_destroying && AppWindow.IsVisible) Reload(keepSelection: true); });
        _history.Changed += _changed;
        _incomingProgressed = (_, _) =>
        {
            if (AppWindow.IsVisible) RefreshIncoming();
        };
        _devicesChanged = (_, _) =>
        {
            if (AppWindow.IsVisible) RefreshTimes();
        };
        if (_sync is not null)
        {
            _sync.IncomingChanged += _changed;
            _sync.IncomingProgressed += _incomingProgressed;
            _sync.DevicesChanged += _devicesChanged;
            _sync.Outgoing.Changed += OnDeliveryChanged;
        }
    }

    public void Destroy()
    {
        _destroying = true;
        _history.Changed -= _changed;
        if (_sync is not null)
        {
            _sync.IncomingChanged -= _changed;
            _sync.IncomingProgressed -= _incomingProgressed;
            _sync.DevicesChanged -= _devicesChanged;
            _sync.Outgoing.Changed -= OnDeliveryChanged;
        }
        AppWindow.Closing -= _closing;
        Activated -= _activated;
        _preview?.OnHostWillHide(RecordPreviewPlace.Dropdown);
        _deviceBar?.HostDidHide(this);
        _drag.Reset();
        CloseActiveMenu();
        _pendingReload = false;
        _pendingKeepSelection = false;
        _bannerTimer.Dispose();
        _idleReclaimTimer.Dispose();
        _searchDelay.Dispose();
        StopNonActivatingInput();
        _folderGrid?.Destroy();
        _folderGrid = null;
        Close();
    }

    private nint Hwnd => Win32Interop.GetWindowFromWindowId(AppWindow.Id);
    public event EventHandler? SettingsRequested;
    public event EventHandler? HistoryRequested;
    public event EventHandler<string>? Notice;
    public event EventHandler<bool>? UtilitiesRequested;
    public event EventHandler<ClipboardRecord>? PinRequested;
    public event EventHandler<ClipboardRecord>? TodoRequested;
    public event EventHandler<ClipboardRecord>? QrRequested;
    public event EventHandler<ClipboardRecord>? CollageRequested;
    public event EventHandler<HistoryTab>? TabChanged;

    public HistoryTab CurrentTab => _tab;

    public bool IsPanelVisible => AppWindow.IsVisible;

    /// <summary>贴图穿透状态或最近关闭贴图栈变化时刷新顶栏控制胶囊。</summary>
    public void RefreshPinControls()
    {
        if (_destroying || _collectingHost is null) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_destroying || !AppWindow.IsVisible) return;
            UpdateCollectingBanner();
        });
    }

    public void ApplyTabSettings()
    {
        var resolved = _settings.Current.HistoryTabs.ResolveTab(_tab);
        var changed = resolved != _tab;
        _tab = resolved;
        _renderedTab = null;
        if (_tabs is not null) RenderTabs();
        if (changed) TabChanged?.Invoke(this, _tab);
        if (AppWindow.IsVisible) Reload();
    }

    internal void ApplyTheme(Palette palette)
    {
        if (palette == _palette) return;
        _palette = palette;
        _idleReclaimTimer.Stop();
        if (AppWindow.IsVisible) _idleReclaimed = false;
        _folderGrid?.ClosePopup(refocusParent: false);
        BuildChrome();
        if (AppWindow.IsVisible) Reload();
    }

    public void ApplyTheme(AppTheme _) => ApplyTheme(Palette.For(_settings.Current));

    public void ApplyLanguage()
    {
        Title = L("PastePlus 托盘", "PastePlus Tray");
        _idleReclaimTimer.Stop();
        if (AppWindow.IsVisible) _idleReclaimed = false;
        _folderGrid?.ClosePopup(refocusParent: false);
        BuildChrome();
        if (AppWindow.IsVisible) Reload();
    }

    /// <summary>点击托盘图标：在托盘上方弹出。</summary>
    public void Toggle(WindowHandle lastExternalTarget)
    {
        if (AppWindow.IsVisible) { Hide(); return; }
        Open(lastExternalTarget, atCursor: false);
    }

    /// <summary>「跟随光标」形态的历史快捷键：在鼠标旁弹出，不抢目标窗口焦点。</summary>
    public void ToggleAtCursor(WindowHandle lastExternalTarget, bool nonActivating = true)
    {
        if (AppWindow.IsVisible) { Hide(); return; }
        Open(lastExternalTarget, atCursor: true, nonActivating: nonActivating);
    }

    /// <summary>只打开不切换：启动、重复启动、托盘菜单和待办快捷键在「跟随光标」形态下使用。</summary>
    public void ShowAtCursor(WindowHandle lastExternalTarget, HistoryTab? targetTab = null, bool nonActivating = false)
    {
        _idleReclaimTimer.Stop();
        _idleReclaimed = false;
        if (!AppWindow.IsVisible)
        {
            Open(lastExternalTarget, atCursor: true, targetTab, nonActivating: nonActivating);
            return;
        }
        var tabs = _settings.Current.HistoryTabs;
        if (targetTab is { } requested && tabs.IsVisible(requested))
        {
            SetSearchTextSilently("");
            SelectTab(requested);
            return;
        }
        var resolved = tabs.ResolveTab(_lastHistoryTab?.Invoke() ?? _tab);
        if (resolved != _tab)
        {
            SetSearchTextSilently("");
            SelectTab(resolved);
        }
    }

    private void Open(WindowHandle lastExternalTarget, bool atCursor, HistoryTab? targetTab = null, bool nonActivating = false)
    {
        _idleReclaimTimer.Stop();
        _idleReclaimed = false;
        _target = PasteTargetPolicy.ResolveTarget(_pasteTarget.CaptureForeground(), lastExternalTarget, _target, preserveExisting: AppWindow.IsVisible);
        _openedAt = DateTimeOffset.UtcNow;
        _folderGrid?.ClosePopup(refocusParent: false);
        _folderGridHwnd = 0;
        CloseGroupEditor(refocus: false);
        CloseDeleteConfirmation(refocus: false);
        HideBanner();
        var tabs = _settings.Current.HistoryTabs;
        var previousTab = _tab;
        _tab = targetTab is { } requested && tabs.IsVisible(requested)
            ? requested
            : tabs.ResolveTab(_lastHistoryTab?.Invoke() ?? _tab);
        if (_tab != previousTab) TabChanged?.Invoke(this, _tab);
        SetSearchTextSilently("");
        _selected = 0;
        _showSelection = atCursor;
        var (cursorX, cursorY) = WindowHelper.CursorPosition();
        var area = DisplayArea.GetFromPoint(new PointInt32(cursorX, cursorY), DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Move(new PointInt32(area.X, area.Y));
        var scale = Math.Max(0.5, WindowHelper.ScaleFor(Hwnd));
        var width = Math.Min(area.Width, (int)(TrayPanelLayout.Width * scale));
        var height = Math.Min(area.Height, (int)(TrayPanelLayout.Height * scale));
        if (atCursor)
        {
            var (x, y, w, h) = CursorPanelAnchor.Frame(cursorX, cursorY, width, height, area.X, area.Y, area.Width, area.Height, scale);
            AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        else
        {
            AppWindow.MoveAndResize(new RectInt32(Math.Clamp(cursorX - width / 2, area.X, area.X + area.Width - width),
                Math.Clamp(cursorY - height - (int)(6 * scale), area.Y, area.Y + area.Height - height), width, height));
        }

        var useNonActivating = nonActivating && !PasteTarget.IsForegroundElevatedAboveUs();
        StopNonActivatingInput();
        WindowHelper.SetActivationDisabled(Hwnd, useNonActivating);
        if (useNonActivating)
        {
            AppWindow.Show(activateWindow: false);
            WindowHelper.RaiseTopmost(Hwnd);
            StartNonActivatingInput();
        }
        else
        {
            AppWindow.Show();
            Activate();
            WindowHelper.BringToForeground(Hwnd);
        }

        Reload();
        // 内容没变时标签栏不会重建，这里保证当前标签露出来，不沿用上次的滚动位置。
        _selectedTabPill?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        if (!_nonActivating) _search.Focus(FocusState.Programmatic);
        if (_deviceBar is not null) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, _deviceBar.Prepare);
    }

    internal void OnExternalForegroundChanged(WindowHandle foreground)
    {
        if (_destroying || !_nonActivating || !AppWindow.IsVisible || _acting || _menuOpen || _drag.IsActive) return;
        if (_folderGrid?.IsOpen == true || _groupEditor is not null || _deleteDialog is not null) return;
        if (DateTimeOffset.UtcNow - _openedAt <= TimeSpan.FromMilliseconds(250)) return;
        if (!foreground.IsEmpty && foreground != _target) Hide();
    }

    private void StartNonActivatingInput()
    {
        StopNonActivatingInput();
        var monitor = new NonActivatingPanelInputMonitor(
            ClassifyNonActivatingKey,
            evt => DispatcherQueue.TryEnqueue(() => _ = HandleNonActivatingKeyAsync(evt)),
            IsPointInsidePanelOrPopup,
            (x, y) => DispatcherQueue.TryEnqueue(() => OnOutsideMouseDownWhileNonActivating(x, y)));
        if (!monitor.IsInstalled)
        {
            monitor.Dispose();
            WindowHelper.SetActivationDisabled(Hwnd, false);
            Activate();
            WindowHelper.BringToForeground(Hwnd);
            return;
        }
        _nonActivatingInput = monitor;
        _nonActivating = true;
    }

    private void StopNonActivatingInput()
    {
        _nonActivating = false;
        var monitor = _nonActivatingInput;
        _nonActivatingInput = null;
        monitor?.Dispose();
    }

    private void ActivateForInput(TextBox? focusBox = null, bool selectAll = false)
    {
        if (_destroying || !AppWindow.IsVisible) return;
        var wasNonActivating = _nonActivating;
        StopNonActivatingInput();
        if (wasNonActivating)
        {
            WindowHelper.SetActivationDisabled(Hwnd, false);
            Activate();
            WindowHelper.BringToForeground(Hwnd);
        }
        if (focusBox is not null)
        {
            if (ReferenceEquals(focusBox, _search)) _isBrowsingResults = false;
            focusBox.Focus(FocusState.Keyboard);
            if (selectAll) focusBox.SelectAll();
        }
    }

    private NonActivatingKeyDecision ClassifyNonActivatingKey(uint keyCode, uint modifiers)
    {
        var settings = _settings.Current;
        var folderOpen = _folderGridHwnd != 0;
        var choosingDevice = _deviceBar?.IsChoosing(this) == true;
        return PanelKeyPolicy.ClassifyNonActivatingKey(
            keyCode,
            modifiers,
            autoActivateOnTyping: !folderOpen,
            historyHotKey: settings.HistoryHotKey,
            todoHotKey: settings.TodoHotKey,
            favoriteHotKey: settings.FavoriteHotKey,
            hasSearchText: _hasSearchText,
            supportsSpaceShortcut: !folderOpen,
            isPreviewOpen: _isPreviewOpen && !folderOpen,
            hasPreviewSelection: _hasPreviewSelection && !folderOpen,
            supportsPreviewToggle: !folderOpen && _preview is not null,
            isDeviceBarChoosing: choosingDevice,
            deviceBarNumberedCount: choosingDevice ? (_deviceBar?.NumberedCount ?? 0) : 0,
            supportsDeviceBarShortcut: !folderOpen && _deviceBar?.IsAvailable == true);
    }

    private bool IsPointInsidePanelOrPopup(int x, int y)
    {
        if (ContainsPoint(WindowHelper.WindowBounds(_hwnd), x, y)) return true;
        var folderHwnd = _folderGridHwnd;
        if (folderHwnd != 0 && ContainsPoint(WindowHelper.WindowBounds(folderHwnd), x, y)) return true;
        if (_preview?.ContainsScreenPoint(x, y, RecordPreviewPlace.Dropdown) == true) return true;
        if (_deviceBar?.Contains(x, y) == true) return true;
        return false;
    }

    private static bool ContainsPoint((int Left, int Top, int Right, int Bottom)? rect, int x, int y) =>
        rect is { } r && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    private void OnOutsideMouseDownWhileNonActivating(int x, int y)
    {
        if (_destroying || !_nonActivating || !AppWindow.IsVisible || _acting || _menuOpen || _drag.IsActive) return;
        if (_groupEditor is not null || _deleteDialog is not null) return;
        if (DateTimeOffset.UtcNow - _openedAt <= TimeSpan.FromMilliseconds(250)) return;
        if (_deviceBar?.Contains(x, y) == true) return;
        if (_folderGrid?.IsOpen == true) _folderGrid.ClosePopup(refocusParent: false);
        Hide();
    }

    private async Task HandleNonActivatingKeyAsync(NonActivatingKeyEvent evt)
    {
        if (_destroying || !_nonActivating || !AppWindow.IsVisible) return;
        if (_folderGrid?.IsOpen == true)
        {
            await _folderGrid.HandleNonActivatingKeyAsync(evt);
            return;
        }
        var key = (VirtualKey)evt.KeyCode;
        var ctrl = (evt.Modifiers & HotKey.ModControl) != 0;
        var shift = (evt.Modifiers & HotKey.ModShift) != 0;
        var alt = (evt.Modifiers & HotKey.ModAlt) != 0;
        var win = (evt.Modifiers & HotKey.ModWin) != 0;

        switch (evt.Decision)
        {
            case NonActivatingKeyDecision.ActivateAndFocusSearch:
                ActivateForInput(_search, selectAll: true);
                return;
            case NonActivatingKeyDecision.ActivateAndReplayToSearch:
                ActivateForInput(_search);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_destroying || !AppWindow.IsVisible) return;
                    _search.Focus(FocusState.Keyboard);
                    NonActivatingPanelInputMonitor.ReplayTypingKey(evt.KeyCode, shift);
                });
                return;
            case NonActivatingKeyDecision.ActivateAndHandle:
                ActivateForInput();
                if (key == VirtualKey.F6)
                {
                    (FocusManager.FindFirstFocusableElement(_buttonRow) as Control)?.Focus(FocusState.Keyboard);
                    return;
                }
                if (key == VirtualKey.G && ctrl)
                {
                    if (SelectedRecord is { } groupRecord) BeginNewGroup([groupRecord.Id]);
                    return;
                }
                break;
        }

        await HandleTrayKeyAsync(key, ctrl, shift, alt, win, editing: null);
    }

    private WindowHandle ResolvePasteTarget(WindowHandle? explicitTarget = null)
    {
        if (explicitTarget is { IsEmpty: false } explicitHandle) return explicitHandle;
        if (_nonActivating)
        {
            var live = _pasteTarget.CaptureForeground();
            if (!live.IsEmpty) return live;
        }
        return _target;
    }

    public void Hide()
    {
        StopNonActivatingInput();
        _revision++;
        _searchDelay.Stop();
        _preview?.OnHostWillHide(RecordPreviewPlace.Dropdown);
        RefreshPreviewFlags();
        _deviceBar?.HostDidHide(this);
        ResetDragState();
        CloseActiveMenu();
        _pendingReload = false;
        _pendingKeepSelection = false;
        _folderGrid?.ClosePopup(refocusParent: false);
        _folderGridHwnd = 0;
        CloseGroupEditor(refocus: false);
        CloseDeleteConfirmation(refocus: false);
        HideBanner();
        var wasVisible = AppWindow.IsVisible;
        AppWindow.Hide();
        if (!_destroying && !AppWindow.IsVisible && (wasVisible || !_idleReclaimed)) _idleReclaimTimer.Restart();
    }

    /// <summary>托盘面板隐藏满 2 秒后卸载列表视觉子树与缩略图缓存并触发内存回收；期间重新打开会取消。</summary>
    private void ReclaimIdleMemoryIfHidden()
    {
        if (_destroying || AppWindow.IsVisible || _acting || _menuOpen || _folderGrid?.IsOpen == true) return;

        _idleReclaimed = true;
        _revision++;
        _pendingReload = false;
        _pendingKeepSelection = false;
        _loadingMore = false;
        HideBanner();
        ResetListState(selected: 0, scrollToTop: true);
        _groups.Clear();
        _groupColorById.Clear();
        _membership = [];
        _renderedTab = null;
        _renderedVersion = null;
        _renderedCollectingGroupId = null;

        FileThumbnails.Clear();
        _preview?.ReleaseWindow();
        MemoryTrim.Schedule();
    }

    private void CloseActiveMenu()
    {
        _activeMenu?.Hide();
        _activeMenu = null;
        _menuOpen = false;
    }

    // ───────────── 界面 ─────────────

    /// <summary>按当前配色重建窗口骨架；只在创建和切换主题时调用，列表由 Reload 刷新。</summary>
    private void BuildChrome()
    {
        var text = _root.Children.Count > 0 ? _search.Text : ""; // 第一次构建时还没有搜索框
        _deviceBar?.HostDidHide(this);
        ResetDragState();
        CloseActiveMenu();
        _deleteDialog = null;
        _groupEditor = null;
        _renderedTab = null; // 列表随骨架一起重建
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.RequestedTheme = _palette.ElementTheme;
        ApplyWindowBackdrop(this, _root, _palette, useElevatedRoot: false, manageWindowCorners: true);
        ApplySystemControlTheme(_root, _palette);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var tabsScroller = new ScrollViewer { Content = _tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(8) };
        var toolbar = new StackPanel { Children = { tabsScroller } };
        _toolbarContent = toolbar;
        _root.Children.Add(toolbar);

        // 搜索框与按钮同一行，标签栏独占整行。待办和二维码不提供批量删除，此时搜索框占用删除按钮的位置。
        _deleteButton = WrapCompatibleBorder(ToolbarGhostIconButton(_palette, Icons.Delete, L("删除当前分类的记录", "Delete Items in Current Tab"), ShowDeleteConfirmation));
        var buttons = _buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(_deleteButton);
        buttons.Children.Add(ToolbarGhostIconButton(_palette, Icons.History, L("打开完整历史（F6 进入按钮区）", "Open Full History (F6 focuses buttons)"), () => { Hide(); HistoryRequested?.Invoke(this, EventArgs.Empty); }));
        buttons.Children.Add(ToolbarGhostIconButton(_palette, Icons.Settings, L("打开设置", "Open Settings"), () => { Hide(); SettingsRequested?.Invoke(this, EventArgs.Empty); }));
        var searchRow = new Grid { Margin = new Thickness(8, 0, 8, 8), ColumnSpacing = 6 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        searchRow.Children.Add(BuildSearch());
        searchRow.Children.Add(buttons);
        toolbar.Children.Add(searchRow);

        _collectingHost = new StackPanel { Spacing = 6, Margin = new Thickness(8, 0, 8, 8), Visibility = Visibility.Collapsed };
        Grid.SetRow(_collectingHost, 1);
        _root.Children.Add(_collectingHost);

        _list = new StackPanel { Spacing = 8 };
        _scroller = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(8, 0, 8, 8) };
        _scroller.ViewChanged += (_, _) => LoadMoreIfNeeded();
        _listHost = new Grid();
        _listHost.Children.Add(_scroller);
        _banner = null;
        Grid.SetRow(_listHost, 2);
        _root.Children.Add(_listHost);
        SetSearchTextSilently(text);
    }

    private void ShowBanner(string message, string glyph, Color tint, string? actionLabel = null, Action? action = null)
    {
        HideBanner();
        if (_listHost is null) return;
        var badge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
            Background = Palette.Brush(tint, 0.14),
            Child = Glyph(glyph, 11, tint),
        };
        var text = Label(message, 12, _palette.TextPrimary, FontWeights.SemiBold);
        text.VerticalAlignment = VerticalAlignment.Center;
        var close = ToolbarGhostIconButton(_palette, Icons.Close, L("关闭提示", "Dismiss"), HideBanner, size: 24, iconSize: 10);
        var hasAction = !string.IsNullOrWhiteSpace(actionLabel) && action is not null;
        var content = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (hasAction) content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(badge, 0);
        Grid.SetColumn(text, 1);
        content.Children.Add(badge);
        content.Children.Add(text);
        if (hasAction)
        {
            var actionButton = HistoryWindow.BuildBannerActionButton(_palette, actionLabel!, () =>
            {
                HideBanner();
                action!();
            });
            Grid.SetColumn(actionButton, 2);
            content.Children.Add(actionButton);
        }
        Grid.SetColumn(close, hasAction ? 3 : 2);
        content.Children.Add(close);
        _banner = new Border
        {
            Height = 34,
            Padding = new Thickness(8, 0, 6, 0),
            Margin = new Thickness(8, 0, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(_palette.CardCorner),
            Background = Palette.Brush(_palette.BgElevated),
            BorderBrush = Palette.Brush(_palette.Border),
            BorderThickness = new Thickness(1),
            Child = content,
        };
        _listHost.Children.Add(_banner);
        _bannerTimer.Interval = hasAction ? ActionBannerDuration : BannerDuration;
        _bannerTimer.Restart();
    }

    private void HideBanner()
    {
        _bannerTimer.Stop();
        if (_banner is null) return;
        _listHost?.Children.Remove(_banner);
        _banner = null;
    }

    /// <summary>胶囊搜索框，外观同历史面板：放大镜 + 无边框输入框，聚焦时描边变成强调色。</summary>
    private Border BuildSearch()
    {
        _search = new TextBox { AllowDrop = false }; // 拖着自己的记录经过时不要当成输入
        _search.TextChanged += (_, _) =>
        {
            _hasSearchText = _search.Text.Length > 0;
            _isBrowsingResults = false;
            if (_suppressSearchChanged) return;
            if (_search.Text.Length > 0) _showSelection = true;
            _searchDelay.Restart();
        };
        AutomationProperties.SetName(_search, L("搜索", "Search"));
        return InputCapsule(_search, Icons.Search);
    }

    /// <summary>高 28 的胶囊输入框（搜索、新增待办）：图标 + 无边框 TextBox。</summary>
    private Border InputCapsule(TextBox box, string glyph)
    {
        var transparent = Palette.Brush(Color.FromArgb(0, 0, 0, 0));
        box.FontSize = 13;
        box.BorderThickness = new Thickness(0);
        box.Padding = new Thickness(0, 4, 0, 4);
        box.MinHeight = 0;
        box.VerticalAlignment = VerticalAlignment.Center;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.SelectionHighlightColor = Palette.Brush(_palette.Accent);
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            box.Resources["TextControlBackground" + state] = transparent;
            box.Resources["TextControlBorderBrush" + state] = transparent;
            box.Resources["TextControlForeground" + state] = Palette.Brush(_palette.TextPrimary);
            box.Resources["TextControlPlaceholderForeground" + state] = Palette.Brush(_palette.TextMuted);
        }
        var icon = Glyph(glyph, 10, _palette.TextMuted);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(box, 1);
        content.Children.Add(icon);
        content.Children.Add(box);
        var pill = new Border
        {
            Height = PanelToolbarLayout.ControlHeight,
            Padding = new Thickness(10, 0, 4, 0),
            CornerRadius = new CornerRadius(_palette.PillCorner),
            Background = Palette.Brush(_palette.BgHighlight),
            BorderBrush = Palette.Brush(_palette.Border),
            BorderThickness = new Thickness(1),
            Child = content,
        };
        box.GotFocus += (_, _) => { pill.BorderBrush = Palette.Brush(_palette.Accent, 0.75); icon.Foreground = Palette.Brush(_palette.Accent); };
        box.LostFocus += (_, _) => { pill.BorderBrush = Palette.Brush(_palette.Border); icon.Foreground = Palette.Brush(_palette.TextMuted); };
        pill.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => ActivateForInput(box)), handledEventsToo: true);
        pill.Tapped += (_, _) =>
        {
            ActivateForInput(box);
            box.Focus(FocusState.Pointer);
        };
        return pill;
    }

    private void RenderTabs()
    {
        // 键盘停在标签上按回车换页时，胶囊会重建：把焦点接到新的选中胶囊上。
        var hadFocus = IsFocusWithin(_tabs);
        _tabs.Children.Clear();
        var visible = _settings.Current.HistoryTabs.VisibleTabs;
        for (var i = 0; i < visible.Count; i++)
        {
            var tab = visible[i];
            var pill = new FilterPill(_palette, tab.Title(), _palette.Accent, () => SelectTab(tab), compact: true);
            ToolTipService.SetToolTip(pill.Element, L($"{tab.Title()}（Ctrl+{i + 1}）", $"{tab.Title()} (Ctrl+{i + 1})"));
            pill.SetSelected(_tab == tab);
            // 标签多或系统字体放大时可能放不下，切换后把选中的标签滚进视野。
            if (_tab == tab)
            {
                _selectedTabPill = pill.Element;
                pill.Element.Loaded += (_, _) => pill.Element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            }
            _tabs.Children.Add(pill.Element);
        }
        if (hadFocus && _selectedTabPill is Control selectedPill)
        {
            _tabs.UpdateLayout();
            selectedPill.Focus(FocusState.Keyboard);
        }
        _deleteButton.Visibility = DeleteScope is not null ? Visibility.Visible : Visibility.Collapsed;
        _search.PlaceholderText = L($"搜索{_tab.Title()}", $"Search {_tab.Title()}");
    }

    private void SetSearchTextSilently(string text)
    {
        _searchDelay.Stop();
        _suppressSearchChanged = true;
        try
        {
            _search.Text = text;
            _hasSearchText = text.Length > 0;
        }
        finally
        {
            _suppressSearchChanged = false;
        }
    }

    public void SelectTab(HistoryTab tab)
    {
        if (!_settings.Current.HistoryTabs.IsVisible(tab)) return;
        _folderGrid?.ClosePopup(refocusParent: false);
        var changed = _tab != tab;
        _tab = tab;
        _selected = 0;
        if (changed) TabChanged?.Invoke(this, _tab);
        Reload();
    }

    private void SwitchTab(int delta) => SelectTab(_settings.Current.HistoryTabs.AdvanceTab(_tab, delta));

    // ───────────── 数据 ─────────────

    private HistoryQuery CurrentQuery(int offset) => _tab.ToTrayQuery(_search.Text, offset);

    /// <summary>复制记录和正在接收的内容，任何一样变了都要重新列。</summary>
    private (long History, long Incoming) DataVersion => (_history.Version, _sync?.IncomingVersion ?? 0);

    private async void Reload(bool keepSelection = false)
    {
        if (_destroying) return;
        if (_menuOpen || _drag.IsActive)
        {
            _pendingReload = true;
            _pendingKeepSelection |= keepSelection;
            return;
        }
        _pendingReload = false;
        _pendingKeepSelection = false;
        if (!keepSelection && _search.Text.Length == 0 && _appliedSearch.Length == 0 && _renderedTab == _tab
            && _renderedVersion == DataVersion && _renderedCollectingGroupId == _history.CollectingGroupId
            && _items.Count > 0)
        {
            ReuseList();
            return;
        }
        var revision = ++_revision;
        var previous = keepSelection ? _selected : 0;
        _appliedSearch = _search.Text;
        _renderedTab = null;
        var version = DataVersion;
        RenderTabs();
        try
        {
            // 查询条件要在界面线程读好：后台线程读搜索框会抛 RPC_E_WRONG_THREAD（0x8001010E）。
            HistoryQuery? query = _tab.ShowsHistoryRecords() ? CurrentQuery(0) : null;
            var data = await Task.Run(() => (
                Groups: _history.Groups(),
                Membership: _history.GroupMembershipIndex(),
                Page: query is null ? null : _history.Query(query)));
            if (_destroying || _idleReclaimed || revision != _revision) return;
            if (_menuOpen || _drag.IsActive)
            {
                _pendingReload = true;
                _pendingKeepSelection |= keepSelection;
                return;
            }

            ResetListState(previous, scrollToTop: !keepSelection);
            _groups.Clear();
            _groups.AddRange(data.Groups);
            _groupColorById.Clear();
            foreach (var g in _groups) _groupColorById[g.Id] = g.Group.ColorIndex;
            _membership = data.Membership;
            UpdateCollectingBanner();
            _folderGrid?.Reload();

            if (!_tab.ShowsHistoryRecords())
            {
                RenderUtilities();
                UpdateSelection();
                return;
            }
            var page = data.Page!;
            if (_search.Text.Length == 0)
            {
                _renderedTab = _tab;
                _renderedVersion = version;
                _renderedCollectingGroupId = _history.CollectingGroupId;
            }

            var folders = _tab == HistoryTab.Favorites ? FavoriteFolderPresentation.FilterGroups(_groups, _search.Text) : [];
            _timeline = new HistoryTimeline(query!, _sync?.Incoming.Select(transfer => transfer.Item) ?? []);
            var entries = _timeline.Append(page);
            if (entries.Count == 0 && folders.Count == 0)
            {
                var searching = _search.Text.Length > 0;
                _list.Children.Add(EmptyState(
                    searching ? Icons.Search : _tab == HistoryTab.Favorites ? Icons.Favorite : Icons.History,
                    searching
                        ? L($"没有匹配的{_tab.Title()}", $"No matching {_tab.Title().ToLowerInvariant()}")
                        : _tab == HistoryTab.Favorites
                            ? L("暂无收藏，请在历史面板中收藏记录", "No starred items yet. Star items in the history panel.")
                            : L("暂无记录，复制内容后会显示在这里", "No items yet. Copied items will appear here.")));
                return;
            }
            if (folders.Count > 0)
            {
                AppendFolderSection(folders, hasRecords: page.Records.Count > 0);
            }
            Append(page, entries);
        }
        catch (Exception error)
        {
            Log.Error("读取托盘历史失败", error);
            if (revision == _revision && !_destroying)
            {
                ResetListState(0, scrollToTop: false);
                _list.Children.Add(EmptyState(Icons.Warning, L("无法读取记录，请重新打开后重试", "Unable to load items. Reopen and try again."), _palette.Danger));
            }
        }
    }

    /// <summary>列表区居中的空状态：图标 + 说明。</summary>
    private FrameworkElement EmptyState(string glyph, string message, Color? tint = null)
    {
        var icon = Glyph(glyph, 24, tint ?? _palette.Accent);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var label = Label(message, 12, tint ?? _palette.TextMuted);
        label.TextWrapping = TextWrapping.Wrap;
        label.TextAlignment = TextAlignment.Center;
        return new StackPanel { Spacing = 10, Margin = new Thickness(16, 56, 16, 0), Children = { icon, label } };
    }

    private void ResetListState(int selected, bool scrollToTop)
    {
        // 焦点停在某一行上时列表要重建，先把焦点还给搜索框。
        if (IsFocusWithin(_list)) _search.Focus(FocusState.Programmatic);
        _imageTiles.Clear();
        _list.Children.Clear();
        _items.Clear();
        _activations.Clear();
        _itemRecords.Clear();
        _itemPreviews.Clear();
        _folderToggles.Clear();
        _loadedIds.Clear();
        _timeLabels.Clear();
        _imageCards.Clear();
        _outgoing.Clear();
        _incoming.Clear();
        _imageRow = null;
        _loadedCount = 0;
        _hasMore = false;
        _selected = selected;
        if (scrollToTop) _scroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>列表内容没变：刷新相对时间，回到顶部第一项。</summary>
    private void ReuseList()
    {
        UpdateCollectingBanner();
        RefreshTimes();
        _selected = 0;
        _scroller.ChangeView(null, 0, null, disableAnimation: true);
        UpdateSelection(scroll: false);
    }

    /// <summary>刷新各条的相对时间，以及来源设备的名字和颜色。</summary>
    private void RefreshTimes()
    {
        var now = DateTimeOffset.Now;
        foreach (var (label, record) in _timeLabels) label.Refresh(TimeLabel.Format(record.CreatedAt, now));
        foreach (var (tile, record) in _imageTiles) tile.SetTooltip(TileTip(record, now), syncAutomationName: false);
        foreach (var badge in _outgoing.Values) badge.Refresh();
        RefreshIncoming();
    }

    /// <summary>滚到底部附近时加载下一页；新页仍填不满窗口时，布局完成后会继续加载。</summary>
    private async void LoadMoreIfNeeded()
    {
        if (_destroying || _idleReclaimed || !AppWindow.IsVisible || !_hasMore || _loadingMore || _scroller.VerticalOffset < _scroller.ScrollableHeight - 160) return;
        _loadingMore = true;
        var revision = _revision;
        try
        {
            var query = CurrentQuery(_loadedCount);
            var page = await Task.Run(() => _history.Query(query));
            if (!_destroying && !_idleReclaimed && AppWindow.IsVisible && revision == _revision) Append(page, _timeline.Append(page));
        }
        catch (Exception error)
        {
            Log.Error("托盘加载更多失败", error);
            _hasMore = false;
        }
        finally
        {
            _loadingMore = false;
        }
    }

    private void RefreshIncoming()
    {
        foreach (var item in _incoming) item.Refresh();
    }

    private void AppendIncoming(IncomingTransfer transfer)
    {
        var item = _tab == HistoryTab.Image ? IncomingTrayItem.Tile(transfer, _palette, _sync!, TrayPanelLayout.TileSide - 2) : IncomingTrayItem.Row(transfer, _palette, _sync!);
        item.Element.ContextRequested += (_, args) => ShowContextMenu(item.Element, args, items => items.Add(MenuItem(L("取消接收", "Stop Receiving"), Icons.Close, () =>
        {
            _sync?.CancelTransfer(transfer);
            return Task.CompletedTask;
        })));
        _incoming.Add(item);
        if (_tab == HistoryTab.Image) AppendTile(item.Element); else _list.Children.Add(item.Element);
    }

    private void AppendTile(FrameworkElement tile)
    {
        if (_imageRow is null || _imageRow.Children.Count == TrayPanelLayout.Columns)
        {
            _imageRow = new Grid { ColumnSpacing = TrayPanelLayout.Gap };
            for (var column = 0; column < TrayPanelLayout.Columns; column++)
            {
                _imageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            _list.Children.Add(_imageRow);
        }
        Grid.SetColumn(tile, _imageRow.Children.Count);
        _imageRow.Children.Add(tile);
    }

    private void Append(HistoryPage page, IReadOnlyList<HistoryEntry> entries)
    {
        _loadedCount += page.Records.Count;
        var now = DateTimeOffset.Now;
        foreach (var entry in entries)
        {
            if (entry.Record is not { } record)
            {
                // 找不到时是刚好传完，马上会再列一遍。
                if (_sync?.Incoming.FirstOrDefault(transfer => transfer.Item == entry.Incoming) is { } transfer) AppendIncoming(transfer);
                continue;
            }
            // 粘贴会把记录移到最前，翻页期间顺序变化可能带来重复，按 ID 去重。
            if (!_loadedIds.Add(record.Id)) continue;
            if (_tab == HistoryTab.Image)
            {
                AppendTile(ImageTile(record, now));
            }
            else if (_tab == HistoryTab.Favorites)
            {
                _list.Children.Add(FavoriteCard(record, now));
            }
            else if (record.Kind == ClipboardKind.Image)
            {
                var scale = Math.Max(0.5, WindowHelper.ScaleFor(Hwnd));
                var imagePath = _history.ImageFilePath(record);
                UIElement thumbVisual = imagePath is not null && File.Exists(imagePath)
                    ? new Image
                    {
                        Source = ImageRendering.FromFile(imagePath, (int)Math.Ceiling(36 * scale)),
                        Stretch = Stretch.UniformToFill,
                        IsHitTestVisible = false,
                    }
                    : Glyph(Icons.Image, 14, _palette.TextDim);
                var thumb = new Border
                {
                    Width = 36,
                    Height = 36,
                    CornerRadius = new CornerRadius(_palette.MediaCorner),
                    Background = Palette.Brush(_palette.BgHighlight),
                    Child = thumbVisual,
                };
                var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                var titleText = string.IsNullOrWhiteSpace(record.Preview) ? RecordLabels.KindTitle(record) : record.Preview;
                textStack.Children.Add(Label(titleText, 13, _palette.TextPrimary));
                var detail = new SourceBadge(record.Source, _sync, _palette.TextMuted, time: TimeLabel.Format(record.CreatedAt, now));
                _timeLabels.Add((detail, record));
                textStack.Children.Add(detail.Element);

                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(textStack, 1);
                row.Children.Add(thumb);
                row.Children.Add(textStack);
                var colors = ColorIndexesFor(record.Id);
                if (colors.Length > 0)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var dots = BuildFolderDots(colors, _palette);
                    Grid.SetColumn(dots, 2);
                    row.Children.Add(dots);
                }
                _list.Children.Add(RecordButton(record, row));
            }
            else
            {
                var content = new StackPanel { Spacing = 4 };
                var preview = Label(record.Preview, 13, _palette.TextPrimary);
                preview.MaxLines = 2;
                preview.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(preview);
                var detail = new SourceBadge(record.Source, _sync, _palette.TextMuted, time: TimeLabel.Format(record.CreatedAt, now));
                _timeLabels.Add((detail, record));
                var formatting = ClipboardTextFormattingInfo.For(record);
                if (formatting.BadgeTitle is { } badgeTitle)
                {
                    var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    meta.Children.Add(HistoryCard.BuildFormattingBadge(formatting, badgeTitle, _palette));
                    meta.Children.Add(detail.Element);
                    content.Children.Add(meta);
                }
                else
                {
                    content.Children.Add(detail.Element);
                }
                var colors = ColorIndexesFor(record.Id);
                if (colors.Length > 0)
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var dots = BuildFolderDots(colors, _palette);
                    Grid.SetColumn(dots, 1);
                    row.Children.Add(content);
                    row.Children.Add(dots);
                    _list.Children.Add(RecordButton(record, row));
                }
                else
                {
                    _list.Children.Add(RecordButton(record, content));
                }
            }
        }
        _hasMore = page.HasMore && _loadedIds.Count < MaxLoadedRecords;
        if (page.HasMore && !_hasMore)
        {
            var limit = Label(L($"这里最多显示 {MaxLoadedRecords} 条，更早的记录请在完整历史中搜索", $"Showing up to {MaxLoadedRecords} items here. Search older items in full history."), 11, _palette.TextMuted);
            limit.TextWrapping = TextWrapping.Wrap;
            limit.HorizontalAlignment = HorizontalAlignment.Center;
            _list.Children.Add(limit);
        }
        UpdateSelection(scroll: false);
        if (_hasMore) DispatcherQueue.TryEnqueue(LoadMoreIfNeeded);
    }

    private void RenderUtilities()
    {
        var open = CreateActionPillButton(_palette, L("打开完整工作区", "Open Panel"), Icons.Grid,
            () => { Hide(); UtilitiesRequested?.Invoke(this, _tab == HistoryTab.QrCodes); });
        open.HorizontalAlignment = HorizontalAlignment.Stretch;
        _list.Children.Add(open);
        var needle = SearchText.Normalize(_search.Text);
        bool Matches(string value) => needle.Length == 0 || SearchText.Matches(needle, SearchText.Normalize(value));
        if (_tab == HistoryTab.Todos)
        {
            var input = new TextBox { PlaceholderText = L("新增待办，Enter 保存", "New todo, press Enter to save") };
            AutomationProperties.SetName(input, L("新增待办", "New todo"));
            input.KeyDown += (_, args) =>
            {
                // 输入法组词时的回车只用来上屏。
                if (args.Key != VirtualKey.Enter || _ime.IsComposing(input) || string.IsNullOrWhiteSpace(input.Text)) return;
                try { _store.SaveTodo(new TodoRecord { Title = input.Text }); Reload(); }
                catch (Exception error) { Log.Error("托盘新增待办失败", error); Notice?.Invoke(this, L("无法保存待办", "Could not save todo")); }
                args.Handled = true;
            };
            _list.Children.Add(InputCapsule(input, Icons.Edit));
            var todos = _store.Todos().Where(todo => Matches(todo.Title)).ToList();
            if (todos.Count == 0) _list.Children.Add(EmptyState(needle.Length > 0 ? Icons.Search : Icons.Check, needle.Length > 0 ? L("没有匹配的待办", "No matching todos") : L("暂无待办", "No todos yet")));
            foreach (var todo in todos) _list.Children.Add(TodoRow(todo));
            return;
        }
        var codes = _store.QrCodes().Where(qr => Matches(qr.Content)).ToList();
        if (codes.Count == 0) _list.Children.Add(EmptyState(needle.Length > 0 ? Icons.Search : Icons.Link, needle.Length > 0 ? L("没有匹配的二维码", "No matching QR codes") : L("暂无二维码", "No QR codes yet")));
        _imageRow = null;
        foreach (var qr in codes) AppendTile(QrTile(qr));
    }

    private SurfaceButton TodoRow(TodoRecord todo)
    {
        var mark = Glyph(todo.Completed ? "" : "", 13, todo.Completed ? _palette.Success : _palette.TextMuted);
        mark.VerticalAlignment = VerticalAlignment.Center;
        var title = Label(todo.Title, 13, todo.Completed ? _palette.TextMuted : _palette.TextPrimary);
        if (todo.Completed) title.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        title.VerticalAlignment = VerticalAlignment.Center;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(mark);
        content.Children.Add(title);
        Task Toggle()
        {
            try { _store.SaveTodo(todo with { Completed = !todo.Completed }); Reload(keepSelection: true); }
            catch (Exception error) { Log.Error("托盘更新待办失败", error); Notice?.Invoke(this, L("无法保存待办", "Could not save todo")); }
            return Task.CompletedTask;
        }
        var button = ItemButton(content, padding: 10);
        var idx = _items.Count;
        var previewItem = RecordPreviewItem.FromTodo(todo, DateTimeOffset.Now);
        if (_preview is not null) button.BodyHost.Children[0] = WithCompactPreviewEye(button, content, () => idx, bottomRight: false);
        AutomationProperties.SetName(button, todo.Title);
        button.Click += async (_, _) => await Toggle();
        button.ContextRequested += (_, args) => ShowContextMenu(button, args, items =>
        {
            items.Add(MenuItem(L("预览", "Preview"), Icons.Eye, () => { OpenPreviewAt(idx); return Task.CompletedTask; }));
            items.Add(MenuItem(todo.Completed ? L("标记为未完成", "Mark as Incomplete") : L("标记为完成", "Mark as Completed"), Icons.Check, Toggle));
            items.Add(new MenuFlyoutSeparator());
            items.Add(DangerItem(() =>
            {
                try { _store.DeleteUtility(todo.Id, qr: false); Reload(keepSelection: true); }
                catch (Exception error) { Log.Error("托盘删除待办失败", error); Notice?.Invoke(this, L("无法删除待办", "Could not delete todo")); }
                return Task.CompletedTask;
            }));
        });
        Register(button, Toggle, preview: previewItem);
        return button;
    }

    private SurfaceButton QrTile(QrRecord qr)
    {
        var path = System.IO.Path.Combine(AppPaths.Default.Root, "QRCodes", System.IO.Path.GetFileName(qr.ImagePath));
        // 上面是二维码，底部一行内容说明：只看图分不出谁是谁。二维码记录没有标题，显示内容。
        FrameworkElement picture;
        if (File.Exists(path))
        {
            var decode = (int)Math.Ceiling((TrayPanelLayout.TileSide - TrayPanelLayout.CaptionHeight) * Math.Max(0.5, WindowHelper.ScaleFor(Hwnd)));
            picture = new Border
            {
                // 白底是二维码本身要求的（静区生成时已留 4 个模块），不跟主题走。
                Background = Palette.Brush(Color.FromArgb(255, 255, 255, 255)),
                CornerRadius = new CornerRadius(_palette.TileCorner, _palette.TileCorner, 0, 0),
                Child = new Image { Source = ImageRendering.FromFile(path, decode), Stretch = Stretch.Uniform, Margin = new Thickness(4) },
            };
        }
        else
        {
            var missing = Label(L("图片文件不可用", "Image unavailable"), 11, _palette.TextMuted);
            missing.HorizontalAlignment = HorizontalAlignment.Center;
            missing.VerticalAlignment = VerticalAlignment.Center;
            picture = missing;
        }
        var text = qr.Content.ReplaceLineEndings(" ").Trim();
        // 从中间省略：网址的开头往往一样，尾部才认得出来。中日韩字符约占两个西文字母宽。
        var caption = Label(SettingsLayout.MiddleTruncate(text, text.Any(c => c >= '\u2E80') ? 13 : 24), 11, _palette.TextMuted);
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Margin = new Thickness(8, 0, 8, 0);
        var strip = new Border
        {
            Background = Palette.Brush(_palette.BgHighlight),
            CornerRadius = new CornerRadius(0, 0, _palette.TileCorner, _palette.TileCorner),
            Child = caption,
        };
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TrayPanelLayout.CaptionHeight) });
        content.Children.Add(picture);
        Grid.SetRow(strip, 1);
        content.Children.Add(strip);
        async Task Copy()
        {
            try { await _copyImage(await File.ReadAllBytesAsync(path)); Hide(); }
            catch (Exception error) { Log.Error("托盘复制二维码失败", error); Notice?.Invoke(this, L("无法读取二维码图片", "Unable to read QR code image")); }
        }
        var button = ItemButton(content, padding: 0, fullSelectionBorder: true);
        var idx = _items.Count;
        var previewItem = RecordPreviewItem.FromQr(qr, path, DateTimeOffset.Now);
        if (_preview is not null) button.BodyHost.Children[0] = WithCompactPreviewEye(button, content, () => idx, bottomRight: true);
        button.Height = TrayPanelLayout.TileSide;
        button.SetTooltip(qr.Content.Length > 200 ? qr.Content[..200] : qr.Content, syncAutomationName: false);
        AutomationProperties.SetName(button, L("复制二维码，", "Copy QR code, ") + qr.Content);
        button.Click += async (_, _) => await Copy();
        button.ContextRequested += (_, args) => ShowContextMenu(button, args, items =>
        {
            items.Add(MenuItem(L("预览", "Preview"), Icons.Eye, () => { OpenPreviewAt(idx); return Task.CompletedTask; }));
            items.Add(MenuItem(L("复制二维码图片", "Copy QR Code Image"), Icons.Copy, Copy));
            items.Add(new MenuFlyoutSeparator());
            items.Add(DangerItem(() =>
            {
                try
                {
                    _store.DeleteUtility(qr.Id, qr: true);
                    File.Delete(path);
                    Reload(keepSelection: true);
                }
                catch (Exception error) { Log.Error("托盘删除二维码失败", error); Notice?.Invoke(this, L("无法删除二维码", "Could not delete QR code")); }
                return Task.CompletedTask;
            }));
        });
        Register(button, Copy, preview: previewItem);
        return button;
    }

    private SurfaceButton RecordButton(ClipboardRecord record, UIElement content, double padding = 10, Action<Palette, bool, bool, bool>? stateHook = null, bool fullSelectionBorder = false)
    {
        if (_sync is not null) content = WithOutgoingBadge(record.Id, content);
        var idx = _items.Count;
        var button = ItemButton(content, padding, stateHook, fullSelectionBorder);
        var bottomRight = _tab is HistoryTab.Image or HistoryTab.Favorites;
        if (_preview is not null) button.BodyHost.Children[0] = WithCompactPreviewEye(button, content, () => idx, bottomRight);
        AutomationProperties.SetName(button, record.Preview.Length > 120 ? record.Preview[..120] : record.Preview);
        button.Click += async (_, _) => await PasteAsync(record, stripFormatting: IsDown(VirtualKey.Shift));
        button.ContextRequested += (_, args) => ShowContextMenu(button, args, items => PopulateRecordMenuItems(items, record, button, idx));
        AttachDrag(button, record);
        Register(button, () => PasteAsync(record, stripFormatting: IsDown(VirtualKey.Shift)), record, RecordPreviewItem.FromRecord(record, _history.ImageFilePath(record), DateTimeOffset.Now));
        return button;
    }

    /// <summary>托盘里的一行或一格：常态 BgElevated，悬停 BgHover，选中强调色描边（带左轨项走 Tier B Accent@0.80；无左轨图片/二维码方格走 Tier A Accent@1.0）。</summary>
    private SurfaceButton ItemButton(UIElement content, double padding, Action<Palette, bool, bool, bool>? stateHook = null, bool fullSelectionBorder = false)
    {
        var borderOpacity = fullSelectionBorder ? Palette.ControlSelectedBorderOpacity : Palette.CardSelectedBorderOpacity;
        var button = InteractiveSurfaceButton(
            _palette,
            content,
            action: null,
            cornerRadius: _palette.TileCorner,
            padding: new Thickness(padding),
            pressScale: 1,
            contentHorizontalAlignment: HorizontalAlignment.Stretch,
            contentVerticalAlignment: VerticalAlignment.Stretch,
            customPainter: (p, hover, pressed, selected) =>
            {
                var fill = pressed ? Palette.BlendTint(p.BgElevated, p.Accent, Palette.PressedFillOpacity)
                    : hover ? p.BgHover
                    : selected && !p.UsesHardShadow ? Palette.BlendTint(p.BgElevated, p.Accent, 0.05)
                    : p.BgElevated;
                var border = selected ? Palette.Alpha(p.Accent, borderOpacity)
                    : hover ? Palette.Alpha(p.Accent, 0.48)
                    : p.Border;
                return (fill, border, selected ? p.SelectionBorderWidth : 1);
            },
            stateHook: stateHook);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    private static string TileTip(ClipboardRecord record, DateTimeOffset now) =>
        $"{record.Source.Label} · {TimeLabel.Format(record.CreatedAt, now)}";

    /// <summary>图片页的方格：只放缩略图，收藏夹圆点压在右上角的底衬上。</summary>
    private SurfaceButton ImageTile(ClipboardRecord record, DateTimeOffset now)
    {
        var path = _history.ImageFilePath(record);
        FrameworkElement picture;
        if (path is not null && File.Exists(path))
        {
            // 铺满方格会裁掉长边，按 1.5 倍边长解码（与 mac 的 256 最长边相当）。
            var decode = (int)Math.Ceiling(TrayPanelLayout.TileSide * 1.5 * Math.Max(0.5, WindowHelper.ScaleFor(Hwnd)));
            picture = new Border
            {
                CornerRadius = new CornerRadius(_palette.TileCorner),
                Child = new Image { Source = ImageRendering.FromFile(path, decode), Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false },
            };
        }
        else
        {
            var missing = Label(L("图片文件不可用", "Image unavailable"), 11, _palette.TextMuted);
            missing.HorizontalAlignment = HorizontalAlignment.Center;
            missing.VerticalAlignment = VerticalAlignment.Center;
            picture = missing;
        }
        var content = new Grid { Children = { picture } };
        var colors = ColorIndexesFor(record.Id);
        if (colors.Length > 0)
        {
            content.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0),
                Padding = new Thickness(5, 3, 5, 3),
                CornerRadius = new CornerRadius(_palette.PillCorner),
                Background = Palette.Brush(_palette.BgBase, 0.85),
                Child = BuildFolderDots(colors, _palette),
            });
        }
        var tile = RecordButton(record, content, padding: 0, fullSelectionBorder: true);
        tile.Height = TrayPanelLayout.TileSide;
        tile.SetTooltip(TileTip(record, now), syncAutomationName: false);
        _imageTiles.Add((tile, record));
        return tile;
    }

    /// <summary>「全部收藏」的等高双行卡：左侧选中指示条，右侧颜色块或缩略图，底部来源和收藏夹圆点。</summary>
    private SurfaceButton FavoriteCard(ClipboardRecord record, DateTimeOffset now)
    {
        var preview = Label(string.IsNullOrWhiteSpace(record.Preview) ? RecordLabels.KindTitle(record) : record.Preview, 13, _palette.TextPrimary);
        preview.TextWrapping = TextWrapping.Wrap;
        preview.TextTrimming = TextTrimming.CharacterEllipsis;
        preview.MaxLines = 2;
        preview.LineHeight = 19;
        preview.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        preview.Height = 38;

        var detail = new SourceBadge(record.Source, _sync, _palette.TextMuted, time: TimeLabel.Format(record.CreatedAt, now));
        _timeLabels.Add((detail, record));
        var footer = new Grid { ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var formatting = ClipboardTextFormattingInfo.For(record);
        FrameworkElement meta = detail.Element;
        if (formatting.BadgeTitle is { } badgeTitle)
        {
            meta = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { HistoryCard.BuildFormattingBadge(formatting, badgeTitle, _palette), detail.Element },
            };
        }
        footer.Children.Add(meta);
        var colors = ColorIndexesFor(record.Id);
        if (colors.Length > 0)
        {
            var dots = BuildFolderDots(colors, _palette);
            Grid.SetColumn(dots, 1);
            footer.Children.Add(dots);
        }

        var rail = new Border
        {
            Width = _palette.AccentBarWidth,
            Margin = new Thickness(0, 8, 0, 8),
            CornerRadius = new CornerRadius(_palette.TileCorner > 0 ? _palette.AccentBarWidth / 2 : 0),
            Background = Palette.Brush(_palette.Accent),
            Opacity = 0,
        };
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { preview, footer } };
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 0, 8, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(rail);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (FavoriteThumbnail(record) is { } thumbnail)
        {
            Grid.SetColumn(thumbnail, 2);
            row.Children.Add(thumbnail);
        }
        var card = RecordButton(record, row, padding: 0, stateHook: (_, _, _, selected) => rail.Opacity = selected ? 1 : 0);
        card.Height = TrayPanelLayout.FavoriteCardHeight;
        return card;
    }

    private Border? FavoriteThumbnail(ClipboardRecord record)
    {
        var thumbnail = new Border
        {
            Width = TrayPanelLayout.FavoriteThumbnailSide,
            Height = TrayPanelLayout.FavoriteThumbnailSide,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(_palette.MediaCorner),
        };
        if (RecordLabels.ColorOf(record) is { } color)
        {
            thumbnail.Background = Palette.Brush(Color.FromArgb(0xFF, color.R, color.G, color.B));
            thumbnail.BorderBrush = Palette.Brush(_palette.Border);
            thumbnail.BorderThickness = new Thickness(1);
            return thumbnail;
        }
        if (record.Kind != ClipboardKind.Image) return null;
        var path = _history.ImageFilePath(record);
        thumbnail.Background = Palette.Brush(_palette.BgHighlight);
        thumbnail.Child = path is not null && File.Exists(path)
            ? new Image
            {
                Source = ImageRendering.FromFile(path, (int)Math.Ceiling(TrayPanelLayout.FavoriteThumbnailSide * 1.5 * Math.Max(0.5, WindowHelper.ScaleFor(Hwnd)))),
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
            }
            : Glyph(Icons.Image, 14, _palette.TextDim);
        return thumbnail;
    }

    private void ShowContextMenu(FrameworkElement anchor, ContextRequestedEventArgs args, Action<IList<MenuFlyoutItemBase>> populate)
    {
        args.Handled = true;
        if (_destroying) return;
        ActivateForInput();
        _activeMenu?.Hide();
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
        populate(menu.Items);
        menu.Opening += (_, _) =>
        {
            _menuOpen = true;
            _activeMenu = menu;
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeMenu, menu))
            {
                _menuOpen = false;
                _activeMenu = null;
            }
            DrainPendingReload();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_destroying && AppWindow.IsVisible && !_menuOpen
                    && _groupEditor is null && _deleteDialog is null && _folderGrid?.IsOpen != true)
                {
                    _search.Focus(FocusState.Programmatic);
                }
            });
        };
        _menuOpen = true;
        _activeMenu = menu;
        try
        {
            menu.ShowAt(anchor, args.TryGetPosition(anchor, out var pos)
                ? new FlyoutShowOptions { Position = pos }
                : new FlyoutShowOptions());
        }
        catch (Exception error)
        {
            Log.Error("打开托盘右键菜单失败", error);
            if (ReferenceEquals(_activeMenu, menu))
            {
                _menuOpen = false;
                _activeMenu = null;
            }
        }
    }

    /// <summary>剪贴板记录的右键菜单，与完整历史面板保持同一组常用操作（mac 0.18.12）。</summary>
    private void PopulateRecordMenuItems(IList<MenuFlyoutItemBase> items, ClipboardRecord record, FrameworkElement anchor, int index)
    {
        var transforms = record.Kind is ClipboardKind.Text or ClipboardKind.Link
            ? ClipboardTextTransforms.AvailableTransforms(record)
            : [];
        items.Add(MenuItem(L("粘贴", "Paste"), Icons.Paste, () => PasteAsync(record)));
        if (_preview is not null)
        {
            items.Add(MenuItem(L("预览", "Preview"), Icons.Eye, () => { OpenPreviewAt(index); return Task.CompletedTask; }));
        }
        if (transforms.Contains(ClipboardTextTransformKind.StripFormatting))
        {
            items.Add(MenuItem(L("去除格式并粘贴（Shift+Enter）", "Strip Formatting & Paste (Shift+Enter)"), Icons.Edit, () => ApplyTextTransformAsync(record, ClipboardTextTransformKind.StripFormatting, pasteAfter: true)));
        }
        items.Add(MenuItem(L("复制", "Copy"), Icons.Copy, async () =>
        {
            try { await _history.CopyAsync(record); Hide(); }
            catch (Exception error) { Log.Error("托盘复制失败", error); Notice?.Invoke(this, L($"复制失败：{error.Message}", $"Copy failed: {error.Message}")); }
        }));
        items.Add(MenuItem(record.IsFavorite ? L("取消收藏", "Unstar") : L("收藏", "Star"), Icons.Favorite, () => ToggleFavoriteAsync(record)));
        items.Add(BuildAddToFolderSubMenu(
            _groups, _membership, [record.Id],
            (groupId, isMember) => _ = SetMembershipAsync([record.Id], groupId, isMember),
            () => BeginNewGroup([record.Id])));
        if (_membership.TryGetValue(record.Id, out var memberGroups) && memberGroups.Count > 0)
        {
            var folders = memberGroups.Select(gid => _groups.FirstOrDefault(g => g.Id == gid)).OfType<ClipboardGroupSummary>().ToList();
            if (folders.Count == 1)
            {
                var target = folders[0];
                items.Add(MenuItem(L($"打开收藏夹「{target.Group.Name}」", $"Open Folder \"{target.Group.Name}\""), Icons.Grid, () => { OpenFolder(target, anchor); return Task.CompletedTask; }));
            }
            else if (folders.Count > 1)
            {
                var openSub = new MenuFlyoutSubItem { Text = L("打开收藏夹", "Open Folder"), Icon = new FontIcon { Glyph = Icons.Grid } };
                foreach (var folder in folders)
                {
                    var captured = folder;
                    openSub.Items.Add(MenuItem(captured.Group.Name, Icons.Folder, () => { OpenFolder(captured, anchor); return Task.CompletedTask; }));
                }
                items.Add(openSub);
            }
        }
        items.Add(MenuItem(L("下载", "Download"), Icons.Download, () => DownloadRecordAsync(record)));
        items.Add(MenuItem(L("另存为…", "Save As…"), Icons.Save, () => SaveRecordAsAsync(record)));
        items.Add(MenuItem(L("钉到屏幕", "Pin to Screen"), Icons.Pin, () => HandOff(PinRequested, record)));
        if (record.Kind is ClipboardKind.Text or ClipboardKind.Link)
        {
            if (transforms.Count > 0)
            {
                var transformSub = new MenuFlyoutSubItem { Text = L("文本处理", "Text Actions"), Icon = new FontIcon { Glyph = Icons.Edit } };
                foreach (var kind in transforms)
                {
                    var capturedKind = kind;
                    var actionSub = new MenuFlyoutSubItem { Text = ClipboardTextTransforms.Title(capturedKind), Icon = new FontIcon { Glyph = Icons.Text } };
                    actionSub.Items.Add(MenuItem(L("复制结果", "Copy Result"), Icons.Copy, () => ApplyTextTransformAsync(record, capturedKind, pasteAfter: false)));
                    actionSub.Items.Add(MenuItem(L("直接粘贴", "Paste Result"), Icons.Paste, () => ApplyTextTransformAsync(record, capturedKind, pasteAfter: true)));
                    transformSub.Items.Add(actionSub);
                }
                items.Add(transformSub);
            }
            items.Add(MenuItem(L("转为待办", "Convert to Todo"), Icons.Check, () => HandOff(TodoRequested, record)));
            items.Add(MenuItem(L("生成二维码", "Generate QR Code"), Icons.Link, () => HandOff(QrRequested, record)));
        }
        if (record.Kind == ClipboardKind.Image)
        {
            items.Add(MenuItem(L("复制图中文字", "Copy Text from Image"), Icons.Ocr, () => CopyImageOcrTextAsync(record)));
            items.Add(MenuItem(L("加入拼图", "Add to Collage"), Icons.Image, () => HandOff(CollageRequested, record)));
        }
        if (_clipboard is not null && record.Kind is ClipboardKind.Text or ClipboardKind.Link or ClipboardKind.Image or ClipboardKind.File)
        {
            var agents = AgentOutboundService.EnabledAgents(_settings.Current);
            if (agents.Count > 0)
            {
                var sendAiSub = new MenuFlyoutSubItem { Text = L("发送到 AI", "Send to AI"), Icon = new FontIcon { Glyph = Icons.Export } };
                foreach (var agent in agents)
                {
                    var capturedAgent = agent;
                    sendAiSub.Items.Add(MenuItem(capturedAgent.DisplayName, Icons.Paste, () => SendRecordToAgentAsync(record, capturedAgent)));
                }
                sendAiSub.Items.Add(new MenuFlyoutSeparator());
                sendAiSub.Items.Add(MenuItem(L("复制 CLI 引用 (@path)", "Copy CLI Reference (@path)"), Icons.Copy, () => CopyRecordCliReferenceAsync(record)));
                items.Add(sendAiSub);
            }
        }
        foreach (var item in DeviceMenu.Entries(_deviceBar, [record], this)) items.Add(item);
        if (record.Kind == ClipboardKind.Link && Uri.TryCreate(record.UrlString, UriKind.Absolute, out var link) && link.Scheme is "http" or "https")
            items.Add(MenuItem(L("打开链接", "Open Link"), Icons.Globe, async () => { Hide(); await Launcher.LaunchUriAsync(link); }));
        items.Add(new MenuFlyoutSeparator());
        items.Add(DangerItem(async () =>
        {
            try { await Task.Run(() => _history.Delete(record)); }
            catch (Exception error) { Log.Error("托盘删除记录失败", error); if (!_destroying) Notice?.Invoke(this, L("无法删除记录", "Could not delete item")); }
        }));
    }

    /// <summary>钉图、转待办等由 App 打开其他窗口，先收起托盘窗口免得挡住。</summary>
    private Task HandOff(EventHandler<ClipboardRecord>? handler, ClipboardRecord record)
    {
        Hide();
        handler?.Invoke(this, record);
        return Task.CompletedTask;
    }

    private static MenuFlyoutItem MenuItem(string text, string glyph, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) { Log.Error($"托盘菜单操作「{text}」失败", error); }
        };
        return item;
    }

    private MenuFlyoutItem DangerItem(Func<Task> action)
    {
        var item = MenuItem(L("删除", "Delete"), Icons.Delete, action);
        item.Foreground = Palette.Brush(_palette.Danger);
        return item;
    }

    private async Task CopyImageOcrTextAsync(ClipboardRecord record)
    {
        if (_destroying) return;
        try
        {
            string text = record.OcrText?.Trim() ?? "";
            if (text.Length == 0)
            {
                var path = _history.ImageFilePath(record);
                var bytes = path is null
                    ? null
                    : await Task.Run(async () => File.Exists(path) ? await File.ReadAllBytesAsync(path).ConfigureAwait(false) : null);
                if (bytes is null)
                {
                    if (!_destroying) ShowBanner(L("图片文件已不存在", "Image file no longer exists"), Icons.Warning, _palette.Danger);
                    return;
                }
                text = (await OcrService.RecognizeAsync(bytes)).Trim();
                await Task.Run(() =>
                {
                    _store.UpdateImageOcrText(record.Id, text, DateTimeOffset.UtcNow);
                    _history.NotifyStoreUpdated();
                });
            }
            if (_destroying) return;
            if (text.Length == 0)
            {
                ShowBanner(L("未识别到图片文字", "No text recognized in image"), Icons.Info, _palette.TextSecondary);
                return;
            }
            await _history.CopyTextAsync(text);
            if (!_destroying) ShowBanner(L("已复制图中文字", "Copied text from image"), Icons.Ocr, _palette.Success);
        }
        catch (Exception error)
        {
            Log.Error("托盘复制图中文字失败", error);
            if (!_destroying) ShowBanner(L($"识别失败：{error.Message}", $"OCR failed: {error.Message}"), Icons.Warning, _palette.Danger);
        }
    }

    private async Task ApplyTextTransformAsync(ClipboardRecord record, ClipboardTextTransformKind kind, bool pasteAfter = false)
    {
        if (_destroying) return;
        try
        {
            var source = ClipboardTextTransforms.SourceText(record);
            if (source is null || ClipboardTextTransforms.Apply(kind, source) is not { } result)
                return;

            if (pasteAfter)
            {
                var target = ResolvePasteTarget();
                PasteTarget.PrepareForegroundTransfer(target);
                Hide();
                if (_clipboard is not null) _clipboard.WriteText(result.Output);
                else await _history.CopyTextAsync(result.Output);
                var outcome = target.IsEmpty
                    ? PasteOutcome.CopiedOnly
                    : await _pasteTarget.PasteIntoAsync(target);
                if (outcome == PasteOutcome.CopiedOnly && !_destroying)
                    Notice?.Invoke(this, L("已复制到剪贴板，请在目标窗口手动粘贴。", "Copied to clipboard. Paste manually in the target window."));
            }
            else
            {
                await _history.CopyTextAsync(result.Output);
                if (!_destroying) ShowBanner(result.Summary, Icons.Copy, _palette.Success);
            }
        }
        catch (Exception error)
        {
            Log.Error("托盘文本处理失败", error);
            if (!_destroying) ShowBanner(L($"文本处理失败：{error.Message}", $"Text action failed: {error.Message}"), Icons.Warning, _palette.Danger);
        }
    }

    private async Task SendRecordToAgentAsync(ClipboardRecord record, AgentDescriptor agent)
    {
        if (_destroying || _clipboard is null) return;
        try
        {
            Hide();
            var notice = await AgentOutboundService.SendToAgentAsync(record, agent, _history, _clipboard, _pasteTarget, _settings.Current.AgentImageMaxPixelEdge);
            if (!_destroying) Notice?.Invoke(this, notice);
        }
        catch (Exception error)
        {
            Log.Error("托盘发送到 AI 失败", error);
            if (!_destroying) Notice?.Invoke(this, L($"发送到 {agent.DisplayName} 失败：{error.Message}", $"Failed to send to {agent.DisplayName}: {error.Message}"));
        }
    }

    private async Task CopyRecordCliReferenceAsync(ClipboardRecord record)
    {
        if (_destroying || _clipboard is null) return;
        try
        {
            await AgentOutboundService.CopyCliPathReferenceAsync(record, _history, _clipboard, maxImagePixelEdge: _settings.Current.AgentImageMaxPixelEdge);
            if (!_destroying) ShowBanner(L("已复制 CLI 引用 (@path)", "Copied CLI reference (@path)"), Icons.Copy, _palette.Success);
        }
        catch (Exception error)
        {
            Log.Error("托盘复制 CLI 引用失败", error);
            if (!_destroying) ShowBanner(L($"复制 CLI 引用失败：{error.Message}", $"Failed to copy CLI reference: {error.Message}"), Icons.Warning, _palette.Danger);
        }
    }

    private async Task PasteAsync(ClipboardRecord record, bool stripFormatting = false, WindowHandle? explicitTarget = null)
    {
        if (_acting) return;
        if (stripFormatting && ClipboardTextTransforms.HasStrippableFormatting(record))
        {
            await ApplyTextTransformAsync(record, ClipboardTextTransformKind.StripFormatting, pasteAfter: true);
            return;
        }
        var target = ResolvePasteTarget(explicitTarget);
        PasteTarget.PrepareForegroundTransfer(target);
        Hide();
        _acting = true;
        try
        {
            if (await _history.PasteAsync(record, target) == PasteOutcome.CopiedOnly)
                Notice?.Invoke(this, L("已复制到剪贴板，请在目标窗口手动粘贴。", "Copied to clipboard. Paste manually in the target window."));
        }
        catch (Exception error) { Log.Error("托盘粘贴失败", error); Notice?.Invoke(this, L("无法粘贴记录，请检查目标应用。", "Could not paste item. Check the target app.")); }
        finally { _acting = false; }
    }

    // ───────────── 键盘选择 ─────────────

    private void Register(SurfaceButton item, Func<Task> activate, ClipboardRecord? record = null, RecordPreviewItem? preview = null, Action? folderToggle = null)
    {
        _items.Add(item);
        _activations.Add(activate);
        _itemRecords.Add(record);
        _itemPreviews.Add(preview);
        _folderToggles.Add(folderToggle);
    }

    private bool IsGridTab => _tab is HistoryTab.Image or HistoryTab.QrCodes;

    /// <summary>图片和二维码是两列网格，上下键按行移动。</summary>
    private int VerticalStep => IsGridTab ? TrayPanelLayout.Columns : 1;

    private void MoveSelection(int delta)
    {
        if (_items.Count == 0) return;
        _isBrowsingResults = true;
        if (!_showSelection) _showSelection = true;
        else _selected += delta;
        UpdateSelection();
    }

    private void UpdateSelection(bool scroll = true)
    {
        if (_items.Count == 0)
        {
            SyncPreview();
            SyncDeviceBar();
            return;
        }
        _selected = Math.Clamp(_selected, 0, _items.Count - 1);
        for (var index = 0; index < _items.Count; index++)
        {
            _items[index].SetSelected(_showSelection && index == _selected);
        }
        if (scroll && _showSelection) _items[_selected].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        SyncPreview();
        SyncDeviceBar();
    }

    /// <summary>回车：剪贴板记录直接粘贴，待办切换完成状态，二维码复制图片。</summary>
    private async Task ActivateSelectedAsync()
    {
        if (_items.Count == 0) return;
        await _activations[Math.Clamp(_selected, 0, _activations.Count - 1)]();
    }

    private async void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        var focused = FocusedElement();
        // 输入法组词时一个键都不拦（含下面的确认框和收藏夹编辑器）。
        if (_ime.IsComposing(focused) || (int)args.Key == PanelKeyPolicy.ImeProcessKey) return;
        if (_deleteDialog is { } dialog)
        {
            if (dialog.HandleKey(args.Key)) args.Handled = true;
            return;
        }
        if (_groupEditor is { } editor)
        {
            if (editor.HandleKey(args.Key)) args.Handled = true;
            return;
        }
        if (_menuOpen)
        {
            if (args.Key == VirtualKey.Escape)
            {
                _activeMenu?.Hide();
                args.Handled = true;
            }
            return;
        }
        var editing = focused as TextBox;
        var ctrl = IsDown(VirtualKey.Control);
        switch (PanelKeyPolicy.Route((int)args.Key, FocusArea(focused), composing: false, ctrl, IsDown(VirtualKey.Menu)))
        {
            case PanelKeyRoute.Yield:
                return;
            case PanelKeyRoute.EnterControls:
                args.Handled = true;
                (FocusManager.FindFirstFocusableElement(_buttonRow) as Control)?.Focus(FocusState.Keyboard);
                return;
            case PanelKeyRoute.LeaveControls:
                args.Handled = true;
                _search.Focus(FocusState.Programmatic);
                return;
            case PanelKeyRoute.LeaveThenPanel:
                _search.Focus(FocusState.Programmatic);
                editing = _search;
                break;
        }
        if (await HandleTrayKeyAsync(
            args.Key,
            ctrl,
            IsDown(VirtualKey.Shift),
            IsDown(VirtualKey.Menu),
            IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows),
            editing,
            isRepeat: args.KeyStatus.WasKeyDown))
        {
            args.Handled = true;
        }
    }

    private async Task<bool> HandleTrayKeyAsync(VirtualKey key, bool ctrl, bool shift, bool alt, bool win, TextBox? editing, bool isRepeat = false)
    {
        var modifiers = (ctrl ? HotKey.ModControl : 0) | (alt ? HotKey.ModAlt : 0)
            | (shift ? HotKey.ModShift : 0)
            | (win ? HotKey.ModWin : 0);
        if (HandleDeviceBarKey(key, modifiers, isRepeat, editing)) return true;
        if (HandlePreviewKey(key, modifiers, isRepeat, editing)) return true;
        if (_settings.Current.FavoriteHotKey.Matches((uint)key, modifiers) && SelectedRecord is { } favRecord)
        {
            await ToggleFavoriteAsync(favRecord);
            return true;
        }
        switch (key)
        {
            case VirtualKey.Escape:
                // 拖动中的 Esc 只取消拖动。面板先关掉的话，拖动还在继续，松手会落到下面的应用里。
                if (_drag.IsActive || DragStarter.TakesEscape) return false;
                if (_folderGrid?.IsOpen == true) _folderGrid.ClosePopup();
                else if (_search.Text.Length > 0) _search.Text = "";
                else Hide();
                return true;
            case VirtualKey.G when ctrl:
                if (SelectedRecord is { } groupRecord) BeginNewGroup([groupRecord.Id]);
                return true;
            case VirtualKey.Tab when !ctrl:
                SwitchTab(shift ? -1 : 1);
                if (!_nonActivating && editing is null) _search.Focus(FocusState.Keyboard);
                return true;
            case >= VirtualKey.Number1 and <= VirtualKey.Number7 when ctrl:
                if (_settings.Current.HistoryTabs.TabAtShortcutNumber((int)(key - VirtualKey.Number1) + 1) is { } shortcutTab)
                {
                    SelectTab(shortcutTab);
                    if (!_nonActivating && editing is null) _search.Focus(FocusState.Keyboard);
                }
                return true;
            case VirtualKey.F when ctrl:
                ActivateForInput(_search, selectAll: true);
                return true;
            case VirtualKey.Down:
                MoveSelection(VerticalStep);
                return true;
            case VirtualKey.Up:
                MoveSelection(-VerticalStep);
                return true;
            case VirtualKey.Left or VirtualKey.Right:
                // 输入框有文字时左右键留给输入框移动光标。
                if (editing is { Text.Length: > 0 }) return false;
                if (IsGridTab) MoveSelection(key == VirtualKey.Right ? 1 : -1);
                else SwitchTab(key == VirtualKey.Right ? 1 : -1);
                return true;
            case VirtualKey.Enter:
                if (_items.Count > 0)
                {
                    var selectedRecord = SelectedRecord;
                    if (selectedRecord is not null) await PasteAsync(selectedRecord, stripFormatting: shift);
                    else await ActivateSelectedAsync();
                }
                return true;
            default:
                return false;
        }
    }

    private object? FocusedElement() => _root.XamlRoot is { } xamlRoot ? FocusManager.GetFocusedElement(xamlRoot) : null;

    private PanelFocusArea FocusArea(object? focused) =>
        ReferenceEquals(focused, _search) ? PanelFocusArea.Search
        : focused is TextBox ? PanelFocusArea.TextInput
        : focused is ButtonBase { FocusState: FocusState.Keyboard } ? PanelFocusArea.Control // 只认用键盘走到的按钮
        : PanelFocusArea.Content;

    private bool IsFocusWithin(DependencyObject container)
    {
        for (var element = FocusedElement() as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (ReferenceEquals(element, container)) return true;
        }
        return false;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // ───────────── 按分类删除 ─────────────

    /// <summary>当前标签对应的删除范围；待办和二维码不提供批量删除。</summary>
    private (HistoryFilter Filter, bool Favorites)? DeleteScope => _tab switch
    {
        HistoryTab.All => (HistoryFilter.All, false),
        HistoryTab.Favorites => (HistoryFilter.All, true),
        HistoryTab.Text => (HistoryFilter.Text, false),
        HistoryTab.Link => (HistoryFilter.Link, false),
        HistoryTab.Image => (HistoryFilter.Image, false),
        _ => null,
    };

    private void ShowDeleteConfirmation()
    {
        if (_deleteDialog is not null || DeleteScope is not { } scope) return;
        ActivateForInput();
        var state = new HistoryDeleteConfirmation(scope.Filter, scope.Favorites, _tab.Title());
        _deleteDialog = new DeleteConfirmationView(_palette, state, _history.CountRecords, DeleteConfirmed, () => CloseDeleteConfirmation(), withScrim: true);
        Grid.SetRowSpan(_deleteDialog.Element, 3);
        _root.Children.Add(_deleteDialog.Element);
        SyncPreview();
    }

    // ───────────── 收藏夹 ─────────────

    private ClipboardRecord? SelectedRecord =>
        _selected >= 0 && _selected < _itemRecords.Count ? _itemRecords[_selected] : null;

    private int[] ColorIndexesFor(Guid recordId)
    {
        if (!_membership.TryGetValue(recordId, out var groupIds) || groupIds.Count == 0) return [];
        var list = new List<int>(groupIds.Count);
        foreach (var gid in groupIds)
        {
            if (_groupColorById.TryGetValue(gid, out var colorIndex)) list.Add(colorIndex);
        }
        return [.. list];
    }

    private void UpdateCollectingBanner()
    {
        _collectingHost.Children.Clear();
        var collecting = _history.CollectingGroupId is { } id
            ? _groups.FirstOrDefault(g => g.Id == id)?.Group
            : null;
        if (collecting is not null)
            _collectingHost.Children.Add(GroupCollectingChip(collecting, _palette, () => _history.StopCollecting()));
        var hasClickThrough = _hasClickThroughPins?.Invoke() == true;
        var hasRecentlyClosed = _hasRecentlyClosedPin?.Invoke() == true && _reopenClosedPin is not null;
        if (hasClickThrough || hasRecentlyClosed)
            _collectingHost.Children.Add(BuildPinControlsBar(hasClickThrough, hasRecentlyClosed));
        _collectingHost.Visibility = _collectingHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>托盘顶栏贴图控制双胶囊（对齐 macOS pinControlsBar）：取消全部贴图穿透 + 恢复最近关闭的贴图。</summary>
    private UIElement BuildPinControlsBar(bool hasClickThrough, bool hasRecentlyClosed)
    {
        SurfaceButton? clickThroughPill = hasClickThrough
            ? BuildPinControlCapsule(
                Icons.Select,
                L("取消全部贴图穿透", "Disable All Pin Click-Through"),
                foreground: _palette.Accent,
                normalBg: Palette.Alpha(_palette.Accent, 0.12),
                hoverBg: Palette.Alpha(_palette.Accent, 0.18),
                pressedBg: Palette.Alpha(_palette.Accent, 0.24),
                border: Palette.Alpha(_palette.Accent, 0.36),
                onTap: () =>
                {
                    _disableAllClickThrough?.Invoke();
                    UpdateCollectingBanner();
                })
            : null;

        SurfaceButton? reopenPill = hasRecentlyClosed
            ? BuildPinControlCapsule(
                Icons.Undo,
                L("恢复最近关闭的贴图", "Reopen Closed Pin"),
                foreground: _palette.TextSecondary,
                normalBg: _palette.SelectedFill,
                hoverBg: _palette.BgHover,
                pressedBg: _palette.PressedFill,
                border: _palette.Border,
                onTap: () =>
                {
                    Hide();
                    _ = ReopenClosedPinFromBarAsync();
                })
            : null;

        if (clickThroughPill is not null && reopenPill is not null)
        {
            clickThroughPill.HorizontalAlignment = HorizontalAlignment.Stretch;
            reopenPill.HorizontalAlignment = HorizontalAlignment.Stretch;
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(clickThroughPill, 0);
            Grid.SetColumn(reopenPill, 1);
            grid.Children.Add(clickThroughPill);
            grid.Children.Add(reopenPill);
            return grid;
        }

        var single = clickThroughPill ?? reopenPill!;
        single.HorizontalAlignment = HorizontalAlignment.Left;
        return single;
    }

    private SurfaceButton BuildPinControlCapsule(
        string glyph,
        string text,
        Color foreground,
        Color normalBg,
        Color hoverBg,
        Color pressedBg,
        Color border,
        Action onTap)
    {
        var label = Label(text, 11, foreground, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        var icon = Glyph(glyph, 11, foreground);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var content = new Grid { ColumnSpacing = 5, HorizontalAlignment = HorizontalAlignment.Center };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(label, 1);
        content.Children.Add(icon);
        content.Children.Add(label);

        return InteractiveSurfaceButton(
            _palette,
            content,
            onTap,
            height: PanelToolbarLayout.ControlHeight,
            cornerRadius: _palette.PillCorner,
            padding: new Thickness(10, 0, 10, 0),
            automationName: text,
            tooltip: text,
            customPainter: (_, hover, pressed, _) => (pressed ? pressedBg : hover ? hoverBg : normalBg, border, 1.0));
    }

    private async Task ReopenClosedPinFromBarAsync()
    {
        if (_reopenClosedPin is not { } reopen) return;
        try
        {
            await reopen();
        }
        catch (Exception error)
        {
            Log.Error("托盘顶栏恢复最近关闭贴图失败", error);
        }
    }

    private void AppendFolderSection(IReadOnlyList<ClipboardGroupSummary> folders, bool hasRecords)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(2, 0, 0, 0) };
        header.Children.Add(Label(L("收藏夹", "Folders"), 10, _palette.TextMuted, FontWeights.SemiBold));
        header.Children.Add(Label(folders.Count.ToString(), 10, _palette.TextMuted, FontWeights.SemiBold));
        _list.Children.Add(header);

        for (var i = 0; i < folders.Count; i += 2)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = FolderTileButton(folders[i]);
            row.Children.Add(left);
            if (i + 1 < folders.Count)
            {
                var right = FolderTileButton(folders[i + 1]);
                Grid.SetColumn(right, 1);
                row.Children.Add(right);
            }
            _list.Children.Add(row);
        }

        if (hasRecords)
        {
            var recordsTitle = Label(L("全部收藏", "All Starred"), 10, _palette.TextMuted, FontWeights.SemiBold);
            recordsTitle.Margin = new Thickness(2, 4, 0, 0);
            _list.Children.Add(recordsTitle);
        }
    }

    private SurfaceButton FolderTileButton(ClipboardGroupSummary summary)
    {
        var tint = Palette.GroupColor(summary.Group.ColorIndex);
        var isCollecting = _history.CollectingGroupId == summary.Id;

        // 色条内缩成胶囊形，不和瓷砖圆角打架。
        var bar = new Border { Width = 3, Margin = new Thickness(0, 10, 0, 10), Background = Palette.Brush(tint), CornerRadius = new CornerRadius(_palette.TileCorner > 0 ? 1.5 : 0) };
        var icon = Glyph(Icons.Folder, 13, tint);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var name = Label(summary.Group.Name, 12, _palette.TextPrimary, FontWeights.SemiBold);
        var sub = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        sub.Children.Add(Label(L($"{summary.MemberCount} 条", summary.MemberCount == 1 ? "1 item" : $"{summary.MemberCount} items"), 10, _palette.TextMuted, FontWeights.Medium));
        if (isCollecting) sub.Children.Add(Label(L("收集中", "Collecting"), 10, tint, FontWeights.Medium));
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(sub);

        var inner = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        inner.Children.Add(icon);
        inner.Children.Add(text);

        var tile = new Grid();
        tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(inner, 1);
        tile.Children.Add(bar);
        tile.Children.Add(inner);

        var button = ItemButton(tile, padding: 0);
        button.Height = TrayPanelLayout.FolderTileHeight;
        AutomationProperties.SetName(button, L($"收藏夹，{summary.Group.Name}，{summary.MemberCount} 条", $"Folder, {summary.Group.Name}, {summary.MemberCount} items"));
        button.Click += (_, _) =>
        {
            if (EnsureFolderGrid().ShouldIgnoreClick(summary.Id)) return;
            OpenFolder(summary, button);
        };
        button.ContextRequested += (sender, args) => ShowContextMenu(button, args, items =>
        {
            foreach (var item in BuildFolderContextMenuItems(
                summary.Group,
                isCollecting,
                summary.MemberCount == 0,
                _collectionExport?.IsExporting(summary.Id) == true,
                _palette,
                () => OpenFolder(summary, button),
                () => BeginEditGroup(summary.Group),
                () => { if (_history.CollectingGroupId == summary.Id) _history.StopCollecting(); else _history.StartCollecting(summary.Id); },
                () => ExportGroup(summary.Group),
                () => _ = DeleteGroupAsync(summary.Id)))
            {
                items.Add(item);
            }
        });
        Register(button, () => { OpenFolder(summary, button); return Task.CompletedTask; }, preview: new RecordPreviewItem.Group(summary), folderToggle: () =>
        {
            if (_folderGrid?.OpenFolderId == summary.Id && _folderGrid.IsOpen) _folderGrid.ClosePopup();
            else OpenFolder(summary, button);
        });
        return button;
    }

    private void ExportGroup(ClipboardGroup group)
    {
        if (_collectionExport is null) return;
        _collectionExport.ExportCollectionAsMarkdown(group, status =>
        {
            if (_destroying) return;
            var banner = CollectionExportService.FormatBanner(status, _palette);
            if (AppWindow.IsVisible)
            {
                ShowBanner(banner.Message, banner.Glyph, banner.Tint, banner.ActionLabel, banner.Action);
            }
            else if (status is CollectionExportStatus.Empty)
            {
                Notice?.Invoke(this, banner.Message);
            }
        });
    }

    private FolderGridWindow EnsureFolderGrid()
    {
        if (_folderGrid is not null) return _folderGrid;
        _folderGrid = new FolderGridWindow(_history, _settings, Hwnd, _collectionExport)
        {
            PasteRequested = (record, stripFormatting) => PasteAsync(record, stripFormatting),
            CopyRequested = async record => { await _history.CopyAsync(record); Hide(); },
            PinRequested = record => HandOff(PinRequested, record),
            TodoRequested = record => HandOff(TodoRequested, record),
            QrRequested = record => HandOff(QrRequested, record),
            CollageRequested = record => HandOff(CollageRequested, record),
            EditRequested = group => BeginEditGroup(group),
            NewFolderRequested = ids => BeginNewGroup(ids),
            BannerRequested = (msg, glyph, tint, actionLabel, action) =>
            {
                if (AppWindow.IsVisible) ShowBanner(msg, glyph, tint, actionLabel, action);
                else Notice?.Invoke(this, msg);
            },
            NoticeRequested = msg => Notice?.Invoke(this, msg),
            OpenChanged = open =>
            {
                _folderGridHwnd = open && _folderGrid is not null ? _folderGrid.Hwnd : 0;
                SyncPreview();
            },
            ActivatedForInteraction = () =>
            {
                StopNonActivatingInput();
                WindowHelper.SetActivationDisabled(Hwnd, false);
            },
            OutsideDeactivated = () =>
            {
                if (!_drag.IsActive) Hide();
            },
        };
        _folderGrid.DragPreparing = (session, record, tile, args) => PrepareDragAsync(session, record, tile, args);
        _folderGrid.DragActivated = session => ActivateDrag(session, isFromPopup: true);
        _folderGrid.DragCancelled = CancelDrag;
        _folderGrid.DragEnded = (session, result) => EndDragAsync(session, result, closesFolder: true);
        _folderGrid.DeviceEntries = record => DeviceMenu.Entries(_deviceBar, [record], this, () => _folderGrid?.ClosePopup(refocusParent: false));
        return _folderGrid;
    }

    private RectInt32 ScreenRectFor(FrameworkElement element)
    {
        var scale = Math.Max(0.5, _root.XamlRoot?.RasterizationScale ?? 1);
        var (originX, originY) = WindowHelper.ClientOriginOnScreen(Hwnd);
        var bounds = element.TransformToVisual(_root).TransformBounds(
            new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return new RectInt32(
            originX + (int)Math.Round(bounds.X * scale),
            originY + (int)Math.Round(bounds.Y * scale),
            Math.Max(1, (int)Math.Round(bounds.Width * scale)),
            Math.Max(1, (int)Math.Round(bounds.Height * scale)));
    }

    private void OpenFolder(ClipboardGroupSummary summary, FrameworkElement anchor)
    {
        var grid = EnsureFolderGrid();
        grid.Open(
            summary, ScreenRectFor(anchor),
            FavoriteFolderPresentation.FolderGridPlacement.Side,
            _palette, _groups, _membership,
            nonActivating: _nonActivating);
        _folderGridHwnd = grid.IsOpen ? grid.Hwnd : 0;
    }

    private async Task DownloadRecordAsync(ClipboardRecord record)
    {
        try
        {
            var (savedPath, notice) = await RecordExportActions.DownloadAsync(record, _history, _settings);
            if (_destroying) return;
            if (AppWindow.IsVisible)
            {
                ShowBanner(notice, Icons.Download, _palette.Success, RecordExportActions.RevealLabel, () => FileExplorer.Reveal(savedPath));
            }
            else
            {
                Notice?.Invoke(this, notice);
            }
        }
        catch (Exception error)
        {
            Log.Error("托盘下载记录失败", error);
            if (_destroying) return;
            if (AppWindow.IsVisible) ShowBanner(RecordExportActions.DownloadFailedMessage, Icons.Warning, _palette.Danger);
            else Notice?.Invoke(this, RecordExportActions.DownloadFailedMessage);
        }
    }

    private async Task SaveRecordAsAsync(ClipboardRecord record)
    {
        if (_destroying || _acting) return;
        try
        {
            var saved = await RecordExportActions.SaveAsAsync(
                record,
                Hwnd,
                _history,
                _settings,
                open =>
                {
                    _acting = open;
                    if (!open && !_destroying && AppWindow.IsVisible) WindowHelper.BringToForeground(Hwnd);
                },
                () => _destroying);
            if (_destroying || saved is not { } result) return;
            if (AppWindow.IsVisible)
            {
                ShowBanner(result.Notice, Icons.Save, _palette.Success, RecordExportActions.RevealLabel, () => FileExplorer.Reveal(result.Path));
            }
            else
            {
                Notice?.Invoke(this, result.Notice);
            }
        }
        catch (Exception error)
        {
            Log.Error("托盘另存记录失败", error);
            if (_destroying) return;
            if (AppWindow.IsVisible) ShowBanner(RecordExportActions.DownloadFailedMessage, Icons.Warning, _palette.Danger);
            else Notice?.Invoke(this, RecordExportActions.DownloadFailedMessage);
        }
    }

    private async Task ToggleFavoriteAsync(ClipboardRecord record)
    {
        try
        {
            await Task.Run(() => _history.ToggleFavorite(record));
        }
        catch (Exception error)
        {
            Log.Error("托盘修改收藏失败", error);
            if (!_destroying) Notice?.Invoke(this, L("无法修改收藏，请检查磁盘空间和文件权限。", "Could not update star. Check disk space and permissions."));
        }
    }

    private async Task SetMembershipAsync(IReadOnlyList<Guid> recordIds, Guid groupId, bool isMember)
    {
        try { await Task.Run(() => _history.SetGroupMembership(recordIds, groupId, isMember)); }
        catch (Exception error) { Log.Error("托盘修改收藏夹失败", error); if (!_destroying) Notice?.Invoke(this, L("无法修改收藏夹", "Could not update folder")); }
    }

    private async Task DeleteGroupAsync(Guid groupId)
    {
        if (_folderGrid?.OpenFolderId == groupId) _folderGrid.ClosePopup(refocusParent: false);
        try { await Task.Run(() => _history.DeleteGroup(groupId)); }
        catch (Exception error) { Log.Error("托盘删除收藏夹失败", error); if (!_destroying) Notice?.Invoke(this, L("无法删除收藏夹", "Could not delete folder")); }
    }

    private void BeginNewGroup(IReadOnlyList<Guid> recordIds)
    {
        _folderGrid?.ClosePopup(refocusParent: false);
        _editingGroupId = null;
        _groupDraftRecordIds = recordIds;
        var first = recordIds.Count > 0 ? _itemRecords.OfType<ClipboardRecord>().FirstOrDefault(r => r.Id == recordIds[0]) : null;
        ShowGroupEditor(isNew: true, ClipboardGroupPalette.DefaultName(first),
            ClipboardGroupPalette.NextColorIndex(_groups.Select(g => g.Group)), collects: false, recordCount: recordIds.Count);
    }

    private void BeginEditGroup(ClipboardGroup group)
    {
        _folderGrid?.ClosePopup(refocusParent: false);
        _editingGroupId = group.Id;
        _groupDraftRecordIds = [];
        ShowGroupEditor(isNew: false, group.Name, group.ColorIndex, _history.CollectingGroupId == group.Id, recordCount: 0);
    }

    private void ShowGroupEditor(bool isNew, string name, int colorIndex, bool collects, int recordCount)
    {
        ActivateForInput();
        CloseGroupEditor(refocus: false);
        _groupEditor = new GroupEditorView(
            _palette, isNew, name, colorIndex, collects, recordCount,
            (submittedName, submittedColor, submittedCollects) => _ = SaveGroupEditorAsync(submittedName, submittedColor, submittedCollects),
            () => CloseGroupEditor(),
            withScrim: true,
            cardWidth: 312);
        Grid.SetRowSpan(_groupEditor.Element, 3);
        _root.Children.Add(_groupEditor.Element);
        SyncPreview();
    }

    private async Task SaveGroupEditorAsync(string submittedName, int submittedColor, bool submittedCollects)
    {
        var editingId = _editingGroupId;
        var recordIds = _groupDraftRecordIds;
        CloseGroupEditor();
        try
        {
            if (editingId is { } id) await Task.Run(() => _history.UpdateGroup(id, submittedName, submittedColor, collecting: submittedCollects));
            else await Task.Run(() => _history.CreateGroup(submittedName, submittedColor, recordIds, startCollecting: submittedCollects));
        }
        catch (Exception error)
        {
            Log.Error("托盘保存收藏夹失败", error);
            if (!_destroying) Notice?.Invoke(this, L("无法保存收藏夹", "Could not save folder"));
        }
    }

    private void CloseGroupEditor(bool refocus = true)
    {
        if (_groupEditor is null) return;
        _root.Children.Remove(_groupEditor.Element);
        _groupEditor = null;
        _editingGroupId = null;
        if (refocus && AppWindow.IsVisible) _search.Focus(FocusState.Programmatic);
    }

    private void CloseDeleteConfirmation(bool refocus = true)
    {
        if (_deleteDialog is null) return;
        _root.Children.Remove(_deleteDialog.Element);
        _deleteDialog = null;
        if (refocus && AppWindow.IsVisible) _search.Focus(FocusState.Programmatic);
    }

    private async void DeleteConfirmed(HistoryDeletion deletion)
    {
        CloseDeleteConfirmation();
        try
        {
            await Task.Run(() => _history.DeleteRecords(deletion));
            if (_destroying) return;
            _selected = 0;
        }
        catch (Exception error)
        {
            Log.Error("托盘批量删除失败", error);
            if (!_destroying) Notice?.Invoke(this, L("删除失败，请检查磁盘空间和文件权限。", "Delete failed. Check disk space and permissions."));
        }
    }
}
