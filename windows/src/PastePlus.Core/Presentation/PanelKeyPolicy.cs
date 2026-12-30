using PastePlus.Core.Settings;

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

/// <summary>非激活（WS_EX_NOACTIVATE）面板显示期间，低级键盘钩子对单个按键的分流决策。</summary>
public enum NonActivatingKeyDecision
{
    /// <summary>放行给系统或其他应用（例如 Win+V、Alt+Tab、全局热键）。</summary>
    PassThrough,
    /// <summary>拦截并直接在面板内执行，不抢夺目标窗口前台焦点。</summary>
    HandleInPanel,
    /// <summary>拦截、激活面板并聚焦搜索框（Ctrl+F）。</summary>
    ActivateAndFocusSearch,
    /// <summary>拦截、激活面板后再交给面板处理（例如 F6、Ctrl+G 等需要面板聚焦的交互）。</summary>
    ActivateAndHandle,
    /// <summary>拦截、激活面板、聚焦搜索框并把按键补发进搜索框（卡片栏 / 托盘直接打字搜索）。</summary>
    ActivateAndReplayToSearch,
}

public static class PanelKeyPolicy
{
    /// <summary>VK_PROCESSKEY：这个按键正在被输入法处理。</summary>
    public const int ImeProcessKey = 229;

    private const int Backspace = 0x08, Tab = 0x09, Enter = 0x0D, Escape = 0x1B, Space = 0x20;
    private const int PageUp = 0x21, PageDown = 0x22;
    private const int Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Delete = 0x2E;
    private const int Number0 = 0x30, Number1 = 0x31, Number7 = 0x37, Number9 = 0x39;
    private const int KeyC = 0x43, KeyF = 0x46, KeyG = 0x47, KeyN = 0x4E, KeyY = 0x59;
    private const int Numpad0 = 0x60, Numpad1 = 0x61, Numpad9 = 0x69;
    private const int NumpadAdd = 0x6B, NumpadSubtract = 0x6D;
    private const int OemPlus = 0xBB, OemMinus = 0xBD;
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

    /// <summary>判断某虚拟键码是否为直接触发搜索的可打印输入键（字母、数字、小键盘与标点）。</summary>
    public static bool IsPrintableSearchKey(uint keyCode) =>
        keyCode is (>= 0x30 and <= 0x39)
            or (>= 0x41 and <= 0x5A)
            or (>= 0x60 and <= 0x6F)
            or (>= 0xBA and <= 0xC0)
            or (>= 0xDB and <= 0xDF)
            or 0xE2;

