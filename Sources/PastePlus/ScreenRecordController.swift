import AppKit
import CoreGraphics
import Foundation
import PastePlusCore
import SwiftUI
import UniformTypeIdentifiers

/// 独立的区域录屏会话控制器。
///
/// 点击“开始录制”后即接管录屏红框、计时/停止浮条、自动运镜与文件导出，
/// 与 `ScreenshotCaptureController` 完全解耦，使录屏期间仍可正常发起区域截图、OCR、快速预设与贴图编辑。
@MainActor
final class ScreenRecordController: ObservableObject {
    @Published private(set) var phase: ScreenRecordOverlayPhase = .idle {
        didSet {
            let wasActive = oldValue != .idle
            let nowActive = phase != .idle
            if wasActive != nowActive {
                onActiveStateChanged?(nowActive)
            }
        }
    }
    @Published private(set) var recordElapsed: TimeInterval = 0
    @Published private(set) var recordRemaining: TimeInterval = 0
    @Published private(set) var recordTotalDuration: TimeInterval = ScreenRecordSettings.defaultDurationSeconds
    @Published private(set) var recordCountdownValue: Int?
    @Published private(set) var statusMessage: String?
    /// 开启按键显示但未授予输入监控/辅助功能权限时，在录屏浮条上给出一次性温和提示。
    @Published private(set) var keyCaptureWarning: String?
    /// 保存框被取消后录像仍在临时目录，浮条停在“未保存”状态等用户决定。
    @Published private(set) var isAwaitingSave = false
    /// 浮条正在显示「继续 / 停止并保存 / 丢弃」三选确认。
    @Published private(set) var isConfirmingExit = false
    @Published var exitConfirmationFocus: PanelConfirmationChoice = .cancel

    var onActiveStateChanged: ((Bool) -> Void)?
    /// 弹出录屏保存对话框时若当前正好开着 `.screenSaver` 截图遮罩，先临时降层以免盖住 `NSSavePanel`。
    var suspendScreenshotOverlayForModalDialog: (() -> (() -> Void))?

    var isActive: Bool { phase != .idle }
    var hasActiveSavePanel: Bool { activeSavePanel != nil }

    /// 录制中真正全局生效的停止键：再按一次区域录屏快捷键。未设置时浮条不标任何按键。
    var globalStopShortcut: String? {
        guard let hotKey = appState?.settings.recordScreenshotHotKey, hotKey.isAssigned else { return nil }
        return hotKey.displayString
    }

    var hudMaxWidth: CGFloat {
        max(360, (activeScreen(for: selection)?.visibleFrame.width ?? 800) - 48)
    }

    /// 录屏自身浮层窗口（选区红框、顶部计时条、倒计时数字），从录屏流与新截图画面中排除。
    var chromeWindowIDs: [CGWindowID] {
        [hudPanel, framePanel, countdownPanel].compactMap { window in
            guard let window, window.windowNumber > 0 else { return nil }
            return CGWindowID(window.windowNumber)
        }
    }

    private weak var appState: AppState?
    private var selection: ScreenshotRect = ScreenshotRect(x: 0, y: 0, width: 1, height: 1)
    private var activeSettings: ScreenRecordSettings = .default
    private var recordSession: ScreenRecordSession?
    private var recordOverlay = ScreenRecordInputOverlay()
    private var pendingRecordingResult: ScreenRecordSession.Result?
    private var autoZoomPrerender: Task<URL, Error>?
    private var recordPrepareTask: Task<Void, Never>?
    private var recordExportTask: Task<Void, Never>?
    private var recordingSessionID = UUID()
    private var framePanel: NSPanel?
    private var hudPanel: NSPanel?
    private var hudHostingView: NSView?
    private var countdownPanel: NSPanel?
    private var countdownHosting: NSHostingView<RecordCountdownView>?
    private var activeSavePanel: NSSavePanel?
    private var localKeyMonitor: Any?
    private var isTerminating = false

    func configure(appState: AppState) {
        self.appState = appState
        recoverRecordingsFromLastQuit()
    }

