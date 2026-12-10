using Microsoft.UI.Dispatching;
using PastePlus.App.Views;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Native.Input;

namespace PastePlus.App.Services;

/// <summary>
/// 钉图生命周期与持久化协调器：
/// - 在后台串行队列中防抖写入 &lt;DataDir&gt;\Pins\manifest.json + &lt;pinId&gt;.png；
/// - 管理最近关闭贴图栈（上限 5 条）与恢复；
/// - 统一提供点击穿透全局切换 / 紧急恢复与启动异步恢复（启动必复位 IsClickThrough = false）。
/// </summary>
internal sealed class PinBoardManager : IDisposable
{
    private static readonly TimeSpan SaveDebounceDelay = TimeSpan.FromMilliseconds(300);

    private readonly string _pinsDirectory;
    private readonly DispatcherQueue _dispatcher;
    private readonly Debouncer _saveDebouncer;
    private readonly object _writeLock = new();
    private readonly List<PinWindow> _openPins = [];
    private readonly PinClickThroughUnlockState _clickThroughUnlockState = new();
    private ClickThroughModifierMonitor? _clickThroughMonitor;
    private Palette? _currentPalette;
    private PinManifest _manifest = PinManifest.Empty;
    private Task _writeQueue = Task.CompletedTask;
    private bool _shuttingDown;
    private bool _manifestDirty;
    private bool _disposed;

    public PinBoardManager(string pinsDirectory, DispatcherQueue dispatcher)
    {
        _pinsDirectory = pinsDirectory;
        _dispatcher = dispatcher;
        _saveDebouncer = new Debouncer(dispatcher, SaveDebounceDelay, FlushPendingManifestAsync);
    }

    public IReadOnlyList<PinWindow> OpenPins => _openPins;
    public int OpenPinCount => _openPins.Count;
    public Palette? CurrentPalette => _currentPalette;
    public bool HasAnyClickThrough => _openPins.Any(pin => pin.IsClickThrough);
    public bool HasRecentlyClosedPin => _manifest.RecentlyClosedPins.Count > 0;

    public event EventHandler? StateChanged;

    /// <summary>向全部活跃钉图广播最新主题调色板，并记录供后续挂载的钉图同步对齐。</summary>
    public void ApplyTheme(Palette palette)
    {
        if (_shuttingDown || _disposed) return;
        _currentPalette = palette;
        foreach (var pin in _openPins.ToArray())
        {
            pin.ApplyTheme(palette);
        }
    }

