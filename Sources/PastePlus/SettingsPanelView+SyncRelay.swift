import PastePlusCore
import PastePlusSync
import SwiftUI

/// 「同步」页里的中继服务器：填一台设备就够了，其他设备自动跟上。
struct SyncRelayCard: View {
    let isEnabled: Bool
    let isHighlighted: Bool
    /// 换了语言要跟着重画。
    let language: AppLanguage

    @ObservedObject private var sync = SyncController.shared
    @ObservedObject private var theme = PanelThemeController.shared
    @State private var isEditing = false
    @State private var address = ""
    @State private var code = ""
    @State private var error: String?

    private var status: SyncRelayStatus { sync.status.relay }
    private var isSet: Bool { !status.address.isEmpty }

    var body: some View {
        let _ = theme.revision
        SettingsGroup(
            title: L("中继服务器", "Relay Server"),
            footer: L(
                "两台电脑连不上彼此时，由它转发。内容在你的电脑上加密，它看不到；能直接连上时不会用它。在一台电脑上设置好，其他电脑会自动跟上。",
                "Passes content along when your computers can't reach each other. Content is encrypted on your computers, so the relay can't read it, and it isn't used when a direct connection works. Set it up on one computer and the others follow."
            )
        ) {
            VStack(alignment: .leading, spacing: 0) {
                SettingsRow(
                    title: isSet ? SyncRelayCard.host(status.address) : L("还没有设置", "Not Set Up"), detail: summary, isEnabled: isEnabled,
                    isHighlighted: isHighlighted
                ) {
                    if !isEditing {
                        Button(isSet ? L("更改…", "Change…") : L("设置…", "Set Up…"), action: edit)
                            .buttonStyle(CapsuleActionButtonStyle())
                            .disabled(!isEnabled)
                    }
                }
                if isEditing { editor }
            }
        }
        .id("sync_relay")
        #if PASTEPLUS_DEBUG_TOOLS
        .onReceive(NotificationCenter.default.publisher(for: .debugSyncPage)) { page in
            if page.userInfo?["editsRelay"] as? Bool == true { edit() } else { isEditing = false }
        }
        #endif
    }

