import PastePlusCore
import PastePlusSync
import SwiftUI

/// 开通、试用、换码：同步页上几处地方都能做，用的是同一份输入和同一句错误。
@MainActor
final class SyncMarketDesk: ObservableObject {
    /// 正在填哪一种。没有在填时是 `.none`。
    @Published var draft = SyncMarketDraft(choice: .none)
    /// 刚才那一次为什么没成。
    @Published private(set) var error: String?
    /// 正在问服务器行不行。
    @Published private(set) var isAsking = false

    private var sync: SyncController { .shared }
    private var status: SyncRelayStatus { sync.status.relay }

    func edit(_ choice: SyncMarketDraft.Choice) {
        let current: SyncMarketDraft.Choice = status.address.isEmpty ? .none : SyncMarket.isOfficial(status.address) ? .official : .own
        let settings = current == choice ? sync.relaySettings : nil
        // 刚复制了一个开通码就直接用它。
        draft = SyncMarketDraft(
            choice: choice, address: choice == .own ? settings?.address ?? "" : "",
            code: (choice == .official ? SyncMarket.copiedCode : settings?.code) ?? ""
        )
        error = nil
    }

    func close() { (draft, error) = (SyncMarketDraft(choice: .none), nil) }

    func save() {
        guard draft.isComplete else { return }
        guard let chosen = draft.settings else {
            error = SyncMarketDraft.invalidAddress
            return
        }
        ask { [sync] in await sync.useRelay(address: chosen.address, code: chosen.code) }
    }

    func startTrial() { ask { [sync] in await sync.startTrial() } }

    func resume() { ask { [sync] in await sync.resumeRelay() } }

    private func ask(_ question: @escaping () async -> SyncRelayStatus.Problem?) {
        guard !isAsking else { return }
        (isAsking, error) = (true, nil)
        Task {
            let problem = await question()
            isAsking = false
            if let problem { error = refusal(problem) } else { close() }
        }
    }

    private func refusal(_ problem: SyncRelayStatus.Problem) -> String {
        switch problem {
        case .unreachable: L("连不上服务器，请检查网络，再试一次", "Can't reach the server. Check your network and try again")
        case .busy: L("服务器繁忙，请稍后再试", "The server is busy. Try again later")
        case .expired: L("这个码已经到期了", "This code has expired")
        case .trialUnavailable: L("现在不能试用，请明天再试，或者输入开通码", "Trials aren't available right now. Try again tomorrow, or enter a code")
        default: SyncMarket.explain(problem, isOfficial: draft.choice != .own)
        }
    }
}

extension SyncMarket {
    /// 要用户自己处理的问题，一句话说完。
    static func explain(_ problem: SyncRelayStatus.Problem, isOfficial: Bool) -> String {
        switch problem {
        case .unreachable: L("连不上服务器，正在重试", "Can't reach the server. Retrying")
        case .accessDenied, .unknownInvite, .trialUnavailable:
            isOfficial ? L("开通码不对，或者已经停用", "The code is wrong or no longer valid") : L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid")
        case .tooManyDevices: L("用这个码在线的设备太多了", "Too many devices are online with this code")
        case .incompatible: L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ")
        case .busy: L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon")
        case .closed: L("服务器本月流量已用完，下个月恢复", "The server is out of data until next month")
        case .expired: L("已到期，续上就能接着用", "Expired. Renew to keep using it")
        }
    }

    /// 流量用完时说清楚哪些还能用。
    static func explain(_ exhaustion: SyncRelayStatus.Exhaustion) -> String {
        switch exhaustion {
        case .day: L("今天的流量用完了，文字照常，图片和文件明天恢复", "Today's data is used up. Text still syncs; images and files resume tomorrow")
        case .month: L("本月的流量用完了，文字照常，图片和文件下个月恢复", "This month's data is used up. Text still syncs; images and files resume next month")
        case .server: L("服务器流量快用完了，暂时只传文字", "The server is almost out of data. Only text syncs for now")
        }
    }
}

