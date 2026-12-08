import AppKit
import ApplicationServices
import PastePlusCore
import CoreGraphics
import SwiftUI

struct SettingsPanelView: View {
    @ObservedObject var appState: AppState
    @ObservedObject var updates: UpdateManager
    @ObservedObject var theme = PanelThemeController.shared
    @ObservedObject var backdropStore = PanelBackdropImageStore.shared
    @ObservedObject var soundManager = SoundFeedbackManager.shared
    @Environment(\.accessibilityReduceMotion) var reduceMotion
    @Environment(\.accessibilityReduceTransparency) var reduceTransparency
    @Environment(\.isPanelVisible) var isPanelVisible

    @State var historyHotKey: HotKey = .historyDefault
    /// 快速操作草稿，选择项与快捷键整体保存。
    @State var quickActions = QuickActionBinding.defaults
    /// 快速截图预设草稿，增删与快捷键整体保存。
    @State var screenshotQuickPresets: [ScreenshotQuickPreset] = []
    /// 历史面板内的收藏快捷键草稿。
    @State var favoriteHotKey: HotKey = .favoriteDefault
    @State var todoHotKey: HotKey = .todoDefault
    @State var collageHotKey: HotKey = .collageDefault
    @State var screenshotHotKey: HotKey = .screenshotDefault
    @State var ocrScreenshotHotKey: HotKey = .ocrScreenshotDefault
    @State var pinHotKey: HotKey = .pinDefault
    @State var copyHotKey: HotKey = .copyDefault
    @State var screenshotSaveHotKey: HotKey = .screenshotSaveDefault
    @State var screenshotLongCaptureHotKey: HotKey = .screenshotLongCaptureDefault
    @State var screenshotOCRHotKey: HotKey = .screenshotOCRDefault
    @State var screenshotRecordHotKey: HotKey = .screenshotRecordDefault
    @State var screenshotColorPickerHotKey: HotKey = .screenshotColorPickerDefault
    @State var previousScreenshotRegionHotKey: HotKey = .previousScreenshotRegionDefault
    @State var nextScreenshotRegionHotKey: HotKey = .nextScreenshotRegionDefault
    @State var pinClickThroughToggleHotKey: HotKey = .pinClickThroughToggleDefault

    @State var selectedSection: SettingsSection = .general
    @State var accessibilityGranted = AXIsProcessTrusted()
    @State var screenCaptureGranted = CGPreflightScreenCaptureAccess()

    @State var historyDraft = ClipboardHistoryLimits.default
    @State var historyDraftError: String?
    @State var historyRiskMessage: String?
    @State var pendingHistoryLimits: ClipboardHistoryLimits?
    @State var pendingHistoryPreview: HistoryCleanupPreview?
    @State var showHistoryCleanupConfirmation = false
    @State var historyCountText = ""
    @State var historyTextItemText = ""
    @State var historyTotalText = ""
    @State var historyImageText = ""
    @State var historyPixelsText = ""
    @State var historyDiskText = ""
    @State var historyRetentionText = ""
    @State var isCustomRetentionSelected = false
    @State var clearHistoryMessage: String?
    @State var clearHistorySucceeded = false
    @State var isClearingHistory = false

    @State var diagnosticsMessage: String?
    @State var diagnosticsSucceeded = false
    @State var isApplyingHotKeyAssignment = false
    @State var microphoneDenied = false
    @State var soundVolumeDraft: Double = SoundFeedbackSettings.defaultVolume
    @State var isEditingSoundVolume = false

    @State var expandedAdvancedSections: Set<SettingsSection> = []
    @State var visitedAdvancedSections: Set<SettingsSection> = []
    @State var isHistoryTabsExpanded = false
    @State var highlightedTargetID: String?
    @State var pendingScrollTargetID: String?
    @State var highlightResetTask: Task<Void, Never>?
    @State private var didReloadSoundCatalogForSession = false

