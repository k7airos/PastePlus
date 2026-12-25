#if PASTEPLUS_DEBUG_TOOLS
import Foundation

/// DIP / AppKit 点坐标矩形（相对窗口或全局屏幕）。
public struct DebugUIBounds: Equatable, Sendable {
    public var x: Double
    public var y: Double
    public var width: Double
    public var height: Double

    public init(x: Double = 0, y: Double = 0, width: Double = 0, height: Double = 0) {
        self.x = x
        self.y = y
        self.width = width
        self.height = height
    }

    public var centerX: Double { x + width / 2.0 }
    public var centerY: Double { y + height / 2.0 }
    public var isNonEmpty: Bool { width > 0 && height > 0 }

    public func toJSON() -> ControlJSONValue {
        .object([
            "x": .double((x * 100).rounded() / 100),
            "y": .double((y * 100).rounded() / 100),
            "width": .double((width * 100).rounded() / 100),
            "height": .double((height * 100).rounded() / 100)
        ])
    }
}

/// 屏幕全局左上角坐标矩形（用于 CGEvent 点击与外部脚本定位，与 Windows screenBounds 对齐）。
public struct DebugUIScreenBounds: Equatable, Sendable {
    public var x: Int
    public var y: Int
    public var width: Int
    public var height: Int

    public init(x: Int = 0, y: Int = 0, width: Int = 0, height: Int = 0) {
        self.x = x
        self.y = y
        self.width = width
        self.height = height
    }

    public var centerX: Int { x + width / 2 }
    public var centerY: Int { y + height / 2 }
    public var isNonEmpty: Bool { width > 0 && height > 0 }

    public func toJSON() -> ControlJSONValue {
        .object([
            "x": .int(Int64(x)),
            "y": .int(Int64(y)),
            "width": .int(Int64(width)),
            "height": .int(Int64(height))
        ])
    }
}

/// 控件树节点快照（与 Windows UiNodeSnapshot 字段严格对齐）。
public struct DebugUINodeSnapshot: Equatable, Sendable {
    public var ref: String
    public var window: String
    public var type: String
    public var role: String?
    public var subrole: String?
    public var automationId: String?
    public var name: String?
    public var tooltip: String?
    public var text: String?
    public var value: String?
    public var checked: Bool?
    public var selected: Bool?
    public var visible: Bool
    public var enabled: Bool
    public var focused: Bool
    public var interactive: Bool
    public var isPopup: Bool
    public var actions: [String]
    public var bounds: DebugUIBounds
    public var screenBounds: DebugUIScreenBounds
    public var children: [DebugUINodeSnapshot]

    public init(
        ref: String,
        window: String,
        type: String,
        role: String? = nil,
        subrole: String? = nil,
        automationId: String? = nil,
        name: String? = nil,
        tooltip: String? = nil,
        text: String? = nil,
        value: String? = nil,
        checked: Bool? = nil,
        selected: Bool? = nil,
        visible: Bool = true,
        enabled: Bool = true,
        focused: Bool = false,
        interactive: Bool = false,
        isPopup: Bool = false,
        actions: [String] = [],
        bounds: DebugUIBounds = DebugUIBounds(),
        screenBounds: DebugUIScreenBounds = DebugUIScreenBounds(),
        children: [DebugUINodeSnapshot] = []
    ) {
        self.ref = ref
        self.window = window
        self.type = type
        self.role = role
        self.subrole = subrole
        self.automationId = automationId
        self.name = name
        self.tooltip = tooltip
        self.text = text
        self.value = value
        self.checked = checked
        self.selected = selected
        self.visible = visible
        self.enabled = enabled
        self.focused = focused
        self.interactive = interactive
        self.isPopup = isPopup
        self.actions = actions
        self.bounds = bounds
        self.screenBounds = screenBounds
        self.children = children
    }

    public var hasSemanticInfo: Bool {
        interactive
            || focused
            || Self.hasText(automationId)
            || Self.hasText(name)
            || Self.hasText(tooltip)
            || Self.hasText(text)
            || Self.hasText(value)
            || checked != nil
            || selected != nil
            || isPopup
    }