    private var editor: some View {
        VStack(alignment: .leading, spacing: 10) {
            SyncRelayFields(address: $address, code: $code, onSubmit: save)
            if let error {
                Text(error)
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.danger)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                if isSet {
                    Button(L("停用", "Stop Using")) {
                        sync.setRelay(address: "", code: "")
                        isEditing = false
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                }
                Spacer(minLength: 0)
                Button(L("取消", "Cancel")) { isEditing = false }
                    .buttonStyle(CapsuleActionButtonStyle())
                Button(L("保存", "Save"), action: save)
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    .disabled(address.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
        .padding(.horizontal, 16)
        .padding(.bottom, 14)
    }

    private func edit() {
        let settings = sync.relaySettings
        (address, code, error) = (settings?.address ?? "", settings?.code ?? "", nil)
        isEditing = true
    }

    private func save() {
        guard let parsed = SyncRelayAddress(userInput: address) else {
            error = Self.invalidAddress
            return
        }
        sync.setRelay(address: parsed.text, code: code.trimmingCharacters(in: .whitespacesAndNewlines))
        isEditing = false
    }

    static var invalidAddress: String {
        L("中继地址不对。请填 https 开头的地址，家里的服务器可以用 http。", "Invalid relay address. Use an https address; http is only allowed on your own network.")
    }

    static func host(_ address: String) -> String { address.replacingOccurrences(of: "https://", with: "") }

    private var summary: String {
        guard isSet else { return L("在外面时不用组网工具也能同步", "Sync away from home without a VPN tool") }
        guard isEnabled else { return L("已关闭", "Off") }
        switch status.state {
        case .off, .connecting: return L("正在连接…", "Connecting…")
        case .online:
            let count = sync.status.devices.count { $0.connection == .relay }
            if count > 0, !status.isQuotaUsedUp {
                return L("正在使用，\(count) 台设备经过它连接", count == 1 ? "In use by 1 device" : "In use by \(count) devices")
            }
            return status.isQuotaUsedUp
                ? L("今天的流量用完了，文字照常，大内容要等明天或直接连上", "Today's traffic is used up. Text still syncs; larger items wait for tomorrow or a direct connection")
                : L("已就绪，直接连不上时使用", "Ready for when a direct connection fails")
        case let .failed(problem):
            return switch problem {
            case .unreachable: L("连不上这台服务器，正在重试", "Can't reach this server. Retrying")
            case .accessDenied: L("准入码不对，或者已经停用、到期", "The access code is wrong, disabled or expired")
            case .tooManyDevices: L("这个准入码同时在线的设备太多", "Too many devices are online with this access code")
            case .incompatible: L("地址和服务器登记的不一致，或者两边版本不同", "The address doesn't match the server's, or the versions differ")
            case .busy: L("服务器正忙，稍后重试", "The server is busy. Trying again later")
            }
        }
    }
}

/// 地址和准入码，加入时和设置里用的是同一组输入框。
struct SyncRelayFields: View {
    @Binding var address: String
    @Binding var code: String
    var onSubmit: () -> Void = {}

    var body: some View {
        HStack(spacing: 8) {
            PanelTextField(placeholder: L("中继地址，例如 relay.example.com", "Relay address, e.g. relay.example.com"), text: $address, onSubmit: onSubmit)
            PanelTextField(placeholder: L("准入码", "Access code"), text: $code, width: PanelDesign.slotStandardWidth, isMonospaced: true, onSubmit: onSubmit)
        }
    }
}

/// 新设备经过中继加入时，要先在已有的设备上核对数字、点同意。
struct SyncApprovalCards: View {
    /// 换了语言要跟着重画。
    let language: AppLanguage

    @ObservedObject private var sync = SyncController.shared
    @ObservedObject private var theme = PanelThemeController.shared

    var body: some View {
        let _ = theme.revision
        ForEach(sync.status.joinRequests) { request in
            card(
                L("有新设备想加入同步", "A New Device Wants to Join"), digits: request.digits,
                note: L("“\(request.name)”上也是这个数字吗？不是你在操作的话，请拒绝。", "Does “\(request.name)” show the same number? If this isn't you, decline.")
            ) {
                Button(L("拒绝", "Decline")) { sync.answer(request, approves: false) }
                    .buttonStyle(CapsuleActionButtonStyle())
                Button(L("数字一样，同意", "They Match, Allow")) { sync.answer(request, approves: true) }
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
            }
        }
        if let wait = sync.status.joinWaits.first {
            card(
                L("等待同意", "Waiting for Approval"), digits: wait.digits,
                note: L(
                    "请在“\(wait.name)”上打开“设置 → 同步”，核对数字后点“同意”。",
                    "On “\(wait.name)”, open Settings → Sync, compare the numbers, then allow this computer."
                )
            ) {
                ProgressView().controlSize(.small)
            }
        }
    }

    private func card(_ title: String, digits: String, note: String, @ViewBuilder actions: () -> some View) -> some View {
        SettingsGroup(title: title) {
            VStack(spacing: 10) {
                Text(digits.prefix(3) + " " + digits.dropFirst(3))
                    .font(.system(size: 34, weight: .semibold, design: .monospaced))
                    .foregroundStyle(PanelDesign.textPrimary)
                    .padding(.vertical, 6)
                    .accessibilityLabel(digits.map(String.init).joined(separator: " "))
                Text(note)
                    .font(PanelDesign.bodyFont)
                    .foregroundStyle(PanelDesign.textSecondary)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 8, content: actions)
            }
            .frame(maxWidth: .infinity)
            .padding(16)
        }
    }
}
