import PastePlusCore
import SwiftUI

extension SettingsPanelView {
    var screenshotSettings: some View {
        let elementSnapDelayMs = ScreenshotStyle.clampedElementSnapDelayMilliseconds(
            appState.settings.screenshotStyle.elementSnapDelayMilliseconds
        )
        return VStack(alignment: .leading, spacing: 20) {
            SettingsGroup(
                title: L("输出样式", "Output Style"),
                help: L("用于复制和导出截图；贴图仅保留圆角，不保留间距。", "Applies when copying or exporting; pins keep corner radius without padding.")
            ) {
                SettingsRow(title: L("截图圆角", "Corner Radius")) {
                    SettingsNumericControl(value: screenshotCornerBinding, range: 0...200, unit: "pt")
                }

                SettingsDivider()

                SettingsRow(title: L("截图间距", "Padding")) {
                    SettingsNumericControl(value: screenshotPaddingBinding, range: 0...120, unit: "pt")
                }

                SettingsDivider()

                SettingsRow(
                    title: L("截图阴影", "Shadow"),
                    help: L("随间距缩放；间距为 0 时不显示。", "Scales with padding; hidden at 0 pt.")
                ) {
                    SettingsToggle(isOn: screenshotShadowBinding)
                }
            }

            SettingsGroup(title: L("截图记忆", "Capture Memory")) {
                SettingsRow(
                    title: L("记住最近截图", "Remember Recent Captures"),
                    help: L("保留最近 5 次截图和标注，关闭立即清除。", "Keeps the last 5 captures and annotations; turning off clears them.")
                ) {
                    SettingsToggle(isOn: rememberScreenshotScreenBinding)
                }
            }

            SettingsAdvancedSection(
                isExpanded: advancedBinding(for: .screenshot),
                subtitle: L("元素吸附延迟与标注工具习惯", "Element snap delay and annotation behavior"),
                hasUnseenBadge: appState.settings.settingsGuidance.hasUnseenFeatures(in: .screenshot, isAdvanced: true),
                customizedCount: screenshotAdvancedCustomizedCount(elementSnapDelayMs: elementSnapDelayMs)
            ) {
                SettingsGroup(title: L("选区与吸附", "Selection & Snapping")) {
                    SettingsRow(
                        title: L("元素吸附延迟", "Element Snap Delay"),
                        help: L("鼠标停留多久后吸附到界面元素；0 ms 为即时吸附，调大需停留更久（默认 0 ms）。", "How long the pointer pauses before snapping to UI elements. 0 ms snaps immediately; higher waits longer (default 0 ms).")
                    ) {
                        HStack(spacing: 8) {
                            Slider(
                                value: screenshotElementSnapDelayBinding,
                                in: Double(ScreenshotStyle.elementSnapDelayRange.lowerBound)...Double(ScreenshotStyle.elementSnapDelayRange.upperBound),
                                step: Double(ScreenshotStyle.elementSnapDelayStep)
                            )
                            .frame(width: 180)
                            .accessibilityLabel(L("元素吸附延迟", "Element Snap Delay"))
                            .accessibilityValue("\(elementSnapDelayMs) ms")

                            Text("\(elementSnapDelayMs) ms")
                                .font(.system(size: 11, weight: .medium, design: .monospaced))
                                .foregroundStyle(PanelDesign.textMuted)
                                .frame(width: 48, alignment: .trailing)

                            Button {
                                appState.updateSettings {
                                    $0.screenshotStyle.elementSnapDelayMilliseconds = ScreenshotStyle.defaultElementSnapDelayMilliseconds
                                }
                            } label: {
                                Image(appSymbol: "arrow.counterclockwise", pointSize: 11)
                            }
                            .buttonStyle(IconOnlyButtonStyle())
                            .disabled(elementSnapDelayMs == ScreenshotStyle.defaultElementSnapDelayMilliseconds)
                            .help(L("恢复默认延迟", "Reset delay"))
                        }
                    }
                }

                SettingsGroup(title: L("标注习惯", "Annotations")) {
                    SettingsRow(title: L("记住上次工具", "Remember Last Tool")) {
                        SettingsToggle(isOn: screenshotRememberToolBinding)
                    }

                    if !appState.settings.screenshotStyle.rememberLastAnnotationTool {
                        SettingsDivider()

                        SettingsRow(title: L("默认标注工具", "Default Tool")) {
                            Picker(L("默认标注工具", "Default Tool"), selection: screenshotDefaultToolBinding) {
                                ForEach(ScreenshotAnnotationKind.allCases, id: \.self) { kind in
                                    Text(kind.displayName).tag(kind)
                                }
                            }
                            .settingsMenuPicker()
                        }
                    }

                    SettingsDivider()

                    SettingsRow(
                        title: L("编号自动重排", "Auto-Renumber"),
                        help: L("删除带编号标注后自动补齐序号。", "Closes numbering gaps after deleting a numbered annotation.")
                    ) {
                        SettingsToggle(isOn: screenshotRenumberBinding)
                    }
                }
            }
        }
    }

