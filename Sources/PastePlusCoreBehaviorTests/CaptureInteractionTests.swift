import Foundation
import PastePlusCore

/// Wave 1C：录屏不静默丢文件、截图 Esc 一次只退一层。
extension PastePlusCoreBehaviorTests {
    static func captureInteractionPolicies() {
        recordingCancelNeedsConfirmationAfterOneSecond()
        screenshotEscapeRemovesOneLayerAtATime()
        screenshotExitNeverDropsAnnotationsSilently()
        promotedRegionIsRestoredFirst()
    }

    private static func recordingCancelNeedsConfirmationAfterOneSecond() {
        func action(
            _ phase: ScreenRecordOverlayPhase,
            _ elapsed: TimeInterval,
            awaitingSave: Bool = false
        ) -> ScreenRecordExitPolicy.Action {
            ScreenRecordExitPolicy.cancelAction(phase: phase, elapsed: elapsed, isAwaitingSave: awaitingSave)
        }
        expectEqual(action(.countdown, 0), .discard)
        expectEqual(action(.recording, 0.9), .discard)
        expectEqual(action(.recording, 1), .confirm)
        expectEqual(action(.exporting, 30), .ignore)
        expectEqual(action(.exporting, 30, awaitingSave: true), .confirm)
        expectEqual(action(.idle, 0), .ignore)
    }

    private static func screenshotEscapeRemovesOneLayerAtATime() {
        var flags = [Bool](repeating: true, count: 7)
        let expected: [ScreenshotEscapeStep] = [
            .dismissTransient, .cancelStroke, .stopAI, .closePanel,
            .endTextEditing, .deselectAnnotation, .leaveTool, .exit
        ]
        for (index, step) in expected.enumerated() {
            expectEqual(
                ScreenshotEscapeStep.resolve(
                    hasTransient: flags[0],
                    isStroking: flags[1],
                    isAIRunning: flags[2],
                    hasPanel: flags[3],
                    isEditingText: flags[4],
                    hasSelectedAnnotation: flags[5],
                    hasActiveTool: flags[6]
                ),
                step
            )
            if index < flags.count { flags[index] = false }
        }
    }

    private static func screenshotExitNeverDropsAnnotationsSilently() {
        expectEqual(ScreenshotExitPolicy.resolve(hasUnsavedAnnotations: false, canStash: false, discardConfirmed: false), .exit)
        expectEqual(ScreenshotExitPolicy.resolve(hasUnsavedAnnotations: true, canStash: true, discardConfirmed: false), .stashAndExit)
        expectEqual(ScreenshotExitPolicy.resolve(hasUnsavedAnnotations: true, canStash: false, discardConfirmed: false), .confirmDiscard)
        expectEqual(ScreenshotExitPolicy.resolve(hasUnsavedAnnotations: true, canStash: false, discardConfirmed: true), .exit)
    }

    private static func promotedRegionIsRestoredFirst() {
        var memory = ScreenshotRegionMemory(regions: [
            ScreenshotRect(x: 0, y: 0, width: 100, height: 100),
            ScreenshotRect(x: 10, y: 10, width: 120, height: 120)
        ])
        let older = memory.entries[1].id
        memory.promote(id: older)
        var index = -1
        expectEqual(memory.cycleEntry(from: &index, delta: 1)?.id, older)
    }
}
