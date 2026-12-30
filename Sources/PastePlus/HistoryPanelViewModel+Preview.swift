import AppKit
import PastePlusCore

/// 历史面板怎样打开和带着预览窗走。菜单栏下拉窗口暂时没有预览。
extension HistoryPanelViewModel {
    var supportsPreview: Bool { deviceBarHost != .dropdown }

    func openPreview(_ item: HistoryPanelItem) {
        // 收藏夹网格自己就占着那块地方。
        guard supportsPreview, openFolderID == nil else { return }
        if selectedItemID != item.id { selectedItemID = item.id }
        RecordPreviewController.shared.open(
            .init(item: item, query: debouncedSearchText),
            edge: appState.settings.historyPanelPlacement.edge
        ) { [weak self] in self?.onClose() }
    }

    func togglePreview(_ item: HistoryPanelItem? = nil) {
        guard supportsPreview else { return }
        let preview = RecordPreviewController.shared
        // 正在看这一条时关掉；点的是别的卡片就换过去。
        if preview.isOpen, item == nil || item?.id == selectedItemID { return preview.close() }
        if let item = item ?? selectedItem { openPreview(item) }
    }

    func syncPreview() {
        let preview = RecordPreviewController.shared
        guard preview.isOpen else { return }
        guard openFolderID == nil, let selectedItem else { return preview.close() }
        preview.update(.init(item: selectedItem, query: debouncedSearchText))
    }

    /// 预览用到的按键。空格先看收藏夹和多选，它们原来的用法不变。
    func handlePreviewKey(_ event: NSEvent, isEscapeBlocked: Bool) -> Bool {
        var modifiers = RecordPreviewKeys.Modifiers()
        if event.modifierFlags.contains(.command) { modifiers.insert(.command) }
        if event.modifierFlags.contains(.shift) { modifiers.insert(.shift) }
        if event.modifierFlags.contains(.option) { modifiers.insert(.option) }
        if event.modifierFlags.contains(.control) { modifiers.insert(.control) }
        let preview = RecordPreviewController.shared
        let context = RecordPreviewKeys.Context(
            isOpen: supportsPreview && preview.isOpen, isEditingText: event.isEditingText,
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
