import AppKit
import PastePlusCore
import SwiftUI

extension SettingsPanelView {
    private enum RetentionPreset: Hashable {
        case days7
        case days30
        case days90
        case forever
        case custom

        var daysString: String? {
            switch self {
            case .days7: "7"
            case .days30: "30"
            case .days90: "90"
            case .forever: "0"
            case .custom: nil
            }
        }
    }

    var historyStorageSettings: some View {
        VStack(alignment: .leading, spacing: 18) {
            historyUsageSummaryCard

            SettingsGroup(
                title: L("保留与容量", "Retention & Capacity"),
                help: L("收藏与收藏夹长期保留，不计入普通历史上限。", "Favorites and collections are kept indefinitely and excluded from limits.")
            ) {
                SettingsRow(
                    title: L("历史保留时间", "Retention Period"),
                    help: L("选「永久」仍受条数和容量上限约束。", "\"Forever\" is still bounded by count and storage limits.")
                ) {
                    VStack(alignment: .trailing, spacing: 8) {
                        SettingsSegmentedPicker(
                            selection: retentionPresetBinding,
                            options: [
                                .init(value: .days7, title: L("7 天", "7d")),
                                .init(value: .days30, title: L("30 天", "30d")),
                                .init(value: .days90, title: L("90 天", "90d")),
                                .init(value: .forever, title: L("永久", "Forever")),
                                .init(value: .custom, title: L("自定义", "Custom"))
                            ]
                        )

                        if shouldShowCustomRetentionField {
                            SettingsBudgetField(
                                text: $historyRetentionText,
                                range: 0...ClipboardHistoryLimits.maximumRetentionDays,
                                unit: L("天", "days")
                            )
                        }
                    }
                }

                SettingsDivider()

                budgetRow(
                    title: L("历史记录上限", "Max History Items"),
                    text: $historyCountText,
                    unit: L("条", "items"),
                    range: ClipboardHistoryLimits.minimumRecordCount...ClipboardHistoryLimits.maximumRecordCount
                )
            }

            if let historyDraftError {
                Label(historyDraftError, appSymbol: "xmark.octagon.fill")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(PanelDesign.warning)
            }
            if let historyRiskMessage {
                Label(historyRiskMessage, appSymbol: "exclamationmark.triangle.fill")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(PanelDesign.warning)
            }

            historyBudgetActionButtons

            SettingsGroup(title: L("清空", "Clear")) {
                SettingsRow(
                    title: L("清空历史记录", "Clear History"),
                    help: L("可选是否保留收藏；待办与二维码不受影响。", "Optional favorite retention; todos and QR codes are kept.")
                ) {
                    Button {
                        confirmClearHistory()
                    } label: {
                        Label(L("清空历史…", "Clear…"), appSymbol: "trash")
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                    .disabled(isClearingHistory)
                }
            }

            if let clearHistoryMessage {
                Label(
                    clearHistoryMessage,
                    appSymbol: clearHistorySucceeded ? "checkmark.circle.fill" : "exclamationmark.triangle.fill"
                )
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(clearHistorySucceeded ? PanelDesign.success : PanelDesign.danger)
            }

            SettingsAdvancedSection(
                isExpanded: advancedBinding(for: .history),
                title: L("高级存储与内存保护预算", "Advanced Storage & Memory Budgets"),
                subtitle: L("单条文本、文本总量、单张图片与磁盘空间配额", "Per-item limits, pixel caps, and disk budgets"),
                hasUnseenBadge: appState.settings.settingsGuidance.hasUnseenFeatures(in: .history, isAdvanced: true),
                customizedCount: historyAdvancedCustomizedCount
            ) {
                SettingsFootnote(
                    L(
                        "以下配额用于防止超大文本或大量图片占满磁盘与内存；调整后点击「应用预算」生效。",
                        "These caps protect disk space and memory from oversized pastes. Click Apply to commit changes."
                    )
                )

                SettingsGroup {
                    budgetRow(
                        title: L("单条文本上限", "Max Text Item Size"),
                        text: $historyTextItemText,
                        unit: "MiB",
                        range: 1...64
                    )
                    SettingsDivider()
                    budgetRow(
                        title: L("文本总量上限", "Total Text Budget"),
                        text: $historyTotalText,
                        unit: "MiB",
                        range: 16...16_384
                    )
                    SettingsDivider()
                    budgetRow(
                        title: L("单张图片上限", "Max Image Size"),
                        text: $historyImageText,
                        unit: "MiB",
                        range: 1...512
                    )
                    SettingsDivider()
                    budgetRow(
                        title: L("单张图片像素上限", "Max Image Pixels"),
                        text: $historyPixelsText,
                        unit: "MP",
                        range: 1...250
                    )
                    SettingsDivider()
                    budgetRow(
                        title: L("图片磁盘总量", "Total Image Disk Budget"),
                        text: $historyDiskText,
                        unit: "GiB",
                        range: 1...1_024,
                        isHighlighted: highlightedTargetID == "history_disk_budget"
                    )
                    .id("history_disk_budget")
                }

                historyBudgetActionButtons
            }
        }
        .alert(L("确认清理历史记录？", "Confirm History Cleanup?"), isPresented: $showHistoryCleanupConfirmation) {
            Button(L("取消", "Cancel"), role: .cancel) {
                pendingHistoryLimits = nil
                pendingHistoryPreview = nil
            }
            Button(L("确认并应用", "Apply"), role: .destructive) {
                guard let pendingHistoryLimits else { return }
                let expectedRevision = pendingHistoryPreview?.revision
                Task { @MainActor in
                    if await appState.applyHistoryLimits(pendingHistoryLimits, expectedRevision: expectedRevision) {
                        historyDraft = pendingHistoryLimits
                        loadHistoryDraftFields()
                        historyDraftError = nil
                    } else {
                        historyDraftError = appState.persistenceMessage ?? L("历史数据已变化，请重新预估后再应用。", "History data changed. Re-estimate before applying.")
                    }
                    self.pendingHistoryLimits = nil
                    self.pendingHistoryPreview = nil
                }
            }
        } message: {
            if let preview = pendingHistoryPreview {
                let textSize = ByteCountFormatter.string(fromByteCount: preview.textBytes, countStyle: .file)
                let imageSize = ByteCountFormatter.string(fromByteCount: preview.imageBytes, countStyle: .file)
                Text(
                    L(
                        "预计删除 \(preview.recordCount) 条记录，释放文本 \(textSize)、图片 \(imageSize)。",
                        "Will remove \(preview.recordCount) items, freeing \(textSize) of text and \(imageSize) of images."
                    )
                )
            }
        }
        .onAppear {
            loadHistoryDraftFields()
        }
    }

    private var historyUsageSummaryCard: some View {
        let usage = appState.historyUsage
        let limits = appState.settings.historyLimits
        let textSize = ByteCountFormatter.string(fromByteCount: usage.textBytes, countStyle: .file)
        let imageSize = ByteCountFormatter.string(fromByteCount: usage.imageBytes, countStyle: .file)
        let diskBudget = ByteCountFormatter.string(fromByteCount: limits.maximumImageDiskBytes, countStyle: .file)
        let isNearDiskBudget = limits.maximumImageDiskBytes > 0
            && Double(usage.imageBytes) >= 0.8 * Double(limits.maximumImageDiskBytes)

        return SettingsGroup(title: L("当前用量", "Current Usage")) {
            SettingsRow(
                title: L("历史记录占用", "Stored History"),
                detail: L(
                    "共 \(usage.recordCount) 条 · 文本 \(textSize) · 图片 \(imageSize) / \(diskBudget)",
                    "\(usage.recordCount) items · \(textSize) text · \(imageSize) / \(diskBudget) images"
                )
            ) {
                Text("\(usage.recordCount) \(L("条", "items"))")
                    .font(PanelDesign.captionFont.monospacedDigit())
                    .foregroundStyle(PanelDesign.textSecondary)
            }

            if isNearDiskBudget {
                SettingsDivider()

                SettingsInlineHintRow(
                    message: L(
                        "图片磁盘占用已达上限的 80% 以上，可调大「图片磁盘总量」。",
                        "Image usage has reached 80%+ of your disk budget."
                    ),
                    actionTitle: L("调整预算 →", "Adjust Budget →")
                ) {
                    navigateTo(
                        section: .history,
                        expandAdvanced: true,
                        highlightID: "history_disk_budget"
                    )
                }
            }
        }
    }

    private var historyBudgetActionButtons: some View {
        HStack {
            Button(L("恢复默认值", "Reset")) {
                historyDraft = .default
                loadHistoryDraftFields()
                historyDraftError = nil
                historyRiskMessage = nil
            }
            .buttonStyle(CapsuleActionButtonStyle())

            Spacer()

            Button(L("应用预算", "Apply")) {
                Task { @MainActor in await applyHistoryDraft() }
            }
            .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
        }
    }

    private var retentionPresetBinding: Binding<RetentionPreset> {
        Binding(
            get: {
                if isCustomRetentionSelected {
                    return .custom
                }
                switch historyRetentionText.trimmingCharacters(in: .whitespacesAndNewlines) {
                case "7": return .days7
                case "30": return .days30
                case "90": return .days90
                case "0": return .forever
                default: return .custom
                }
            },
            set: { preset in
                if let days = preset.daysString {
                    isCustomRetentionSelected = false
                    historyRetentionText = days
                } else {
                    isCustomRetentionSelected = true
                }
            }
        )
    }

    private var shouldShowCustomRetentionField: Bool {
        if isCustomRetentionSelected {
            return true
        }
        let trimmed = historyRetentionText.trimmingCharacters(in: .whitespacesAndNewlines)
        return !["7", "30", "90", "0"].contains(trimmed)
    }

    private var historyAdvancedCustomizedCount: Int {
        let current = appState.settings.historyLimits
        let defaults = ClipboardHistoryLimits.default
        var count = 0
        if current.maximumTextItemBytes != defaults.maximumTextItemBytes { count += 1 }
        if current.maximumTotalTextBytes != defaults.maximumTotalTextBytes { count += 1 }
        if current.maximumImageBytes != defaults.maximumImageBytes { count += 1 }
        if current.maximumImagePixels != defaults.maximumImagePixels { count += 1 }
        if current.maximumImageDiskBytes != defaults.maximumImageDiskBytes { count += 1 }
        return count
    }

    /// 系统确认框可以带复选框：默认保留收藏和收藏夹，勾选后一起删除。
    private func confirmClearHistory() {
        Task { @MainActor in
            let total = appState.historyUsage.recordCount
            let removable = await appState.historyDeletionCount(.all(includingFavorites: false)) ?? total
            let protected = max(0, total - removable)
            let groupCount = appState.groups.count
            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = L("清空剪贴板历史？", "Clear Clipboard History?")
            alert.informativeText = L(
                "当前共 \(total) 条记录，其中收藏 \(protected) 条默认保留。将删除历史记录和对应的图片，此操作无法撤销；待办和二维码不受影响。",
                "\(total) items total (\(protected) favorites kept by default). This deletes history items and their images and cannot be undone. Todos and QR codes are kept."
            )
            let includeFavorites = NSButton(
                checkboxWithTitle: groupCount > 0
                    ? L("同时删除收藏和 \(groupCount) 个收藏夹", "Also delete favorites and \(groupCount) collections")
                    : L("同时删除收藏项", "Also delete favorites"),
                target: nil,
                action: nil
            )
            includeFavorites.state = .off
            includeFavorites.isEnabled = protected > 0 || groupCount > 0
            alert.accessoryView = includeFavorites
            let clearButton = alert.addButton(withTitle: L("清空", "Clear"))
            clearButton.hasDestructiveAction = true
            alert.addButton(withTitle: L("取消", "Cancel"))
            NSApp.activate(ignoringOtherApps: true)
            guard alert.runModal() == .alertFirstButtonReturn else { return }

            isClearingHistory = true
            defer { isClearingHistory = false }
            if let removed = await appState.clearHistory(includingFavorites: includeFavorites.state == .on) {
                clearHistoryMessage = removed > 0
                    ? L("已清空 \(removed) 条记录。", "Cleared \(removed) items.")
                    : L("没有可清空的记录。", "No items to clear.")
                clearHistorySucceeded = true
            } else {
                clearHistoryMessage = appState.persistenceMessage ?? L("清空失败。", "Failed to clear history.")
                clearHistorySucceeded = false
            }
        }
    }

    private func budgetRow(
        title: String,
        text: Binding<String>,
        unit: String,
        range: ClosedRange<Int>,
        isHighlighted: Bool = false
    ) -> some View {
        SettingsRow(title: title, isHighlighted: isHighlighted) {
            SettingsBudgetField(text: text, range: range, unit: unit)
        }
    }

    func loadHistoryDraftFields() {
        historyCountText = "\(historyDraft.maximumRecordCount)"
        historyTextItemText = "\(max(1, historyDraft.maximumTextItemBytes / 1_048_576))"
        historyTotalText = "\(max(16, historyDraft.maximumTotalTextBytes / 1_048_576))"
        historyImageText = "\(max(1, historyDraft.maximumImageBytes / 1_048_576))"
        historyPixelsText = "\(max(1, historyDraft.maximumImagePixels / 1_000_000))"
        historyDiskText = "\(max(1, historyDraft.maximumImageDiskBytes / 1_073_741_824))"
        historyRetentionText = "\(historyDraft.retentionDays)"
        isCustomRetentionSelected = ![7, 30, 90, 0].contains(historyDraft.retentionDays)
    }

    private func applyHistoryDraft() async {
        do {
            let limits = ClipboardHistoryLimits(
                retentionDays: try parseBudgetInt(historyRetentionText, field: L("保留时间", "Retention Period")),
                maximumRecordCount: try parseBudgetInt(historyCountText, field: L("记录条数", "Max History Items")),
                maximumTextItemBytes: try multiplied(parseBudgetInt(historyTextItemText, field: L("单条文本", "Max Text Item Size")), by: 1_048_576, field: L("单条文本", "Max Text Item Size")),
                maximumTotalTextBytes: Int64(try multiplied(parseBudgetInt(historyTotalText, field: L("文本总量", "Total Text Budget")), by: 1_048_576, field: L("文本总量", "Total Text Budget"))),
                maximumImageBytes: Int64(try multiplied(parseBudgetInt(historyImageText, field: L("单张图片", "Max Image Size")), by: 1_048_576, field: L("单张图片", "Max Image Size"))),
                maximumImagePixels: Int64(try multiplied(parseBudgetInt(historyPixelsText, field: L("图片像素", "Max Image Pixels")), by: 1_000_000, field: L("图片像素", "Max Image Pixels"))),
                maximumImageDiskBytes: try multiplied(parseBudgetInt(historyDiskText, field: L("图片磁盘总量", "Total Image Disk Budget")), by: 1_073_741_824, field: L("图片磁盘总量", "Total Image Disk Budget"))
            )
            let validated = try limits.validated()
            historyDraftError = nil
            historyRiskMessage = validated.exceedsDefaultRiskThreshold ? L("当前预算高于默认值 4 倍，请确认磁盘和内存空间充足。", "Current budget is over 4x the default. Ensure sufficient disk space and memory.") : nil
            switch await appState.previewHistoryLimits(validated) {
            case let .failure(error):
                historyDraftError = L("预算校验失败：\(error.localizedDescription)", "Budget validation failed: \(error.localizedDescription)")
            case let .success(preview) where !preview.isEmpty:
                pendingHistoryLimits = validated
                pendingHistoryPreview = preview
                showHistoryCleanupConfirmation = true
            case let .success(preview):
                if await appState.applyHistoryLimits(validated, expectedRevision: preview.revision) {
                    historyDraft = validated
                } else {
                    historyDraftError = appState.persistenceMessage ?? L("历史数据已变化，请重新预估后再应用。", "History data changed. Re-estimate before applying.")
                }
            }
        } catch {
            historyDraftError = error.localizedDescription
        }
    }

    private func parseBudgetInt(_ text: String, field: String) throws -> Int {
        do {
            let value = try HistoryBudgetInputParser.parseUnsignedInteger(
                text,
                range: 0...Int64.max
            )
            guard value <= Int64(Int.max) else { throw HistoryBudgetInputError.overflow }
            return Int(value)
        } catch HistoryBudgetInputError.overflow {
            throw BudgetInputError.overflow(field)
        } catch {
            throw BudgetInputError.invalid(field)
        }
    }

    private func multiplied(_ value: Int, by multiplier: Int, field: String) throws -> Int {
        do {
            let result = try HistoryBudgetInputParser.scaled(Int64(value), by: Int64(multiplier))
            guard result <= Int64(Int.max) else { throw HistoryBudgetInputError.overflow }
            return Int(result)
        } catch {
            throw BudgetInputError.overflow(field)
        }
    }

    private func multiplied(_ value: Int, by multiplier: Int64, field: String) throws -> Int64 {
        do {
            return try HistoryBudgetInputParser.scaled(Int64(value), by: multiplier)
        } catch {
            throw BudgetInputError.overflow(field)
        }
    }
}

private enum BudgetInputError: LocalizedError {
    case invalid(String)
    case overflow(String)

    var errorDescription: String? {
        switch self {
        case let .invalid(field): return L("\(field)必须是有效的非负整数（仅允许数字和正确的分组符）。", "\(field) must be a valid non-negative integer.")
        case let .overflow(field): return L("\(field)数值过大，已拒绝应用。", "\(field) value is too large and was rejected.")
        }
    }
}
