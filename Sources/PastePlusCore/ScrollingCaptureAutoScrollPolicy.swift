import Foundation

/// Shared pure-logic policy & constants for controllable scrolling capture auto-scroll.
/// Matches Windows `ScrollingAutoScrollPolicy` so both platforms behave identically.
public enum ScrollingCaptureAutoScrollPolicy: Sendable {
    /// Interval between synthetic downward scroll pulses (milliseconds).
    /// 5 consecutive stalled pulses × 280 ms = 1.40 s before declaring bottom/unscrollable.
    public static let pulseIntervalMs: Int = 280
    public static var pulseInterval: TimeInterval { Double(pulseIntervalMs) / 1000.0 }

    /// Short settle delay after positioning the cursor before the first synthetic pulse (milliseconds).
    public static let initialPulseDelayMs: Int = 60
    public static var initialPulseDelay: TimeInterval { Double(initialPulseDelayMs) / 1000.0 }

    /// Number of consecutive downward pulses with zero accepted strip progress (and no gap)
    /// required to declare bottom reached (strips > 1) or region not scrollable (strips <= 1).
    public static let maxStallPulses: Int = 5

    /// Pointer movement debounce threshold in logical points (macOS) / DIPs (Windows).
    /// Movements at or beyond this distance immediately pause auto-scroll.
    public static let userMoveThresholdPoints: Double = 7.0

    /// Target fraction of viewport height per macOS pixel scroll pulse (well below the 84% stitch limit).
    public static let viewportStepRatio: Double = 0.28
    /// Hard safety ceiling as a fraction of viewport height so even small viewports keep >= 60% overlap.
    public static let viewportStepCapRatio: Double = 0.40
    public static let minMacOSPixelStep: Int32 = 12
    public static let preferredMinMacOSPixelStep: Double = 24.0
    public static let maxMacOSPixelStep: Double = 220.0

    /// Standard Windows mouse wheel notch (`WHEEL_DELTA`).
    public static let windowsWheelDeltaUnit: Int = 120

    /// Returns `true` when pointer displacement `(dx, dy)` reaches or exceeds the user-interruption threshold.
    public static func exceedsMoveThreshold(dx: Double, dy: Double, scale: Double = 1.0) -> Bool {
        let effectiveScale = max(scale, 0.5)
        let threshold = userMoveThresholdPoints * effectiveScale
        return (dx * dx + dy * dy) >= (threshold * threshold)
    }

    /// Computes a safe downward scroll step in logical points for macOS `.pixel` `CGEvent` injection.
    /// Guarantees large frame overlap at 30 fps so auto-scroll does not self-induce coverage gaps.
    public static func macOSPixelStep(viewportPoints: Double) -> Int32 {
        let clampedHeight = max(viewportPoints, 1.0)
        let ideal = (clampedHeight * viewportStepRatio).rounded()
        let cap = min(maxMacOSPixelStep, (clampedHeight * viewportStepCapRatio).rounded())
        let step = max(min(ideal, cap), min(preferredMinMacOSPixelStep, cap))
        return max(minMacOSPixelStep, Int32(step))
    }

    /// Computes a safe downward scroll magnitude in Windows `WHEEL_DELTA` units (positive magnitude; caller negates).
    public static func windowsWheelDelta(viewportDips: Double) -> Int {
        let clampedHeight = max(viewportDips, 1.0)
        if clampedHeight < 500.0 {
            return windowsWheelDeltaUnit
        }
        if clampedHeight < 900.0 {
            return windowsWheelDeltaUnit * 2
        }
        return windowsWheelDeltaUnit * 3
    }

