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
}