    /// <summary>
    /// 面板处于非激活展示态时决定如何处理按键：导航、粘贴、切页、关闭和面板快捷键都不抢焦点；
    /// 只有明确搜索、打字或打开输入浮层时才激活面板。
    /// </summary>
    public static NonActivatingKeyDecision ClassifyNonActivatingKey(
        uint keyCode,
        uint modifiers,
        bool autoActivateOnTyping,
        HotKey historyHotKey,
        HotKey todoHotKey = default,
        HotKey favoriteHotKey = default,
        HotKey pinHotKey = default,
        HotKey copyHotKey = default,
        bool hasSearchText = false,
        bool supportsSpaceShortcut = false,
        bool supportsTodoShortcut = false,
        bool supportsDeleteShortcut = false,
        bool isPreviewOpen = false,
        bool hasPreviewSelection = false,
        bool supportsPreviewToggle = false,
        bool isDeviceBarChoosing = false,
        int deviceBarNumberedCount = 0,
        bool supportsDeviceBarShortcut = false)
    {
        // 绝不拦截修饰键本身、带 Win 键的系统组合键，或呼出/切换面板的全局热键。
        if (IsModifierKey(keyCode) || (modifiers & HotKey.ModWin) != 0)
        {
            return NonActivatingKeyDecision.PassThrough;
        }
        if (historyHotKey.Matches(keyCode, modifiers) || todoHotKey.Matches(keyCode, modifiers))
        {
            return NonActivatingKeyDecision.PassThrough;
        }

        var ctrl = (modifiers & HotKey.ModControl) != 0;
        var alt = (modifiers & HotKey.ModAlt) != 0;
        var shift = (modifiers & HotKey.ModShift) != 0;
        var plain = modifiers == 0;

        // 设备栏正用键盘选设备时，其专属键（方向、回车、Esc、1..N）全部在面板内处理不抢焦点。
        if (isDeviceBarChoosing)
        {
            var deviceAction = DeviceBarKeys.Action(keyCode, modifiers, deviceBarNumberedCount);
            if (deviceAction.Kind != DeviceBarKeyActionKind.Leave)
            {
                return NonActivatingKeyDecision.HandleInPanel;
            }
        }

        // Ctrl+↑ 随时可在有同步设备时呼出设备栏（不抢焦点）。
        if (supportsDeviceBarShortcut && keyCode == Up && ctrl && !alt && !shift)
        {
            return NonActivatingKeyDecision.HandleInPanel;
        }

        // 预览快捷键：Ctrl+Y 切换预览；预览打开时缩放、翻页、Alt+方向键与选区复制都在面板内处理。
        if (supportsPreviewToggle && keyCode == KeyY && ctrl && !alt && !shift)
        {
            return NonActivatingKeyDecision.HandleInPanel;
        }
        if (isPreviewOpen)
        {
            if (keyCode is PageUp or PageDown && plain) return NonActivatingKeyDecision.HandleInPanel;
            if (keyCode is Up or Down && alt && !ctrl && !shift) return NonActivatingKeyDecision.HandleInPanel;
            if (ctrl && !alt && ((keyCode == OemPlus && (!shift || shift))
                || (keyCode is NumpadAdd or OemMinus or NumpadSubtract or Number0 or Numpad0 && !shift)))
            {
                return NonActivatingKeyDecision.HandleInPanel;
            }
            if (hasPreviewSelection && keyCode == KeyC && ctrl && !alt && !shift)
            {
                return NonActivatingKeyDecision.HandleInPanel;
            }
        }

        // 面板内可配置快捷键（收藏、贴图、复制）：带修饰键或在非打字态下可直接不抢焦点触发。
        var allowPanelHotKey = modifiers != 0 || !autoActivateOnTyping;
        if (allowPanelHotKey && (favoriteHotKey.Matches(keyCode, modifiers)
            || pinHotKey.Matches(keyCode, modifiers)
            || copyHotKey.Matches(keyCode, modifiers)))
        {
            return NonActivatingKeyDecision.HandleInPanel;
        }

        if (keyCode == Escape && plain) return NonActivatingKeyDecision.HandleInPanel;
        if (keyCode == Enter && !ctrl && !alt) return NonActivatingKeyDecision.HandleInPanel;
        if (keyCode is Left or Up or Right or Down && plain) return NonActivatingKeyDecision.HandleInPanel;
        if (keyCode == Tab && !ctrl && !alt) return NonActivatingKeyDecision.HandleInPanel;
        if (keyCode == Space && plain && supportsSpaceShortcut) return NonActivatingKeyDecision.HandleInPanel;
        if (keyCode is >= Number1 and <= Number7 && ctrl && !alt && !shift) return NonActivatingKeyDecision.HandleInPanel;
        if (keyCode == KeyN && ctrl && !alt && !shift && supportsTodoShortcut) return NonActivatingKeyDecision.HandleInPanel;
        if (supportsDeleteShortcut && ((keyCode == Delete && shift && !ctrl && !alt)
            || (keyCode == Backspace && ctrl && !alt && !shift && !hasSearchText)))
        {
            return NonActivatingKeyDecision.HandleInPanel;
        }

        if (keyCode == KeyF && ctrl && !alt && !shift) return NonActivatingKeyDecision.ActivateAndFocusSearch;
        if (keyCode == F6 && plain) return NonActivatingKeyDecision.ActivateAndHandle;
        if (keyCode == KeyG && ctrl && !alt && !shift) return NonActivatingKeyDecision.ActivateAndHandle;

        if (autoActivateOnTyping && !ctrl && !alt && IsPrintableSearchKey(keyCode))
        {
            return NonActivatingKeyDecision.ActivateAndReplayToSearch;
        }

        return NonActivatingKeyDecision.PassThrough;
    }

    private static bool IsModifierKey(uint keyCode) => keyCode is
        0x10 or 0x11 or 0x12 or 0x14 // Shift / Ctrl / Alt / CapsLock
        or 0x5B or 0x5C // LWin / RWin
        or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5; // L/R Shift, Ctrl, Alt
}