    /// Picks a target point inside the capture selection (preferring center) that avoids overlapping the HUD.
    public static func safeTargetPoint(
        selectionMinX: Double,
        selectionMinY: Double,
        selectionWidth: Double,
        selectionHeight: Double,
        hudMinX: Double?,
        hudMinY: Double?,
        hudWidth: Double?,
        hudHeight: Double?
    ) -> (x: Double, y: Double) {
        let midX = selectionMinX + selectionWidth * 0.5
        let midY = selectionMinY + selectionHeight * 0.5
        guard let hx = hudMinX, let hy = hudMinY, let hw = hudWidth, let hh = hudHeight,
              hw > 0, hh > 0 else {
            return (midX, midY)
        }

        func hudContains(_ x: Double, _ y: Double) -> Bool {
            x >= hx && x <= hx + hw && y >= hy && y <= hy + hh
        }

        if !hudContains(midX, midY) {
            return (midX, midY)
        }
        let candidates: [(Double, Double)] = [
            (midX, selectionMinY + selectionHeight * 0.75),
            (midX, selectionMinY + selectionHeight * 0.25),
            (selectionMinX + selectionWidth * 0.25, midY),
            (selectionMinX + selectionWidth * 0.75, midY)
        ]
        for candidate in candidates where !hudContains(candidate.0, candidate.1) {
            return candidate
        }
        return (midX, midY)
    }
}

/// Lifecycle state of scrolling capture auto-scroll.
public enum ScrollingCaptureAutoScrollState: String, Equatable, Sendable {
    /// Manual scrolling (initial state or after a coverage gap has cleared).
    case manual
    /// Actively injecting downward scroll pulses.
    case running
    /// Paused due to user mouse move, click, manual scroll, key press, or Pause button.
    case pausedByUser
    /// Paused because the stitcher detected a coverage gap.
    case pausedByGap
    /// Paused because repeated pulses produced no movement while still on the first strip (`strips <= 1`).
    case pausedNotScrollable
    /// Auto-scroll reached the bottom of the page (`strips > 1`) and triggered finish.
    case finishedAtBottom
    /// Stitcher reached maximum strip count or output height limit.
    case finishedAtLimit
}

/// Side effect requested by the pure auto-scroll state machine.
public enum ScrollingCaptureAutoScrollAction: Equatable, Sendable {
    case none
    case startInjecting
    case injectPulse
    case stopInjecting
    case stopAndFinish
}

/// Deterministic, platform-independent state machine governing auto-scroll start/pause/gap/bottom/limit rules.
public struct ScrollingCaptureAutoScrollStateMachine: Equatable, Sendable {
    public let maxStallPulses: Int
    public private(set) var state: ScrollingCaptureAutoScrollState = .manual
    public private(set) var stallPulseCount: Int = 0
    public private(set) var stripCount: Int = 0
    public private(set) var hasUnresolvedGap: Bool = false

    private var awaitingPulseResult: Bool = false
    private var progressedSinceLastPulse: Bool = false

    public var isRunning: Bool { state == .running }

    public init(maxStallPulses: Int = ScrollingCaptureAutoScrollPolicy.maxStallPulses) {
        self.maxStallPulses = max(1, maxStallPulses)
    }

    /// Attempts to start or resume auto-scroll.
    /// Refuses while a coverage gap is unresolved or after the session has reached bottom/limit.
    @discardableResult
    public mutating func start() -> ScrollingCaptureAutoScrollAction {
        switch state {
        case .running, .finishedAtBottom, .finishedAtLimit:
            return .none
        case .manual, .pausedByUser, .pausedByGap, .pausedNotScrollable:
            if hasUnresolvedGap {
                state = .pausedByGap
                return .none
            }
            state = .running
            stallPulseCount = 0
            awaitingPulseResult = false
            progressedSinceLastPulse = false
            return .startInjecting
        }
    }

    /// Explicitly pauses auto-scroll (e.g. clicking the HUD Pause button).
    @discardableResult
    public mutating func pauseByUser() -> ScrollingCaptureAutoScrollAction {
        guard state == .running else { return .none }
        state = .pausedByUser
        clearPulseTracking()
        return .stopInjecting
    }