    var body: some View {
        let _ = theme.revision
        HStack(spacing: 0) {
            sidebar
                .frame(width: 196)
            Rectangle()
                .fill(PanelDesign.hairline)
                .frame(width: 1)
            detail
        }
        .frame(minWidth: 648, minHeight: 420)
        .background(PanelBackdrop(level: .base))
        .foregroundStyle(PanelDesign.textPrimary)
        .appColorScheme()
        .onAppear {
            syncWindowOpenState()
        }
        .onDisappear {
            handleWindowClosed()
        }
        .onChange(of: isPanelVisible) { _, visible in
            if visible {
                syncWindowOpenState()
            } else {
                handleWindowClosed()
            }
        }
        .onChange(of: selectedSection) { oldSection, newSection in
            if oldSection != newSection {
                markBadgesSeen(
                    for: oldSection,
                    includeAdvanced: visitedAdvancedSections.contains(oldSection)
                )
                visitedAdvancedSections.remove(oldSection)
            }
            if oldSection == .general && newSection != .general {
                SoundFeedbackManager.shared.stopAudition()
                commitSoundVolumeIfNeeded()
            }
            if newSection == .general {
                if !didReloadSoundCatalogForSession {
                    didReloadSoundCatalogForSession = true
                    soundManager.reloadCatalog()
                }
                if !isEditingSoundVolume {
                    soundVolumeDraft = appState.settings.soundFeedback.volume
                }
            }
            if newSection == .permissions || newSection == .diagnostics || newSection == .recording {
                refreshAccessibilityStatus()
                refreshScreenCaptureStatus()
            }
            if newSection == .diagnostics {
                DiagnosticLogger.info(
                    .permission,
                    "status ax=\(accessibilityGranted) screen=\(screenCaptureGranted)"
                )
            }
        }
        .onChange(of: appState.settings.soundFeedback.volume) { _, newValue in
            if !isEditingSoundVolume {
                soundVolumeDraft = newValue
            }
        }
        .onChange(of: soundVolumeDraft) { _, newValue in
            if !isEditingSoundVolume, abs(appState.settings.soundFeedback.volume - newValue) > 0.0001 {
                appState.updateSettings {
                    $0.soundFeedback.volume = newValue
                }
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            appState.refreshLaunchAtLoginStatus()
            refreshAccessibilityStatus()
            refreshScreenCaptureStatus()
        }
        #if PASTEPLUS_DEBUG_TOOLS
        .onReceive(appState.debugUIControl.$settingsSection) { command in
            guard let command else { return }
            appState.debugUIControl.consumeSettingsSection(command)
            switch command.key.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
            case "general", "通用": selectedSection = .general
            case "appearance", "theme", "外观", "主题": selectedSection = .appearance
            case "screenshot", "截图": selectedSection = .screenshot
            case "history", "storage", "历史", "历史与存储": selectedSection = .history
            case "recording", "录屏": selectedSection = .recording
            case "shortcuts", "hotkeys", "快捷键": selectedSection = .shortcuts
            case "permissions", "权限": selectedSection = .permissions
            case "diagnostics", "诊断": selectedSection = .diagnostics
            default: break
            }
        }
        .debugAutomationIdentifier(AccessibilityIdentifiers.settingsPanel)
        #endif
    }

