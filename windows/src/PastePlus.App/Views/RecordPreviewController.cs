using System.Diagnostics;
using Microsoft.UI.Dispatching;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Native.Shell;
using PastePlus.Native.Windowing;

namespace PastePlus.App.Views;

/// <summary>
/// 全应用唯一的记录预览控制器（对齐 macOS RecordPreviewController）：
/// 卡片栏、晾衣架、跟随光标与托盘面板共用一个预览窗；记录谁打开了预览，
/// 隐藏另一个后台面板时绝不误关当前活动面板打开的预览。
/// </summary>
internal sealed class RecordPreviewController : IDisposable
{
    private readonly Func<string, Task> _copyText;
    private readonly Func<string, bool>? _isReceivedFile;
    private readonly DispatcherQueue? _dispatcher;
    private readonly RecordPreviewIdleReleaseState _idleRelease = new();

    private IRecordPreviewHost? _panelHost;
    private IRecordPreviewHost? _dropdownHost;
    private volatile int _activePlaceValue = -1;
    private volatile IRecordPreviewHost? _activeHost;
    private volatile RecordPreviewWindow? _window;
    private UiTimer? _idleReleaseTimer;
    private long _pendingIdleReleaseToken;
    private long _closeGeneration;
    private RecordPreviewRequest? _shown;
    private CancellationTokenSource? _loadCts;
    private bool _prefersSource;
    private volatile bool _isOpen;
    private bool _disposed;

    public RecordPreviewController(Func<string, Task> copyText, Func<string, bool>? isReceivedFile = null, DispatcherQueue? dispatcher = null)
    {
        _copyText = copyText;
        _isReceivedFile = isReceivedFile;
        _dispatcher = dispatcher;
    }

    public bool IsOpen => _isOpen;

    public bool HasSelectedText => _isOpen && _window?.HasSelectedText == true;

#if PASTEPLUS_DEBUG_TOOLS
    internal RecordPreviewWindow? DebugWindow => _window;
#endif

    public void Attach(IRecordPreviewHost host, RecordPreviewPlace place)
    {
        if (place == RecordPreviewPlace.Panel) _panelHost = host;
        else _dropdownHost = host;
    }

    /// <summary>预览是不是从这种面板打开的（线程安全，供非激活低级钩子调用）。隐藏另一个面板时不能动当前面板打开的预览。</summary>
    public bool IsOpenFrom(RecordPreviewPlace place)
    {
        if (!_isOpen || _activePlaceValue != (int)place) return false;
        var active = _activeHost;
        return active is not null && ReferenceEquals(active, HostOf(place));
    }

    /// <summary>屏幕上的点落在预览窗内时，面板的外部失焦/点击检测不算点到外面。</summary>
    public bool ContainsScreenPoint(int x, int y, RecordPreviewPlace place) =>
        IsOpenFrom(place) && _window?.ContainsScreenPoint(x, y) == true;

    public void Open(RecordPreviewRequest request, RecordPreviewPlace place)
    {
        if (_disposed) return;
        var host = HostOf(place);
        if (host is null || !host.IsPreviewHostVisible || host.PreviewStage is null) return;
        if (_isOpen && !ReferenceEquals(_activeHost, host)) Close();
        CancelIdleWindowRelease();
        _closeGeneration++;
        _idleRelease.OnOpened();
        _activePlaceValue = (int)place;
        _activeHost = host;
        _isOpen = true;
        Show(request);
    }

    public void Toggle(RecordPreviewRequest request, RecordPreviewPlace place, Guid? currentSelectedId)
    {
        if (IsOpenFrom(place) && (currentSelectedId is null || request.Item.Id == currentSelectedId) && _shown?.Item.Id == request.Item.Id)
        {
            Close();
            return;
        }
        Open(request, place);
    }

    public void Update(RecordPreviewRequest request, RecordPreviewPlace place)
    {
        if (!IsOpenFrom(place)) return;
        Show(request);
    }

    public void OnHostWillHide(RecordPreviewPlace place)
    {
        if (IsOpenFrom(place)) Close();
    }

    public void SetYielding(bool yielding, RecordPreviewPlace place)
    {
        if (!IsOpenFrom(place)) return;
        _window?.SetYielding(yielding);
    }

    public void Close()
    {
        if (!_isOpen) return;
        _isOpen = false;
        _activePlaceValue = -1;
        _activeHost = null;
        _shown = null;
        _prefersSource = false;
        CancelLoad();
        var closeGen = ++_closeGeneration;
        if (_window is { } win)
        {
            win.HideAnimated(() =>
            {
                if (_disposed || _isOpen || _closeGeneration != closeGen || !ReferenceEquals(_window, win)) return;
                ScheduleIdleWindowRelease();
            });
        }
        else
        {
            _idleRelease.OnClosedAndHidden();
        }
    }