    public void RegisterNewPin(PinWindow pin, bool originalSize, byte[]? basePng = null, byte[]? renderedPng = null)
    {
        if (_shuttingDown || _disposed) return;
        AttachPin(pin);
        if (basePng is { Length: > 0 })
        {
            var baseFile = PinPersistence.BaseImageFileName(pin.PinId);
            var renderedFile = ShouldPersistRenderedImage(pin, renderedPng)
                ? PinPersistence.RenderedImageFileName(pin.PinId)
                : null;
            EnqueueDiskWrite(() =>
            {
                PinPersistence.SaveImageAtomic(_pinsDirectory, baseFile, basePng);
                if (renderedFile is not null && renderedPng is { Length: > 0 })
                    PinPersistence.SaveImageAtomic(_pinsDirectory, renderedFile, renderedPng);
            });
        }
        pin.Present(originalSize);
        SyncOpenEntryInManifest(pin);
        ScheduleManifestSave();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyPinEdited(PinWindow pin, byte[]? renderedPng)
    {
        if (_shuttingDown || _disposed || !_openPins.Contains(pin)) return;
        if (ShouldPersistRenderedImage(pin, renderedPng))
        {
            var renderedFile = PinPersistence.RenderedImageFileName(pin.PinId);
            EnqueueDiskWrite(() => PinPersistence.SaveImageAtomic(_pinsDirectory, renderedFile, renderedPng!));
        }
        SyncOpenEntryInManifest(pin);
        ScheduleManifestSave();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RestoreOnLaunchAsync(
        bool restoreOpenPins,
        Func<PersistedPinEntry, byte[]?, byte[]?, Task<PinWindow?>> createPinAsync)
    {
        if (_shuttingDown || _disposed) return;
        try
        {
            var loaded = await Task.Run(() => PinPersistence.NormalizeForLaunch(PinPersistence.Load(_pinsDirectory)));
            if (_shuttingDown || _disposed) return;

            var loadedOpen = loaded.OpenPins;
            _manifest = restoreOpenPins
                ? loaded
                : new PinManifest(PinPersistence.SchemaVersion, Array.Empty<PersistedPinEntry>(), loaded.RecentlyClosedPins);

            if (!restoreOpenPins)
            {
                if (loadedOpen.Count > 0) ScheduleManifestSave();
                StateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (loadedOpen.Count == 0)
            {
                StateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // 后台预读图片字节，UI 线程仅做窗口创建与摆放。
            var payloads = await Task.Run(() => ReadEntryImages(loadedOpen));
            if (_shuttingDown || _disposed) return;

            var restoredAny = false;
            var missingEntries = new List<PersistedPinEntry>();
            foreach (var (entry, basePng, renderedPng) in payloads)
            {
                if (_shuttingDown || _disposed) break;
                if (entry.Kind == PinContentKind.Image && basePng is null)
                {
                    missingEntries.Add(entry);
                    continue;
                }
                try
                {
                    var safeEntry = entry with { IsClickThrough = false };
                    var pin = await createPinAsync(safeEntry, basePng, renderedPng);
                    if (pin is null) continue;
                    AttachPin(pin);
                    pin.PresentRestored(safeEntry.CenterX, safeEntry.CenterY, safeEntry.Zoom, safeEntry.Opacity);
                    restoredAny = true;
                }
                catch (Exception error)
                {
                    Log.Error($"恢复贴图 {entry.Id} 失败", error);
                }
            }

            if (missingEntries.Count > 0)
            {
                var missingIds = missingEntries.Select(item => item.Id).ToHashSet();
                _manifest = _manifest with
                {
                    OpenPins = _manifest.OpenPins.Where(item => !missingIds.Contains(item.Id)).ToArray(),
                };
                ScheduleManifestSave();
            }
            else if (restoredAny)
            {
                ScheduleManifestSave();
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            Log.Error("启动恢复贴图失败", error);
        }
    }

    public async Task<bool> ReopenLastClosedPinAsync(Func<PersistedPinEntry, byte[]?, byte[]?, Task<PinWindow?>> createPinAsync)
    {
        if (_shuttingDown || _disposed) return false;
        while (_manifest.RecentlyClosedPins.Count > 0)
        {
            var (popped, updated) = PinPersistence.PopRecentlyClosed(_manifest);
            _manifest = updated;
            if (popped is null) break;

            var (basePng, renderedPng) = await Task.Run(() => ReadSingleEntryImages(popped));
            if (_shuttingDown || _disposed) return false;

            if (popped.Kind == PinContentKind.Image && basePng is null)
            {
                ScheduleManifestSave();
                continue;
            }

            var safeEntry = popped with { IsClickThrough = false };
            var pin = await createPinAsync(safeEntry, basePng, renderedPng);
            if (pin is null) continue;

            AttachPin(pin);
            pin.PresentRestored(safeEntry.CenterX, safeEntry.CenterY, safeEntry.Zoom, safeEntry.Opacity);
            SyncOpenEntryInManifest(pin);
            ScheduleManifestSave();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        ScheduleManifestSave();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return false;
    }

    public void DisableAllClickThrough()
    {
        var changed = false;
        foreach (var pin in _openPins.ToArray())
        {
            if (!pin.IsClickThrough) continue;
            pin.SetClickThrough(false);
            changed = true;
        }
        RefreshClickThroughMonitor();
        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool? ToggleAllClickThrough()
    {
        if (_openPins.Count == 0) return null;
        if (HasAnyClickThrough)
        {
            DisableAllClickThrough();
            return false;
        }
        foreach (var pin in _openPins.ToArray())
        {
            pin.SetClickThrough(true);
        }
        RefreshClickThroughMonitor();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>退出程序前同步刷盘：保持当前屏幕上的贴图仍在 OpenPins 中，不计入最近关闭。</summary>
    public void FlushOnShutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        StopClickThroughMonitor(forceLockPins: true);
        _saveDebouncer.Dispose();
        try
        {
            RebuildOpenPinsSnapshot();
            var snapshot = _manifest;
            Task pending;
            lock (_writeLock)
            {
                _writeQueue = _writeQueue.ContinueWith(_ =>
                {
                    try { PinPersistence.SaveAtomic(_pinsDirectory, snapshot); }
                    catch (Exception error) { Log.Error("退出保存贴图清单失败", error); }
                }, TaskScheduler.Default);
                pending = _writeQueue;
            }
            pending.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception error)
        {
            Log.Error("刷新贴图持久化队列失败", error);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopClickThroughMonitor(forceLockPins: true);
        _saveDebouncer.Dispose();
    }

    private void RefreshClickThroughMonitor()
    {
        if (_shuttingDown || _disposed)
        {
            StopClickThroughMonitor(forceLockPins: true);
            return;
        }

        var transition = _clickThroughUnlockState.UpdateHasClickThroughPins(HasAnyClickThrough);
        if (transition.ShouldMonitorBeActive)
        {
            if (_clickThroughMonitor is null)
            {
                var monitor = new ClickThroughModifierMonitor();
                monitor.TemporaryUnlockChanged += OnTemporaryUnlockChanged;
                _clickThroughMonitor = monitor;
                monitor.Start();
                ApplyModifierSnapshot(monitor.SyncNow());
            }
            else
            {
                ApplyTemporaryUnlockToPins(_clickThroughUnlockState.IsTemporarilyUnlocked);
            }
        }
        else
        {
            StopClickThroughMonitor(forceLockPins: true);
        }
    }

    private void OnTemporaryUnlockChanged(object? sender, bool _)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_shuttingDown || _disposed) return;
            SyncClickThroughModifiersNow();
        });
    }

    private void OnPinClickThroughModifierSyncRequested(object? sender, EventArgs args)
    {
        if (_shuttingDown || _disposed) return;
        SyncClickThroughModifiersNow();
    }

    private void SyncClickThroughModifiersNow()
    {
        if (!HasAnyClickThrough)
        {
            StopClickThroughMonitor(forceLockPins: true);
            return;
        }
        // 在 UI 线程统一重读物理键态并同步刷新 monitor._lastUnlocked 与状态机，保持单一事实源。
        var keys = _clickThroughMonitor is { } monitor
            ? monitor.SyncNow()
            : ClickThroughModifierMonitor.ReadCurrentModifiers();
        ApplyModifierSnapshot(keys);
    }

    private void ApplyModifierSnapshot(PinModifierKeys keys)
    {
        var transition = _clickThroughUnlockState.UpdateModifiers(keys);
        ApplyTemporaryUnlockToPins(transition.IsTemporarilyUnlocked);
    }

    private void ApplyTemporaryUnlockToPins(bool unlocked)
    {
        foreach (var pin in _openPins.ToArray())
        {
            pin.SetTemporaryClickThroughUnlock(pin.IsClickThrough && unlocked);
        }
    }

    private void StopClickThroughMonitor(bool forceLockPins)
    {
        if (_clickThroughMonitor is { } monitor)
        {
            _clickThroughMonitor = null;
            monitor.TemporaryUnlockChanged -= OnTemporaryUnlockChanged;
            monitor.Dispose();
        }
        _clickThroughUnlockState.ForceLock();
        if (forceLockPins)
        {
            foreach (var pin in _openPins.ToArray())
            {
                pin.SetTemporaryClickThroughUnlock(false);
            }
        }
    }

    private void AttachPin(PinWindow pin)
    {
        _openPins.Add(pin);
        if (_currentPalette is { } palette)
        {
            pin.ApplyTheme(palette);
        }
        pin.StateChanged += OnPinStateChanged;
        pin.ClickThroughModifierSyncRequested += OnPinClickThroughModifierSyncRequested;
        pin.WhenClosed(() => OnPinClosed(pin));
    }

    private void OnPinStateChanged(object? sender, EventArgs args)
    {
        if (_shuttingDown || _disposed || sender is not PinWindow pin) return;
        RefreshClickThroughMonitor();
        SyncOpenEntryInManifest(pin);
        ScheduleManifestSave();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPinClosed(PinWindow pin)
    {
        pin.StateChanged -= OnPinStateChanged;
        pin.ClickThroughModifierSyncRequested -= OnPinClickThroughModifierSyncRequested;
        _openPins.Remove(pin);
        RefreshClickThroughMonitor();
        if (_shuttingDown || _disposed)
        {
            MemoryTrim.Schedule();
            return;
        }
        var closedEntry = CreateManifestEntry(pin) with { ClosedAtUtc = DateTimeOffset.UtcNow, IsClickThrough = false };
        _manifest = PinPersistence.RecordClosedPin(_manifest, closedEntry);
        ScheduleManifestSave();
        StateChanged?.Invoke(this, EventArgs.Empty);
        MemoryTrim.Schedule();
    }

    private void SyncOpenEntryInManifest(PinWindow pin)
    {
        var updated = CreateManifestEntry(pin);
        var list = _manifest.OpenPins.ToList();
        var index = list.FindIndex(entry => entry.Id == updated.Id);
        if (index >= 0) list[index] = updated;
        else list.Add(updated);
        _manifest = _manifest with { OpenPins = list.ToArray() };
    }

    private void RebuildOpenPinsSnapshot()
    {
        var openEntries = _openPins.Select(CreateManifestEntry).ToArray();
        _manifest = _manifest with { OpenPins = openEntries };
    }

    private static PersistedPinEntry CreateManifestEntry(PinWindow pin)
    {
        var hasRendered = pin.HasRenderedVariant;
        return pin.ToPersistedEntry(
            pin.IsEditableImage ? PinPersistence.BaseImageFileName(pin.PinId) : null,
            pin.IsEditableImage && hasRendered ? PinPersistence.RenderedImageFileName(pin.PinId) : null);
    }

    private static bool ShouldPersistRenderedImage(PinWindow pin, byte[]? renderedPng) =>
        pin.IsEditableImage && renderedPng is { Length: > 0 } && pin.HasRenderedVariant;

    private void ScheduleManifestSave()
    {
        if (_shuttingDown || _disposed) return;
        _manifestDirty = true;
        _saveDebouncer.Restart();
    }

    private void FlushPendingManifestAsync()
    {
        if (_shuttingDown || _disposed || !_manifestDirty) return;
        _manifestDirty = false;
        var snapshot = _manifest;
        EnqueueDiskWrite(() => PinPersistence.SaveAtomic(_pinsDirectory, snapshot));
    }

    private void EnqueueDiskWrite(Action writeAction)
    {
        lock (_writeLock)
        {
            _writeQueue = _writeQueue.ContinueWith(_ =>
            {
                try { writeAction(); }
                catch (Exception error) { Log.Error("写入贴图持久化文件失败", error); }
            }, TaskScheduler.Default);
        }
    }

    private List<(PersistedPinEntry Entry, byte[]? BasePng, byte[]? RenderedPng)> ReadEntryImages(IReadOnlyList<PersistedPinEntry> entries)
    {
        var result = new List<(PersistedPinEntry, byte[]?, byte[]?)>(entries.Count);
        foreach (var entry in entries)
        {
            var (basePng, renderedPng) = ReadSingleEntryImages(entry);
            result.Add((entry, basePng, renderedPng));
        }
        return result;
    }

    private (byte[]? BasePng, byte[]? RenderedPng) ReadSingleEntryImages(PersistedPinEntry entry)
    {
        if (entry.Kind != PinContentKind.Image) return (null, null);
        var baseName = PinPersistence.SanitizeFileName(entry.ImageFile);
        if (baseName is null) return (null, null);
        var basePath = Path.Combine(_pinsDirectory, baseName);
        if (!File.Exists(basePath)) return (null, null);
        byte[]? baseBytes = null;
        try { baseBytes = File.ReadAllBytes(basePath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (null, null); }

        byte[]? renderedBytes = null;
        if (PinPersistence.SanitizeFileName(entry.RenderedImageFile) is { } renderedName)
        {
            var renderedPath = Path.Combine(_pinsDirectory, renderedName);
            if (File.Exists(renderedPath))
            {
                try { renderedBytes = File.ReadAllBytes(renderedPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { renderedBytes = null; }
            }
        }
        return (baseBytes, renderedBytes);
    }
}
