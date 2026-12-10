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
            }

            basicSoundFeedbackGroup

            SettingsGroup(
                title: L("文件保存", "File Saving"),
                footer: L(
                    "应用于截图保存、贴图保存、历史图片下载、拼图与二维码导出；不影响剪贴板复制粘贴。",
                    "Applies to saved screenshots, pins, history downloads, collages, and QR exports; clipboard copy & paste are unaffected."
                )
            ) {
                SettingsRow(
                    title: L("图片与下载位置", "Images & Downloads"),
                    detail: exportDirectoryDetail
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

                SettingsRow(
                    title: L("图片保存格式", "Image Save Format"),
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
                    detail: L("每小时检查一次，有新版本时提醒", "Checks hourly and notifies on new versions"),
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
                    "面板交互、历史标签栏排序、录屏/Markdown 导出目录与测试版通道",
                    "Panel behavior, history tabs order, Markdown/recording folders, and beta channel"
                ),
                hasUnseenBadge: isFeatureNew(FeatureBadgeCatalog.historyTabs),
                customizedCount: generalAdvancedCustomizedCount
            ) {
                generalAdvancedContent
            }
        }
    }

    private var basicSoundFeedbackGroup: some View {
        let isEnabled = appState.settings.soundFeedback.isEnabled
        let hasCustomEventSounds = appState.settings.soundFeedback.eventSounds != SoundFeedbackSettings.defaultEventSounds()
        return SettingsGroup(
            title: L("操作音效", "Sound Feedback"),
            footer: isEnabled ? nil : L(
                "仅在关键操作完成时播放轻柔提示音，录屏期间自动静音。",
                "Plays subtle cues when key actions finish; automatically muted during screen recording."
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

                SettingsRow(
                    title: L("音量", "Volume"),
                    detail: L("录屏期间自动静音", "Automatically muted while recording")
                ) {
                    SettingsSliderControl(
                        value: $soundVolumeDraft,
                        range: 0...1,
                        valueText: "\(Int((soundVolumeDraft * 100).rounded()))%",
                        accessibilityLabel: L("音量", "Volume"),
                        onEditingChanged: { editing in
                            isEditingSoundVolume = editing
                            if !editing {
                                commitSoundVolumeIfNeeded()
                            }
                        },
                        canReset: abs(soundVolumeDraft - SoundFeedbackSettings.defaultVolume) > 0.005,
                        resetHelp: L("恢复默认音量", "Reset volume")
                    ) {
                        soundVolumeDraft = SoundFeedbackSettings.defaultVolume
                        commitSoundVolumeIfNeeded()
                    }
                }

                SettingsDivider()

                Button {
                    withAnimation(reduceMotion ? nil : PanelDesign.quickAnimation) {
                        isSoundEventsExpanded.toggle()
                    }
                } label: {
                    HStack(spacing: 8) {
                        Image(systemName: isSoundEventsExpanded ? "chevron.down" : "chevron.right")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundStyle(PanelDesign.textSecondary)
                            .frame(width: 12, height: 12)
                        Text(L("自定义各事件音色", "Customize Event Sounds"))
                            .font(PanelDesign.captionFont.weight(.semibold))
                            .foregroundStyle(PanelDesign.textPrimary)
                        if hasCustomEventSounds {
                            Text(L("已自定义", "Customized"))
                                .font(.system(size: 10, weight: .medium))
                                .foregroundStyle(PanelDesign.accent)
                                .padding(.horizontal, 6)
                                .padding(.vertical, 1.5)
                                .background(PanelDesign.accent.opacity(0.12))
                                .clipShape(PanelChromeShape(role: .capsule))
                        }
                        Spacer()
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 10)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .id("sound_events")

                if isSoundEventsExpanded {
                    inlineSoundEventRows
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

        SettingsGroup(title: L("更多导出目录", "Additional Export Folders")) {
            SettingsRow(
                title: L("Markdown 导出位置", "Markdown Export Location"),
                detail: markdownExportDirectoryDetail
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
                detail: L("后台静默下载，面板空闲时自动更新", "Downloads in background and installs while idle"),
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

    @ViewBuilder
    private var inlineSoundEventRows: some View {
        let soundSettings = appState.settings.soundFeedback
        let catalog = soundManager.catalog
        let isHighlighted = highlightedTargetID == "sound_events"

        ForEach(Array(SoundFeedbackEvent.allCases.enumerated()), id: \.element) { index, event in
            let currentChoice = soundSettings.choice(for: event)
            SettingsDivider()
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
                    .frame(width: 184)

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
                    "可将自定义音频放入 ~/Library/Sounds/ 后重开设置选用。",
                    "Place custom audio files in ~/Library/Sounds/ and reopen Settings."
                )
            )
            .font(PanelDesign.captionFont)
            .foregroundStyle(PanelDesign.textMuted)
            .lineSpacing(1.5)
            .fixedSize(horizontal: false, vertical: true)

            Spacer(minLength: 8)

            Button(L("恢复默认音色", "Reset Defaults")) {
                appState.updateSettings {
                    $0.soundFeedback.eventSounds = SoundFeedbackSettings.defaultEventSounds()
                }
            }
            .buttonStyle(CapsuleActionButtonStyle())
            .disabled(soundSettings.eventSounds == SoundFeedbackSettings.defaultEventSounds())
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
    }

    private var generalAdvancedCustomizedCount: Int {
        let s = appState.settings
        var count = 0
        if !s.autoHidePanels { count += 1 }
        if s.todoPanelPlacement != .right { count += 1 }
        if s.historyTabs != .default || s.openTodoInHistoryPanel { count += 1 }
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
        chooseDirectory(
            message: L("选择图片与下载默认保存目录", "Choose the default folder for images and downloads"),
            initialDirectory: ClipboardRecordExport.resolvedDirectory(
                configuredPath: appState.settings.exportDirectoryPath
            )
        ) { path in
            appState.updateSettings { $0.exportDirectoryPath = path }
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
        chooseDirectory(
            message: L("选择收藏夹 Markdown 导出默认保存目录", "Choose the default folder for Markdown collection exports"),
            initialDirectory: ClipboardRecordExport.resolvedDirectory(
                configuredPath: appState.settings.markdownExportDirectoryPath
            )
        ) { path in
            appState.updateSettings { $0.markdownExportDirectoryPath = path }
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
        let current = appState.settings.screenRecordSettings.outputDirectoryPath
        chooseDirectory(
            message: L("选择录屏文件默认保存目录", "Choose the default folder for screen recordings"),
            initialDirectory: current.isEmpty ? nil : URL(fileURLWithPath: current, isDirectory: true)
        ) { path in
            appState.updateSettings { $0.screenRecordSettings.outputDirectoryPath = path }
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
