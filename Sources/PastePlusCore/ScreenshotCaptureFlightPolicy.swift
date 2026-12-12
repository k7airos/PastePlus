import Foundation

/// Post-selection automatic action requested when starting a screenshot capture.
public enum ScreenshotCapturePostSelectionAction: String, Equatable, Sendable {
    case none
    case ocr
    case translate
    case record
}

/// Captures the latest user intent for an in-flight screenshot start request.
public struct ScreenshotCaptureIntent: Equatable, Sendable {
    public var postSelectionAction: ScreenshotCapturePostSelectionAction
    public var preset: ScreenshotQuickPreset?

    public var autoOpenOCR: Bool {
        get { postSelectionAction == .ocr }
        set { postSelectionAction = newValue ? .ocr : .none }
    }

    public init(
        postSelectionAction: ScreenshotCapturePostSelectionAction = .none,
        preset: ScreenshotQuickPreset? = nil
    ) {
        self.postSelectionAction = postSelectionAction
        self.preset = preset
    }

    public init(autoOpenOCR: Bool, preset: ScreenshotQuickPreset? = nil) {
        self.postSelectionAction = autoOpenOCR ? .ocr : .none
        self.preset = preset
    }
}

/// Decision returned when requesting to start a screenshot capture.
public enum ScreenshotCaptureStartDecision: Equatable, Sendable {
    case begin(token: UUID)
    case coalesced(activeToken: UUID)
}

/// Pure single-flight state machine that coalesces repeated screenshot triggers while capture is in progress.
public struct ScreenshotCaptureFlightState: Equatable, Sendable {
    public private(set) var activeToken: UUID?
    public private(set) var latestIntent: ScreenshotCaptureIntent?

    public init(activeToken: UUID? = nil, latestIntent: ScreenshotCaptureIntent? = nil) {
        self.activeToken = activeToken
        self.latestIntent = latestIntent
    }

    public var isInFlight: Bool {
        activeToken != nil
    }

    public mutating func requestStart(
        intent: ScreenshotCaptureIntent,
        token: UUID = UUID()
    ) -> ScreenshotCaptureStartDecision {
        if let active = activeToken {
            latestIntent = intent
            return .coalesced(activeToken: active)
        }
        activeToken = token
        latestIntent = intent
        return .begin(token: token)
    }

    public mutating func complete(token: UUID) -> ScreenshotCaptureIntent? {
        guard activeToken == token else { return nil }
        let intent = latestIntent
        activeToken = nil
        latestIntent = nil
        return intent
    }

    public mutating func finishIfMatching(token: UUID) {
        guard activeToken == token else { return }
        activeToken = nil
        latestIntent = nil
    }

    public mutating func cancel() {
        activeToken = nil
        latestIntent = nil
    }
}
