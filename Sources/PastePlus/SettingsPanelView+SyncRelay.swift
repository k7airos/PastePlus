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
            title: L("集市 · 中继服务器", "Market · Relay Server"),
            footer: L(
                "两台电脑不在同一个网络时，到集市碰面。内容在你的电脑上加密后才出门，集市打不开；别人看不到你，也看不到你的内容。在一台电脑上加入，其他电脑会自动跟上。",
                "When your computers aren't on the same network, they meet at the market. Content is encrypted before it leaves your computer, so the market can't open it, and nobody else can see you or your content. Join on one computer and the others follow."
            )
        ) {
            VStack(alignment: .leading, spacing: 0) {
                if isJoined {
                    joined
                    if draft.choice != .none { editor }
                } else {
                    if SyncMarket.officialAddress != nil {
                        option(
                            .official, title: SyncMarket.officialName, detail: L("开箱即用。内测期间需要入场码", "Ready to use. An entry code is needed during the beta"),
                            action: L("加入…", "Join…"), isProminent: true
                        )
                        if draft.choice == .official { editor }
                        SettingsDivider()
                    }
                    option(
                        .own, title: L("自己的集市", "Your Own Market"), detail: L("自己架一台中继服务器，内容只经过你的机器", "Run your own relay server, so content only passes through your machine"),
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
                    Button(L("离开…", "Leave…"), action: onLeave)
                        .buttonStyle(CapsuleActionButtonStyle())
                }
                .disabled(!isEnabled)
            }
        }
        if isEnabled, status.state == .online {
            VStack(spacing: 6) {
                if status.usage.dayLimit > 0 { share(L("今天的份额", "Today's share"), status.usage.day, of: status.usage.dayLimit) }
                if status.usage.monthLimit > 0 { share(L("本月的份额", "This month's share"), status.usage.month, of: status.usage.monthLimit) }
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
                Spacer(minLength: 0)
                Button(L("取消", "Cancel"), action: close)
                    .buttonStyle(CapsuleActionButtonStyle())
                Button(isJoined ? L("保存", "Save") : L("加入", "Join"), action: save)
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

    /// 换一个入场码才能解决。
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
        guard isEnabled else { return L("同步关着", "Sync is off") }
        guard sync.status.hasNetwork else { return L("这台电脑没有网络，连上后会自动回来", "This computer is offline. It comes back on its own") }
        switch status.state {
        case .off, .connecting: return L("正在进入…", "Entering…")
        case .online:
            switch status.exhaustion {
            case .day: return L("今天的份额用完了。文字照常，图片和文件等明天，或者在同一个网络里传", "Today's share is used up. Text still syncs. Images and files wait for tomorrow or a shared network")
            case .month: return L("本月的份额用完了。文字照常，图片和文件等下个月，或者在同一个网络里传", "This month's share is used up. Text still syncs. Images and files wait for next month or a shared network")
            case .server: return L("集市这个月的流量快用完了，暂时只传文字", "The market is almost out of traffic this month, so only text gets through for now")
            case nil: break
            }
            let count = sync.status.devices.count { $0.connection == .relay }
            if count == 0 { return L("已经到了。直接连不上的设备会在这里碰面", "You're in. Devices meet here when they can't connect directly") }
            return L("正在和 \(count) 台设备碰面", count == 1 ? "Meeting 1 device here" : "Meeting \(count) devices here")
        case let .failed(problem):
            return switch problem {
            case .unreachable: L("暂时进不去，正在重试。同一个网络里的设备不受影响", "Can't get in right now. Retrying. Devices on the same network aren't affected")
            case .accessDenied: L("入场码不对，或者已经停用、到期", "The entry code is wrong, disabled or expired")
            case .tooManyDevices: L("这个入场码同时在线的设备太多", "Too many devices are online with this entry code")
            case .incompatible: L("地址和服务器登记的不一致，或者两边版本不同", "The address doesn't match the server's, or the versions differ")
            case .busy: L("集市里人太多，稍后会自动再试", "The market is crowded. Trying again soon")
            case .closed: L("集市这个月的流量用完了，下个月自动恢复。同一个网络里照常同步", "The market is out of traffic until next month. Syncing on the same network still works")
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
        L("集市地址不对。请填 https 开头的地址，家里的服务器可以用 http。", "Invalid market address. Use an https address; http is only allowed on your own network.")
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
                    placeholder: L("入场码", "Entry code"), text: $draft.code, width: draft.choice == .own ? PanelDesign.slotStandardWidth : nil,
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