    func startRecording(
        selection: ScreenshotRect,
        screenFrame: CGRect,
        displayID: CGDirectDisplayID,
        settings: ScreenRecordSettings
    ) {
        guard phase == .idle, activeSavePanel == nil else { return }

        var sanitized = settings
        sanitized.durationSeconds = ScreenRecordSettings.clampDuration(
            settings.durationSeconds,
            format: settings.exportFormat
        )
        self.selection = selection.standardized
        self.activeSettings = sanitized

        recordElapsed = 0
        recordTotalDuration = sanitized.isUnlimited ? 0 : sanitized.durationSeconds
        recordRemaining = sanitized.isUnlimited ? 0 : sanitized.durationSeconds
        recordCountdownValue = nil
        statusMessage = nil
        keyCaptureWarning = nil
        let sessionID = UUID()
        let showKeyHUD = sanitized.showKeyHUD
        recordingSessionID = sessionID
        recordOverlay.onKeyCaptureUnavailable = { [weak self] in
            guard let self, self.recordingSessionID == sessionID, showKeyHUD else { return }
            self.keyCaptureWarning = L(
                "未授予输入监控权限，仅显示本应用按键",
                "Input Monitoring not granted; other apps' keys won't appear"
            )
            let warningSessionID = sessionID
            Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 5_000_000_000)
                guard let self, self.recordingSessionID == warningSessionID else { return }
                self.keyCaptureWarning = nil
            }
        }
        phase = sanitized.countdownEnabled ? .countdown : .recording

        installKeyMonitor()
        showRegionFrame(selection: self.selection)
        // 浮条不抢焦点：用户开录后立刻打字，按键应进入被录的应用。
        showHUDPanel()
        refreshChrome()

        recordPrepareTask?.cancel()
        recordPrepareTask = Task { @MainActor [weak self] in
            guard let self else { return }
            do {
                if sanitized.countdownEnabled {
                    self.phase = .countdown
                    self.refreshChrome()
                    for n in stride(from: ScreenRecordSettings.countdownSeconds, through: 1, by: -1) {
                        try Task.checkCancellation()
                        self.recordCountdownValue = n
                        self.refreshChrome()
                        try await Task.sleep(nanoseconds: 1_000_000_000)
                        guard self.recordingSessionID == sessionID else {
                            throw CancellationError()
                        }
                    }
                    self.recordCountdownValue = nil
                    self.hideCountdownPanel()
                    self.refreshChrome()
                }

                try Task.checkCancellation()
                guard self.recordingSessionID == sessionID else {
                    throw CancellationError()
                }
                let playedStart = SoundFeedbackManager.shared.play(.recordingStart)
                if playedStart {
                    try await Task.sleep(nanoseconds: 120_000_000)
                    try Task.checkCancellation()
                    guard self.recordingSessionID == sessionID else {
                        throw CancellationError()
                    }
                }
                SoundFeedbackManager.shared.setRecordingSuppressed(true)
                defer { SoundFeedbackManager.shared.setRecordingSuppressed(false) }

                self.phase = .recording
                self.recordElapsed = 0
                self.recordRemaining = sanitized.isUnlimited ? 0 : sanitized.durationSeconds
                self.refreshChrome()

                let session = ScreenRecordSession()
                self.recordSession = session
                let result = try await session.start(
                    selection: self.selection,
                    screenFrame: screenFrame,
                    displayID: displayID,
                    excludedWindowIDs: self.chromeWindowIDs,
                    settings: sanitized,
                    overlay: self.recordOverlay,
                    accent: ScreenRecordAccent(PanelDesign.nsAccent),
                    onProgress: { [weak self] elapsed, remaining in
                        guard let self, self.recordingSessionID == sessionID else { return }
                        self.recordElapsed = elapsed
                        self.recordRemaining = remaining
                    }
                )
                guard self.recordingSessionID == sessionID else {
                    self.discardRecordingResult(result)
                    return
                }
                SoundFeedbackManager.shared.setRecordingSuppressed(false)
                SoundFeedbackManager.shared.play(.recordingStop)
                self.pendingRecordingResult = result
                if self.isTerminating {
                    // 退出流程接手落盘：不跑自动运镜，也不弹保存框。
                    self.phase = .exporting
                    return
                }
                if result.autoZoom == nil {
                    Self.logAutoZoomPlan(result.telemetry, settings: sanitized)
                } else if let mp4Temp = result.mp4TempURL {
                    self.autoZoomPrerender = Task { @MainActor [weak self] in
                        guard let self else { throw CancellationError() }
                        return try await self.applyAutoZoomIfNeeded(
                            result.autoZoom,
                            to: mp4Temp,
                            sessionID: sessionID
                        )
                    }
                }
                if !sanitized.isUnlimited {
                    self.recordElapsed = min(max(self.recordElapsed, 0), self.recordTotalDuration)
                }
                self.recordRemaining = 0
                self.phase = .exporting
                self.isConfirmingExit = false
                if result.stoppedDueToLowDiskSpace {
                    let title = L("磁盘空间不足，已自动停止录屏", "Low Disk Space — Recording Stopped")
                    let body = L(
                        "可用磁盘空间低于 500 MB，已保存已录制内容。",
                        "Available disk space dropped below 500 MB. Exporting what was recorded."
                    )
                    self.statusMessage = title
                    self.appState?.permissionMessage = "\(title)：\(body)"
                    AppNotificationCenter.shared.post(
                        id: "local.pasteplus.record.lowDiskSpace",
                        title: title,
                        body: body,
                        category: .screenshot
                    )
                }
                self.refreshChrome()
                self.finishRecordingExport(settings: sanitized, sessionID: sessionID)
            } catch is CancellationError {
                guard self.recordingSessionID == sessionID else { return }
                self.tearDown()
            } catch {
                guard self.recordingSessionID == sessionID else { return }
                if self.isTerminating,
                   case let ScreenRecordSession.SessionError.streamEndedEarly(_, path) = error,
                   path.hasSuffix(".mp4") {
                    ScreenRecordRecovery.stash(
                        video: URL(fileURLWithPath: path),
                        spool: nil,
                        framesPerSecond: sanitized.framesPerSecond,
                        outputDirectory: ScreenRecordExporter.resolvedOutputDirectory(settings: sanitized)
                    )
                }
                let message = L("录屏失败：\(error.localizedDescription)", "Recording failed: \(error.localizedDescription)")
                self.reportFailure(title: L("录屏失败", "Recording Failed"), message: message)
                self.tearDown()
            }
        }
    }

    func stopRecordingEarly() {
        guard phase == .recording else { return }
        recordSession?.stopAndExport()
    }

    /// 浮条 ✕ 或聚焦时按 Esc：录满 1 秒后先确认，导出中不可取消。
    func requestCancel() {
        switch ScreenRecordExitPolicy.cancelAction(
            phase: phase,
            elapsed: recordElapsed,
            isAwaitingSave: isAwaitingSave
        ) {
        case .discard:
            tearDown()
        case .confirm:
            exitConfirmationFocus = .cancel
            isConfirmingExit = true
            hudPanel?.makeKey()
        case .ignore:
            break
        }
    }

    func dismissExitConfirmation() {
        guard isConfirmingExit else { return }
        isConfirmingExit = false
        // 把键盘焦点还给被录的应用；窗口号不变，仍在录制画面之外。
        hudPanel?.orderOut(nil)
        hudPanel?.orderFrontRegardless()
    }

    func saveFromExitConfirmation() {
        dismissExitConfirmation()
        if isAwaitingSave {
            saveAgain()
        } else {
            stopRecordingEarly()
        }
    }

    func discardRecording() {
        tearDown()
    }

    func saveAgain() {
        guard isAwaitingSave else { return }
        isAwaitingSave = false
        exportRecordedFrames(format: activeSettings.exportFormat, preferredURL: nil, sessionID: recordingSessionID)
    }

    // MARK: - Quit

    private var terminationAction: ScreenRecordTerminationPolicy.Action {
        ScreenRecordTerminationPolicy.action(
            phase: phase,
            hasCaptureSession: recordSession != nil,
            hasUnsavedResult: pendingRecordingResult != nil
        )
    }

    /// 有录像还没落盘时，应用要先保存再退出。
    var needsSaveBeforeTermination: Bool { terminationAction.delaysTermination }

    /// 停止录制并把内容写进录屏输出目录。最多等 `saveTimeout`，来不及的留给下次启动。
    func saveBeforeTermination() async {
        let action = terminationAction
        guard action.delaysTermination else { return }
        isTerminating = true
        let deadline = Date().addingTimeInterval(ScreenRecordTerminationPolicy.saveTimeout)
        if action == .stopAndSave {
            statusMessage = L("正在保存录屏，完成后退出…", "Saving the recording before quitting…")
            recordSession?.skipsAudioMixdown = true
            recordSession?.stopAndExport()
            // 给落盘留几秒余量。
            while pendingRecordingResult == nil, phase != .idle, deadline.timeIntervalSinceNow > 3 {
                try? await Task.sleep(nanoseconds: 50_000_000)
            }
        }
        guard let result = pendingRecordingResult else {
            if let unmixed = recordSession?.unmixedRecordingURL {
                stashForNextLaunch(video: unmixed, spool: nil)
            }
            return
        }
        // 让进行中的导出和保存框收手；它们看到会话已换就不再碰这份录像。
        recordingSessionID = UUID()
        let savePanel = activeSavePanel
        activeSavePanel = nil
        savePanel?.cancel(nil)
        recordExportTask?.cancel()
        recordExportTask = nil
        cancelAutoZoomPrerender()
        pendingRecordingResult = nil
        let saved = await ScreenRecordRecovery.save(
            video: result.mp4TempURL,
            spool: result.gifSpool,
            framesPerSecond: min(activeSettings.framesPerSecond, ScreenRecordSettings.gifMaxFPS),
            outputDirectory: ScreenRecordExporter.resolvedOutputDirectory(settings: activeSettings),
            deadline: deadline
        )
        if let saved {
            notifyRecovery(title: L("录屏已在退出前保存", "Recording Saved Before Quitting"), body: saved.path)
        }
        tearDown()
    }

    /// 系统直接走到终止回调时的兜底：只做瞬间完成的移动，不在这里编码。
    func cancelForTermination() {
        if let result = pendingRecordingResult {
            cancelAutoZoomPrerender()
            pendingRecordingResult = nil
            stashForNextLaunch(video: result.mp4TempURL, spool: result.gifSpool)
        }
        tearDown()
    }

    private func stashForNextLaunch(video: URL?, spool: ScreenRecordFrameSpoolResult?) {
        ScreenRecordRecovery.stash(
            video: video,
            spool: spool,
            framesPerSecond: min(activeSettings.framesPerSecond, ScreenRecordSettings.gifMaxFPS),
            outputDirectory: ScreenRecordExporter.resolvedOutputDirectory(settings: activeSettings)
        )
    }

    private func recoverRecordingsFromLastQuit() {
        Task { @MainActor [weak self] in
            for outcome in await ScreenRecordRecovery.recoverPending() {
                switch outcome {
                case let .saved(url):
                    self?.notifyRecovery(title: L("已找回上次未保存的录屏", "Recovered an Unsaved Recording"), body: url.path)
                case let .kept(folder):
                    self?.notifyRecovery(
                        title: L("上次的录屏没能生成视频", "Last Recording Couldn't Be Converted"),
                        body: L("原始内容保留在 \(folder.path)", "Raw content is kept at \(folder.path)")
                    )
                }
            }
        }
    }

    private func notifyRecovery(title: String, body: String) {
        reportFailure(title: title, message: "\(title)：\(body)")
    }

    func handleKey(_ event: NSEvent) -> Bool {
        guard activeSavePanel == nil,
              PanelEventRouting.accepts(event, in: hudPanel),
              !PanelEventRouting.hasMarkedText(in: hudPanel),
              phase != .idle,
              !event.modifierFlags.contains(.command) else {
            return false
        }
        if isConfirmingExit {
            handleExitConfirmationKey(event)
            return true
        }
        guard !event.isARepeat else { return true }
        switch event.keyCode {
        case 53: // Escape
            requestCancel()
        case 49: // Space — stop and export
            stopRecordingEarly()
        default:
            break
        }
        return true
    }

    private func handleExitConfirmationKey(_ event: NSEvent) {
        let choices: [PanelConfirmationChoice] = [.cancel, .secondary, .confirm]
        let index = choices.firstIndex(of: exitConfirmationFocus) ?? 0
        switch event.keyCode {
        case 123:
            exitConfirmationFocus = choices[(index + choices.count - 1) % choices.count]
        case 124:
            exitConfirmationFocus = choices[(index + 1) % choices.count]
        case 48:
            let step = event.modifierFlags.contains(.shift) ? choices.count - 1 : 1
            exitConfirmationFocus = choices[(index + step) % choices.count]
        case 53 where !event.isARepeat:
            dismissExitConfirmation()
        case 36, 76, 49:
            guard !event.isARepeat else { return }
            switch exitConfirmationFocus {
            case .cancel: dismissExitConfirmation()
            case .secondary: saveFromExitConfirmation()
            case .confirm: discardRecording()
            }
        default:
            break
        }
    }

    // MARK: - Chrome windows

    private func installKeyMonitor() {
        removeKeyMonitor()
        localKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { [weak self] event in
            self?.handleKey(event) == true ? nil : event
        }
    }

    private func removeKeyMonitor() {
        if let localKeyMonitor {
            NSEvent.removeMonitor(localKeyMonitor)
            self.localKeyMonitor = nil
        }
    }

    private func activeScreen(for rect: ScreenshotRect) -> NSScreen? {
        let mid = NSPoint(x: rect.midX, y: rect.midY)
        return NSScreen.screens.first(where: { $0.frame.contains(mid) }) ?? NSScreen.main ?? NSScreen.screens.first
    }

    private func showRegionFrame(selection: ScreenshotRect) {
        framePanel?.orderOut(nil)
        framePanel?.close()

        let pad: CGFloat = 3
        let sel = selection.standardized
        let frame = NSRect(
            x: sel.minX - pad,
            y: sel.minY - pad,
            width: max(4, sel.width + pad * 2),
            height: max(4, sel.height + pad * 2)
        )
        let border = NSPanel(
            contentRect: frame,
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        border.isOpaque = false
        border.backgroundColor = .clear
        border.hasShadow = false
        border.level = .statusBar
        border.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        border.hidesOnDeactivate = false
        border.ignoresMouseEvents = true
        border.becomesKeyOnlyIfNeeded = true

        let hosting = NSHostingView(rootView: RecordRegionFrameView())
        hosting.frame = NSRect(origin: .zero, size: frame.size)
        border.contentView = hosting
        framePanel = border
        border.orderFrontRegardless()
    }

    /// 浮条随内容伸缩：顶边与水平中心保持不动。
    func hudContentSizeChanged(_ size: CGSize) {
        guard let panel = hudPanel, size.width > 1, size.height > 1 else { return }
        let frame = panel.frame
        let next = NSRect(
            x: (frame.midX - ceil(size.width) / 2).rounded(),
            y: frame.maxY - ceil(size.height),
            width: ceil(size.width),
            height: ceil(size.height)
        )
        guard next != frame else { return }
        panel.setFrame(next, display: true)
        panel.invalidateShadow()
    }

    private func showHUDPanel() {
        hudPanel?.orderOut(nil)
        hudPanel?.close()

        let hudSize = NSSize(width: 360, height: 56)
        let screen = activeScreen(for: selection)
        let visible = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 800, height: 600)
        let origin = NSPoint(
            x: visible.midX - hudSize.width / 2,
            y: visible.maxY - hudSize.height - 24
        )
        let panel = RecordHUDPanel(
            contentRect: NSRect(origin: origin, size: hudSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        panel.isMovableByWindowBackground = true
        panel.hidesOnDeactivate = false
        panel.becomesKeyOnlyIfNeeded = false
        panel.ignoresMouseEvents = false
        panel.appearance = PanelTheme.nsAppearance

        let root = RecordSessionHUDView(controller: self)
        let hosting = FirstMouseHostingView(rootView: root)
        hosting.sizingOptions = []
        hosting.appearance = PanelTheme.nsAppearance
        hosting.frame = NSRect(origin: .zero, size: hudSize)
        panel.contentView = hosting
        hudHostingView = hosting
        hudPanel = panel
        panel.orderFrontRegardless()
    }

    private func refreshChrome() {
        updateCountdownPanel()
    }

    private func updateCountdownPanel() {
        guard let value = recordCountdownValue else {
            hideCountdownPanel()
            return
        }
        let sel = selection.standardized
        let size = NSSize(width: 120, height: 120)
        let origin = NSPoint(
            x: sel.midX - size.width / 2,
            y: sel.midY - size.height / 2
        )
        if countdownPanel == nil {
            let panel = NSPanel(
                contentRect: NSRect(origin: origin, size: size),
                styleMask: [.borderless, .nonactivatingPanel],
                backing: .buffered,
                defer: false
            )
            panel.isOpaque = false
            panel.backgroundColor = .clear
            panel.hasShadow = false
            panel.level = .statusBar
            panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
            panel.hidesOnDeactivate = false
            panel.ignoresMouseEvents = true
            let hosting = NSHostingView(rootView: RecordCountdownView(value: value))
            hosting.frame = NSRect(origin: .zero, size: size)
            panel.contentView = hosting
            countdownHosting = hosting
            countdownPanel = panel
            panel.orderFrontRegardless()
        } else {
            countdownPanel?.setFrame(NSRect(origin: origin, size: size), display: true)
            countdownHosting?.rootView = RecordCountdownView(value: value)
            countdownPanel?.orderFrontRegardless()
        }
    }

    private func hideCountdownPanel() {
        countdownPanel?.orderOut(nil)
        countdownPanel?.close()
        countdownPanel = nil
        countdownHosting = nil
    }

    private func hideRecordingChrome() {
        recordCountdownValue = nil
        hideCountdownPanel()
        framePanel?.orderOut(nil)
        framePanel?.close()
        framePanel = nil
        hudPanel?.orderOut(nil)
        hudPanel?.close()
        hudPanel = nil
        hudHostingView = nil
    }

    private func tearDown() {
        SoundFeedbackManager.shared.setRecordingSuppressed(false)
        recordingSessionID = UUID()
        let savePanel = activeSavePanel
        activeSavePanel = nil
        savePanel?.cancel(nil)
        recordExportTask?.cancel()
        recordExportTask = nil
        recordPrepareTask?.cancel()
        recordPrepareTask = nil
        recordSession?.cancel()
        recordSession = nil
        recordOverlay.onKeyCaptureUnavailable = nil
        recordOverlay.stop()
        recordOverlay.discardHistory()
        cancelAutoZoomPrerender()
        discardRecordingResult(pendingRecordingResult)
        pendingRecordingResult = nil
        removeKeyMonitor()
        hideRecordingChrome()
        statusMessage = nil
        keyCaptureWarning = nil
        isAwaitingSave = false
        isConfirmingExit = false
        phase = .idle
    }

    // MARK: - Auto-zoom & export

    private static func logAutoZoomPlan(_ telemetry: ScreenRecordTelemetry?, settings: ScreenRecordSettings) {
        guard let telemetry else { return }
        let intensity = settings.autoZoomIntensity
        let sensitivity = settings.autoZoomSensitivity
        let fps = settings.framesPerSecond
        Task.detached(priority: .utility) {
            let plan = ScreenRecordAutoZoom.plan(
                telemetry: telemetry,
                intensity: intensity,
                framesPerSecond: fps,
                tuning: sensitivity.tuning
            )
            let clicks = telemetry.events.filter { $0.kind == .mouseDown }.count
            DiagnosticLogger.info(
                .screenshot,
                "record autoZoom duration=\(String(format: "%.1f", telemetry.duration))"
                    + " size=\(Int(telemetry.selectionWidth))x\(Int(telemetry.selectionHeight))"
                    + " cursor=\(telemetry.cursor.count) clicks=\(clicks)"
                    + " intensity=\(intensity.rawValue) sensitivity=\(sensitivity.rawValue)"
                    + " \(plan.summary)"
            )
        }
    }

    private static var autoZoomWaitingLines: [String] {
        [
            L("正在打磨你的大师运镜", "Polishing your camera moves"),
            L("镜头师傅正在赶来，请稍等", "Framing the shot, hang tight"),
            L("正在给每次点击安排特写", "Adding close-ups for every click"),
            L("摄影指导已就位，马上开拍", "Setting up the director's cut"),
            L("运镜正在排练推拉摇移", "Rehearsing pans and zooms"),
            L("正在把重点拍出电影感", "Giving the highlights a cinematic touch"),
            L("导演喊了声“再来一条”，快好了", "One last take — almost ready")
        ]
    }

    private func applyAutoZoomIfNeeded(
        _ source: ScreenRecordAutoZoomSource?,
        to video: URL,
        sessionID: UUID
    ) async throws -> URL {
        guard let source else { return video }
        let plan = await Task.detached(priority: .userInitiated) {
            ScreenRecordAutoZoom.plan(
                telemetry: source.telemetry,
                intensity: source.intensity,
                framesPerSecond: source.framesPerSecond,
                tuning: source.sensitivity.tuning
            )
        }.value
        let telemetry = source.telemetry
        let clicks = telemetry.events.filter { $0.kind == .mouseDown }.count
        DiagnosticLogger.info(
            .screenshot,
            "record autoZoom duration=\(String(format: "%.1f", telemetry.duration))"
                + " size=\(Int(telemetry.selectionWidth))x\(Int(telemetry.selectionHeight))"
                + " output=\(source.outputWidth)x\(source.outputHeight)"
                + " cursor=\(telemetry.cursor.count) clicks=\(clicks)"
                + " intensity=\(source.intensity.rawValue) sensitivity=\(source.sensitivity.rawValue)"
                + " \(plan.summary)"
        )
        guard !plan.isIdentity || source.hasOverlays else { return video }
        try Task.checkCancellation()

        let output = FileManager.default.temporaryDirectory
            .appendingPathComponent("PastePlus-AutoZoom-\(UUID().uuidString).mp4")
        let label = plan.isIdentity
            ? L("正在合成画面", "Compositing frames")
            : Self.autoZoomWaitingLines.randomElement() ?? L("正在生成运镜", "Rendering auto-zoom")
        statusMessage = "\(label)…"
        let started = ProcessInfo.processInfo.systemUptime
        do {
            try await ScreenRecordAutoZoomRenderer.render(
                input: video,
                output: output,
                track: plan.track,
                source: source,
                onProgress: { [weak self] progress in
                    Task { @MainActor [weak self] in
                        guard let self, self.recordingSessionID == sessionID else { return }
                        self.statusMessage = "\(label)… \(Int(progress * 100))%"
                    }
                }
            )
            DiagnosticLogger.info(
                .screenshot,
                "record autoZoom rendered seconds=\(String(format: "%.1f", ProcessInfo.processInfo.systemUptime - started))"
            )
            return output
        } catch is CancellationError {
            throw CancellationError()
        } catch {
            DiagnosticLogger.error(.screenshot, "record autoZoom failed=\(error.localizedDescription)")
            appState?.permissionMessage = L("自动运镜失败，已导出原始录屏。", "Auto-zoom failed; exported the original recording instead.")
            return video
        }
    }

    private func finishRecordingExport(settings: ScreenRecordSettings, sessionID: UUID) {
        let format = settings.exportFormat
        if settings.canAutoSaveWithoutPrompt {
            let directory = ScreenRecordExporter.resolvedOutputDirectory(settings: settings)
            do {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            } catch {
                exportRecordedFrames(format: format, preferredURL: nil, sessionID: sessionID)
                return
            }
            let url = ScreenRecordExporter.makeOutputURL(
                directory: directory,
                format: format,
                timestamp: formattedTimestamp()
            )
            exportRecordedFrames(format: format, preferredURL: url, sessionID: sessionID)
        } else {
            exportRecordedFrames(format: format, preferredURL: nil, sessionID: sessionID)
        }
    }

    private func exportRecordedFrames(
        format: ScreenRecordFileFormat,
        preferredURL: URL?,
        sessionID: UUID
    ) {
        guard recordingSessionID == sessionID, let result = pendingRecordingResult else {
            reportFailure(
                title: L("录屏导出失败", "Recording Export Failed"),
                message: L("没有可导出的内容。", "Nothing to export.")
            )
            tearDown()
            return
        }
        let fps = activeSettings.framesPerSecond
        let mp4Temp = result.mp4TempURL
        let gifSpool = result.gifSpool

        if format == .mp4, mp4Temp == nil {
            reportFailure(
                title: L("录屏导出失败", "Recording Export Failed"),
                message: L("没有可导出的视频。", "No video to export.")
            )
            tearDown()
            return
        }
        if format == .gif, gifSpool == nil {
            reportFailure(
                title: L("录屏导出失败", "Recording Export Failed"),
                message: L("没有可导出的帧。", "No frames to export.")
            )
            tearDown()
            return
        }

        let write: (URL) -> Void = { [weak self] url in
            guard let self else { return }
            guard self.recordingSessionID == sessionID else {
                self.discardRecordingResult(result)
                return
            }
            if self.hudPanel == nil {
                self.showHUDPanel()
            }
            self.statusMessage = L("正在保存…", "Saving…")
            self.recordExportTask = Task { @MainActor [weak self] in
                guard let self else { return }
                var renderedTemp: URL?
                do {
                    switch format {
                    case .mp4:
                        guard let mp4Temp else {
                            throw ScreenRecordSession.SessionError.noFrames
                        }
                        let finishedTemp = try await self.finishAutoZoom(
                            result.autoZoom,
                            to: mp4Temp,
                            sessionID: sessionID
                        )
                        if finishedTemp != mp4Temp {
                            renderedTemp = finishedTemp
                        }
                        try await ScreenRecordExporter.installFinishedFileOffMain(
                            from: finishedTemp,
                            to: url,
                            onProgress: { [weak self] progress in
                                Task { @MainActor [weak self] in
                                    guard let self, self.recordingSessionID == sessionID else { return }
                                    self.statusMessage = L("正在保存视频… \(Int(progress * 100))%", "Saving video… \(Int(progress * 100))%")
                                }
                            }
                        )
                        if renderedTemp != nil {
                            renderedTemp = nil
                            try? FileManager.default.removeItem(at: mp4Temp)
                        }
                    case .gif:
                        guard let gifSpool else {
                            throw ScreenRecordSession.SessionError.noFrames
                        }
                        try await ScreenRecordExporter.exportGIF(
                            spool: gifSpool,
                            fps: min(fps, ScreenRecordSettings.gifMaxFPS),
                            to: url,
                            onProgress: { [weak self] progress in
                                Task { @MainActor [weak self] in
                                    guard let self, self.recordingSessionID == sessionID else { return }
                                    self.statusMessage = L("正在保存 GIF… \(Int(progress * 100))%", "Saving GIF… \(Int(progress * 100))%")
                                }
                            }
                        )
                        await ScreenRecordExporter.discardSpool(gifSpool)
                    }
                    // 会话已被拆掉时也保留写好的成品；临时文件由拆除方处理。
                    guard self.recordingSessionID == sessionID else { return }
                    self.pendingRecordingResult = nil
                    self.recordExportTask = nil
                    self.recordSession = nil
                    self.tearDown()
                    NSWorkspace.shared.activateFileViewerSelecting([url])
                } catch {
                    self.recordExportTask = nil
                    if let renderedTemp {
                        try? FileManager.default.removeItem(at: renderedTemp)
                    }
                    guard self.recordingSessionID == sessionID else { return }
                    // Keep temp output at recoveryPath for user recovery; clear pendingRecordingResult before tearDown so it isn't deleted.
                    self.pendingRecordingResult = nil
                    let recoveryPath = result.mp4TempURL?.path ?? result.gifSpool?.directory.path
                    let message = recoveryPath.map {
                        L("导出失败：\(error.localizedDescription)。临时文件保留在 \($0)", "Export failed: \(error.localizedDescription). Temporary file kept at \($0)")
                    } ?? L("导出失败：\(error.localizedDescription)", "Export failed: \(error.localizedDescription)")
                    self.reportFailure(title: L("录屏导出失败", "Recording Export Failed"), message: message)
                    self.tearDown()
                }
            }
        }

        if let preferredURL {
            write(preferredURL)
            return
        }

        hideRecordingChrome()
        phase = .exporting
        let restoreOverlay = suspendScreenshotOverlayForModalDialog?()

        let savePanel = NSSavePanel()
        activeSavePanel = savePanel
        savePanel.allowedContentTypes = [ScreenRecordExporter.contentType(for: format)]
        savePanel.canCreateDirectories = true
        savePanel.isExtensionHidden = false
        savePanel.nameFieldStringValue = ScreenRecordExporter.exportFileName(
            timestamp: formattedTimestamp(),
            pathExtension: format.pathExtension
        )
        savePanel.message = L("将录屏保存为 \(format.displayName)", "Save recording as \(format.displayName)")
        if let dir = appState?.settings.screenRecordSettings.outputDirectoryPath,
           !dir.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            savePanel.directoryURL = URL(fileURLWithPath: dir, isDirectory: true)
        }

        NSApp.activate(ignoringOtherApps: true)
        savePanel.begin { [weak self] response in
            restoreOverlay?()
            guard let self, self.activeSavePanel === savePanel else { return }
            self.activeSavePanel = nil
            guard self.recordingSessionID == sessionID else {
                self.discardRecordingResult(result)
                return
            }
            guard response == .OK, let url = savePanel.url else {
                // 取消保存框不等于丢弃录像。
                self.isAwaitingSave = true
                self.statusMessage = nil
                self.showHUDPanel()
                return
            }
            write(url)
        }
    }

    private func finishAutoZoom(
        _ source: ScreenRecordAutoZoomSource?,
        to video: URL,
        sessionID: UUID
    ) async throws -> URL {
        guard let task = autoZoomPrerender else {
            return try await applyAutoZoomIfNeeded(source, to: video, sessionID: sessionID)
        }
        autoZoomPrerender = nil
        return try await withTaskCancellationHandler {
            try await task.value
        } onCancel: {
            task.cancel()
        }
    }

    private func cancelAutoZoomPrerender() {
        guard let task = autoZoomPrerender else { return }
        autoZoomPrerender = nil
        task.cancel()
        let original = pendingRecordingResult?.mp4TempURL
        Task.detached(priority: .utility) {
            if let rendered = try? await task.value, rendered != original {
                try? FileManager.default.removeItem(at: rendered)
            }
        }
    }

    private func discardRecordingResult(_ result: ScreenRecordSession.Result?) {
        cancelAutoZoomPrerender()
        guard let result else { return }
        let mp4URL = result.mp4TempURL
        let spoolDirectory = result.gifSpool?.directory
        Task.detached(priority: .utility) {
            if let mp4URL {
                try? FileManager.default.removeItem(at: mp4URL)
            }
            if let spoolDirectory {
                try? FileManager.default.removeItem(at: spoolDirectory)
            }
        }
    }

    /// 设置页状态行与系统通知同时告知。
    private func reportFailure(title: String, message: String) {
        appState?.permissionMessage = message
        AppNotificationCenter.shared.post(
            id: "local.pasteplus.record.error.\(UUID().uuidString)",
            title: title,
            body: message,
            category: .screenshot
        )
    }

    private func formattedTimestamp() -> String {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        return formatter.string(from: Date())
    }

    #if PASTEPLUS_DEBUG_TOOLS
    func debugWindowSnapshots() -> [(key: String, windowNumber: Int, level: Int, frame: NSRect)] {
        guard let p = hudPanel, p.isVisible else { return [] }
        return [("record-hud", p.windowNumber, p.level.rawValue, p.frame)]
    }
    #endif
}
