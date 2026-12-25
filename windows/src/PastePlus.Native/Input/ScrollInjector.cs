using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PastePlus.Native.Input;

/// <summary>
/// 长截图自动滚动的原生输入注入与用户操作中断监听（100% Native AOT，无反射）。
/// <para>
/// 1. 使用 <c>SendInput(MOUSEEVENTF_WHEEL)</c> 注入带独特 <c>dwExtraInfo</c> 标记的垂直滚轮事件；
/// 2. 开始时仅在必要时将光标移入目标选区中心，确保滚轮事件准确落到目标可滚动区域；
/// 3. 通过专用线程上的低级鼠标/键盘钩子检测真实用户输入（鼠标明显位移、点击选区外/非 HUD 区域、手动滚轮、键盘按键），
///    自动忽略自身合成的滚轮事件，并在停止或释放时确定性卸载钩子与结束后台线程，绝不残留。
/// </para>
/// </summary>
public sealed unsafe class ScrollInjector : IDisposable
{
    /// <summary>本机合成滚轮事件的独特 dwExtraInfo 标记（ASCII "PPAUTOSC"）。</summary>
    public static readonly nuint SyntheticExtraInfo = unchecked((nuint)0x5050_4155_544F_5343UL);

    private const int ErrorInvalidThreadId = 1444;
    private static readonly TimeSpan MouseMoveSettleGrace = TimeSpan.FromMilliseconds(120);

    private static volatile InputGuard? _activeGuard;
    private readonly Lock _gate = new();
    private InputGuard? _guard;
    private int _disposed;

    /// <summary>将光标定位到指定物理像素坐标。</summary>
    public static bool MoveCursorTo(int x, int y) => PInvoke.SetCursorPos(x, y);

    /// <summary>当前光标位置（物理像素）。</summary>
    public static (int X, int Y) CursorPosition()
    {
        PInvoke.GetCursorPos(out var pt);
        return (pt.X, pt.Y);
    }