    public void Perform(RecordPreviewKeyAction action)
    {
        if (!_isOpen) return;
        switch (action.Kind)
        {
            case RecordPreviewActionKind.Close:
                Close();
                break;
            case RecordPreviewActionKind.ZoomIn:
                _window?.ZoomImage(RecordPreviewZoomChange.Larger, fromKeyboard: true);
                break;
            case RecordPreviewActionKind.ZoomOut:
                _window?.ZoomImage(RecordPreviewZoomChange.Smaller, fromKeyboard: true);
                break;
            case RecordPreviewActionKind.ZoomToFit:
                _window?.ZoomImage(RecordPreviewZoomChange.Fit, fromKeyboard: true);
                break;
            case RecordPreviewActionKind.CopySelection:
                _window?.CopySelection();
                break;
            case RecordPreviewActionKind.Scroll:
                _window?.Scroll(action.ScrollStep);
                break;
        }
    }

    public void ApplyTheme(Palette palette)
    {
        _window?.ApplyTheme(palette);
        if (_isOpen && _shown is not null) Reload();
    }

    public void ReleaseWindow()
    {
        if (_isOpen) return;
        CancelIdleWindowRelease();
        if (!_idleRelease.TryReleaseImmediately()) return;
        CancelLoad();
        _window?.Destroy();
        _window = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isOpen = false;
        _closeGeneration++;
        _idleReleaseTimer?.Dispose();
        _idleReleaseTimer = null;
        CancelLoad();
        _window?.Destroy();
        _window = null;
    }

    // ───────────── 内部 ─────────────

    private void ScheduleIdleWindowRelease()
    {
        if (_idleRelease.OnClosedAndHidden() is not { } token) return;
        _pendingIdleReleaseToken = token;
        if (_idleReleaseTimer is null)
        {
            var queue = _dispatcher ?? DispatcherQueue.GetForCurrentThread();
            if (queue is null) return;
            _idleReleaseTimer = new UiTimer(queue, RecordPreviewIdleReleaseState.IdleReleaseDelay, OnIdleWindowReleaseTick);
        }
        _idleReleaseTimer.Restart();
    }

    private void CancelIdleWindowRelease() => _idleReleaseTimer?.Stop();

    private void OnIdleWindowReleaseTick()
    {
        if (_disposed || !_idleRelease.TryConsumeIdleRelease(_pendingIdleReleaseToken)) return;
        CancelLoad();
        _window?.Destroy();
        _window = null;
        MemoryTrim.Schedule();
    }

    private IRecordPreviewHost? HostOf(RecordPreviewPlace place) =>
        place == RecordPreviewPlace.Panel ? _panelHost : _dropdownHost;

    private RecordPreviewWindow EnsureWindow()
    {
        if (_window is not null) return _window;
        var win = new RecordPreviewWindow
        {
            CloseRequested = Close,
            ShowSourceToggled = preferSource =>
            {
                if (_prefersSource == preferSource) return;
                _prefersSource = preferSource;
                Reload();
            },
            CopyTextRequested = text => _ = CopyTextAsync(text),
            OpenFileRequested = OpenFile,
            RevealFileRequested = RevealFile,
        };
        _window = win;
        _idleRelease.OnWindowCreated();
        return win;
    }

    private void Show(RecordPreviewRequest request)
    {
        if (_shown is { } current && current.Query == request.Query && current.Item.Id == request.Item.Id
            && current.Item.ContentSignature == request.Item.ContentSignature)
        {
            _shown = request;
            return;
        }
        if (_shown?.Item.Id != request.Item.Id) _prefersSource = false;
        _shown = request;
        Reload();
    }

    private async void Reload()
    {
        if (_disposed || !_isOpen || _shown is not { } request || _activeHost is not { } host) return;
        CancelLoad();
        var cts = _loadCts = new CancellationTokenSource();
        var item = request.Item;
        var query = request.Query;
        var prefersSource = _prefersSource;
        try
        {
            var content = await RecordPreviewLoader.LoadAsync(item, query, prefersSource, _isReceivedFile, cts.Token);
            if (_disposed || cts.IsCancellationRequested || !_isOpen || _shown?.Item.Id != item.Id || !ReferenceEquals(_activeHost, host)) return;
            if (host.PreviewStage is not { } stage) return;
            EnsureWindow().Present(item, content, stage, host.PreviewPalette);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Error("加载记录预览失败", error);
        }
    }

    private void CancelLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private async Task CopyTextAsync(string text)
    {
        try
        {
            await _copyText(text);
        }
        catch (Exception error)
        {
            Log.Error("复制预览选区失败", error);
        }
    }

    private void OpenFile(string path)
    {
        var host = _activeHost;
        Close();
        host?.CloseHostPanel();
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            Log.Error($"打开文件失败：{path}", error);
        }
    }

    private void RevealFile(string path)
    {
        var host = _activeHost;
        Close();
        host?.CloseHostPanel();
        try
        {
            FileExplorer.Reveal(path);
        }
        catch (Exception error)
        {
            Log.Error($"在资源管理器中显示文件失败：{path}", error);
        }
    }
}
