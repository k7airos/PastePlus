using System.Diagnostics;
using System.Runtime.CompilerServices;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Platform;
using PastePlus.Core.Presentation;
using PastePlus.Native.Processes;
using PastePlus.Native.Windowing;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PastePlus.Native.Input;

/// <summary>
/// 切回目标窗口并模拟 Ctrl+V。
/// </summary>
/// <remarks>
/// 流程：呼出面板前记下前台窗口 → 用户选中条目 → 若本程序正占前台则先让渡前台再隐藏面板 →
/// 写剪贴板 → 确认前台已切到目标窗口（或同进程归属窗口）→ SendInput 发送 Ctrl+V。
/// 目标进程权限更高（以管理员身份运行）时，系统会静默拦截模拟按键（UIPI），这时只复制不粘贴。
/// </remarks>
public sealed class PasteTarget : IPasteTarget
{
    /// <summary>PastePlus 自身注入键盘事件的标记，便于低级键盘钩子跳过。</summary>
    internal const nuint SelfInjectedExtraInfo = 0x50504C53; // "PPLS"

    /// <summary>当前系统前台窗口是否属于比本进程权限更高的进程（例如管理员窗口）。</summary>
    public static bool IsForegroundElevatedAboveUs()
    {
        var window = PInvoke.GetForegroundWindow();
        if (window.IsNull || ProcessInfo.IsOwnWindow(window)) return false;
        return ProcessInfo.IsElevatedAboveUs(window);
    }

    public WindowHandle CaptureForeground()
    {
        var window = PInvoke.GetForegroundWindow();
        if (window.IsNull || ProcessInfo.IsOwnWindow(window)) return default;
        var className = ClassName(window);
        if (ClotheslineDropPolicy.IsShell(className)
            && PasteTargetPolicy.ShouldIgnoreShellWindow(className, HasFocusedEditControl(window)))
        {
            return default;
        }
        return new WindowHandle(ToNint(window));
    }

    /// <summary>屏幕上这个位置的应用窗口，用来接住拖过去的内容。桌面、任务栏、本应用自己的窗口都不算。</summary>
    public static WindowHandle DropTargetAt(int x, int y)
    {
        var window = TransparentWindow.TopLevelWindowAt(x, y);
        if (window == 0 || ProcessInfo.IsOwnWindow(ToHwnd(window)) || !ClotheslineDropPolicy.TakesPaste(ClassName(ToHwnd(window)))) return default;
        return new WindowHandle(window);
    }

    /// <summary>
    /// 隐藏本应用面板之前调用：若本进程当前正是前台进程，趁仍持有 Windows 前台切换权时先把焦点让渡给目标窗口，
    /// 避免 Hide() 之后系统把前台切给其他 Z 序窗口并拒绝后续裸 SetForegroundWindow。
    /// 若面板原本就是非激活展示态（目标一直在前台），则什么也不做，不惊动目标窗口焦点。
    /// </summary>
    public static void PrepareForegroundTransfer(WindowHandle target)
    {
        if (target.IsEmpty) return;
        var foreground = PInvoke.GetForegroundWindow();
        if (foreground.IsNull || !ProcessInfo.IsOwnWindow(foreground)) return;

        var window = ToHwnd(target.Value);
        if (!PInvoke.IsWindow(window) || PInvoke.IsIconic(window) || ProcessInfo.IsElevatedAboveUs(window)) return;

        PInvoke.GetWindowThreadProcessId(window, out var targetPid);
        if (targetPid != 0) PInvoke.AllowSetForegroundWindow(targetPid);
        PInvoke.SetForegroundWindow(window);
    }

    public async Task<PasteOutcome> PasteIntoAsync(WindowHandle target)
    {
        if (target.IsEmpty)
        {
            Log.Warn("粘贴目标窗口为空，只复制不粘贴");
            return PasteOutcome.CopiedOnly;
        }

        var window = ToHwnd(target.Value);
        if (!PInvoke.IsWindow(window))
        {
            Log.Warn($"粘贴目标窗口已失效（0x{target.Value:X}），只复制不粘贴");
            return PasteOutcome.CopiedOnly;
        }
        if (ProcessInfo.IsElevatedAboveUs(window))
        {
            Log.Info($"目标窗口权限更高（{WindowHelper.DescribeWindow(target.Value)}），只复制不粘贴");
            return PasteOutcome.CopiedOnly;
        }

        PInvoke.GetWindowThreadProcessId(window, out var targetPid);
        var targetRootOwner = RootOwnerOf(window);
        var alreadyForeground = IsTargetActive(window, targetRootOwner, targetPid);

        if (!alreadyForeground)
        {
            TryActivateTarget(window);
            var started = Stopwatch.GetTimestamp();
            var retried = false;
            while (!IsTargetActive(window, targetRootOwner, targetPid))
            {
                var elapsed = Stopwatch.GetElapsedTime(started);
                if (elapsed > PasteTargetPolicy.SwitchTimeout)
                {
                    var actual = PInvoke.GetForegroundWindow();
                    Log.Warn($"切回目标窗口超时（{elapsed.TotalMilliseconds:F0}ms），只复制不粘贴：target={WindowHelper.DescribeWindow(target.Value)}，actual={WindowHelper.DescribeWindow(ToNint(actual))}");
                    return PasteOutcome.CopiedOnly;
                }
                if (!retried && elapsed >= PasteTargetPolicy.RetrySwitchAfter)
                {
                    retried = true;
                    TryActivateTarget(window);
                }
                await Task.Delay(10);
            }
            // 真正发生前台切换时留一点时间让目标窗口完成 WM_SETFOCUS，避免 Ctrl+V 抢在焦点就绪之前到达。
            await Task.Delay(PasteTargetPolicy.PostSwitchSettleDelay);
        }

        SendCtrlV();
        return PasteOutcome.Pasted;
    }

