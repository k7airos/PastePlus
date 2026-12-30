using PastePlus.Core.Presentation;
using Xunit;

namespace PastePlus.Tests;

/// <summary>与 mac CaptureInteractionTests 对齐。</summary>
public sealed class CaptureInteractionTests
{
    [Theory]
    [InlineData(RecordingExitPhase.Countdown, 0, RecordingExitAction.Discard)]
    [InlineData(RecordingExitPhase.Recording, 0.9, RecordingExitAction.Discard)]
    [InlineData(RecordingExitPhase.Recording, 1, RecordingExitAction.Confirm)]
    [InlineData(RecordingExitPhase.AwaitingSave, 0, RecordingExitAction.Confirm)]
    [InlineData(RecordingExitPhase.Exporting, 90, RecordingExitAction.Ignore)]
    public void RecordingCancelNeverSilentlyDropsRealFootage(RecordingExitPhase phase, double elapsed, RecordingExitAction expected) =>
        Assert.Equal(expected, RecordingExitPolicy.CancelAction(phase, elapsed));

    [Fact]
    public void EscapePeelsOneLayerAtATime()
    {
        var state = new ScreenshotEscapeState(true, true, true, true, true, true, true);
        Assert.Equal(ScreenshotEscapeStep.DismissTransient, state.Step);
        state = state with { HasTransient = false };
        Assert.Equal(ScreenshotEscapeStep.CancelStroke, state.Step);
        state = state with { IsStroking = false };
        Assert.Equal(ScreenshotEscapeStep.StopAI, state.Step);
        state = state with { IsAIRunning = false };
        Assert.Equal(ScreenshotEscapeStep.ClosePanel, state.Step);
        state = state with { HasPanel = false };
        Assert.Equal(ScreenshotEscapeStep.EndTextEditing, state.Step);
        state = state with { IsEditingText = false };
        Assert.Equal(ScreenshotEscapeStep.DeselectAnnotation, state.Step);
        state = state with { HasSelectedAnnotation = false };
        Assert.Equal(ScreenshotEscapeStep.LeaveTool, state.Step);
        state = state with { HasActiveTool = false };
        Assert.Equal(ScreenshotEscapeStep.Exit, state.Step);
    }

    [Theory]
    [InlineData(false, false, false, ScreenshotExitAction.Exit)]
    [InlineData(true, true, false, ScreenshotExitAction.StashAndExit)]
    [InlineData(true, false, false, ScreenshotExitAction.ConfirmDiscard)]
    [InlineData(true, false, true, ScreenshotExitAction.Exit)]
    public void ExitKeepsAnnotationsOrAsks(bool unsaved, bool canStash, bool confirmed, ScreenshotExitAction expected) =>
        Assert.Equal(expected, ScreenshotExitPolicy.Resolve(unsaved, canStash, confirmed));

    [Theory]
    [InlineData(false, 0, false, RecordingSalvage.Discard)]
    [InlineData(false, 90, true, RecordingSalvage.Save)]
    [InlineData(false, 90, false, RecordingSalvage.Keep)]
    [InlineData(true, 30, false, RecordingSalvage.Save)]
    public void InterruptedRecordingIsSavedOrKept(bool gif, int frames, bool finalized, RecordingSalvage expected) =>
        Assert.Equal(expected, RecordingSalvagePolicy.Decide(gif, frames, finalized));

    [Fact]
    public void StatusNoticesExpireExceptProgress()
    {
        Assert.Equal(TimeSpan.FromSeconds(1.6), CaptureStatusPolicy.Lifetime("颜色值已复制", success: true));
        Assert.Equal(TimeSpan.FromSeconds(4), CaptureStatusPolicy.Lifetime("无法复制颜色，请重试", success: false));
        Assert.Null(CaptureStatusPolicy.Lifetime("正在识别…", success: false));
        Assert.Null(CaptureStatusPolicy.Lifetime("", success: true));
    }

    [Theory]
    [InlineData(200, CaptureResizeHitTest.Top)] // 上边中点内侧 9
    [InlineData(150, 0)]                        // 上边其他位置内侧 9
    public void MidpointHandlesHaveALargerHitArea(double x, int expected) =>
        Assert.Equal(expected, CaptureResizeHitTest.HitTest(x, 109, 100, 100, 300, 220, 1000, 800));

