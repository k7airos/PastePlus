#if PASTEPLUS_DEBUG_TOOLS
import AppKit
import ApplicationServices
import CoreGraphics
import Foundation
import PastePlusCore

/// 调试版 macOS 通用 UI 交互引擎（与 Windows DebugUiInteractor 行为和 RPC 参数对齐）：
/// 优先通过进程内 NSAccessibility / NSControl 执行语义操作（不移鼠标、不抢焦点、无需辅助功能权限），
/// 在自绘手势、右键/双击/拖拽/快捷键或显式 `mode: "input"` 时通过 CGEvent 注入真实输入。
@MainActor
final class DebugUIInteractor {
    private let inspector: DebugUITreeInspector

    init(inspector: DebugUITreeInspector) {
        self.inspector = inspector
    }

    func click(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) async -> ControlRPCResponse {
        let mode = (params["mode"]?.stringValue ?? "auto").lowercased()
        let button = (params["button"]?.stringValue ?? "left").lowercased()
        let doubleClick = params["doubleClick"]?.boolValue ?? false
        let activateWindow = params["activateWindow"]?.boolValue ?? true
        let selector = DebugUISelector.parse(params)

        if let rawX = params["screenX"]?.intValue,
           let rawY = params["screenY"]?.intValue,
           !selector.hasAnyFilter {
            guard AXIsProcessTrusted() else {
                return accessibilityRequiredError(id: id)
            }
            postMouseClick(x: Double(rawX), y: Double(rawY), button: button, doubleClick: doubleClick)
            return .success(id: id, result: .object([
                "ok": .bool(true),
                "method": .string("input"),
                "screenX": .int(Int64(rawX)),
                "screenY": .int(Int64(rawY))
            ]))
        }

        guard selector.hasAnyFilter else {
            return .failure(id: id, code: ControlRPCError.invalidParams, message: "Provide a selector (ref/automationId/name/text/type) or screenX/screenY.")
        }

        guard let resolved = inspector.resolve(windows: windows, selector: selector) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching UI element found.")
        }

        let canUseInProcess = (mode == "auto" || mode == "invoke") && button == "left" && !doubleClick
        if canUseInProcess, let method = performInProcessClick(resolved.element) {
            return .success(id: id, result: .object([
                "ok": .bool(true),
                "method": .string(method),
                "ref": .string(resolved.ref),
                "window": .string(resolved.windowKey),
                "type": .string(resolved.snapshot.type)
            ]))
        }

        if mode == "invoke" {
            return .failure(
                id: id,
                code: ControlRPCError.internalError,
                message: "Element '\(resolved.ref)' (\(resolved.snapshot.type)) does not support in-process invoke; use mode='auto' or mode='input'."
            )
        }

        guard resolved.snapshot.screenBounds.isNonEmpty else {
            return .failure(id: id, code: ControlRPCError.internalError, message: "Element '\(resolved.ref)' has empty screen bounds.")
        }

        // 右键菜单优先尝试进程内 accessibilityPerformShowMenu()
        if button == "right", mode == "auto",
           let axObj = resolved.element as? NSAccessibilityProtocol,
           axObj.accessibilityPerformShowMenu() {
            return .success(id: id, result: .object([
                "ok": .bool(true),
                "method": .string("axShowMenu"),
                "ref": .string(resolved.ref),
                "window": .string(resolved.windowKey)
            ]))
        }

        guard AXIsProcessTrusted() else {
            return accessibilityRequiredError(id: id)
        }

        if activateWindow {
            NSApp.activate(ignoringOtherApps: true)
            resolved.window.makeKeyAndOrderFront(nil)
            try? await Task.sleep(nanoseconds: 35_000_000)
        }

        let offsetX = params["offsetX"]?.intValue ?? 0
        let offsetY = params["offsetY"]?.intValue ?? 0
        let cx = resolved.snapshot.screenBounds.centerX + offsetX
        let cy = resolved.snapshot.screenBounds.centerY + offsetY
        postMouseClick(x: Double(cx), y: Double(cy), button: button, doubleClick: doubleClick)

