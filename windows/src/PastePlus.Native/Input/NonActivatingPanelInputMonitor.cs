using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PastePlus.Native.Input;

/// <summary>非激活面板收到的一条按键事件（已由低级键盘钩子完成同步分流与拦截）。</summary>
public readonly record struct NonActivatingKeyEvent(uint KeyCode, uint Modifiers, NonActivatingKeyDecision Decision);

/// <summary>
/// 非激活历史 / 托盘面板显示期间的轻量输入监听（<c>WH_KEYBOARD_LL</c> + <c>WH_MOUSE_LL</c>）：
/// 面板不抢夺前台焦点时（例如文件管理器正在重命名文件名），让方向键、回车、Esc、Tab 等键盘操作继续生效，
/// 并在用户点击面板外部时通知自动收起。面板激活（例如搜索）或隐藏后立即卸载钩子，平时零常驻开销。
/// </summary>
public sealed unsafe class NonActivatingPanelInputMonitor : IDisposable
{
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyUp = 0x0105;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmRButtonDown = 0x0204;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmXButtonDown = 0x020B;
    private const int ErrorInvalidThreadId = 1444;

    private static volatile NonActivatingPanelInputMonitor? _current;

    private readonly Func<uint, uint, NonActivatingKeyDecision> _classifyKey;
    private readonly Action<NonActivatingKeyEvent> _onKey;
    private readonly Func<int, int, bool> _isInsidePanel;
    private readonly Action<int, int> _onOutsideMouseDown;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly bool[] _swallowedKeys = new bool[256];
    private uint _threadId;
    private volatile bool _stopping;
    private volatile bool _installed;
    private int _disposed;
    private int _errorLogged;

    public NonActivatingPanelInputMonitor(
        Func<uint, uint, NonActivatingKeyDecision> classifyKey,
        Action<NonActivatingKeyEvent> onKey,
        Func<int, int, bool> isInsidePanel,
        Action<int, int> onOutsideMouseDown)
    {
        _classifyKey = classifyKey;
        _onKey = onKey;
        _isInsidePanel = isInsidePanel;
        _onOutsideMouseDown = onOutsideMouseDown;
        _thread = new Thread(Run) { IsBackground = true, Name = "PastePlus PanelInput", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(1));
    }

    public bool IsInstalled => _installed;

    /// <summary>面板切换为激活态并聚焦搜索框后，将触发搜索的首个按键补发给搜索框（兼容中文 IME）。</summary>
    public static void ReplayTypingKey(uint virtualKey, bool shift) => PasteTarget.ReplayKey(virtualKey, shift);

    private void Run()
    {
        Volatile.Write(ref _threadId, PInvoke.GetCurrentThreadId());
        MSG queueInit;
        PInvoke.PeekMessage(&queueInit, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
        _current = this;
        var keyHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, &OnKeyboard, default(HINSTANCE), 0);
        var mouseHook = !keyHook.IsNull
            ? PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, &OnMouse, default(HINSTANCE), 0)
            : default;
        if (keyHook.IsNull || mouseHook.IsNull)
        {
            if (!mouseHook.IsNull) PInvoke.UnhookWindowsHookEx(mouseHook);
            if (!keyHook.IsNull) PInvoke.UnhookWindowsHookEx(keyHook);
            if (ReferenceEquals(_current, this)) _current = null;
            Log.Warn($"非激活面板输入监听安装失败：{Marshal.GetLastPInvokeError()}");
            _ready.Set();
            Volatile.Write(ref _threadId, 0);
            return;
        }

        _installed = true;
        _ready.Set();
        try
        {
            MSG message;
            while (!_stopping && PInvoke.GetMessage(&message, HWND.Null, 0, 0).Value > 0) { }
        }
        finally
        {
            PInvoke.UnhookWindowsHookEx(mouseHook);
            PInvoke.UnhookWindowsHookEx(keyHook);
            if (ReferenceEquals(_current, this)) _current = null;
            Volatile.Write(ref _threadId, 0);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT OnKeyboard(int code, WPARAM message, LPARAM data)
    {
        if (code >= 0 && data.Value != 0 && _current is { } current && !current._stopping)
        {
            var info = (KBDLLHOOKSTRUCT*)data.Value;
            if (info->dwExtraInfo == PasteTarget.SelfInjectedExtraInfo)
            {
                return PInvoke.CallNextHookEx(default, code, message, data);
            }
            var msg = (uint)message.Value;
            var vk = info->vkCode;
            try
            {
                if (msg is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN)
                {
                    var modifiers = CurrentModifiers();
                    var decision = current._classifyKey(vk, modifiers);
                    if (decision != NonActivatingKeyDecision.PassThrough)
                    {
                        if (vk < 256) current._swallowedKeys[vk] = true;
                        current._onKey(new NonActivatingKeyEvent(vk, modifiers, decision));
                        return (LRESULT)1;
                    }
                }
                else if (msg is WmKeyUp or WmSysKeyUp && vk < 256 && current._swallowedKeys[vk])
                {
                    current._swallowedKeys[vk] = false;
                    return (LRESULT)1;
                }
            }
            catch (Exception error)
            {
                if (Interlocked.Exchange(ref current._errorLogged, 1) == 0)
                {
                    ThreadPool.QueueUserWorkItem(static state => Log.Error("非激活面板键盘监听处理失败", state), error, preferLocal: false);
                }
            }
        }
        return PInvoke.CallNextHookEx(default, code, message, data);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT OnMouse(int code, WPARAM message, LPARAM data)
    {
        if (code >= 0 && data.Value != 0 && _current is { } current && !current._stopping)
        {
            var msg = (uint)message.Value;
            if (msg is WmLButtonDown or WmRButtonDown or WmMButtonDown or WmXButtonDown)
            {
                var pt = ((MSLLHOOKSTRUCT*)data.Value)->pt;
                try
                {
                    if (!current._isInsidePanel(pt.X, pt.Y))
                    {
                        current._onOutsideMouseDown(pt.X, pt.Y);
                    }
                }
                catch (Exception error)
                {
                    if (Interlocked.Exchange(ref current._errorLogged, 1) == 0)
                    {
                        ThreadPool.QueueUserWorkItem(static state => Log.Error("非激活面板鼠标监听处理失败", state), error, preferLocal: false);
                    }
                }
            }
        }
        // 绝不吞掉鼠标点击，保证外部应用和面板自身正常接收。
        return PInvoke.CallNextHookEx(default, code, message, data);
    }

    private static uint CurrentModifiers()
    {
        uint modifiers = 0;
        if (Down(0x11)) modifiers |= HotKey.ModControl;
        if (Down(0x12)) modifiers |= HotKey.ModAlt;
        if (Down(0x10)) modifiers |= HotKey.ModShift;
        if (Down(0x5B) || Down(0x5C)) modifiers |= HotKey.ModWin;
        return modifiers;
    }

    private static bool Down(int key) => (PInvoke.GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stopping = true;
        if (ReferenceEquals(_current, this)) _current = null;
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
        if (_thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(2));
        // _ready 不释放：钩子线程启动慢时可能晚于 Dispose 才 Set（见 HANDOFF.md）。
    }
}
