import AppKit
import ApplicationServices
import Carbon.HIToolbox
import PastePlusCore
import CoreGraphics
import Foundation

@MainActor
enum PasteController {
    enum Result {
        case pasted
        case copiedNoTarget
        /// Nothing could be written to the pasteboard (e.g. a file record whose files are gone).
        case writeFailed
        case activationFailed
        case copiedNeedsPermission(prompted: Bool)
    }

    private static var promptPolicy = AccessibilityPromptPolicy()
    /// 正在等待目标到前台的请求。新的粘贴请求会取代旧的。
    private static var activationWaiter: ActivationWaiter?

    /// - Parameter source: 触发来源，只用于诊断日志，例如 `history-clothesline`。
    static func paste(
        record: ClipboardRecord,
        targetApplication: NSRunningApplication?,
        source: String = "-",
        completion: @escaping (Result) -> Void
    ) {
        activationWaiter?.cancel()
        activationWaiter = nil
        let trace = PasteTrace(source: source, kind: record.kind.rawValue, target: targetApplication)
        guard ClipboardCoordinator.shared.writeRecord(record, policy: .ignore) else {
            trace.finish("writeFailed")
            completion(.writeFailed)
            return
        }
        trace.mark("write")
        guard let targetApplication,
              !targetApplication.isTerminated,
              targetApplication.bundleIdentifier != Bundle.main.bundleIdentifier else {
            trace.finish("noTarget")
            completion(.copiedNoTarget)
            return
        }
        guard AXIsProcessTrusted() else {
            let shouldPrompt = promptPolicy.shouldPrompt()
            if shouldPrompt {
                promptForAccessibility()
            }
            trace.finish("needsPermission")
            completion(.copiedNeedsPermission(prompted: shouldPrompt))
            return
        }

        // 协作式激活：PastePlus 先把前台让给目标，目标的激活请求才不会被系统推迟或拒绝。
        // 晾衣架面板可以点穿，用户点进下层应用再双击卡片时，PastePlus 刚被切回前台，
        // 不让出的话这一跳尤其容易被系统拖慢。
        NSApp.yieldActivation(to: targetApplication)
        guard targetApplication.activate(options: []) else {
            trace.finish("activateRejected")
            completion(.activationFailed)
            return
        }
        trace.mark("activate")
        trace.probeMainQueue()

        // Activation is asynchronous. Never post a global key until the target is really frontmost.
        // 监听激活通知，目标一到前台立即发送，不再按固定间隔轮询。
        let waiter = ActivationWaiter(targetPID: targetApplication.processIdentifier) { outcome in
            activationWaiter = nil
            trace.mark(outcome.rawValue)
            guard outcome.isActivated, !targetApplication.isTerminated else {
                trace.finish("activationFailed")
                completion(.activationFailed)
                return
            }
            deliverPaste(to: targetApplication.processIdentifier)
            trace.finish("pasted")
            promptPolicy.reset()
            completion(.pasted)
        }
        activationWaiter = waiter
        waiter.start(timeout: .milliseconds(500))
    }

    private static func promptForAccessibility() {
        let options = ["AXTrustedCheckOptionPrompt": true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(options)
    }

    /// 把粘贴交出去：优先按目标应用的「编辑 › 粘贴」菜单项，完全不产生键盘事件。
    ///
    /// 小米互联服务在全局按键回调里读 NSPasteboard，和它的后台剪贴板线程撞在一起
    /// 会把自己的 AppKit 类型缓存读坏。走菜单项就没有这次按键，也就没有第二次并发读。
    /// 菜单项找不到（个别应用不暴露菜单）才退回合成 ⌘V。
    private static func deliverPaste(to pid: pid_t) {
        if pressPasteMenuItem(pid: pid) { return }
        // 目标刚激活时菜单项可能还在更新，给它一拍再试一次。
        Task { @MainActor in
            try? await Task.sleep(for: .milliseconds(60))
            if pressPasteMenuItem(pid: pid) { return }
            sendCommandV()
        }
    }

    /// 按目标应用的纯 ⌘V 菜单项。菜单项不存在或不可用时返回 false。
    private static func pressPasteMenuItem(pid: pid_t) -> Bool {
        guard let item = pasteMenuItem(pid: pid) else { return false }
        if let enabled = attribute(item, kAXEnabledAttribute) as? Bool, !enabled { return false }
        AXUIElementSetMessagingTimeout(item, 0.2)
        return AXUIElementPerformAction(item, kAXPressAction as CFString) == .success
    }

    private static func pasteMenuItem(pid: pid_t) -> AXUIElement? {
        let application = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(application, 0.2)
        guard let barValue = attribute(application, kAXMenuBarAttribute) else { return nil }
        let bar = barValue as! AXUIElement
        let deadline = Date().addingTimeInterval(0.25)
        // 「编辑 / Edit」优先，读不到标题再全量兜底。
        let barItems = children(of: bar)
        for barItem in barItems where ["编辑", "Edit"].contains(title(of: barItem)) {
            if let item = findPasteItem(under: barItem, deadline: deadline) { return item }
        }
        for barItem in barItems {
            if let item = findPasteItem(under: barItem, deadline: deadline) { return item }
        }
        return nil
    }

    private static func findPasteItem(under menuBarItem: AXUIElement, deadline: Date) -> AXUIElement? {
        for menu in children(of: menuBarItem) {
            if let item = findPasteItem(in: menu, depth: 0, deadline: deadline) { return item }
        }
        return nil
    }

    private static func findPasteItem(in element: AXUIElement, depth: Int, deadline: Date) -> AXUIElement? {
        guard depth <= 4, Date() < deadline else { return nil }
        if role(of: element) == kAXMenuItemRole as String,
           (attribute(element, kAXMenuItemCmdCharAttribute) as? String)?.lowercased() == "v",
           (attribute(element, kAXMenuItemCmdModifiersAttribute) as? NSNumber)?.intValue == 0,
           !title(of: element).isEmpty {
            return element
        }
        for child in children(of: element) {
            if let item = findPasteItem(in: child, depth: depth + 1, deadline: deadline) { return item }
        }
        return nil
    }

    private static func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
    }

