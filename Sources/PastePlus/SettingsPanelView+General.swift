import AppKit
import PastePlusCore
import SwiftUI

extension SettingsPanelView {
    var generalSettings: some View {
        let currentVersion = SettingsGuidance.currentAppVersion()
        let guidance = appState.settings.settingsGuidance

        return VStack(alignment: .leading, spacing: 20) {
            if !guidance.quickStartDismissed {
                SettingsQuickStartCard(
                    historyShortcut: appState.settings.historyHotKey.displayString,
                    screenshotShortcut: appState.settings.screenshotHotKey.displayString,
                    accessibilityGranted: accessibilityGranted,
                    screenCaptureGranted: screenCaptureGranted,
                    onOpenAccessibility: { openAccessibilitySettings() },
                    onOpenScreenCapture: { openScreenCaptureSettings() },
                    onDismiss: {
                        appState.updateSettings {
                            $0.settingsGuidance.dismissQuickStart()
                        }
                    }
                )
            } else if guidance.shouldShowUpdateBanner(currentVersion: currentVersion) {
                SettingsUpdateMicroBanner(
                    version: currentVersion,
                    onOpenChangelog: {
                        NSWorkspace.shared.open(AppLinks.changelogURL)
                    },
                    onDismiss: {
                        appState.updateSettings {
                            $0.settingsGuidance.dismissUpdateBanner(version: currentVersion)
                        }
                    }
                )
            }

            SettingsGroup(title: L("基本", "General")) {
                SettingsRow(title: L("语言", "Language")) {
                    SettingsSegmentedPicker(
                        selection: languageBinding,
                        options: AppLanguage.allCases.map {
                            .init(value: $0, title: $0.compactDisplayName)
                        }
                    )
                }

                SettingsDivider()

                SettingsRow(
                    title: L("开机自启动", "Launch at Login"),
                    detail: launchAtLoginDetail,
                    isEnabled: appState.launchAtLoginStatus.canToggle
                ) {
                    SettingsToggle(isOn: launchAtLoginBinding)
                        .disabled(!appState.launchAtLoginStatus.canToggle)
                }

                SettingsDivider()

                SettingsRow(title: L("暂停监听剪贴板", "Pause Clipboard Monitoring")) {
                    SettingsToggle(isOn: pausedBinding)
                }
            }

            SettingsGroup(title: L("面板布局", "Panel Layout")) {
                SettingsRow(title: L("历史面板形态", "History Panel Style"), help: historyPanelStyleHelp) {
                    SettingsSegmentedPicker(
                        selection: historyPanelStyleBinding,
                        options: HistoryPanelStyle.allCases.map {
                            .init(value: $0, title: historyPanelStyleTitle($0))
                        }
                    )
                }

                if appState.settings.historyPanelStyle != .cursor {
                    SettingsDivider()

                    SettingsRow(title: L("历史面板位置", "History Panel Position")) {
                        SettingsSegmentedPicker(
                            selection: historyPanelPlacementBinding,
                            options: [
                                .init(value: .bottom, title: L("底部", "Bottom"), systemImage: "rectangle.bottomthird.inset.filled"),
                                .init(value: .top, title: L("顶部", "Top"), systemImage: "rectangle.topthird.inset.filled")
                            ]
                        )
                    }
                }

                if appState.settings.historyPanelStyle == .clothesline {
                    SettingsDivider()

                    SettingsInlineHintRow(
                        message: L("晾衣架支持在卡片与工具条内透过自定义背景图。", "Clothesline slices a custom backdrop inside cards and toolbar."),
                        actionTitle: L("搭配面板背景图 →", "Panel Backdrop →")
                    ) {
                        navigateTo(
                            section: .appearance,
                            expandAdvanced: true,
                            highlightID: "panel_backdrop"
                        )
                    }
                }
            }

            basicSoundFeedbackGroup

            SettingsGroup(title: L("文件保存", "File Saving")) {
                SettingsRow(
                    title: L("图片与下载位置", "Images & Downloads"),
                    detail: exportDirectoryDetail,
                    help: L("用于截图保存、钉图保存、历史下载、拼图与二维码导出", "Used for screenshots, pinned images, downloads, collages, and QR exports")
                ) {
                    HStack(spacing: 8) {
                        if !appState.settings.exportDirectoryPath.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                            Button(L("恢复默认", "Reset")) {
                                appState.updateSettings {
                                    $0.exportDirectoryPath = ""
                                }
                            }
                            .buttonStyle(CapsuleActionButtonStyle())
                        }
                        Button {
                            chooseExportDirectory()
                        } label: {
                            Label(L("选择…", "Choose…"), appSymbol: "folder")
                        }
                        .buttonStyle(CapsuleActionButtonStyle())
                    }
                }

                SettingsDivider()

                SettingsInlineHintRow(
                    message: L(
                        "默认保存为 PNG，可在高级设置切换 JPEG / HEIC",
                        "Saves as PNG by default — switch to JPEG / HEIC in Advanced"
                    ),
                    actionTitle: L("前往设置 →", "Configure →")
                ) {
                    navigateTo(
                        section: .general,
                        expandAdvanced: true,
                        highlightID: "image_export_format"
                    )
                }
            }

            SettingsGroup(title: L("更新", "Updates")) {
                SettingsRow(title: L("软件更新", "Software Update"), detail: updateStatusDetail) {
                    Button {
                        updates.checkForUpdates()
                    } label: {
                        if updates.pendingInstallVersion != nil {
                            Label(L("立即安装", "Install Now"), appSymbol: "square.and.arrow.down")
                        } else {
                            Label(L("检查更新", "Check Now"), appSymbol: "arrow.clockwise")
                        }
                    }
                    .buttonStyle(CapsuleActionButtonStyle(
                        isProminent: updates.availableVersion != nil || updates.pendingInstallVersion != nil
                    ))
                    .disabled(!updates.isConfigured)
                }

                SettingsDivider()

                SettingsRow(
                    title: L("自动检查更新", "Check Automatically"),
                    help: L("每小时检查一次，有新版本时通知。", "Checks hourly and notifies on new versions."),
                    isEnabled: updates.isConfigured
                ) {
                    SettingsToggle(isOn: Binding(
                        get: { updates.automaticallyChecks },
                        set: { updates.setAutomaticallyChecks($0) }
                    ))
                    .disabled(!updates.isConfigured)
                }
            }

            SettingsAdvancedSection(
                isExpanded: advancedBinding(for: .general),
                subtitle: L(
                    "交互细节、历史标签栏、事件音色、导出格式与自动更新方式",
                    "Interaction details, history tabs, sound events, export formats, and auto-install"
                ),
                hasUnseenBadge: guidance.hasUnseenFeatures(in: .general, isAdvanced: true),
                customizedCount: generalAdvancedCustomizedCount
            ) {
                generalAdvancedContent
            }
        }
    }

    private var basicSoundFeedbackGroup: some View {
        let isEnabled = appState.settings.soundFeedback.isEnabled
        return SettingsGroup(
            title: L("操作音效", "Sound Feedback"),
            help: L(
                "默认关闭，仅在关键结果完成时播放轻柔系统提示音；录屏期间自动静音。",
                "Off by default. Plays subtle system sounds only when key actions finish; muted during screen recording."
            )
        ) {
            SettingsRow(
                title: L("启用操作音效", "Enable Sound Feedback"),
                isNew: isFeatureNew(FeatureBadgeCatalog.soundFeedback)
            ) {
                SettingsToggle(isOn: soundFeedbackEnabledBinding)
            }

            if isEnabled {
                SettingsDivider()

                SettingsRow(title: L("音量", "Volume")) {
                    HStack(spacing: 8) {
                        Slider(
                            value: $soundVolumeDraft,
                            in: 0...1,
                            onEditingChanged: { editing in
                                isEditingSoundVolume = editing
                                if !editing {
                                    commitSoundVolumeIfNeeded()
                                }
                            }
                        )
                        .frame(width: 170)
                        .accessibilityLabel(L("音量", "Volume"))
                        .accessibilityValue("\(Int((soundVolumeDraft * 100).rounded()))%")

                        Text("\(Int((soundVolumeDraft * 100).rounded()))%")
                            .font(PanelDesign.captionFont.monospacedDigit())
                            .foregroundStyle(PanelDesign.textMuted)
                            .frame(width: 36, alignment: .trailing)
                    }
                }

                SettingsDivider()

                SettingsInlineHintRow(
                    message: L("支持分别设置复制、粘贴、截图与录屏提示音。", "Set individual sounds for copy, paste, screenshot, and recording."),
                    actionTitle: L("自定义各事件音色 ▸", "Customize event sounds ▸")
                ) {
                    navigateTo(
                        section: .general,
                        expandAdvanced: true,
                        highlightID: "sound_events"
                    )
                }
            }
        }
    }

    @ViewBuilder
    private var generalAdvancedContent: some View {
        SettingsGroup(title: L("面板与交互细节", "Panel & Interaction Details")) {
            SettingsRow(title: L("点击外部自动隐藏", "Auto-Hide on Click Outside")) {
                SettingsToggle(isOn: autoHideBinding)
            }

            SettingsDivider()

            SettingsRow(
                title: L("待办面板位置", "Todo Panel Position"),
                detail: appState.settings.openTodoInHistoryPanel
                    ? L("待办快捷键当前在历史面板中打开；独立待办面板仍按此位置停靠。", "Todos shortcut currently opens in History; standalone Todo panel still docks here.")
                    : nil
            ) {
                SettingsSegmentedPicker(
                    selection: todoPanelPlacementBinding,
                    options: [
                        .init(value: .left, title: L("左侧", "Left"), systemImage: "rectangle.leftthird.inset.filled"),
                        .init(value: .right, title: L("右侧", "Right"), systemImage: "rectangle.rightthird.inset.filled")
                    ]
                )
            }
        }

        HistoryTabsSettingsView(
            appState: appState,
            isExpanded: $isHistoryTabsExpanded,
            hasNewBadge: isFeatureNew(FeatureBadgeCatalog.historyTabs),
            isOpenTodoHighlighted: highlightedTargetID == "open_todo_in_history"
        )

        soundEventDetailsGroup
            .id("sound_events")

        SettingsGroup(title: L("更多保存与导出设置", "More Saving & Export")) {
            SettingsRow(
                title: L("图片保存格式", "Image Save Format"),
                detail: L(
                    "仅应用于截图保存、贴图下载、历史下载与拼图导出，不影响复制粘贴。",
                    "Applies only to saving/downloading images (screenshots, pins, collages, history downloads); copy and paste are unaffected."
                ),
                isNew: isFeatureNew(FeatureBadgeCatalog.imageExportFormat),
                isHighlighted: highlightedTargetID == "image_export_format"
            ) {
                SettingsSegmentedPicker(
                    selection: imageExportFormatBinding,
                    options: ImageExportFormat.allCases.map {
                        .init(value: $0, title: $0.displayName)
                    }
                )
            }
            .id("image_export_format")

            SettingsDivider()

            SettingsRow(
                title: L("Markdown 导出位置", "Markdown Export Location"),
                detail: markdownExportDirectoryDetail,
                help: L("用于收藏夹导出为 Markdown 目录（含文本与图片资源）", "Used when exporting collections as Markdown folders with images")
            ) {
                HStack(spacing: 8) {
                    if !appState.settings.markdownExportDirectoryPath.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                        Button(L("恢复默认", "Reset")) {
                            appState.updateSettings {
                                $0.markdownExportDirectoryPath = ""
                            }
                        }
                        .buttonStyle(CapsuleActionButtonStyle())
                    }
                    Button {
                        chooseMarkdownExportDirectory()
                    } label: {
                        Label(L("选择…", "Choose…"), appSymbol: "folder")
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                }
            }

            SettingsDivider()

            SettingsRow(title: L("录屏保存位置", "Recording Save Location"), detail: recordPathDetail) {
                HStack(spacing: 8) {
                    if !appState.settings.screenRecordSettings.outputDirectoryPath.isEmpty {
                        Button(L("恢复默认", "Reset")) {
                            appState.updateSettings {
                                $0.screenRecordSettings.outputDirectoryPath = ""
                            }
                        }
                        .buttonStyle(CapsuleActionButtonStyle())
                    }
                    Button {
                        chooseRecordOutputDirectory()
                    } label: {
                        Label(L("选择…", "Choose…"), appSymbol: "folder")
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                }
            }

            SettingsDivider()

            SettingsRow(title: L("录屏每次询问保存位置", "Always Ask for Recordings")) {
                SettingsToggle(isOn: recordAskPathBinding)
            }
        }

        SettingsGroup(title: L("更新方式", "Update Behavior")) {
            SettingsRow(
                title: L("自动下载并安装", "Auto-Install Updates"),
                help: L("后台下载，空闲时自动安装并重启。", "Downloads in background and installs when idle."),
                isEnabled: updates.isConfigured && updates.automaticallyChecks
            ) {
                SettingsToggle(isOn: Binding(
                    get: { updates.automaticallyInstalls },
                    set: { updates.setAutomaticallyInstalls($0) }
                ))
                .disabled(!updates.isConfigured || !updates.automaticallyChecks)
            }

            SettingsDivider()

            SettingsRow(
                title: L("接收测试版更新", "Receive Beta Updates"),
                detail: L(
                    "提前体验新功能，可能不够稳定；关闭后会在下一个正式版自动切回稳定通道。",
                    "Try new features early; may be less stable. Turning this off returns to stable on the next official release."
                ),
                isEnabled: updates.isConfigured
            ) {
                SettingsToggle(isOn: Binding(
                    get: { updates.receivesBetaUpdates },
                    set: { updates.setReceivesBetaUpdates($0) }
                ))
                .disabled(!updates.isConfigured)
            }
        }
    }

    private var soundEventDetailsGroup: some View {
        let soundSettings = appState.settings.soundFeedback
        let catalog = soundManager.catalog
        let isHighlighted = highlightedTargetID == "sound_events"

        return SettingsGroup(title: L("操作音效细分", "Sound Event Details")) {
            ForEach(Array(SoundFeedbackEvent.allCases.enumerated()), id: \.element) { index, event in
                let currentChoice = soundSettings.choice(for: event)
                if index > 0 {
                    SettingsDivider()
                }
                SettingsRow(title: event.title, isHighlighted: isHighlighted && index == 0) {
                    HStack(spacing: 8) {
                        Picker("", selection: soundChoiceBinding(for: event)) {
                            Text(L("无（静音）", "None (Silent)"))
                                .tag(SoundChoice.none)

                            if !catalog.contains(currentChoice) {
                                Divider()
                                Text(fallbackSoundChoiceTitle(currentChoice, catalog: catalog))
                                    .tag(currentChoice)
                            }

                            if !catalog.coreAudioSounds.isEmpty || !catalog.systemSounds.isEmpty {
                                Section(L("系统内置", "Built-in System")) {
                                    ForEach(catalog.coreAudioSounds, id: \.fileName) { entry in
                                        Text(entry.displayName)
                                            .tag(entry.choice)
                                    }
                                    ForEach(catalog.systemSounds, id: \.self) { name in
                                        Text(name)
                                            .tag(SoundChoice.system(name: name))
                                    }
                                }
                            }

                            if !catalog.userSounds.isEmpty {
                                Section(L("用户音效", "User Sounds")) {
                                    ForEach(catalog.userSounds, id: \.self) { fileName in
                                        Text(catalog.displayName(forUserSound: fileName))
                                            .tag(SoundChoice.userSound(fileName: fileName))
                                    }
                                }
                            }
                        }
                        .labelsHidden()
                        .pickerStyle(.menu)
                        .frame(width: 190)

                        Button {
                            SoundFeedbackManager.shared.audition(
                                currentChoice,
                                volume: soundVolumeDraft,
                                fallbackEvent: event
                            )
                        } label: {
                            Image(appSymbol: "speaker.wave.2", pointSize: 12)
                        }
                        .buttonStyle(IconOnlyButtonStyle())
                        .disabled(currentChoice == .none || soundVolumeDraft <= 0.001)
                        .help(L("试听当前音效", "Preview Sound"))
                        .accessibilityLabel(L("试听 \(event.title)", "Preview \(event.title)"))
                    }
                }
            }

            SettingsDivider()

            HStack(alignment: .center, spacing: 12) {
                Text(
                    L(
                        "将 .aiff / .wav / .caf / .m4a / .mp3 放入 ~/Library/Sounds/，重开设置即可选用。",
                        "Place .aiff, .wav, .caf, .m4a, or .mp3 files in ~/Library/Sounds/ and reopen Settings to use them."
                    )
                )
                .font(PanelDesign.captionFont)
                .foregroundStyle(PanelDesign.textMuted)
                .lineSpacing(1.5)
                .fixedSize(horizontal: false, vertical: true)

                Spacer(minLength: 8)

                Button(L("恢复默认音色", "Reset Defaults")) {
                    soundVolumeDraft = SoundFeedbackSettings.defaultVolume
                    appState.updateSettings {
                        $0.soundFeedback.volume = SoundFeedbackSettings.defaultVolume
                        $0.soundFeedback.eventSounds = SoundFeedbackSettings.defaultEventSounds()
                    }
                }
                .buttonStyle(CapsuleActionButtonStyle())
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
        }
    }

    private var generalAdvancedCustomizedCount: Int {
        let s = appState.settings
        var count = 0
        if !s.autoHidePanels { count += 1 }
        if s.todoPanelPlacement != .right { count += 1 }
        if s.historyTabs != .default || s.openTodoInHistoryPanel { count += 1 }
        if s.soundFeedback.eventSounds != SoundFeedbackSettings.defaultEventSounds() { count += 1 }
        if s.imageExportFormat != .png { count += 1 }
        if !s.markdownExportDirectoryPath.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { count += 1 }
        if !s.screenRecordSettings.outputDirectoryPath.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { count += 1 }
        if !s.screenRecordSettings.askOutputPathEveryTime { count += 1 }
        if updates.isConfigured && updates.receivesBetaUpdates { count += 1 }
        return count
    }

    // MARK: - Helpers & Bindings

    private var updateStatusDetail: String {
        guard updates.isConfigured else { return L("当前构建未启用更新", "Updates unavailable in this build") }
        if let version = updates.pendingInstallVersion {
            return L("v\(version) 已就绪，空闲时自动安装", "v\(version) ready; installs when idle")
        }
        if let version = updates.downloadingVersion {
            return L("正在后台下载 v\(version)…", "Downloading v\(version)…")
        }
        if let version = updates.availableVersion {
            return L("发现新版本 v\(version)", "v\(version) available")
        }
        guard let date = updates.lastCheckDate else { return L("尚未检查更新", "Not checked yet") }
        let formatted = date.formatted(Date.FormatStyle(date: .abbreviated, time: .shortened, locale: AppLocalization.locale))
        return L("上次检查：\(formatted)", "Last checked: \(formatted)")
    }

    /// 仅在需要用户处理或更新失败时解释开机自启动状态。
    private var launchAtLoginDetail: String? {
        if let message = appState.launchAtLoginMessage {
            return message
        }
        guard appState.launchAtLoginStatus == .requiresApproval else { return nil }
        return appState.launchAtLoginStatus.settingsDetail
    }

    func commitSoundVolumeIfNeeded() {
        isEditingSoundVolume = false
        let committed = soundVolumeDraft
        guard abs(appState.settings.soundFeedback.volume - committed) > 0.0001 else { return }
        appState.updateSettings {
            $0.soundFeedback.volume = committed
        }
    }

    private var soundFeedbackEnabledBinding: Binding<Bool> {
        Binding(
            get: { appState.settings.soundFeedback.isEnabled },
            set: { enabled in
                appState.updateSettings { $0.soundFeedback.isEnabled = enabled }
            }
        )
    }

    private func soundChoiceBinding(for event: SoundFeedbackEvent) -> Binding<SoundChoice> {
        Binding(
            get: { appState.settings.soundFeedback.choice(for: event) },
            set: { newChoice in
                appState.updateSettings {
                    $0.soundFeedback.setChoice(newChoice, for: event)
                }
            }
        )
    }

    private func fallbackSoundChoiceTitle(_ choice: SoundChoice, catalog: SoundFeedbackCatalog) -> String {
        switch choice {
        case .none:
            return L("无（静音）", "None (Silent)")
        case let .system(name):
            return L("\(name)（不可用）", "\(name) (Unavailable)")
        case let .coreAudioSystem(fileName):
            let base = SoundFeedbackCatalogSpec.coreAudioEntry(for: fileName)?.displayName ?? fileName
            return L("\(base)（不可用）", "\(base) (Unavailable)")
        case let .userSound(fileName):
            let base = catalog.displayName(forUserSound: fileName)
            return L("\(base)（不可用）", "\(base) (Unavailable)")
        }
    }

    private var languageBinding: Binding<AppLanguage> {
        Binding {
            appState.settings.language
        } set: { value in
            appState.updateSettings { $0.language = value }
        }
    }

    private var historyPanelStyleBinding: Binding<HistoryPanelStyle> {
        Binding {
            appState.settings.historyPanelStyle
        } set: { value in
            appState.updateSettings { $0.historyPanelStyle = value }
        }
    }

    private var historyPanelPlacementBinding: Binding<HistoryPanelPlacement> {
        Binding {
            appState.settings.historyPanelPlacement
        } set: { value in
            appState.updateSettings { $0.historyPanelPlacement = value }
        }
    }

    private var todoPanelPlacementBinding: Binding<TodoPanelPlacement> {
        Binding {
            appState.settings.todoPanelPlacement
        } set: { value in
            appState.updateSettings { $0.todoPanelPlacement = value }
        }
    }

    private func historyPanelStyleTitle(_ style: HistoryPanelStyle) -> String {
        switch style {
        case .cards: L("标准卡片栏", "Cards")
        case .clothesline: L("晾衣架", "Clothesline")
        case .cursor: L("跟随光标", "Cursor")
        }
    }

    private var historyPanelStyleHelp: String {
        L(
            "标准卡片栏：贴边横向卡片列表。\n晾衣架：透明底，卡片挂在横杆上，支持拖拽粘贴。\n跟随光标：指针旁弹出，输入搜索，Tab 切分类，回车粘贴。",
            "Cards: Edge-docked horizontal card strip.\nClothesline: Transparent bar with hanging draggable cards.\nCursor: Compact menu by pointer; type to search, Tab for tabs, Return to paste."
        )
    }

    private var pausedBinding: Binding<Bool> {
        Binding {
            appState.settings.isMonitoringPaused
        } set: { value in
            appState.updateSettings { $0.isMonitoringPaused = value }
        }
    }

    private var launchAtLoginBinding: Binding<Bool> {
        Binding {
            appState.launchAtLoginStatus.isSwitchOn
        } set: { value in
            appState.setLaunchAtLoginEnabled(value)
        }
    }

    private var autoHideBinding: Binding<Bool> {
        Binding {
            appState.settings.autoHidePanels
        } set: { value in
            appState.updateSettings { $0.autoHidePanels = value }
        }
    }

    private var imageExportFormatBinding: Binding<ImageExportFormat> {
        Binding {
            appState.settings.imageExportFormat
        } set: { value in
            appState.updateSettings {
                $0.imageExportFormat = value
            }
        }
    }

    private var exportDirectoryDetail: String {
        let path = appState.settings.exportDirectoryPath
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if path.isEmpty {
            return L("默认（下载）", "Default (Downloads)")
        }
        return path
    }

    private func chooseExportDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = L("选择", "Choose")
        panel.message = L("选择图片与下载默认保存目录", "Choose the default folder for images and downloads")
        panel.directoryURL = ClipboardRecordExport.resolvedDirectory(
            configuredPath: appState.settings.exportDirectoryPath
        )
        guard panel.runModal() == .OK, let url = panel.url else { return }
        appState.updateSettings {
            $0.exportDirectoryPath = url.path
        }
    }

    private var markdownExportDirectoryDetail: String {
        let path = appState.settings.markdownExportDirectoryPath
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if path.isEmpty {
            return L("默认（下载）", "Default (Downloads)")
        }
        return path
    }

    private func chooseMarkdownExportDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = L("选择", "Choose")
        panel.message = L("选择收藏夹 Markdown 导出默认保存目录", "Choose the default folder for Markdown collection exports")
        panel.directoryURL = ClipboardRecordExport.resolvedDirectory(
            configuredPath: appState.settings.markdownExportDirectoryPath
        )
        guard panel.runModal() == .OK, let url = panel.url else { return }
        appState.updateSettings {
            $0.markdownExportDirectoryPath = url.path
        }
    }

    private var recordPathDetail: String {
        let path = appState.settings.screenRecordSettings.outputDirectoryPath
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if path.isEmpty {
            return L("默认：影片/PastePlus", "Default: Movies/PastePlus")
        }
        return path
    }

    private func chooseRecordOutputDirectory() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = L("选择", "Choose")
        panel.message = L("选择录屏文件默认保存目录", "Choose the default folder for screen recordings")
        let current = appState.settings.screenRecordSettings.outputDirectoryPath
        if !current.isEmpty {
            panel.directoryURL = URL(fileURLWithPath: current, isDirectory: true)
        }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        appState.updateSettings {
            $0.screenRecordSettings.outputDirectoryPath = url.path
        }
    }

    private var recordAskPathBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.askOutputPathEveryTime
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.askOutputPathEveryTime = value
            }
        }
    }
}
