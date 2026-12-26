import AppKit
import PastePlusCore
import PastePlusSync
import SwiftUI

/// 「同步」页：开始或加入同步、核对数字、管理设备和收发偏好。
struct SyncSettingsView: View {
    @ObservedObject var appState: AppState
    let highlightedTargetID: String?
    /// 不可逆操作交给设置窗口的确认框。
    let confirm: (SettingsConfirmation) -> Void

    @ObservedObject private var sync = SyncController.shared
    @ObservedObject private var theme = PanelThemeController.shared
    @Environment(\.isPanelVisible) private var isPanelVisible

    @State private var isJoining = false
    @State private var pairingAddress = ""
    @State private var recoveryCode = ""
    @State private var recoveryAddress = ""
    @State private var market = SyncMarketDraft(choice: .none)
    @State private var usesRecoveryCode = false
    @State private var inputError: String?
    @State private var showsRecoveryCode = false
    @State private var didCopyRecoveryCode = false
    @State private var editedDevice: String?
    @State private var draftName = ""
    @State private var manualAddress = ""
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let _ = theme.revision
        VStack(alignment: .leading, spacing: 20) {
            problems
            pairingCard
            SyncApprovalCards(language: appState.settings.language)
            if sync.status.isConfigured {
                overview
                devices
                SyncRelayCard(
                    isEnabled: isEnabled, isHighlighted: highlightedTargetID == "sync_relay", language: appState.settings.language, onLeave: confirmLeavingMarket
                )
                clipboardOptions
                recovery
                leaving
            } else if sync.pairing == .idle || isFailure(sync.pairing) {
                if isJoining { join } else { introduction }
            }
            explanation
        }
        .animation(reduceMotion ? nil : .smooth(duration: 0.3), value: layout)
        .onChange(of: isPanelVisible, initial: true) { _, isVisible in
            isVisible ? sync.watchConnections(true) : leavePage()
        }
        .onDisappear(perform: leavePage)
        .onChange(of: sync.status.isConfigured) { _, isConfigured in
            guard isConfigured else { return }
            isJoining = false
            sync.browseForNearbyDevices(false)
            sync.watchConnections(isPanelVisible)
        }
        #if PASTEPLUS_DEBUG_TOOLS
        .onReceive(NotificationCenter.default.publisher(for: .debugSyncPage)) { page in
            isJoining = page.userInfo?["joins"] as? Bool ?? false
            showsRecoveryCode = page.userInfo?["showsRecoveryCode"] as? Bool ?? false
            usesRecoveryCode = page.userInfo?["usesRecoveryCode"] as? Bool ?? false
            editedDevice = page.userInfo?["edits"] as? String
            draftName = page.userInfo?["name"] as? String ?? ""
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
        return [stage, sync.status.isConfigured, isJoining, showsRecoveryCode, sync.status.devices.map(\.id), sync.status.joinRequests.map(\.id), sync.status.joinWaits.count]
    }

    /// 离开这一页就不再寻找附近的设备。等待配对的窗口留着：用户多半是走到另一台电脑前去了。
    private func leavePage() {
        sync.browseForNearbyDevices(false)
        isJoining = false
        showsRecoveryCode = false
        finishEditing()
        sync.watchConnections(false)
        if case .finished = sync.pairing { sync.cancelPairing() }
    }

    // MARK: - 还没有开始同步

    private var introduction: some View {
        SettingsGroup(
            title: L("跨设备剪贴板", "Clipboard Across Devices"),
            isNew: appState.settings.settingsGuidance.isFeatureUnseen(FeatureBadgeCatalog.deviceSync)
        ) {
            VStack(alignment: .leading, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(L("在一台电脑上复制，另一台马上就能粘贴", "Copy on one computer, paste on another"))
                        .font(PanelDesign.sectionTitleFont)
                        .foregroundStyle(PanelDesign.textPrimary)
                    Text(L(
                        "支持 Mac 和 Windows，文字、图片和文件都可以。只同步以后新复制的内容，以前的历史不会传过去。",
                        "Works between Mac and Windows, with text, images and files. Only new copies are synced; your existing history isn't."
                    ))
                        .font(.system(size: 12))
                        .foregroundStyle(PanelDesign.textMuted)
                }
                HStack(spacing: 8) {
                    Button(L("从这台电脑开始", "Start with This Computer")) {
                        sync.createSpace()
                    }
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    Button(L("加入已有的设备", "Join Existing Devices")) {
                        isJoining = true
                        sync.browseForNearbyDevices(true)
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                }
            }
            .padding(16)
        }
        .id("sync_start")
    }

