import PastePlusCore
import PastePlusSync
import SwiftUI

/// 「同步」页里的中继服务器：在一台设备上设置好就够了，其他设备自动跟上。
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
    /// 刚才那一次为什么没成。
    @State private var error: String?
    /// 正在问服务器行不行。
    @State private var isAsking = false

    private var status: SyncRelayStatus { sync.status.relay }
    private var current: SyncMarketDraft.Choice {
        status.address.isEmpty ? .none : SyncMarket.isOfficial(status.address) ? .official : .own
    }
    private var isExpired: Bool { status.state == .failed(.expired) }

    var body: some View {
        let _ = theme.revision
        SettingsGroup(
            title: L("不在同一 Wi-Fi 也能同步", "Sync Across Different Networks"),
            footer: L(
                "在一台电脑上设置好，其他电脑会自动跟上。内容全程加密，服务器看不到。",
                "Set it up on one computer and the others follow. Everything is encrypted, so the server can't read it."
            )
        ) {
            VStack(alignment: .leading, spacing: 0) {
                if current != .none {
                    joined
                    form(current)
                } else if SyncMarket.officialAddress != nil {
                    official
                    form(.official)
                }
                // 官方的到期以后，也可以改用自己的服务器。
                if current == .none || current == .official && isExpired {
                    if current != .none || SyncMarket.officialAddress != nil { SettingsDivider() }
                    own
                    form(.own)
                }
            }
        }
        .id("sync_relay")
        #if PASTEPLUS_DEBUG_TOOLS
        .onReceive(NotificationCenter.default.publisher(for: .debugSyncPage)) { page in
            switch page.userInfo?["market"] as? String {
            case "official": edit(.official)
            case "own": edit(.own)
            case "trial": startTrial()
            default: close()
            }
        }
        #endif
    }

    // MARK: - 还没有用

    private var official: some View {
        row(SyncMarket.officialName, pitch, light: nil, isOfficial: true) {
            if draft.choice != .official {
                HStack(spacing: 8) {
                    if status.isPaused {
                        askButton(L("重新开启", "Turn Back On"), action: resume)
                    } else {
                        Button(L("输入开通码", "Enter Code")) { edit(.official) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: status.hasTried))
                        if !status.hasTried { askButton(L("免费试用", "Free Trial"), action: startTrial) }
                    }
                }
                .disabled(!isEnabled || isAsking)
            }
        }
    }

    /// 有电脑连不上时，说的就是它。
    private var pitch: String {
        if isEnabled, let device = sync.status.devices.first(where: { $0.connection == .offline }) {
            return L("“\(device.name)”不在同一 Wi-Fi？用它就能连上", "Is “\(device.name)” on another network? This connects it")
        }
        return L("在哪都能连上，不用自己搭服务器", "Connects from anywhere, with no server to set up")
    }

    private var own: some View {
        row(L("自己的服务器", "Your Own Server"), L("有服务器的话，可以自己搭一个，一直免费", "Host it yourself if you have a server. Always free"), light: nil, isOfficial: false) {
            if draft.choice != .own {
                Button(L("设置…", "Set Up…")) { edit(.own) }
                    .buttonStyle(CapsuleActionButtonStyle())
                    .disabled(!isEnabled || isAsking)
            }
        }
    }

    // MARK: - 正在用

    @ViewBuilder
    private var joined: some View {
        row(SyncMarket.name(of: status), summary, light: light, isOfficial: current == .official) {
            if draft.choice != current {
                HStack(spacing: 8) {
                    if let change {
                        Button(change) { edit(current) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: isExpired))
                    }
                    Button(L("停用…", "Turn Off…"), action: onLeave)
                        .buttonStyle(CapsuleActionButtonStyle())
                }
                .disabled(!isEnabled || isAsking)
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

    /// 换码、续费的按钮上写什么。没有什么可换的就没有这个按钮。
    private var change: String? {
        if current == .own { return L("更改…", "Change…") }
        if let plan = status.plan { return plan.isTrial ? L("开通…", "Get a Plan…") : L("续费…", "Renew…") }
        return isRefused ? L("输入开通码", "Enter Code") : nil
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

    // MARK: - 填开通码或地址

    /// 写在它那一行的下面。没有在填时，只说刚才为什么没成。
    @ViewBuilder
    private func form(_ choice: SyncMarketDraft.Choice) -> some View {
        if draft.choice == choice || draft.choice == .none && choice != .own && error != nil {
            VStack(alignment: .leading, spacing: 10) {
                if draft.choice == choice { SyncMarketFields(draft: $draft, onSubmit: save).disabled(isAsking) }
                if let error {
                    Text(error)
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.danger)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if draft.choice == choice { buttons }
            }
            .padding(.leading, 66)
            .padding(.trailing, 16)
            .padding(.bottom, 14)
        }
    }

    private var buttons: some View {
        HStack(spacing: 8) {
            if draft.choice == .own {
                SyncMarketLink(title: L("搭建方法", "How to Set It Up"), url: SyncMarket.Page.hosting)
            } else if let shop = SyncMarket.Page.shop {
                SyncMarketLink(title: L("购买开通码", "Buy a Code"), url: shop)
            }
            Spacer(minLength: 0)
            Button(L("取消", "Cancel"), action: close)
                .buttonStyle(CapsuleActionButtonStyle())
            askButton(draft.choice == .own ? L("保存", "Save") : L("开通", "Activate"), action: save)
                .disabled(!draft.isComplete)
        }
        .disabled(isAsking)
    }

    /// 要等服务器回话的按钮。等的时候转圈，宽度不变。
    private func askButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .opacity(isAsking ? 0 : 1)
                .overlay { if isAsking { ProgressView().controlSize(.small) } }
        }
        .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
    }

    private func edit(_ choice: SyncMarketDraft.Choice) {
        let settings = current == choice ? sync.relaySettings : nil
        // 官方的只在码不对时留着，好让人改；续费要填的是新的。刚复制了一个就直接用它。
        let code = choice == .own || isRefused && !isExpired ? settings?.code : nil
        draft = SyncMarketDraft(
            choice: choice, address: choice == .own ? settings?.address ?? "" : "",
            code: (choice == .official ? SyncMarket.copiedCode : nil) ?? code ?? ""
        )
        error = nil
    }

    private func save() {
        guard draft.isComplete else { return }
        guard let chosen = draft.settings else {
            error = SyncMarketDraft.invalidAddress
            return
        }
        ask { await sync.useRelay(address: chosen.address, code: chosen.code) }
    }

    private func startTrial() { ask { await sync.startTrial() } }

    private func resume() { ask { await sync.resumeRelay() } }

    private func ask(_ question: @escaping () async -> SyncRelayStatus.Problem?) {
        guard !isAsking else { return }
        (isAsking, error) = (true, nil)
        Task {
            let problem = await question()
            isAsking = false
            if let problem { error = refusal(problem) } else { close() }
        }
    }

    private func close() { (draft, error) = (SyncMarketDraft(choice: .none), nil) }

    /// 刚才那一次为什么没成。
    private func refusal(_ problem: SyncRelayStatus.Problem) -> String {
        switch problem {
        case .unreachable: L("连不上服务器，请检查网络和地址，再试一次", "Can't reach the server. Check your network and the address, then try again")
        case .busy: L("服务器繁忙，请稍后再试", "The server is busy. Try again later")
        case .expired: L("这个码已经到期了", "This code has expired")
        case .trialUnavailable: L("现在不能试用，请明天再试，或者直接输入开通码", "Trials aren't available right now. Try again tomorrow, or enter a code")
        default: explain(problem)
        }
    }

    // MARK: - 现在怎么样

    /// 换一个码才能解决。
    private var isRefused: Bool { [.failed(.accessDenied), .failed(.tooManyDevices), .failed(.expired)].contains(status.state) }

    private var light: SyncDeviceTile.Light {
        guard isEnabled, sync.status.hasNetwork else { return .off }
        return switch status.state {
        case .off, .connecting: .waiting
        case .online: status.exhaustion == nil ? .on : .waiting
        case .failed: .off
        }
    }

    private var summary: String {
        var lines = [explanation]
        if isEnabled, !isExpired, status.state != .failed(.accessDenied), let plan = status.plan { lines.append(SyncMarket.describe(plan)) }
        if current == .own { lines.append(status.address.replacingOccurrences(of: "https://", with: "")) }
        return lines.joined(separator: "\n")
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
            if count == 0 { return L("已连接，需要时会自动使用", "Connected. Used automatically when needed") }
            return L("\(count) 台设备正在使用", count == 1 ? "1 device is using it" : "\(count) devices are using it")
        case let .failed(problem): return explain(problem)
        }
    }

    private func explain(_ problem: SyncRelayStatus.Problem) -> String {
        switch problem {
        case .unreachable: L("连不上服务器，正在重试。同一 Wi-Fi 下不受影响", "Can't reach the server. Retrying. Devices on the same network aren't affected")
        case .accessDenied, .unknownInvite, .trialUnavailable:
            draft.choice == .official || current == .official
                ? L("开通码不对，或者已经停用", "The code is wrong or no longer valid")
                : L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid")
        case .tooManyDevices: L("用这个码在线的设备太多了", "Too many devices are online with this code")
        case .incompatible: L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ")
        case .busy: L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon")
        case .closed: L("服务器本月流量已用完，下个月恢复。同一 Wi-Fi 下不受影响", "The server is out of data until next month. Devices on the same network aren't affected")
        case .expired:
            L("\(status.plan.map(SyncMarket.describe) ?? L("已到期", "Expired"))，同一 Wi-Fi 下照常同步",
              "\(status.plan.map(SyncMarket.describe) ?? L("已到期", "Expired")). Sync still works on the same network")
        }
    }
}

