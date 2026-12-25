import Foundation

/// 一次批量删除的历史范围。
public struct HistoryDeletion: Equatable, Hashable, Sendable {
    public var kind: HistoryQuery.Kind
    /// 只删除收藏（收藏分类）。
    public var favoritesOnly: Bool
    /// 非收藏分类里，是否连同收藏一起删除。
    public var includingFavorites: Bool

    public init(kind: HistoryQuery.Kind = .all, favoritesOnly: Bool = false, includingFavorites: Bool) {
        self.kind = kind
        self.favoritesOnly = favoritesOnly
        self.includingFavorites = favoritesOnly || includingFavorites
    }

    public static func all(includingFavorites: Bool) -> HistoryDeletion {
        HistoryDeletion(includingFavorites: includingFavorites)
    }

    public func matches(_ record: ClipboardRecord) -> Bool {
        guard kind.matches(record) else { return false }
        if favoritesOnly { return record.favoritedAt != nil }
        return includingFavorites || record.favoritedAt == nil
    }
}

extension HistoryQuery.Kind {
    public func contains(_ kind: ClipboardKind) -> Bool {
        switch self {
        case .all: true
        case .text: kind == .text
        case .link: kind == .link
        case .image: kind == .image
        case .file: kind == .file
        case .textAndLink: kind == .text || kind == .link
        }
    }

    public func matches(_ record: ClipboardRecord) -> Bool {
        switch self {
        case .image:
            return ClipboardImageFileClassifier.matchesImageCategory(record)
        case .all, .text, .link, .file, .textAndLink:
            return contains(record.kind)
        }
    }
}

/// 确认框的键盘焦点：附加勾选项（从上到下编号），或底部按钮。
public enum PanelConfirmationFocus: Equatable, Sendable {
    case option(Int)
    case cancel
    case secondary
    case confirm

    /// Tab 顺序与视觉顺序一致：勾选项在上，按钮在下从左到右。不可用的项跳过。
    public static func order(optionsEnabled: [Bool], hasSecondary: Bool, canConfirm: Bool) -> [PanelConfirmationFocus] {
        var order = optionsEnabled.indices.filter { optionsEnabled[$0] }.map(PanelConfirmationFocus.option)
        order.append(.cancel)
        if hasSecondary { order.append(.secondary) }
        if canConfirm { order.append(.confirm) }
        return order
    }

    /// Tab（或 Shift+Tab）后的焦点，首尾相接；当前项已不可用时回到取消。
    public func advanced(in order: [PanelConfirmationFocus], backward: Bool) -> PanelConfirmationFocus {
        guard let index = order.firstIndex(of: self) else { return .cancel }
        return order[(index + (backward ? order.count - 1 : 1)) % order.count]
    }
}

/// 面板右上角删除按钮的二次确认状态。
///
/// 默认删除当前分类下的全部记录；勾选「删除全部历史记录」后改为清空整个历史。
/// 「同时删除收藏」决定收藏是否一起删除，收藏分类本身总是删除收藏。
/// 焦点默认停在取消按钮，左右方向键切换按钮，Tab 还能走到勾选框（空格切换），回车只执行焦点所在的按钮。
public struct HistoryDeleteConfirmation: Equatable, Sendable {
    public enum Scope: Equatable, Sendable {
        case all
        case favorites
        case kind(HistoryQuery.Kind)
    }

    public enum Choice: Equatable, Sendable {
        case cancel
        case confirm
    }

    public let scope: Scope
    /// 分类名称，例如「文本」「图片」。
    public let scopeTitle: String
    public private(set) var deleteAll = false
    public private(set) var includeFavorites = false
    public private(set) var focusedChoice: Choice = .cancel
    /// 焦点在勾选框上时为它的序号（按显示顺序），在按钮上时为 nil。
    public private(set) var focusedOption: Int?
    private var countedDeletion: HistoryDeletion?
    private var countedValue: Int?

    public init(scope: Scope, scopeTitle: String) {
        self.scope = scope
        self.scopeTitle = scopeTitle
    }

    /// 已经是全部历史时不再提供「删除全部」。
    public var showsDeleteAllOption: Bool { scope != .all }

    /// 收藏分类总是删除收藏，勾选框显示为已勾选且不可改。
    public var includeFavoritesLocked: Bool { scope == .favorites }

    public var optionCount: Int { (showsDeleteAllOption ? 1 : 0) + (includeFavoritesLocked ? 0 : 1) }

    public var focus: PanelConfirmationFocus {
        focusedOption.map(PanelConfirmationFocus.option) ?? (focusedChoice == .confirm ? .confirm : .cancel)
    }

    public var effectiveIncludeFavorites: Bool { includeFavoritesLocked || includeFavorites }

    public var deletesAllHistory: Bool { deleteAll || scope == .all }

    public var deletion: HistoryDeletion {
        if deletesAllHistory { return .all(includingFavorites: effectiveIncludeFavorites) }
        switch scope {
        case .all: return .all(includingFavorites: effectiveIncludeFavorites)
        case .favorites: return HistoryDeletion(favoritesOnly: true, includingFavorites: true)
        case .kind(let kind): return HistoryDeletion(kind: kind, includingFavorites: includeFavorites)
        }
    }

    /// 当前范围的记录数；统计中或范围刚变化时为 nil。
    public var matchingCount: Int? {
        countedDeletion == deletion ? countedValue : nil
    }

    /// 统计完成且没有可删除的记录时不能确认。
    public var canConfirm: Bool { matchingCount != 0 }

    public mutating func setMatchingCount(_ count: Int?, for deletion: HistoryDeletion) {
        countedDeletion = deletion
        countedValue = count
        if !canConfirm { focusedChoice = .cancel }
    }

    public mutating func setDeleteAll(_ value: Bool) {
        guard showsDeleteAllOption else { return }
        deleteAll = value
        if !canConfirm { focusedChoice = .cancel }
    }

    public mutating func setIncludeFavorites(_ value: Bool) {
        guard !includeFavoritesLocked else { return }
        includeFavorites = value
        if !canConfirm { focusedChoice = .cancel }
    }

    /// 左键回到取消，右键移到确认；不可确认时焦点留在取消。
    public mutating func moveFocus(toConfirm: Bool) {
        focusedOption = nil
        focusedChoice = toConfirm && canConfirm ? .confirm : .cancel
    }

    public mutating func focusOption(_ index: Int?) {
        focusedOption = index.flatMap { (0..<optionCount).contains($0) ? $0 : nil }
        if focusedOption != nil { focusedChoice = .cancel }
    }

    /// Tab / Shift+Tab：勾选框和按钮之间循环。
    public mutating func advanceFocus(backward: Bool = false) {
        let order = PanelConfirmationFocus.order(
            optionsEnabled: Array(repeating: true, count: optionCount),
            hasSecondary: false,
            canConfirm: canConfirm
        )
        switch focus.advanced(in: order, backward: backward) {
        case let .option(index): focusOption(index)
        case .confirm: moveFocus(toConfirm: true)
        case .cancel, .secondary: moveFocus(toConfirm: false)
        }
    }
}
