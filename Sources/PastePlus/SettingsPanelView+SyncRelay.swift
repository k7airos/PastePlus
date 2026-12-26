import PastePlusCore
import PastePlusSync
import SwiftUI

/// 「同步」页里的集市（中继服务器）：在一台设备上加入就够了，其他设备自动跟上。
struct SyncRelayCard: View {
    let isEnabled: Bool
    let isHighlighted: Bool
    /// 换了语言要跟着重画。
    let language: AppLanguage
    let onLeave: () -> Void

    @ObservedObject private var sync = SyncController.shared
    @ObservedObject private var theme = PanelThemeController.shared
    /// 没有在填的时候，选的是 `.none`。
    @State private var draft = SyncMarketDraft(choice: .none)
    @State private var error: String?

    private var status: SyncRelayStatus { sync.status.relay }
    private var isJoined: Bool { !status.address.isEmpty }
    private var isOfficial: Bool { SyncMarket.isOfficial(status.address) }

    var body: some View {
        let _ = theme.revision
        SettingsGroup(
            title: L("不在同一 Wi-Fi 也能同步", "Sync Across Different Networks"),
            footer: L(
                "在一台电脑上加入，其他电脑会自动跟上。内容全程加密，服务器看不到。",
                "Join on one computer and the others follow. Everything is encrypted, so the server can't read it."
            )
        ) {
            VStack(alignment: .leading, spacing: 0) {
                if isJoined {
                    joined
                    if draft.choice != .none { editor }
                } else {
                    if SyncMarket.officialAddress != nil {
                        option(
                            .official, title: SyncMarket.officialName, detail: L("加入就能用，内测期间需要邀请码", "Just join. The beta needs an invite code"),
                            action: L("加入…", "Join…"), isProminent: true
                        )
                        if draft.choice == .official { editor }
                        SettingsDivider()
                    }
                    option(
                        .own, title: L("自己的服务器", "Your Own Server"), detail: L("有服务器的话，可以自己搭一个", "Host it yourself if you have a server"),
                        action: L("设置…", "Set Up…"), isProminent: false
                    )
                    if draft.choice == .own { editor }
                }
            }
        }
        .id("sync_relay")
        #if PASTEPLUS_DEBUG_TOOLS
        .onReceive(NotificationCenter.default.publisher(for: .debugSyncPage)) { page in
            switch page.userInfo?["market"] as? String {
            case "official": edit(.official)
            case "own": edit(.own)
            default: close()
            }
        }
        #endif
    }

