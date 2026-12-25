import AppKit
import PastePlusCore

/// 不进入模态循环的系统提示框。
///
/// `NSAlert.runModal()` 运行期间主队列不会被处理：全局快捷键的 Carbon 回调照常触发，
/// 但它派发到主线程的动作要等弹窗关掉才执行，看起来就是快捷键失效。
/// 这里只借用 NSAlert 的外观和排版，把它的窗口当普通浮动面板显示，按钮由自己接管，
/// 提示一直留在屏幕上，同时不挡快捷键和其他窗口。
@MainActor
final class NonModalAlert: NSObject {
    /// 正在显示的提示，按用途分组；同一组再弹新提示时先收起旧的，避免叠出一摞。
    private static var visible: [String: NonModalAlert] = [:]

    private let alert: NSAlert
    private let group: String
    private var completion: ((NSApplication.ModalResponse) -> Void)?
    private var isFinished = false
    private let defaultButtonIndex: Int?
    private let guardsKeyboard: Bool
    private var keyMonitor: Any?
    private var becameKeyAt: TimeInterval = 0

    private init(
        alert: NSAlert,
        group: String,
        defaultButtonIndex: Int?,
        guardsKeyboard: Bool,
        completion: ((NSApplication.ModalResponse) -> Void)?
    ) {
        self.alert = alert
        self.group = group
        self.defaultButtonIndex = defaultButtonIndex
        self.guardsKeyboard = guardsKeyboard
        self.completion = completion
        super.init()
    }

    /// 显示提示。按钮的返回值与 `runModal()` 相同（第一个按钮是 `.alertFirstButtonReturn`）；
    /// 不点按钮就结束（被同组新提示替换、窗口被关、应用退出、`dismiss`）时返回 `.abort`。
    /// 每个提示的 `completion` 恰好回调一次。
    ///
    /// - Parameters:
    ///   - defaultButtonIndex: 回车对应的按钮；默认沿用第一个。
    ///   - guardsKeyboard: 授权一类的提示：忽略按键重复，刚轮到前台时不接受回车和空格。
    static func show(
        _ alert: NSAlert,
        group: String,
        defaultButtonIndex: Int? = nil,
        guardsKeyboard: Bool = false,
        completion: ((NSApplication.ModalResponse) -> Void)? = nil
    ) {
        visible[group]?.finish(with: .abort)
        let controller = NonModalAlert(
            alert: alert,
            group: group,
            defaultButtonIndex: defaultButtonIndex,
            guardsKeyboard: guardsKeyboard,
            completion: completion
        )
        visible[group] = controller
        controller.present()
    }

    static func dismiss(group: String) {
        visible[group]?.finish(with: .abort)
    }

    private func present() {
        if alert.buttons.isEmpty {
            alert.addButton(withTitle: L("好", "OK"))
        }
        for (index, button) in alert.buttons.enumerated() {
            button.tag = NSApplication.ModalResponse.alertFirstButtonReturn.rawValue + index
            button.target = self
            button.action = #selector(buttonPressed(_:))
        }
        // 有两个以上按钮时，Esc 对应最后一个（「稍后」「取消」一类）。
        if alert.buttons.count > 1, let last = alert.buttons.last, last.keyEquivalent.isEmpty {
            last.keyEquivalent = "\u{1b}"
        }
        alert.layout()
        let window = alert.window
        // 跟随应用主题的深浅色，系统外观不同时不至于明暗相反。
        window.appearance = PanelTheme.nsAppearance
        // 浮动层级：从设置面板（可能是浮动层）里点出来时也能盖在上面。
        window.level = .floating
        window.hidesOnDeactivate = false
        window.isReleasedWhenClosed = false
        window.center()
        if let defaultButtonIndex, alert.buttons.indices.contains(defaultButtonIndex) {
            let button = alert.buttons[defaultButtonIndex]
            for other in alert.buttons where other !== button && other.keyEquivalent == "\r" {
                other.keyEquivalent = ""
            }
            button.keyEquivalent = "\r"
            window.defaultButtonCell = button.cell as? NSButtonCell
            window.initialFirstResponder = button
        }
        let center = NotificationCenter.default
        center.addObserver(self, selector: #selector(endedWithoutChoice), name: NSWindow.willCloseNotification, object: window)
        center.addObserver(self, selector: #selector(endedWithoutChoice), name: NSApplication.willTerminateNotification, object: nil)
        if guardsKeyboard {
            becameKeyAt = ProcessInfo.processInfo.systemUptime
            center.addObserver(self, selector: #selector(windowBecameKey), name: NSWindow.didBecomeKeyNotification, object: window)
            keyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { [weak self] event in
                self?.ignores(event) == true ? nil : event
            }
        }
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    private func ignores(_ event: NSEvent) -> Bool {
        event.window === alert.window && AgentCallerApprovalPolicy.ignoresKey(
            keyCode: event.keyCode,
            isRepeat: event.isARepeat,
            secondsSinceBecameKey: event.timestamp - becameKeyAt
        )
    }

    @objc private func windowBecameKey() {
        becameKeyAt = ProcessInfo.processInfo.systemUptime
    }

    @objc private func endedWithoutChoice() {
        finish(with: .abort)
    }

    @objc private func buttonPressed(_ sender: NSButton) {
        finish(with: NSApplication.ModalResponse(rawValue: sender.tag))
    }

    private func finish(with response: NSApplication.ModalResponse) {
        guard !isFinished else { return }
        isFinished = true
        NotificationCenter.default.removeObserver(self)
        if let keyMonitor {
            NSEvent.removeMonitor(keyMonitor)
            self.keyMonitor = nil
        }
        alert.window.orderOut(nil)
        if Self.visible[group] === self {
            Self.visible[group] = nil
        }
        let completion = completion
        self.completion = nil
        completion?(response)
    }
}
