#if PASTEPLUS_DEBUG_TOOLS
import AppKit
import Foundation
import PastePlusCore

/// 调试版 macOS 控件树检查器：在主线程遍历 PastePlus 全部窗口及其进程内 NSAccessibility 树
/// （直接穿透 SwiftUI NSHostingView 拿到 Button/Toggle/TextField/Slider/Picker/ScrollArea 及打开的 Popover/Sheet），
/// 无需外部辅助功能权限即可读取并生成带 `ref` 句柄、窗口坐标、屏幕坐标和可执行动作的快照。
@MainActor
final class DebugUITreeInspector {
    struct LiveWindowEntry {
        let key: String
        let window: NSWindow
        let isVisible: Bool
    }

    struct ResolvedNode {
        let ref: String
        let windowKey: String
        let window: NSWindow
        let element: AnyObject
        let snapshot: DebugUINodeSnapshot
    }

    private final class WeakBox<T: AnyObject> {
        weak var value: T?
        init(_ value: T) { self.value = value }
    }

    private struct CachedEntry {
        let windowKey: String
        let window: WeakBox<NSWindow>
        let element: WeakBox<AnyObject>
        let isPopup: Bool
    }

    private var refCache: [String: CachedEntry] = [:]

    func inspectWindows(_ windows: [LiveWindowEntry]) -> [(entry: LiveWindowEntry, windowNumber: Int, scale: Double, popupCount: Int, bounds: DebugUIScreenBounds)] {
        let primaryHeight = Self.primaryScreenHeight()
        return windows.map { entry in
            let scale = Double(entry.window.backingScaleFactor)
            let popups = (entry.window.childWindows ?? []).filter(\.isVisible).count
            let screenRect = Self.toScreenBounds(entry.window.frame, primaryHeight: primaryHeight)
            return (entry, entry.window.windowNumber, scale, popups, screenRect)
        }
    }

    func captureTree(
        windows: [LiveWindowEntry],
        options: DebugUITreeOptions,
        refreshRefCache: Bool = true
    ) -> (roots: [DebugUINodeSnapshot], totalNodes: Int, truncated: Bool) {
        if refreshRefCache {
            refCache.removeAll(keepingCapacity: true)
        }

        let primaryHeight = Self.primaryScreenHeight()
        var rawRoots: [DebugUINodeSnapshot] = []
        var totalNodes = 0
        var truncated = false
        var visitedIDs = Set<ObjectIdentifier>()

        for entry in windows {
            if let wanted = options.window,
               entry.key.caseInsensitiveCompare(wanted) != .orderedSame {
                continue
            }
            if !options.includeInvisible && !entry.isVisible {
                continue
            }

            var nextID = 1
            if let rootSnap = walkElement(
                entry.window,
                windowKey: entry.key,
                window: entry.window,
                primaryHeight: primaryHeight,
                depth: 0,
                isPopup: false,
                options: options,
                nextID: &nextID,
                totalNodes: &totalNodes,
                truncated: &truncated,
                visited: &visitedIDs
            ) {
                rawRoots.append(rootSnap)
            }

            if options.includePopups, !truncated, let children = entry.window.childWindows {
                for childWin in children where childWin.isVisible || options.includeInvisible {
                    if truncated { break }
                    if let popupSnap = walkElement(
                        childWin,
                        windowKey: entry.key,
                        window: childWin,
                        primaryHeight: primaryHeight,
                        depth: 0,
                        isPopup: true,
                        options: options,
                        nextID: &nextID,
                        totalNodes: &totalNodes,
                        truncated: &truncated,
                        visited: &visitedIDs
                    ) {
                        rawRoots.append(popupSnap)
                    }
                }
            }
        }

        let pruned = DebugUINodeSnapshot.pruneTree(
            rawRoots,
            interactiveOnly: options.interactiveOnly,
            compact: options.compact
        )
        return (pruned, totalNodes, truncated)
    }

    func resolve(windows: [LiveWindowEntry], selector: DebugUISelector) -> ResolvedNode? {
        if let ref = selector.ref,
           let cached = refCache[ref.lowercased()],
           let win = cached.window.value,
           let elem = cached.element.value {
            let primaryHeight = Self.primaryScreenHeight()
            let snap = buildSnapshot(
                element: elem,
                ref: ref,
                windowKey: cached.windowKey,
                window: win,
                primaryHeight: primaryHeight,
                isPopup: cached.isPopup,
                children: []
            )
            if !selector.visibleOnly || snap.visible {
                return ResolvedNode(ref: ref, windowKey: cached.windowKey, window: win, element: elem, snapshot: snap)
            }
        }

        let opts = DebugUITreeOptions(
            window: selector.window,
            maxDepth: 32,
            maxNodes: 4000,
            includeInvisible: !selector.visibleOnly,
            interactiveOnly: false,
            compact: false,
            includePopups: true
        )
        let (roots, _, _) = captureTree(windows: windows, options: opts, refreshRefCache: true)
        guard let matched = selector.resolve(roots),
              let cached = refCache[matched.ref.lowercased()],
              let win = cached.window.value,
              let elem = cached.element.value else {
            return nil
        }
        return ResolvedNode(ref: matched.ref, windowKey: cached.windowKey, window: win, element: elem, snapshot: matched)
    }

