import Foundation
import PastePlusCore

/// Wave 1C：录屏不静默丢文件、截图 Esc 一次只退一层。
extension PastePlusCoreBehaviorTests {
    static func captureInteractionPolicies() {
        recordingCancelNeedsConfirmationAfterOneSecond()
        quitSavesUnfinishedRecordings()
        screenshotStatusNoticesExpire()
        smallSelectionsKeepOnlyCornerHandles()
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

    private static func quitSavesUnfinishedRecordings() {
        func action(
            _ phase: ScreenRecordOverlayPhase,
            session: Bool = true,
            unsaved: Bool = false
        ) -> ScreenRecordTerminationPolicy.Action {
            ScreenRecordTerminationPolicy.action(phase: phase, hasCaptureSession: session, hasUnsavedResult: unsaved)
        }
        expectEqual(action(.idle, session: false), .none)
        expectEqual(action(.countdown, session: false), .discard)
        expectEqual(action(.recording, session: false), .discard)
        expectEqual(action(.recording), .stopAndSave)
        expectEqual(action(.exporting, unsaved: true), .saveRecorded)
        expectEqual(action(.exporting), .none)
        expectEqual(ScreenRecordTerminationPolicy.Action.stopAndSave.delaysTermination, true)
        expectEqual(ScreenRecordTerminationPolicy.Action.discard.delaysTermination, false)

        let timeline = ScreenRecordRecoveryManifest.videoTimeline(for: [5, 5.5, 5.5], framesPerSecond: 10)
        expectEqual(timeline.frames.first, 0)
        expectEqual(timeline.frames[2] > timeline.frames[1], true)
        expectEqual(abs(timeline.end - timeline.frames[2] - 0.1) < 0.000_1, true)

        func usable(_ video: String?) -> Bool {
            ScreenRecordRecoveryManifest(videoFileName: video, frames: [], framesPerSecond: 15, outputDirectoryPath: "/tmp").isUsable
        }
        expectEqual(usable("record.mp4"), true)
        expectEqual(usable("../record.mp4"), false)
        expectEqual(usable(nil), false)
    }

    private static func screenshotStatusNoticesExpire() {
        expectEqual(ScreenshotStatusPolicy.lifetime(message: "已复制", isSuccess: true), 1.6)
        expectEqual(ScreenshotStatusPolicy.lifetime(message: "导出图片失败。", isSuccess: false), 4)
        expectEqual(ScreenshotStatusPolicy.lifetime(message: "正在拼接长图…", isSuccess: false), nil)
    }

    private static func smallSelectionsKeepOnlyCornerHandles() {
        expectEqual(ScreenshotResizeHandle.visible(width: 200, height: 59).count, 4)
        expectEqual(ScreenshotResizeHandle.visible(width: 200, height: 60).count, 8)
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
