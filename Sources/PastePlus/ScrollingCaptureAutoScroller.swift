import AppKit
import ApplicationServices
import CoreGraphics
import Foundation
import PastePlusCore

/// Controlled macOS auto-scroller for long screenshots.
/// - Checks Accessibility permission (`AXIsProcessTrusted()`) before starting.
/// - Injects synthetic downward `.pixel` scroll `CGEvent`s tagged with a private magic `eventSourceUserData`.
/// - Listens for real user input (mouse movement beyond threshold, clicks outside HUD, manual scroll, key presses)
///   and immediately notifies the controller to pause auto-scroll.
/// - Deterministically tears down all timers and event taps/monitors on `stop()` and `deinit`.
@MainActor
final class ScrollingCaptureAutoScroller {
    enum StartResult: Equatable {
        case started
        case missingAccessibilityPermission
        case failedToStart
    }

    /// Private magic tag attached to all synthetic events emitted by this auto-scroller ("PPAUTOSC").
    static let syntheticEventMagic: Int64 = 0x5050_4155_544F_5343
    /// Grace window after warping cursor out of the HUD button so stale pre-warp `mouseMoved` events don't false-pause.
    private static let mouseMoveSettleGrace: TimeInterval = 0.12

    private final class TapContext {
        weak var owner: ScrollingCaptureAutoScroller?
        init(owner: ScrollingCaptureAutoScroller) {
            self.owner = owner
        }
    }

    /// Holds main-thread-owned timers and system event hooks so `deinit` can deterministically tear them down
    /// under Swift 6 strict concurrency without accessing non-Sendable properties directly from `nonisolated deinit`.
    private final class ActiveResources: @unchecked Sendable {
        var initialDelayTimer: Timer?
        var pulseTimer: Timer?
        var eventTap: CFMachPort?
        var runLoopSource: CFRunLoopSource?
        var tapContextRef: Unmanaged<TapContext>?
        var fallbackMonitors: [Any] = []

