import PastePlusCore
import SwiftUI

/// 设置窗口里的非阻塞确认框：不可逆操作先问一次，默认焦点在「取消」，Esc 只关弹窗。
struct SettingsConfirmation {
    var config: PanelConfirmationConfig
    /// 可选勾选项；为 `nil` 时不显示。
    var optionTitle: String? = nil
    var optionEnabled = true
    /// 参数是勾选项的状态。
    var perform: (Bool) -> Void
}

/// 可撤销删除后的 5 秒撤销条。
struct SettingsUndo: Identifiable {
    let id = UUID()
    var message: String
    var restore: () -> Void
}

struct SettingsFeedbackOverlay: View {
    @Binding var confirmation: SettingsConfirmation?
    @Binding var undo: SettingsUndo?

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isOptionOn = false

    var body: some View {
        ZStack(alignment: .bottom) {
            if let undo {
                PanelFeedbackBanner(
                    message: undo.message,
                    systemImage: "trash",
                    tint: PanelDesign.warning,
                    actionTitle: L("撤销", "Undo"),
                    action: {
                        undo.restore()
                        self.undo = nil
                    },
                    dismiss: { self.undo = nil }
                )
                .padding(.bottom, 16)
                .transition(.opacity)
                .task(id: undo.id) {
                    try? await Task.sleep(for: .seconds(5))
                    guard !Task.isCancelled else { return }
                    self.undo = nil
                }
            }

            if let confirmation {
                PanelConfirmationScrim {
                    PanelConfirmationDialog(
                        config: confirmation.config,
                        onCancel: { self.confirmation = nil },
                        onConfirm: {
                            let option = isOptionOn
                            self.confirmation = nil
                            confirmation.perform(option)
                        }
                    ) {
                        if let title = confirmation.optionTitle {
                            Toggle(title, isOn: $isOptionOn)
                                .toggleStyle(.checkbox)
                                .font(PanelDesign.detailFont)
                                .disabled(!confirmation.optionEnabled)
                                .padding(.top, 10)
                        }
                    }
                }
                .onAppear { isOptionOn = false }
                .ignoresSafeArea()
            }
        }
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: confirmation != nil)
        .animation(reduceMotion ? nil : PanelDesign.quickAnimation, value: undo?.id)
    }
}
