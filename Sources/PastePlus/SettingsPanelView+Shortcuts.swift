import PastePlusCore
import SwiftUI

extension SettingsPanelView {
    var shortcutSettings: some View {
        let guidance = appState.settings.settingsGuidance

        return VStack(alignment: .leading, spacing: 20) {
            SettingsGroup(
                title: L("全局快捷键", "Global Shortcuts"),
                help: L("全局生效；F1–F20 可单键设置。", "Works in any app. F1–F20 work without modifiers.")
            ) {
                SettingsRow(title: L("历史快捷键", "History Shortcut")) {
                    ShortcutRecorderView(hotKey: assignmentBinding(for: .history))
                        .frame(width: 170, height: 28)
                }

                SettingsDivider()

                SettingsRow(title: L("截图快捷键", "Screenshot Shortcut")) {
                    ShortcutRecorderView(hotKey: assignmentBinding(for: .screenshot))
                        .frame(width: 170, height: 28)
                }

                SettingsDivider()

                SettingsRow(
                    title: L("截图 OCR 快捷键", "Screenshot OCR Shortcut"),
                    help: L("识别文字并翻译（macOS 15+）。", "Recognize and translate text (macOS 15+).")
                ) {
                    ShortcutRecorderView(hotKey: assignmentBinding(for: .ocrScreenshot))
                        .frame(width: 170, height: 28)
                }

                SettingsDivider()

                SettingsRow(
                    title: L("待办快捷键", "Todos Shortcut"),
                    detail: todoShortcutModeStatusDetail
                ) {
                    ShortcutRecorderView(hotKey: assignmentBinding(for: .todo))
                        .frame(width: 170, height: 28)
                }

                SettingsDivider()

                SettingsInlineHintRow(
                    message: L(
                        "支持改为在历史面板内打开待办标签页。",
                        "Optionally open the Todos tab inside History instead."
                    ),
                    actionTitle: L("前往「通用 › 高级设置」修改 →", "Change in General › Advanced →")
                ) {
                    navigateTo(
                        section: .general,
                        expandAdvanced: true,
                        highlightID: "open_todo_in_history"
                    )
                }

                SettingsDivider()

                SettingsRow(title: L("拼图快捷键", "Collage Shortcut")) {
                    ShortcutRecorderView(hotKey: assignmentBinding(for: .collage))
                        .frame(width: 170, height: 28)
                }

                SettingsDivider()

                SettingsRow(
                    title: L("切换贴图穿透", "Toggle Pin Click-Through"),
                    help: L("一键切换全部屏幕贴图的鼠标穿透状态（默认未绑定）。", "Globally toggle click-through on all screen pins (unbound by default).")
                ) {
                    ShortcutRecorderView(hotKey: assignmentBinding(for: .pinClickThroughToggle))
                        .frame(width: 170, height: 28)
                }
            }

            HStack(spacing: 8) {
                Button {
                    applyDraftHotKeys(draftAssignmentSet)
                } label: {
                    Label(L("应用快捷键", "Apply"), appSymbol: "checkmark")
                }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                .disabled(!hotKeysHaveChanges)

                Spacer()
            }

            if let hotKeyMessage = appState.hotKeyMessage {
                shortcutFeedbackBanner(hotKeyMessage)
            }

            SettingsAdvancedSection(
                isExpanded: advancedBinding(for: .shortcuts),
                subtitle: L(
                    "面板内快捷键、截图面板快捷键、快速操作与固定按键速查",
                    "In-panel, screenshot tools, quick actions, and built-in key reference"
                ),
                hasUnseenBadge: guidance.hasUnseenFeatures(in: .shortcuts, isAdvanced: true),
                customizedCount: shortcutsAdvancedCustomizedCount
            ) {
                inPanelShortcutsGroup

                screenshotPanelShortcutsGroup

                quickActionsSection

                screenshotPresetShortcutsSection

                historyPanelFixedKeysCard

                HStack(spacing: 8) {
                    Button {
                        var reset = HotKeyAssignmentSet.from(settings: AppSettings())
                        reset.screenshotQuickPresets = screenshotQuickPresets.map { preset in
                            var cleared = preset
                            cleared.hotKey = nil
                            return cleared
                        }
                        applyDraftHotKeys(reset)
                    } label: {
                        Label(L("恢复默认快捷键", "Reset All Shortcuts"), appSymbol: "arrow.counterclockwise")
                    }
                    .buttonStyle(CapsuleActionButtonStyle())

                    Spacer()
                }

                SettingsFootnote(
                    L(
                        "冲突时覆盖原项（截图快捷键优先）；按 Delete 清空。",
                        "Conflicts replace previous bindings (screenshot shortcuts protected). Press Delete to clear."
                    )
                )
            }
        }
    }

