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
    /// 刚开通或者续上，那张票还没有打印给用户看过。
    @Published var hasNewTicket = false
    /// 从早早集市换到自己的服务器之前，由页面先问一声。
    var confirmSwitch: ((@escaping () -> Void) -> Void)?

    private var sync: SyncController { .shared }
    private var status: SyncRelayStatus { sync.status.relay }

    func edit(_ choice: SyncMarketDraft.Choice) {
        let current: SyncMarketDraft.Choice = status.address.isEmpty ? .none : SyncMarket.isOfficial(status.address) ? .official : .own
        let settings = current == choice ? sync.relaySettings : nil
        // 刚复制了一个卡号就直接用它。复制的是现在这张的话，是要发给朋友。
        let copied = SyncMarket.copiedCode.flatMap { $0 == settings?.code ? nil : $0 }
        draft = SyncMarketDraft(
            choice: choice, address: choice == .own ? settings?.address ?? "" : "",
            code: (choice == .official ? copied : settings?.code) ?? "", purpose: choice == .official && current == .official ? purpose : nil
        )
        error = nil
    }

    /// 位置满了的，多半是要另买一张自己用。
    private var purpose: SyncMarketDraft.Purpose? {
        guard status.plan?.isTrial == false, status.state != .failed(.accessDenied) else { return nil }
        return status.state == .failed(.tooManyDevices) ? .replace : .renew
    }

    func close() { (draft, error) = (SyncMarketDraft(choice: .none), nil) }

    func save() {
        guard draft.isComplete else { return }
        guard let chosen = draft.settings else {
            error = SyncMarketDraft.invalidAddress
            return
        }
        let isRenewal = draft.purpose == .renew, printsTicket = draft.choice == .official
        let start = { [self] in
            ask(printsTicket: printsTicket) { [sync] in await sync.useRelay(address: chosen.address, code: chosen.code, isRenewal: isRenewal) }
        }
        if draft.choice == .own, SyncMarket.isOfficial(status.address), let confirmSwitch { confirmSwitch(start) } else { start() }
    }

    func startTrial() { ask(printsTicket: true) { [sync] in await sync.startTrial() } }

    func resume() { ask { [sync] in await sync.resumeRelay() } }

    private func ask(printsTicket: Bool = false, _ question: @escaping () async -> SyncRelayStatus.Problem?) {
        guard !isAsking else { return }
        (isAsking, error) = (true, nil)
        Task {
            let problem = await question()
            isAsking = false
            if let problem {
                error = refusal(problem)
            } else {
                hasNewTicket = printsTicket
                // 小卡片还停在填卡号那一页时，先把旧票收起来。
                if printsTicket { try? await Task.sleep(for: .milliseconds(30)) }
                close()
            }
        }
    }

    private func refusal(_ problem: SyncRelayStatus.Problem) -> String {
        switch problem {
        case .unreachable: L("连不上服务器，请检查网络，再试一次", "Can't reach the server. Check your network and try again")
        case .busy: L("服务器繁忙，请稍后再试", "The server is busy. Try again later")
        case .expired: L("这张卡已经到期了", "This pass has expired")
        case .trialUnavailable: L("现在不能试用，请过几天再试，或者用上网卡", "Trials aren't available right now. Try again in a few days, or use a pass")
        case .trialsFull: L("免费试用的名额满了，请过几天再来，或者用上网卡", "All free trial spots are taken. Try again in a few days, or use a pass")
        default: SyncMarket.explain(problem, isOfficial: draft.choice != .own)
        }
    }
}

extension SyncMarket {
    /// 现在有什么不对，一句话说完。一切正常时是 nil。
    static func trouble(of relay: SyncRelayStatus) -> String? {
        let isTrial = relay.plan?.isTrial == true
        if case let .failed(problem) = relay.state { return explain(problem, isOfficial: isOfficial(relay.address), isTrial: isTrial) }
        return relay.state == .online ? relay.exhaustion.map { explain($0, isTrial: isTrial) } : nil
    }

    /// 要换一张卡或者续费才能接着用。
    static func needsPass(_ relay: SyncRelayStatus) -> Bool {
        switch relay.state {
        case .failed(.accessDenied), .failed(.expired), .failed(.tooManyDevices): true
        case .failed(.closed): relay.plan?.isTrial == true
        default: false
        }
    }