    // MARK: - Sidebar

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                sidebarBrandIcon
                    .renderingMode(.template)
                    .resizable()
                    .interpolation(.high)
                    .frame(width: 18, height: 18)
                    .foregroundStyle(PanelDesign.accent)
                    .accessibilityHidden(true)
                Text("PastePlus")
                    .font(PanelDesign.brandFont)
                    .foregroundStyle(PanelDesign.textPrimary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.86)
                    .allowsTightening(true)
                    .layoutPriority(1)
            }
            .padding(.horizontal, 14)
            .padding(.top, 18)

            ScrollView(.vertical, showsIndicators: false) {
                VStack(alignment: .leading, spacing: 12) {
                    ForEach(SettingsSidebarGroup.allCases) { group in
                        VStack(alignment: .leading, spacing: 3) {
                            Text(group.title)
                                .font(.system(size: 10, weight: .semibold))
                                .foregroundStyle(PanelDesign.textMuted)
                                .padding(.horizontal, 10)
                                .padding(.bottom, 1)

                            ForEach(group.sections) { section in
                                sidebarRow(section)
                            }
                        }
                    }
                }
                .padding(.horizontal, 10)
            }

            Spacer(minLength: 4)

            sidebarFooter
                .padding(.horizontal, 8)
                .padding(.bottom, 10)
        }
        .background(PanelBackdrop(level: .sidebar))
    }

    private func sidebarRow(_ section: SettingsSection) -> some View {
        let isSelected = selectedSection == section
        return Button {
            withAnimation(reduceMotion ? nil : PanelDesign.selectionAnimation) {
                selectedSection = section
            }
        } label: {
            HStack(spacing: 10) {
                AppIcon(
                    systemName: section.systemImage,
                    size: .md,
                    style: isSelected
                        ? .solid(fill: section.accentColor, foreground: .white)
                        : .plain
                )
                Text(section.title)
                    .font(.system(size: 13, weight: isSelected ? .semibold : .medium))
                    .lineLimit(1)
                Spacer(minLength: 4)
                sidebarIndicatorDot(for: section)
            }
            .foregroundStyle(isSelected ? PanelDesign.textPrimary : PanelDesign.textMuted)
            .padding(.horizontal, 10)
            .frame(maxWidth: .infinity, minHeight: 30, alignment: .leading)
            .background(isSelected ? PanelDesign.selectedFill : Color.clear)
            .clipShape(PanelChromeShape(role: .control, corner: 8))
            .overlay(
                PanelChromeBorder(
                    role: .control,
                    color: isSelected ? PanelDesign.accent.opacity(0.40) : Color.clear,
                    calibrationColor: PanelDesign.accentSecondary,
                    corner: 8
                )
            )
            .overlay(alignment: .leading) {
                PanelChromeShape(role: .capsule)
                    .fill(PanelDesign.selectionAccentStyle)
                    .frame(width: PanelDesign.accentBarWidth, height: 16)
                    .offset(x: 4)
                    .opacity(isSelected ? 1 : 0)
            }
            .panelHoverSurface(cornerRadius: 8)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .frame(maxWidth: .infinity, alignment: .leading)
        .contentShape(Rectangle())
    }

    @ViewBuilder
    private func sidebarIndicatorDot(for section: SettingsSection) -> some View {
        if section == .permissions && (!accessibilityGranted || !screenCaptureGranted) {
            Circle()
                .fill(Color.orange)
                .frame(width: 6, height: 6)
                .accessibilityLabel(L("存在未开启的权限", "Missing required permissions"))
        } else if appState.settings.settingsGuidance.hasUnseenFeatures(in: section.guidanceSection) {
            Circle()
                .fill(PanelDesign.accent)
                .frame(width: 6, height: 6)
                .accessibilityLabel(L("包含新功能", "Contains new features"))
        }
    }

    private var sidebarFooter: some View {
        VStack(alignment: .leading, spacing: 2) {
            SettingsSidebarLinkLabel(
                title: L("使用指南 ↗", "User Guide ↗"),
                url: AppLinks.userGuideURL
            )
            SettingsSidebarLinkLabel(
                title: L("更新日志 ↗", "Changelog ↗"),
                url: AppLinks.changelogURL
            )

            Rectangle()
                .fill(PanelDesign.borderSubtle)
                .frame(height: 1)
                .padding(.horizontal, 6)
                .padding(.vertical, 4)

            Text(L("联系作者", "Contact"))
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(PanelDesign.textMuted)
                .padding(.horizontal, 6)
                .padding(.bottom, 1)
            SettingsCopyableLabel(
                value: FeedbackMailPolicy.recipient,
                accessibilityName: L("反馈邮箱", "Feedback Email")
            )
            HStack(spacing: 6) {
                SettingsCopyableLabel(
                    value: Self.packagedVersionLabel,
                    accessibilityName: L("版本", "Version")
                )
                if Self.isCurrentVersionBeta {
                    Text("BETA")
                        .font(.system(size: 9, weight: .bold))
                        .tracking(0.3)
                        .foregroundStyle(PanelDesign.accent)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 1.5)
                        .background(PanelDesign.accent.opacity(0.14))
                        .clipShape(PanelChromeShape(role: .capsule))
                        .overlay(
                            PanelChromeBorder(
                                role: .capsule,
                                color: PanelDesign.accent.opacity(0.35),
                                calibrationColor: PanelDesign.accentSecondary
                            )
                        )
                }
            }
        }
    }

    /// 使用与状态栏相同的品牌模板；资源缺失时保留可见的系统图标。
    private var sidebarBrandIcon: Image {
        if let image = PastePlusBrandAssets.menuBarTemplateImage {
            return Image(nsImage: image)
        }
        return Image(appSymbol: MenuBarPresentation.default.symbolName)
    }

    /// 当前运行的 Marketing Version 是否属于 Beta 预发布版。
    static var isCurrentVersionBeta: Bool {
        let short = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String
        return UpdateChannelPolicy.isBetaVersion(short)
    }

    /// 从当前 App Bundle 的 Info.plist 读取 Marketing Version 和 Build Number。
    static var packagedVersionLabel: String {
        let bundle = Bundle.main
        let short = bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String
        let build = bundle.object(forInfoDictionaryKey: "CFBundleVersion") as? String
        switch (short?.trimmingCharacters(in: .whitespacesAndNewlines),
                build?.trimmingCharacters(in: .whitespacesAndNewlines)) {
        case let (version?, build?) where !version.isEmpty && !build.isEmpty:
            return "v\(version) (\(build))"
        case let (version?, _) where !version.isEmpty:
            return "v\(version)"
        case let (_, build?) where !build.isEmpty:
            return "build \(build)"
        default:
            return L("开发构建", "Dev Build")
        }
    }

    // MARK: - Detail

    private var detail: some View {
        ScrollViewReader { scrollProxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 20) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(selectedSection.title)
                            .font(PanelDesign.pageTitleFont)
                            .foregroundStyle(PanelDesign.textPrimary)
                        Text(selectedSection.subtitle)
                            .font(PanelDesign.captionFont)
                            .foregroundStyle(PanelDesign.textMuted)
                    }
                    .padding(.top, 24)
                    .padding(.bottom, 2)

                    if let persistenceMessage = appState.persistenceMessage {
                        Label(persistenceMessage, appSymbol: "exclamationmark.triangle.fill")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundStyle(PanelDesign.warning)
                            .fixedSize(horizontal: false, vertical: true)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .background(PanelDesign.warning.opacity(0.12))
                            .clipShape(PanelChromeShape(role: .control, corner: 8))
                    }

                    Group {
                        switch selectedSection {
                        case .general:
                            generalSettings
                        case .appearance:
                            appearanceSettings
                        case .screenshot:
                            screenshotSettings
                        case .history:
                            historyStorageSettings
                        case .recording:
                            recordingSettings
                        case .shortcuts:
                            shortcutSettings
                        case .permissions:
                            permissionSettings
                        case .diagnostics:
                            diagnosticsSettings
                        }
                    }
                    .id(selectedSection)
                    .transition(.move(edge: .bottom).combined(with: .opacity))
                }
                .frame(maxWidth: 580, alignment: .leading)
                .padding(.horizontal, 28)
                .padding(.bottom, 26)
                .frame(maxWidth: .infinity, alignment: .topLeading)
            }
            .onChange(of: pendingScrollTargetID) { _, targetID in
                guard let targetID else { return }
                Task { @MainActor in
                    try? await Task.sleep(for: .milliseconds(80))
                    withAnimation(reduceMotion ? nil : PanelDesign.quickAnimation) {
                        scrollProxy.scrollTo(targetID, anchor: .center)
                    }
                    if pendingScrollTargetID == targetID {
                        pendingScrollTargetID = nil
                    }
                }
            }
        }
    }

    // MARK: - Lifecycle & Guidance Helpers

    private func syncWindowOpenState() {
        syncShortcutDraftsFromSettings()
        historyDraft = appState.settings.historyLimits
        loadHistoryDraftFields()
        if selectedSection == .general {
            didReloadSoundCatalogForSession = true
            soundManager.reloadCatalog()
        }
        soundVolumeDraft = appState.settings.soundFeedback.volume
        appState.refreshLaunchAtLoginStatus()
        refreshAccessibilityStatus()
        refreshScreenCaptureStatus()
    }

    private func handleWindowClosed() {
        SoundFeedbackManager.shared.stopAudition()
        commitSoundVolumeIfNeeded()
        markBadgesSeen(
            for: selectedSection,
            includeAdvanced: visitedAdvancedSections.contains(selectedSection)
        )
        visitedAdvancedSections.removeAll()
        expandedAdvancedSections.removeAll()
        isHistoryTabsExpanded = false
        highlightedTargetID = nil
        pendingScrollTargetID = nil
        highlightResetTask?.cancel()
        highlightResetTask = nil
        didReloadSoundCatalogForSession = false
    }

    func markBadgesSeen(for section: SettingsSection, includeAdvanced: Bool) {
        let guidanceSection = section.guidanceSection
        guard appState.settings.settingsGuidance.hasUnseenFeatures(
            in: guidanceSection,
            isAdvanced: includeAdvanced ? nil : false
        ) else {
            return
        }
        appState.updateSettings {
            _ = $0.settingsGuidance.markSectionSeen(
                guidanceSection,
                includeBasic: true,
                includeAdvanced: includeAdvanced
            )
        }
    }

    func advancedBinding(for section: SettingsSection) -> Binding<Bool> {
        Binding(
            get: { expandedAdvancedSections.contains(section) },
            set: { expanded in
                if expanded {
                    expandedAdvancedSections.insert(section)
                    visitedAdvancedSections.insert(section)
                } else {
                    expandedAdvancedSections.remove(section)
                }
            }
        )
    }

    func navigateTo(
        section: SettingsSection,
        expandAdvanced: Bool = false,
        highlightID: String? = nil
    ) {
        withAnimation(reduceMotion ? nil : PanelDesign.selectionAnimation) {
            selectedSection = section
            if expandAdvanced {
                expandedAdvancedSections.insert(section)
                visitedAdvancedSections.insert(section)
            }
        }
        guard let highlightID else { return }
        highlightedTargetID = highlightID
        pendingScrollTargetID = highlightID
        highlightResetTask?.cancel()
        highlightResetTask = Task { @MainActor in
            try? await Task.sleep(for: .seconds(1.2))
            guard !Task.isCancelled, highlightedTargetID == highlightID else { return }
            withAnimation(reduceMotion ? nil : PanelDesign.quickAnimation) {
                highlightedTargetID = nil
            }
        }
    }

    func chooseDirectory(
        message: String,
        initialDirectory: URL?,
        onSelected: @escaping (String) -> Void
    ) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.canCreateDirectories = true
        panel.prompt = L("选择", "Choose")
        panel.message = message
        panel.directoryURL = initialDirectory
        guard panel.runModal() == .OK, let url = panel.url else { return }
        onSelected(url.path)
    }

    func isFeatureNew(_ featureID: String) -> Bool {
        appState.settings.settingsGuidance.isFeatureUnseen(featureID)
    }
}

