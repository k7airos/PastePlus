import AppKit
import PastePlusCore
import CoreGraphics
import CoreMedia
import CoreVideo
import Foundation
import ScreenCaptureKit

/// Live region capture for long screenshots: SCStream frames → trusted non-overlapping strips.
@MainActor
final class ScrollingCaptureSession: NSObject, SCStreamOutput, SCStreamDelegate {
    enum SessionError: LocalizedError {
        case noDisplay
        case streamStartFailed(String)
        case cancelled

        var errorDescription: String? {
            switch self {
            case .noDisplay: return L("无法定位用于长截图的显示器。", "Could not locate display for scrolling capture.")
            case let .streamStartFailed(message): return message
            case .cancelled: return L("长截图已取消", "Scrolling capture cancelled")
            }
        }
    }

    private(set) var isRunning = false
    private(set) var stripCount = 0
    /// Estimated stitched height in pixels (viewport + appended deltas, approximate).
    private(set) var estimatedOutputHeight = 0
    private(set) var hasUnresolvedGap = false

    private var stream: SCStream?
    private var selection: ScreenshotRect = ScreenshotRect(x: 0, y: 0, width: 1, height: 1)
    private var screenFrame: CGRect = .zero
    private var captureWidth = 2
    private var captureHeight = 2

    private let sampleQueue = DispatchQueue(label: "local.pasteplus.scrollingcapture.sample")

    private final class FrameBuffer: @unchecked Sendable {
        let lock = NSLock()
        var running = false
        var streamID: ObjectIdentifier?
        var captureWidth = 2
        var captureHeight = 2
        var minInterval: TimeInterval = 0.1
        var lastSampleTime: TimeInterval = -1
        /// Stitches the frames. Touched only on `sampleQueue`.
        var accumulator: ScrollingCaptureAccumulator?
    }

    private let buffer = FrameBuffer()
    private var onStrip: ((Int, Int, ScrollingCapturePixelBuffer?) -> Void)?
    private var onCoverageGapChanged: ((_ hasGap: Bool) -> Void)?
    private var onLimit: (() -> Void)?
    private var onFailure: ((Error) -> Void)?
    private var sessionID = UUID()

