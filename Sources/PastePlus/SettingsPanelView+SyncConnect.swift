import PastePlusCore
import PastePlusSync
import SwiftUI

/// 连接另一台电脑：两台都点同一个按钮，就能看到对方。不在同一个 Wi-Fi 时换成连接码。
struct SyncConnectPanel: View {
    enum Step: Hashable { case nearby, remote }

    @ObservedObject var sync: SyncController
    @ObservedObject var desk: SyncMarketDesk
    @Binding var step: Step
    /// 换了语言要跟着重画。
    let language: AppLanguage
    let onRecoveryCode: () -> Void
    let onCancel: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// 找了一会儿还没有找到，多半不在同一个网络。
    @State private var isTakingLong = false
    @State private var code = ""
    @State private var error: String?
    @State private var didCopy = false

    private var isAlone: Bool { sync.status.devices.isEmpty }
    private var relay: SyncRelayStatus { sync.status.relay }
    private var isChangingServer: Bool { desk.draft.choice == .own && !relay.address.isEmpty }
    private var hasRemoteRelay: Bool { sync.status.invite != nil || relay.state == .online || relay.state == .connecting && !relay.address.isEmpty }
    private var hasCode: Bool { !code.trimmingCharacters(in: .whitespaces).isEmpty }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            switch step {
            case .nearby: nearby
            case .remote: remote
            }
        }
        .padding(16)
        .animation(reduceMotion ? nil : .smooth(duration: 0.3), value: isTakingLong)
        .task(id: step) {
            isTakingLong = false
            guard step == .nearby else { return prepareInvite() }
            try? await Task.sleep(for: .seconds(8))
            isTakingLong = !Task.isCancelled
        }
        .onAppear {
            // 连接码多半是从另一台发过来、刚刚复制的。
            let copied = ClipboardCoordinator.shared.pasteboard.string(forType: .string) ?? ""
            guard isAlone, let parsed = SyncInvite(userInput: copied, relay: SyncMarket.officialAddress),
                  parsed != sync.status.invite?.invite else { return }
            code = copied.trimmingCharacters(in: .whitespacesAndNewlines)
            step = .remote
        }
        .onChange(of: relay.state) { prepareInvite() }
    }

    // MARK: - 就在旁边

    private var nearby: some View {
        VStack(alignment: .leading, spacing: 14) {
            if sync.nearby.isEmpty {
                instruction(L("在另一台电脑上也打开这一页，点“连接另一台电脑”", "Open this page on the other computer and click Connect Another Computer there too"))
            } else {
                instruction(L("找到了，点一下就连", "Found it. Click to connect"))
            }
            HStack(spacing: 8) {
                Button { step = .remote } label: {
                    Label(
                        isTakingLong && sync.nearby.isEmpty ? L("没找到？换个方式连接", "Not found? Try another way") : L("不在同一个 Wi-Fi", "On a different network"),
                        appSymbol: "globe", pointSize: 11
                    )
                    .contentTransition(.opacity)
                }
                .buttonStyle(CapsuleActionButtonStyle(isProminent: isTakingLong && sync.nearby.isEmpty))
                Spacer(minLength: 8)
                Button(L("取消", "Cancel"), action: onCancel).buttonStyle(CapsuleActionButtonStyle())
            }
        }
    }

    // MARK: - 不在同一个 Wi-Fi

    private var remote: some View {
        VStack(alignment: .leading, spacing: 14) {
            if isChangingServer {
                instruction(SyncMarket.isOfficial(relay.address) ? L("换成自己的服务器", "Switch to Your Own Server") : L("更改服务器", "Change Server"))
                SyncMarketJoin(desk: desk, relay: relay)
            } else if hasRemoteRelay {
                if let invite = sync.status.invite?.invite {
                    instruction(L("在另一台电脑上点“连接另一台电脑 → 不在同一个 Wi-Fi”，填上它", "On the other computer, click Connect Another Computer, then On a different network, and enter this"))
                    HStack(spacing: 12) {
                        Text(invite.text(omitting: SyncMarket.officialAddress))
                            .font(.system(size: 24, weight: .semibold, design: .monospaced))
                            .foregroundStyle(PanelDesign.textPrimary)
                            .lineLimit(1)
                            .minimumScaleFactor(0.5)
                            .textSelection(.enabled)
                            .transition(.opacity)
                        Button { copy(invite) } label: {
                            Label(didCopy ? L("已复制", "Copied") : L("复制", "Copy"), appSymbol: didCopy ? "checkmark" : "doc.on.doc", pointSize: 11)
                                .contentTransition(.opacity)
                        }
                        .buttonStyle(CapsuleActionButtonStyle(isProminent: !hasCode))
                    }
                    SyncSharingNote(lead: L("24 小时内有效，只能用一次。请只用来连接自己的电脑。", "Works once within 24 hours. Use it only for your own computers. "))
                } else {
                    HStack(spacing: 10) {
                        ProgressView().controlSize(.small)
                        instruction(L("正在生成连接码…", "Getting a connection code…"))
                    }
                }
                if isAlone {
                    SettingsDivider().padding(.horizontal, -16)
                    codeEntry(showsSharingNote: sync.status.invite == nil)
                }
            } else {
                if isAlone {
                    codeEntry(showsSharingNote: true)
                    SettingsDivider().padding(.horizontal, -16)
                }
                VStack(alignment: .leading, spacing: 4) {
                    instruction(isAlone
                        ? L("都还没有连接码？在这台上开通\(SyncMarket.officialName)", "No code yet? Turn on \(SyncMarket.officialName) here")
                        : L("开通\(SyncMarket.officialName)，在哪都能连", "Turn on \(SyncMarket.officialName) to connect from anywhere"))
                    Text(L("开通一台就够，其他电脑跟着用", "One computer is enough. The others share it"))
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.textMuted)
                }
                if let trouble = SyncMarket.trouble(of: relay) {
                    Text(trouble)
                        .font(PanelDesign.captionFont)
                        .foregroundStyle(PanelDesign.warning)
                }
                SyncMarketJoin(desk: desk, relay: relay)
            }
            // 换服务器的表单自己带着「取消」。
            if !isChangingServer {
                HStack(spacing: 8) {
                    Button { step = .nearby } label: { Label(L("就在旁边", "It's nearby"), appSymbol: "arrow.uturn.backward", pointSize: 11) }
                        .buttonStyle(CapsuleActionButtonStyle())
                    Spacer(minLength: 8)
                    Menu {
                        Button(relay.address.isEmpty || SyncMarket.isOfficial(relay.address) ? L("用自己的服务器…", "Use Your Own Server…") : L("更改服务器…", "Change Server…")) {
                            desk.edit(.own)
                        }
                        if isAlone { Button(L("用备用钥匙加入…", "Join with the Spare Key…"), action: onRecoveryCode) }
                    } label: {
                        Text(L("其他方式", "Other Ways"))
                    }
                    .buttonStyle(CapsuleActionButtonStyle())
                    .menuIndicator(.hidden)
                    .fixedSize()
                    Button(L("取消", "Cancel"), action: onCancel).buttonStyle(CapsuleActionButtonStyle())
                }
            }
        }
    }

    /// 另一台已经有连接码的，填上就行，不用在这台上再开通一次。
    private func codeEntry(showsSharingNote: Bool) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            instruction(L("另一台上有连接码？填在这里", "Got a code on the other computer? Enter it here"))
            HStack(spacing: 8) {
                PanelTextField(placeholder: L("例如 5E0ZS-H99HH", "e.g. 5E0ZS-H99HH"), text: $code, isMonospaced: true, onSubmit: join)
                    .onChange(of: code) { error = nil }
                Button(L("连接", "Connect"), action: join)
                    .buttonStyle(CapsuleActionButtonStyle(isProminent: hasCode))
                    .disabled(!hasCode)
            }
            if showsSharingNote { SyncSharingNote() }
            if let error {
                Text(error)
                    .font(PanelDesign.captionFont)
                    .foregroundStyle(PanelDesign.danger)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private func instruction(_ text: String) -> some View {
        Text(text)
            .font(PanelDesign.bodyFont.weight(.medium))
            .foregroundStyle(PanelDesign.textPrimary)
            .fixedSize(horizontal: false, vertical: true)
            .contentTransition(.opacity)
    }

    /// 连上服务器就马上有连接码，不用再点一下。
    private func prepareInvite() {
        if step == .remote, relay.state == .online, sync.status.invite == nil { sync.createInvite() }
    }

    /// 填的多半是连接码。填了另一台的地址也行，用 Tailscale 的人会这样连。
    private func join() {
        error = nil
        if let invite = SyncInvite(userInput: code, relay: SyncMarket.officialAddress) {
            if invite == sync.status.invite?.invite {
                error = L("这是这台电脑自己的连接码，请在另一台电脑上输入。", "That's this computer's own code. Enter it on the other computer.")
            } else {
                sync.join(with: invite)
            }
        } else if code.contains(where: { ".:".contains($0) }), !code.contains("@"), let endpoint = SyncEndpoint(userInput: code) {
            sync.pair(at: endpoint)
        } else {
            error = L("连接码不对。在另一台上点“复制”，整段粘贴过来。", "That code isn't right. Click Copy on the other computer and paste all of it.")
        }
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

/// 点头连接之前就说清楚：连上以后，新复制的内容会互相自动同步。
struct SyncSharingNote: View {
    var lead = ""

    var body: some View {
        Text(lead + L("连上后，两边的全部电脑会互相看到，新复制的内容自动同步。", "Once connected, all computers on both sides can see each other, and new copies sync automatically."))
            .font(PanelDesign.captionFont)
            .foregroundStyle(PanelDesign.textMuted)
            .fixedSize(horizontal: false, vertical: true)
    }
}

/// 正在配对：连接中、核对数字、连好了，或者没有连上。
struct SyncPairingPanel: View {
    @ObservedObject var sync: SyncController
    let onRetry: () -> Void
    let onRemote: () -> Void
    let onCancel: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            switch sync.pairing {
            case .idle, .hosting: EmptyView()
            case .connecting:
                line { ProgressView().controlSize(.small) } text: { Text(L("正在连接…", "Connecting…")) } actions: {
                    Button(L("取消", "Cancel"), action: onCancel).buttonStyle(CapsuleActionButtonStyle())
                }
            case let .verifying(digits, deviceName, _, isConfirmed): verify(digits, deviceName, isConfirmed)
            case .finished:
                line { AppIcon(systemName: "checkmark.circle", size: .md, foregroundColor: PanelDesign.success) } text: {
                    Text(L("连上了！在这里复制，到那边粘贴试试", "Connected! Copy something here, then paste it over there"))
                } actions: {
                    Button(L("好", "OK")) { sync.cancelPairing() }.buttonStyle(CapsuleActionButtonStyle())
                }
                Text(L(
                    "两边新复制的文字、图片和文件都会自动同步。只想传文件，就在下面关掉自动发送。",
                    "Text, images and files copied on either side now sync automatically. To only send files, turn off automatic sending below."
                ))
                .font(PanelDesign.captionFont)
                .foregroundStyle(PanelDesign.textMuted)
                .fixedSize(horizontal: false, vertical: true)
            case let .failed(reason):
                line { AppIcon(systemName: "exclamationmark.triangle", size: .md, foregroundColor: PanelDesign.warning) } text: {
                    Text(Self.explain(reason))
                } actions: { EmptyView() }
                HStack(spacing: 8) {
                    if [.cannotConnect, .expired].contains(reason) {
                        Button { onRemote() } label: { Label(L("不在同一个 Wi-Fi", "On a different network"), appSymbol: "globe", pointSize: 11) }
                            .buttonStyle(CapsuleActionButtonStyle())
                    }
                    Spacer(minLength: 8)
                    Button(L("算了", "Not Now"), action: onCancel).buttonStyle(CapsuleActionButtonStyle())
                    if reason != .tooManyAttempts {
                        Button(L("再试一次", "Try Again"), action: onRetry).buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                    }
                }
            }
        }
        .padding(16)
    }

    private func line(
        @ViewBuilder icon: () -> some View, @ViewBuilder text: () -> some View, @ViewBuilder actions: () -> some View
    ) -> some View {
        HStack(spacing: 10) {
            icon()
            text()
                .font(PanelDesign.bodyFont.weight(.medium))
                .foregroundStyle(PanelDesign.textPrimary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            actions()
        }
    }

    private func verify(_ digits: String, _ deviceName: String, _ isConfirmed: Bool) -> some View {
        VStack(spacing: 10) {
            Text(digits.prefix(3) + " " + digits.dropFirst(3))
                .font(.system(size: 34, weight: .semibold, design: .monospaced))
                .foregroundStyle(PanelDesign.textPrimary)
                .accessibilityLabel(digits.map(String.init).joined(separator: " "))
            Text(isConfirmed
                ? L("再到“\(deviceName)”上点一次“一样”", "Now click They Match on “\(deviceName)” too")
                : L("“\(deviceName)”上也是这个数字吗？", "Does “\(deviceName)” show the same number?"))
                .font(PanelDesign.bodyFont)
                .foregroundStyle(PanelDesign.textSecondary)
            SyncSharingNote().multilineTextAlignment(.center)
            HStack(spacing: 8) {
                if isConfirmed {
                    ProgressView().controlSize(.small)
                    Button(L("取消", "Cancel"), action: onCancel).buttonStyle(CapsuleActionButtonStyle())
                } else {
                    Button(L("不一样", "They Don't Match")) { sync.confirmPairing(matches: false) }.buttonStyle(CapsuleActionButtonStyle())
                    Button(L("一样", "They Match")) { sync.confirmPairing(matches: true) }.buttonStyle(CapsuleActionButtonStyle(isProminent: true))
                }
            }
        }
        .frame(maxWidth: .infinity)
    }

    private static func explain(_ failure: SyncPairingFailure) -> String {
        switch failure {
        case .cannotConnect: L("没连上。两台电脑可能不在同一个 Wi-Fi", "Couldn't connect. The computers may be on different networks")
        case .cancelledByPeer: L("另一台取消了", "The other computer cancelled")
        case .expired: L("等了太久，先停下了", "Stopped after waiting too long")
        case .tooManyAttempts: L("失败次数太多，过 10 分钟再试", "Too many failed attempts. Try again in 10 minutes")
        case .connectionLost: L("连接断了", "The connection was lost")
        case .unknownInvite: L("这个连接码不对，或者已经用过。在另一台上重新生成一个", "This code is wrong or already used. Get a new one on the other computer")
        }
    }
}