    private func option(_ choice: SyncMarketDraft.Choice, title: String, detail: String, action: String, isProminent: Bool) -> some View {
        row(title, detail, light: nil, isOfficial: choice == .official) {
            if draft.choice != choice {
                Button(action) { edit(choice) }
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: isProminent))
                    .disabled(!isEnabled)
            }
        }
    }

    @ViewBuilder
    private var joined: some View {
        row(SyncMarket.name(of: status), summary, light: light, isOfficial: isOfficial) {
            if draft.choice == .none {
                HStack(spacing: 8) {
                    if !isOfficial || isRefused {
                        Button(L("更改…", "Change…")) { edit(isOfficial ? .official : .own) }
                            .buttonStyle(CapsuleActionButtonStyle())
                    }
                    Button(L("停用…", "Turn Off…"), action: onLeave)
                        .buttonStyle(CapsuleActionButtonStyle())
                }
                .disabled(!isEnabled)
            }
        }
        if isEnabled, status.state == .online {
            VStack(spacing: 6) {
                if status.usage.dayLimit > 0 { share(L("今日流量", "Data today"), status.usage.day, of: status.usage.dayLimit) }
                if status.usage.monthLimit > 0 { share(L("本月流量", "Data this month"), status.usage.month, of: status.usage.monthLimit) }
            }
            .padding(.leading, 66)
            .padding(.trailing, 16)
            .padding(.bottom, status.usage.dayLimit > 0 || status.usage.monthLimit > 0 ? 12 : 0)
        }
    }

    private func row(
        _ title: String, _ detail: String, light: SyncDeviceTile.Light?, isOfficial: Bool, @ViewBuilder actions: () -> some View
    ) -> some View {
        HStack(spacing: 12) {
            SyncMarketTile(light: light, isOfficial: isOfficial)
            VStack(alignment: .leading, spacing: 3) {
                Text(title)
                    .font(PanelDesign.bodyFont.weight(.medium))
                    .foregroundStyle(PanelDesign.textPrimary)
                Text(detail)
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .lineSpacing(1.5)
                    .fixedSize(horizontal: false, vertical: true)
                    .contentTransition(.opacity)
            }
            Spacer(minLength: 8)
            actions()
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .opacity(isEnabled ? 1 : 0.5)
        .background(isHighlighted ? PanelDesign.accent.opacity(0.08) : .clear)
    }

    private func share(_ title: String, _ used: Int64, of limit: Int64) -> some View {
        // 服务器按 1024 进位设上限，照着显示才是整数。
        let style = ByteCountFormatStyle(style: .memory, spellsOutZero: false, locale: AppLocalization.locale)
        return HStack(spacing: 10) {
            Text(title).fixedSize().frame(minWidth: 96, alignment: .leading)
            ProgressView(value: min(1, Double(used) / Double(limit)))
                .progressViewStyle(SyncProgressBarStyle(tint: used >= limit ? PanelDesign.warning : PanelDesign.accent))
            Text("\(min(used, limit).formatted(style)) / \(limit.formatted(style))")
                .monospacedDigit()
                .frame(minWidth: 110, alignment: .trailing)
        }
        .font(PanelDesign.captionFont)
        .foregroundStyle(PanelDesign.textMuted)
        .accessibilityElement(children: .combine)
    }

    private var editor: some View {
        VStack(alignment: .leading, spacing: 10) {
            SyncMarketFields(draft: $draft, onSubmit: save)
            if let error {
                Text(error)
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.danger)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                if draft.choice == .own { SyncMarketLink(title: L("搭建方法", "How to Set It Up"), url: SyncMarket.Page.hosting) }
                Spacer(minLength: 0)
                Button(L("取消", "Cancel"), action: close)
                    .buttonStyle(CapsuleActionButtonStyle())
                Button(isJoined || draft.choice == .own ? L("保存", "Save") : L("加入", "Join"), action: save)
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    .disabled(!draft.isComplete)
            }
        }
        .padding(.leading, 66)
        .padding(.trailing, 16)
        .padding(.bottom, 14)
    }

    private func edit(_ choice: SyncMarketDraft.Choice) {
        let settings = isJoined ? sync.relaySettings : nil
        draft = SyncMarketDraft(choice: choice, address: choice == .own ? settings?.address ?? "" : "", code: settings?.code ?? "")
        error = nil
    }

    private func save() {
        guard draft.isComplete else { return }
        guard let chosen = draft.settings else {
            error = SyncMarketDraft.invalidAddress
            return
        }
        sync.setRelay(address: chosen.address, code: chosen.code)
        close()
    }

    private func close() { draft = SyncMarketDraft(choice: .none) }

    // MARK: - 现在怎么样

    /// 换一个邀请码才能解决。
    private var isRefused: Bool { status.state == .failed(.accessDenied) || status.state == .failed(.tooManyDevices) }

    private var light: SyncDeviceTile.Light {
        guard isEnabled, sync.status.hasNetwork else { return .off }
        return switch status.state {
        case .off, .connecting: .waiting
        case .online: status.exhaustion == nil ? .on : .waiting
        case .failed: .off
        }
    }

    private var summary: String {
        let state = explanation
        return isOfficial ? state : "\(state)\n\(status.address.replacingOccurrences(of: "https://", with: ""))"
    }

    private var explanation: String {
        guard isEnabled else { return L("同步已关闭", "Sync is off") }
        guard sync.status.hasNetwork else { return L("这台电脑没有网络", "This computer is offline") }
        switch status.state {
        case .off, .connecting: return L("正在连接…", "Connecting…")
        case .online:
            switch status.exhaustion {
            case .day: return L("今日流量已用完，图片和文件明天恢复，文字不受影响", "Today's data is used up. Images and files resume tomorrow. Text still syncs")
            case .month: return L("本月流量已用完，图片和文件下个月恢复，文字不受影响", "This month's data is used up. Images and files resume next month. Text still syncs")
            case .server: return L("服务器本月流量快用完了，暂时只传文字", "The server is almost out of data this month. Only text syncs for now")
            case nil: break
            }
            let count = sync.status.devices.count { $0.connection == .relay }
            if count == 0 { return L("已加入，需要时会自动使用", "Joined. Used automatically when needed") }
            return L("\(count) 台设备正在使用", count == 1 ? "1 device is using it" : "\(count) devices are using it")
        case let .failed(problem):
            return switch problem {
            case .unreachable: L("连不上服务器，正在重试。同一 Wi-Fi 下不受影响", "Can't reach the server. Retrying. Devices on the same network aren't affected")
            case .accessDenied: L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid")
            case .tooManyDevices: L("这个邀请码在线的设备太多", "Too many devices are online with this invite code")
            case .incompatible: L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ")
            case .busy: L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon")
            case .closed: L("服务器本月流量已用完，下个月恢复。同一 Wi-Fi 下不受影响", "The server is out of data until next month. Devices on the same network aren't affected")
            }
        }
    }
}