    private func screenshotAdvancedCustomizedCount(elementSnapDelayMs: Int) -> Int {
        let style = appState.settings.screenshotStyle
        var count = 0
        if elementSnapDelayMs != ScreenshotStyle.defaultElementSnapDelayMilliseconds { count += 1 }
        if !style.rememberLastAnnotationTool { count += 1 }
        if !style.renumberNumberedTextOnDelete { count += 1 }
        return count
    }

    private var screenshotCornerBinding: Binding<Int> {
        Binding {
            Int(appState.settings.screenshotStyle.cornerRadius.rounded())
        } set: { value in
            appState.updateSettings {
                $0.screenshotStyle.cornerRadius = Double(value)
            }
        }
    }

    private var screenshotPaddingBinding: Binding<Int> {
        Binding {
            Int(appState.settings.screenshotStyle.contentPadding.rounded())
        } set: { value in
            appState.updateSettings {
                $0.screenshotStyle.contentPadding = Double(value)
            }
        }
    }

    private var screenshotShadowBinding: Binding<Bool> {
        Binding {
            appState.settings.screenshotStyle.shadowEnabled
        } set: { value in
            appState.updateSettings {
                $0.screenshotStyle.shadowEnabled = value
            }
        }
    }

    private var screenshotElementSnapDelayBinding: Binding<Double> {
        Binding {
            Double(ScreenshotStyle.clampedElementSnapDelayMilliseconds(
                appState.settings.screenshotStyle.elementSnapDelayMilliseconds
            ))
        } set: { value in
            let snapped = ScreenshotStyle.clampedElementSnapDelayMilliseconds(Int(value.rounded()))
            appState.updateSettings {
                $0.screenshotStyle.elementSnapDelayMilliseconds = snapped
            }
        }
    }

    private var screenshotRememberToolBinding: Binding<Bool> {
        Binding {
            appState.settings.screenshotStyle.rememberLastAnnotationTool
        } set: { value in
            appState.updateSettings {
                $0.screenshotStyle.rememberLastAnnotationTool = value
            }
        }
    }

    private var screenshotDefaultToolBinding: Binding<ScreenshotAnnotationKind> {
        Binding {
            appState.settings.screenshotStyle.defaultAnnotationTool
        } set: { value in
            appState.updateSettings {
                $0.screenshotStyle.defaultAnnotationTool = value
            }
        }
    }

    private var screenshotRenumberBinding: Binding<Bool> {
        Binding {
            appState.settings.screenshotStyle.renumberNumberedTextOnDelete
        } set: { value in
            appState.updateSettings {
                $0.screenshotStyle.renumberNumberedTextOnDelete = value
            }
        }
    }

    private var rememberScreenshotScreenBinding: Binding<Bool> {
        Binding {
            appState.settings.rememberScreenshotScreen
        } set: { value in
            appState.setRememberScreenshotScreen(value)
        }
    }
}
