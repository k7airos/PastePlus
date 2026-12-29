import AppKit
import PastePlusCore
import PastePlusSync
import SwiftUI

/// 「同步」页。最上面一张图就是全部状态：这台电脑、其他电脑，和它们之间怎么连着。
/// 图下面一次只说一件事：点哪里开始、正在找、核对数字，或者连不上时下一步做什么。
struct SyncSettingsView: View {
    @ObservedObject var appState: AppState
    let highlightedTargetID: String?
    /// 不可逆操作交给设置窗口的确认框。
    let confirm: (SettingsConfirmation) -> Void

    @ObservedObject private var sync = SyncController.shared
    @ObservedObject private var theme = PanelThemeController.shared
    @StateObject private var desk = SyncMarketDesk()
    @Environment(\.isPanelVisible) private var isPanelVisible
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// 正在加另一台电脑，用户走到了哪一步。
    @State private var chosenStep: SyncConnectPanel.Step?
    @State private var showsMarket = false
    @State private var showsMore = false
    @State private var usesRecoveryCode = false
    @State private var recoveryCode = ""
    @State private var recoveryAddress = ""
    @State private var market = SyncMarketDraft(choice: .none)
    @State private var inputError: String?
    @State private var showsRecoveryCode = false
    @State private var didCopyRecoveryCode = false
    @State private var editedDevice: String?
    @State private var draftName = ""
    @State private var manualAddress = ""

    /// 离开又回来时，还在等的那一步接着显示。
    private var step: SyncConnectPanel.Step? {
        if let chosenStep { return chosenStep }
        if sync.status.invite != nil { return .remote }
        if case .hosting = sync.pairing { return .nearby }
        return nil
    }

    private var isConfigured: Bool { sync.status.isConfigured }
    private var isAlone: Bool { sync.status.devices.isEmpty }
    /// 还没有开始时，看上去和开着一样。
    private var isEnabled: Bool { !isConfigured || appState.settings.sync.isEnabled }

    var body: some View {
        let _ = theme.revision
        VStack(alignment: .leading, spacing: 20) {
            problems
            SyncApprovalCards(language: appState.settings.language)
            stage
            if usesRecoveryCode { recoveryJoin }
            if isConfigured {
                if !isAlone { clipboardOptions }
                more
            }
            security
        }
        .animation(reduceMotion ? nil : .smooth(duration: 0.3), value: layout)
        .onAppear { desk.confirmSwitch = confirmSwitchingToOwnServer }
        // 点开早早集市的小卡片看到的是它自己的样子，不接着填别处的表单。
        .onChange(of: showsMarket) { _, isShown in
            if isShown, desk.draft.choice == .own, SyncMarket.isOfficial(sync.status.relay.address) { desk.close() }
        }
        .onChange(of: isPanelVisible, initial: true) { _, isVisible in
            guard isVisible else { return leavePage() }
            sync.watchConnections(true)
            if step == .nearby, isAlone { sync.browseForNearbyDevices(true) }
        }
        .onDisappear(perform: leavePage)
        .onChange(of: isConfigured) { sync.watchConnections(isPanelVisible) }
        .onChange(of: sync.status.devices.count) { old, new in
            // 另一台凭连接码进来了，或者这台加入了那一组。
            if new > old { (chosenStep, usesRecoveryCode) = (nil, false) }
        }
        .onChange(of: desk.hasNewTicket) { _, isNew in
            // 正在添加电脑时不弹出来挡住下一步，图标下面会露出一截票，点开再看。
            guard isNew, step == nil, !showsMarket else { return }
            Task {
                // 等图标在线上站好。
                try? await Task.sleep(for: .milliseconds(600))
                if desk.hasNewTicket, step == nil, isPanelVisible { showsMarket = true }
            }
        }
        .onChange(of: highlightedTargetID, initial: true) { _, target in
            if ["sync_recovery", "sync_network"].contains(target) { showsMore = true }
        }
        #if PASTEPLUS_DEBUG_TOOLS
        .onReceive(NotificationCenter.default.publisher(for: .debugSyncPage)) { page in
            let info = page.userInfo
            showsRecoveryCode = info?["showsRecoveryCode"] as? Bool ?? false
            showsMore = showsRecoveryCode || info?["more"] as? Bool == true
            usesRecoveryCode = info?["usesRecoveryCode"] as? Bool ?? false
            editedDevice = info?["edits"] as? String
            draftName = info?["name"] as? String ?? ""
            showsMarket = info?["showsMarket"] as? Bool ?? false
            switch info?["step"] as? String {
            case "nearby": connect()
            case "remote": connect(.remote)
            default: chosenStep = nil
            }
            switch info?["market"] as? String {
            case "official": desk.edit(.official)
            case "own": desk.edit(.own)
            case "trial": desk.startTrial()
            default: desk.close()
            }
        }
        #endif
    }