    public func toJSON(includeChildren: Bool = true, compact: Bool = false) -> ControlJSONValue {
        var obj: [String: ControlJSONValue] = [
            "ref": .string(ref),
            "window": .string(window),
            "type": .string(type)
        ]
        if let role, Self.hasText(role) { obj["role"] = .string(role) }
        if let subrole, Self.hasText(subrole) { obj["subrole"] = .string(subrole) }
        if let automationId, Self.hasText(automationId) { obj["automationId"] = .string(automationId) }
        if let name, Self.hasText(name) { obj["name"] = .string(name) }
        if let tooltip, Self.hasText(tooltip) { obj["tooltip"] = .string(tooltip) }
        if let text, Self.hasText(text) { obj["text"] = .string(text) }
        if let value { obj["value"] = .string(value) }
        if let checked { obj["checked"] = .bool(checked) }
        if let selected { obj["selected"] = .bool(selected) }

        if !compact || !visible { obj["visible"] = .bool(visible) }
        if !compact || !enabled { obj["enabled"] = .bool(enabled) }
        if focused { obj["focused"] = .bool(true) }
        if interactive { obj["interactive"] = .bool(true) }
        if isPopup { obj["isPopup"] = .bool(true) }

        if !actions.isEmpty {
            obj["actions"] = .array(actions.map { .string($0) })
        }
        if bounds.isNonEmpty {
            obj["bounds"] = bounds.toJSON()
        }
        if screenBounds.isNonEmpty {
            obj["screenBounds"] = screenBounds.toJSON()
        }
        if includeChildren, !children.isEmpty {
            obj["children"] = .array(children.map { $0.toJSON(includeChildren: true, compact: compact) })
        }
        return .object(obj)
    }

    /// 零中间数组分配的深度优先遍历；回调返回 `false` 立即早停，避免值类型子树 O(N·D²) 拷贝。
    @discardableResult
    public func forEachDescendant(_ visit: (DebugUINodeSnapshot) -> Bool) -> Bool {
        if !visit(self) { return false }
        for child in children {
            if !child.forEachDescendant(visit) { return false }
        }
        return true
    }

    public func descendantsAndSelf() -> [DebugUINodeSnapshot] {
        var result: [DebugUINodeSnapshot] = []
        forEachDescendant { node in
            result.append(node)
            return true
        }
        return result
    }

    public static func pruneTree(
        _ roots: [DebugUINodeSnapshot],
        interactiveOnly: Bool,
        compact: Bool
    ) -> [DebugUINodeSnapshot] {
        guard interactiveOnly || compact else { return roots }
        var result: [DebugUINodeSnapshot] = []
        for root in roots {
            result.append(contentsOf: pruneNode(root, interactiveOnly: interactiveOnly, compact: compact))
        }
        return result
    }

    private static func pruneNode(
        _ node: DebugUINodeSnapshot,
        interactiveOnly: Bool,
        compact: Bool
    ) -> [DebugUINodeSnapshot] {
        var prunedChildren: [DebugUINodeSnapshot] = []
        for child in node.children {
            prunedChildren.append(contentsOf: pruneNode(child, interactiveOnly: interactiveOnly, compact: compact))
        }

        let keep = interactiveOnly
            ? node.interactive
            : (node.hasSemanticInfo || prunedChildren.count > 1)

        if keep {
            var copy = node
            copy.children = prunedChildren
            return [copy]
        }
        return prunedChildren
    }

    private static func hasText(_ value: String?) -> Bool {
        guard let value else { return false }
        return !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }
}

public struct DebugUITreeOptions: Equatable, Sendable {
    public var window: String?
    public var maxDepth: Int
    public var maxNodes: Int
    public var includeInvisible: Bool
    public var interactiveOnly: Bool
    public var compact: Bool
    public var includePopups: Bool

    public init(
        window: String? = nil,
        maxDepth: Int = 24,
        maxNodes: Int = 2500,
        includeInvisible: Bool = false,
        interactiveOnly: Bool = false,
        compact: Bool = false,
        includePopups: Bool = true
    ) {
        self.window = window
        self.maxDepth = maxDepth
        self.maxNodes = maxNodes
        self.includeInvisible = includeInvisible
        self.interactiveOnly = interactiveOnly
        self.compact = compact
        self.includePopups = includePopups
    }

