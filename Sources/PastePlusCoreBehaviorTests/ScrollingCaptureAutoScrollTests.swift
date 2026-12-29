import Foundation
import PastePlusCore

/// Pure-logic behavior tests for scrolling capture auto-scroll policy and state machine.
/// Mirrors `windows/tests/PastePlus.Tests/ScrollingAutoScrollTests.cs`.
enum ScrollingCaptureAutoScrollTests {
    static func runAll() {
        policyConstantsAndCalculationsStayWithinSafeBounds()
        startPauseToggleAndResumeFlow()
        userInterruptionImmediatelyPausesAndAllowsManualTakeoverAndResume()
        coverageGapPausesImmediatelyBlocksRestartAndAllowsResumeAfterRecovery()
        bottomDetectionAutoFinishesWhenMultipleStripsCaptured()
        stallAtFirstStripPausesWithoutExporting()
        progressResetsStallCounterBeforeBottom()
        limitReachedStopsAutoScrollImmediately()
        stripProgressExitsPausedByGapAndTerminalStatesStayImmutable()
        safeTargetPointAvoidsHUDOverlap()
    }

    private static func policyConstantsAndCalculationsStayWithinSafeBounds() {
        expectEqual(ScrollingCaptureAutoScrollPolicy.pulseIntervalMs, 280)
        expectEqual(ScrollingCaptureAutoScrollPolicy.maxStallPulses, 5)
        expectEqual(ScrollingCaptureAutoScrollPolicy.userMoveThresholdPoints, 7.0)

        // Move threshold debounce (6–8 pt/px)
        expectFalse(ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: 4, dy: 4, scale: 1.0)) // ~5.66 < 7
        expectTrue(ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: 7, dy: 0, scale: 1.0))
        expectTrue(ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: 5, dy: 5, scale: 1.0)) // ~7.07 >= 7
        // High-DPI scaling
        expectFalse(ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: 10, dy: 0, scale: 2.0)) // 10 < 14
        expectTrue(ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: 14, dy: 0, scale: 2.0))

        // macOS pixel step stays safely inside 30 fps overlap budget (<= 40% of viewport, clamped to [12, 220])
        expectEqual(ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: 1000), 220)
        expectEqual(ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: 700), 196)
        expectEqual(ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: 400), 112)
        expectEqual(ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: 120), 34)
        expectEqual(ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: 50), 20)

        // Windows wheel delta stays in standard WHEEL_DELTA multiples
        expectEqual(ScrollingCaptureAutoScrollPolicy.windowsWheelDelta(viewportDips: 320), 120)
        expectEqual(ScrollingCaptureAutoScrollPolicy.windowsWheelDelta(viewportDips: 700), 240)
        expectEqual(ScrollingCaptureAutoScrollPolicy.windowsWheelDelta(viewportDips: 1080), 360)
    }

    private static func startPauseToggleAndResumeFlow() {
        var machine = ScrollingCaptureAutoScrollStateMachine()
        expectEqual(machine.state, .manual)
        expectFalse(machine.isRunning)
        expectEqual(machine.recordPulseTick(), .none)

        // Start via toggle
        expectEqual(machine.toggle(), .startInjecting)
        expectEqual(machine.state, .running)
        expectTrue(machine.isRunning)
        expectEqual(machine.start(), .none)

        // First tick injects immediately
        expectEqual(machine.recordPulseTick(), .injectPulse)

        // Pause via toggle
        expectEqual(machine.toggle(), .stopInjecting)
        expectEqual(machine.state, .pausedByUser)
        expectFalse(machine.isRunning)
        expectEqual(machine.recordPulseTick(), .none)

        // Resume via toggle
        expectEqual(machine.toggle(), .startInjecting)
        expectEqual(machine.state, .running)
    }

    private static func userInterruptionImmediatelyPausesAndAllowsManualTakeoverAndResume() {
        var machine = ScrollingCaptureAutoScrollStateMachine()
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.start(), .startInjecting)
        expectEqual(machine.recordPulseTick(), .injectPulse)

        // User moves mouse / clicks / scrolls manually / presses key
        expectEqual(machine.recordUserInterruption(), .stopInjecting)
        expectEqual(machine.state, .pausedByUser)
        expectEqual(machine.recordPulseTick(), .none)

        // Duplicate interruption while already paused is a no-op
        expectEqual(machine.recordUserInterruption(), .none)

        // User scrolls manually while paused
        machine.recordStripProgress(stripCount: 2)
        machine.recordStripProgress(stripCount: 3)
        expectEqual(machine.state, .pausedByUser)
        expectEqual(machine.stripCount, 3)

        // User resumes auto-scroll
        expectEqual(machine.start(), .startInjecting)
        expectEqual(machine.state, .running)
        expectEqual(machine.stallPulseCount, 0)
    }

    private static func coverageGapPausesImmediatelyBlocksRestartAndAllowsResumeAfterRecovery() {
        var machine = ScrollingCaptureAutoScrollStateMachine()
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.start(), .startInjecting)
        expectEqual(machine.recordPulseTick(), .injectPulse)
        machine.recordStripProgress(stripCount: 2)

        // Gap appears -> immediate pause
        expectEqual(machine.recordCoverageGap(true), .stopInjecting)
        expectEqual(machine.state, .pausedByGap)
        expectTrue(machine.hasUnresolvedGap)

        // Refuses to restart while gap is unresolved
        expectEqual(machine.start(), .none)
        expectEqual(machine.state, .pausedByGap)

        // User scrolls back up and gap clears -> returns to manual (does not auto-resume unexpectedly)
        expectEqual(machine.recordCoverageGap(false), .none)
        expectFalse(machine.hasUnresolvedGap)
        expectEqual(machine.state, .manual)

        // Now user can resume auto-scroll cleanly
        expectEqual(machine.start(), .startInjecting)
        expectEqual(machine.state, .running)
        expectEqual(machine.recordPulseTick(), .injectPulse)
    }

    private static func bottomDetectionAutoFinishesWhenMultipleStripsCaptured() {
        var machine = ScrollingCaptureAutoScrollStateMachine(maxStallPulses: 5)
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.start(), .startInjecting)

        // Pulse 1 produces progress to strip 2
        expectEqual(machine.recordPulseTick(), .injectPulse)
        machine.recordStripProgress(stripCount: 2)

        // Pulses 2..6 produce no further movement -> 5 consecutive stalled pulses
        expectEqual(machine.recordPulseTick(), .injectPulse) // evaluates pulse 1 (progressed -> stall=0), sends pulse 2
        expectEqual(machine.stallPulseCount, 0)
        expectEqual(machine.recordPulseTick(), .injectPulse) // pulse 2 stalled (1), sends pulse 3
        expectEqual(machine.stallPulseCount, 1)
        expectEqual(machine.recordPulseTick(), .injectPulse) // pulse 3 stalled (2), sends pulse 4
        expectEqual(machine.stallPulseCount, 2)
        expectEqual(machine.recordPulseTick(), .injectPulse) // pulse 4 stalled (3), sends pulse 5
        expectEqual(machine.stallPulseCount, 3)
        expectEqual(machine.recordPulseTick(), .injectPulse) // pulse 5 stalled (4), sends pulse 6
        expectEqual(machine.stallPulseCount, 4)

        // 5th consecutive stalled pulse -> finish!
        expectEqual(machine.recordPulseTick(), .stopAndFinish)
        expectEqual(machine.state, .finishedAtBottom)
        expectFalse(machine.isRunning)

        // Once finished at bottom, cannot restart without reset
        expectEqual(machine.start(), .none)
        expectEqual(machine.recordPulseTick(), .none)
    }

    private static func stallAtFirstStripPausesWithoutExporting() {
        var machine = ScrollingCaptureAutoScrollStateMachine(maxStallPulses: 4)
        // Initial frame captured (strip 1) — NOT downward progress
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.start(), .startInjecting)

        // 4 pulses with no strip > 1
        expectEqual(machine.recordPulseTick(), .injectPulse) // pulse 1
        // Re-reporting strip 1 must not reset stall count
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.recordPulseTick(), .injectPulse) // stall 1 -> pulse 2
        expectEqual(machine.recordPulseTick(), .injectPulse) // stall 2 -> pulse 3
        expectEqual(machine.recordPulseTick(), .injectPulse) // stall 3 -> pulse 4
        expectEqual(machine.recordPulseTick(), .stopInjecting) // stall 4 -> pause, do NOT finish

        expectEqual(machine.state, .pausedNotScrollable)
        expectFalse(machine.isRunning)

        // User fixes scroll focus and clicks Auto Scroll again -> can restart
        expectEqual(machine.start(), .startInjecting)
        expectEqual(machine.state, .running)
    }

    private static func progressResetsStallCounterBeforeBottom() {
        var machine = ScrollingCaptureAutoScrollStateMachine(maxStallPulses: 3)
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.start(), .startInjecting)

        expectEqual(machine.recordPulseTick(), .injectPulse) // pulse 1
        expectEqual(machine.recordPulseTick(), .injectPulse) // stall 1, pulse 2
        expectEqual(machine.recordPulseTick(), .injectPulse) // stall 2, pulse 3
        expectEqual(machine.stallPulseCount, 2)

        // Late strip arrives before 3rd stall check
        machine.recordStripProgress(stripCount: 2)
        expectEqual(machine.stallPulseCount, 0)
        expectEqual(machine.recordPulseTick(), .injectPulse) // progressed -> stall 0, pulse 4
        expectEqual(machine.state, .running)
    }

    private static func limitReachedStopsAutoScrollImmediately() {
        var machine = ScrollingCaptureAutoScrollStateMachine()
        machine.recordStripProgress(stripCount: 1)
        expectEqual(machine.start(), .startInjecting)
        expectEqual(machine.recordPulseTick(), .injectPulse)

        expectEqual(machine.recordLimitReached(), .stopInjecting)
        expectEqual(machine.state, .finishedAtLimit)
        expectFalse(machine.isRunning)
        expectEqual(machine.start(), .none)
        expectEqual(machine.recordPulseTick(), .none)

        // Reset restores clean initial state
        machine.reset()
        expectEqual(machine.state, .manual)
        expectEqual(machine.stripCount, 0)
        expectFalse(machine.hasUnresolvedGap)
    }

    private static func stripProgressExitsPausedByGapAndTerminalStatesStayImmutable() {
        // Bug 4 regression: gap cleared directly via new strip progress must exit .pausedByGap -> .manual.
        var gapMachine = ScrollingCaptureAutoScrollStateMachine()
        gapMachine.recordStripProgress(stripCount: 1)
        expectEqual(gapMachine.recordCoverageGap(true), .none)
        expectEqual(gapMachine.start(), .none)
        expectEqual(gapMachine.state, .pausedByGap)
        gapMachine.recordStripProgress(stripCount: 2)
        expectFalse(gapMachine.hasUnresolvedGap)
        expectEqual(gapMachine.state, .manual)

        // Bug 5 regression: terminal .finishedAtBottom must not be overwritten by late limit/gap callbacks.
        var terminalMachine = ScrollingCaptureAutoScrollStateMachine(maxStallPulses: 2)
        terminalMachine.recordStripProgress(stripCount: 2)
        expectEqual(terminalMachine.start(), .startInjecting)
        expectEqual(terminalMachine.recordPulseTick(), .injectPulse)
        expectEqual(terminalMachine.recordPulseTick(), .injectPulse)
        expectEqual(terminalMachine.recordPulseTick(), .stopAndFinish)
        expectEqual(terminalMachine.state, .finishedAtBottom)

        expectEqual(terminalMachine.recordLimitReached(), .none)
        expectEqual(terminalMachine.state, .finishedAtBottom)
        expectEqual(terminalMachine.recordCoverageGap(true), .none)
        expectFalse(terminalMachine.hasUnresolvedGap)
        expectEqual(terminalMachine.state, .finishedAtBottom)
    }

    private static func safeTargetPointAvoidsHUDOverlap() {
        // Center not covered by HUD -> returns center
        let center = ScrollingCaptureAutoScrollPolicy.safeTargetPoint(
            selectionMinX: 100, selectionMinY: 100, selectionWidth: 600, selectionHeight: 500,
            hudMinX: 250, hudMinY: 700, hudWidth: 400, hudHeight: 80
        )
        expectEqual(center.x, 400)
        expectEqual(center.y, 350)

        // HUD covers exact center (400, 350) -> picks lower/upper candidate outside HUD
        let avoided = ScrollingCaptureAutoScrollPolicy.safeTargetPoint(
            selectionMinX: 100, selectionMinY: 100, selectionWidth: 600, selectionHeight: 500,
            hudMinX: 200, hudMinY: 310, hudWidth: 400, hudHeight: 80
        )
        expectEqual(avoided.x, 400)
        expectEqual(avoided.y, 475)
    }
}
