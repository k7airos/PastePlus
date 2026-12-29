using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace PastePlus.Native.Windowing;

/// <summary>WinUI 没有直接提供的几个窗口能力。</summary>
public static unsafe partial class WindowHelper
{
    /// <summary>鼠标当前位置（物理像素）。</summary>
    public static (int X, int Y) CursorPosition()
    {
        PInvoke.GetCursorPos(out var point);
        return (point.X, point.Y);
    }

    /// <summary>窗口所在显示器的缩放比例，例如 150% 返回 1.5。</summary>
    public static double ScaleFor(nint window)
    {
        var dpi = PInvoke.GetDpiForWindow((HWND)(void*)window);
        return (dpi == 0 ? 96u : dpi) / 96.0;
    }

    /// <summary>矩形中心所在显示器当前的 DPI（随系统缩放设置变化）；取不到时按 96。</summary>
    public static uint DpiForRect(int x, int y, int width, int height)
    {
        var monitor = PInvoke.MonitorFromPoint(new System.Drawing.Point(x + width / 2, y + height / 2),
            Windows.Win32.Graphics.Gdi.MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        return PInvoke.GetDpiForMonitor(monitor, Windows.Win32.UI.HiDpi.MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpi, out _).Succeeded ? dpi : 96;
    }

    public static bool IsForeground(nint window) => PInvoke.GetForegroundWindow() == (HWND)(void*)window;

    /// <summary>
    /// 把窗口切到前台，让它接收键盘输入。系统的前台锁有时会拒绝直接切换（例如面板从没被激活过，
    /// 或设置窗口开着时），这时临时把输入队列挂到当前前台窗口的线程上再切。
    /// </summary>
    public static void BringToForeground(nint window)
    {
        var target = (HWND)(void*)window;
        if (PInvoke.SetForegroundWindow(target) && PInvoke.GetForegroundWindow() == target) return;

        var foreground = PInvoke.GetForegroundWindow();
        var foregroundThread = !foreground.IsNull && !PInvoke.IsHungAppWindow(foreground)
            ? PInvoke.GetWindowThreadProcessId(foreground, out _)
            : 0;
        var currentThread = PInvoke.GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != currentThread && PInvoke.AttachThreadInput(currentThread, foregroundThread, true);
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

    /// <summary>系统标题栏跟随窗口内容使用深色或浅色。</summary>
    public static void UseDarkTitleBar(nint window, bool dark)
    {
        var value = dark ? 1 : 0;
        PInvoke.DwmSetWindowAttribute((HWND)(void*)window, DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE, &value, sizeof(int));
    }

    /// <summary>
    /// DWM 隐藏窗口（cloak）：窗口照常显示、激活和渲染，只是不上屏。
    /// 用来盖住 WinUI 窗口显示后的头几帧（还没画出内容、细框还没挪走），画好了再露出来。
    /// </summary>
    public static void SetCloaked(nint window, bool cloaked)
    {
        var value = cloaked ? 1 : 0;
        PInvoke.DwmSetWindowAttribute((HWND)(void*)window, DWMWINDOWATTRIBUTE.DWMWA_CLOAK, &value, sizeof(int));
    }

    /// <summary>Windows 11 上按主题切换窗口 DWM 圆角偏好（true → DWMWCP_ROUND 8epx，false → DWMWCP_DONOTROUND 0epx）；Windows 10 上忽略不报错。</summary>
    public static void SetCornerPreference(nint hwnd, bool rounded)
    {
        var preference = (int)(rounded ? DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND : DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_DONOTROUND);
        PInvoke.DwmSetWindowAttribute((HWND)(void*)hwnd, DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &preference, sizeof(int));
    }

    /// <summary>兼容别名：与 <see cref="SetCornerPreference"/> 等价。</summary>
    public static void SetRoundedCorners(nint window, bool rounded) => SetCornerPreference(window, rounded);

    /// <summary>Windows 11 上让无边框窗口也显示系统圆角；Windows 10 上调用无效果，也不会出错。</summary>
    public static void UseRoundedCorners(nint window) => SetCornerPreference(window, true);

    /// <summary>
    /// Win32 降级隐藏任务栏与 Alt+Tab 入口：加上 WS_EX_TOOLWINDOW 并移除 WS_EX_APPWINDOW。
    /// 用于 AppWindow.IsShownInSwitchers 在旧版 Windows（如 Windows 11 23H2 / 22631）上返回 E_NOTIMPL 时回退。
    /// </summary>
    public static void HideFromSwitchers(nint window)
    {
        if (window == 0) return;
        var hwnd = (HWND)(void*)window;
        var style = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        var next = (style | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) & ~WINDOW_EX_STYLE.WS_EX_APPWINDOW;
        if (next != style)
        {
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)(uint)next);
            PInvoke.SetWindowPos(
                hwnd,
                HWND.Null,
                0,
                0,
                0,
                0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                | SET_WINDOW_POS_FLAGS.SWP_NOZORDER
                | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
        }
    }

    /// <summary>点窗口里的按钮时不激活它，键盘焦点留在用户正在用的应用里。要在窗口第一次显示前调用。</summary>
    public static void PreventActivation(nint window) => SetActivationDisabled(window, disabled: true);

    /// <summary>动态开启或关闭 <c>WS_EX_NOACTIVATE</c>：非激活展示时开启，点击搜索框或打开输入浮层时关闭。</summary>
    public static void SetActivationDisabled(nint window, bool disabled)
    {
        if (window == 0) return;
        var hwnd = (HWND)(void*)window;
        var style = (WINDOW_EX_STYLE)(uint)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        var next = disabled
            ? style | WINDOW_EX_STYLE.WS_EX_NOACTIVATE
            : style & ~WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        if (next == style) return;
        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)(uint)next);
        PInvoke.SetWindowPos(
            hwnd,
            HWND.Null,
            0,
            0,
            0,
            0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE
            | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
            | SET_WINDOW_POS_FLAGS.SWP_NOZORDER
            | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
            | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    /// <summary>窗口句柄是否仍然有效。</summary>
    public static bool IsWindowAlive(nint window) => window != 0 && PInvoke.IsWindow((HWND)(void*)window);

    /// <summary>获取窗口在屏幕上的外框（物理像素）；句柄无效时返回 null。</summary>
    public static (int Left, int Top, int Right, int Bottom)? WindowBounds(nint window)
    {
        if (window == 0) return null;
        var hwnd = (HWND)(void*)window;
        if (!PInvoke.IsWindow(hwnd) || !PInvoke.GetWindowRect(hwnd, out var rect)) return null;
        return (rect.left, rect.top, rect.right, rect.bottom);
    }

    /// <summary>窗口的诊断描述（句柄、类名、进程 ID），用于切回前台失败时的日志排查。</summary>
    public static string DescribeWindow(nint window)
    {
        if (window == 0) return "0x0";
        var hwnd = (HWND)(void*)window;
        if (!PInvoke.IsWindow(hwnd)) return $"0x{window:X}(invalid)";
        Span<char> name = stackalloc char[256];
        var len = PInvoke.GetClassName(hwnd, name);
        var className = len > 0 ? new string(name[..len]) : "?";
        PInvoke.GetWindowThreadProcessId(hwnd, out var pid);
        var iconic = PInvoke.IsIconic(hwnd) ? " iconic" : "";
        return $"0x{window:X}(class={className}, pid={pid}{iconic})";
    }

    /// <summary>移到所有置顶窗口的最上面，不激活它。</summary>
    public static void RaiseTopmost(nint window) => PInvoke.SetWindowPos(
        (HWND)(void*)window, (HWND)(void*)(nint)(-1), 0, 0, 0, 0,
        SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

    /// <summary>
    /// 让窗口的客户区正好盖住 target（屏幕物理像素）：WinUI 去掉边框和标题栏后仍保留一圈细框（WS_DLGFRAME），
    /// 改样式会被它改回来，所以把窗口外扩这一圈，让细框落在 target 外面。返回应传给 AppWindow.MoveAndResize 的矩形。
    /// </summary>
    public static (int X, int Y, int Width, int Height) OuterRectForClient(nint window, int x, int y, int width, int height)
    {
        var hwnd = (HWND)(void*)window;
        PInvoke.GetWindowRect(hwnd, out var outer);
        PInvoke.GetClientRect(hwnd, out var client);
        var origin = new System.Drawing.Point(0, 0);
        PInvoke.ClientToScreen(hwnd, ref origin);
        var left = origin.X - outer.left;
        var top = origin.Y - outer.top;
        var right = outer.right - outer.left - client.right - left;
        var bottom = outer.bottom - outer.top - client.bottom - top;
        return (x - left, y - top, width + left + right, height + top + bottom);
    }

    /// <summary>客户区左上角在屏幕上的物理像素坐标。</summary>
    public static (int X, int Y) ClientOriginOnScreen(nint window)
    {
        var origin = new System.Drawing.Point(0, 0);
        PInvoke.ClientToScreen((HWND)(void*)window, ref origin);
        return (origin.X, origin.Y);
    }

    /// <summary>当前系统前台顶层窗口句柄。</summary>
    public static nint ForegroundWindow() => (nint)PInvoke.GetForegroundWindow().Value;

    /// <summary>物理鼠标左键当前是否处于按下状态（VK_LBUTTON = 0x01）。</summary>
    public static bool IsLeftMouseButtonDown() => (PInvoke.GetAsyncKeyState(0x01) & 0x8000) != 0;

    /// <summary>当前鼠标指针命中的顶层窗口是否为指定窗口（按真实 Z 序排除被上方窗口遮挡的区域）。</summary>
    public static bool IsCursorOverWindow(nint window)
    {
        if (window == 0 || !PInvoke.GetCursorPos(out var point)) return false;
        var hit = PInvoke.WindowFromPoint(point);
        if (hit.IsNull) return false;
        var target = (HWND)(void*)window;
        if (hit == target) return true;
        var root = PInvoke.GetAncestor(hit, GET_ANCESTOR_FLAGS.GA_ROOT);
        return root == target;
    }

    /// <summary>客户区在窗口里的位置和大小（物理像素，相对窗口左上角），用来把 WinUI 留下的细框裁掉。</summary>
    public static (int X, int Y, int Width, int Height) ClientRectInWindow(nint window)
    {
        var hwnd = (HWND)(void*)window;
        PInvoke.GetWindowRect(hwnd, out var outer);
        PInvoke.GetClientRect(hwnd, out var client);
        var origin = new System.Drawing.Point(0, 0);
        PInvoke.ClientToScreen(hwnd, ref origin);
        return (origin.X - outer.left, origin.Y - outer.top, client.right, client.bottom);
    }

    /// <summary>诊断日志用：窗口样式、扩展样式和窗口 / 客户区大小。</summary>
    public static string DescribeStyle(nint window)
    {
        PInvoke.GetWindowRect((HWND)(void*)window, out var outer);
        PInvoke.GetClientRect((HWND)(void*)window, out var client);
        return $"style=0x{(uint)(nint)GetWindowLongPtrW(window, -16):X8} ex=0x{(uint)(nint)GetWindowLongPtrW(window, -20):X8} window={outer.right - outer.left}x{outer.bottom - outer.top} client={client.right}x{client.bottom}";
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(nint window, int index);
}
