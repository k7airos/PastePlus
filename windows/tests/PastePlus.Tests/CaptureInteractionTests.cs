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
}
