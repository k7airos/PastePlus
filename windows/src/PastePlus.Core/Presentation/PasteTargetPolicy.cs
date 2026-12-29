using PastePlus.Core.Platform;

namespace PastePlus.Core.Presentation;

/// <summary>
/// Windows 粘贴目标解析与前台切回策略（纯逻辑，供跨平台单元测试覆盖）。
/// </summary>
public static class PasteTargetPolicy
{
    /// <summary>切回目标窗口的最长等待时间（对齐 macOS PasteController 的 500ms）。</summary>
    public static readonly TimeSpan SwitchTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>首次切回超过此时间仍未生效时，再用 AttachThreadInput 补切一次。</summary>
    public static readonly TimeSpan RetrySwitchAfter = TimeSpan.FromMilliseconds(120);

    /// <summary>真正发生前台切换后给目标窗口消化 WM_SETFOCUS 的缓冲时间；目标原本就在前台时无需等待。</summary>
    public static readonly TimeSpan PostSwitchSettleDelay = TimeSpan.FromMilliseconds(15);

    /// <summary>
    /// 按优先级确定粘贴目标：当前外部前台窗口 › 后台追踪到的最近外部窗口 ›（可选）面板已记住的目标。
    /// 避免从托盘、滑出动画中或焦点切换瞬间呼出面板时把目标清成空句柄。
    /// </summary>
    public static WindowHandle ResolveTarget(
        WindowHandle foreground,
        WindowHandle lastExternal,
        WindowHandle existing = default,
        bool preserveExisting = false)
    {
        if (!foreground.IsEmpty) return foreground;
        if (!lastExternal.IsEmpty) return lastExternal;
        return preserveExisting ? existing : default;
    }

    /// <summary>
    /// 判断壳窗口是否应被忽略：桌面上正在重命名文件（焦点在 Edit 输入框）时保留为有效粘贴目标，
    /// 其余桌面与任务栏窗口继续按 <see cref="ClotheslineDropPolicy.IsShell"/> 过滤。
    /// </summary>
    public static bool ShouldIgnoreShellWindow(string windowClass, bool hasFocusedEditControl)
    {
        if (hasFocusedEditControl && windowClass is "Progman" or "WorkerW")
        {
            return false;
        }
        return ClotheslineDropPolicy.IsShell(windowClass);
    }

    /// <summary>判断控件类名是否为经典 Win32 / 常见文件管理器的行内编辑输入框。</summary>
    public static bool IsFocusedEditClassName(string? className)
    {
        if (string.IsNullOrEmpty(className)) return false;
        return className.Equals("Edit", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("TInplaceEdit", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("DirectUIEdit", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 判断目标窗口是否已经处于前台：允许目标进程把激活转发到同一窗口树下的归属弹窗或子对话框，
    /// 避免精确比对单个 HWND 导致误判超时。
    /// </summary>
    public static bool IsTargetWindowActive(
        nint currentForeground,
        nint targetWindow,
        nint currentRootOwner,
        nint targetRootOwner,
        uint currentPid,
        uint targetPid,
        bool isTargetMinimized)
    {
        if (targetWindow == 0 || currentForeground == 0) return false;
        if (currentForeground == targetWindow) return true;
        if (isTargetMinimized) return false;
        if (currentPid == 0 || currentPid != targetPid) return false;

        if (currentRootOwner != 0 && (currentRootOwner == targetWindow
            || (targetRootOwner != 0 && currentRootOwner == targetRootOwner)))
        {
            return true;
        }
        return targetRootOwner != 0 && targetRootOwner == currentForeground;
    }
}