    public static func parse(_ params: [String: ControlJSONValue]) -> DebugUITreeOptions {
        let depth = params["maxDepth"]?.intValue ?? params["depth"]?.intValue ?? 24
        let nodes = params["maxNodes"]?.intValue ?? 2500
        return DebugUITreeOptions(
            window: readNonEmpty(params, "window"),
            maxDepth: min(64, max(1, depth)),
            maxNodes: min(10000, max(1, nodes)),
            includeInvisible: params["includeInvisible"]?.boolValue ?? false,
            interactiveOnly: params["interactiveOnly"]?.boolValue ?? false,
            compact: params["compact"]?.boolValue ?? false,
            includePopups: params["includePopups"]?.boolValue ?? true
        )
    }

    public static func readNonEmpty(_ params: [String: ControlJSONValue], _ key: String) -> String? {
        guard let raw = params[key]?.stringValue?.trimmingCharacters(in: .whitespacesAndNewlines),
              !raw.isEmpty else {
            return nil
        }
        return raw
    }
}

/// 控件查询选择器（与 Windows UiSelector 字段与优先匹配规则一致）。
public struct DebugUISelector: Equatable, Sendable {
    public var ref: String?
    public var window: String?
    public var automationId: String?
    public var name: String?
    public var nameContains: String?
    public var text: String?
    public var textContains: String?
    public var tooltip: String?
    public var type: String?
    public var role: String?
    public var interactive: Bool?
    public var visibleOnly: Bool
    public var enabled: Bool?
    public var index: Int

    public init(
        ref: String? = nil,
        window: String? = nil,
        automationId: String? = nil,
        name: String? = nil,
        nameContains: String? = nil,
        text: String? = nil,
        textContains: String? = nil,
        tooltip: String? = nil,
        type: String? = nil,
        role: String? = nil,
        interactive: Bool? = nil,
        visibleOnly: Bool = true,
        enabled: Bool? = nil,
        index: Int = 0
    ) {
        self.ref = ref
        self.window = window
        self.automationId = automationId
        self.name = name
        self.nameContains = nameContains
        self.text = text
        self.textContains = textContains
        self.tooltip = tooltip
        self.type = type
        self.role = role
        self.interactive = interactive
        self.visibleOnly = visibleOnly
        self.enabled = enabled
        self.index = max(0, index)
    }

    public var hasAnyFilter: Bool {
        ref != nil
            || window != nil
            || automationId != nil
            || name != nil
            || nameContains != nil
            || text != nil
            || textContains != nil
            || tooltip != nil
            || type != nil
            || role != nil
            || interactive != nil
            || enabled != nil
    }

    public static func parse(_ params: [String: ControlJSONValue], ignoreTopLevelText: Bool = false) -> DebugUISelector {
        let hasNestedSelector = params["selector"]?.objectValue != nil
        let source = params["selector"]?.objectValue ?? params
        let includeInvisible = source["includeInvisible"]?.boolValue ?? false
        return DebugUISelector(
            ref: DebugUITreeOptions.readNonEmpty(source, "ref") ?? DebugUITreeOptions.readNonEmpty(params, "ref"),
            window: DebugUITreeOptions.readNonEmpty(source, "window") ?? DebugUITreeOptions.readNonEmpty(params, "window"),
            automationId: DebugUITreeOptions.readNonEmpty(source, "automationId") ?? DebugUITreeOptions.readNonEmpty(source, "id"),
            name: DebugUITreeOptions.readNonEmpty(source, "name"),
            nameContains: DebugUITreeOptions.readNonEmpty(source, "nameContains"),
            text: (!hasNestedSelector && ignoreTopLevelText) ? nil : DebugUITreeOptions.readNonEmpty(source, "text"),
            textContains: DebugUITreeOptions.readNonEmpty(source, "textContains"),
            tooltip: DebugUITreeOptions.readNonEmpty(source, "tooltip"),
            type: DebugUITreeOptions.readNonEmpty(source, "type"),
            role: DebugUITreeOptions.readNonEmpty(source, "role"),
            interactive: source["interactive"]?.boolValue ?? source["interactiveOnly"]?.boolValue,
            visibleOnly: source["visibleOnly"]?.boolValue ?? !includeInvisible,
            enabled: source["enabled"]?.boolValue,
            index: max(0, source["index"]?.intValue ?? params["index"]?.intValue ?? 0)
        )
    }