    /// Start capturing the selection. Progress callbacks hop to MainActor.
    func start(
        selection: ScreenshotRect,
        screenFrame: CGRect,
        displayID: CGDirectDisplayID,
        onStrip: @escaping (
            _ stripCount: Int,
            _ estimatedHeight: Int,
            _ composeCanvas: ScrollingCapturePixelBuffer?
        ) -> Void,
        onCoverageGapChanged: @escaping (_ hasGap: Bool) -> Void,
        onLimit: @escaping () -> Void,
        onFailure: @escaping (Error) -> Void
    ) async throws {
        if isRunning {
            _ = await stop(export: false)
        }

        self.selection = selection.standardized
        self.screenFrame = screenFrame
        self.onStrip = onStrip
        self.onCoverageGapChanged = onCoverageGapChanged
        self.onLimit = onLimit
        self.onFailure = onFailure
        sessionID = UUID()
        isRunning = true
        stripCount = 0
        estimatedOutputHeight = 0
        hasUnresolvedGap = false

        let content: SCShareableContent
        do {
            content = try await SCShareableContent.excludingDesktopWindows(
                false,
                onScreenWindowsOnly: true
            )
        } catch {
            isRunning = false
            throw SessionError.streamStartFailed(error.localizedDescription)
        }

        guard let display = content.displays.first(where: { $0.displayID == displayID })
                ?? content.displays.first else {
            isRunning = false
            throw SessionError.noDisplay
        }

        let selfBID = Bundle.main.bundleIdentifier
        let excluded = content.applications.filter { $0.bundleIdentifier == selfBID }
        let filter = SCContentFilter(
            display: display,
            excludingApplications: excluded,
            exceptingWindows: []
        )

        let src = ScreenCaptureGeometry.sourceRect(
            selection: self.selection,
            screenFrame: (
                minX: Double(screenFrame.minX),
                minY: Double(screenFrame.minY),
                width: Double(screenFrame.width),
                height: Double(screenFrame.height)
            )
        )
        let scale = displayDisplayScale(displayID: displayID)
        let pixelW = max(2, Int((src.width * scale).rounded()) & ~1)
        let pixelH = max(2, Int((src.height * scale).rounded()) & ~1)
        captureWidth = pixelW
        captureHeight = pixelH

        armBuffer(captureWidth: pixelW, captureHeight: pixelH)

        let config = SCStreamConfiguration()
        config.width = pixelW
        config.height = pixelH
        config.minimumFrameInterval = CMTime(
            value: 1,
            timescale: CMTimeScale(max(ScrollingCapturePolicy.targetFPS, 1))
        )
        config.queueDepth = 6
        config.showsCursor = false
        config.pixelFormat = kCVPixelFormatType_32BGRA
        config.sourceRect = CGRect(x: src.x, y: src.y, width: max(1, src.width), height: max(1, src.height))
        config.captureResolution = .best

        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        do {
            try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: sampleQueue)
            self.stream = stream
            setStreamID(ObjectIdentifier(stream))
            try await stream.startCapture()
        } catch {
            self.stream = nil
            isRunning = false
            haltBuffer()
            throw SessionError.streamStartFailed(error.localizedDescription)
        }
    }

    /// Stop the stream and assemble the already-aligned strips exactly once.
    func stop(export: Bool) async -> ScrollingCaptureStitchResult? {
        haltBuffer()
        if let stream {
            self.stream = nil
            try? await stream.stopCapture()
        }
        isRunning = false
        onStrip = nil
        onCoverageGapChanged = nil
        onLimit = nil
        onFailure = nil

        let buffer = buffer
        return await withCheckedContinuation { continuation in
            // 排在最后一帧之后，拼接和释放都不占主线程。
            sampleQueue.async {
                let accumulator = buffer.accumulator
                buffer.accumulator = nil
                continuation.resume(returning: export ? accumulator?.compose() : nil)
            }
        }
    }

    func cancel() {
        Task { @MainActor in
            _ = await stop(export: false)
        }
    }

    // MARK: - SCStreamOutput

    nonisolated func stream(
        _ stream: SCStream,
        didOutputSampleBuffer sampleBuffer: CMSampleBuffer,
        of type: SCStreamOutputType
    ) {
        guard type == .screen,
              CMSampleBufferIsValid(sampleBuffer),
              let imageBuffer = sampleBuffer.imageBuffer else {
            return
        }
        acceptPixelBuffer(imageBuffer, streamID: ObjectIdentifier(stream))
    }

    nonisolated func stream(_ stream: SCStream, didStopWithError error: Error) {
        let stoppedID = ObjectIdentifier(stream)
        Task { @MainActor in
            guard self.stream.map(ObjectIdentifier.init) == stoppedID, self.isRunning else { return }
            self.stream = nil
            self.onFailure?(SessionError.streamStartFailed(error.localizedDescription))
        }
    }

    // MARK: - Private

    nonisolated private func acceptPixelBuffer(_ pixelBuffer: CVPixelBuffer, streamID: ObjectIdentifier) {
        let now = ProcessInfo.processInfo.systemUptime
        buffer.lock.lock()
        let running = buffer.running
        let expected = buffer.streamID
        let minInterval = buffer.minInterval
        let lastSample = buffer.lastSampleTime
        let captureW = buffer.captureWidth
        let captureH = buffer.captureHeight
        let isDue = lastSample < 0 || now - lastSample >= minInterval * 0.75
        if running, expected == streamID, isDue { buffer.lastSampleTime = now }
        buffer.lock.unlock()

        guard running, expected == streamID, isDue else { return }

        guard CVPixelBufferGetPixelFormatType(pixelBuffer) == kCVPixelFormatType_32BGRA,
              CVPixelBufferGetWidth(pixelBuffer) == captureW,
              CVPixelBufferGetHeight(pixelBuffer) == captureH,
              let accumulator = buffer.accumulator,
              let features = Self.makeFeatures(from: pixelBuffer) else {
            return
        }

        // Only decode full-res RGBA for frames that are going to be kept.
        let step = accumulator.accept(features) {
            Self.makeRGBA(from: pixelBuffer).map {
                ScrollingCapturePixelBuffer(width: captureW, height: captureH, rgba: $0)
            }
        }
        let count = accumulator.stripCount
        let height = accumulator.estimatedHeight
        let hasGap = accumulator.hasCoverageGap
        let preview = step == .kept || step == .limit ? accumulator.preview() : nil

        Task { @MainActor in
            guard self.stream.map(ObjectIdentifier.init) == streamID else { return }
            self.stripCount = count
            self.estimatedOutputHeight = height
            if let preview {
                self.onStrip?(count, height, preview)
            }
            if self.hasUnresolvedGap != hasGap {
                self.hasUnresolvedGap = hasGap
                self.onCoverageGapChanged?(hasGap)
            }
            if step == .limit {
                self.onLimit?()
            }
        }
    }

    nonisolated private func armBuffer(captureWidth: Int, captureHeight: Int) {
        buffer.lock.lock()
        buffer.running = true
        buffer.captureWidth = captureWidth
        buffer.captureHeight = captureHeight
        buffer.minInterval = 1.0 / Double(max(ScrollingCapturePolicy.targetFPS, 1))
        buffer.lastSampleTime = -1
        buffer.streamID = nil
        buffer.lock.unlock()
        let buffer = buffer
        sampleQueue.sync {
            buffer.accumulator = ScrollingCaptureAccumulator(width: captureWidth, height: captureHeight)
        }
    }

    nonisolated private func setStreamID(_ id: ObjectIdentifier) {
        buffer.lock.lock()
        buffer.streamID = id
        buffer.lock.unlock()
    }

    nonisolated private func haltBuffer() {
        buffer.lock.lock()
        buffer.running = false
        buffer.streamID = nil
        buffer.lock.unlock()
    }

    private func displayDisplayScale(displayID: CGDirectDisplayID) -> Double {
        if let screen = NSScreen.screens.first(where: {
            let key = NSDeviceDescriptionKey("NSScreenNumber")
            return ($0.deviceDescription[key] as? CGDirectDisplayID) == displayID
        }) {
            return Double(screen.backingScaleFactor)
        }
        return 2
    }

    /// Reads the frame in place; no full-resolution copy unless the frame is kept.
    nonisolated private static func makeFeatures(
        from pixelBuffer: CVPixelBuffer
    ) -> ScrollingCaptureFrameFeatures? {
        CVPixelBufferLockBaseAddress(pixelBuffer, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(pixelBuffer, .readOnly) }
        guard let base = CVPixelBufferGetBaseAddress(pixelBuffer) else { return nil }
        return ScrollingCaptureFrameFeatures(
            base: base,
            bytesPerRow: CVPixelBufferGetBytesPerRow(pixelBuffer),
            width: CVPixelBufferGetWidth(pixelBuffer),
            height: CVPixelBufferGetHeight(pixelBuffer),
            layout: .bgra
        )
    }

    @_optimize(speed)
    nonisolated private static func makeRGBA(from pixelBuffer: CVPixelBuffer) -> [UInt8]? {
        CVPixelBufferLockBaseAddress(pixelBuffer, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(pixelBuffer, .readOnly) }

        let width = CVPixelBufferGetWidth(pixelBuffer)
        let height = CVPixelBufferGetHeight(pixelBuffer)
        let bytesPerRow = CVPixelBufferGetBytesPerRow(pixelBuffer)
        guard width > 0, height > 0,
              let base = CVPixelBufferGetBaseAddress(pixelBuffer) else { return nil }

        // BGRA (little-endian 32PremultipliedFirst) → RGBA
        let byteCount = width * height * 4
        return [UInt8](unsafeUninitializedCapacity: byteCount) { dstBuf, initializedCount in
            guard let dst = dstBuf.baseAddress else {
                initializedCount = 0
                return
            }
            var di = 0
            for y in 0..<height {
                let row = base.advanced(by: y * bytesPerRow).assumingMemoryBound(to: UInt8.self)
                var s = 0
                for _ in 0..<width {
                    dst[di] = row[s + 2]
                    dst[di + 1] = row[s + 1]
                    dst[di + 2] = row[s]
                    dst[di + 3] = row[s + 3]
                    s += 4
                    di += 4
                }
            }
            initializedCount = byteCount
        }
    }
}

// MARK: - CGImage bridge

enum ScrollingCaptureImageBridge {
    static func cgImage(from buffer: ScrollingCapturePixelBuffer) -> CGImage? {
        let bytesPerRow = buffer.width * 4
        let cfData: CFData? = buffer.rgba.withUnsafeBytes { raw in
            guard let ptr = raw.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return nil }
            return CFDataCreate(kCFAllocatorDefault, ptr, raw.count)
        }
        let colorSpace = CGColorSpaceCreateDeviceRGB()
        let bitmapInfo = CGImageAlphaInfo.premultipliedLast.rawValue
        guard let cfData, let provider = CGDataProvider(data: cfData) else { return nil }
        return CGImage(
            width: buffer.width,
            height: buffer.height,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: bytesPerRow,
            space: colorSpace,
            bitmapInfo: CGBitmapInfo(rawValue: bitmapInfo),
            provider: provider,
            decode: nil,
            shouldInterpolate: false,
            intent: .defaultIntent
        )
    }
}