/// 正在填的集市，加入同步时和设置里用的是同一份。
struct SyncMarketDraft: Equatable {
    enum Choice: Hashable { case none, official, own }

    var choice: Choice
    var address = ""
    var code = ""

    var isComplete: Bool {
        func isFilled(_ text: String) -> Bool { !text.trimmingCharacters(in: .whitespaces).isEmpty }
        return choice == .official ? isFilled(code) : choice == .own && isFilled(address)
    }

    /// 地址不对时是空的。
    var settings: (address: String, code: String)? {
        let address = choice == .official ? SyncMarket.officialAddress : SyncRelayAddress(userInput: address)?.text
        return address.map { ($0, code.trimmingCharacters(in: .whitespacesAndNewlines)) }
    }

    static var invalidAddress: String {
        L("服务器地址不对，要以 https 开头。家里的服务器可以用 http。", "Invalid server address. Use an https address; http is only allowed on your own network.")
    }
}

/// 在浏览器里打开说明。
struct SyncMarketLink: View {
    let title: String
    let url: URL

    var body: some View {
        Button { NSWorkspace.shared.open(url) } label: { Label(title, appSymbol: "arrow.up.right", pointSize: 10) }
            .buttonStyle(CapsuleActionButtonStyle())
            .help(url.absoluteString)
    }
}

struct SyncMarketFields: View {
    @Binding var draft: SyncMarketDraft
    var onSubmit: () -> Void = {}

    var body: some View {
        HStack(spacing: 8) {
            if draft.choice == .own {
                PanelTextField(placeholder: L("地址，例如 relay.example.com", "Address, e.g. relay.example.com"), text: $draft.address, onSubmit: onSubmit)
            }
            if draft.choice != .none {
                PanelTextField(
                    placeholder: L("邀请码", "Invite code"), text: $draft.code, width: draft.choice == .own ? PanelDesign.slotStandardWidth : nil,
                    isMonospaced: true, onSubmit: onSubmit
                )
            }
        }
    }
}

/// 集市的图标，和设备的图标是一套：底色加右下角的灯。
struct SyncMarketTile: View {
    let light: SyncDeviceTile.Light?
    let isOfficial: Bool

    @ObservedObject private var theme = PanelThemeController.shared

    var body: some View {
        let _ = theme.revision
        AppIcon(
            systemName: isOfficial ? "storefront" : "server.rack", size: .custom(pointSize: 17, containerSize: 38, corner: 11),
            style: .badge(PanelDesign.accent)
        )
        .saturation(light == .off ? 0.25 : 1)
        .overlay(alignment: .bottomTrailing) {
            if let light {
                Circle()
                    .fill(light.color)
                    .frame(width: 9, height: 9)
                    .overlay(Circle().stroke(PanelDesign.settingsGroup, lineWidth: 1.5))
                    .offset(x: 2.5, y: 2.5)
            }
        }
        .accessibilityHidden(true)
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