    func query(windows: [LiveWindowEntry], selector: DebugUISelector, limit: Int = 100) -> [DebugUINodeSnapshot] {
        let opts = DebugUITreeOptions(
            window: selector.window,
            maxDepth: 32,
            maxNodes: 4000,
            includeInvisible: !selector.visibleOnly,
            interactiveOnly: false,
            compact: false,
            includePopups: true
        )
        let (roots, _, _) = captureTree(windows: windows, options: opts, refreshRefCache: true)
        return selector.matchAll(roots, limit: limit)
    }

    // MARK: - Recursive Accessibility Walk

    private func walkElement(
        _ element: AnyObject,
        windowKey: String,
        window: NSWindow,
        primaryHeight: Double,
        depth: Int,
        isPopup: Bool,
        options: DebugUITreeOptions,
        nextID: inout Int,
        totalNodes: inout Int,
        truncated: inout Bool,
        visited: inout Set<ObjectIdentifier>
    ) -> DebugUINodeSnapshot? {
        if totalNodes >= options.maxNodes {
            truncated = true
            return nil
        }

        let oid = ObjectIdentifier(element)
        guard !visited.contains(oid) else { return nil }
        visited.insert(oid)

        let visible = isElementVisible(element, window: window)
        if !options.includeInvisible && !visible {
            return nil
        }

        let ref = "\(windowKey)#\(nextID)"
        nextID += 1
        totalNodes += 1
        refCache[ref.lowercased()] = CachedEntry(
            windowKey: windowKey,
            window: WeakBox(window),
            element: WeakBox(element),
            isPopup: isPopup
        )

        var childSnapshots: [DebugUINodeSnapshot] = []
        if depth < options.maxDepth {
            for child in accessibilityChildren(of: element) {
                if totalNodes >= options.maxNodes {
                    truncated = true
                    break
                }
                if let snap = walkElement(
                    child,
                    windowKey: windowKey,
                    window: window,
                    primaryHeight: primaryHeight,
                    depth: depth + 1,
                    isPopup: isPopup,
                    options: options,
                    nextID: &nextID,
                    totalNodes: &totalNodes,
                    truncated: &truncated,
                    visited: &visited
                ) {
                    childSnapshots.append(snap)
                }
            }
        }

        return buildSnapshot(
            element: element,
            ref: ref,
            windowKey: windowKey,
            window: window,
            primaryHeight: primaryHeight,
            isPopup: isPopup,
            children: childSnapshots
        )
    }

    private func buildSnapshot(
        element: AnyObject,
        ref: String,
        windowKey: String,
        window: NSWindow,
        primaryHeight: Double,
        isPopup: Bool,
        children: [DebugUINodeSnapshot]
    ) -> DebugUINodeSnapshot {
        let axObj = element as? NSAccessibilityProtocol
        let rawRole = axObj?.accessibilityRole()?.rawValue
        let rawSubrole = axObj?.accessibilitySubrole()?.rawValue
        let automationId = Self.nonEmpty(axObj?.accessibilityIdentifier())
        let label = Self.nonEmpty(axObj?.accessibilityLabel())
        let title = Self.nonEmpty(axObj?.accessibilityTitle())
        let help = Self.nonEmpty(axObj?.accessibilityHelp())
        let name = label ?? title
        let visible = isElementVisible(element, window: window)
        let enabled = axObj?.isAccessibilityEnabled() ?? true
        let focused = axObj?.isAccessibilityFocused() ?? false
        let selectedFlag: Bool? = {
            guard let axObj else { return nil }
            let sel = axObj.isAccessibilitySelected()
            if sel { return true }
            if rawRole == NSAccessibility.Role.radioButton.rawValue
                || rawRole == NSAccessibility.Role.row.rawValue
                || rawRole == "AXTab" {
                return false
            }
            return nil
        }()

        let isSecure = rawSubrole == NSAccessibility.Subrole.secureTextField.rawValue
            || element is NSSecureTextField
        let (role, text, value, checked, interactive, actions) = extractSemantics(
            element: element,
            axObj: axObj,
            rawRole: rawRole,
            rawSubrole: rawSubrole,
            title: title,
            isSecure: isSecure,
            children: children
        )

        let typeName = normalizedTypeName(element: element, rawRole: rawRole)
        let axFrame = axObj?.accessibilityFrame() ?? .zero
        let (bounds, screenBounds) = Self.computeBounds(axFrame: axFrame, windowFrame: window.frame, primaryHeight: primaryHeight)

        return DebugUINodeSnapshot(
            ref: ref,
            window: windowKey,
            type: typeName,
            role: role,
            subrole: rawSubrole,
            automationId: automationId,
            name: name,
            tooltip: help,
            text: text,
            value: value,
            checked: checked,
            selected: selectedFlag,
            visible: visible,
            enabled: enabled,
            focused: focused,
            interactive: interactive,
            isPopup: isPopup,
            actions: actions,
            bounds: bounds,
            screenBounds: screenBounds,
            children: children
        )
    }