    private var join: some View {
        VStack(alignment: .leading, spacing: 20) {
            SettingsGroup(
                title: L("加入已有的设备", "Join Existing Devices"),
                footer: L(
                    "先在已经开始同步的电脑上打开“设置 → 同步”，点“添加设备”，它就会出现在上面。",
                    "On a computer that already syncs, open Settings → Sync and click Add Device. It will appear above."
                )
            ) {
                if sync.nearby.isEmpty {
                    HStack(spacing: 10) {
                        ProgressView().controlSize(.small)
                        Text(L("正在寻找附近的电脑…", "Looking for nearby computers…"))
                            .font(PanelDesign.bodyFont)
                            .foregroundStyle(PanelDesign.textMuted)
                        Spacer(minLength: 0)
                    }
                    .padding(16)
                }
                ForEach(sync.nearby) { device in
                    if device.id != sync.nearby.first?.id { SettingsDivider() }
                    HStack(spacing: 12) {
                        AppIcon(
                            systemName: device.platform == .mac ? "laptopcomputer" : "desktopcomputer", size: .lg, style: .subtleContainer
                        )
                        .accessibilityHidden(true)
                        Text(device.name)
                            .font(PanelDesign.bodyFont.weight(.medium))
                            .foregroundStyle(PanelDesign.textPrimary)
                        Spacer(minLength: 8)
                        Button(L("连接", "Connect")) { sync.pair(withNearby: device.id) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    }
                    .padding(.horizontal, 16)
                    .padding(.vertical, 8)
                }
                SettingsDivider()
                inputRow(
                    title: L("找不到？输入它的地址", "Not listed? Enter its address"),
                    prompt: L("例如 100.64.0.3", "e.g. 100.64.0.3"), text: $pairingAddress, action: L("连接", "Connect")
                ) {
                    guard let endpoint = parse(pairingAddress) else { return }
                    sync.pair(at: endpoint)
                }
            }

            if usesRecoveryCode {
                SettingsGroup(
                    title: L("用恢复码加入", "Join with a Recovery Code"),
                    footer: L(
                        "恢复码在已经同步的电脑上，“设置 → 同步”的最下面。",
                        "Find it at the bottom of Settings → Sync on a computer that already syncs."
                    )
                ) {
                    VStack(alignment: .leading, spacing: 10) {
                        PanelTextField(
                            placeholder: "XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX-XXXX",
                            text: $recoveryCode,
                            isMonospaced: true
                        )
                        PanelTextField(
                            placeholder: L("另一台的地址（同一局域网可以不填）", "Address of the other computer (optional on the same network)"),
                            text: $recoveryAddress
                        )
                        HStack(spacing: 8) {
                            Text(L("那台电脑加入了集市吗？", "Has that computer joined a market?"))
                                .font(PanelDesign.bodyFont)
                                .foregroundStyle(PanelDesign.textSecondary)
                            Spacer(minLength: 8)
                            PanelSelectionMenuPicker(
                                selection: $market.choice, options: marketOptions, slotWidth: .standard,
                                accessibilityLabel: L("那台电脑加入的集市", "The market that computer joined")
                            )
                        }
                        SyncMarketFields(draft: $market)
                        HStack(spacing: 8) {
                            Text(L("不在同一个网络时，两台要在同一个集市才能碰面。", "Away from the same network, both computers must be at the same market to meet."))
                                .font(PanelDesign.captionFont)
                                .foregroundStyle(PanelDesign.textMuted)
                                .fixedSize(horizontal: false, vertical: true)
                            Spacer(minLength: 8)
                            Button(L("加入", "Join"), action: joinWithRecoveryCode)
                                .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                                .disabled(recoveryCode.isEmpty || (market.choice != .none && !market.isComplete))
                        }
                    }
                    .padding(16)
                }
            }

            if let inputError { errorText(inputError) }

            HStack(spacing: 8) {
                Button(L("返回", "Back")) {
                    inputError = nil
                    leavePage()
                }
                .buttonStyle(CapsuleActionButtonStyle())
                if !usesRecoveryCode {
                    Button(L("改用恢复码", "Use a Recovery Code")) { usesRecoveryCode = true }
                        .buttonStyle(CapsuleActionButtonStyle())
                }
            }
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
            try sync.joinSpace(recoveryCode: recoveryCode, address: endpoint, relay: relay)
            (recoveryCode, market) = ("", SyncMarketDraft(choice: .none))
        } catch SyncSpaceKey.CodeError.wrongLength {
            inputError = L("恢复码应该有 32 个字符，请检查有没有漏掉。", "A recovery code has 32 characters. Check if some are missing.")
        } catch {
            inputError = L("恢复码不对，请逐字核对。", "This recovery code isn't valid. Check it character by character.")
        }
    }

    private var marketOptions: [PanelSelectionMenuPicker<SyncMarketDraft.Choice>.Option] {
        var options = [PanelSelectionMenuPicker<SyncMarketDraft.Choice>.Option(value: .none, title: L("没有", "No"))]
        if SyncMarket.officialAddress != nil { options.append(.init(value: .official, title: SyncMarket.officialName)) }
        return options + [.init(value: .own, title: L("自己的集市", "Your Own Market"))]
    }

    private func parse(_ text: String) -> SyncEndpoint? {
        inputError = nil
        guard let endpoint = SyncEndpoint(userInput: text) else {
            inputError = L("地址格式不对。可以填 IP 地址，或 Tailscale 里的设备域名。", "Invalid address. Enter an IP address or a Tailscale device name.")
            return nil
        }
        return endpoint
    }

    // MARK: - 配对

    @ViewBuilder
    private var pairingCard: some View {
        switch sync.pairing {
        case .idle:
            EmptyView()
        case let .hosting(until):
            pairingGroup(L("添加设备", "Add Device")) {
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    TimelineView(.periodic(from: .now, by: 1)) { context in
                        Text(L("正在等待另一台电脑…  ", "Waiting for the other computer…  ") + Self.countdown(until, from: context.date))
                            .font(PanelDesign.bodyFont.weight(.medium).monospacedDigit())
                            .foregroundStyle(PanelDesign.textPrimary)
                    }
                    Spacer(minLength: 8)
                    cancelButton
                }
                Text(L(
                    "在另一台电脑的 PastePlus 里打开“设置 → 同步”，点“加入已有的设备”，再选择“\(sync.status.deviceName)”。",
                    "On the other computer, open Settings → Sync in PastePlus, click Join Existing Devices, then choose “\(sync.status.deviceName)”."
                ))
                .font(.system(size: 12))
                .foregroundStyle(PanelDesign.textMuted)
                .fixedSize(horizontal: false, vertical: true)
                if !addresses.isEmpty {
                    Text(L("那边找不到时，输入这台电脑的地址：", "If it isn't listed there, enter this computer's address: ") + addresses)
                        .font(.system(size: 12))
                        .foregroundStyle(PanelDesign.textMuted)
                        .textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        case .connecting:
            pairingGroup(L("加入已有的设备", "Join Existing Devices")) {
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text(L("正在连接…", "Connecting…"))
                        .font(PanelDesign.bodyFont.weight(.medium))
                        .foregroundStyle(PanelDesign.textPrimary)
                    Spacer(minLength: 8)
                    cancelButton
                }
            }
        case let .verifying(digits, deviceName, _, isConfirmed):
            pairingGroup(L("核对数字", "Compare the Numbers")) {
                Text(digits.prefix(3) + " " + digits.dropFirst(3))
                    .font(.system(size: 34, weight: .semibold, design: .monospaced))
                    .foregroundStyle(PanelDesign.textPrimary)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 6)
                    .accessibilityLabel(digits.map(String.init).joined(separator: " "))
                Text(isConfirmed
                    ? L("还需要在“\(deviceName)”上也点一次“一样”。", "Now click They Match on “\(deviceName)” too.")
                    : L("“\(deviceName)”的屏幕上也是这个数字吗？", "Does “\(deviceName)” show the same number?"))
                    .font(PanelDesign.bodyFont)
                    .foregroundStyle(PanelDesign.textSecondary)
                    .frame(maxWidth: .infinity)
                HStack(spacing: 8) {
                    Spacer(minLength: 0)
                    if isConfirmed {
                        ProgressView().controlSize(.small)
                        cancelButton
                    } else {
                        Button(L("不一样", "They Don't Match")) { sync.confirmPairing(matches: false) }
                            .buttonStyle(CapsuleActionButtonStyle())
                        Button(L("一样", "They Match")) { sync.confirmPairing(matches: true) }
                            .buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    }
                    Spacer(minLength: 0)
                }
            }
        case let .finished(deviceName):
            pairingGroup(L("添加设备", "Add Device")) {
                HStack(spacing: 10) {
                    AppIcon(systemName: "checkmark.circle", size: .md, foregroundColor: PanelDesign.success)
                    Text(L("已经和“\(deviceName)”连上，现在复制一次，到那边粘贴试试", "Connected to “\(deviceName)”. Copy something now, then paste it over there."))
                        .font(PanelDesign.bodyFont.weight(.medium))
                        .foregroundStyle(PanelDesign.textPrimary)
                    Spacer(minLength: 8)
                    Button(L("好", "OK")) { sync.cancelPairing() }
                        .buttonStyle(CapsuleActionButtonStyle())
                }
            }
        case let .failed(reason):
            pairingGroup(L("没有连上", "Couldn't Connect")) {
                HStack(spacing: 10) {
                    AppIcon(systemName: "exclamationmark.triangle", size: .md, foregroundColor: PanelDesign.warning)
                    Text(Self.explain(reason))
                        .font(PanelDesign.bodyFont)
                        .foregroundStyle(PanelDesign.textPrimary)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 8)
                    Button(L("好", "OK")) { sync.cancelPairing() }
                        .buttonStyle(CapsuleActionButtonStyle())
                }
            }
        }
    }

    private func pairingGroup(_ title: String, @ViewBuilder content: () -> some View) -> some View {
        SettingsGroup(title: title) {
            VStack(alignment: .leading, spacing: 10, content: content)
                .padding(16)
        }
    }

    private var cancelButton: some View {
        Button(L("取消", "Cancel")) { sync.cancelPairing() }
            .buttonStyle(CapsuleActionButtonStyle())
    }

    private func isFailure(_ state: SyncPairingState) -> Bool {
        if case .failed = state { true } else { false }
    }

    private var addresses: String {
        let port = sync.status.port ?? SyncProtocol.defaultPort
        return sync.status.addresses.prefix(4).map { host in
            port == SyncProtocol.defaultPort ? host : host.contains(":") ? "[\(host)]:\(port)" : "\(host):\(port)"
        }.joined(separator: L("、", ", "))
    }

    private static func countdown(_ until: Date, from now: Date) -> String {
        let seconds = max(0, Int(until.timeIntervalSince(now).rounded(.up)))
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }

    private static func explain(_ failure: SyncPairingFailure) -> String {
        switch failure {
        case .cannotConnect:
            L("连不上那台电脑。请确认它正在等待添加设备，并且两台电脑的网络互通。",
              "Can't reach that computer. Make sure it is waiting to add a device and that both are on a shared network.")
        case .cancelledByPeer: L("对方取消了。", "The other computer cancelled.")
        case .expired: L("等待超时，请重新开始。", "Timed out. Please start again.")
        case .tooManyAttempts: L("失败次数太多，请过 10 分钟再试。", "Too many failed attempts. Try again in 10 minutes.")
        case .connectionLost: L("连接中断，请重新开始。", "The connection was lost. Please start again.")
        }
    }

    // MARK: - 已经开始同步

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
                warning(L("这个恢复码已经换过了，请在其他设备上查看新的恢复码。", "This recovery code has been replaced. Get the new one from another device."))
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
                    L("没有“本地网络”权限，找不到同一局域网里的设备。", "Without Local Network access, devices on your network can't be found."),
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

    private var overview: some View {
        SettingsGroup {
            SettingsRow(title: L("同步剪贴板", "Sync Clipboard"), detail: summary, isHighlighted: highlightedTargetID == "sync_enabled") {
                SettingsToggle(isOn: setting(\.isEnabled))
            }
            .id("sync_enabled")
        }
    }

    private var isEnabled: Bool { appState.settings.sync.isEnabled }

    private var summary: String {
        guard isEnabled else { return L("已关闭，不会连接任何设备", "Off. No devices are connected.") }
        guard sync.status.hasNetwork else { return L("这台电脑没有网络，连上后会自动继续", "This computer is offline. Sync continues once it's back") }
        let online = sync.status.devices.filter(\.connection.isConnected).count
        if online > 0 { return L("已连接 \(online) 台设备", online == 1 ? "1 device connected" : "\(online) devices connected") }
        if let wait = sync.status.joinWaits.first { return L("等“\(wait.name)”同意后开始同步", "Sync starts once “\(wait.name)” allows it") }
        if sync.status.isLookingForDevices {
            return L("正在寻找其他设备，请确认它们开着，并且也打开了同步", "Looking for devices. Make sure sync is on there.")
        }
        if sync.status.devices.isEmpty { return L("还没有其他设备", "No other devices yet") }
        return sync.status.devices.contains { $0.connection == .connecting }
            ? L("正在连接其他设备…", "Connecting to your other devices…") : L("其他设备都不在线", "Other devices are offline")
    }

    private var devices: some View {
        VStack(alignment: .leading, spacing: 8) {
            SettingsGroupHeader(title: L("我的设备", "My Devices")) {
                Button {
                    sync.openPairingWindow()
                } label: {
                    Label(L("添加设备", "Add Device"), appSymbol: "plus")
                }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: sync.status.devices.isEmpty && !sync.status.isLookingForDevices))
                .disabled(!isEnabled || !(sync.pairing == .idle || isFailure(sync.pairing)))
            }
            SettingsGroup {
                SyncDeviceMap(
                    sync: sync, isEnabled: isEnabled, editedDevice: editedDevice, draftName: $draftName,
                    onEdit: { id, name in
                        finishEditing()
                        (draftName, editedDevice) = (name, id)
                    },
                    onDone: finishEditing, onCancel: { editedDevice = nil },
                    onRemove: { confirmRemoval(id: $0.id, name: $0.name) }
                )
                if isEnabled, sync.status.isLookingForDevices || sync.status.devices.contains(where: { $0.connection == .offline }) {
                    SettingsDivider()
                    inputRow(
                        title: L("连不上？输入另一台的地址", "Can't connect? Enter its address"),
                        prompt: L("例如 100.64.0.3", "e.g. 100.64.0.3"), text: $manualAddress, action: L("连接", "Connect")
                    ) {
                        guard let endpoint = parse(manualAddress) else { return }
                        sync.connect(to: endpoint)
                        manualAddress = ""
                    }
                }
            }
            if let inputError { errorText(inputError) }
        }
        .id("sync_devices")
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
            L("它会收不到之后的内容，恢复码也会更换。已经同步到它上面的内容收不回来。",
              "It won't receive anything new, and the recovery code will change. Content already synced to it can't be taken back."),
            action: L("移除", "Remove")
        ) { sync.remove(device: id) }
    }

    private func confirmLeavingMarket() {
        let name = SyncMarket.name(of: sync.status.relay)
        ask(
            L("离开“\(name)”？", "Leave “\(name)”?"),
            L("你的所有设备都会一起离开。之后只有在同一个网络里，或者用 Tailscale 等工具时才能同步。",
              "All your devices leave together. After that, they only sync on the same network or through tools like Tailscale."),
            action: L("离开", "Leave")
        ) { sync.setRelay(address: "", code: "") }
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
                title: L("把这台电脑的复制发给其他设备", "Send Copies to Other Devices"), isEnabled: isEnabled,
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
            SettingsDivider()
            SettingsRow(
                title: L("收到的文件", "Received Files"),
                detail: L("保留 7 天，最多占用 2 GB。收藏了的会一直保留。", "Kept 7 days (up to 2 GB); favorites stay")
            ) {
                Button(L("在访达中显示", "Show in Finder"), action: showReceivedFiles)
                    .buttonStyle(CapsuleActionButtonStyle())
            }
        }
    }

    private var limitOptions: [Int] {
        let current = appState.settings.sync.automaticLimitMB
        return SyncSettings.automaticLimitOptions.contains(current)
            ? SyncSettings.automaticLimitOptions : (SyncSettings.automaticLimitOptions + [current]).sorted()
    }

    private func showReceivedFiles() {
        guard let directory = sync.receivedDirectory else { return }
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        NSWorkspace.shared.open(directory)
    }

    private var recovery: some View {
        SettingsGroup(
            title: L("恢复码", "Recovery Code"),
            footer: L(
                "在新电脑上打开“设置 → 同步”，依次点“加入已有的设备”“改用恢复码”，再输入它。拿到它的人能读到你同步的内容，请像密码一样保管。移除设备后恢复码会更换。",
                "On the new computer, open Settings → Sync, click Join Existing Devices, then Use a Recovery Code, and enter it. Anyone who has it can read what you sync, so keep it like a password. It changes when you remove a device."
            )
        ) {
            VStack(alignment: .leading, spacing: 0) {
                SettingsRow(
                    title: L("不核对数字也能加入", "Join Without Comparing Numbers"),
                    detail: L("另一台电脑不在手边时，新电脑用恢复码就能加入", "Join when other computers aren't nearby"),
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
    }

    private var leaving: some View {
        SettingsGroup {
            SettingsRow(
                title: L("退出同步", "Leave Sync"),
                detail: L("只影响这台电脑，历史记录都会保留", "Only affects this computer. Your history is kept.")
            ) {
                Button(L("退出…", "Leave…"), action: confirmLeaving)
                    .buttonStyle(CapsuleActionButtonStyle())
            }
        }
    }

    @ViewBuilder
    private var explanation: some View {
        SettingsGroup(
            title: L("电脑之间怎么碰面", "How Your Computers Meet"),
            footer: L(
                "哪条路近就自动走哪条，不用你选。暂不支持用 iCloud 或网盘同步，也还没有手机版。",
                "The shortest way is chosen automatically. iCloud, cloud drives, and phones aren't supported yet."
            )
        ) {
            fact(
                "wifi", L("就在身边 · 局域网", "Nearby · Local Network"),
                L("连着同一个路由器，Wi-Fi 和网线都可以。自动找到对方，速度最快。", "On the same router, over Wi-Fi or cable. Computers find each other automatically, and it's the fastest.")
            )
            SettingsDivider()
            fact(
                "point.3.connected.trianglepath.dotted", L("走专线 · Tailscale、ZeroTier 等", "Private Line · Tailscale, ZeroTier and Similar"),
                L("一台在家、一台在公司也能直接连。两台都要登录同一个网络，第一次连接时输入对方的地址。", "Connects directly between home and office. Both computers must be on the same network there. Enter the other one's address the first time.")
            )
            SettingsDivider()
            fact(
                "storefront", L("去集市 · 中继服务器", "At the Market · Relay Server"),
                L("前两条路都走不通时，到集市碰面，由它把内容递过去。什么都不用装，但速度和大小有限制。", "When neither works, they meet at the market, which hands content over. There's nothing to install, but speed and size are limited.")
            )
        }
        .id("sync_network")
        SettingsGroup(title: L("安全与隐私", "Security & Privacy")) {
            fact(
                "lock", L("出门前就锁好 · 端到端加密", "Locked Before It Leaves · End-to-End Encrypted"),
                L("内容在你的电脑上加密，到你的另一台电脑上才解开。钥匙只在这些电脑上，集市和路上的任何人都没有。", "Content is encrypted on your computer and only opened on your other one. The keys stay on those computers. The market and everyone in between never have them.")
            )
            SettingsDivider()
            fact(
                "eye.slash", L("集市知道什么、不知道什么", "What the Market Knows"),
                L("知道：入场码、网络地址、哪几台电脑是一起的、什么时候在线、传了多少。不知道：内容、文件名、电脑的名字。递完就忘，不留存内容。", "It knows your entry code, network address, which computers belong together, when they're online and how much they send. It doesn't know the content, file names or computer names, and it keeps no content.")
            )
            SettingsDivider()
            fact(
                "person.badge.shield.checkmark", L("新电脑要你点头", "New Computers Need Your OK"),
                L("就算恢复码被别人拿到，从集市来的新电脑也要在你已有的电脑上核对数字、点同意，才能加入。", "Even if someone gets your recovery code, a new computer coming through the market can't join until you compare the numbers and allow it on one you already have.")
            )
            SettingsDivider()
            fact(
                "chevron.left.forwardslash.chevron.right", L("代码公开，欢迎自己查", "Open Source. Check It Yourself"),
                L(
                    "不用只听我们说。加密和集市的代码都公开，可以自己看，也可以交给懂的朋友或 AI 审一遍。我们没法证明服务器上跑的就是这份代码，所以钥匙从一开始就不给它。",
                    "Don't just take our word for it. The encryption and market code is public, so read it yourself or have a friend or an AI review it. We can't prove which code a server runs, which is why it never gets the keys."
                ),
                links: [
                    (L("加密的代码", "Encryption Code"), SyncMarket.Source.encryption), (L("集市的代码", "Market Code"), SyncMarket.Source.market),
                    (L("设计说明", "Design Notes"), SyncMarket.Source.design)
                ]
            )
            SettingsDivider()
            fact(
                "server.rack", L("还是不放心，就自己开一个", "Still Unsure? Run Your Own"),
                L("集市的程序也公开，有一台服务器就能自己架，内容只经过你的机器。", "The market program is public too. With a server of your own, content only passes through your machine."),
                links: [(L("架设方法", "How to Set It Up"), SyncMarket.Source.hosting)]
            )
            SettingsDivider()
            fact(
                "globe", L("不加入集市，就不经过服务器", "No Market, No Server"),
                L("只在你的电脑之间直接传，也不用注册账号。用 Tailscale 时它可能用自己的服务器中转，那里同样只看得到加密后的内容。", "Content goes directly between your computers, with no account. Tailscale may relay through its own servers, which also only see encrypted content.")
            )
        }
        .id("sync_security")
    }

    private func fact(_ symbol: String, _ title: String, _ detail: String, links: [(title: String, url: URL)] = []) -> some View {
        HStack(alignment: .top, spacing: 12) {
            AppIcon(systemName: symbol, size: .lg, style: .subtleContainer, foregroundColor: PanelDesign.textSecondary)
            VStack(alignment: .leading, spacing: 3) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(title)
                        .font(PanelDesign.bodyFont.weight(.medium))
                        .foregroundStyle(PanelDesign.textPrimary)
                    Text(detail)
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.textMuted)
                        .lineSpacing(1.5)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .accessibilityElement(children: .combine)
                if !links.isEmpty {
                    HStack(spacing: 8) {
                        ForEach(links, id: \.url) { link in
                            Button { NSWorkspace.shared.open(link.url) } label: { Label(link.title, appSymbol: "arrow.up.right", pointSize: 10) }
                                .buttonStyle(CapsuleActionButtonStyle())
                                .help(link.url.absoluteString)
                        }
                    }
                    .padding(.top, 6)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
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
                ? L("这是唯一的设备，退出后恢复码作废。", "This is the only device, so the recovery code will stop working.")
                : L("这台电脑会忘掉同步密钥和设备名单，其他设备之间照常同步。",
                    "This computer will forget the sync key and device list. Other devices keep syncing with each other."),
            action: L("退出", "Leave")
        ) { sync.leaveSpace() }
    }

    // MARK: - 小部件

    private func ask(_ title: String, _ detail: String, action: String, perform: @escaping () -> Void) {
        confirm(SettingsConfirmation(
            config: PanelConfirmationConfig(title: title, message: detail, confirmTitle: action)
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
