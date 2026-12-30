import Foundation

/// 钉图窗口左键双击触发的预置动作（macOS 与 Windows 双端共用同一套序列化 key 与默认行为）。
public enum PinDoubleClickAction: String, Codable, CaseIterable, Sendable, Identifiable {
    case editAnnotations
    case closePin
    case actualSize
    case copy
    case download
    case saveAs
    case recognizeText
    case toggleClickThrough
    case none

    public static let `default`: Self = .editAnnotations

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .editAnnotations:
            L("重新编辑", "Edit Annotations")
        case .closePin:
            L("关闭钉图", "Close Pin")
        case .actualSize:
            L("恢复原始尺寸 (100%)", "Actual Size (100%)")
        case .copy:
            L("复制", "Copy")
        case .download:
            L("下载", "Download")
        case .saveAs:
            L("另存为…", "Save As…")
        case .recognizeText:
            L("识别文字", "Recognize Text")
        case .toggleClickThrough:
            L("鼠标穿透", "Click-Through")
        case .none:
            L("无操作", "Do Nothing")
        }
    }

    public init(rawValueOrDefault rawValue: String?) {
        guard let trimmed = rawValue?.trimmingCharacters(in: .whitespacesAndNewlines),
              !trimmed.isEmpty
        else {
            self = .default
            return
        }
        if let exact = Self(rawValue: trimmed) {
            self = exact
            return
        }
        let lowered = trimmed.lowercased()
        self = Self.allCases.first { $0.rawValue.lowercased() == lowered } ?? .default
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        let raw = try? container.decode(String.self)
        self = Self(rawValueOrDefault: raw)
    }
}

/// 钉图双击事件经交互边界校验后的最终派发结果。
public enum PinDoubleClickResolution: Equatable, Sendable {
    case editAnnotations
    case closePin
    case actualSize
    case smartMagnifyFallback
    case copy
    case download
    case saveAs
    case recognizeText
    case toggleClickThrough
    case ignored
}

/// 钉图双击派发策略与右键菜单动态标注规则（纯函数，macOS 与 Windows 行为对齐）。
public enum PinDoubleClickPolicy {
    /// 动态格式化钉图右键菜单标题：
    /// - 仅在 `configuredAction != .none && itemAction == configuredAction` 时追加双击标注；
    /// - 若菜单项本身带有键盘快捷键提示（如 `Esc`、`Ctrl+E`），合并至同一对括号中（如 `关闭钉图（Esc / 双击）`），杜绝重复括号；
    /// - 若菜单项无键盘快捷键提示，直接拼接 `（双击）` / ` (Double-click)`。
    public static func menuTitle(
        _ baseTitle: String,
        shortcutHint: String? = nil,
        itemAction: PinDoubleClickAction,
        configuredAction: PinDoubleClickAction
    ) -> String {
        let isDoubleClick = configuredAction != .none && itemAction == configuredAction
        let trimmedShortcut = shortcutHint?.trimmingCharacters(in: .whitespacesAndNewlines)
        let hasShortcut = !(trimmedShortcut?.isEmpty ?? true)
        let doubleClickTag = L("双击", "Double-click")

        if hasShortcut, let shortcut = trimmedShortcut {
            let combined = isDoubleClick ? "\(shortcut) / \(doubleClickTag)" : shortcut
            return baseTitle + L("（\(combined)）", " (\(combined))")
        }
        if isDoubleClick {
            return baseTitle + L("（\(doubleClickTag)）", " (\(doubleClickTag))")
        }
        return baseTitle
    }

    /// 结合交互边界状态解析一次左键双击应当执行的动作。
    public static func resolve(
        configuredAction: PinDoubleClickAction,
        isClickThrough: Bool,
        hasModifierKeys: Bool,
        isModalOrMenuOpen: Bool,
        isEditableImage: Bool,
        isImageContent: Bool,
        isOCRSupported: Bool = true,
        nonEditableEditFallbackToSmartMagnify: Bool = false
    ) -> PinDoubleClickResolution {
        guard !isClickThrough, !hasModifierKeys, !isModalOrMenuOpen else {
            return .ignored
        }

        switch configuredAction {
        case .none:
            return .ignored
        case .editAnnotations:
            if isEditableImage {
                return .editAnnotations
            }
            return nonEditableEditFallbackToSmartMagnify ? .smartMagnifyFallback : .actualSize
        case .closePin:
            return .closePin
        case .actualSize:
            return .actualSize
        case .copy:
            return .copy
        case .download:
            return .download
        case .saveAs:
            return .saveAs
        case .recognizeText:
            return (isImageContent && isOCRSupported) ? .recognizeText : .ignored
        case .toggleClickThrough:
            return .toggleClickThrough
        }
    }
}