    /// 这些一变，页面上就有一块要出现、消失或者换位置，用动画过渡。
    private var layout: [AnyHashable] {
        let stage = switch sync.pairing {
        case .idle: 0
        case .hosting: 1
        case .connecting: 2
        case .verifying: 3
        case .finished: 4
        case .failed: 5
        }
        return [
            stage, isConfigured, isEnabled, step, showsMore, usesRecoveryCode, showsRecoveryCode, sync.status.invite?.invite.code, sync.status.relay.address,
            desk.draft.choice, desk.error, sync.status.devices.map(\.id), sync.status.joinRequests.map(\.id), sync.status.joinWaits.count
        ]
    }

    /// 离开这一页就不再寻找附近的电脑。等另一台来连的窗口留着：用户多半是走到那边去了。
    private func leavePage() {
        sync.browseForNearbyDevices(false)
        (showsRecoveryCode, showsMarket, usesRecoveryCode, inputError) = (false, false, false, nil)
        desk.close()
        finishEditing()
        sync.watchConnections(false)
        if case .finished = sync.pairing { sync.cancelPairing() }
        if case .hosting = sync.pairing {} else { chosenStep = nil }
    }

    // MARK: - 主画面

    private var stage: some View {
        SettingsGroup(
            title: L("我的电脑", "My Computers"),
            isNew: !isConfigured && appState.settings.settingsGuidance.isFeatureUnseen(FeatureBadgeCatalog.deviceSync)
        ) {
            if isConfigured, !isAlone || !isEnabled {
                SettingsRow(title: L("同步剪贴板", "Sync Clipboard"), detail: summary, isHighlighted: highlightedTargetID == "sync_enabled") {
                    SettingsToggle(isOn: setting(\.isEnabled))
                }
                .id("sync_enabled")
                SettingsDivider()
            }
            SyncDeviceMap(
                sync: sync, desk: desk, isEnabled: isEnabled, editedDevice: editedDevice, draftName: $draftName,
                onEdit: { id, name in
                    guard isConfigured else { return }
                    finishEditing()
                    (draftName, editedDevice) = (name, id)
                },
                onDone: finishEditing, onCancel: { editedDevice = nil },
                onRemove: { confirmRemoval(id: $0.id, name: $0.name) },
                isSearching: step == .nearby, suggestsMarket: suggestsMarket, showsMarket: $showsMarket,
                onSuggestion: { desk.edit(.official) },
                onAdd: step == nil && !isPairing ? { connect() } : nil, onLeaveMarket: confirmLeavingMarket
            )
            .id("sync_devices")
            if isEnabled {
                if isPairing {
                    SettingsDivider()
                    SyncPairingPanel(sync: sync, onRetry: { connect() }, onRemote: { connect(.remote) }, onCancel: stopConnecting)
                } else if step != nil {
                    SettingsDivider()
                    SyncConnectPanel(
                        sync: sync, desk: desk, step: Binding { step ?? .nearby } set: { chosenStep = $0 }, language: appState.settings.language,
                        onRecoveryCode: {
                            stopConnecting()
                            usesRecoveryCode = true
                        },
                        onCancel: stopConnecting
                    )
                } else if isAlone, !sync.status.isLookingForDevices, sync.status.joinWaits.isEmpty {
                    start
                } else if let guide {
                    SettingsDivider()
                    row(for: guide)
                }
            }
        }
        .id("sync_start")
    }

    /// 只有一个按钮，两台电脑都点它。
    private var start: some View {
        VStack(spacing: 8) {
            Button { connect() } label: { Label(L("连接另一台电脑", "Connect Another Computer"), appSymbol: "link", pointSize: 12) }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
            Text(L("在一台上复制，另一台马上就能粘贴。Mac 和 Windows 都行", "Copy on one, paste on the other. Works with Mac and Windows"))
                .font(PanelDesign.captionFont)
                .foregroundStyle(PanelDesign.textMuted)
        }
        .frame(maxWidth: .infinity)
        .padding(.horizontal, 16)
        .padding(.bottom, 18)
    }