    /// Toggles between running and paused/manual.
    @discardableResult
    public mutating func toggle() -> ScrollingCaptureAutoScrollAction {
        if state == .running {
            return pauseByUser()
        }
        return start()
    }

    /// Immediately pauses auto-scroll when the user moves the mouse, clicks, scrolls manually, or presses a key.
    @discardableResult
    public mutating func recordUserInterruption() -> ScrollingCaptureAutoScrollAction {
        pauseByUser()
    }

    /// Advances one pulse tick. Evaluates whether the previous pulse produced downward progress;
    /// if `maxStallPulses` consecutive pulses had no progress, either finishes (`strips > 1`)
    /// or pauses as not-scrollable (`strips <= 1`).
    @discardableResult
    public mutating func recordPulseTick() -> ScrollingCaptureAutoScrollAction {
        guard state == .running else { return .none }

        if hasUnresolvedGap {
            state = .pausedByGap
            clearPulseTracking()
            return .stopInjecting
        }

        if awaitingPulseResult {
            if progressedSinceLastPulse {
                stallPulseCount = 0
            } else {
                stallPulseCount += 1
                if stallPulseCount >= maxStallPulses {
                    clearPulseTracking()
                    if stripCount > 1 {
                        state = .finishedAtBottom
                        return .stopAndFinish
                    } else {
                        state = .pausedNotScrollable
                        return .stopInjecting
                    }
                }
            }
        }

        awaitingPulseResult = true
        progressedSinceLastPulse = false
        return .injectPulse
    }

    /// Records the latest accepted strip count from the stitcher.
    /// Only advances beyond strip 1 (`newStripCount > stripCount && newStripCount > 1`) count as downward scroll progress.
    /// Trusted strip progress also clears any unresolved coverage gap and exits `.pausedByGap` back to `.manual`
    /// without unexpectedly auto-resuming.
    public mutating func recordStripProgress(stripCount newStripCount: Int) {
        let clamped = max(0, newStripCount)
        if clamped > stripCount && clamped > 1 {
            stripCount = clamped
            hasUnresolvedGap = false
            if state == .pausedByGap {
                state = .manual
            } else if state == .running {
                progressedSinceLastPulse = true
                stallPulseCount = 0
            }
        } else if clamped > stripCount {
            stripCount = clamped
        }
    }

    /// Records a coverage-gap state change from the stitcher.
    /// Entering a gap while running immediately pauses auto-scroll; clearing a gap returns `.pausedByGap` to `.manual`
    /// without unexpectedly resuming auto-scroll on its own.
    @discardableResult
    public mutating func recordCoverageGap(_ hasGap: Bool) -> ScrollingCaptureAutoScrollAction {
        guard state != .finishedAtBottom && state != .finishedAtLimit else { return .none }
        hasUnresolvedGap = hasGap
        if hasGap {
            guard state == .running else { return .none }
            state = .pausedByGap
            clearPulseTracking()
            return .stopInjecting
        } else {
            if state == .pausedByGap {
                state = .manual
            }
            return .none
        }
    }

    /// Records that the stitcher reached max strips or max output height.
    @discardableResult
    public mutating func recordLimitReached() -> ScrollingCaptureAutoScrollAction {
        guard state != .finishedAtBottom && state != .finishedAtLimit else { return .none }
        let wasRunning = (state == .running)
        state = .finishedAtLimit
        hasUnresolvedGap = false
        clearPulseTracking()
        return wasRunning ? .stopInjecting : .none
    }

    /// Resets the state machine for a new scrolling capture session.
    public mutating func reset() {
        state = .manual
        stallPulseCount = 0
        stripCount = 0
        hasUnresolvedGap = false
        clearPulseTracking()
    }

    private mutating func clearPulseTracking() {
        stallPulseCount = 0
        awaitingPulseResult = false
        progressedSinceLastPulse = false
    }
}