    public func matches(_ node: DebugUINodeSnapshot) -> Bool {
        if let ref, !eq(node.ref, ref) { return false }
        if let window, !eq(node.window, window) { return false }
        if visibleOnly, !node.visible { return false }
        if let enabled, node.enabled != enabled { return false }
        if let interactive, node.interactive != interactive { return false }
        if let type, !eq(node.type, type) { return false }
        if let role, !eq(node.role, role) { return false }
        if let automationId, !eq(node.automationId, automationId) { return false }
        if let name, !eq(node.name, name) { return false }
        if let nameContains, !contains(node.name, nameContains) { return false }
        if let tooltip, !contains(node.tooltip, tooltip) { return false }

        if let text {
            let hit = eq(node.text, text) || eq(node.name, text) || eq(node.value, text)
            if !hit { return false }
        }
        if let textContains {
            let hit = contains(node.text, textContains)
                || contains(node.name, textContains)
                || contains(node.value, textContains)
                || contains(node.tooltip, textContains)
            if !hit { return false }
        }
        return true
    }

    public func matchAll(_ roots: [DebugUINodeSnapshot], limit: Int = 200) -> [DebugUINodeSnapshot] {
        guard limit > 0 else { return [] }
        var result: [DebugUINodeSnapshot] = []
        for root in roots {
            let shouldContinue = root.forEachDescendant { node in
                if matches(node) {
                    result.append(node)
                    if result.count >= limit { return false }
                }
                return true
            }
            if !shouldContinue { break }
        }
        return result
    }

    /// 优先命中交互节点（如 Button），避免按文本查找时落到内部静态文本上。
    public func resolve(_ roots: [DebugUINodeSnapshot]) -> DebugUINodeSnapshot? {
        let all = matchAll(roots, limit: max(64, index + 16))
        guard !all.isEmpty else { return nil }

        if ref == nil, type == nil, interactive == nil {
            let interactiveNodes = all.filter(\.interactive)
            if index < interactiveNodes.count {
                return interactiveNodes[index]
            }
        }
        return index < all.count ? all[index] : nil
    }

    private func eq(_ lhs: String?, _ rhs: String) -> Bool {
        guard let lhs else { return false }
        return lhs.caseInsensitiveCompare(rhs) == .orderedSame
    }

    private func contains(_ haystack: String?, _ needle: String) -> Bool {
        guard let haystack else { return false }
        return haystack.range(of: needle, options: [.caseInsensitive, .diacriticInsensitive]) != nil
    }
}

/// 将人性化快捷键组合（如 "Cmd+F"、"Ctrl+Shift+V"、"Enter"、"Escape"、"F5"）解析为 macOS 虚拟键码与修饰标志。
public struct DebugUIKeySpec: Equatable, Sendable {
    public struct Modifiers: OptionSet, Equatable, Sendable {
        public let rawValue: UInt64
        public init(rawValue: UInt64) { self.rawValue = rawValue }

        public static let command = Modifiers(rawValue: 1 << 0)
        public static let shift   = Modifiers(rawValue: 1 << 1)
        public static let option  = Modifiers(rawValue: 1 << 2)
        public static let control = Modifiers(rawValue: 1 << 3)
    }

    public var modifiers: Modifiers
    public var keyCode: UInt16

    public init(modifiers: Modifiers, keyCode: UInt16) {
        self.modifiers = modifiers
        self.keyCode = keyCode
    }

    public static func parse(_ chord: String) -> Result<DebugUIKeySpec, ParseError> {
        let parts = chord
            .split(separator: "+")
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
        guard !parts.isEmpty else {
            return .failure(.empty)
        }

        var modifiers: Modifiers = []
        var mainKey: UInt16?

        for (idx, token) in parts.enumerated() {
            let isLast = idx == parts.count - 1
            if !isLast, let mod = parseModifier(token) {
                modifiers.insert(mod)
                continue
            }
            if isLast, let code = parseKeyCode(token) {
                mainKey = code
                continue
            }
            return .failure(.unknownToken(token))
        }

        guard let mainKey else {
            return .failure(.missingMainKey)
        }
        return .success(DebugUIKeySpec(modifiers: modifiers, keyCode: mainKey))
    }

