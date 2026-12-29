import PastePlusCore
import PastePlusSync
import SwiftUI

/// 一份内容正在两台设备之间走，画成沿着连线移动的一个点。
struct SyncPulse {
    let deviceID: String
    let isOutgoing: Bool
}

/// 同步页的主画面：左边是这台电脑，右边是其他设备，中间的线就是它们之间的连接，经过早早集市的会穿过它。
struct SyncDeviceMap: View {
    @ObservedObject var sync: SyncController
    @ObservedObject var desk: SyncMarketDesk
    let isEnabled: Bool
    /// 正在改名字、换颜色的那台。
    let editedDevice: String?
    @Binding var draftName: String
    let onEdit: (_ id: String, _ name: String) -> Void
    /// 收起编辑的小卡片，名字随之改好。
    let onDone: () -> Void
    let onCancel: () -> Void
    let onRemove: (SyncDeviceStatus) -> Void
    /// 正在找另一台电脑。
    let isSearching: Bool
    /// 有电脑连不上、又还没有用早早集市时，在线上画出一个空位。
    let suggestsMarket: Bool
    @Binding var showsMarket: Bool
    let onSuggestion: () -> Void
    /// 没有时不显示「添加电脑」。
    let onAdd: (() -> Void)?
    let onLeaveMarket: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.isPanelVisible) private var isPanelVisible
    @State private var pulses: [Pulse] = []
    /// 连线画到了，或者有内容送到，数字就加一，图标随之荡开一圈。
    @State private var arrivals: [String: Int] = [:]

    /// 每有一份内容经过早早集市就加一，它随之跳一下。
    @State private var passes = 0

    private struct Pulse: Identifiable {
        let id = UUID()
        let content: SyncPulse
    }

    /// 还没有其他设备时，右边留一个空位。
    private static let vacancy = "vacancy"
    private static let stop = CGSize(width: SyncMarketStop.side, height: SyncMarketStop.side)

    private var status: SyncStatus { sync.status }

    var body: some View {
        HStack(alignment: isPaired ? .top : .center, spacing: isPaired || showsStop ? 96 : 72) {
            own.frame(width: 126)
            if isPaired { vacancy.transition(.opacity) } else { others }
        }
        .frame(maxWidth: .infinity)
        .padding(.leading, isPaired ? 16 : 8)
        .padding(.trailing, 16)
        .padding(.vertical, 20)

        .backgroundPreferenceValue(SyncTileBounds.self) { tiles in
            GeometryReader { proxy in lines(tiles.mapValues { proxy[$0] }, in: proxy.size) }
                .accessibilityHidden(true)
        }
        .overlayPreferenceValue(SyncTileBounds.self) { tiles in
            GeometryReader { proxy in
                if let place = place(tiles.mapValues { proxy[$0] }, in: proxy.size) {
                    stop
                        .position(x: place.midX, y: place.midY)
                        .animation(reduceMotion ? nil : .spring(duration: 0.55, bounce: 0.25), value: place)
                        .transition(arrival)
                }
            }
        }
        .animation(reduceMotion ? nil : .smooth(duration: 0.35), value: sync.nearby.map(\.id))
        .onReceive(sync.pulses) { pulse in
            guard isPanelVisible, !reduceMotion else { return }
            pulses.append(Pulse(content: pulse))
            guard status.devices.contains(where: { $0.id == pulse.deviceID && $0.connection == .relay }) else { return }
            Task {
                // 走到一半正好经过它。
                try? await Task.sleep(for: .milliseconds(320))
                passes += 1
            }
        }
        .onChange(of: isPanelVisible) { _, isVisible in
            if !isVisible { pulses = [] }
        }
    }

    /// 只有这台电脑：另一个空位和它左右对称。
    private var isPaired: Bool { status.devices.isEmpty && !(isSearching && !sync.nearby.isEmpty) }

    private var others: some View {
        VStack(alignment: .leading, spacing: 16) {
            ForEach(status.devices) { device in
                other(device).transition(.opacity)
            }
            if status.devices.isEmpty {
                ForEach(sync.nearby) { found($0).transition(arrival) }
            } else if let onAdd {
                add(onAdd)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var arrival: AnyTransition { reduceMotion ? .opacity : .scale(scale: 0.6).combined(with: .opacity) }

    // MARK: - 连线

    @ViewBuilder
    private func lines(_ tiles: [String: CGRect], in size: CGSize) -> some View {
        let stop = place(tiles, in: size)
        if let own = tiles[status.deviceID] {
            ForEach(status.devices) { device in
                if let tile = tiles[device.id] {
                    let isRelayed = goesThroughMarket(device)
                    let curve = SyncCurve(from: own, to: tile, through: isRelayed ? stop : nil)
                    SyncLinkLine(
                        curve: curve, width: size.width, state: isEnabled ? device.connection : .offline, isMoving: isPanelVisible && !reduceMotion,
                        colors: [color(status.deviceColor), color(device.color)]
                    ) { arrivals[device.id, default: 0] += 1 }
                        // 换了一条路，就从这台电脑重新画过去。
                        .id("\(device.id) \(isRelayed)")
                    ForEach(pulses.filter { $0.content.deviceID == device.id }) { pulse in
                        SyncPulseDot(
                            curve: curve, isOutgoing: pulse.content.isOutgoing, color: color(pulse.content.isOutgoing ? status.deviceColor : device.color)
                        ) { finish(pulse) }
                    }
                    if isEnabled, let symbol = Self.symbol(of: device.connection) {
                        SyncRouteBadge(symbol: symbol)
                            .position(curve.point(at: 0.5))
                            .transition(arrival)
                    }
                }
            }
            if status.devices.isEmpty {
                ForEach(isSearching && !sync.nearby.isEmpty ? sync.nearby.map(\.id) : [Self.vacancy], id: \.self) { id in
                    if let tile = tiles[id] {
                        SyncLinkLine(
                            curve: SyncCurve(from: own, to: tile, through: stop), width: size.width,
                            state: isWaiting ? .connecting : .offline, isMoving: isPanelVisible && !reduceMotion, colors: []
                        ) {}
                    }
                }
            }
        }
    }

    /// 不走服务器时，连线中间的小图标说明走的是哪种网络。
    private static func symbol(of connection: SyncDeviceStatus.Connection) -> String? {
        switch connection {
        case .lan: "wifi"
        case .tailscale: "point.3.connected.trianglepath.dotted"
        case .other: "link"
        case .relay, .connecting, .offline, .stopped: nil
        }
    }

    // MARK: - 早早集市

    private var showsStop: Bool { !status.relay.address.isEmpty || suggestsMarket }

    /// 有设备正经过它。
    private var isMarketInUse: Bool { status.devices.contains { $0.connection == .relay } }

    /// 没连上的也画成经过它，等着从这里连上；有直接连上的时候，才不去占它们的线。
    private func goesThroughMarket(_ device: SyncDeviceStatus) -> Bool {
        switch device.connection {
        case .relay: true
        case .lan, .tailscale, .other: false
        case .connecting, .offline, .stopped: suggestsMarket ? device.connection == .offline : showsStop && !isStopAside
        }
    }

    /// 都是直接连上的，用不着它，就退到一边，和「添加电脑」对齐。
    private var isStopAside: Bool {
        !suggestsMarket && !isMarketInUse && status.devices.contains { Self.symbol(of: $0.connection) != nil }
    }

    private func place(_ tiles: [String: CGRect], in size: CGSize) -> CGRect? {
        guard showsStop, let own = tiles[status.deviceID], let column = tiles.first(where: { $0.key != status.deviceID })?.value else { return nil }
        let users = status.devices.filter(goesThroughMarket).compactMap { tiles[$0.id]?.midY }
        let line = users.isEmpty ? own.midY : (own.midY + users.reduce(0, +) / CGFloat(users.count)) / 2
        let y = isStopAside ? max(own.midY + 48, size.height - 39) : line
        return CGRect(origin: CGPoint(x: (own.maxX + column.minX - Self.stop.width) / 2, y: y - Self.stop.height / 2), size: Self.stop)
    }

    private var stop: some View {
        Button(action: suggestsMarket ? onSuggestion : { showsMarket = true }) {
            EmptyView()
        }
        .buttonStyle(SyncMarketStop(relay: status.relay, isEnabled: isEnabled, isOpen: showsMarket, isActive: !isStopAside && status.relay.state == .online, isSuggestion: suggestsMarket, isSlow: isSlow, hasTicket: desk.hasNewTicket && !showsMarket, passes: passes))
        .disabled(!isEnabled)
        .popover(isPresented: $showsMarket, arrowEdge: .bottom) {
            SyncMarketDetail(sync: sync, desk: desk) {
                showsMarket = false
                onLeaveMarket()
            }
        }
        .onChange(of: showsMarket) { _, isShown in if !isShown { desk.close() } }
    }

    private var isSlow: Bool { status.devices.contains { $0.connection == .relay && $0.slowness != nil } }

    private func finish(_ pulse: Pulse) {
        pulses.removeAll { $0.id == pulse.id }
        arrivals[pulse.content.isOutgoing ? pulse.content.deviceID : status.deviceID, default: 0] += 1
    }

    private func color(_ index: Int) -> Color { ClipboardGroupColors.color(index) }

    /// 正等着另一台电脑来连，或者用恢复码加入后还在找。给出去的连接码没人用也算。
    private var isWaiting: Bool {
        if case .hosting = sync.pairing { return true }
        if status.invite != nil || isSearching { return true }
        return isEnabled && status.isLookingForDevices
    }

    private var ownName: String { status.isConfigured ? status.deviceName : SyncController.computerName }

    private var own: some View {
        device(status.deviceID, name: ownName, color: status.deviceColor, onRemove: nil) { isLit in
            VStack(spacing: 8) {
                SyncDeviceTile(
                    platform: .mac, color: color(status.deviceColor), light: !status.isConfigured || isEnabled && status.hasNetwork ? .on : .off,
                    size: 44, arrivals: arrivals[status.deviceID] ?? 0
                )
                .scaleEffect(isLit && !reduceMotion ? 1.06 : 1)
                .anchorPreference(key: SyncTileBounds.self, value: .bounds) { [status.deviceID: $0] }
                VStack(spacing: 1) {
                    // 箭头不占位置，名字才能对准图标的正中。
                    nameText(ownName)
                        .truncationMode(.middle)
                        .overlay(alignment: .trailing) { if status.isConfigured { chevron(isLit).offset(x: 13) } }
                        .padding(.horizontal, 13)
                    Text(status.hasNetwork ? L("这台电脑", "This computer") : L("没有网络", "No network"))
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.textMuted)
                        .lineLimit(1)
                }
            }
        }
    }

    private func other(_ device: SyncDeviceStatus) -> some View {
        self.device(device.id, name: device.name, color: device.color, onRemove: isEnabled ? { onRemove(device) } : nil) { isLit in
            HStack(spacing: 12) {
                SyncDeviceTile(
                    platform: device.platform, color: color(device.color), light: .init(device.connection),
                    size: 38, arrivals: arrivals[device.id] ?? 0
                )
                .scaleEffect(isLit && !reduceMotion ? 1.06 : 1)
                .anchorPreference(key: SyncTileBounds.self, value: .bounds) { [device.id: $0] }
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 5) {
                        nameText(device.name)
                        chevron(isLit)
                    }
                    // 「刚刚还连着」「5 分钟前」会随时间变化。
                    TimelineView(.periodic(from: .now, by: 30)) { context in
                        Text(isEnabled ? Self.describe(device, market: status.relay, now: context.date) : L("没有连接", "Not connected"))
                            .contentTransition(.opacity)
                    }
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .multilineTextAlignment(.leading)
                    .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .frame(minHeight: 44)
    }

    private func nameText(_ name: String) -> some View {
        Text(name)
            .font(PanelDesign.bodyFont.weight(.medium))
            .foregroundStyle(PanelDesign.textPrimary)
            .lineLimit(1)
    }

    /// 跟在名字后面，表示点了会展开。
    private func chevron(_ isLit: Bool) -> some View {
        Image(systemName: "chevron.down")
            .font(.system(size: 10, weight: .bold))
            .foregroundStyle(isLit ? PanelDesign.textPrimary : PanelDesign.textDim)
            .accessibilityHidden(true)
    }

    /// 设备本身就是按钮：点它，旁边弹出改名、换颜色和移除的小卡片。
    private func device(
        _ id: String, name: String, color: Int, onRemove: (() -> Void)?, @ViewBuilder label: @escaping (_ isLit: Bool) -> some View
    ) -> some View {
        SyncDeviceButton(isOpen: editedDevice == id, help: L("改名、换颜色", "Rename or Change Color"), action: { onEdit(id, name) }, label: label)
            .contextMenu {
                Button(L("改名、换颜色…", "Rename or Change Color…")) { onEdit(id, name) }
                if let onRemove { Button(L("移除…", "Remove…"), role: .destructive, action: onRemove) }
            }
            .popover(isPresented: Binding { editedDevice == id } set: { if !$0, editedDevice == id { onDone() } }, arrowEdge: .bottom) {
                SyncDeviceEditor(
                    name: $draftName, color: color, onColor: { sync.setColor($0, of: id) }, onDone: onDone, onCancel: onCancel,
                    onRemove: onRemove.map { remove in { onCancel(); remove() } }
                )
            }
    }

    /// 附近找到的电脑，点一下就连。
    private func found(_ device: SyncNearbyDevice) -> some View {
        Button { sync.pair(withNearby: device.id) } label: {
            HStack(spacing: 12) {
                SyncDeviceTile(platform: device.platform, color: PanelDesign.accent, light: .waiting)
                    .anchorPreference(key: SyncTileBounds.self, value: .bounds) { [device.id: $0] }
                nameText(device.name)
                Spacer(minLength: 8)
                Text(L("连接", "Connect"))
                    .font(PanelDesign.labelFont)
                    .foregroundStyle(PanelDesign.accentForeground)
                    .padding(.horizontal, 12)
                    .frame(height: PanelDesign.controlHeightStandard)
                    .background(PanelChromeShape(role: .control).fill(PanelDesign.accent))
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .frame(minHeight: 44)
    }

    private func emptyTile(_ symbol: String, size: CGFloat = 38) -> some View {
        RoundedRectangle(cornerRadius: size * 0.29, style: .continuous)
            .strokeBorder(PanelDesign.textDim.opacity(0.6), style: StrokeStyle(lineWidth: 1.2, dash: [4, 4]))
            .frame(width: size, height: size)
            .overlay { Image(appSymbol: symbol, pointSize: size * 0.42).foregroundStyle(PanelDesign.textDim) }
    }

    private func add(_ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 12) {
                emptyTile("plus")
                Text(L("添加电脑", "Add a Computer"))
                    .font(PanelDesign.bodyFont)
                    .foregroundStyle(PanelDesign.textSecondary)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(!isEnabled)
    }

    private var vacancy: some View {
        VStack(spacing: 8) {
            emptyTile("laptopcomputer", size: 44)
                .overlay { if isWaiting { SyncSearchWaves(isMoving: isPanelVisible && !reduceMotion) } }
                .anchorPreference(key: SyncTileBounds.self, value: .bounds) { [Self.vacancy: $0] }
            VStack(spacing: 1) {
                Text(L("另一台电脑", "Another computer"))
                    .font(PanelDesign.bodyFont.weight(.medium))
                    .foregroundStyle(PanelDesign.textMuted)
                Text(isWaiting ? L("正在等它…", "Waiting…") : " ")
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .contentTransition(.opacity)
            }
        }
        .frame(width: 126)
    }

    static func describe(_ device: SyncDeviceStatus, market: SyncRelayStatus, now: Date) -> String {
        switch device.connection {
        // 走的是哪条路，连线上已经画出来了。
        case .lan: return L("同一 Wi-Fi", "Same Wi-Fi")
        case .tailscale: return "Tailscale"
        case .relay: return device.slowness.map(SyncMarket.explain) ?? L("通过\(SyncMarket.name(of: market))", "Through \(SyncMarket.name(of: market))")
        case .other: return L("已连接", "Connected")
        case .connecting: return L("正在连接…", "Connecting…")
        case .stopped: return L("那边关了同步，或者退出了 PastePlus", "Sync is off there, or PastePlus isn't running")
        case .offline:
            guard let lastSeen = device.lastSeen else { return L("还没有连上过", "Not connected yet") }
            guard now.timeIntervalSince(lastSeen) > 60 else { return L("离线 · 刚刚还连着", "Offline · Connected moments ago") }
            let formatter = RelativeDateTimeFormatter()
            formatter.locale = AppLocalization.locale
            let ago = formatter.localizedString(for: lastSeen, relativeTo: now)
            return L("离线 · 上次连接：\(ago)", "Offline · Last connected \(ago)")
        }
    }
}

private struct SyncTileBounds: PreferenceKey {
    static let defaultValue: [String: Anchor<CGRect>] = [:]

    static func reduce(value: inout [String: Anchor<CGRect>], nextValue: () -> [String: Anchor<CGRect>]) {
        value.merge(nextValue()) { $1 }
    }
}

/// 直连时连线中间的小图标。
private struct SyncRouteBadge: View {
    let symbol: String

    var body: some View {
        Image(appSymbol: symbol, pointSize: 11)
            .foregroundStyle(PanelDesign.textSecondary)
            .frame(width: 24, height: 24)
            .background(Circle().fill(PanelDesign.settingsGroup))
            .overlay(Circle().strokeBorder(PanelDesign.textSecondary.opacity(0.35), lineWidth: 1))
    }
}

/// 早早集市是连线中间的一个小图标，平时不写数字，点开才看谁在用、还剩多少。
///
/// 光标移上去、点开时亮起来，内容经过时跳一下并荡开一圈，正在连接时外圈在转。快用完、快到期或连不上时右上角多一个点。
private struct SyncMarketStop: ButtonStyle {
    static let side: CGFloat = 36

    let relay: SyncRelayStatus
    let isEnabled: Bool
    let isOpen: Bool
    /// 连着服务器，内容要从这里走。
    let isActive: Bool
    let isSuggestion: Bool
    let isSlow: Bool
    /// 刚出的票还没有看过，在下面露出一截。
    let hasTicket: Bool
    let passes: Int

    func makeBody(configuration: Configuration) -> some View { Icon(stop: self, isPressed: configuration.isPressed) }

    private struct Icon: View {
        let stop: SyncMarketStop
        let isPressed: Bool

        @ObservedObject private var theme = PanelThemeController.shared
        @Environment(\.accessibilityReduceMotion) private var reduceMotion
        @Environment(\.isPanelVisible) private var isPanelVisible
        @State private var isHovered = false

        private var isLit: Bool { stop.isEnabled && (isHovered || stop.isOpen) }
        private var tint: Color {
            if !stop.isEnabled { return PanelDesign.textMuted }
            if stop.isSlow { return PanelDesign.warning }
            return stop.isActive || stop.isSuggestion || isLit ? PanelDesign.accent : PanelDesign.textSecondary
        }

        var body: some View {
            let _ = theme.revision
            ZStack {
                // 底色不透，免得连线透出来。
                Circle().fill(PanelDesign.settingsGroup)
                Circle().fill(tint.opacity(isLit ? 1 : 0.14))
                ring
                Image(appSymbol: SyncMarket.isOfficial(stop.relay.address) || stop.isSuggestion ? "storefront" : "server.rack", pointSize: 15)
                    .foregroundStyle(isLit ? (stop.isSlow ? PanelDesign.settingsGroup : PanelDesign.accentForeground) : tint)
            }
            .frame(width: SyncMarketStop.side, height: SyncMarketStop.side)
            .overlay { SyncRipple(color: PanelDesign.accent, corner: SyncMarketStop.side / 2, trigger: stop.passes, isEnabled: stop.isActive) }
            .background(alignment: .bottom) {
                if stop.hasTicket { SyncTicket.Stub().offset(y: 16).transition(reduceMotion ? .opacity : .offset(y: -18)) }
            }
            .animation(reduceMotion ? nil : .easeOut(duration: 0.5).delay(0.4), value: stop.hasTicket)
            .overlay(alignment: .topTrailing) {
                if stop.needsAttention {
                    Circle().fill(PanelDesign.warning)
                        .frame(width: 9, height: 9)
                        .overlay(Circle().stroke(PanelDesign.settingsGroup, lineWidth: 1.5))
                        .offset(x: -1, y: 1)
                        .transition(.scale.combined(with: .opacity))
                }
            }
            .keyframeAnimator(initialValue: 1.0, trigger: reduceMotion ? 0 : stop.passes) { view, scale in
                view.scaleEffect(scale)
            } keyframes: { _ in
                SpringKeyframe(1.16, duration: 0.14)
                SpringKeyframe(1, duration: 0.4, spring: .bouncy)
            }
            .scaleEffect(reduceMotion ? 1 : isPressed ? 0.9 : isLit ? 1.12 : 1)
            .animation(reduceMotion ? nil : .spring(duration: 0.3, bounce: 0.45), value: isLit)
            .animation(reduceMotion ? nil : .spring(duration: 0.2, bounce: 0.3), value: isPressed)
            .contentShape(Circle().inset(by: -5))
            .onHover { isHovered = $0 }
            .help(stop.isSuggestion ? L("用早早集市就能连上", "Use Z-Market to connect") : SyncMarket.name(of: stop.relay))
            .accessibilityLabel(stop.label)
        }

        @ViewBuilder
        private var ring: some View {
            if stop.isSuggestion {
                Circle().strokeBorder(PanelDesign.accent.opacity(0.7), style: StrokeStyle(lineWidth: 1.5, dash: [3.5, 3.5]))
            } else if stop.isEnabled, stop.relay.state == .connecting, !reduceMotion {
                TimelineView(.animation(minimumInterval: 1 / 30, paused: !isPanelVisible)) { context in
                    Circle().inset(by: 0.75).trim(from: 0, to: 0.28)
                        .stroke(PanelDesign.accent, style: StrokeStyle(lineWidth: 1.5, lineCap: .round))
                        .rotationEffect(.degrees(context.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 1) * 360))
                }
            } else {
                Circle().strokeBorder(tint.opacity(0.35), lineWidth: 1)
            }
        }
    }

    /// 平时不打扰，要人处理时才亮一个点。
    private var needsAttention: Bool {
        guard isEnabled, !isSuggestion else { return false }
        if case .failed = relay.state { return true }
        return relay.exhaustion != nil || SyncMarket.gauges(of: relay).contains(where: \.isLow)
    }

    private var label: String {
        guard !isSuggestion else { return SyncMarket.officialName }
        let gauges = SyncMarket.gauges(of: relay).map { "\($0.title) \($0.text)" }
        return ([SyncMarket.name(of: relay)] + [SyncMarket.seats(of: relay)?.text].compactMap(\.self) + gauges).joined(separator: "，")
    }
}

/// 正在找另一台电脑：一圈一圈荡开。
private struct SyncSearchWaves: View {
    let isMoving: Bool

    var body: some View {
        if isMoving {
            TimelineView(.animation(minimumInterval: 1 / 30)) { context in
                let time = context.date.timeIntervalSinceReferenceDate / 2
                ForEach(0..<2, id: \.self) { index in
                    let progress = (time + Double(index) / 2).truncatingRemainder(dividingBy: 1)
                    RoundedRectangle(cornerRadius: 11, style: .continuous)
                        .stroke(PanelDesign.accent, lineWidth: 1.5)
                        .scaleEffect(1 + progress * 0.6)
                        .opacity((1 - progress) * 0.55)
                }
            }
            .allowsHitTesting(false)
        }
    }
}

/// 一台设备的图标：底色是它的颜色，右下角的灯表示有没有连着。
struct SyncDeviceTile: View {
    enum Light {
        case on, waiting, off

        init(_ connection: SyncDeviceStatus.Connection) {
            self = connection.isConnected ? .on : connection == .connecting ? .waiting : .off
        }

        @MainActor var color: Color {
            switch self {
            case .on: PanelDesign.success
            case .waiting: PanelDesign.warning
            case .off: PanelDesign.textDim
            }
        }
    }

    let platform: SyncPlatform
    let color: Color
    let light: Light
    var size: CGFloat = 38
    var arrivals = 0

    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let _ = theme.revision
        AppIcon(
            systemName: platform == .mac ? "laptopcomputer" : "desktopcomputer",
            size: .custom(pointSize: size * 0.45, containerSize: size, corner: size * 0.29), style: .badge(color)
        )
        .saturation(light == .off ? 0.25 : 1)
        .opacity(light == .off ? 0.7 : 1)
        .overlay { SyncRipple(color: color, corner: size * 0.29, trigger: arrivals, isEnabled: light == .on) }
        .overlay(alignment: .bottomTrailing) {
            Circle()
                .fill(light.color)
                .frame(width: 9, height: 9)
                .overlay(Circle().stroke(PanelDesign.settingsGroup, lineWidth: 1.5))
                .offset(x: 2.5, y: 2.5)
        }
        .animation(reduceMotion ? nil : .easeOut(duration: 0.25), value: light)
        .accessibilityHidden(true)
    }
}

/// 图标外面荡开的一圈，表示有东西到了。
struct SyncRipple: View {
    let color: Color
    let corner: CGFloat
    var scale = 1.42
    let trigger: Int
    var isEnabled = true

    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private struct Ripple {
        var scale = 1.0
        var opacity = 0.0
    }

    var body: some View {
        if !reduceMotion {
            RoundedRectangle(cornerRadius: corner, style: .continuous)
                .stroke(color, lineWidth: 1.5)
                .keyframeAnimator(initialValue: Ripple(), trigger: trigger) { view, ripple in
                    view.scaleEffect(ripple.scale).opacity(ripple.opacity)
                } keyframes: { _ in
                    KeyframeTrack(\.scale) {
                        LinearKeyframe(1, duration: 0.01)
                        LinearKeyframe(scale, duration: 0.6, timingCurve: .easeOut)
                        LinearKeyframe(1, duration: 0.01)
                    }
                    KeyframeTrack(\.opacity) {
                        LinearKeyframe(isEnabled ? 0.65 : 0, duration: 0.01)
                        LinearKeyframe(0, duration: 0.6, timingCurve: .easeOut)
                    }
                }
        }
    }
}

/// 两台设备之间的连线，两头都是水平的。经过早早集市时分成两段，从它两边进出。
private struct SyncCurve: Shape {
    var start: CGPoint
    var end: CGPoint
    private var stop: CGRect?

    init(from own: CGRect, to other: CGRect, through stop: CGRect? = nil) {
        start = CGPoint(x: own.maxX + 9, y: own.midY)
        end = CGPoint(x: other.minX - 9, y: other.midY)
        self.stop = stop
    }

    var animatableData: AnimatablePair<CGPoint.AnimatableData, CGPoint.AnimatableData> {
        get { AnimatablePair(start.animatableData, end.animatableData) }
        set { (start.animatableData, end.animatableData) = (newValue.first, newValue.second) }
    }

    private var pieces: [(CGPoint, CGPoint)] {
        guard let stop else { return [(start, end)] }
        return [(start, CGPoint(x: stop.minX - 4, y: stop.midY)), (CGPoint(x: stop.maxX + 4, y: stop.midY), end)]
    }

    func path(in _: CGRect) -> Path {
        Path { path in
            for (from, to) in pieces {
                let middle = (from.x + to.x) / 2
                path.move(to: from)
                path.addCurve(to: to, control1: CGPoint(x: middle, y: from.y), control2: CGPoint(x: middle, y: to.y))
            }
        }
    }

    func point(at progress: CGFloat) -> CGPoint {
        let pieces = pieces
        let scaled = progress * CGFloat(pieces.count), index = min(pieces.count - 1, Int(scaled))
        let (from, to) = pieces[index], middle = (from.x + to.x) / 2
        let t = scaled - CGFloat(index), u = 1 - t
        let (a, b, c, d) = (u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t)
        return CGPoint(x: a * from.x + (b + c) * middle + d * to.x, y: (a + b) * from.y + (c + d) * to.y)
    }
}

/// 没连上时是虚线，正在连接时虚线往前走，连上后从这台电脑画过去变成实线。
private struct SyncLinkLine: View {
    let curve: SyncCurve
    /// 整块图的宽度，用来把渐变的两头对准连线的两头。
    let width: CGFloat
    let state: SyncDeviceStatus.Connection
    let isMoving: Bool
    let colors: [Color]
    /// 画到了另一台。
    let onDrawn: () -> Void

    @State private var drawn: CGFloat = 0

    var body: some View {
        ZStack {
            TimelineView(.animation(minimumInterval: 1 / 30, paused: !(isMoving && state == .connecting))) { context in
                curve.stroke(
                    state == .connecting ? PanelDesign.warning : PanelDesign.textDim.opacity(0.7),
                    style: StrokeStyle(
                        lineWidth: 1.5, lineCap: .round, dash: [1.5, 6],
                        dashPhase: state == .connecting ? -context.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 7.5) * 15 : 0
                    )
                )
            }
            .opacity(state.isConnected ? 0 : 1)
            curve
                .trim(from: 0, to: drawn)
                .stroke(
                    LinearGradient(
                        colors: colors, startPoint: UnitPoint(x: curve.start.x / width, y: 0), endPoint: UnitPoint(x: curve.end.x / width, y: 0)
                    ),
                    style: StrokeStyle(lineWidth: 2, lineCap: .round)
                )
                .opacity(state.isConnected ? 1 : 0)
        }
        .animation(.easeOut(duration: 0.3), value: state)
        .onChange(of: state.isConnected, initial: true) { _, isConnected in
            guard isConnected else { return }
            guard isMoving else { return drawn = 1 }
            drawn = 0
            withAnimation(.timingCurve(0.65, 0, 0.35, 1, duration: 0.6)) { drawn = 1 } completion: { onDrawn() }
        }
    }
}

/// 沿着连线走一趟的点。
private struct SyncPulseDot: View {
    let curve: SyncCurve
    let isOutgoing: Bool
    let color: Color
    let onArrive: () -> Void

    @State private var progress: CGFloat = 0

    private struct Dot: Shape {
        let curve: SyncCurve
        var progress: CGFloat
        var animatableData: CGFloat {
            get { progress }
            set { progress = newValue }
        }

        func path(in _: CGRect) -> Path {
            let center = curve.point(at: progress)
            return Path(ellipseIn: CGRect(x: center.x - 4, y: center.y - 4, width: 8, height: 8))
        }
    }

    var body: some View {
        Dot(curve: curve, progress: isOutgoing ? progress : 1 - progress)
            .fill(color)
            .shadow(color: color.opacity(0.7), radius: 4)
            .onAppear {
                withAnimation(.easeInOut(duration: 0.7)) { progress = 1 } completion: { onArrive() }
            }
    }
}

/// 图里的一台设备。平时只是图标和名字，光标移上去图标微微放大、箭头变亮。
private struct SyncDeviceButton<Label: View>: View {
    let isOpen: Bool
    let help: String
    let action: () -> Void
    @ViewBuilder let label: (_ isLit: Bool) -> Label

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            label(isHovering || isOpen).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .animation(reduceMotion ? nil : .spring(duration: 0.28, bounce: 0.3), value: isHovering || isOpen)
        .help(help)
        .accessibilityHint(help)
    }
}