    private static func children(of element: AXUIElement) -> [AXUIElement] {
        attribute(element, kAXChildrenAttribute) as? [AXUIElement] ?? []
    }

    private static func role(of element: AXUIElement) -> String {
        attribute(element, kAXRoleAttribute) as? String ?? ""
    }

    private static func title(of element: AXUIElement) -> String {
        attribute(element, kAXTitleAttribute) as? String ?? ""
    }

    private static func sendCommandV() {
        let source = CGEventSource(stateID: .combinedSessionState)
        source?.setLocalEventsFilterDuringSuppressionState(
            [.permitLocalMouseEvents, .permitSystemDefinedEvents],
            state: .eventSuppressionStateSuppressionInterval
        )
        let keyCode = pasteVirtualKeyCode()
        // 附加左侧 Command 设备位（NX_DEVICELCMDKEYMASK），兼容检查设备修饰位的跨平台应用。
        let flags = CGEventFlags(rawValue: CGEventFlags.maskCommand.rawValue | 0x000008)
        let keyDown = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: true)
        let keyUp = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: false)
        keyDown?.flags = flags
        keyUp?.flags = flags
        keyDown?.post(tap: .cgSessionEventTap)
        keyUp?.post(tap: .cgSessionEventTap)
    }

    private static func pasteVirtualKeyCode() -> CGKeyCode {
        let fallback = CGKeyCode(kVK_ANSI_V)
        if let current = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue() {
            if let idPointer = TISGetInputSourceProperty(current, kTISPropertyInputSourceID) {
                let id = Unmanaged<CFString>.fromOpaque(idPointer).takeUnretainedValue() as String
                if id.uppercased().contains("QWERTYCMD") {
                    return fallback
                }
            }
            if let resolved = virtualKeyCode(for: "v", in: current) {
                return resolved
            }
        }
        if let ascii = TISCopyCurrentASCIICapableKeyboardLayoutInputSource()?.takeRetainedValue(),
           let resolved = virtualKeyCode(for: "v", in: ascii) {
            return resolved
        }
        return fallback
    }

    private static func virtualKeyCode(for character: String, in inputSource: TISInputSource) -> CGKeyCode? {
        guard let rawPointer = TISGetInputSourceProperty(inputSource, kTISPropertyUnicodeKeyLayoutData) else {
            return nil
        }
        let layoutData = Unmanaged<CFData>.fromOpaque(rawPointer).takeUnretainedValue() as Data
        let keyboardType = UInt32(LMGetKbdType())
        return layoutData.withUnsafeBytes { buffer -> CGKeyCode? in
            guard let layout = buffer.baseAddress?.assumingMemoryBound(to: UCKeyboardLayout.self) else {
                return nil
            }
            for code: UInt16 in 0..<128 {
                var deadKeyState: UInt32 = 0
                var chars = [UniChar](repeating: 0, count: 4)
                var length = 0
                let status = UCKeyTranslate(
                    layout,
                    code,
                    UInt16(kUCKeyActionDown),
                    0,
                    keyboardType,
                    OptionBits(kUCKeyTranslateNoDeadKeysBit),
                    &deadKeyState,
                    chars.count,
                    &length,
                    &chars
                )
                if status == noErr,
                   length == 1,
                   String(utf16CodeUnits: chars, count: 1).lowercased() == character {
                    return CGKeyCode(code)
                }
            }
            return nil
        }
    }
}