/// 给不在同一 Wi-Fi 的电脑一个连接码，在那边输入就能加入。
struct SyncInviteSection: View {
    /// 换了语言要跟着重画。
    let language: AppLanguage

    @ObservedObject private var sync = SyncController.shared
    @ObservedObject private var theme = PanelThemeController.shared
    @State private var didCopy = false

    var body: some View {
        let _ = theme.revision
        if let open = sync.status.invite {
            HStack(spacing: 10) {
                Text(open.invite.text(omitting: SyncMarket.officialAddress))
                    .font(.system(size: 20, weight: .semibold, design: .monospaced))
                    .foregroundStyle(PanelDesign.textPrimary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.5)
                    .textSelection(.enabled)
                Spacer(minLength: 8)
                Button(didCopy ? L("已复制", "Copied") : L("复制", "Copy")) { copy(open.invite) }
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
            }
            note(L(
                "在另一台电脑上点“加入已有的设备”，填上它。24 小时内有效，只能用一次，别发给别人。",
                "On the other computer, click Join Existing Devices and enter it. It works once within 24 hours. Don't share it."
            ))
        } else if sync.status.relay.state == .online {
            HStack(spacing: 10) {
                note(L("不在同一 Wi-Fi？用连接码添加，不用两台都在手边。", "On another network? Use a connection code. You don't need both computers at hand."))
                Spacer(minLength: 8)
                Button(L("生成连接码", "Get a Code"), action: sync.createInvite)
                    .buttonStyle(CapsuleActionButtonStyle())
            }
        } else if sync.status.relay.address.isEmpty {
            note(L(
                "不在同一 Wi-Fi 的话，先设置好下面的“不在同一 Wi-Fi 也能同步”。",
                "On another network? First set up “Sync Across Different Networks” below."
            ))
        }
    }

    private func note(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 12))
            .foregroundStyle(PanelDesign.textMuted)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func copy(_ invite: SyncInvite) {
        guard ClipboardCoordinator.shared.writeSecret(invite.text(omitting: SyncMarket.officialAddress)) else { return }
        didCopy = true
        Task {
            try? await Task.sleep(for: .seconds(1.5))
            didCopy = false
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
                    placeholder: draft.choice == .own ? L("邀请码", "Invite code") : L("开通码", "Activation code"), text: $draft.code,
                    width: draft.choice == .own ? PanelDesign.slotStandardWidth : nil, isMonospaced: true, onSubmit: onSubmit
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