    /// 正在配对的每一步都在图的下面。等另一台来连时，说明写在连接的那一块里。
    private var isPairing: Bool {
        switch sync.pairing {
        case .idle, .hosting: false
        case .connecting, .verifying, .finished: true
        // 给出去的连接码还有效，等不到附近的也不算失败。
        case .failed(.expired): sync.status.invite == nil
        case .failed: true
        }
    }

    private func connect(_ step: SyncConnectPanel.Step = .nearby) {
        desk.close()
        usesRecoveryCode = false
        sync.meetAnotherComputer()
        chosenStep = step
    }

    private func stopConnecting() {
        chosenStep = nil
        desk.close()
        sync.stopMeeting()
    }

    // MARK: - 下一步做什么

    /// 图下面的一句话。都正常时没有。
    private enum Guide: Equatable {
        /// 早早集市要用户处理：到期、停用。
        case market(String)
        /// 流量用完，等它恢复就行。
        case note(String)
        /// 这台电脑连不上，也还没有用早早集市。
        case unreachable(String)
        case waiting(String)
    }

    private var suggestsMarket: Bool {
        if case .unreachable = guide { return true }
        return false
    }

    private var guide: Guide? {
        guard isEnabled, isConfigured, sync.status.hasNetwork, step == nil, !isPairing else { return nil }
        let relay = sync.status.relay
        if let wait = sync.status.joinWaits.first { return .waiting(L("到“\(wait.name)”上点“同意”就好", "Click Allow on “\(wait.name)”")) }
        if isAlone { return sync.status.isLookingForDevices ? .waiting(L("正在找其他电脑，请确认它们开着", "Looking for your other computers. Make sure they're on")) : nil }
        if let trouble = SyncMarket.trouble(of: relay) { return SyncMarket.needsPass(relay) ? .market(trouble) : .note(trouble) }
        if relay.address.isEmpty, SyncMarket.officialAddress != nil, let device = sync.status.devices.first(where: { $0.connection == .offline }) {
            return .unreachable(device.name)
        }
        return nil
    }