enum SettingsSidebarGroup: CaseIterable, Identifiable {
    case preferences
    case features
    case system

    var id: Self { self }

    var title: String {
        switch self {
        case .preferences: L("偏好", "Preferences")
        case .features: L("功能", "Features")
        case .system: L("系统", "System")
        }
    }

    var sections: [SettingsSection] {
        switch self {
        case .preferences: [.general, .appearance, .shortcuts]
        case .features: [.history, .screenshot, .recording]
        case .system: [.permissions, .diagnostics]
        }
    }
}

enum SettingsSection: CaseIterable, Identifiable {
    case general
    case appearance
    case shortcuts
    case history
    case screenshot
    case recording
    case permissions
    case diagnostics

    var id: Self { self }

    var guidanceSection: SettingsGuidanceSection {
        switch self {
        case .general: .general
        case .appearance: .appearance
        case .shortcuts: .shortcuts
        case .history: .history
        case .screenshot: .screenshot
        case .recording: .recording
        case .permissions: .permissions
        case .diagnostics: .diagnostics
        }
    }

    var title: String {
        switch self {
        case .general: L("通用", "General")
        case .appearance: L("外观", "Appearance")
        case .shortcuts: L("快捷键", "Shortcuts")
        case .history: L("历史与存储", "History & Storage")
        case .screenshot: L("截图", "Screenshot")
        case .recording: L("录屏", "Recording")
        case .permissions: L("权限", "Permissions")
        case .diagnostics: L("诊断", "Diagnostics")
        }
    }

