#if PASTEPLUS_DEBUG_TOOLS
import AppKit
import Foundation
import ObjectiveC
import PastePlusCore

/// 统一的无障碍访问层：同时支持 AppKit `NSView`/`NSWindow`/`NSCell` 与不声明 `@protocol NSAccessibility`
/// 的 `SwiftUI.AccessibilityNode`，通过 ObjC `responds(to:)` + IMP 动态派发读写属性和触发语义动作。
@MainActor
enum DebugAXAccessor {
    private static var didEnableEnhancedUI = false

    /// 激活进程内 `NSHostingView` 惰性无障碍树（仅在调试控制通道采集时按需开启，无需外部辅助功能权限）。
    static func ensureEnhancedUIEnabled() {
        guard !didEnableEnhancedUI, let app = NSApp else { return }
        didEnableEnhancedUI = true
        let sel = NSSelectorFromString("accessibilitySetValue:forAttribute:")
        if app.responds(to: sel),
           let method = class_getInstanceMethod(object_getClass(app), sel) {
            typealias Fn = @convention(c) (AnyObject, Selector, AnyObject?, NSString) -> Void
            let fn = unsafeBitCast(method_getImplementation(method), to: Fn.self)
            fn(app, sel, NSNumber(value: true), "AXEnhancedUserInterface" as NSString)
        }
    }

    static func role(of obj: AnyObject) -> String? {
        if let raw = callObjectGetter(obj, "accessibilityRole") as? String { return raw }
        return nil
    }

    static func subrole(of obj: AnyObject) -> String? {
        callObjectGetter(obj, "accessibilitySubrole") as? String
    }

    static func identifier(of obj: AnyObject) -> String? {
        callObjectGetter(obj, "accessibilityIdentifier") as? String
    }

    static func label(of obj: AnyObject) -> String? {
        callObjectGetter(obj, "accessibilityLabel") as? String
    }

    static func title(of obj: AnyObject) -> String? {
        callObjectGetter(obj, "accessibilityTitle") as? String
    }

    static func help(of obj: AnyObject) -> String? {
        callObjectGetter(obj, "accessibilityHelp") as? String
    }

    static func placeholder(of obj: AnyObject) -> String? {
        callObjectGetter(obj, "accessibilityPlaceholderValue") as? String
    }

    static func value(of obj: AnyObject) -> Any? {
        callObjectGetter(obj, "accessibilityValue")
    }

    static func minValue(of obj: AnyObject) -> NSNumber? {
        callObjectGetter(obj, "accessibilityMinValue") as? NSNumber
    }

    static func maxValue(of obj: AnyObject) -> NSNumber? {
        callObjectGetter(obj, "accessibilityMaxValue") as? NSNumber
    }

    static func children(of obj: AnyObject) -> [AnyObject]? {
        callObjectGetter(obj, "accessibilityChildren") as? [AnyObject]
    }

    static func parent(of obj: AnyObject) -> AnyObject? {
        if let elem = obj as? NSAccessibilityElementProtocol {
            return elem.accessibilityParent() as AnyObject?
        }
        return callObjectGetter(obj, "accessibilityParent") as AnyObject?
    }

    static func isEnabled(of obj: AnyObject) -> Bool {
        callBoolGetter(obj, "isAccessibilityEnabled") ?? true
    }

    static func isFocused(of obj: AnyObject) -> Bool {
        callBoolGetter(obj, "isAccessibilityFocused") ?? false
    }

    static func isSelected(of obj: AnyObject) -> Bool? {
        callBoolGetter(obj, "isAccessibilitySelected")
    }