    /// 要用户自己处理的问题，一句话说完。
    static func explain(_ problem: SyncRelayStatus.Problem, isOfficial: Bool, isTrial: Bool = false) -> String {
        switch problem {
        case .unreachable: L("连不上服务器，正在重试", "Can't reach the server. Retrying")
        case .accessDenied, .unknownInvite, .trialUnavailable, .trialsFull:
            isOfficial ? L("卡号不对，或者已经停用", "The pass is wrong or no longer valid") : L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid")
        case .tooManyDevices:
            isOfficial ? L("这张卡的位置满了，有电脑下线就会自动连上", "This pass is full. It connects once another computer goes offline")
                : L("服务器上的位置满了，有电脑下线就会自动连上", "The server is full. It connects once another computer goes offline")
        case .incompatible: L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ")
        case .busy: L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon")
        case .closed:
            isTrial ? L("免费试用的流量这个月用完了，用上网卡马上就能恢复", "Free trials are out of data this month. A pass gets you back right away")
                : L("服务器本月流量已用完，下个月恢复", "The server is out of data until next month")
        case .expired: L("已到期，续上就能接着用", "Expired. Renew to keep using it")
        case .alreadyUsed: L("这张卡已经在用了，不能拿来续费", "This pass is already in use, so it can't renew another one")
        }
    }

    /// 流量用完时说清楚哪些还能用。
    static func explain(_ exhaustion: SyncRelayStatus.Exhaustion, isTrial: Bool = false) -> String {
        switch exhaustion {
        case .day: L("今天的流量用完了，文字照常，图片和文件明天恢复", "Today's data is used up. Text still syncs; images and files resume tomorrow")
        case .month: L("本月的流量用完了，文字照常，图片和文件下个月恢复", "This month's data is used up. Text still syncs; images and files resume next month")
        case .server:
            isTrial ? L("免费试用的流量快用完了，暂时只传文字", "Free trials are almost out of data. Only text syncs for now")
                : L("服务器流量快用完了，暂时只传文字", "The server is almost out of data. Only text syncs for now")
        }
    }
}

/// 开通用的按钮和输入框。平时只有一两个按钮，点「我有上网卡」才展开。
struct SyncMarketJoin: View {
    @ObservedObject var desk: SyncMarketDesk
    let relay: SyncRelayStatus
    /// 已经在用，这次是续费或者换码。
    var isRenewing = false
    /// 别处正在填自己的服务器时，这里不跟着变，免得同一份表单出现两次。
    var takesOwnServer = true

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            if desk.draft.choice == .none || desk.draft.choice == .own && !takesOwnServer { choices } else { entry }
            if let error = desk.error, desk.draft.choice != .own || takesOwnServer {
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
            Button(isRenewing ? L("输入卡号", "Enter Pass") : L("我有上网卡", "I Have a Pass")) { desk.edit(.official) }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: relay.hasTried && !relay.isPaused || isRenewing))
        }
    }

    private var entry: some View {
        VStack(alignment: .leading, spacing: 10) {
            SyncMarketPurposePicker(draft: $desk.draft)
            SyncMarketFields(draft: $desk.draft, onSubmit: desk.save)
            if desk.draft.choice == .official {
                Text(desk.draft.promise(replacing: relay.plan))
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                if desk.draft.choice == .own {
                    SyncMarketLink(title: L("搭建方法", "How to Set It Up"), url: SyncMarket.Page.hosting)
                } else if let shop = SyncMarket.Page.shop {
                    SyncMarketLink(title: L("买上网卡", "Buy a Pass"), url: shop)
                }
                Spacer(minLength: 0)
                Button(L("取消", "Cancel"), action: desk.close)
                    .buttonStyle(CapsuleActionButtonStyle())
                askButton(action, action: desk.save)
                    .disabled(!desk.draft.isComplete)
            }
        }
    }

    private var action: String {
        guard desk.draft.choice == .own, !relay.address.isEmpty else { return L("开通", "Activate") }
        return SyncMarket.isOfficial(relay.address) ? L("切换", "Switch") : L("保存", "Save")
    }

    private func askButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { SyncAskLabel(title: title, isAsking: desk.isAsking) }
            .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
    }
}

/// 要等服务器回话的按钮上的字。等的时候转圈，宽度不变。
private struct SyncAskLabel: View {
    let title: String
    let isAsking: Bool

    var body: some View {
        Text(title)
            .opacity(isAsking ? 0 : 1)
            .overlay { if isAsking { ProgressView().controlSize(.small) } }
    }
}