    var subtitle: String {
        switch self {
        case .general: L("语言、布局、音效与文件保存", "Language, layout, sound feedback, and file saving")
        case .appearance: L("主题配色与面板背景", "Themes and panel backdrop")
        case .shortcuts: L("全局、面板与截图快捷键", "Global, panel, and screenshot shortcuts")
        case .history: L("历史上限、存储与清理", "Limits, storage, and cleanup")
        case .screenshot: L("截图样式与标注习惯", "Output style and annotations")
        case .recording: L("录屏参数、声音与运镜", "Parameters, audio, and auto zoom")
        case .permissions: L("系统权限状态", "System permissions")
        case .diagnostics: L("问题反馈与运行日志", "Feedback and runtime logs")
        }
    }

    var systemImage: String {
        switch self {
        case .general: "gearshape"
        case .appearance: "paintpalette"
        case .shortcuts: "keyboard"
        case .history: "externaldrive"
        case .screenshot: "camera.viewfinder"
        case .recording: "record.circle"
        case .permissions: "hand.raised"
        case .diagnostics: "stethoscope"
        }
    }

    var accentColor: Color {
        switch self {
        case .general: Color.blue
        case .appearance: Color.purple
        case .shortcuts: Color.teal
        case .history: Color.orange
        case .screenshot: Color.cyan
        case .recording: Color.red
        case .permissions: Color.indigo
        case .diagnostics: Color.green
        }
    }
}