    /// <summary>向当前光标所在可滚动区域注入一次受控向下滚轮事件。</summary>
    /// <param name="wheelDeltaMagnitude">正值滚轮幅值（如 120 / 240 / 360），内部取负向下滚动。</param>
    public static bool ScrollDown(int wheelDeltaMagnitude)
    {
        var delta = -Math.Abs(wheelDeltaMagnitude);
        if (delta == 0) return false;
        Span<INPUT> inputs =
        [
            new INPUT
            {
                type = INPUT_TYPE.INPUT_MOUSE,
                Anonymous = new INPUT._Anonymous_e__Union
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)delta),
                        dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL,
                        dwExtraInfo = SyntheticExtraInfo,
                    },
                },
            },
        ];
        return PInvoke.SendInput(inputs, sizeof(INPUT)) == 1;
    }

    /// <summary>
    /// 启动用户输入中断监听，并按需把光标定位到选区内部目标点（若光标原本在选区外或停在 HUD 按钮上）。
    /// </summary>
    public void StartSession(
        CaptureRegion region,
        nint hudWindowHandle,
        double scale,
        Action onUserInterruption)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        StopMonitoring();

        var hudRect = TryGetWindowRect(hudWindowHandle);
        var (curX, curY) = CursorPosition();
        var insideRegion = curX >= region.X && curX < region.X + region.Width
            && curY >= region.Y && curY < region.Y + region.Height;
        var overHud = hudRect is { } h
            && curX >= h.Left && curX <= h.Right && curY >= h.Top && curY <= h.Bottom;

        int anchorX, anchorY;
        if (!insideRegion || overHud)
        {
            var target = ScrollingAutoScrollPolicy.SafeTargetPoint(
                region.X, region.Y, region.Width, region.Height, hudRect);
            MoveCursorTo(target.X, target.Y);
            (anchorX, anchorY) = target;
        }
        else
        {
            (anchorX, anchorY) = (curX, curY);
        }

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _guard = new InputGuard(anchorX, anchorY, scale, hudWindowHandle, onUserInterruption);
        }
    }

    /// <summary>立即停止输入监听并卸载钩子。可安全重复调用。</summary>
    public void StopMonitoring()
    {
        InputGuard? guard;
        lock (_gate)
        {
            guard = _guard;
            _guard = null;
        }
        guard?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        StopMonitoring();
    }

    internal static (int Left, int Top, int Right, int Bottom)? TryGetWindowRect(nint hwnd)
    {
        if (hwnd == 0) return null;
        return PInvoke.GetWindowRect((HWND)(void*)hwnd, out var rect)
            ? (rect.left, rect.top, rect.right, rect.bottom)
            : null;
    }

    /// <summary>单次自动滚动运行期间的轻量低级输入钩子守卫，与 InputMonitor 相同的专用线程消息泵模式。</summary>
    private sealed class InputGuard : IDisposable
    {
        private readonly int _anchorX;
        private readonly int _anchorY;
        private readonly double _scale;
        private readonly nint _hudHwnd;
        private readonly long _startedAt;
        private readonly Action _onUserInterruption;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new();
        private uint _threadId;
        private volatile bool _stopping;
        private int _interrupted;
        private int _disposed;
        private int _hookErrorLogged;

        public InputGuard(int anchorX, int anchorY, double scale, nint hudHwnd, Action onUserInterruption)
        {
            _anchorX = anchorX;
            _anchorY = anchorY;
            _scale = Math.Max(scale, 0.5);
            _hudHwnd = hudHwnd;
            _startedAt = Stopwatch.GetTimestamp();
            _onUserInterruption = onUserInterruption;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "PastePlus 自动滚动输入守卫",
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
            _ready.Wait(TimeSpan.FromSeconds(2));
        }

        private void Run()
        {
            Volatile.Write(ref _threadId, PInvoke.GetCurrentThreadId());
            MSG queueInit;
            PInvoke.PeekMessage(&queueInit, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
            _activeGuard = this;
            var mouse = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, &OnMouse, default(HINSTANCE), 0);
            var keyboard = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, &OnKeyboard, default(HINSTANCE), 0);
            if (mouse.IsNull || keyboard.IsNull)
                Log.Warn($"自动滚动输入守卫钩子安装失败：{Marshal.GetLastPInvokeError()}");
            _ready.Set();
            try
            {
                if (!_stopping)
                {
                    MSG message;
                    while (!_stopping && PInvoke.GetMessage(&message, HWND.Null, 0, 0).Value > 0) { }
                }
            }
            finally
            {
                if (!mouse.IsNull) PInvoke.UnhookWindowsHookEx(mouse);
                if (!keyboard.IsNull) PInvoke.UnhookWindowsHookEx(keyboard);
                if (ReferenceEquals(_activeGuard, this)) _activeGuard = null;
                Volatile.Write(ref _threadId, 0);
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static LRESULT OnMouse(int code, WPARAM message, LPARAM data)
        {
            if (code >= 0 && data.Value != 0 && _activeGuard is { } guard && !guard._stopping)
            {
                try { guard.HandleMouse((uint)message.Value, (MSLLHOOKSTRUCT*)data.Value); }
                catch (Exception error) { ReportHookError(guard, "自动滚动鼠标监听失败", error); }
            }
            return PInvoke.CallNextHookEx(default, code, message, data);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static LRESULT OnKeyboard(int code, WPARAM message, LPARAM data)
        {
            if (code >= 0 && data.Value != 0 && _activeGuard is { } guard && !guard._stopping)
            {
                try { guard.HandleKey((uint)message.Value, (KBDLLHOOKSTRUCT*)data.Value); }
                catch (Exception error) { ReportHookError(guard, "自动滚动键盘监听失败", error); }
            }
            return PInvoke.CallNextHookEx(default, code, message, data);
        }

        private static void ReportHookError(InputGuard guard, string message, Exception error)
        {
            if (Interlocked.Exchange(ref guard._hookErrorLogged, 1) == 0)
                ThreadPool.QueueUserWorkItem(static s => Log.Error(s.Message, s.Error), (Message: message, Error: error), preferLocal: false);
        }

        private void HandleMouse(uint message, MSLLHOOKSTRUCT* info)
        {
            // 忽略本机自动滚动注入的合成事件。
            if (info->dwExtraInfo == SyntheticExtraInfo) return;

            switch (message)
            {
                case 0x0200: // WM_MOUSEMOVE
                    if (Stopwatch.GetElapsedTime(_startedAt) < MouseMoveSettleGrace) return;
                    if (ScrollingAutoScrollPolicy.ExceedsMoveThreshold(
                        info->pt.X - _anchorX,
                        info->pt.Y - _anchorY,
                        _scale))
                    {
                        TriggerInterruption();
                    }
                    break;

                case 0x0201: // WM_LBUTTONDOWN
                case 0x0204: // WM_RBUTTONDOWN
                case 0x0207: // WM_MBUTTONDOWN
                case 0x020B: // WM_XBUTTONDOWN
                    if (TryGetWindowRect(_hudHwnd) is { } hud
                        && info->pt.X >= hud.Left && info->pt.X <= hud.Right
                        && info->pt.Y >= hud.Top && info->pt.Y <= hud.Bottom)
                    {
                        // 点击 HUD 自身（暂停/完成/取消按钮）由按钮事件直接处理，不与外部中断抢占。
                        return;
                    }
                    TriggerInterruption();
                    break;

                case 0x020A: // WM_MOUSEWHEEL
                case 0x020E: // WM_MOUSEHWHEEL
                    TriggerInterruption();
                    break;
            }
        }

        private void HandleKey(uint message, KBDLLHOOKSTRUCT* info)
        {
            if (message is not (0x0100 or 0x0104)) return; // WM_KEYDOWN / WM_SYSKEYDOWN
            if (info->dwExtraInfo == SyntheticExtraInfo) return;
            TriggerInterruption();
        }

        private void TriggerInterruption()
        {
            if (Interlocked.Exchange(ref _interrupted, 1) != 0) return;
            // 绝不在低级钩子回调内阻塞；交由线程池通知界面线程暂停并卸载钩子。
            ThreadPool.QueueUserWorkItem(static callback => callback(), _onUserInterruption, preferLocal: false);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stopping = true;
            var threadId = Volatile.Read(ref _threadId);
            if (threadId != 0)
            {
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    if (PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, 0, 0)) break;
                    if (Marshal.GetLastPInvokeError() != ErrorInvalidThreadId) break;
                    Thread.Sleep(5);
                }
            }
            if (_thread.IsAlive && Thread.CurrentThread != _thread)
                _thread.Join(TimeSpan.FromSeconds(2));
            if (!_thread.IsAlive)
                Volatile.Write(ref _threadId, 0);
        }
    }
}