// MARK: - 上网卡

/// 点开早早集市看到的小卡片：谁在用这张卡、流量和期限各剩多少，续费和停用也在这里。
///
/// 填卡号时在原地换成另一页，卡片的大小不变：弹出以后再变高，上下会被裁掉。
struct SyncMarketDetail: View {
    @ObservedObject var sync: SyncController
    @ObservedObject var desk: SyncMarketDesk
    let onLeave: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var didCopy = false
    /// 票走出来了多少。新开通的从 0 开始。
    @State private var printed: Double

    init(sync: SyncController, desk: SyncMarketDesk, onLeave: @escaping () -> Void) {
        (self.sync, self.desk, self.onLeave) = (sync, desk, onLeave)
        _printed = State(initialValue: desk.hasNewTicket ? 0 : 1)
    }

    private static let width: CGFloat = 280
    private static let padding: CGFloat = 16

    private var relay: SyncRelayStatus { sync.status.relay }
    private var isOfficial: Bool { SyncMarket.isOfficial(relay.address) }
    /// 买来的才能分给别人。
    private var isShareable: Bool { isOfficial && relay.state == .online && relay.plan?.isTrial != true }
    private var isEditing: Bool { desk.draft.choice != .none }

    var body: some View {
        ZStack(alignment: .topLeading) {
            overview
                .opacity(isEditing ? 0 : 1)
                .offset(x: isEditing && !reduceMotion ? -24 : 0)
                .allowsHitTesting(!isEditing)
                .accessibilityHidden(isEditing)
            if isEditing {
                entry($desk.draft, note: desk.error ?? (isOfficial ? desk.draft.promise(replacing: relay.plan) : nil), isError: desk.error != nil)
                    .transition(reduceMotion ? .opacity : .offset(x: 24).combined(with: .opacity))
            }
            // 弹出以后高度就定了，先按填卡号那一页留好位置，说明留两行。
            entry(.constant(.init(choice: isOfficial ? .official : .own, purpose: isOfficial ? .renew : nil)), note: "\n").hidden()
        }
        .animation(reduceMotion ? nil : .smooth(duration: 0.22), value: isEditing)
        // 在这里续的费：先把旧的收起来，换回来时打一张新的。
        .onChange(of: desk.hasNewTicket) { _, isNew in if isNew { printed = 0 } }
        .padding(Self.padding)
        .frame(width: Self.width)
        .fixedSize(horizontal: false, vertical: true)
        .syncPopover()
    }

    // MARK: 平时

    private var overview: some View {
        VStack(alignment: .leading, spacing: 12) {
            ticket
            if let seats = SyncMarket.seats(of: relay) { count(of: seats) }
            Spacer(minLength: 0)
            HStack(spacing: 8) {
                button(L("停用", "Turn Off"), isAlone: change == nil, action: onLeave)
                if let change { button(change) { desk.edit(isOfficial ? .official : .own) } }
            }
        }
    }

    /// 刚开通或者续上的，从出票口里打出来；平时就挂在那里。
    private dynamic var ticket: ViewPart<some View> {
        ViewPart {
            let seats = SyncMarket.seats(of: relay).flatMap { $0.fitsInRow ? $0 : nil }
            VStack(spacing: 0) {
                Capsule()
                    .fill(SyncTicket.slot)
                    .overlay { Capsule().strokeBorder(PanelDesign.textMuted.opacity(PanelDesign.isDark ? 0.45 : 0), lineWidth: 1) }
                    .frame(height: 8)
                    .accessibilityHidden(true)
                VStack(spacing: 0) {
                    ticketFace
                        .background(SyncTicket.Piece(notches: seats == nil ? [] : [.bottomLeading, .bottomTrailing], teeth: seats == nil ? 22 : 0).fill(SyncTicket.paper))
                    if let seats { stubs(of: seats) }
                }
                .compositingGroup()
                .shadow(color: .black.opacity(0.18), radius: 4, y: 2)
                .padding(.horizontal, 6)
                .modifier(SyncTicket.Feed(time: printed))
                .opacity(reduceMotion ? printed : 1)
                // 只裁掉出票口以上的，影子和撕起来的那条要露在外面。
                .mask(alignment: .top) { Rectangle().padding(.horizontal, -20).padding(.bottom, -20) }
                .padding(.top, -4)
            }
            .onChange(of: isTicketReady, initial: true) { _, isReady in if isReady { printTicket() } }
        }
    }

