namespace PastePlus.Core.Presentation;

// 历史面板、晾衣架、托盘和收藏夹气泡共用的根级按键判断。它们在 PreviewKeyDown 里拦键，先于焦点控件，
// 所以要在这里决定哪些键必须让给按钮或输入法。

public enum PanelFocusArea
{
    /// <summary>卡片区、列表或没有焦点。</summary>
    Content,
    /// <summary>搜索框。</summary>
    Search,
    /// <summary>其他输入框（托盘的新增待办）。</summary>
    TextInput,
    /// <summary>键盘焦点停在某个按钮上。</summary>
    Control,
}

public enum PanelKeyRoute
{
    /// <summary>根级不处理也不标记，交给焦点控件或输入法。</summary>
    Yield,
    /// <summary>照常走面板快捷键。</summary>
    Panel,
    /// <summary>把键盘焦点移到按钮区。</summary>
    EnterControls,
    /// <summary>从按钮区回到搜索框（晾衣架回到卡片区）。</summary>
    LeaveControls,
    /// <summary>焦点在按钮上按了方向键：先回到内容区再移动选中项，避免回车触发的和看到的选中项不一致。</summary>
    LeaveThenPanel,
}

public static class PanelKeyPolicy
{
    /// <summary>VK_PROCESSKEY：这个按键正在被输入法处理。</summary>
    public const int ImeProcessKey = 229;

    private const int Tab = 0x09, Enter = 0x0D, Escape = 0x1B, Space = 0x20;
    private const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28;
    private const int F6 = 0x75;

    public static PanelKeyRoute Route(int virtualKey, PanelFocusArea focus, bool composing, bool control = false, bool alt = false)
    {
        // 组词期间一个键都不拦。
        if (composing || virtualKey == ImeProcessKey) return PanelKeyRoute.Yield;
        var plain = !control && !alt;
        // F6 是 Windows 上在窗口各区域间移动的习惯键；Tab 已经用来切换标签页。
        if (virtualKey == F6 && plain) return focus == PanelFocusArea.Control ? PanelKeyRoute.LeaveControls : PanelKeyRoute.EnterControls;
        return focus switch
        {
            PanelFocusArea.Control => virtualKey switch
            {
                Enter or Space when plain => PanelKeyRoute.Yield,
                Tab when !control => PanelKeyRoute.Yield,
                Escape => PanelKeyRoute.LeaveControls,
                Left or Up or Right or Down when plain => PanelKeyRoute.LeaveThenPanel,
                _ => PanelKeyRoute.Panel,
            },
            PanelFocusArea.TextInput when virtualKey == Enter => PanelKeyRoute.Yield,
            _ => PanelKeyRoute.Panel,
        };
    }
}