/// 点设备后弹出的小卡片。颜色点了就生效，名字在收起时改好，按 Esc 不改。
struct SyncDeviceEditor: View {
    @Binding var name: String
    let color: Int
    let onColor: (Int) -> Void
    let onDone: () -> Void
    let onCancel: () -> Void
    /// 这台电脑自己不能移除。
    let onRemove: (() -> Void)?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            PanelTextField(placeholder: L("设备名称", "Device Name"), text: $name, onSubmit: onDone, autofocus: true)
                .onExitCommand(perform: onCancel)
            HStack(spacing: 0) {
                ForEach(0..<SyncDeviceColor.count, id: \.self) { index in
                    if index > 0 { Spacer(minLength: 0) }
                    PaletteSwatch(index: index, isSelected: index == color) { onColor(index) }
                }
            }
            .padding(.horizontal, 3)
            HStack {
                if let onRemove {
                    Button(L("移除这台设备", "Remove Device"), action: onRemove)
                        .buttonStyle(.plain)
                        .font(PanelDesign.labelFont)
                        .foregroundStyle(PanelDesign.danger)
                }
                Spacer(minLength: 8)
                Button(L("完成", "Done"), action: onDone)
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
            }
        }
        .padding(16)
        .frame(width: 244)
        .syncPopover()
    }
}