    private var ticketFace: some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 8) {
                    Text(isOfficial ? L("\(SyncMarket.officialName)上网卡", "\(SyncMarket.officialName) Net Pass") : SyncMarket.name(of: relay))
                        .font(.system(size: 15, weight: .bold))
                    Spacer(minLength: 0)
                    if relay.plan?.isTrial == true { caption(L("试用", "Trial"), color: SyncTicket.faded) }
                }
                .lineLimit(1)
                if let note { caption(note, color: SyncTicket.faded) }
            }
            let gauges = SyncMarket.gauges(of: relay)
            if !gauges.isEmpty {
                SyncTicket.Cut()
                HStack(alignment: .top, spacing: 8) { ForEach(gauges) { figure($0) } }
            }
        }
        .foregroundStyle(SyncTicket.ink)
        .padding(.horizontal, 12)
        .padding(.top, 14)
        .padding(.bottom, 12)
    }

    /// 上面小字说是什么，下面大字是还剩多少。
    private func figure(_ gauge: SyncMarket.Gauge) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            caption(gauge.title, color: SyncTicket.faded)
            Text(gauge.text)
                .font(.system(size: 15, weight: .semibold))
                .monospacedDigit()
                .foregroundStyle(gauge.isLow ? SyncTicket.warning : SyncTicket.ink)
                .contentTransition(.numericText())
        }
        .lineLimit(1)
        .minimumScaleFactor(0.7)
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }

    private var isTicketReady: Bool { desk.hasNewTicket && !isEditing && relay.state != .connecting }

    private func printTicket() {
        desk.hasNewTicket = false
        guard printed == 0 else { return }
        // 等小卡片弹好，或者从填卡号那一页换回来，再开始走纸。
        let feed: Animation = reduceMotion ? .easeOut(duration: 0.2) : .linear(duration: SyncTicket.Feed.duration)
        withAnimation(feed.delay(0.3)) { printed = 1 }
    }

    // MARK: 填卡号

    private func entry(_ draft: Binding<SyncMarketDraft>, note: String?, isError: Bool = false) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                if draft.wrappedValue.purpose != nil {
                    SyncMarketPurposePicker(draft: draft)
                } else {
                    title(isOfficial ? change ?? L("输入卡号", "Enter Pass") : L("更改服务器", "Change Server"))
                }
                Spacer(minLength: 0)
                if !isOfficial {
                    link(L("搭建方法", "How to Set It Up")) { NSWorkspace.shared.open(SyncMarket.Page.hosting) }
                } else if let shop = SyncMarket.Page.shop {
                    link(L("买上网卡", "Buy a Pass")) { NSWorkspace.shared.open(shop) }
                }
            }
            SyncMarketFields(draft: draft, isStacked: true, onSubmit: desk.save)
            if let note { caption(note, color: isError ? PanelDesign.danger : PanelDesign.textMuted) }
            Spacer(minLength: 0)
            HStack(spacing: 8) {
                button(L("取消", "Cancel"), action: desk.close)
                button(isOfficial ? L("开通", "Activate") : L("保存", "Save"), isProminent: true, action: desk.save)
                    .disabled(!draft.wrappedValue.isComplete)
            }
        }
        .disabled(desk.isAsking)
    }

    // MARK: 零件

    private func title(_ text: String) -> some View {
        Text(text).font(PanelDesign.bodyFont.weight(.semibold)).foregroundStyle(PanelDesign.textPrimary).lineLimit(1)
    }

    private func caption(_ text: String, color: Color = PanelDesign.textMuted) -> some View {
        Text(text).font(PanelDesign.captionFont).foregroundStyle(color).fixedSize(horizontal: false, vertical: true)
    }

    private func link(_ text: String, action: @escaping () -> Void) -> some View {
        Button(text, action: action)
            .buttonStyle(.plain)
            .font(PanelDesign.labelFont)
            .foregroundStyle(PanelDesign.accent)
    }

    /// 底下的按钮一样宽，占满一行。
    private func button(_ text: String, isAlone: Bool = false, isProminent: Bool = false, action: @escaping () -> Void) -> some View {
        let row = Self.width - Self.padding * 2
        return Button(action: action) {
            SyncAskLabel(title: text, isAsking: isProminent && desk.isAsking)
                .frame(width: isAlone ? row - 24 : (row - 8) / 2 - 24)
        }
        .buttonStyle(CapsuleActionButtonStyle(isProminent: isProminent))
    }

    /// 一条撕条是一个位子：自己的电脑、朋友的、空着的。
    private func stubs(of seats: SyncMarket.Seats) -> some View {
        HStack(spacing: 0) {
            ForEach(0..<seats.limit, id: \.self) { index in
                let isTorn = didCopy && index == seats.used
                VStack(spacing: 6) {
                    Text(L("\(index + 1) 号机", "Seat \(index + 1)"))
                        .font(PanelDesign.captionFont.weight(.medium))
                        .foregroundStyle(index < seats.used ? SyncTicket.ink : SyncTicket.faded)
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                    seat(index, of: seats).transition(.scale(scale: 0.6).combined(with: .opacity))
                }
                .padding(.top, 9)
                .padding(.bottom, 13)
                .frame(maxWidth: .infinity)
                .background {
                    SyncTicket.Piece(notches: Set([index == 0 ? .topLeading : nil, index == seats.limit - 1 ? .topTrailing : nil].compactMap(\.self)), teeth: seats.limit > 4 ? 4 : 6)
                        .fill(SyncTicket.paper)
                }
                .overlay(alignment: .leading) { if index > 0 { SyncTicket.Cut(isVertical: true).padding(.bottom, 5) } }
                // 把卡号给朋友，就像撕下一条给他。
                .rotationEffect(.degrees(isTorn && !reduceMotion ? 6 : 0), anchor: .top)
                .offset(x: isTorn && !reduceMotion ? 2 : 0, y: isTorn && !reduceMotion ? 6 : 0)
                .animation(.spring(duration: 0.35, bounce: 0.25), value: isTorn)
            }
        }
        .overlay(alignment: .top) { SyncTicket.Cut().padding(.horizontal, 6) }
        .animation(reduceMotion ? nil : .spring(duration: 0.4, bounce: 0.35), value: seats)
    }

    private func count(of seats: SyncMarket.Seats) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(seats.text).foregroundStyle(PanelDesign.textPrimary).monospacedDigit()
            if seats.others > 0, !seats.mine.isEmpty {
                Text(L("\(seats.others) 台是别人的", "\(seats.others) not yours")).foregroundStyle(PanelDesign.textMuted)
            }
            Spacer(minLength: 0)
            if isShareable {
                link(didCopy ? L("已复制", "Copied") : L("复制卡号", "Copy Pass"), action: copy)
                    .help(L("发给朋友就能一起用，互相看不到内容", "Send it to a friend to share. You can't see each other's content"))
            }
        }
        .font(PanelDesign.bodyFont)
        .lineLimit(1)
    }

    @ViewBuilder
    private func seat(_ index: Int, of seats: SyncMarket.Seats) -> some View {
        let side: CGFloat = 30
        if index < seats.mine.count {
            let device = sync.status.devices.first { $0.id == seats.mine[index] }
            SyncDeviceTile(
                platform: device?.platform ?? .mac, color: ClipboardGroupColors.color(device?.color ?? sync.status.deviceColor), light: .on, size: side
            )
            .help(device?.name ?? sync.status.deviceName)
        } else if index < seats.used {
            RoundedRectangle(cornerRadius: side * 0.29, style: .continuous)
                .fill(SyncTicket.ink.opacity(0.1))
                .frame(width: side, height: side)
                .overlay { Image(appSymbol: "person.fill", pointSize: 13).foregroundStyle(SyncTicket.faded) }
                .help(L("别人的电脑", "Someone else's computer"))
        } else {
            Image(appSymbol: "desktopcomputer", pointSize: 15)
                .foregroundStyle(SyncTicket.faded.opacity(0.45))
                .frame(width: side, height: side)
                .help(L("空着", "Free"))
        }
    }

    private func copy() {
        guard let code = sync.relaySettings?.code, ClipboardCoordinator.shared.writeSecret(code) else { return }
        didCopy = true
        Task {
            try? await Task.sleep(for: .seconds(1.5))
            didCopy = false
        }
    }

    /// 一切正常时什么也不说。
    private var note: String? {
        if let trouble = SyncMarket.trouble(of: relay) { return trouble }
        return isOfficial ? nil : relay.address.replacingOccurrences(of: "https://", with: "")
    }

    private var change: String? {
        guard isOfficial else { return L("更改…", "Change…") }
        if let plan = relay.plan { return plan.isTrial ? L("用上网卡", "Use a Pass") : L("续费", "Renew") }
        if case .failed = relay.state { return L("输入卡号", "Enter Pass") }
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
        .background(PopoverAppearance())
        .appColorScheme()
    }
}