        return .success(id: id, result: .object([
            "ok": .bool(true),
            "method": .string("input"),
            "ref": .string(resolved.ref),
            "window": .string(resolved.windowKey),
            "screenX": .int(Int64(cx)),
            "screenY": .int(Int64(cy))
        ]))
    }

    func hover(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) -> ControlRPCResponse {
        guard AXIsProcessTrusted() else {
            return accessibilityRequiredError(id: id)
        }
        let selector = DebugUISelector.parse(params)
        if let rawX = params["screenX"]?.intValue,
           let rawY = params["screenY"]?.intValue,
           !selector.hasAnyFilter {
            postMouseMove(x: Double(rawX), y: Double(rawY))
            return .success(id: id, result: .object([
                "ok": .bool(true),
                "screenX": .int(Int64(rawX)),
                "screenY": .int(Int64(rawY))
            ]))
        }

        guard let resolved = inspector.resolve(windows: windows, selector: selector) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching UI element found.")
        }
        guard resolved.snapshot.screenBounds.isNonEmpty else {
            return .failure(id: id, code: ControlRPCError.internalError, message: "Element has empty screen bounds.")
        }
        let cx = resolved.snapshot.screenBounds.centerX
        let cy = resolved.snapshot.screenBounds.centerY
        postMouseMove(x: Double(cx), y: Double(cy))
        return .success(id: id, result: .object([
            "ok": .bool(true),
            "ref": .string(resolved.ref),
            "screenX": .int(Int64(cx)),
            "screenY": .int(Int64(cy))
        ]))
    }

    func drag(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) async -> ControlRPCResponse {
        guard AXIsProcessTrusted() else {
            return accessibilityRequiredError(id: id)
        }
        var fromX = params["fromX"]?.intValue
        var fromY = params["fromY"]?.intValue
        var toX = params["toX"]?.intValue
        var toY = params["toY"]?.intValue

        if let fromObj = params["from"]?.objectValue {
            guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(fromObj)),
                  resolved.snapshot.screenBounds.isNonEmpty else {
                return .failure(id: id, code: ControlRPCError.notFound, message: "Drag source element not found.")
            }
            fromX = resolved.snapshot.screenBounds.centerX
            fromY = resolved.snapshot.screenBounds.centerY
        }
        if let toObj = params["to"]?.objectValue {
            guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(toObj)),
                  resolved.snapshot.screenBounds.isNonEmpty else {
                return .failure(id: id, code: ControlRPCError.notFound, message: "Drag target element not found.")
            }
            toX = resolved.snapshot.screenBounds.centerX
            toY = resolved.snapshot.screenBounds.centerY
        }

        guard let fx = fromX, let fy = fromY, let tx = toX, let ty = toY else {
            return .failure(id: id, code: ControlRPCError.invalidParams, message: "Provide from/to selectors or fromX/fromY/toX/toY.")
        }

        let steps = max(2, min(60, params["steps"]?.intValue ?? 12))
        let durationMs = max(20, min(5000, params["durationMs"]?.intValue ?? 180))
        let delayNs = UInt64(max(4, durationMs / steps)) * 1_000_000

        let start = CGPoint(x: fx, y: fy)
        let end = CGPoint(x: tx, y: ty)
        postMouseEvent(type: .mouseMoved, at: start, button: .left)
        postMouseEvent(type: .leftMouseDown, at: start, button: .left)
        for i in 1...steps {
            try? await Task.sleep(nanoseconds: delayNs)
            let t = Double(i) / Double(steps)
            let pt = CGPoint(
                x: Double(fx) + Double(tx - fx) * t,
                y: Double(fy) + Double(ty - fy) * t
            )
            postMouseEvent(type: .leftMouseDragged, at: pt, button: .left)
        }
        postMouseEvent(type: .leftMouseUp, at: end, button: .left)

        return .success(id: id, result: .object([
            "ok": .bool(true),
            "fromX": .int(Int64(fx)),
            "fromY": .int(Int64(fy)),
            "toX": .int(Int64(tx)),
            "toY": .int(Int64(ty))
        ]))
    }

    func setText(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) async -> ControlRPCResponse {
        guard let text = params["text"]?.stringValue else {
            return .failure(id: id, code: ControlRPCError.invalidParams, message: "Missing 'text'.")
        }
        let clear = params["clear"]?.boolValue ?? true
        let submit = params["submit"]?.boolValue ?? false
        let mode = (params["mode"]?.stringValue ?? "auto").lowercased()

        guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(params)) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching input element found.")
        }

        if mode != "input" {
            if let field = resolved.element as? NSTextField {
                resolved.window.makeFirstResponder(field)
                field.stringValue = clear ? text : (field.stringValue + text)
                NotificationCenter.default.post(name: NSControl.textDidChangeNotification, object: field)
                if submit {
                    _ = field.sendAction(field.action, to: field.target)
                }
                return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "method": .string("direct")]))
            }
            if let textView = resolved.element as? NSTextView {
                resolved.window.makeFirstResponder(textView)
                textView.string = clear ? text : (textView.string + text)
                textView.didChangeText()
                return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "method": .string("direct")]))
            }
            if let axObj = resolved.element as? NSAccessibilityProtocol {
                axObj.setAccessibilityFocused(true)
                let existing = (axObj.accessibilityValue() as? String) ?? ""
                let nextText = clear ? text : (existing + text)
                axObj.setAccessibilityValue(nextText)
                let after = axObj.accessibilityValue() as? String
                if after == nextText {
                    if submit {
                        _ = axObj.accessibilityPerformConfirm()
                    }
                    return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "method": .string("axValue")]))
                }
            }
        }

        guard AXIsProcessTrusted() else {
            return accessibilityRequiredError(id: id)
        }

        NSApp.activate(ignoringOtherApps: true)
        resolved.window.makeKeyAndOrderFront(nil)
        if let axObj = resolved.element as? NSAccessibilityProtocol {
            axObj.setAccessibilityFocused(true)
        }
        if resolved.snapshot.screenBounds.isNonEmpty {
            postMouseClick(
                x: Double(resolved.snapshot.screenBounds.centerX),
                y: Double(resolved.snapshot.screenBounds.centerY),
                button: "left",
                doubleClick: false
            )
        }
        try? await Task.sleep(nanoseconds: 40_000_000)
        if clear {
            postKeyChord(DebugUIKeySpec(modifiers: .command, keyCode: 0)) // Cmd+A
            postKeyChord(DebugUIKeySpec(modifiers: [], keyCode: 51))      // Backspace
        }
        postUnicodeText(text)
        if submit {
            postKeyChord(DebugUIKeySpec(modifiers: [], keyCode: 36)) // Return
        }
        return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "method": .string("input")]))
    }

    func setValue(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) -> ControlRPCResponse {
        guard let numeric = params["value"]?.doubleValue else {
            return .failure(id: id, code: ControlRPCError.invalidParams, message: "Missing numeric 'value'.")
        }
        guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(params)) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching value control found.")
        }

        if let slider = resolved.element as? NSSlider {
            let clamped = min(slider.maxValue, max(slider.minValue, numeric))
            slider.doubleValue = clamped
            _ = slider.sendAction(slider.action, to: slider.target)
            return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "value": .double(clamped)]))
        }

        if let axObj = resolved.element as? NSAccessibilityProtocol {
            var clamped = numeric
            if let minNum = axObj.accessibilityMinValue() as? NSNumber {
                clamped = max(minNum.doubleValue, clamped)
            }
            if let maxNum = axObj.accessibilityMaxValue() as? NSNumber {
                clamped = min(maxNum.doubleValue, clamped)
            }
            axObj.setAccessibilityValue(NSNumber(value: clamped))
            return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "value": .double(clamped)]))
        }

        return .failure(id: id, code: ControlRPCError.invalidParams, message: "Element '\(resolved.ref)' does not support setValue.")
    }

    func toggle(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) -> ControlRPCResponse {
        let desired = params["value"]?.boolValue ?? params["on"]?.boolValue
        guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(params)) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching toggle control found.")
        }

        let current: Bool? = {
            if let b = resolved.snapshot.checked { return b }
            if let axObj = resolved.element as? NSAccessibilityProtocol, let num = axObj.accessibilityValue() as? NSNumber {
                return num.intValue != 0
            }
            return nil
        }()

        if let desired, let current, desired == current {
            return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "checked": .bool(current)]))
        }

        guard performInProcessClick(resolved.element) != nil else {
            return .failure(id: id, code: ControlRPCError.invalidParams, message: "Element '\(resolved.ref)' is not toggleable.")
        }
        let nextState = desired ?? !(current ?? false)
        return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "checked": .bool(nextState)]))
    }

    func select(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) -> ControlRPCResponse {
        guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(params)) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching selectable control found.")
        }

        if let popup = resolved.element as? NSPopUpButton {
            if let idx = params["itemIndex"]?.intValue {
                guard idx >= 0, idx < popup.numberOfItems else {
                    return .failure(id: id, code: ControlRPCError.invalidParams, message: "itemIndex out of range.")
                }
                popup.selectItem(at: idx)
                _ = popup.sendAction(popup.action, to: popup.target)
                return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "selectedIndex": .int(Int64(idx))]))
            }
            if let itemText = params["itemText"]?.stringValue ?? params["value"]?.stringValue {
                if let match = popup.itemArray.firstIndex(where: { $0.title.localizedCaseInsensitiveContains(itemText) }) {
                    popup.selectItem(at: match)
                    _ = popup.sendAction(popup.action, to: popup.target)
                    return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "selectedIndex": .int(Int64(match))]))
                }
                return .failure(id: id, code: ControlRPCError.notFound, message: "No option matching '\(itemText)'.")
            }
        }

        if let axObj = resolved.element as? NSAccessibilityProtocol {
            axObj.setAccessibilitySelected(true)
            if let method = performInProcessClick(resolved.element) {
                return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "method": .string(method)]))
            }
            return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "selected": .bool(true)]))
        }

        return .failure(id: id, code: ControlRPCError.invalidParams, message: "Element '\(resolved.ref)' does not support selection.")
    }

    func focus(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) -> ControlRPCResponse {
        let activateWindow = params["activateWindow"]?.boolValue ?? true
        guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(params)) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching element found.")
        }
        if activateWindow {
            NSApp.activate(ignoringOtherApps: true)
            resolved.window.makeKeyAndOrderFront(nil)
        }
        if let view = resolved.element as? NSView {
            _ = resolved.window.makeFirstResponder(view)
        }
        if let axObj = resolved.element as? NSAccessibilityProtocol {
            axObj.setAccessibilityFocused(true)
        }
        return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "focused": .bool(true)]))
    }

    func scroll(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) -> ControlRPCResponse {
        guard let resolved = inspector.resolve(windows: windows, selector: DebugUISelector.parse(params)) else {
            return .failure(id: id, code: ControlRPCError.notFound, message: "No matching element found for scroll.")
        }

        let mode = (params["mode"]?.stringValue ?? "auto").lowercased()
        if mode != "wheel", let scrollView = findScrollView(resolved.element) {
            let clip = scrollView.contentView
            let docRect = scrollView.documentView?.frame ?? .zero
            let current = clip.bounds.origin
            let toTop = params["toTop"]?.boolValue ?? false
            let toBottom = params["toBottom"]?.boolValue ?? false
            var targetX = params["offsetX"]?.doubleValue ?? (current.x + (params["deltaX"]?.doubleValue ?? 0))
            var targetY = params["offsetY"]?.doubleValue ?? (current.y + (params["deltaY"]?.doubleValue ?? 0))
            if toTop { targetY = 0 }
            if toBottom { targetY = max(0, Double(docRect.height - clip.bounds.height)) }
            targetX = max(0, targetX)
            targetY = max(0, targetY)
            clip.scroll(to: NSPoint(x: targetX, y: targetY))
            scrollView.reflectScrolledClipView(clip)
            return .success(id: id, result: .object([
                "ok": .bool(true),
                "ref": .string(resolved.ref),
                "horizontalOffset": .double(targetX),
                "verticalOffset": .double(targetY)
            ]))
        }

        guard resolved.snapshot.screenBounds.isNonEmpty else {
            return .failure(id: id, code: ControlRPCError.internalError, message: "Element has empty screen bounds.")
        }
        guard AXIsProcessTrusted() else {
            return accessibilityRequiredError(id: id)
        }

        let deltaY = Int32(params["deltaY"]?.intValue ?? params["delta"]?.intValue ?? -120)
        let deltaX = Int32(params["deltaX"]?.intValue ?? 0)
        postMouseMove(x: Double(resolved.snapshot.screenBounds.centerX), y: Double(resolved.snapshot.screenBounds.centerY))
        if let event = CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 2, wheel1: deltaY, wheel2: deltaX, wheel3: 0) {
            event.post(tap: .cghidEventTap)
        }
        return .success(id: id, result: .object(["ok": .bool(true), "ref": .string(resolved.ref), "method": .string("wheel")]))
    }

    func key(
        id: ControlJSONValue?,
        windows: [DebugUITreeInspector.LiveWindowEntry],
        params: [String: ControlJSONValue]
    ) async -> ControlRPCResponse {
        guard AXIsProcessTrusted() else {
            return accessibilityRequiredError(id: id)
        }
        if let windowKey = params["window"]?.stringValue,
           let target = windows.first(where: { $0.key.caseInsensitiveCompare(windowKey) == .orderedSame }) {
            NSApp.activate(ignoringOtherApps: true)
            target.window.makeKeyAndOrderFront(nil)
            try? await Task.sleep(nanoseconds: 35_000_000)
        }

        if let chord = params["key"]?.stringValue ?? params["chord"]?.stringValue {
            switch DebugUIKeySpec.parse(chord) {
            case .success(let spec):
                postKeyChord(spec)
                return .success(id: id, result: .object(["ok": .bool(true), "key": .string(chord)]))
            case .failure(let error):
                return .failure(id: id, code: ControlRPCError.invalidParams, message: error.description)
            }
        }

        if let text = params["text"]?.stringValue {
            postUnicodeText(text)
            return .success(id: id, result: .object(["ok": .bool(true), "length": .int(Int64(text.count))]))
        }

        return .failure(id: id, code: ControlRPCError.invalidParams, message: "Provide 'key' (e.g. 'Cmd+F', 'Enter') or 'text'.")
    }

    // MARK: - In-Process & CGEvent Helpers

    private func performInProcessClick(_ element: AnyObject) -> String? {
        if let control = element as? NSControl {
            control.performClick(nil)
            return "nsControlClick"
        }
        if let axObj = element as? NSAccessibilityProtocol {
            if axObj.accessibilityPerformPress() { return "axPress" }
            if axObj.accessibilityPerformPick() { return "axPick" }
            if axObj.accessibilityPerformConfirm() { return "axConfirm" }
        }
        return nil
    }

    private func findScrollView(_ element: AnyObject) -> NSScrollView? {
        if let sv = element as? NSScrollView { return sv }
        var current = (element as? NSView)?.superview
        while let view = current {
            if let sv = view as? NSScrollView { return sv }
            current = view.superview
        }
        return nil
    }

    private func accessibilityRequiredError(id: ControlJSONValue?) -> ControlRPCResponse {
        .failure(
            id: id,
            code: ControlRPCError.forbidden,
            message: "Accessibility permission is required for synthetic CGEvent input (mode='input' / hover / drag / key). Grant Accessibility permission to PastePlus Debug.app or use mode='invoke'."
        )
    }

    private func postMouseMove(x: Double, y: Double) {
        postMouseEvent(type: .mouseMoved, at: CGPoint(x: x, y: y), button: .left)
    }

    private func postMouseClick(x: Double, y: Double, button: String, doubleClick: Bool) {
        let point = CGPoint(x: x, y: y)
        let (downType, upType, cgButton): (CGEventType, CGEventType, CGMouseButton) = {
            switch button {
            case "right", "secondary": return (.rightMouseDown, .rightMouseUp, .right)
            case "middle": return (.otherMouseDown, .otherMouseUp, .center)
            default: return (.leftMouseDown, .leftMouseUp, .left)
            }
        }()

        postMouseEvent(type: .mouseMoved, at: point, button: cgButton)
        postMouseEvent(type: downType, at: point, button: cgButton, clickCount: 1)
        postMouseEvent(type: upType, at: point, button: cgButton, clickCount: 1)
        if doubleClick {
            postMouseEvent(type: downType, at: point, button: cgButton, clickCount: 2)
            postMouseEvent(type: upType, at: point, button: cgButton, clickCount: 2)
        }
    }

    private func postMouseEvent(type: CGEventType, at point: CGPoint, button: CGMouseButton, clickCount: Int64? = nil) {
        guard let event = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: point, mouseButton: button) else {
            return
        }
        if let clickCount {
            event.setIntegerValueField(.mouseEventClickState, value: clickCount)
        }
        event.post(tap: .cghidEventTap)
    }

    private func postKeyChord(_ spec: DebugUIKeySpec) {
        var flags: CGEventFlags = []
        if spec.modifiers.contains(.command) { flags.insert(.maskCommand) }
        if spec.modifiers.contains(.shift) { flags.insert(.maskShift) }
        if spec.modifiers.contains(.option) { flags.insert(.maskAlternate) }
        if spec.modifiers.contains(.control) { flags.insert(.maskControl) }

        if let down = CGEvent(keyboardEventSource: nil, virtualKey: spec.keyCode, keyDown: true) {
            down.flags = flags
            down.post(tap: .cghidEventTap)
        }
        if let up = CGEvent(keyboardEventSource: nil, virtualKey: spec.keyCode, keyDown: false) {
            up.flags = flags
            up.post(tap: .cghidEventTap)
        }
    }

    private func postUnicodeText(_ text: String) {
        guard !text.isEmpty else { return }
        let utf16 = Array(text.utf16)
        if let down = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: true) {
            down.keyboardSetUnicodeString(stringLength: utf16.count, unicodeString: utf16)
            down.post(tap: .cghidEventTap)
        }
        if let up = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: false) {
            up.keyboardSetUnicodeString(stringLength: utf16.count, unicodeString: utf16)
            up.post(tap: .cghidEventTap)
        }
    }
}
#endif