    static func frame(of obj: AnyObject) -> NSRect {
        if let elem = obj as? NSAccessibilityElementProtocol {
            return elem.accessibilityFrame()
        }
        if let ax = obj as? NSAccessibilityProtocol {
            return ax.accessibilityFrame()
        }
        guard let nsObj = obj as? NSObject else { return .zero }
        let sel = NSSelectorFromString("accessibilityFrame")
        guard nsObj.responds(to: sel),
              let method = class_getInstanceMethod(object_getClass(nsObj), sel) else {
            return .zero
        }
        typealias Fn = @convention(c) (AnyObject, Selector) -> NSRect
        let fn = unsafeBitCast(method_getImplementation(method), to: Fn.self)
        return fn(nsObj, sel)
    }

    @discardableResult
    static func performPress(on obj: AnyObject) -> Bool {
        callBoolAction(obj, "accessibilityPerformPress")
    }

    @discardableResult
    static func performPick(on obj: AnyObject) -> Bool {
        callBoolAction(obj, "accessibilityPerformPick")
    }

    @discardableResult
    static func performConfirm(on obj: AnyObject) -> Bool {
        callBoolAction(obj, "accessibilityPerformConfirm")
    }

    @discardableResult
    static func performShowMenu(on obj: AnyObject) -> Bool {
        callBoolAction(obj, "accessibilityPerformShowMenu")
    }

    @discardableResult
    static func setValue(_ value: Any?, on obj: AnyObject) -> Bool {
        guard let nsObj = obj as? NSObject else { return false }
        let sel = NSSelectorFromString("setAccessibilityValue:")
        guard nsObj.responds(to: sel),
              let method = class_getInstanceMethod(object_getClass(nsObj), sel) else {
            return false
        }
        typealias Fn = @convention(c) (AnyObject, Selector, AnyObject?) -> Void
        let fn = unsafeBitCast(method_getImplementation(method), to: Fn.self)
        fn(nsObj, sel, value as AnyObject?)
        return true
    }

    @discardableResult
    static func setFocused(_ focused: Bool, on obj: AnyObject) -> Bool {
        callBoolSetter(obj, "setAccessibilityFocused:", focused)
    }

    @discardableResult
    static func setSelected(_ selected: Bool, on obj: AnyObject) -> Bool {
        callBoolSetter(obj, "setAccessibilitySelected:", selected)
    }

    private static func callObjectGetter(_ obj: AnyObject, _ selectorName: String) -> Any? {
        guard let nsObj = obj as? NSObject else { return nil }
        let sel = NSSelectorFromString(selectorName)
        guard nsObj.responds(to: sel) else { return nil }
        return nsObj.perform(sel)?.takeUnretainedValue()
    }

    private static func callBoolGetter(_ obj: AnyObject, _ selectorName: String) -> Bool? {
        guard let nsObj = obj as? NSObject else { return nil }
        let sel = NSSelectorFromString(selectorName)
        guard nsObj.responds(to: sel),
              let method = class_getInstanceMethod(object_getClass(nsObj), sel) else {
            return nil
        }
        typealias Fn = @convention(c) (AnyObject, Selector) -> ObjCBool
        let fn = unsafeBitCast(method_getImplementation(method), to: Fn.self)
        return fn(nsObj, sel).boolValue
    }

    private static func callBoolAction(_ obj: AnyObject, _ selectorName: String) -> Bool {
        callBoolGetter(obj, selectorName) ?? false
    }

    private static func callBoolSetter(_ obj: AnyObject, _ selectorName: String, _ value: Bool) -> Bool {
        guard let nsObj = obj as? NSObject else { return false }
        let sel = NSSelectorFromString(selectorName)
        guard nsObj.responds(to: sel),
              let method = class_getInstanceMethod(object_getClass(nsObj), sel) else {
            return false
        }
        typealias Fn = @convention(c) (AnyObject, Selector, ObjCBool) -> Void
        let fn = unsafeBitCast(method_getImplementation(method), to: Fn.self)
        fn(nsObj, sel, ObjCBool(value))
        return true
    }
}