    public enum ParseError: Error, Equatable, CustomStringConvertible {
        case empty
        case unknownToken(String)
        case missingMainKey

        public var description: String {
            switch self {
            case .empty: return "Key chord is empty."
            case .unknownToken(let token): return "Unknown key token '\(token)'."
            case .missingMainKey: return "Missing main key in chord."
            }
        }
    }

    private static func parseModifier(_ token: String) -> Modifiers? {
        switch token.lowercased() {
        case "cmd", "command", "meta", "super", "win": return .command
        case "shift": return .shift
        case "alt", "opt", "option": return .option
        case "ctrl", "control": return .control
        default: return nil
        }
    }

    private static func parseKeyCode(_ token: String) -> UInt16? {
        switch token.lowercased() {
        case "a": return 0
        case "s": return 1
        case "d": return 2
        case "f": return 3
        case "h": return 4
        case "g": return 5
        case "z": return 6
        case "x": return 7
        case "c": return 8
        case "v": return 9
        case "b": return 11
        case "q": return 12
        case "w": return 13
        case "e": return 14
        case "r": return 15
        case "y": return 16
        case "t": return 17
        case "1": return 18
        case "2": return 19
        case "3": return 20
        case "4": return 21
        case "6": return 22
        case "5": return 23
        case "=", "equal", "plus": return 24
        case "9": return 25
        case "7": return 26
        case "-", "minus": return 27
        case "8": return 28
        case "0": return 29
        case "]", "bracketright": return 30
        case "o": return 31
        case "u": return 32
        case "[", "bracketleft": return 33
        case "i": return 34
        case "p": return 35
        case "enter", "return": return 36
        case "l": return 37
        case "j": return 38
        case "k": return 40
        case ";", "semicolon": return 41
        case ",", "comma": return 43
        case "/", "slash": return 44
        case "n": return 45
        case "m": return 46
        case ".", "period": return 47
        case "tab": return 48
        case "space", "spacebar": return 49
        case "backspace", "back": return 51
        case "esc", "escape": return 53
        case "f17": return 64
        case "f18": return 79
        case "f19": return 80
        case "f20": return 90
        case "f5": return 96
        case "f6": return 97
        case "f7": return 98
        case "f3": return 99
        case "f8": return 100
        case "f9": return 101
        case "f11": return 103
        case "f13": return 105
        case "f16": return 106
        case "f14": return 107
        case "f10": return 109
        case "f12": return 111
        case "f15": return 113
        case "home": return 115
        case "pageup", "pgup": return 116
        case "delete", "del", "forwarddelete": return 117
        case "f4": return 118
        case "end": return 119
        case "f2": return 120
        case "pagedown", "pgdn": return 121
        case "f1": return 122
        case "left", "arrowleft": return 123
        case "right", "arrowright": return 124
        case "down", "arrowdown": return 125
        case "up", "arrowup": return 126
        default: return nil
        }
    }
}

/// 将任意 Unicode 文本按 UnicodeScalar 边界切成不超过 `maxUTF16Units`（默认 20，SkyLight SLSEventRecord 上限）
/// 的片段，既避免 WindowServer 静默截断，也绝不拆裂 UTF-16 代理对（Emoji / 增补平面汉字）。
public enum DebugUIUnicodeChunker {
    public static func chunk(_ text: String, maxUTF16Units: Int = 20) -> [String] {
        guard !text.isEmpty else { return [] }
        let limit = max(2, maxUTF16Units)
        var chunks: [String] = []
        var current = ""
        var currentUnits = 0

        for scalar in text.unicodeScalars {
            let units = scalar.utf16.count
            if currentUnits + units > limit, !current.isEmpty {
                chunks.append(current)
                current = ""
                currentUnits = 0
            }
            current.unicodeScalars.append(scalar)
            currentUnits += units
        }
        if !current.isEmpty {
            chunks.append(current)
        }
        return chunks
    }
}
#endif
