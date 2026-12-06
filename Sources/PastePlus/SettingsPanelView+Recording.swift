import PastePlusCore
import SwiftUI

extension SettingsPanelView {
    var recordingSettings: some View {
        let recordSettings = appState.settings.screenRecordSettings
        let unlimitedBadge = isFeatureNew(FeatureBadgeCatalog.recordingUnlimitedMP4)

        return VStack(alignment: .leading, spacing: 20) {
            SettingsGroup(title: L("录制参数", "Recording Parameters")) {
                SettingsRow(title: L("默认格式", "Default Format")) {
                    SettingsSegmentedPicker(
                        selection: recordFormatBinding,
                        options: ScreenRecordFileFormat.allCases.map {
                            .init(value: $0, title: $0.displayName)
                        }
                    )
                }

                SettingsDivider()

                SettingsRow(
                    title: L("默认时长", "Default Duration"),
                    detail: recordDurationDetail,
                    help: L("录制前会按选区估算文件大小；MP4 支持不限时长手动停止。", "Estimated file size is shown before recording; MP4 supports unlimited manual stop."),
                    isNew: unlimitedBadge
                ) {
                    HStack(spacing: 8) {
                        if recordSettings.exportFormat == .mp4 {
                            Button(L("不限", "Unlimited")) {
                                appState.updateSettings {
                                    if $0.screenRecordSettings.isUnlimited {
                                        $0.screenRecordSettings.durationSeconds = ScreenRecordSettings.defaultDurationSeconds
                                    } else {
                                        $0.screenRecordSettings.durationSeconds = ScreenRecordSettings.unlimitedDurationSeconds
                                    }
                                }
                            }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: recordSettings.isUnlimited))
                        }
                        if !recordSettings.isUnlimited {
                            SettingsNumericControl(
                                value: recordDurationBinding,
                                range: ScreenRecordSettings.durationSecondsRange,
                                unit: "s"
                            )
                        }
                    }
                }

                SettingsDivider()

                SettingsRow(
                    title: L("画质", "Quality"),
                    detail: recordQualityEstimateDetail
                ) {
                    SettingsSegmentedPicker(
                        selection: recordQualityBinding,
                        options: ScreenRecordQuality.allCases.map {
                            .init(value: $0, title: $0.displayName)
                        }
                    )
                }
            }

            SettingsGroup(
                title: L("声音", "Audio"),
                help: L("仅 MP4 支持录音；同时开启会混成单轨。", "MP4 only (no audio in GIF). Both sources mix into one track.")
            ) {
                SettingsRow(title: L("录制系统声音", "Record System Audio")) {
                    SettingsToggle(isOn: recordSystemAudioBinding)
                }

                SettingsDivider()

                SettingsRow(
                    title: L("录制麦克风", "Record Microphone"),
                    detail: recordMicrophoneDetail,
                    help: L("使用系统默认输入设备录制语音。", "Records from the default input device.")
                ) {
                    SettingsToggle(isOn: recordMicrophoneBinding)
                        .disabled(!ScreenRecordMicrophoneCapture.isSupported)
                }
            }

            SettingsGroup(
                title: L("自动运镜", "Auto Zoom"),
                help: L("录完按点击位置自动推拉镜头，仅 MP4 生效。", "Zooms and pans toward clicks after recording (MP4 only).")
            ) {
                SettingsRow(title: L("自动运镜", "Auto Zoom")) {
                    SettingsToggle(isOn: recordAutoZoomBinding)
                }

                if recordSettings.autoZoomEnabled {
                    SettingsDivider()

                    SettingsRow(
                        title: L("镜头", "Zoom"),
                        help: L("远：最高 1.5×；近：最高 2.2×。", "Wide: up to 1.5×; Tight: up to 2.2×.")
                    ) {
                        SettingsSegmentedPicker(
                            selection: recordAutoZoomIntensityBinding,
                            options: ScreenRecordAutoZoomIntensity.allCases.map {
                                .init(value: $0, title: $0.displayName)
                            }
                        )
                    }

                    SettingsDivider()

                    SettingsRow(
                        title: L("灵敏度", "Sensitivity"),
                        help: L("高：空闲时更快拉远；低：停留更久。", "High: zooms out faster when idle; Low: holds longer.")
                    ) {
                        SettingsSegmentedPicker(
                            selection: recordAutoZoomSensitivityBinding,
                            options: ScreenRecordAutoZoomSensitivity.allCases.map {
                                .init(value: $0, title: $0.displayName)
                            }
                        )
                    }
                }
            }