    private func extractSemantics(
        element: AnyObject,
        axObj: NSAccessibilityProtocol?,
        rawRole: String?,
        rawSubrole: String?,
        title: String?,
        isSecure: Bool,
        children: [DebugUINodeSnapshot]
    ) -> (role: String?, text: String?, value: String?, checked: Bool?, interactive: Bool, actions: [String]) {
        let rawValue = axObj?.accessibilityValue()

        func stringValue(_ raw: Any?) -> String? {
            switch raw {
            case let s as String: return Self.truncate(s, maxLen: 200)
            case let n as NSNumber: return n.stringValue
            default: return nil
            }
        }

        func boolValue(_ raw: Any?) -> Bool? {
            if let b = raw as? Bool { return b }
            if let n = raw as? NSNumber { return n.intValue != 0 }
            return nil
        }

        switch rawRole {
        case NSAccessibility.Role.checkBox.rawValue:
            let on = boolValue(rawValue)
            let isSwitch = rawSubrole == NSAccessibility.Subrole.switch.rawValue
            return (
                isSwitch ? "switch" : "checkbox",
                title ?? Self.summarizeChildText(children),
                on.map { $0 ? "on" : "off" },
                on,
                true,
                ["toggle", "click", "focus"]
            )

        case NSAccessibility.Role.radioButton.rawValue:
            let on = boolValue(rawValue)
            return (
                "radio",
                title ?? Self.summarizeChildText(children),
                nil,
                on,
                true,
                ["select", "click", "focus"]
            )

        case NSAccessibility.Role.button.rawValue,
             NSAccessibility.Role.menuButton.rawValue,
             NSAccessibility.Role.disclosureTriangle.rawValue:
            return (
                "button",
                title ?? Self.summarizeChildText(children),
                nil,
                nil,
                true,
                ["click", "focus", "hover"]
            )

        case NSAccessibility.Role.popUpButton.rawValue:
            return (
                "combobox",
                title,
                stringValue(rawValue),
                nil,
                true,
                ["select", "click", "focus"]
            )

        case NSAccessibility.Role.menuItem.rawValue:
            return (
                "menuItem",
                title ?? Self.summarizeChildText(children),
                nil,
                nil,
                true,
                ["click"]
            )

        case NSAccessibility.Role.textField.rawValue,
             NSAccessibility.Role.textArea.rawValue,
             NSAccessibility.Role.comboBox.rawValue:
            let placeholder = Self.nonEmpty(axObj?.accessibilityPlaceholderValue())
            let val: String?
            if isSecure {
                let len = (rawValue as? String)?.count ?? 0
                val = len == 0 ? "" : "[REDACTED:\(len)]"
            } else {
                val = stringValue(rawValue) ?? ""
            }
            return (
                isSecure ? "passwordInput" : "textInput",
                placeholder,
                val,
                nil,
                true,
                ["setText", "focus", "key", "click"]
            )

        case NSAccessibility.Role.slider.rawValue,
             NSAccessibility.Role.incrementor.rawValue:
            return (
                "slider",
                title,
                stringValue(rawValue),
                nil,
                true,
                ["setValue", "focus", "click"]
            )

        case NSAccessibility.Role.link.rawValue:
            return (
                "link",
                title ?? Self.summarizeChildText(children),
                nil,
                nil,
                true,
                ["click", "hover"]
            )

        case NSAccessibility.Role.scrollArea.rawValue:
            return (
                "scrollViewer",
                nil,
                nil,
                nil,
                true,
                ["scroll"]
            )

        case NSAccessibility.Role.staticText.rawValue:
            let textVal = stringValue(rawValue) ?? title
            return ("text", textVal, nil, nil, false, [])

        case "AXTab":
            return (
                "tab",
                title ?? Self.summarizeChildText(children),
                nil,
                nil,
                true,
                ["select", "click"]
            )

        default:
            if element is NSControl {
                return (
                    "control",
                    title ?? Self.summarizeChildText(children),
                    isSecure ? "[REDACTED]" : stringValue(rawValue),
                    nil,
                    true,
                    ["click", "focus"]
                )
            }
            let hasLabel = Self.nonEmpty(axObj?.accessibilityLabel()) != nil
                || Self.nonEmpty(axObj?.accessibilityHelp()) != nil
            if rawRole == NSAccessibility.Role.group.rawValue && hasLabel {
                return ("container", title ?? Self.summarizeChildText(children), nil, nil, false, [])
            }
            return (nil, title, nil, nil, false, [])
        }
    }