/// 侧栏底部的外部链接行。
private struct SettingsSidebarLinkLabel: View {
    var title: String
    var url: URL

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isHovering = false

    var body: some View {
        Button {
            NSWorkspace.shared.open(url)
        } label: {
            HStack(spacing: 6) {
                Text(title)
                    .foregroundStyle(isHovering ? PanelDesign.textPrimary : PanelDesign.textSecondary)
                    .lineLimit(1)
                Spacer(minLength: 0)
            }
            .font(PanelDesign.utilityFont)
            .padding(.horizontal, 6)
            .frame(maxWidth: .infinity, minHeight: 22, alignment: .leading)
            .panelHoverSurface(cornerRadius: 6)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering in
            isHovering = hovering
            if hovering {
                NSCursor.pointingHand.push()
            } else {
                NSCursor.pop()
            }
        }
        .onDisappear {
            if isHovering {
                NSCursor.pop()
                isHovering = false
            }
        }
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: isHovering)
        .help(url.absoluteString)
    }
}

/// 侧栏底部的可复制文字：悬停显示复制提示，点击后写入剪贴板（不进入历史）。
private struct SettingsCopyableLabel: View {
    var label: String?
    var value: String
    var accessibilityName: String

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isHovering = false
    @State private var didCopy = false
    @State private var resetTask: Task<Void, Never>?

    var body: some View {
        Button(action: copy) {
            HStack(spacing: 6) {
                if let label {
                    Text(label)
                        .foregroundStyle(PanelDesign.textMuted)
                }
                Text(value)
                    .foregroundStyle(isHovering || didCopy ? PanelDesign.textPrimary : PanelDesign.textMuted)
                    .lineLimit(1)
                    .truncationMode(.middle)
                Spacer(minLength: 4)
                Group {
                    if didCopy {
                        Text(L("已复制", "Copied"))
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(PanelDesign.accent)
                    } else {
                        Image(appSymbol: "doc.on.doc", pointSize: 10)
                            .foregroundStyle(PanelDesign.textMuted)
                            .opacity(isHovering ? 1 : 0)
                    }
                }
                .transition(.opacity)
            }
            .font(PanelDesign.utilityFont)
            .padding(.horizontal, 6)
            .frame(maxWidth: .infinity, minHeight: 22, alignment: .leading)
            .panelHoverSurface(cornerRadius: 6)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering in
            isHovering = hovering
            if hovering {
                NSCursor.pointingHand.push()
            } else {
                NSCursor.pop()
            }
        }
        .onDisappear {
            resetTask?.cancel()
            if isHovering {
                NSCursor.pop()
                isHovering = false
            }
        }
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: isHovering)
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: didCopy)
        .help(L("点击复制", "Click to copy"))
        .accessibilityLabel("\(accessibilityName) \(value)")
        .accessibilityHint(L("点击复制", "Click to copy"))
    }

    private func copy() {
        guard ClipboardCoordinator.shared.writeString(value, policy: .ignore) else { return }
        didCopy = true
        resetTask?.cancel()
        resetTask = Task { @MainActor in
            try? await Task.sleep(for: .seconds(1.4))
            guard !Task.isCancelled else { return }
            didCopy = false
        }
    }
}