/// 开通用的按钮和输入框。平时只有一两个按钮，点「输入开通码」才展开。
struct SyncMarketJoin: View {
    @ObservedObject var desk: SyncMarketDesk
    let relay: SyncRelayStatus
    /// 已经在用，这次是续费或者换码。
    var isRenewing = false

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            if desk.draft.choice == .none { choices } else { entry }
            if let error = desk.error {
                Text(error)
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.danger)
                    .fixedSize(horizontal: false, vertical: true)
                    .transition(.opacity)
            }
        }
        .disabled(desk.isAsking)
    }

    private var choices: some View {
        HStack(spacing: 8) {
            if relay.isPaused {
                askButton(L("重新开启", "Turn Back On"), action: desk.resume)
            } else if !relay.hasTried, !isRenewing {
                askButton(L("免费试用", "Free Trial"), action: desk.startTrial)
            }
            Button(L("输入开通码", "Enter Code")) { desk.edit(.official) }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: relay.hasTried && !relay.isPaused || isRenewing))
        }
    }

    private var entry: some View {
        VStack(alignment: .leading, spacing: 10) {
            SyncMarketFields(draft: $desk.draft, onSubmit: desk.save)
            HStack(spacing: 8) {
                if desk.draft.choice == .own {
                    SyncMarketLink(title: L("搭建方法", "How to Set It Up"), url: SyncMarket.Page.hosting)
                } else if let shop = SyncMarket.Page.shop {
                    SyncMarketLink(title: L("去购买", "Buy a Code"), url: shop)
                }
                Spacer(minLength: 0)
                Button(L("取消", "Cancel"), action: desk.close)
                    .buttonStyle(CapsuleActionButtonStyle())
                askButton(L("开通", "Activate"), action: desk.save)
                    .disabled(!desk.draft.isComplete)
            }
        }
    }

    /// 要等服务器回话的按钮。等的时候转圈，宽度不变。
    private func askButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .opacity(desk.isAsking ? 0 : 1)
                .overlay { if desk.isAsking { ProgressView().controlSize(.small) } }
        }
        .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
    }
}

// MARK: - 图标和三环

/// 早早集市的图标，外面的三环是今天的流量、本月的流量和期限各还剩多少。
struct SyncMarketRings: View {
    let gauges: [SyncMarket.Gauge]
    let isOfficial: Bool
    var tint: Color?
    var diameter: CGFloat = 60
    /// 正在连接：最外圈有一段在转。
    var isBusy = false

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.isPanelVisible) private var isPanelVisible
    @State private var isFilled = false

    private static let width: CGFloat = 4
    private static let step: CGFloat = 5.5

    var body: some View {
        let _ = theme.revision
        ZStack {
            Circle().fill(PanelDesign.settingsGroup)
            if gauges.isEmpty {
                Circle().strokeBorder(PanelDesign.textDim.opacity(0.35), lineWidth: Self.width)
            }
            ForEach(Array(gauges.enumerated()), id: \.element.id) { index, gauge in
                ring(gauge).padding(CGFloat(index) * Self.step)
                    .animation(reduceMotion ? nil : .spring(duration: 0.9, bounce: 0.15).delay(Double(index) * 0.12), value: isFilled)
                    .animation(reduceMotion ? nil : .smooth(duration: 0.6), value: gauge)
            }
            if isBusy {
                TimelineView(.animation(minimumInterval: 1 / 30, paused: !isPanelVisible || reduceMotion)) { context in
                    Circle().inset(by: Self.width / 2).trim(from: 0, to: 0.22)
                        .stroke(PanelDesign.accent, style: StrokeStyle(lineWidth: Self.width, lineCap: .round))
                        .rotationEffect(.degrees(context.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 1.1) / 1.1 * 360))
                }
            }
            Image(appSymbol: isOfficial ? "storefront" : "server.rack", pointSize: diameter * 0.24)
                .foregroundStyle(tint ?? PanelDesign.textPrimary)
        }
        .frame(width: diameter, height: diameter)
        .onAppear { isFilled = true }
        .accessibilityHidden(true)
    }

    private func ring(_ gauge: SyncMarket.Gauge) -> some View {
        let color = gauge.isLow ? PanelDesign.warning : gauge.color
        return ZStack {
            Circle().inset(by: Self.width / 2).stroke(color.opacity(0.2), lineWidth: Self.width)
            Circle().inset(by: Self.width / 2)
                .trim(from: 0, to: isFilled ? gauge.left : 0)
                .stroke(color, style: StrokeStyle(lineWidth: Self.width, lineCap: .round))
                .rotationEffect(.degrees(-90))
                .opacity(gauge.left > 0 ? 1 : 0)
        }
    }
}

