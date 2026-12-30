import AppKit
import PastePlusCore

extension RecordPreviewKeys.Modifiers {
    init(_ flags: NSEvent.ModifierFlags) {
        self = []
        if flags.contains(.command) { insert(.command) }
        if flags.contains(.shift) { insert(.shift) }
        if flags.contains(.option) { insert(.option) }
        if flags.contains(.control) { insert(.control) }
    }
}

/// 卡片栏和晾衣架怎样打开和带着预览窗走。跟随光标的小面板不用这个模型，见 `MenuBarDropdownView`。
extension HistoryPanelViewModel {
    var supportsPreview: Bool { deviceBarHost != .dropdown }

    func openPreview(_ item: HistoryPanelItem) {
        // 收藏夹网格自己就占着那块地方。
        guard supportsPreview, openFolderID == nil else { return }
        if selectedItemID != item.id { selectedItemID = item.id }
        RecordPreviewController.shared.open(
            .init(item: item, query: debouncedSearchText), from: .panel
        ) { [weak self] in self?.onClose() }
    }

    func togglePreview(_ item: HistoryPanelItem? = nil) {
        guard supportsPreview else { return }
        let preview = RecordPreviewController.shared
        // 正在看这一条时关掉；点的是别的卡片就换过去。
        if preview.isOpen(from: .panel), item == nil || item?.id == selectedItemID { return preview.close() }
        if let item = item ?? selectedItem { openPreview(item) }
    }

    func syncPreview() {
        let preview = RecordPreviewController.shared
        guard preview.isOpen(from: .panel) else { return }
        guard openFolderID == nil, let selectedItem else { return preview.close() }
        preview.update(.init(item: selectedItem, query: debouncedSearchText), from: .panel)
    }

    /// 预览用到的按键。空格先看收藏夹和多选，它们原来的用法不变。
    func handlePreviewKey(_ event: NSEvent, isEscapeBlocked: Bool) -> Bool {
        let modifiers = RecordPreviewKeys.Modifiers(event.modifierFlags)
        let preview = RecordPreviewController.shared
        let context = RecordPreviewKeys.Context(
            isOpen: supportsPreview && preview.isOpen(from: .panel), isEditingText: event.isEditingText,
            isSearchFocused: isSearchFocused, hasSelectedText: preview.hasSelectedText
        )
        if event.keyCode == 49 {
            guard RecordPreviewKeys.takesSpace(modifiers: modifiers, context: context, isTypingQuery: !searchText.isEmpty && !isBrowsingResults),
                  let item = selectedItem else { return false }
            return handleSpace(on: item, isRepeat: event.isARepeat)
        }
        guard supportsPreview, let action = RecordPreviewKeys.action(keyCode: event.keyCode, modifiers: modifiers, context: context),
              !(action == .close && isEscapeBlocked) else { return false }
        if action == .toggle {
            if !event.isARepeat { togglePreview() }
        } else {
            preview.perform(action)
        }
        return true
    }

    private func handleSpace(on item: HistoryPanelItem, isRepeat: Bool) -> Bool {
        if isMultiSelecting, let record = item.record {
            if !isRepeat { toggleChecked(record, itemID: item.id) }
            return true
        }
        if let summary = item.groupSummary {
            if !isRepeat { toggleFolder(summary.id) }
            return true
        }
        guard supportsPreview else { return false }
        if !isRepeat { togglePreview() }
        return true
    }
}