/// 系统给弹出框用的是配透光背景的外观，换了底色以后，输入框里的提示字会淡得看不见。换回和面板一样的。
private struct PopoverAppearance: NSViewRepresentable {
    final class Probe: NSView {
        override func viewDidMoveToWindow() { window?.contentView?.appearance = PanelTheme.nsAppearance }
    }

    func makeNSView(context _: Context) -> Probe { Probe() }
    func updateNSView(_ view: Probe, context _: Context) { view.viewDidMoveToWindow() }
}

/// 正在填的集市，加入同步时和设置里用的是同一份。
struct SyncMarketDraft: Equatable {
    enum Choice: Hashable { case none, official, own }
    /// 已经在用一张买来的卡，新填的这一张是给它续费，还是换掉它。
    enum Purpose: Hashable { case renew, replace }

    var choice: Choice
    var address = ""
    var code = ""
    /// 用的是试用，或者还没有开通时不用问。
    var purpose: Purpose?

    var isComplete: Bool {
        func isFilled(_ text: String) -> Bool { !text.trimmingCharacters(in: .whitespaces).isEmpty }
        return choice == .official ? isFilled(code) : choice == .own && isFilled(address)
    }

    /// 地址不对时是空的。
    var settings: (address: String, code: String)? {
        let address = choice == .official ? SyncMarket.officialAddress : SyncRelayAddress(userInput: address)?.text
        return address.map { ($0, code.trimmingCharacters(in: .whitespacesAndNewlines)) }
    }