/// 调试版 macOS 控件树检查器：在主线程遍历 PastePlus 全部窗口及其进程内无障碍树
/// （自动激活 `NSHostingView` 惰性无障碍树，并通过 `DebugAXAccessor` 兼容 `SwiftUI.AccessibilityNode` 与 AppKit 控件）。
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
        let cachedText: String?
    }

    private var refCache: [String: CachedEntry] = [:]
    private var snapshotGeneration: Int64 = 0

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
        var ignored: [String: CachedEntry] = [:]
        return captureTreeInternal(
            windows: windows,
            options: options,
            refreshRefCache: refreshRefCache,
            transientCache: &ignored
        )
    }

    func resolve(
        windows: [LiveWindowEntry],
        selector: DebugUISelector,
        refreshRefCache: Bool = false
    ) -> ResolvedNode? {
        DebugAXAccessor.ensureEnhancedUIEnabled()

        if let ref = selector.ref {
            guard let cached = refCache[ref.lowercased()],
                  let win = cached.window.value,
                  let elem = cached.element.value else {
                return nil
            }
            let liveWin = windows.first(where: { $0.window === win || ($0.window.childWindows?.contains(win) == true) })
            guard let liveWin else { return nil }
            if selector.visibleOnly {
                guard liveWin.isVisible, isElementVisible(elem, window: win) else { return nil }
            }
            let primaryHeight = Self.primaryScreenHeight()
            let snap = buildSnapshot(
                element: elem,
                ref: ref,
                windowKey: cached.windowKey,
                window: win,
                primaryHeight: primaryHeight,
                isPopup: cached.isPopup,
                children: [],
                fallbackText: cached.cachedText
            )
            guard selector.matches(snap) else { return nil }
            return ResolvedNode(ref: ref, windowKey: cached.windowKey, window: win, element: elem, snapshot: snap)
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
        var tempCache: [String: CachedEntry] = [:]
        let (roots, _, _) = captureTreeInternal(
            windows: windows,
            options: opts,
            refreshRefCache: refreshRefCache,
            transientCache: &tempCache
        )
        guard let matched = selector.resolve(roots) else { return nil }
        let key = matched.ref.lowercased()
        guard let cached = (refreshRefCache ? refCache[key] : tempCache[key]),
              let win = cached.window.value,
              let elem = cached.element.value else {
            return nil
        }
        if !refreshRefCache {
            refCache[key] = cached
        }
        return ResolvedNode(ref: matched.ref, windowKey: cached.windowKey, window: win, element: elem, snapshot: matched)
    }

    func query(
        windows: [LiveWindowEntry],
        selector: DebugUISelector,
        limit: Int = 100,
        cacheMatches: Bool = true
    ) -> [DebugUINodeSnapshot] {
        let opts = DebugUITreeOptions(
            window: selector.window,
            maxDepth: 32,
            maxNodes: 4000,
            includeInvisible: !selector.visibleOnly,
            interactiveOnly: false,
            compact: false,
            includePopups: true
        )
        var tempCache: [String: CachedEntry] = [:]
        let (roots, _, _) = captureTreeInternal(
            windows: windows,
            options: opts,
            refreshRefCache: false,
            transientCache: &tempCache
        )
        let matches = selector.matchAll(roots, limit: limit)
        if cacheMatches {
            for match in matches {
                let key = match.ref.lowercased()
                if let entry = tempCache[key] {
                    refCache[key] = entry
                }
            }
        }
        return matches
    }

    private func captureTreeInternal(
        windows: [LiveWindowEntry],
        options: DebugUITreeOptions,
        refreshRefCache: Bool,
        transientCache: inout [String: CachedEntry]
    ) -> (roots: [DebugUINodeSnapshot], totalNodes: Int, truncated: Bool) {
        DebugAXAccessor.ensureEnhancedUIEnabled()

        if refreshRefCache {
            refCache.removeAll(keepingCapacity: true)
        }
        snapshotGeneration += 1
        let generation = snapshotGeneration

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
                generation: generation,
                cacheRefs: refreshRefCache,
                options: options,
                nextID: &nextID,
                totalNodes: &totalNodes,
                truncated: &truncated,
                visited: &visitedIDs,
                transientCache: &transientCache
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
                        generation: generation,
                        cacheRefs: refreshRefCache,
                        options: options,
                        nextID: &nextID,
                        totalNodes: &totalNodes,
                        truncated: &truncated,
                        visited: &visitedIDs,
                        transientCache: &transientCache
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

    // MARK: - Recursive Accessibility Walk

    private func walkElement(
        _ element: AnyObject,
        windowKey: String,
        window: NSWindow,
        primaryHeight: Double,
        depth: Int,
        isPopup: Bool,
        generation: Int64,
        cacheRefs: Bool,
        options: DebugUITreeOptions,
        nextID: inout Int,
        totalNodes: inout Int,
        truncated: inout Bool,
        visited: inout Set<ObjectIdentifier>,
        transientCache: inout [String: CachedEntry]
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

        let ref = "g\(generation):\(windowKey)#\(nextID)"
        nextID += 1
        totalNodes += 1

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
                    generation: generation,
                    cacheRefs: cacheRefs,
                    options: options,
                    nextID: &nextID,
                    totalNodes: &totalNodes,
                    truncated: &truncated,
                    visited: &visited,
                    transientCache: &transientCache
                ) {
                    childSnapshots.append(snap)
                }
            }
        }

        let snapshot = buildSnapshot(
            element: element,
            ref: ref,
            windowKey: windowKey,
            window: window,
            primaryHeight: primaryHeight,
            isPopup: isPopup,
            children: childSnapshots
        )
        let entry = CachedEntry(
            windowKey: windowKey,
            window: WeakBox(window),
            element: WeakBox(element),
            isPopup: isPopup,
            cachedText: snapshot.text
        )
        let lowerKey = ref.lowercased()
        if cacheRefs { refCache[lowerKey] = entry }
        transientCache[lowerKey] = entry
        return snapshot
    }

    private func buildSnapshot(
        element: AnyObject,
        ref: String,
        windowKey: String,
        window: NSWindow,
        primaryHeight: Double,
        isPopup: Bool,
        children: [DebugUINodeSnapshot],
        fallbackText: String? = nil
    ) -> DebugUINodeSnapshot {
        let rawRole = DebugAXAccessor.role(of: element)
        let rawSubrole = DebugAXAccessor.subrole(of: element)
        let automationId = Self.nonEmpty(DebugAXAccessor.identifier(of: element))
        let label = Self.redactAndTruncate(DebugAXAccessor.label(of: element), maxLen: 200)
        let title = Self.redactAndTruncate(DebugAXAccessor.title(of: element), maxLen: 200)
        let help = Self.redactAndTruncate(DebugAXAccessor.help(of: element), maxLen: 200)
        let name = label ?? title
        let visible = isElementVisible(element, window: window)
        let enabled = DebugAXAccessor.isEnabled(of: element)
        let focused = DebugAXAccessor.isFocused(of: element)
        let selectedFlag: Bool? = {
            if let sel = DebugAXAccessor.isSelected(of: element), sel { return true }
            if rawRole == NSAccessibility.Role.radioButton.rawValue
                || rawRole == NSAccessibility.Role.row.rawValue
                || rawRole == "AXTab" {
                return false
            }
            return nil
        }()

        let isSecure = rawSubrole == NSAccessibility.Subrole.secureTextField.rawValue
            || element is NSSecureTextField
            || element is NSSecureTextFieldCell
        let (role, rawText, rawVal, checked, interactive, actions) = extractSemantics(
            element: element,
            rawRole: rawRole,
            rawSubrole: rawSubrole,
            title: title,
            isSecure: isSecure,
            children: children
        )

        let text = Self.redactAndTruncate(rawText ?? fallbackText, maxLen: 200)
        let value: String? = {
            guard let rawVal else { return nil }
            if isSecure { return rawVal }
            return Self.redactAndTruncate(rawVal, maxLen: 240, allowEmpty: true)
        }()

        let typeName = normalizedTypeName(element: element, rawRole: rawRole)
        let axFrame = DebugAXAccessor.frame(of: element)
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
        rawRole: String?,
        rawSubrole: String?,
        title: String?,
        isSecure: Bool,
        children: [DebugUINodeSnapshot]
    ) -> (role: String?, text: String?, value: String?, checked: Bool?, interactive: Bool, actions: [String]) {
        let rawValue = DebugAXAccessor.value(of: element)

        func stringValue(_ raw: Any?) -> String? {
            switch raw {
            case let s as String: return s
            case let n as NSNumber: return n.stringValue
            default: return nil
            }
        }

        func boolValue(_ raw: Any?) -> Bool? {
            if let b = raw as? Bool { return b }
            if let n = raw as? NSNumber { return n.intValue != 0 }
            return nil
        }

        // AppKit NSSwitch 与 SwiftUI .toggleStyle(.switch) 的 role 常为 AXButton、subrole 为 AXSwitch，必须优先识别。
        if rawSubrole == NSAccessibility.Subrole.switch.rawValue || element is NSSwitch {
            let on = boolValue(rawValue)
            return (
                "switch",
                title ?? Self.summarizeChildText(children),
                on.map { $0 ? "on" : "off" },
                on,
                true,
                ["toggle", "click", "focus"]
            )
        }

        switch rawRole {
        case NSAccessibility.Role.checkBox.rawValue:
            let on = boolValue(rawValue)
            return (
                "checkbox",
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
            let placeholder = Self.nonEmpty(DebugAXAccessor.placeholder(of: element))
            let val: String?
            if isSecure {
                let len: Int
                if let field = (element as? NSSecureTextField) ?? ((element as? NSCell)?.controlView as? NSSecureTextField) {
                    len = field.stringValue.count
                } else {
                    len = (rawValue as? String)?.count ?? 0
                }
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
            let hasLabel = Self.nonEmpty(DebugAXAccessor.label(of: element)) != nil
                || Self.nonEmpty(DebugAXAccessor.help(of: element)) != nil
            if rawRole == NSAccessibility.Role.group.rawValue && hasLabel {
                return ("container", title ?? Self.summarizeChildText(children), nil, nil, false, [])
            }
            return (nil, title, nil, nil, false, [])
        }
    }

    private func accessibilityChildren(of element: AnyObject) -> [AnyObject] {
        if let children = DebugAXAccessor.children(of: element), !children.isEmpty {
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
        guard window.isVisible && window.alphaValue > 0.001 else { return false }
        if element is NSWindow {
            return true
        }
        if let view = element as? NSView {
            return view.window === window && !view.isHiddenOrHasHiddenAncestor && view.alphaValue > 0.001
        }
        if let cell = element as? NSCell, let controlView = cell.controlView {
            return controlView.window === window && !controlView.isHiddenOrHasHiddenAncestor && controlView.alphaValue > 0.001
        }
        let frame = DebugAXAccessor.frame(of: element)
        return frame.width > 0 && frame.height > 0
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
            let keepGoing = child.forEachDescendant { node in
                guard let t = nonEmpty(node.text), !parts.contains(t) else { return true }
                parts.append(t)
                return parts.count < 4
            }
            if !keepGoing { break }
        }
        return parts.isEmpty ? nil : truncate(parts.joined(separator: " "), maxLen: 200)
    }

    private static func redactAndTruncate(_ raw: String?, maxLen: Int, allowEmpty: Bool = false) -> String? {
        guard let raw else { return nil }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { return allowEmpty ? "" : nil }
        let redacted = SecretRedactor.redact(trimmed).text
        guard redacted.count > maxLen else { return redacted }
        return String(redacted.prefix(maxLen)) + "…"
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