/// 点开早早集市看到的小卡片：三环各是多少，续费和停用也在这里。
struct SyncMarketDetail: View {
    @ObservedObject var sync: SyncController
    @ObservedObject var desk: SyncMarketDesk
    let onLeave: () -> Void

    private var relay: SyncRelayStatus { sync.status.relay }
    private var isOfficial: Bool { SyncMarket.isOfficial(relay.address) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                Text(SyncMarket.name(of: relay))
                    .font(PanelDesign.bodyFont.weight(.semibold))
                    .foregroundStyle(PanelDesign.textPrimary)
                    .lineLimit(1)
                if relay.plan?.isTrial == true {
                    Text(L("试用中", "Trial"))
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.textMuted)
                }
                Spacer(minLength: 0)
            }
            if let note {
                Text(note)
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            VStack(spacing: 8) {
                ForEach(SyncMarket.gauges(of: relay)) { gauge in
                    HStack(spacing: 8) {
                        Circle().fill(gauge.isLow ? PanelDesign.warning : gauge.color).frame(width: 8, height: 8)
                        Text(gauge.title).foregroundStyle(PanelDesign.textSecondary)
                        Spacer(minLength: 8)
                        Text(gauge.text).foregroundStyle(PanelDesign.textPrimary).monospacedDigit().contentTransition(.numericText())
                    }
                    .font(PanelDesign.bodyFont)
                    .accessibilityElement(children: .combine)
                }
            }
            if desk.draft.choice != .none || desk.error != nil {
                SyncMarketJoin(desk: desk, relay: relay, isRenewing: true)
            } else {
                HStack(spacing: 8) {
                    Button(L("停用", "Turn Off"), action: onLeave)
                        .buttonStyle(.plain)
                        .font(PanelDesign.labelFont)
                        .foregroundStyle(PanelDesign.textMuted)
                    Spacer(minLength: 8)
                    if let change {
                        Button(change) { desk.edit(isOfficial ? .official : .own) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: isOfficial))
                    }
                }
            }
        }
        .padding(16)
        .frame(width: 272)
        .syncPopover()
    }

    /// 一切正常时什么也不说。
    private var note: String? {
        if case let .failed(problem) = relay.state { return SyncMarket.explain(problem, isOfficial: isOfficial) }
        if let exhaustion = relay.exhaustion { return SyncMarket.explain(exhaustion) }
        return isOfficial ? nil : relay.address.replacingOccurrences(of: "https://", with: "")
    }

    private var change: String? {
        guard isOfficial else { return L("更改…", "Change…") }
        if let plan = relay.plan { return plan.isTrial ? L("开通", "Get a Plan") : L("续费", "Renew") }
        if case .failed = relay.state { return L("输入开通码", "Enter Code") }
        return nil
    }
}

extension View {
    /// 设备和集市点开后的小卡片。往外多铺一圈，箭头也是同样的底色。
    /// 深色主题里阴影看不清，底色提亮一级，和后面的卡片分开。
    func syncPopover() -> some View {
        background {
            ZStack {
                PanelDesign.bgElevated
                if PanelDesign.isDark { PanelDesign.bgHighlight }
            }
            .padding(-40)
        }
        .appColorScheme()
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