    /// 开通以后会怎么样。
    func promise(replacing plan: SyncRelayPlan?) -> String {
        switch purpose {
        case .renew: L("天数加到现在这张，一起用的人也能接着用", "Adds its days to the pass you all use")
        case .replace: L("自己的电脑都换成新卡，原来那张不变", "Moves your computers. The old pass stays")
        case nil:
            plan?.isTrial == true ? L("试用没用完的天数会接在后面", "Unused trial days are added on top")
                : L("一张卡 \(SyncMarket.officialSeats) 台电脑同时用，可以分给朋友", "One pass covers \(SyncMarket.officialSeats) computers. Share it with friends")
        }
    }

    static var invalidAddress: String {
        L("服务器地址不对，要以 https 开头。家里的服务器可以用 http。", "Invalid server address. Use an https address; http is only allowed on your own network.")
    }
}

/// 续费会把两张卡并成一张，以后分不开，所以要先问清楚。不用问的时候什么也没有。
struct SyncMarketPurposePicker: View {
    @Binding var draft: SyncMarketDraft

    var body: some View {
        if let purpose = draft.purpose {
            SettingsSegmentedPicker(
                selection: Binding { purpose } set: { draft.purpose = $0 },
                options: [.init(value: .renew, title: L("续费", "Renew")), .init(value: .replace, title: L("换一张", "Switch"))]
            )
        }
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
    /// 放在窄的地方，两个输入框上下排。
    var isStacked = false
    var onSubmit: () -> Void = {}

    var body: some View {
        let layout = isStacked ? AnyLayout(VStackLayout(spacing: 8)) : AnyLayout(HStackLayout(spacing: 8))
        layout {
            if draft.choice == .own {
                PanelTextField(placeholder: L("地址，例如 relay.example.com", "Address, e.g. relay.example.com"), text: $draft.address, onSubmit: onSubmit)
            }
            if draft.choice != .none {
                PanelTextField(
                    placeholder: draft.choice == .own ? L("邀请码", "Invite code") : L("上网卡卡号", "Net Pass"), text: $draft.code,
                    width: draft.choice == .own && !isStacked ? PanelDesign.slotStandardWidth : nil, isMonospaced: true, onSubmit: onSubmit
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
                note: L("“\(request.name)”上也是这个数字吗？不是你在操作的话，请拒绝。同意后，它会和你的全部电脑互相看到，新复制的内容自动同步。", "Does “\(request.name)” show the same number? If this isn't you, decline. Once allowed, it and all your computers can see each other, and new copies sync automatically.")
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