    private func accessibilityChildren(of element: AnyObject) -> [AnyObject] {
        if let axObj = element as? NSAccessibilityProtocol,
           let children = axObj.accessibilityChildren() as? [AnyObject],
           !children.isEmpty {
            return children
        }
        if let view = element as? NSView {
            return view.subviews
        }
        if let win = element as? NSWindow, let content = win.contentView {
            return [content]
        }
        return []
    }

    private func isElementVisible(_ element: AnyObject, window: NSWindow) -> Bool {
        if let win = element as? NSWindow {
            return win.isVisible && win.alphaValue > 0.001
        }
        if let view = element as? NSView {
            return !view.isHidden && view.alphaValue > 0.001
        }
        guard window.isVisible else { return false }
        if let axObj = element as? NSAccessibilityProtocol {
            let frame = axObj.accessibilityFrame()
            if frame != .zero && (frame.width <= 0 || frame.height <= 0) {
                return false
            }
        }
        return true
    }

    private func normalizedTypeName(element: AnyObject, rawRole: String?) -> String {
        if let rawRole, rawRole.hasPrefix("AX") {
            return String(rawRole.dropFirst(2))
        }
        return String(describing: Swift.type(of: element))
    }

    static func primaryScreenHeight() -> Double {
        if let primary = NSScreen.screens.first(where: { $0.frame.origin == .zero }) {
            return Double(primary.frame.height)
        }
        return Double(NSScreen.screens.first?.frame.height ?? 0)
    }

    static func toScreenBounds(_ appKitRect: NSRect, primaryHeight: Double) -> DebugUIScreenBounds {
        guard appKitRect.width > 0, appKitRect.height > 0 else { return DebugUIScreenBounds() }
        let topY = primaryHeight - Double(appKitRect.maxY)
        return DebugUIScreenBounds(
            x: Int(Double(appKitRect.minX).rounded()),
            y: Int(topY.rounded()),
            width: max(1, Int(Double(appKitRect.width).rounded())),
            height: max(1, Int(Double(appKitRect.height).rounded()))
        )
    }

    private static func computeBounds(
        axFrame: NSRect,
        windowFrame: NSRect,
        primaryHeight: Double
    ) -> (DebugUIBounds, DebugUIScreenBounds) {
        guard axFrame.width > 0, axFrame.height > 0 else {
            return (DebugUIBounds(), DebugUIScreenBounds())
        }
        // 窗口内相对坐标（以窗口左上角为原点，和 Windows DIP bounds 保持一致）
        let relX = Double(axFrame.minX - windowFrame.minX)
        let relY = Double(windowFrame.maxY - axFrame.maxY)
        let bounds = DebugUIBounds(x: relX, y: relY, width: Double(axFrame.width), height: Double(axFrame.height))
        let screen = toScreenBounds(axFrame, primaryHeight: primaryHeight)
        return (bounds, screen)
    }

    private static func summarizeChildText(_ children: [DebugUINodeSnapshot]) -> String? {
        guard !children.isEmpty else { return nil }
        var parts: [String] = []
        for child in children {
            for node in child.descendantsAndSelf() {
                guard let t = nonEmpty(node.text), !parts.contains(t) else { continue }
                parts.append(t)
                if parts.count >= 4 { break }
            }
            if parts.count >= 4 { break }
        }
        return parts.isEmpty ? nil : truncate(parts.joined(separator: " "), maxLen: 200)
    }

    private static func nonEmpty(_ value: String?) -> String? {
        guard let trimmed = value?.trimmingCharacters(in: .whitespacesAndNewlines),
              !trimmed.isEmpty else {
            return nil
        }
        return trimmed
    }

    private static func truncate(_ value: String?, maxLen: Int) -> String? {
        guard let trimmed = nonEmpty(value) else { return nil }
        guard trimmed.count > maxLen else { return trimmed }
        return String(trimmed.prefix(maxLen)) + "…"
    }
}
#endif
