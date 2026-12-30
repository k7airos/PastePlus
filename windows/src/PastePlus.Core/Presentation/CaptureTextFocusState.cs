namespace PastePlus.Core.Presentation;

/// <summary>截图文字标注输入框的聚焦动作决策。</summary>
public enum CaptureTextFocusAction
{
    /// <summary>代数过期、已取消或无需操作。</summary>
    None,

    /// <summary>控件尚未完成 Loaded，等待 Loaded 或下一帧再试（不消耗重试次数）。</summary>
    WaitForLoad,

    /// <summary>强制布局并请求聚焦；成功且光标尚未就位时把光标定位到初始末尾。</summary>
    Focus,

    /// <summary>输入框当前已持有焦点；仅在必要时定位一次初始光标。</summary>
    AlreadyFocused,
}

/// <summary>单次聚焦评估返回的指令。</summary>
public readonly record struct CaptureTextFocusStep(
    CaptureTextFocusAction Action,
    bool ShouldPlaceCaret,
    int CaretPosition,
    bool ShouldScheduleFollowUp);

/// <summary>
/// 截图文字标注输入框的聚焦与光标就绪状态机（无 UI 依赖）：
/// - 每次进入/退出文字编辑递增代数，自动作废旧的异步回调；
/// - 处理 WinUI 3 控件从 Collapsed 切到 Visible 时首帧未 Loaded/未 Layout 导致 Focus 返回 false 的延迟重试（有上限）；
/// - 首次聚焦对齐 macOS（新建光标在 0，双击再编辑光标在原文本末尾），用户开始键入或 IME 组词后不再改写光标；
/// - 首次聚焦后仍做一次 post-dispatch 核验，并处理打开编辑的同一次鼠标抬起链路抢走焦点的恢复。
/// </summary>
public sealed class CaptureTextFocusState
{
    public const int DefaultMaxAttempts = 6;

    private readonly int _maxAttempts;
    private int _generation;
    private bool _active;
    private bool _focusedOnce;
    private bool _verifiedAfterDispatch;
    private bool _awaitingPointerRelease;
    private bool _caretPending;
    private int _caretPosition;
    private int _attempts;

    public CaptureTextFocusState(int maxAttempts = DefaultMaxAttempts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        _maxAttempts = maxAttempts;
    }

    /// <summary>当前编辑会话代数；每次开始或取消都会递增。</summary>
    public int Generation => _generation;

    /// <summary>当前是否处于活动的文字编辑聚焦会话中。</summary>
    public bool IsActive => _active;

    /// <summary>当前是否仍待获取焦点或待完成 post-dispatch 核验。</summary>
    public bool IsPending => _active && (!_focusedOnce || !_verifiedAfterDispatch);

    /// <summary>当前会话是否已至少成功拿到过一次焦点。</summary>
    public bool HasFocused => _active && _focusedOnce;

    /// <summary>是否仍在等待打开编辑器的那次鼠标抬起完成。</summary>
    public bool AwaitingPointerRelease => _active && _awaitingPointerRelease;

    /// <summary>是否仍待放置初始光标（用户开始输入或 GotFocus 确认后清除）。</summary>
    public bool CaretPending => _active && _caretPending;

    /// <summary>初始期望的光标位置（新建为 0，二次编辑为原文本末尾）。</summary>
    public int CaretPosition => _caretPosition;

    /// <summary>本轮已执行的 Focus 调用次数。</summary>
    public int Attempts => _attempts;

    /// <summary>开始一次新的文字编辑聚焦会话，返回本轮代数。</summary>
    public int Begin(int initialTextLength, bool awaitPointerRelease = false)
    {
        _generation++;
        _active = true;
        _focusedOnce = false;
        _verifiedAfterDispatch = false;
        _awaitingPointerRelease = awaitPointerRelease;
        _caretPosition = Math.Max(0, initialTextLength);
        _caretPending = true;
        _attempts = 0;
        return _generation;
    }

    /// <summary>提交、取消、切换工具或关闭窗口时结束会话，使所有已入队的旧回调失效。</summary>
    public void Cancel()
    {
        _generation++;
        _active = false;
        _focusedOnce = false;
        _verifiedAfterDispatch = false;
        _awaitingPointerRelease = false;
        _caretPending = false;
        _caretPosition = 0;
        _attempts = 0;
    }

    /// <summary>用户已键入文字或开始 IME 组词：此后绝不覆盖用户的光标/选区。</summary>
    public void NotifyUserEditedText()
    {
        _caretPending = false;
    }