    private func row(for guide: Guide) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            switch guide {
            case let .waiting(text):
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    message(text)
                }
            case let .note(text): message(text)
            case let .market(text):
                message(text)
                SyncMarketJoin(desk: desk, relay: sync.status.relay, isRenewing: true, takesOwnServer: false)
            case let .unreachable(name):
                message(L("连不上“\(name)”？", "Can't reach “\(name)”?"))
                Text(L("在同一个 Wi-Fi 下，打开那台上的 PastePlus 就会连上。不在一起的话，用\(SyncMarket.officialName)就能连。",
                       "On the same network, just open PastePlus over there. Otherwise \(SyncMarket.officialName) connects you."))
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.textMuted)
                    .fixedSize(horizontal: false, vertical: true)
                SyncMarketJoin(desk: desk, relay: sync.status.relay, takesOwnServer: false)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(16)
        .id("sync_relay")
    }

    private func message(_ text: String) -> some View {
        Text(text)
            .font(PanelDesign.bodyFont.weight(.medium))
            .foregroundStyle(PanelDesign.textPrimary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private var summary: String {
        guard isEnabled else { return L("已关闭，不会连接任何电脑", "Off. No computers are connected") }
        guard sync.status.hasNetwork else { return L("这台电脑没有网络，联网后自动继续", "This computer is offline. Sync continues once it's back") }
        let online = sync.status.devices.filter(\.connection.isConnected).count
        if online > 0 { return L("已连接 \(online) 台", online == 1 ? "1 computer connected" : "\(online) computers connected") }
        return sync.status.devices.contains { $0.connection == .connecting }
            ? L("正在连接…", "Connecting…") : L("其他电脑都不在线", "Other computers are offline")
    }

    // MARK: - 用备用钥匙加入

    private var recoveryJoin: some View {
        VStack(alignment: .leading, spacing: 8) {
            SettingsGroup(
                title: L("用备用钥匙加入", "Join with the Spare Key"),
                footer: L("备用钥匙在已经同步的电脑上，“设置 → 同步 → 更多”里。", "Find it on a computer that already syncs, in Settings → Sync → More.")
            ) {
                VStack(alignment: .leading, spacing: 10) {
                    PanelTextField(
                        placeholder: "XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX",
                        text: $recoveryCode,
                        isMonospaced: true
                    )
                    PanelTextField(
                        placeholder: L("另一台的地址（同一 Wi-Fi 可以不填）", "Address of the other computer (optional on the same network)"),
                        text: $recoveryAddress
                    )
                    HStack(spacing: 8) {
                        Text(L("连接方式", "Connect through"))
                            .font(PanelDesign.bodyFont)
                            .foregroundStyle(PanelDesign.textSecondary)
                        Spacer(minLength: 8)
                        PanelSelectionMenuPicker(
                            selection: $market.choice, options: marketOptions, slotWidth: .standard,
                            accessibilityLabel: L("连接方式", "Connect through")
                        )
                    }
                    SyncMarketFields(draft: $market)
                    HStack(spacing: 8) {
                        Text(L("不在同一 Wi-Fi 时，选那台电脑正在用的服务器。", "On different networks, choose the server that computer uses."))
                            .font(PanelDesign.captionFont)
                            .foregroundStyle(PanelDesign.textMuted)
                            .fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 8)
                        Button(L("取消", "Cancel")) { (usesRecoveryCode, inputError) = (false, nil) }
                        .buttonStyle(CapsuleActionButtonStyle())
                    Button(L("加入", "Join"), action: joinWithRecoveryCode)
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                            .disabled(recoveryCode.isEmpty || (market.choice != .none && !market.isComplete))
                    }
                }
                .padding(16)
            }
            if let inputError { errorText(inputError) }
        }
    }

    private func joinWithRecoveryCode() {
        inputError = nil
        var endpoint: SyncEndpoint?
        if !recoveryAddress.trimmingCharacters(in: .whitespaces).isEmpty {
            guard let parsed = parse(recoveryAddress) else { return }
            endpoint = parsed
        }
        var relay: (address: String, code: String)?
        if market.choice != .none {
            guard let chosen = market.settings else {
                inputError = SyncMarketDraft.invalidAddress
                return
            }
            relay = chosen
        }
        do {
            _ = try SyncSpaceKey(recoveryCode: recoveryCode)
            // 自己先建了一个，还没有别的电脑：那个不要了。
            if isConfigured, isAlone { sync.leaveSpace() }
            try sync.joinSpace(recoveryCode: recoveryCode, address: endpoint, relay: relay)
            (recoveryCode, market) = ("", SyncMarketDraft(choice: .none))
        } catch SyncSpaceKey.CodeError.wrongLength {
            inputError = L("备用钥匙应该有 32 个字符，请检查有没有漏掉。", "A spare key has 32 characters. Check if some are missing.")
        } catch {
            inputError = L("备用钥匙不对，请逐字核对。", "This spare key isn't valid. Check it character by character.")
        }
    }

    private var marketOptions: [PanelSelectionMenuPicker<SyncMarketDraft.Choice>.Option] {
        var options = [PanelSelectionMenuPicker<SyncMarketDraft.Choice>.Option(value: .none, title: L("同一 Wi-Fi", "Same Wi-Fi"))]
        if SyncMarket.officialAddress != nil { options.append(.init(value: .official, title: SyncMarket.officialName)) }
        return options + [.init(value: .own, title: L("自己的服务器", "Your Own Server"))]
    }

    private func parse(_ text: String) -> SyncEndpoint? {
        inputError = nil
        guard let endpoint = SyncEndpoint(userInput: text) else {
            inputError = L("地址格式不对。可以填 IP 地址，或 Tailscale 里的设备域名。", "Invalid address. Enter an IP address or a Tailscale device name.")
            return nil
        }
        return endpoint
    }

    // MARK: - 出了问题

    @ViewBuilder
    private var problems: some View {
        if let failure = sync.failure {
            warning(L("同步打不开：\(failure)", "Sync can't start: \(failure)"))
        }
        ForEach(Array(sync.status.issues.enumerated()), id: \.offset) { _, issue in
            switch issue {
            case .removed:
                warning(L("这台电脑已被其他设备移出同步。需要的话可以重新加入。", "This computer was removed from sync by another device. You can join again."))
            case .outdatedCode:
                warning(L("这把备用钥匙已经换过了，请在其他设备上查看新的。", "This spare key has been replaced. Get the new one from another device."))
            case .declined:
                warning(L("另一台电脑没有同意加入。需要的话，过一分钟再试。", "The other computer declined. You can try again in a minute."))
            case .cannotListen:
                warning(L("无法接受其他设备的连接，正在重试。", "Can't accept connections from other devices. Retrying."))
            case .cannotSave:
                warning(L(
                    "同步信息没能保存到这台电脑上，正在重试。现在退出 PastePlus 的话，可能要重新加入。",
                    "Sync details couldn't be saved on this computer. Retrying. If you quit PastePlus now, you may have to join again."
                ))
            case .localNetworkDenied:
                warning(
                    L("没有“本地网络”权限，找不到同一 Wi-Fi 下的设备。", "Without Local Network access, devices on your network can't be found."),
                    action: L("打开系统设置", "Open Settings")
                ) {
                    if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_LocalNetwork") {
                        NSWorkspace.shared.open(url)
                    }
                }
            }
        }
    }

    private func warning(_ text: String, action title: String? = nil, perform: @escaping () -> Void = {}) -> some View {
        HStack(spacing: 10) {
            Label(text, appSymbol: "exclamationmark.triangle.fill")
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(PanelDesign.warning)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            if let title {
                Button(title, action: perform).buttonStyle(CapsuleActionButtonStyle())
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
        .background(PanelDesign.warning.opacity(0.12))
        .clipShape(PanelChromeShape(role: .control, corner: 8))
    }

    private func finishEditing() {
        guard let id = editedDevice else { return }
        editedDevice = nil
        let name = id == sync.status.deviceID ? sync.status.deviceName : sync.status.devices.first { $0.id == id }?.name
        // 点别处也会走到这里，没有改过就不必通知其他设备。
        if let name, name != draftName { sync.rename(device: id, to: draftName) }
    }

    private func confirmRemoval(id: String, name: String) {
        ask(
            L("移除“\(name)”？", "Remove “\(name)”?"),
            L("它会收不到之后的内容，备用钥匙也会更换。已经同步到它上面的内容收不回来。",
              "It won't receive anything new, and the spare key will change. Content already synced to it can't be taken back."),
            action: L("移除", "Remove")
        ) { sync.remove(device: id) }
    }

    private func confirmLeavingMarket() {
        let name = SyncMarket.name(of: sync.status.relay)
        ask(
            L("停用“\(name)”？", "Turn off “\(name)”?"),
            L("所有设备都会停用。之后要连同一个 Wi-Fi，或者用 Tailscale 才能同步。",
              "It turns off on all your devices. After that, they only sync on the same network or through Tailscale."),
            action: L("停用", "Turn Off")
        ) { sync.leaveRelay() }
    }

    /// 开着的电脑会自动跟过来；没开的还停在原来那边，要到同一个 Wi-Fi 下才知道。
    private func confirmSwitchingToOwnServer(_ start: @escaping () -> Void) {
        let isTrial = sync.status.relay.plan?.isTrial == true
        ask(
            L("换成自己的服务器？", "Switch to your own server?"),
            L("所有电脑都会跟着换，请先让它们都开着、连着网。", "All your computers switch too, so make sure they're on and online first. ")
                + (isTrial ? L("换走以后，剩下的试用不能再用。", "You won't be able to go back to the free trial.")
                    : L("上网卡不会作废，想换回来要重新填卡号，请先存好。", "Your pass stays valid. Save its number first, as you'll need it to switch back.")),
            action: L("切换", "Switch"), isDestructive: false, perform: start
        )
    }

    private var clipboardOptions: some View {
        SettingsGroup(
            title: L("实时剪贴板", "Realtime Clipboard"),
            footer: L(
                "密码管理器等标记为机密的内容不会发送。暂停剪贴板监听时，这台电脑的复制也不会发送。",
                "Content marked confidential, such as from password managers, is never sent. Nothing is sent while clipboard monitoring is paused."
            )
        ) {
            SettingsRow(
                title: L("把这台电脑的复制发给其他设备", "Send Copies to Other Devices"),
                detail: L("关掉后，仍可以用“发送到设备”单独传", "When off, use Send to Device instead"),
                isEnabled: isEnabled,
                isHighlighted: highlightedTargetID == "sync_send"
            ) {
                SettingsToggle(isOn: setting(\.sendsClipboard)).disabled(!isEnabled)
            }
            .id("sync_send")
            SettingsDivider()
            SettingsRow(title: L("接收其他设备的复制", "Receive Copies from Other Devices"), isEnabled: isEnabled) {
                SettingsToggle(isOn: setting(\.receivesClipboard)).disabled(!isEnabled)
            }
            SettingsDivider()
            SettingsRow(
                title: L("自动接收的大小上限", "Receive Automatically Up To"),
                detail: L("更大的内容会先问你要不要接收", "Ask before receiving larger items"),
                isEnabled: isEnabled, isHighlighted: highlightedTargetID == "sync_limit"
            ) {
                PanelSelectionMenuPicker(
                    selection: setting(\.automaticLimitMB),
                    options: limitOptions.map { .init(value: $0, title: $0 >= 1000 ? "\($0 / 1000) GB" : "\($0) MB") },
                    slotWidth: .compact,
                    accessibilityLabel: L("自动接收的大小上限", "Receive Automatically Up To")
                )
                .disabled(!isEnabled)
            }
            .id("sync_limit")
        }
    }

    private var limitOptions: [Int] {
        let current = appState.settings.sync.automaticLimitMB
        return SyncSettings.automaticLimitOptions.contains(current)
            ? SyncSettings.automaticLimitOptions : (SyncSettings.automaticLimitOptions + [current]).sorted()
    }

    // MARK: - 更多

    /// 平时用不到的都收在这里。
    @ViewBuilder
    private var more: some View {
        SettingsGroup {
            Button { showsMore.toggle() } label: {
                HStack {
                    Text(L("更多", "More"))
                        .font(PanelDesign.bodyMediumFont)
                        .foregroundStyle(PanelDesign.textPrimary)
                    Spacer(minLength: 8)
                    Image(systemName: "chevron.down")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundStyle(PanelDesign.textMuted)
                        .rotationEffect(.degrees(showsMore ? 180 : 0))
                }
                .padding(.horizontal, 16)
                .frame(minHeight: 44)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityValue(showsMore ? L("已展开", "Expanded") : L("已收起", "Collapsed"))
            if showsMore {
                SettingsDivider()
                recovery
                SettingsDivider()
                inputRow(
                    title: L("用地址连接", "Connect by Address"),
                    prompt: L("例如 Tailscale 的 100.64.0.3", "e.g. 100.64.0.3 in Tailscale"), text: $manualAddress, action: L("连接", "Connect")
                ) {
                    guard let endpoint = parse(manualAddress) else { return }
                    isAlone ? sync.pair(at: endpoint) : sync.connect(to: endpoint)
                    manualAddress = ""
                }
                .id("sync_network")
                if let inputError, !usesRecoveryCode { errorText(inputError).padding(.horizontal, 12).padding(.bottom, 10) }
                SettingsDivider()
                ownServer
                SettingsDivider()
                SettingsRow(
                    title: L("退出同步", "Leave Sync"),
                    detail: L("只影响这台电脑，历史记录都会保留", "Only affects this computer. Your history is kept.")
                ) {
                    Button(L("退出…", "Leave…"), action: confirmLeaving)
                        .buttonStyle(CapsuleActionButtonStyle())
                }
            }
        }
    }

    private var ownServer: some View {
        let address = sync.status.relay.address
        let isUsed = !address.isEmpty && !SyncMarket.isOfficial(address)
        // 小卡片或者上面那一步里正在填的话，这里不重复。
        let isEditing = desk.draft.choice == .own && step == nil && !showsMarket
        return VStack(alignment: .leading, spacing: 0) {
            SettingsRow(
                title: isUsed ? L("自己的服务器", "Your Own Server") : L("用自己的服务器", "Use Your Own Server"),
                detail: isUsed ? address.replacingOccurrences(of: "https://", with: "") : L("自己搭一个，一直免费", "Host it yourself. Always free")
            ) {
                if !isEditing {
                    Button(isUsed ? L("更改…", "Change…") : L("设置…", "Set Up…")) {
                        if step != nil { stopConnecting() }
                        desk.edit(.own)
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                    .disabled(!isEnabled)
                }
            }
            if isEditing {
                SyncMarketJoin(desk: desk, relay: sync.status.relay).padding(.horizontal, 16).padding(.bottom, 14)
            }
        }
    }

    private var recovery: some View {
        VStack(alignment: .leading, spacing: 0) {
            SettingsRow(
                title: L("备用钥匙", "Spare Key"),
                detail: L("连接码用不了时，新电脑用它加入。只给自己用，不要给别人", "For when connection codes won't work. Keep it to yourself"),
                isHighlighted: highlightedTargetID == "sync_recovery"
            ) {
                HStack(spacing: 8) {
                    Button(showsRecoveryCode ? L("隐藏", "Hide") : L("显示", "Show")) { showsRecoveryCode.toggle() }
                        .buttonStyle(CapsuleActionButtonStyle())
                    Button(didCopyRecoveryCode ? L("已复制", "Copied") : L("复制", "Copy"), action: copyRecoveryCode)
                        .buttonStyle(CapsuleActionButtonStyle())
                }
            }
            if showsRecoveryCode {
                Text(sync.recoveryCode ?? "")
                    .font(PanelDesign.monoFont)
                    .foregroundStyle(PanelDesign.textPrimary)
                    .textSelection(.enabled)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
                    .padding(.horizontal, 16)
                    .padding(.bottom, 12)
            }
        }
        .id("sync_recovery")
    }

    private var security: some View {
        SettingsGroup {
            SettingsRow(
                title: L("安全与隐私", "Security & Privacy"),
                detail: L("全程加密，服务器看不到内容", "End-to-end encrypted. The server can't read it"),
                isHighlighted: highlightedTargetID == "sync_security"
            ) {
                SyncMarketLink(title: L("查看说明", "Learn More"), url: SyncMarket.Page.security)
            }
        }
        .id("sync_security")
    }

    private func copyRecoveryCode() {
        guard let code = sync.recoveryCode, ClipboardCoordinator.shared.writeSecret(code) else { return }
        didCopyRecoveryCode = true
        Task {
            try? await Task.sleep(for: .seconds(1.5))
            didCopyRecoveryCode = false
        }
    }

    private func confirmLeaving() {
        ask(
            L("退出同步？", "Leave sync?"),
            sync.status.devices.isEmpty
                ? L("这是唯一的设备，退出后备用钥匙作废。", "This is the only device, so the spare key will stop working.")
                : L("这台电脑会忘掉同步密钥和设备名单，其他设备之间照常同步。",
                    "This computer will forget the sync key and device list. Other devices keep syncing with each other."),
            action: L("退出", "Leave")
        ) { sync.leaveSpace() }
    }

    // MARK: - 小部件

    private func ask(_ title: String, _ detail: String, action: String, isDestructive: Bool = true, perform: @escaping () -> Void) {
        confirm(SettingsConfirmation(
            config: PanelConfirmationConfig(title: title, message: detail, confirmTitle: action, isDestructive: isDestructive)
        ) { _ in perform() })
    }

    private func setting<Value>(_ path: WritableKeyPath<SyncSettings, Value>) -> Binding<Value> {
        Binding(
            get: { appState.settings.sync[keyPath: path] },
            set: { value in appState.updateSettings { $0.sync[keyPath: path] = value } }
        )
    }

    private func inputRow(
        title: String, prompt: String, text: Binding<String>, action: String, perform: @escaping () -> Void
    ) -> some View {
        HStack(spacing: 8) {
            Text(title)
                .font(PanelDesign.bodyFont)
                .foregroundStyle(PanelDesign.textSecondary)
                .fixedSize()
            Spacer(minLength: 8)
            PanelTextField(
                placeholder: prompt,
                text: text,
                width: PanelDesign.slotStandardWidth,
                onSubmit: { if !text.wrappedValue.isEmpty { perform() } }
            )
            Button(action, action: perform)
                .buttonStyle(CapsuleActionButtonStyle())
                .disabled(text.wrappedValue.trimmingCharacters(in: .whitespaces).isEmpty)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 8)
        .frame(minHeight: 44)
    }

    private func errorText(_ text: String) -> some View {
        Text(text)
            .font(PanelDesign.captionFont)
            .foregroundStyle(PanelDesign.danger)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.horizontal, 4)
    }
}
