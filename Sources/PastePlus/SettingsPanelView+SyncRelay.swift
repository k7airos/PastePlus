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
        // 刚复制了一个卡号就直接用它。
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
        case .expired: L("这张卡已经到期了", "This pass has expired")
        case .trialUnavailable: L("现在不能试用，请明天再试，或者用共享卡", "Trials aren't available right now. Try again tomorrow, or use a pass")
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
            isOfficial ? L("卡号不对，或者已经停用", "The pass is wrong or no longer valid") : L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid")
        case .tooManyDevices:
            isOfficial ? L("这张卡的位置满了，有电脑下线就会自动连上", "This pass is full. It connects once another computer goes offline")
                : L("服务器上的位置满了，有电脑下线就会自动连上", "The server is full. It connects once another computer goes offline")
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

/// 开通用的按钮和输入框。平时只有一两个按钮，点「我有共享卡」才展开。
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
            Button(isRenewing ? L("输入卡号", "Enter Pass") : L("我有共享卡", "I Have a Pass")) { desk.edit(.official) }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: relay.hasTried && !relay.isPaused || isRenewing))
        }
    }

    private var entry: some View {
        VStack(alignment: .leading, spacing: 10) {
            SyncMarketFields(draft: $desk.draft, onSubmit: desk.save)
            if desk.draft.choice == .official {
                Text(L("一张卡 \(SyncMarket.officialSeats) 台电脑同时用，可以分给朋友", "One pass covers \(SyncMarket.officialSeats) computers at a time. Share it with friends"))
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                if desk.draft.choice == .own {
                    SyncMarketLink(title: L("搭建方法", "How to Set It Up"), url: SyncMarket.Page.hosting)
                } else if let shop = SyncMarket.Page.shop {
                    SyncMarketLink(title: L("买共享卡", "Buy a Pass"), url: shop)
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

// MARK: - 共享卡

/// 早早集市的共享卡：水位是流量还剩多少，格子是几台电脑在用，右上角是还能用几天。
///
/// 光标移上去会跟着倾斜，内容经过时水面晃一下。
struct SyncPassCard: View {
    static let size = CGSize(width: 92, height: 60)

    let relay: SyncRelayStatus
    /// 自己的几台设备的颜色，和 `Seats.mine` 一一对应。
    let colors: [Color]
    let isEnabled: Bool
    var tint: Color?
    /// 每有一份内容经过就加一。
    var passes = 0

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.isPanelVisible) private var isPanelVisible
    @State private var isFilled = false
    @State private var stirred = Date.distantPast
    @State private var isStirring = false
    @State private var pointer: UnitPoint?

    private var isOfficial: Bool { SyncMarket.isOfficial(relay.address) }
    /// 正在连接时水面一直晃。
    private var isBusy: Bool { isEnabled && relay.state == .connecting }
    private var left: Double? { isEnabled ? SyncMarket.dataLeft(of: relay) : nil }
    private var time: SyncMarket.Gauge? { isEnabled ? SyncMarket.gauges(of: relay).first { $0.id == .time } : nil }

    var body: some View {
        let _ = theme.revision
        let shape = PanelChromeShape(role: .control, corner: 12)
        ZStack {
            shape.fill(PanelDesign.settingsGroup)
            water.clipShape(shape)
            VStack(alignment: .leading, spacing: 0) {
                HStack(spacing: 4) {
                    Image(appSymbol: isOfficial ? "storefront" : "server.rack", pointSize: 13)
                        .foregroundStyle(tint ?? PanelDesign.textPrimary)
                    Spacer(minLength: 0)
                    if let time {
                        Text(time.text)
                            .font(.system(size: 10, weight: .semibold))
                            .monospacedDigit()
                            .foregroundStyle(time.isLow ? PanelDesign.warning : PanelDesign.textSecondary)
                            .lineLimit(1)
                            .minimumScaleFactor(0.7)
                            .contentTransition(.numericText())
                    }
                }
                Spacer(minLength: 0)
                seats
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 9)
            if let pointer, !reduceMotion {
                RadialGradient(colors: [.white.opacity(PanelDesign.isDark ? 0.16 : 0.5), .clear], center: pointer, startRadius: 0, endRadius: 56)
                    .clipShape(shape)
                    .allowsHitTesting(false)
            }
            shape.strokeBorder(isLow ? PanelDesign.warning.opacity(0.7) : PanelDesign.textSecondary.opacity(pointer == nil ? 0.28 : 0.5), lineWidth: 1)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .rotation3DEffect(.degrees(tilt.width), axis: (0, 1, 0), perspective: 0.6)
        .rotation3DEffect(.degrees(tilt.height), axis: (1, 0, 0), perspective: 0.6)
        .animation(reduceMotion ? nil : .spring(duration: 0.35, bounce: 0.35), value: pointer)
        .onContinuousHover { phase in
            guard case let .active(place) = phase else { return pointer = nil }
            if pointer == nil { stir() }
            pointer = UnitPoint(x: place.x / Self.size.width, y: place.y / Self.size.height)
        }
        .onAppear {
            isFilled = true
            stir()
        }
        .onChange(of: passes) { stir() }
        .accessibilityHidden(true)
    }

    private var isLow: Bool { (left ?? 1) <= 0.1 }

    /// 朝着光标的方向倾斜。
    private var tilt: CGSize {
        guard let pointer, !reduceMotion else { return .zero }
        return CGSize(width: (pointer.x - 0.5) * 18, height: (0.5 - pointer.y) * 18)
    }

    @ViewBuilder
    private var seats: some View {
        if let seats = SyncMarket.seats(of: relay) {
            if seats.fitsOnCard {
                HStack(spacing: 4) {
                    ForEach(0..<seats.limit, id: \.self) { index in
                        let seat = PanelChromeShape(role: .control, corner: 3)
                        ZStack {
                            seat.strokeBorder(PanelDesign.textSecondary.opacity(0.55), lineWidth: 1)
                            if isEnabled, index < seats.used {
                                seat.fill(index < colors.count ? colors[index] : PanelDesign.textSecondary)
                                    .transition(reduceMotion ? .opacity : .scale(scale: 0.2).combined(with: .opacity))
                            }
                        }
                        .frame(maxWidth: 15)
                        .frame(height: 10)
                    }
                }
                .animation(reduceMotion ? nil : .spring(duration: 0.4, bounce: 0.4), value: seats)
            } else {
                Text(verbatim: "\(seats.used)/\(seats.limit)")
                    .font(.system(size: 11, weight: .semibold))
                    .monospacedDigit()
                    .foregroundStyle(PanelDesign.textPrimary)
            }
        }
    }

    @ViewBuilder
    private var water: some View {
        if left != nil || isBusy {
            let color = isLow ? PanelDesign.warning : PanelDesign.accent
            // 满的时候也留出一点，看得见水面。
            let level = isFilled ? 0.06 + (left ?? 0.3) * 0.86 : 0
            TimelineView(.animation(minimumInterval: 1 / 30, paused: !(isStirring || isBusy) || !isPanelVisible || reduceMotion)) { context in
                let age = context.date.timeIntervalSince(stirred)
                let swell = reduceMotion ? 1 : isBusy ? 2.4 : 1.2 + 3 * exp(-1.6 * max(0, age))
                let phase = context.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 1000) * 5
                ZStack {
                    SyncWater(level: level, phase: phase * 0.8 + 2, swell: swell).fill(color.opacity(0.16))
                    SyncWater(level: level, phase: phase, swell: swell).fill(color.opacity(0.24))
                }
                .animation(reduceMotion ? nil : .spring(duration: 0.9, bounce: 0.2), value: level)
            }
        }
    }

    private func stir() {
        guard !reduceMotion else { return }
        stirred = Date()
        isStirring = true
        Task {
            try? await Task.sleep(for: .seconds(2.6))
            if Date().timeIntervalSince(stirred) >= 2.5 { isStirring = false }
        }
    }
}

private struct SyncWater: Shape {
    /// 占几成高。
    var level: Double
    let phase: Double
    let swell: Double

    var animatableData: Double {
        get { level }
        set { level = newValue }
    }

    func path(in rect: CGRect) -> Path {
        Path { path in
            let top = rect.maxY - rect.height * level
            path.move(to: CGPoint(x: rect.minX, y: rect.maxY))
            for step in 0...24 {
                let progress = Double(step) / 24
                path.addLine(to: CGPoint(x: rect.minX + rect.width * progress, y: top + sin(progress * 2 * .pi * 1.2 + phase) * swell))
            }
            path.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY))
            path.closeSubpath()
        }
    }
}

/// 点开早早集市看到的小卡片：谁在用这张卡、流量和期限各剩多少，续费和停用也在这里。
struct SyncMarketDetail: View {
    @ObservedObject var sync: SyncController
    @ObservedObject var desk: SyncMarketDesk
    let onLeave: () -> Void

    @State private var didCopy = false

    private var relay: SyncRelayStatus { sync.status.relay }
    private var isOfficial: Bool { SyncMarket.isOfficial(relay.address) }
    /// 买来的才能分给别人。
    private var isShareable: Bool { isOfficial && relay.state == .online && relay.plan?.isTrial != true }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 8) {
                    Text(isShareable ? L("\(SyncMarket.officialName)共享卡", "\(SyncMarket.officialName) Shared Pass") : SyncMarket.name(of: relay))
                        .font(PanelDesign.bodyFont.weight(.semibold))
                        .foregroundStyle(PanelDesign.textPrimary)
                        .lineLimit(1)
                    Spacer(minLength: 0)
                    if relay.plan?.isTrial == true {
                        Text(L("试用中", "Trial"))
                            .font(PanelDesign.captionFont)
                            .foregroundStyle(PanelDesign.textMuted)
                    }
                }
                if let note {
                    Text(note)
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.textMuted)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            if let seats = SyncMarket.seats(of: relay) { row(of: seats) }
            VStack(spacing: 10) {
                ForEach(SyncMarket.gauges(of: relay)) { gauge in
                    VStack(spacing: 5) {
                        HStack(spacing: 8) {
                            Text(gauge.title).foregroundStyle(PanelDesign.textSecondary)
                            Spacer(minLength: 8)
                            Text(gauge.text)
                                .foregroundStyle(gauge.isLow ? PanelDesign.warning : PanelDesign.textPrimary)
                                .monospacedDigit()
                                .contentTransition(.numericText())
                        }
                        .font(PanelDesign.bodyFont)
                        if gauge.id != .time { bar(gauge) }
                    }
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
                    if isShareable {
                        Button(didCopy ? L("已复制", "Copied") : L("复制卡号", "Copy Pass"), action: copy)
                            .buttonStyle(CapsuleActionButtonStyle())
                    }
                    if let change {
                        Button(change) { desk.edit(isOfficial ? .official : .own) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: isOfficial))
                    }
                }
            }
        }
        .padding(16)
        .frame(width: 280)
        .syncPopover()
    }

    /// 每个位置一格：自己的电脑、朋友的、空着的。
    private func row(of seats: SyncMarket.Seats) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            if seats.fitsOnCard {
                HStack(spacing: 8) {
                    ForEach(0..<seats.limit, id: \.self) { index in
                        seat(index, of: seats).transition(.scale.combined(with: .opacity))
                    }
                }
                .animation(.spring(duration: 0.4, bounce: 0.35), value: seats)
            }
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text(seats.text).foregroundStyle(PanelDesign.textPrimary).monospacedDigit()
                if seats.others > 0, !seats.mine.isEmpty {
                    Text(L("其中 \(seats.others) 台是别人的", "\(seats.others) not yours")).foregroundStyle(PanelDesign.textMuted)
                }
            }
            .font(PanelDesign.bodyFont)
            if isShareable {
                Text(seats.isFull ? L("位置满了，有电脑下线才能再加", "All spots are taken until a computer goes offline")
                    : L("可以分给朋友，各用各的，互相看不到", "Share it with friends. You can't see each other's content"))
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .accessibilityElement(children: .combine)
    }

    @ViewBuilder
    private func seat(_ index: Int, of seats: SyncMarket.Seats) -> some View {
        let side: CGFloat = 32
        if index < seats.mine.count {
            let device = sync.status.devices.first { $0.id == seats.mine[index] }
            SyncDeviceTile(
                platform: device?.platform ?? .mac, color: ClipboardGroupColors.color(device?.color ?? sync.status.deviceColor), light: .on, size: side
            )
            .help(device?.name ?? sync.status.deviceName)
        } else if index < seats.used {
            PanelChromeShape(role: .control, corner: side * 0.29)
                .fill(PanelDesign.textMuted.opacity(0.18))
                .frame(width: side, height: side)
                .overlay { Image(appSymbol: "person.fill", pointSize: 13).foregroundStyle(PanelDesign.textSecondary) }
                .help(L("别人的电脑", "Someone else's computer"))
        } else {
            PanelChromeShape(role: .control, corner: side * 0.29)
                .strokeBorder(PanelDesign.textDim.opacity(0.6), style: StrokeStyle(lineWidth: 1.2, dash: [4, 4]))
                .frame(width: side, height: side)
                .help(L("空着", "Free"))
        }
    }

    private func bar(_ gauge: SyncMarket.Gauge) -> some View {
        Capsule().fill(PanelDesign.textDim.opacity(0.25))
            .overlay {
                GeometryReader { proxy in
                    Capsule().fill(gauge.isLow ? PanelDesign.warning : PanelDesign.accent)
                        .frame(width: max(gauge.left > 0 ? 4 : 0, proxy.size.width * gauge.left))
                }
            }
            .frame(height: 4)
            .animation(.smooth(duration: 0.6), value: gauge.left)
            .accessibilityHidden(true)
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
        if case let .failed(problem) = relay.state { return SyncMarket.explain(problem, isOfficial: isOfficial) }
        if let exhaustion = relay.exhaustion { return SyncMarket.explain(exhaustion) }
        return isOfficial ? nil : relay.address.replacingOccurrences(of: "https://", with: "")
    }

    private var change: String? {
        guard isOfficial else { return L("更改…", "Change…") }
        if let plan = relay.plan { return plan.isTrial ? L("用共享卡", "Use a Pass") : L("续费", "Renew") }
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
                    placeholder: draft.choice == .own ? L("邀请码", "Invite code") : L("共享卡卡号", "Shared Pass"), text: $draft.code,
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
