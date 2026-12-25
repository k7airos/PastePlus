namespace PastePlus.Core.Presentation;

public enum UtilitiesPanelAction { Show, Hide, SwitchTab }

public enum UtilitiesDeactivateDecision
{
    KeepOpen,
    WaitForMouseRelease,
    Hide,
}

/// <summary>待办与二维码窗口（全应用只有一个）的开关与自动隐藏。</summary>
public static class UtilitiesPanelPolicy
{
    /// <summary>快捷键、托盘或面板按钮再次打开时做什么。</summary>
    /// <param name="toggle">快捷键是开关：同一页再按一次收起；从记录新建待办等动作只会打开。</param>
    public static UtilitiesPanelAction Resolve(bool visible, bool currentQr, bool requestedQr, bool toggle)
    {
        if (!visible) return UtilitiesPanelAction.Show;
        if (currentQr != requestedQr) return UtilitiesPanelAction.SwitchTab;
        return toggle ? UtilitiesPanelAction.Hide : UtilitiesPanelAction.Show;
    }

    /// <summary>窗口失去焦点时要不要隐藏。钉住、有子弹窗或文件对话框、正在拖拽时保持打开。</summary>
    public static bool ShouldHideOnDeactivate(bool autoHide, bool pinned, bool popupOpen, bool dialogOpen, bool dragging) =>
        autoHide && !pinned && !popupOpen && !dialogOpen && !dragging;
}

/// <summary>
/// 待办与二维码窗口失焦时的外部拖入保护状态机：
/// 用户在外部应用按下鼠标左键准备把内容拖入本窗口时，系统会立即派发失焦事件；
/// 若左键仍按着，先进入短暂等待直到左键松开：等待期间只要触发了本窗口拖入或指针悬停在本窗口内就保持打开，
/// 否则松开后按原规则隐藏；窗口关闭、隐藏、重新激活或钉住时立即取消等待，不留常驻轮询。
/// </summary>
public sealed class UtilitiesDeactivateTracker
{
    private bool _waiting;
    private bool _enteredWindow;

    public bool IsWaiting => _waiting;

    public bool EnteredWindow => _enteredWindow;

    public UtilitiesDeactivateDecision OnDeactivated(
        bool autoHide,
        bool pinned,
        bool popupOpen,
        bool dialogOpen,
        bool dragging,
        bool leftMouseButtonDown)
    {
        if (!UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide, pinned, popupOpen, dialogOpen, dragging))
        {
            Cancel();
            return UtilitiesDeactivateDecision.KeepOpen;
        }

        if (leftMouseButtonDown)
        {
            _waiting = true;
            _enteredWindow = false;
            return UtilitiesDeactivateDecision.WaitForMouseRelease;
        }

        Cancel();
        return UtilitiesDeactivateDecision.Hide;
    }

    /// <summary>等待期间收到本窗口的 DragEnter / DragOver / Drop 事件时锁存已拖入标记。</summary>
    public void NoteDragEntered()
    {
        if (_waiting)
        {
            _enteredWindow = true;
        }
    }

    /// <summary>窗口关闭、隐藏、重新激活或被用户钉住时立即取消等待。</summary>
    public void Cancel()
    {
        _waiting = false;
        _enteredWindow = false;
    }

    public UtilitiesDeactivateDecision OnPoll(
        bool leftMouseButtonDown,
        bool cursorInsideWindow,
        bool autoHide,
        bool pinned,
        bool popupOpen,
        bool dialogOpen,
        bool dragging,
        bool windowVisible = true,
        bool windowActive = false)
    {
        if (!_waiting)
        {
            return UtilitiesDeactivateDecision.KeepOpen;
        }

        if (!windowVisible || windowActive || !autoHide || pinned)
        {
            Cancel();
            return UtilitiesDeactivateDecision.KeepOpen;
        }

        if (dragging || cursorInsideWindow)
        {
            _enteredWindow = true;
        }

        if (leftMouseButtonDown)
        {
            return UtilitiesDeactivateDecision.WaitForMouseRelease;
        }

        var entered = _enteredWindow;
        Cancel();
        if (entered)
        {
            return UtilitiesDeactivateDecision.KeepOpen;
        }

        return UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide, pinned, popupOpen, dialogOpen, dragging)
            ? UtilitiesDeactivateDecision.Hide
            : UtilitiesDeactivateDecision.KeepOpen;
    }
}

/// <summary>单选分组（主题形态卡、配色芯片、拼图版式、风格标签、色板）内的方向键移动计算。</summary>
public static class SelectionGroupNavigation
{
    public static int Move(int current, int count, int columns, int horizontalDelta, int verticalDelta)
    {
        if (count <= 0) return -1;
        var index = current >= 0 && current < count ? current : 0;
        if (horizontalDelta != 0)
        {
            var step = horizontalDelta > 0 ? 1 : -1;
            return (index + step + count) % count;
        }

        if (verticalDelta != 0)
        {
            var cols = Math.Max(1, columns);
            if (count <= cols)
            {
                var step = verticalDelta > 0 ? 1 : -1;
                return (index + step + count) % count;
            }

            var rowCount = (count + cols - 1) / cols;
            var row = index / cols;
            var col = index % cols;
            if (verticalDelta > 0)
            {
                return row + 1 < rowCount
                    ? Math.Min(count - 1, (row + 1) * cols + col)
                    : Math.Min(count - 1, col);
            }

            if (row > 0)
            {
                return (row - 1) * cols + col;
            }

            var bottom = (rowCount - 1) * cols + col;
            return bottom < count ? bottom : count - 1;
        }

        return index;
    }
}