            SettingsAdvancedSection(
                isExpanded: advancedBinding(for: .recording),
                subtitle: L("帧率与画面叠加元素（倒计时、光标、点击与按键）", "Frame rate and visual overlays (countdown, cursor, clicks, keystrokes)"),
                hasUnseenBadge: appState.settings.settingsGuidance.hasUnseenFeatures(in: .recording, isAdvanced: true),
                customizedCount: recordingAdvancedCustomizedCount
            ) {
                SettingsGroup(title: L("编码细节", "Encoding")) {
                    SettingsRow(title: L("默认帧率", "Default Frame Rate")) {
                        Picker(L("默认帧率", "Default Frame Rate"), selection: recordFPSBinding) {
                            ForEach(ScreenRecordSettings.allowedFrameRates, id: \.self) { fps in
                                Text("\(fps) fps").tag(fps)
                            }
                        }
                        .settingsMenuPicker()
                    }
                }

                SettingsGroup(title: L("画面叠加", "Overlays")) {
                    SettingsRow(title: L("开始前倒计时", "Countdown Before Start")) {
                        SettingsToggle(isOn: recordCountdownBinding)
                    }

                    SettingsDivider()

                    SettingsRow(title: L("显示光标", "Show Cursor")) {
                        SettingsToggle(isOn: recordShowsCursorBinding)
                    }

                    SettingsDivider()

                    SettingsRow(title: L("点击效果", "Click Effects")) {
                        SettingsToggle(isOn: recordClickEffectsBinding)
                    }

                    SettingsDivider()

                    SettingsRow(
                        title: L("按键显示", "Keystroke HUD"),
                        help: L("需要辅助功能权限。", "Requires Accessibility permission.")
                    ) {
                        SettingsToggle(isOn: recordKeyHUDBinding)
                    }

                    if !accessibilityGranted {
                        SettingsDivider()

                        SettingsInlineHintRow(
                            message: L("按键显示需要辅助功能权限才能捕获组合键。", "Keystroke HUD requires Accessibility permission."),
                            actionTitle: L("去开启权限 →", "Grant Permission →")
                        ) {
                            navigateTo(section: .permissions)
                        }
                    }
                }
            }
        }
    }

    private var recordingAdvancedCustomizedCount: Int {
        let s = appState.settings.screenRecordSettings
        let defaults = ScreenRecordSettings.default
        var count = 0
        if s.framesPerSecond != defaults.framesPerSecond { count += 1 }
        if s.countdownEnabled != defaults.countdownEnabled { count += 1 }
        if s.showsCursor != defaults.showsCursor { count += 1 }
        if s.showClickEffects != defaults.showClickEffects { count += 1 }
        if s.showKeyHUD != defaults.showKeyHUD { count += 1 }
        return count
    }

    private var recordQualityEstimateDetail: String {
        let estimate = ScreenRecordStorageEstimate.estimate(
            settings: appState.settings.screenRecordSettings,
            pointWidth: 1920,
            pointHeight: 1080,
            backingScale: 1
        )
        return L("1080p 估算：\(estimate.caption)", "1080p est.: \(estimate.caption)")
    }

    private var recordSystemAudioBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.recordSystemAudio
        } set: { value in
            appState.updateSettings { $0.screenRecordSettings.recordSystemAudio = value }
        }
    }

    /// 打开麦克风前先申请权限；没有权限时开关保持关闭并说明原因。
    private var recordMicrophoneBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.recordMicrophone
        } set: { value in
            guard value else {
                appState.updateSettings { $0.screenRecordSettings.recordMicrophone = false }
                return
            }
            Task { @MainActor in
                let granted = await ScreenRecordMicrophoneCapture.requestAccess()
                microphoneDenied = !granted
                appState.updateSettings { $0.screenRecordSettings.recordMicrophone = granted }
            }
        }
    }

    private var recordMicrophoneDetail: String? {
        if !ScreenRecordMicrophoneCapture.isSupported {
            return L("当前构建不支持麦克风录制", "Microphone unavailable in this build")
        }
        if microphoneDenied {
            return L("无麦克风权限，请在「系统设置 › 隐私与安全性 › 麦克风」中允许", "Microphone denied. Allow PastePlus in System Settings › Privacy & Security › Microphone")
        }
        return nil
    }

    private var recordDurationDetail: String? {
        let recordSettings = appState.settings.screenRecordSettings
        guard recordSettings.isUnlimited else { return nil }
        return ScreenRecordStorageEstimate.estimate(
            settings: recordSettings,
            pointWidth: 1920,
            pointHeight: 1080,
            backingScale: 1
        ).caption
    }

    private var recordDurationBinding: Binding<Int> {
        Binding {
            Int(appState.settings.screenRecordSettings.durationSeconds.rounded())
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.durationSeconds = ScreenRecordSettings.clampDuration(
                    Double(value),
                    format: $0.screenRecordSettings.exportFormat
                )
            }
        }
    }

    private var recordFPSBinding: Binding<Int> {
        Binding {
            appState.settings.screenRecordSettings.framesPerSecond
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.framesPerSecond = ScreenRecordSettings.clampFPS(value)
            }
        }
    }

    private var recordShowsCursorBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.showsCursor
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.showsCursor = value
            }
        }
    }

    private var recordClickEffectsBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.showClickEffects
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.showClickEffects = value
            }
        }
    }

    private var recordKeyHUDBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.showKeyHUD
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.showKeyHUD = value
            }
        }
    }

    private var recordFormatBinding: Binding<ScreenRecordFileFormat> {
        Binding {
            appState.settings.screenRecordSettings.exportFormat
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.exportFormat = value
                if value == .gif && $0.screenRecordSettings.durationSeconds == 0 {
                    $0.screenRecordSettings.durationSeconds = ScreenRecordSettings.defaultDurationSeconds
                }
            }
        }
    }

    private var recordQualityBinding: Binding<ScreenRecordQuality> {
        Binding {
            appState.settings.screenRecordSettings.quality
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.quality = value
            }
        }
    }

    private var recordAutoZoomBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.autoZoomEnabled
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.autoZoomEnabled = value
                if value {
                    $0.screenRecordSettings.autoZoomTipDismissed = true
                }
            }
        }
    }

    private var recordAutoZoomIntensityBinding: Binding<ScreenRecordAutoZoomIntensity> {
        Binding {
            appState.settings.screenRecordSettings.autoZoomIntensity
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.autoZoomIntensity = value
            }
        }
    }

    private var recordAutoZoomSensitivityBinding: Binding<ScreenRecordAutoZoomSensitivity> {
        Binding {
            appState.settings.screenRecordSettings.autoZoomSensitivity
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.autoZoomSensitivity = value
            }
        }
    }

    private var recordCountdownBinding: Binding<Bool> {
        Binding {
            appState.settings.screenRecordSettings.countdownEnabled
        } set: { value in
            appState.updateSettings {
                $0.screenRecordSettings.countdownEnabled = value
            }
        }
    }
}