    [Fact]
    public void TextFocusRetriesAfterCollapsedToVisibleFirstFrameFailure()
    {
        var state = new CaptureTextFocusState();
        var gen = state.Begin(initialTextLength: 0, awaitPointerRelease: true);

        // 首帧尚未 Loaded：等待 Loaded / 下一轮派发，不消耗重试次数。
        var waitStep = state.Evaluate(gen, isClosing: false, isVisible: true, isLoaded: false, isCurrentlyFocused: false, fromPostDispatch: false);
        Assert.Equal(CaptureTextFocusAction.WaitForLoad, waitStep.Action);
        Assert.True(waitStep.ShouldScheduleFollowUp);
        Assert.Equal(0, state.Attempts);

        // Loaded 后首帧尝试聚焦仍因模板/布局未完成返回 false：必须安排后续派发重试。
        var firstAttempt = state.Evaluate(gen, isClosing: false, isVisible: true, isLoaded: true, isCurrentlyFocused: false, fromPostDispatch: false);
        Assert.Equal(CaptureTextFocusAction.Focus, firstAttempt.Action);
        var failed = state.RecordAttempt(gen, succeeded: false, fromPostDispatch: false);
        Assert.False(failed.ShouldPlaceCaret);
        Assert.True(failed.ShouldScheduleFollowUp);
        Assert.True(state.IsPending);

        // 下一轮派发成功聚焦：定位光标到 0，完成核验并停止待聚焦态。
        var secondAttempt = state.Evaluate(gen, isClosing: false, isVisible: true, isLoaded: true, isCurrentlyFocused: false, fromPostDispatch: true);
        Assert.Equal(CaptureTextFocusAction.Focus, secondAttempt.Action);
        var ok = state.RecordAttempt(gen, succeeded: true, fromPostDispatch: true);
        Assert.True(ok.ShouldPlaceCaret);
        Assert.Equal(0, ok.CaretPosition);
        Assert.False(ok.ShouldScheduleFollowUp);
        Assert.True(state.HasFocused);
        Assert.False(state.IsPending);
    }

    [Fact]
    public void TextFocusReEditPlacesCaretAtEndAndNeverOverridesUserTyping()
    {
        var state = new CaptureTextFocusState();
        var gen = state.Begin(initialTextLength: 11, awaitPointerRelease: true);

        // 同步首帧聚焦成功：先放到末尾（对齐 macOS NSTextView），并安排一次 post-dispatch 核验。
        var step = state.Evaluate(gen, isClosing: false, isVisible: true, isLoaded: true, isCurrentlyFocused: false, fromPostDispatch: false);
        Assert.Equal(CaptureTextFocusAction.Focus, step.Action);
        var syncOk = state.RecordAttempt(gen, succeeded: true, fromPostDispatch: false);
        Assert.True(syncOk.ShouldPlaceCaret);
        Assert.Equal(11, syncOk.CaretPosition);
        Assert.True(syncOk.ShouldScheduleFollowUp);

        // 异步 GotFocus 到达：若用户尚未改写文本，再兜底确认一次末尾光标并清掉 CaretPending。
        var gotFocus = state.NotifyGotFocus(gen);
        Assert.True(gotFocus.ShouldPlaceCaret);
        Assert.Equal(11, gotFocus.CaretPosition);
        Assert.False(state.CaretPending);

        // 用户已开始输入后再触发核验，绝不再覆盖光标位置。
        state.NotifyUserEditedText();
        var verify = state.Evaluate(gen, isClosing: false, isVisible: true, isLoaded: true, isCurrentlyFocused: true, fromPostDispatch: true);
        Assert.Equal(CaptureTextFocusAction.AlreadyFocused, verify.Action);
        Assert.False(verify.ShouldPlaceCaret);
        Assert.False(verify.ShouldScheduleFollowUp);
        Assert.False(state.IsPending);
    }

    [Fact]
    public void TextFocusRecoversWhenPointerReleaseStealsFocusBackToOverlay()
    {
        var state = new CaptureTextFocusState();
        var gen = state.Begin(initialTextLength: 4, awaitPointerRelease: true);

        // 同步首帧 + post-dispatch 均已聚焦。
        Assert.Equal(CaptureTextFocusAction.Focus, state.Evaluate(gen, false, true, true, false, false).Action);
        Assert.True(state.RecordAttempt(gen, succeeded: true, fromPostDispatch: false).ShouldScheduleFollowUp);
        Assert.Equal(CaptureTextFocusAction.AlreadyFocused, state.Evaluate(gen, false, true, true, true, true).Action);
        Assert.False(state.IsPending);

        // 缓慢松开鼠标时焦点若被画布抢走：NotifyPointerReleased 重新触发一次恢复聚焦。
        Assert.True(state.NotifyPointerReleased(focusLostToCanvas: true));
        Assert.True(state.IsPending);
        var recover = state.Evaluate(gen, false, true, true, isCurrentlyFocused: false, fromPostDispatch: true);
        Assert.Equal(CaptureTextFocusAction.Focus, recover.Action);
        Assert.False(state.RecordAttempt(gen, succeeded: true, fromPostDispatch: true).ShouldScheduleFollowUp);
        Assert.False(state.IsPending);

        // 同一次点击的鼠标抬起不会二次触发。
        Assert.False(state.NotifyPointerReleased(focusLostToCanvas: true));
    }