    private static bool IsTargetActive(HWND target, nint targetRootOwner, uint targetPid)
    {
        var current = PInvoke.GetForegroundWindow();
        if (current.IsNull) return false;
        if (current == target) return true;
        if (ProcessInfo.IsOwnWindow(current)) return false;

        PInvoke.GetWindowThreadProcessId(current, out var currentPid);
        var currentRootOwner = RootOwnerOf(current);
        var isMinimized = PInvoke.IsIconic(target);
        return PasteTargetPolicy.IsTargetWindowActive(
            ToNint(current),
            ToNint(target),
            currentRootOwner,
            targetRootOwner,
            currentPid,
            targetPid,
            isMinimized);
    }

    private static void TryActivateTarget(HWND target)
    {
        PInvoke.GetWindowThreadProcessId(target, out var targetPid);
        if (targetPid != 0) PInvoke.AllowSetForegroundWindow(targetPid);
        if (PInvoke.SetForegroundWindow(target) && PInvoke.GetForegroundWindow() == target) return;

        var foreground = PInvoke.GetForegroundWindow();
        var foregroundThread = !foreground.IsNull && !PInvoke.IsHungAppWindow(foreground)
            ? PInvoke.GetWindowThreadProcessId(foreground, out _)
            : 0;
        var currentThread = PInvoke.GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != currentThread
            && PInvoke.AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            PInvoke.BringWindowToTop(target);
            PInvoke.SetForegroundWindow(target);
        }
        finally
        {
            if (attached) PInvoke.AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    private static bool HasFocusedEditControl(HWND window)
    {
        var threadId = PInvoke.GetWindowThreadProcessId(window, out _);
        if (threadId == 0) return false;
        var info = new GUITHREADINFO { cbSize = (uint)Unsafe.SizeOf<GUITHREADINFO>() };
        if (!PInvoke.GetGUIThreadInfo(threadId, ref info) || info.hwndFocus.IsNull) return false;
        return PasteTargetPolicy.IsFocusedEditClassName(ClassName(info.hwndFocus));
    }

    private static nint RootOwnerOf(HWND window)
    {
        var rootOwner = PInvoke.GetAncestor(window, GET_ANCESTOR_FLAGS.GA_ROOTOWNER);
        return rootOwner.IsNull ? ToNint(window) : ToNint(rootOwner);
    }

    private static string ClassName(HWND window)
    {
        Span<char> name = stackalloc char[256];
        var len = PInvoke.GetClassName(window, name);
        return len > 0 ? new string(name[..len]) : "";
    }

    private static void SendCtrlV()
    {
        var inputs = new List<INPUT>();
        // 用户可能还按着 Shift / Alt / Win（例如刚用快捷键操作过），先松开，避免变成 Ctrl+Shift+V 等组合。
        foreach (var key in new[]
        {
            VIRTUAL_KEY.VK_LSHIFT, VIRTUAL_KEY.VK_RSHIFT, VIRTUAL_KEY.VK_SHIFT,
            VIRTUAL_KEY.VK_LMENU, VIRTUAL_KEY.VK_RMENU, VIRTUAL_KEY.VK_MENU,
            VIRTUAL_KEY.VK_LWIN, VIRTUAL_KEY.VK_RWIN,
        })
        {
            if ((PInvoke.GetAsyncKeyState((int)key) & 0x8000) != 0) inputs.Add(Key(key, up: true));
        }
        inputs.Add(Key(VIRTUAL_KEY.VK_CONTROL, up: false));
        inputs.Add(Key(VIRTUAL_KEY.VK_V, up: false));
        inputs.Add(Key(VIRTUAL_KEY.VK_V, up: true));
        inputs.Add(Key(VIRTUAL_KEY.VK_CONTROL, up: true));
        unsafe
        {
            var sent = PInvoke.SendInput([.. inputs], sizeof(INPUT));
            if (sent != inputs.Count)
            {
                Log.Warn($"SendInput 模拟 Ctrl+V 未完整送达（sent={sent}/{inputs.Count}）");
            }
        }
    }

    internal static void ReplayKey(uint virtualKey, bool shift)
    {
        var inputs = new List<INPUT>(4);
        var shiftAlreadyDown = (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_SHIFT) & 0x8000) != 0;
        if (shift && !shiftAlreadyDown) inputs.Add(Key(VIRTUAL_KEY.VK_SHIFT, up: false));
        inputs.Add(Key((VIRTUAL_KEY)virtualKey, up: false));
        inputs.Add(Key((VIRTUAL_KEY)virtualKey, up: true));
        if (shift && !shiftAlreadyDown) inputs.Add(Key(VIRTUAL_KEY.VK_SHIFT, up: true));
        unsafe
        {
            PInvoke.SendInput([.. inputs], sizeof(INPUT));
        }
    }

    private static INPUT Key(VIRTUAL_KEY key, bool up) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            ki = new KEYBDINPUT
            {
                wVk = key,
                dwFlags = up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0,
                dwExtraInfo = SelfInjectedExtraInfo,
            },
        },
    };

    private static unsafe nint ToNint(HWND window) => (nint)window.Value;

    private static unsafe HWND ToHwnd(nint value) => (HWND)(void*)value;
}
