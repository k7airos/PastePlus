namespace PastePlus.Core.Presentation;

// 录屏取消、截图 Esc 分层的纯判断（与 mac ScreenRecordExitPolicy / ScreenshotEscapeStep / ScreenshotExitPolicy 对齐）。

public enum RecordingExitPhase { Countdown, Recording, AwaitingSave, Exporting }

public enum RecordingExitAction { Discard, Confirm, Ignore }

public static class RecordingExitPolicy
{
    /// <summary>录了这么久以后，取消或按 Esc 必须先问一句。</summary>
    public const double ConfirmationThresholdSeconds = 1;

    public static RecordingExitAction CancelAction(RecordingExitPhase phase, double elapsed) => phase switch
    {
        RecordingExitPhase.Countdown => RecordingExitAction.Discard,
        RecordingExitPhase.Recording => elapsed >= ConfirmationThresholdSeconds ? RecordingExitAction.Confirm : RecordingExitAction.Discard,
        RecordingExitPhase.AwaitingSave => RecordingExitAction.Confirm,
        _ => RecordingExitAction.Ignore, // 导出不可取消
    };
}

/// <summary>截图里按一次 Esc 只剥一层；顺序就是枚举顺序（输入法组词在调用前已经放行）。</summary>
public enum ScreenshotEscapeStep { DismissTransient, CancelStroke, StopAI, ClosePanel, EndTextEditing, DeselectAnnotation, LeaveTool, Exit }

public readonly record struct ScreenshotEscapeState(
    bool HasTransient = false,
    bool IsStroking = false,
    bool IsAIRunning = false,
    bool HasPanel = false,
    bool IsEditingText = false,
    bool HasSelectedAnnotation = false,
    bool HasActiveTool = false)
{
    public ScreenshotEscapeStep Step =>
        HasTransient ? ScreenshotEscapeStep.DismissTransient
        : IsStroking ? ScreenshotEscapeStep.CancelStroke
        : IsAIRunning ? ScreenshotEscapeStep.StopAI
        : HasPanel ? ScreenshotEscapeStep.ClosePanel
        : IsEditingText ? ScreenshotEscapeStep.EndTextEditing
        : HasSelectedAnnotation ? ScreenshotEscapeStep.DeselectAnnotation
        : HasActiveTool ? ScreenshotEscapeStep.LeaveTool
        : ScreenshotEscapeStep.Exit;
}

public enum ScreenshotExitAction { Exit, StashAndExit, ConfirmDiscard }

public static class ScreenshotExitPolicy
{
    /// <summary>有没保存的标注时：能暂存就暂存后退出，暂存不了（记忆关闭、长图、钉图编辑）就再按一次才放弃。</summary>
    public static ScreenshotExitAction Resolve(bool hasUnsavedAnnotations, bool canStash, bool discardConfirmed) =>
        !hasUnsavedAnnotations ? ScreenshotExitAction.Exit
        : canStash ? ScreenshotExitAction.StashAndExit
        : discardConfirmed ? ScreenshotExitAction.Exit
        : ScreenshotExitAction.ConfirmDiscard;
}