    /// <summary>
    /// 控件收到 GotFocus 时调用；若仍需放置初始光标则返回 true 及位置，并清除待定位标记。
    /// </summary>
    public (bool ShouldPlaceCaret, int CaretPosition) NotifyGotFocus(int? generation = null)
    {
        if (!_active || (generation is { } g && g != _generation))
            return (false, 0);

        _focusedOnce = true;
        if (!_caretPending)
            return (false, 0);

        _caretPending = false;
        return (true, _caretPosition);
    }

    /// <summary>当前是否处于需要核验或抵抗异步失焦的稳定窗口内。</summary>
    public bool IsStabilizing => _active && (!_focusedOnce || !_verifiedAfterDispatch || _awaitingPointerRelease);

    /// <summary>
    /// 稳定窗口内（例如同帧 Visible → Collapsed → Visible 触发的 WinUI 延迟失焦）若焦点意外落回画布/置空，
    /// 重新标记待核验并返回 true，提示调用方安排低优先级恢复聚焦。
    /// </summary>
    public bool NotifyUnexpectedFocusLoss(bool focusLostToCanvas)
    {
        if (!IsStabilizing || !focusLostToCanvas || _attempts >= _maxAttempts)
            return false;

        _verifiedAfterDispatch = false;
        return true;
    }

    /// <summary>
    /// 打开文字编辑器的同一次鼠标点击抬起后调用：
    /// 仅当焦点被该次鼠标抬起抢回画布/置空且未超出尝试上限时，重新标记待核验并返回 true。
    /// </summary>
    public bool NotifyPointerReleased(bool focusLostToCanvas)
    {
        if (!_active || !_awaitingPointerRelease)
            return false;

        _awaitingPointerRelease = false;
        if (!focusLostToCanvas || _attempts >= _maxAttempts)
            return false;

        _verifiedAfterDispatch = false;
        return true;
    }

    /// <summary>
    /// 评估当前是否应执行聚焦、等待加载或仅核验状态。
    /// <paramref name="fromPostDispatch"/> 为 false 表示同步首帧/Loaded/SizeChanged 触发，
    /// 为 true 表示派发到下一轮消息循环后的核验或补救。
    /// </summary>
    public CaptureTextFocusStep Evaluate(
        int generation,
        bool isClosing,
        bool isVisible,
        bool isLoaded,
        bool isCurrentlyFocused,
        bool fromPostDispatch)
    {
        if (!_active || generation != _generation)
            return new(CaptureTextFocusAction.None, false, 0, false);

        if (isClosing || !isVisible)
        {
            Cancel();
            return new(CaptureTextFocusAction.None, false, 0, false);
        }

        if (!isLoaded)
            return new(CaptureTextFocusAction.WaitForLoad, false, 0, ShouldScheduleFollowUp: !fromPostDispatch);

        if (isCurrentlyFocused)
        {
            _focusedOnce = true;
            var placeCaret = _caretPending;
            if (fromPostDispatch)
            {
                _verifiedAfterDispatch = true;
                _caretPending = false;
                return new(CaptureTextFocusAction.AlreadyFocused, placeCaret, _caretPosition, ShouldScheduleFollowUp: false);
            }
            return new(CaptureTextFocusAction.AlreadyFocused, placeCaret, _caretPosition, ShouldScheduleFollowUp: true);
        }

        if (_attempts >= _maxAttempts)
        {
            _active = false;
            return new(CaptureTextFocusAction.None, false, 0, false);
        }

        return new(CaptureTextFocusAction.Focus, _caretPending, _caretPosition, ShouldScheduleFollowUp: false);
    }

    /// <summary>
    /// 记录一次 <c>TextBox.Focus(FocusState.Programmatic)</c> 的执行结果。
    /// 成功时先返回初始光标位置（保留 CaretPending 至 GotFocus / post-dispatch 确认或用户编辑，
    /// 以兜底异步 GotFocus 重置选区）；同步成功仍要求做一次 post-dispatch 核验。
    /// </summary>
    public (bool ShouldPlaceCaret, int CaretPosition, bool ShouldScheduleFollowUp) RecordAttempt(
        int generation,
        bool succeeded,
        bool fromPostDispatch)
    {
        if (!_active || generation != _generation)
            return (false, 0, false);

        _attempts++;
        if (succeeded)
        {
            _focusedOnce = true;
            var placeCaret = _caretPending;
            if (fromPostDispatch)
            {
                _verifiedAfterDispatch = true;
                return (placeCaret, _caretPosition, false);
            }
            return (placeCaret, _caretPosition, true);
        }

        if (_attempts >= _maxAttempts)
        {
            _active = false;
            return (false, 0, false);
        }

        return (false, 0, true);
    }
}