    [Fact]
    public void TextFocusRecoversFromDeferredLostFocusDuringSameFrameCommitAndReopen()
    {
        var state = new CaptureTextFocusState();
        var gen = state.Begin(initialTextLength: 0, awaitPointerRelease: true);

        // 同帧 CommitText(Collapsed) -> BeginText(Visible) 时，首帧 IsTextFocused() 可能仍返回旧的 true。
        var syncStep = state.Evaluate(gen, false, true, true, isCurrentlyFocused: true, fromPostDispatch: false);
        Assert.Equal(CaptureTextFocusAction.AlreadyFocused, syncStep.Action);
        Assert.True(syncStep.ShouldScheduleFollowUp);
        Assert.True(state.IsStabilizing);

        // 随后 WinUI 延迟失焦把焦点丢回画布：稳定窗口内触发恢复，不依赖用户再次点击。
        Assert.True(state.NotifyUnexpectedFocusLoss(focusLostToCanvas: true));
        Assert.True(state.IsPending);
        var recover = state.Evaluate(gen, false, true, true, isCurrentlyFocused: false, fromPostDispatch: true);
        Assert.Equal(CaptureTextFocusAction.Focus, recover.Action);
        Assert.False(state.RecordAttempt(gen, succeeded: true, fromPostDispatch: true).ShouldScheduleFollowUp);
        Assert.False(state.IsPending);

        // 离开稳定窗口后（指针已抬起且 post-dispatch 已确认），用户主动 Tab 离开或失焦不再强抢。
        Assert.False(state.NotifyPointerReleased(focusLostToCanvas: false));
        Assert.False(state.IsStabilizing);
        Assert.False(state.NotifyUnexpectedFocusLoss(focusLostToCanvas: true));
    }

    [Fact]
    public void TextFocusPointerReleaseDoesNotStealWhenFocusIsNotLostToCanvas()
    {
        var state = new CaptureTextFocusState();
        var gen = state.Begin(initialTextLength: 0, awaitPointerRelease: true);
        Assert.Equal(CaptureTextFocusAction.Focus, state.Evaluate(gen, false, true, true, false, false).Action);
        state.RecordAttempt(gen, succeeded: true, fromPostDispatch: false);
        state.Evaluate(gen, false, true, true, isCurrentlyFocused: true, fromPostDispatch: true);

        Assert.False(state.NotifyPointerReleased(focusLostToCanvas: false));
        Assert.False(state.IsPending);
    }

    [Fact]
    public void TextFocusCancelAndRestartInvalidateStaleQueuedCallbacks()
    {
        var state = new CaptureTextFocusState();
        var first = state.Begin(initialTextLength: 3);

        // Esc / Enter / 切换工具取消后，旧代数回调必须全部失效。
        state.Cancel();
        Assert.False(state.IsActive);
        Assert.Equal(CaptureTextFocusAction.None, state.Evaluate(first, false, true, true, false, true).Action);
        Assert.False(state.RecordAttempt(first, succeeded: true, fromPostDispatch: true).ShouldScheduleFollowUp);
        Assert.False(state.NotifyGotFocus(first).ShouldPlaceCaret);

        // 连续点击开启新输入框：新代数生效，旧代数失效。
        var second = state.Begin(initialTextLength: 0);
        var third = state.Begin(initialTextLength: 5);
        Assert.Equal(CaptureTextFocusAction.None, state.Evaluate(second, false, true, true, false, true).Action);
        var thirdStep = state.Evaluate(third, false, true, true, false, false);
        Assert.Equal(CaptureTextFocusAction.Focus, thirdStep.Action);
        Assert.Equal(5, thirdStep.CaretPosition);
    }

    [Fact]
    public void TextFocusStopsAfterMaxAttemptsOrWhenHiddenOrClosing()
    {
        var state = new CaptureTextFocusState(maxAttempts: 3);
        var gen = state.Begin(initialTextLength: 0);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(CaptureTextFocusAction.Focus, state.Evaluate(gen, false, true, true, false, i > 0).Action);
            Assert.True(state.RecordAttempt(gen, succeeded: false, fromPostDispatch: i > 0).ShouldScheduleFollowUp);
        }
        Assert.Equal(CaptureTextFocusAction.Focus, state.Evaluate(gen, false, true, true, false, true).Action);
        Assert.False(state.RecordAttempt(gen, succeeded: false, fromPostDispatch: true).ShouldScheduleFollowUp);
        Assert.False(state.IsActive);

        // 窗口关闭或输入框隐藏时自动取消。
        var hiddenGen = state.Begin(initialTextLength: 2);
        Assert.Equal(CaptureTextFocusAction.None, state.Evaluate(hiddenGen, isClosing: false, isVisible: false, isLoaded: true, isCurrentlyFocused: false, fromPostDispatch: true).Action);
        Assert.False(state.IsActive);

        var closingGen = state.Begin(initialTextLength: 2);
        Assert.Equal(CaptureTextFocusAction.None, state.Evaluate(closingGen, isClosing: true, isVisible: true, isLoaded: true, isCurrentlyFocused: false, fromPostDispatch: true).Action);
        Assert.False(state.IsActive);
    }
}
