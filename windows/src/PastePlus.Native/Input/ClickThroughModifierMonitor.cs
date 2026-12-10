using PastePlus.Core.Presentation;
using Windows.Win32;

namespace PastePlus.Native.Input;

/// <summary>
/// 按需启停的贴图穿透临时解锁修饰键监听器：
/// 采用轻量 <c>GetAsyncKeyState</c> 定时轮询（35ms），而非全局低级键盘钩子（<c>WH_KEYBOARD_LL</c>），
/// 避免阻塞系统输入、规避跨管理员权限窗口（UIPI）及锁屏/UAC 丢弹起导致的“卡解锁”问题，且 100% Native AOT 友好。
/// 仅在存在至少 1 张穿透贴图时由 <c>PinBoardManager</c> 启动，归零或释放时立即销毁计时器。
/// </summary>
public sealed class ClickThroughModifierMonitor : IDisposable
{
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(35);

    private readonly object _gate = new();
    private Timer? _timer;
    private bool _running;
    private bool _lastUnlocked;
    private bool _disposed;

    public event EventHandler<bool>? TemporaryUnlockChanged;

    public bool IsRunning
    {
        get
        {
            lock (_gate) return _running;
        }
    }

    /// <summary>即时读取物理键盘上的左/右 Ctrl、Alt、Shift、Win 状态。</summary>
    public static PinModifierKeys ReadCurrentModifiers() => new(
        Ctrl: IsKeyDown(VkLControl) || IsKeyDown(VkRControl),
        Alt: IsKeyDown(VkLMenu) || IsKeyDown(VkRMenu),
        Shift: IsKeyDown(VkLShift) || IsKeyDown(VkRShift),
        Win: IsKeyDown(VkLWin) || IsKeyDown(VkRWin));

    /// <summary>同步读取当前物理修饰键并刷新内部上次解锁状态，保证轮询器与上层状态机单一事实源一致。</summary>
    public PinModifierKeys SyncNow()
    {
        var keys = ReadCurrentModifiers();
        lock (_gate)
        {
            if (_running && !_disposed)
            {
                _lastUnlocked = keys.IsTemporaryUnlockHeld;
            }
        }
        return keys;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _running) return;
            _running = true;
            _lastUnlocked = ReadCurrentModifiers().IsTemporaryUnlockHeld;
            _timer = new Timer(OnPollTick, null, PollInterval, PollInterval);
        }
    }

    public void Stop()
    {
        Timer? toDispose;
        lock (_gate)
        {
            _running = false;
            _lastUnlocked = false;
            toDispose = _timer;
            _timer = null;
        }
        toDispose?.Dispose();
    }

    public void Dispose()
    {
        Timer? toDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
            _lastUnlocked = false;
            toDispose = _timer;
            _timer = null;
        }
        toDispose?.Dispose();
    }

    private void OnPollTick(object? _)
    {
        if (!Monitor.TryEnter(_gate)) return;
        bool? notifyValue = null;
        try
        {
            if (!_running || _disposed) return;
            var unlocked = ReadCurrentModifiers().IsTemporaryUnlockHeld;
            if (unlocked != _lastUnlocked)
            {
                _lastUnlocked = unlocked;
                notifyValue = unlocked;
            }
        }
        finally
        {
            Monitor.Exit(_gate);
        }

        if (notifyValue is { } next)
        {
            TemporaryUnlockChanged?.Invoke(this, next);
        }
    }

    private static bool IsKeyDown(int virtualKey) =>
        (PInvoke.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
}