        func tearDown() {
            initialDelayTimer?.invalidate()
            initialDelayTimer = nil
            pulseTimer?.invalidate()
            pulseTimer = nil

            if let tap = eventTap {
                CGEvent.tapEnable(tap: tap, enable: false)
                if let source = runLoopSource {
                    CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes)
                }
                CFMachPortInvalidate(tap)
                eventTap = nil
                runLoopSource = nil
            }
            if let ref = tapContextRef {
                ref.release()
                tapContextRef = nil
            }
            if !fallbackMonitors.isEmpty {
                fallbackMonitors.forEach(NSEvent.removeMonitor)
                fallbackMonitors.removeAll()
            }
        }
    }

    private(set) var isRunning = false
    private var hasPromptedAccessibility = false

    private var targetQuartzPoint: CGPoint = .zero
    private var anchorQuartzPoint: CGPoint = .zero
    private var startedAtUptime: TimeInterval = 0
    private var hudFrameProvider: (() -> CGRect?)?
    private var onPulse: (() -> Void)?
    private var onUserInterruption: (() -> Void)?

    private let resources = ActiveResources()

    deinit {
        let resources = self.resources
        if Thread.isMainThread {
            resources.tearDown()
        } else {
            DispatchQueue.main.async {
                resources.tearDown()
            }
        }
    }

    /// Reset per-scrolling-session prompt tracking when entering a new scrolling capture session.
    func resetSession() {
        stop()
        hasPromptedAccessibility = false
    }

    /// Starts auto-scroll pulse scheduling and real-user input interruption monitoring.
    func start(
        selection: ScreenshotRect,
        hudFrameProvider: @escaping () -> CGRect?,
        onPulse: @escaping () -> Void,
        onUserInterruption: @escaping () -> Void
    ) -> StartResult {
        stop()

        guard AXIsProcessTrusted() else {
            if !hasPromptedAccessibility {
                hasPromptedAccessibility = true
                let options = ["AXTrustedCheckOptionPrompt": true] as CFDictionary
                _ = AXIsProcessTrustedWithOptions(options)
            }
            return .missingAccessibilityPermission
        }

        let sel = selection.standardized
        let hudAppKitFrame = hudFrameProvider()
        let targetAppKit = ScrollingCaptureAutoScrollPolicy.safeTargetPoint(
            selectionMinX: sel.minX,
            selectionMinY: sel.minY,
            selectionWidth: sel.width,
            selectionHeight: sel.height,
            hudMinX: hudAppKitFrame.map { Double($0.minX) },
            hudMinY: hudAppKitFrame.map { Double($0.minY) },
            hudWidth: hudAppKitFrame.map { Double($0.width) },
            hudHeight: hudAppKitFrame.map { Double($0.height) }
        )
        let targetAppKitPoint = CGPoint(x: targetAppKit.x, y: targetAppKit.y)
        let targetQuartz = Self.quartzPoint(fromAppKit: targetAppKitPoint)
        self.targetQuartzPoint = targetQuartz
        self.hudFrameProvider = hudFrameProvider
        self.onPulse = onPulse
        self.onUserInterruption = onUserInterruption

        // Move the pointer inside the scrollable selection if it is currently outside the selection
        // or sitting on top of the HUD button that was just clicked.
        let currentAppKitMouse = NSEvent.mouseLocation
        let selectionAppKitRect = CGRect(x: sel.minX, y: sel.minY, width: sel.width, height: sel.height)
        let cursorOverHUD = hudAppKitFrame?.contains(currentAppKitMouse) ?? false
        if !selectionAppKitRect.contains(currentAppKitMouse) || cursorOverHUD {
            CGWarpMouseCursorPosition(targetQuartz)
            CGAssociateMouseAndMouseCursorPosition(boolean_t(1))
            self.anchorQuartzPoint = targetQuartz
        } else {
            self.anchorQuartzPoint = Self.quartzPoint(fromAppKit: currentAppKitMouse)
        }

        self.startedAtUptime = ProcessInfo.processInfo.systemUptime
        self.isRunning = true

        installInputMonitor()
        schedulePulseTimers()
        return .started
    }

    /// Injects a single controlled downward pixel scroll event at the target point inside the selection.
    @discardableResult
    func injectScrollDownPulse(viewportPoints: Double) -> Bool {
        guard isRunning else { return false }
        let stepPixels = ScrollingCaptureAutoScrollPolicy.macOSPixelStep(viewportPoints: viewportPoints)
        guard let source = CGEventSource(stateID: .combinedSessionState),
              let event = CGEvent(
                scrollWheelEvent2Source: source,
                units: .pixel,
                wheelCount: 1,
                wheel1: -stepPixels,
                wheel2: 0,
                wheel3: 0
              ) else {
            return false
        }
        event.location = targetQuartzPoint
        event.setIntegerValueField(.eventSourceUserData, value: Self.syntheticEventMagic)
        event.post(tap: .cgSessionEventTap)
        return true
    }

    /// Stops all timers, removes event taps/monitors, and clears callbacks. Safe to call repeatedly.
    func stop() {
        isRunning = false
        resources.tearDown()
        hudFrameProvider = nil
        onPulse = nil
        onUserInterruption = nil
    }

    // MARK: - Scheduling

    private func schedulePulseTimers() {
        let initial = Timer(
            timeInterval: ScrollingCaptureAutoScrollPolicy.initialPulseDelay,
            repeats: false
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.isRunning else { return }
                self.resources.initialDelayTimer = nil
                self.onPulse?()
                guard self.isRunning else { return }
                let repeating = Timer(
                    timeInterval: ScrollingCaptureAutoScrollPolicy.pulseInterval,
                    repeats: true
                ) { [weak self] _ in
                    MainActor.assumeIsolated {
                        guard let self, self.isRunning else { return }
                        self.onPulse?()
                    }
                }
                RunLoop.main.add(repeating, forMode: .common)
                self.resources.pulseTimer = repeating
            }
        }
        RunLoop.main.add(initial, forMode: .common)
        self.resources.initialDelayTimer = initial
    }

    // MARK: - Input Interruption Monitoring

    private func installInputMonitor() {
        let mask: CGEventMask =
            (1 << CGEventType.mouseMoved.rawValue)
            | (1 << CGEventType.leftMouseDragged.rawValue)
            | (1 << CGEventType.rightMouseDragged.rawValue)
            | (1 << CGEventType.otherMouseDragged.rawValue)
            | (1 << CGEventType.leftMouseDown.rawValue)
            | (1 << CGEventType.rightMouseDown.rawValue)
            | (1 << CGEventType.otherMouseDown.rawValue)
            | (1 << CGEventType.scrollWheel.rawValue)
            | (1 << CGEventType.keyDown.rawValue)

        let context = TapContext(owner: self)
        let retained = Unmanaged.passRetained(context)
        let callback: CGEventTapCallBack = { proxy, type, event, userInfo in
            guard let userInfo else { return Unmanaged.passUnretained(event) }
            let box = Unmanaged<TapContext>.fromOpaque(userInfo).takeUnretainedValue()
            MainActor.assumeIsolated {
                box.owner?.handleTapEvent(proxy: proxy, type: type, event: event)
            }
            return Unmanaged.passUnretained(event)
        }

        if let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .listenOnly,
            eventsOfInterest: mask,
            callback: callback,
            userInfo: retained.toOpaque()
        ), let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0) {
            resources.eventTap = tap
            resources.runLoopSource = source
            resources.tapContextRef = retained
            CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
            CGEvent.tapEnable(tap: tap, enable: true)
            return
        }

        retained.release()
        installFallbackNSEventMonitors()
    }

    private func handleTapEvent(proxy: CGEventTapProxy, type: CGEventType, event: CGEvent) {
        guard isRunning else { return }

        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let tap = resources.eventTap {
                CGEvent.tapEnable(tap: tap, enable: true)
            }
            return
        }

        // Ignore our own synthetic scroll / input events.
        if event.getIntegerValueField(.eventSourceUserData) == Self.syntheticEventMagic {
            return
        }

        switch type {
        case .mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged:
            let elapsed = ProcessInfo.processInfo.systemUptime - startedAtUptime
            guard elapsed >= Self.mouseMoveSettleGrace else { return }
            let location = event.location
            let dx = Double(location.x - anchorQuartzPoint.x)
            let dy = Double(location.y - anchorQuartzPoint.y)
            if ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: dx, dy: dy, scale: 1.0) {
                triggerUserInterruption()
            }

        case .leftMouseDown, .rightMouseDown, .otherMouseDown:
            if isPointerInsideHUD() {
                return
            }
            triggerUserInterruption()

        case .scrollWheel, .keyDown:
            triggerUserInterruption()

        default:
            break
        }
    }

    private func installFallbackNSEventMonitors() {
        let mask: NSEvent.EventTypeMask = [
            .mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged,
            .leftMouseDown, .rightMouseDown, .otherMouseDown,
            .scrollWheel, .keyDown
        ]

        if let global = NSEvent.addGlobalMonitorForEvents(matching: mask, handler: { [weak self] event in
            let eventType = event.type
            let userData = event.cgEvent?.getIntegerValueField(.eventSourceUserData) ?? 0
            let quartzLoc = event.cgEvent?.location
            Task { @MainActor [weak self] in
                self?.handleFallbackEvent(type: eventType, userData: userData, quartzLocation: quartzLoc)
            }
        }) {
            resources.fallbackMonitors.append(global)
        }

        if let local = NSEvent.addLocalMonitorForEvents(matching: mask, handler: { [weak self] event in
            let userData = event.cgEvent?.getIntegerValueField(.eventSourceUserData) ?? 0
            let quartzLoc = event.cgEvent?.location
            self?.handleFallbackEvent(type: event.type, userData: userData, quartzLocation: quartzLoc)
            return event
        }) {
            resources.fallbackMonitors.append(local)
        }
    }

    private func handleFallbackEvent(type: NSEvent.EventType, userData: Int64, quartzLocation: CGPoint?) {
        guard isRunning, userData != Self.syntheticEventMagic else { return }
        switch type {
        case .mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged:
            let elapsed = ProcessInfo.processInfo.systemUptime - startedAtUptime
            guard elapsed >= Self.mouseMoveSettleGrace else { return }
            let loc = quartzLocation ?? Self.quartzPoint(fromAppKit: NSEvent.mouseLocation)
            let dx = Double(loc.x - anchorQuartzPoint.x)
            let dy = Double(loc.y - anchorQuartzPoint.y)
            if ScrollingCaptureAutoScrollPolicy.exceedsMoveThreshold(dx: dx, dy: dy, scale: 1.0) {
                triggerUserInterruption()
            }
        case .leftMouseDown, .rightMouseDown, .otherMouseDown:
            if isPointerInsideHUD() { return }
            triggerUserInterruption()
        case .scrollWheel, .keyDown:
            triggerUserInterruption()
        default:
            break
        }
    }

    private func isPointerInsideHUD() -> Bool {
        guard let hudFrame = hudFrameProvider?() else { return false }
        return hudFrame.contains(NSEvent.mouseLocation)
    }

    private func triggerUserInterruption() {
        guard isRunning else { return }
        let callback = onUserInterruption
        stop()
        callback?()
    }

    // MARK: - Coordinate Conversion

    private static func quartzPoint(fromAppKit point: CGPoint) -> CGPoint {
        let primaryHeight = NSScreen.screens.first(where: { $0.frame.origin == .zero })?.frame.height
            ?? NSScreen.main?.frame.height
            ?? 0
        return CGPoint(
            x: point.x,
            y: CGFloat(ClotheslineDropPolicy.quartzY(fromAppKitY: Double(point.y), primaryScreenHeight: Double(primaryHeight)))
        )
    }
}