/// 等待目标应用到达前台的结果。原始值写入诊断日志。
private enum ActivationOutcome: String {
    /// 收到激活通知。
    case notified
    /// 开始等待时目标已在前台。
    case alreadyFrontmost
    /// 没收到通知，但超时时目标已在前台。
    case frontmostAtTimeout
    case timedOut

    var isActivated: Bool { self != .timedOut }
}

/// 等待目标应用真正到达前台。
///
/// 收到系统的激活通知就立即回调；超时前没等到，最后再核对一次前台应用。
@MainActor
private final class ActivationWaiter {
    private let targetPID: pid_t
    private var completion: ((ActivationOutcome) -> Void)?
    private var observer: NSObjectProtocol?
    private var timeoutTask: Task<Void, Never>?

    init(targetPID: pid_t, completion: @escaping (ActivationOutcome) -> Void) {
        self.targetPID = targetPID
        self.completion = completion
    }

    func start(timeout: Duration) {
        let targetPID = targetPID
        observer = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didActivateApplicationNotification,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            let application = notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
            guard application?.processIdentifier == targetPID else { return }
            MainActor.assumeIsolated {
                self?.finish(.notified)
            }
        }
        // 目标可能在开始监听前就已经到了前台，此时不会再收到通知。
        if isTargetFrontmost {
            finish(.alreadyFrontmost)
            return
        }
        timeoutTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: timeout)
            guard !Task.isCancelled, let self else { return }
            self.finish(self.isTargetFrontmost ? .frontmostAtTimeout : .timedOut)
        }
    }

    /// 被新的粘贴请求取代：不再回调。
    func cancel() {
        completion = nil
        tearDown()
    }

    private var isTargetFrontmost: Bool {
        NSWorkspace.shared.frontmostApplication?.processIdentifier == targetPID
    }

    private func finish(_ outcome: ActivationOutcome) {
        let completion = completion
        self.completion = nil
        tearDown()
        completion?(outcome)
    }

    private func tearDown() {
        if let observer {
            NSWorkspace.shared.notificationCenter.removeObserver(observer)
        }
        observer = nil
        timeoutTask?.cancel()
        timeoutTask = nil
    }
}

/// 一次自动粘贴的耗时记录，写入诊断日志。
///
/// 用户反馈「粘贴慢」时，从导出的日志里就能看出慢在点击处理、写剪贴板、
/// 等目标应用到前台，还是主线程被渲染占满（`mainQueue` 偏大）。
@MainActor
private final class PasteTrace {
    private let source: String
    private let kind: String
    private let target: String
    private let startedAt = ProcessInfo.processInfo.systemUptime
    /// 触发粘贴的鼠标或键盘事件到开始处理之间的延迟。
    private let inputLag: TimeInterval?
    private let wasActive = NSApp.isActive
    private let frontmostBefore = NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "-"
    private var marks: [String] = []
    private var mainQueueLag: TimeInterval?

    init(source: String, kind: String, target: NSRunningApplication?) {
        self.source = source
        self.kind = kind
        self.target = target?.bundleIdentifier ?? "-"
        if let event = NSApp.currentEvent,
           [.leftMouseUp, .leftMouseDown, .keyDown].contains(event.type) {
            let lag = startedAt - event.timestamp
            inputLag = lag >= 0 && lag < 10 ? lag : nil
        } else {
            inputLag = nil
        }
    }

    func mark(_ name: String) {
        marks.append("\(name)=\(Self.milliseconds(ProcessInfo.processInfo.systemUptime - startedAt))")
    }

    /// 主线程排队延迟：此刻排入主线程的任务要等多久才执行。
    func probeMainQueue() {
        let queuedAt = ProcessInfo.processInfo.systemUptime
        Task { @MainActor in
            self.mainQueueLag = ProcessInfo.processInfo.systemUptime - queuedAt
        }
    }

    func finish(_ result: String) {
        let total = ProcessInfo.processInfo.systemUptime - startedAt
        var parts = [
            "result=\(result)",
            "source=\(source)",
            "kind=\(kind)",
            "target=\(target)",
            "frontBefore=\(frontmostBefore)",
            "appActive=\(wasActive)",
            "input=\(inputLag.map(Self.milliseconds) ?? "-")"
        ]
        parts.append(contentsOf: marks)
        parts.append("mainQueue=\(mainQueueLag.map(Self.milliseconds) ?? "-")")
        parts.append("total=\(Self.milliseconds(total))")
        let message = parts.joined(separator: " ")
        if result == "pasted" {
            DiagnosticLogger.info(.paste, message)
        } else {
            DiagnosticLogger.warn(.paste, message)
        }
    }

    private static func milliseconds(_ seconds: TimeInterval) -> String {
        "\(Int((seconds * 1000).rounded()))ms"
    }
}