    private var inPanelShortcutsGroup: some View {
        SettingsGroup(
            title: L("面板内快捷键", "In-Panel Shortcuts"),
            help: L("仅在历史面板或截图标注时生效。", "Active only in the history panel or screenshot annotation.")
        ) {
            SettingsRow(
                title: L("贴图快捷键", "Pin Shortcut"),
                help: L("将截图或历史项贴到屏幕。", "Pin a screenshot or history item.")
            ) {
                ShortcutRecorderView(hotKey: assignmentBinding(for: .pin))
                    .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(
                title: L("收藏／取消收藏", "Favorite"),
                help: L("切换选中历史项的收藏状态。", "Toggle favorite on the selected item.")
            ) {
                ShortcutRecorderView(hotKey: assignmentBinding(for: .favorite))
                    .frame(width: 170, height: 28)
            }
        }
    }

    private var screenshotPanelShortcutsGroup: some View {
        SettingsGroup(
            title: L("截图面板快捷键", "Screenshot Panel Shortcuts"),
            help: L(
                "仅在截图面板出现后才能触发（复制、保存、长截图、OCR、录屏与取色需先框选区域）；输入文字标注时单键快捷键会自动暂停，避免误触。",
                "Only active after the screenshot panel appears (Copy, Save, Long Screenshot, OCR, Record, and Color Picker require an active selection). Single-key shortcuts pause while typing text annotations."
            ),
            isNew: isFeatureNew(FeatureBadgeCatalog.screenshotPanelShortcuts)
        ) {
            SettingsRow(
                title: L("复制快捷键", "Copy Shortcut"),
                help: L("截图标注时复制当前画面。", "Copy during screenshot annotation.")
            ) {
                ShortcutRecorderView(hotKey: assignmentBinding(for: .copy))
                    .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(
                title: L("保存图片", "Save Screenshot"),
                help: L("将当前截图导出为图片文件。", "Export the screenshot to an image file.")
            ) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .screenshotSave),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(
                title: L("长截图", "Long Screenshot"),
                help: L("滚动选区内容并自动拼接长图。", "Scroll inside the region to stitch a long image.")
            ) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .screenshotLongCapture),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(
                title: L("文字识别（OCR）", "OCR Text"),
                help: L("识别截图中的文字，支持复制与翻译。", "Recognize text in the capture to copy or translate.")
            ) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .screenshotOCR),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(
                title: L("区域录屏", "Record Region"),
                help: L("录制选区画面并导出为 MP4 或 GIF。", "Record the selected region as MP4 or GIF.")
            ) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .screenshotRecord),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(
                title: L("取色器", "Color Picker"),
                help: L("吸取屏幕像素颜色，单击即可复制。", "Sample any pixel color; click to copy.")
            ) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .screenshotColorPicker),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(title: L("上一截图区域", "Prev Region")) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .previousScreenshotRegion),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }

            SettingsDivider()

            SettingsRow(title: L("下一截图区域", "Next Region")) {
                ShortcutRecorderView(
                    hotKey: assignmentBinding(for: .nextScreenshotRegion),
                    allowsSingleKey: true
                )
                .frame(width: 170, height: 28)
            }
        }
    }

    private var quickActionsSection: some View {
        VStack(alignment: .leading, spacing: 7) {
            SettingsGroupHeader(
                title: L("快速操作", "Quick Actions"),
                help: L(
                    "全局可用；文本含链接，按历史顺序取第 1–5 项（收藏按最近收藏），下载存至「通用 › 文件保存」中的位置。",
                    "Global; Text includes links. Picks #1–5 from history (Favorites by newest). Downloads save to the folder in General › File Saving."
                )
            ) {
                Button {
                    var next = draftAssignmentSet
                    next.quickActions.append(QuickActionBinding())
                    applyDraftHotKeys(next)
                } label: {
                    Label(L("添加规则", "Add Rule"), appSymbol: "plus")
                }
                .buttonStyle(CapsuleActionButtonStyle())
            }

            SettingsGroup {
                if !quickActions.isEmpty {
                    quickActionHeaderRow
                }
                ForEach(quickActions) { binding in
                    SettingsDivider()
                    quickActionRow(binding)
                }
                if quickActions.isEmpty {
                    Text(L("暂无规则，点击右上角添加。", "No rules yet. Click Add Rule to create one."))
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.textMuted)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(14)
                }
            }
        }
    }

    private var historyPanelFixedKeysCard: some View {
        let entries: [(key: String, desc: String)] = [
            ("⌘F", L("聚焦搜索框", "Focus Search")),
            ("⌘1 – ⌘7", L("切换对应标签页", "Switch to Tab 1–7")),
            ("Tab / ⇧Tab", L("循环切换标签页", "Cycle Tabs")),
            ("← / → / ↑ / ↓", L("移动选中项", "Move Selection")),
            ("Return", L("粘贴选中项", "Paste Selected")),
            ("Space", L("展开收藏夹 / 多选勾选", "Toggle Folder / Check")),
            ("⌘N", L("将选中项转为待办", "Convert Selection to Todo")),
            ("⌘G", L("新建收藏夹", "New Collection")),
            ("⌘⌫", L("删除选中项", "Delete Selected")),
            ("Esc", L("清搜索 / 退多选 / 关闭", "Clear Search / Exit / Close"))
        ]

        return SettingsGroup(
            title: L("历史面板固定按键速查", "History Panel Key Reference"),
            footer: L("以上按键在历史面板内固定可用，无需配置。", "These shortcuts are built into the History panel.")
        ) {
            LazyVGrid(
                columns: [
                    GridItem(.flexible(minimum: 180), spacing: 12),
                    GridItem(.flexible(minimum: 180), spacing: 12)
                ],
                spacing: 8
            ) {
                ForEach(entries, id: \.key) { entry in
                    HStack(spacing: 8) {
                        Text(entry.key)
                            .font(.system(size: 10, weight: .semibold, design: .monospaced))
                            .foregroundStyle(PanelDesign.textPrimary)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 3)
                            .background(PanelDesign.bgHighlight)
                            .clipShape(PanelChromeShape(role: .control, corner: 5))
                            .overlay(
                                PanelChromeBorder(
                                    role: .control,
                                    color: PanelDesign.borderSubtle,
                                    calibrationColor: PanelDesign.accent,
                                    corner: 5
                                )
                            )
                        Text(entry.desc)
                            .font(PanelDesign.captionFont)
                            .foregroundStyle(PanelDesign.textSecondary)
                            .lineLimit(1)
                        Spacer(minLength: 0)
                    }
                }
            }
            .padding(14)
        }
    }

    @ViewBuilder
    private var screenshotPresetShortcutsSection: some View {
        SettingsGroup(
            title: L("截图快速预设", "Screenshot Quick Presets"),
            help: L("预设内容可在「截图」设置页配置；此处可直接修改全局快捷键。", "Configure preset actions and folders in Screenshot settings; edit shortcuts here.")
        ) {
            if screenshotQuickPresets.isEmpty {
                SettingsInlineHintRow(
                    message: L("暂无快速预设。", "No screenshot quick presets yet."),
                    actionTitle: L("前往「截图」添加 →", "Add in Screenshot →")
                ) {
                    navigateTo(section: .screenshot)
                }
            } else {
                ForEach(Array(screenshotQuickPresets.enumerated()), id: \.element.id) { index, preset in
                    if index > 0 {
                        SettingsDivider()
                    }
                    SettingsRow(
                        title: preset.displayTitle,
                        detail: preset.action.title
                    ) {
                        ShortcutRecorderView(hotKey: assignmentBinding(for: .screenshotQuickPreset(preset.id)))
                            .frame(width: 170, height: 28)
                    }
                }
            }
        }
    }

    func shortcutFeedbackBanner(_ hotKeyMessage: String) -> some View {
        let isSuccess = hotKeyMessage.hasPrefix("快捷键已应用") || hotKeyMessage.hasPrefix("Shortcuts applied")
        let isHardFailure = hotKeyMessage.contains("失败")
            || hotKeyMessage.contains("其他应用")
            || hotKeyMessage.localizedCaseInsensitiveContains("failed")
            || hotKeyMessage.localizedCaseInsensitiveContains("another app")
        return Label(
            hotKeyMessage,
            appSymbol: isSuccess ? "checkmark.circle.fill" : "exclamationmark.triangle.fill"
        )
        .font(.system(size: 11, weight: .medium))
        .foregroundStyle(
            isSuccess
                ? PanelDesign.success
                : (isHardFailure ? PanelDesign.danger : PanelDesign.warning)
        )
    }

    private var todoShortcutModeStatusDetail: String {
        if !appState.settings.historyTabs.containsTodos {
            return L("「待办」标签当前已隐藏，快捷键将打开独立待办面板。", "Todos tab is hidden; opens standalone Todos panel.")
        }
        if appState.settings.openTodoInHistoryPanel {
            return L("当前模式：在历史面板内切换到「待办」标签。", "Current mode: opens Todos tab inside History panel.")
        }
        return L("当前模式：打开独立待办面板。", "Current mode: opens standalone Todos panel.")
    }

    private var shortcutsAdvancedCustomizedCount: Int {
        let s = appState.settings
        let defaults = AppSettings()
        var count = 0
        if s.pinHotKey != defaults.pinHotKey { count += 1 }
        if s.favoriteHotKey != defaults.favoriteHotKey { count += 1 }
        if s.copyHotKey != defaults.copyHotKey { count += 1 }
        if s.screenshotSaveHotKey != defaults.screenshotSaveHotKey { count += 1 }
        if s.screenshotLongCaptureHotKey != defaults.screenshotLongCaptureHotKey { count += 1 }
        if s.screenshotOCRHotKey != defaults.screenshotOCRHotKey { count += 1 }
        if s.screenshotRecordHotKey != defaults.screenshotRecordHotKey { count += 1 }
        if s.screenshotColorPickerHotKey != defaults.screenshotColorPickerHotKey { count += 1 }
        if s.previousScreenshotRegionHotKey != defaults.previousScreenshotRegionHotKey { count += 1 }
        if s.nextScreenshotRegionHotKey != defaults.nextScreenshotRegionHotKey { count += 1 }
        if s.quickActions != defaults.quickActions { count += 1 }
        if s.screenshotQuickPresets != defaults.screenshotQuickPresets { count += 1 }
        if s.pinClickThroughToggleHotKey != defaults.pinClickThroughToggleHotKey { count += 1 }
        return count
    }

    // MARK: - Quick Actions & Assignment Helpers

    private static let quickActionRecorderWidth: CGFloat = 150

    private var quickActionHeaderRow: some View {
        HStack(spacing: 8) {
            Text(L("动作 · 来源 · 序号", "Action · Source · Position"))
                .frame(maxWidth: .infinity, alignment: .leading)
            Text(L("快捷键", "Shortcut"))
                .frame(width: Self.quickActionRecorderWidth, alignment: .leading)
            Color.clear
                .frame(width: PanelDesign.toolbarIconSize, height: 1)
        }
        .font(PanelDesign.captionFont)
        .foregroundStyle(PanelDesign.textMuted)
        .padding(.horizontal, 14)
        .padding(.vertical, 7)
    }

    private func quickActionRow(_ binding: QuickActionBinding) -> some View {
        HStack(spacing: 8) {
            SettingsMenuChip(segments: [
                quickActionSegment(
                    binding, label: L("动作", "Action"), keyPath: \.action,
                    values: QuickAction.allCases, title: \.title
                ),
                quickActionSegment(
                    binding, label: L("来源", "Source"), keyPath: \.source,
                    values: QuickActionSource.allCases, title: \.title
                ),
                quickActionSegment(
                    binding, label: L("序号", "Position"), keyPath: \.position,
                    values: Array(1...5), title: { L("第 \($0) 项", "#\($0)") }
                )
            ])
            .frame(maxWidth: .infinity)

            ShortcutRecorderView(hotKey: assignmentBinding(for: .quickAction(binding.id)))
                .frame(width: Self.quickActionRecorderWidth, height: 28)

            Button {
                var next = draftAssignmentSet
                next.quickActions.removeAll { $0.id == binding.id }
                applyDraftHotKeys(next)
            } label: {
                Image(appSymbol: "trash")
            }
            .buttonStyle(IconOnlyButtonStyle())
            .help(L("删除规则", "Delete Rule"))
            .accessibilityLabel(L("删除规则：\(binding.title)", "Delete Rule: \(binding.title)"))
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 7)
    }

    private func quickActionSegment<Value: Hashable>(
        _ binding: QuickActionBinding,
        label: String,
        keyPath: WritableKeyPath<QuickActionBinding, Value>,
        values: [Value],
        title: (Value) -> String
    ) -> SettingsMenuChip.Segment {
        let selection = quickActionBinding(for: binding.id, keyPath: keyPath, fallback: binding[keyPath: keyPath])
        let current = selection.wrappedValue
        return SettingsMenuChip.Segment(
            id: label,
            label: label,
            title: title(current),
            options: values.map { value in
                SettingsMenuChip.Option(
                    id: title(value),
                    title: title(value),
                    isSelected: value == current,
                    select: { selection.wrappedValue = value }
                )
            }
        )
    }

    private func quickActionBinding<Value>(
        for id: UUID,
        keyPath: WritableKeyPath<QuickActionBinding, Value>,
        fallback: Value
    ) -> Binding<Value> {
        Binding {
            quickActions.first { $0.id == id }?[keyPath: keyPath] ?? fallback
        } set: { value in
            var next = draftAssignmentSet
            guard let index = next.quickActions.firstIndex(where: { $0.id == id }) else { return }
            next.quickActions[index][keyPath: keyPath] = value
            applyDraftHotKeys(next)
        }
    }

    func applyDraftHotKeys(_ set: HotKeyAssignmentSet) {
        _ = appState.applyHotKeys(set)
        applyDraftAssignment(HotKeyAssignmentSet.from(settings: appState.settings))
    }

    private var hotKeysHaveChanges: Bool {
        historyHotKey != appState.settings.historyHotKey
            || quickActions != appState.settings.quickActions
            || screenshotQuickPresets != appState.settings.screenshotQuickPresets
            || favoriteHotKey != appState.settings.favoriteHotKey
            || todoHotKey != appState.settings.todoHotKey
            || collageHotKey != appState.settings.collageHotKey
            || screenshotHotKey != appState.settings.screenshotHotKey
            || ocrScreenshotHotKey != appState.settings.ocrScreenshotHotKey
            || pinHotKey != appState.settings.pinHotKey
            || copyHotKey != appState.settings.copyHotKey
            || screenshotSaveHotKey != appState.settings.screenshotSaveHotKey
            || screenshotLongCaptureHotKey != appState.settings.screenshotLongCaptureHotKey
            || screenshotOCRHotKey != appState.settings.screenshotOCRHotKey
            || screenshotRecordHotKey != appState.settings.screenshotRecordHotKey
            || screenshotColorPickerHotKey != appState.settings.screenshotColorPickerHotKey
            || previousScreenshotRegionHotKey != appState.settings.previousScreenshotRegionHotKey
            || nextScreenshotRegionHotKey != appState.settings.nextScreenshotRegionHotKey
            || pinClickThroughToggleHotKey != (appState.settings.pinClickThroughToggleHotKey ?? .unset)
    }

    var draftAssignmentSet: HotKeyAssignmentSet {
        HotKeyAssignmentSet(
            history: historyHotKey,
            todo: todoHotKey,
            collage: collageHotKey,
            screenshot: screenshotHotKey,
            ocrScreenshot: ocrScreenshotHotKey,
            pin: pinHotKey,
            copy: copyHotKey,
            previousScreenshotRegion: previousScreenshotRegionHotKey,
            nextScreenshotRegion: nextScreenshotRegionHotKey,
            quickActions: quickActions,
            screenshotQuickPresets: screenshotQuickPresets,
            favorite: favoriteHotKey,
            screenshotSave: screenshotSaveHotKey,
            screenshotLongCapture: screenshotLongCaptureHotKey,
            screenshotOCR: screenshotOCRHotKey,
            screenshotRecord: screenshotRecordHotKey,
            screenshotColorPicker: screenshotColorPickerHotKey,
            pinClickThroughToggle: pinClickThroughToggleHotKey
        )
    }

    func assignmentBinding(for slot: HotKeySlot) -> Binding<HotKey> {
        Binding {
            draftAssignmentSet.hotKey(for: slot)
        } set: { hotKey in
            applyHotKeyAssignment(hotKey, to: slot)
        }
    }

    private func applyHotKeyAssignment(_ hotKey: HotKey, to slot: HotKeySlot) {
        guard !isApplyingHotKeyAssignment else { return }
        if draftAssignmentSet.hotKey(for: slot) == hotKey { return }
        isApplyingHotKeyAssignment = true
        defer { isApplyingHotKeyAssignment = false }

        let result = HotKeyAssignmentPolicy.assign(hotKey, to: slot, in: draftAssignmentSet)
        if result.rejected, let blockedBy = result.blockedBy {
            appState.hotKeyMessage = L(
                "该组合已被「\(blockedBy.settingsTitle)」占用，截图快捷键不会被替换。",
                "This shortcut is already used by \"\(blockedBy.settingsTitle)\". Screenshot shortcuts cannot be overwritten."
            )
            DiagnosticLogger.warn(.settings, "assign rejected slot=\(slot.settingsTitle) blockedBy=\(blockedBy.settingsTitle)")
            return
        }
        applyDraftAssignment(result.set)
        let applied = appState.applyHotKeys(result.set)
        applyDraftAssignment(HotKeyAssignmentSet.from(settings: appState.settings))
        if applied, !result.cleared.isEmpty {
            let names = result.cleared.map { result.set.settingsTitle(for: $0) }.joined(separator: L("、", ", "))
            appState.hotKeyMessage = L(
                "已与「\(names)」冲突，已清空该项并应用当前快捷键。",
                "Conflicted with \"\(names)\". Cleared the previous binding and applied the new shortcut."
            )
            DiagnosticLogger.info(.settings, "assign cleared \(names) for \(slot.settingsTitle)")
        }
    }

    func syncShortcutDraftsFromSettings() {
        applyDraftAssignment(HotKeyAssignmentSet.from(settings: appState.settings))
    }

    private func applyDraftAssignment(_ set: HotKeyAssignmentSet) {
        historyHotKey = set.history
        todoHotKey = set.todo
        collageHotKey = set.collage
        screenshotHotKey = set.screenshot
        ocrScreenshotHotKey = set.ocrScreenshot
        pinHotKey = set.pin
        copyHotKey = set.copy
        previousScreenshotRegionHotKey = set.previousScreenshotRegion
        nextScreenshotRegionHotKey = set.nextScreenshotRegion
        quickActions = set.quickActions
        screenshotQuickPresets = set.screenshotQuickPresets
        favoriteHotKey = set.favorite
        screenshotSaveHotKey = set.screenshotSave
        screenshotLongCaptureHotKey = set.screenshotLongCapture
        screenshotOCRHotKey = set.screenshotOCR
        screenshotRecordHotKey = set.screenshotRecord
        screenshotColorPickerHotKey = set.screenshotColorPicker
        pinClickThroughToggleHotKey = set.pinClickThroughToggle
    }
}
