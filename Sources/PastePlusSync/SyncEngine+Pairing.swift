import Foundation
import Network

/// 配对时的消息，走不带空间密钥的加密连接。
package struct SyncPairingMessage: Codable, Equatable, Sendable {
    package enum Step: String, Codable, Sendable {
        /// 加入方 → 主人：随机数的承诺值。
        case offer
        /// 主人 → 加入方：随机数。
        case nonce
        /// 加入方 → 主人：公开随机数，此后两边各自算出 6 位数字。
        case reveal
        /// 加入方的用户确认数字一致，附上自己的名片。
        case confirm
        /// 两边都确认后，主人交出空间密钥。
        case welcome
        case done
        case cancel
    }

    package var step: Step
    package var name: String?
    package var platform: SyncPlatform?
    package var value: Data?
    package var device: SyncDeviceRecord?
    package var space: SyncRekey?
    /// 用连接码加入时，连同中继的设置一起交过去，之后才连得上。
    package var relay: SyncRelaySettings?

    package init(
        step: Step, name: String? = nil, platform: SyncPlatform? = nil, value: Data? = nil, device: SyncDeviceRecord? = nil, space: SyncRekey? = nil,
        relay: SyncRelaySettings? = nil
    ) {
        self.step = step
        self.name = name
        self.platform = platform
        self.value = value
        self.device = device
        self.space = space
        self.relay = relay
    }

    enum CodingKeys: String, CodingKey {
        case step, name, platform = "os", value, device, space, relay
    }
}

/// 只在引擎的队列上使用。
final class SyncPairingSession: @unchecked Sendable {
    let link: SyncLink
    let isHost: Bool
    let nonce = Data.syncRandom(32)
    fileprivate var commitment: Data?
    fileprivate var peerName = ""
    fileprivate var peerPlatform = SyncPlatform.mac
    fileprivate var digits: String?
    fileprivate var isConfirmed = false
    fileprivate var peerRecord: SyncDeviceRecord?
    fileprivate var sentWelcome = false

    init(link: SyncLink, isHost: Bool) {
        self.link = link
        self.isHost = isHost
    }
}

struct SyncPairingContext {
    fileprivate(set) var windowUntil: Date?
    fileprivate(set) var session: SyncPairingSession?
    fileprivate var attempt: SyncLink?
    /// 正在用连接码加入，每次的编号都不同。取消以后，那一次的结果就不理了。
    fileprivate var visit: Int?
    fileprivate var failures: [TimeInterval] = []

    /// 本机刚去连别人，数字还没出来。
    var isReachingOut: Bool { attempt != nil || session.map { !$0.isHost && $0.digits == nil } ?? false }

    /// 只在窗口打开、且没有别的设备正在配对时才接受。
    var acceptsConnections: Bool { (session == nil || isReachingOut) && (windowUntil.map { $0 > Date() } ?? false) }
}

extension SyncEngine {
    private static let maximumFailures = 5
    private static let failureWindow: TimeInterval = 600
    private static let verificationTimeout: TimeInterval = 120

    // MARK: - 公开方法

    /// 打开「添加设备」窗口，等另一台设备来连。
    public func openPairingWindow() {
        queue.async { [self] in
            guard isRunning, vault.isConfigured, pairing.session == nil else { return }
            let now = SyncClock.now
            pairing.failures.removeAll { now - $0 > Self.failureWindow }
            guard pairing.failures.count < Self.maximumFailures else { return emit(.failed(.tooManyAttempts)) }
            let until = Date().addingTimeInterval(configuration.timing.pairingWindow)
            pairing.windowUntil = until
            transport.refreshAdvertisement()
            emit(.hosting(until: until))
            queue.asyncAfter(deadline: .now() + configuration.timing.pairingWindow) { [weak self] in
                guard let self, self.pairing.windowUntil == until, self.pairing.session == nil else { return }
                self.closePairing()
                self.emit(.failed(.expired))
            }
        }
    }

    /// 关闭配对窗口，或取消正在进行的配对。
    public func cancelPairing() {
        queue.async {
            self.closePairing()
            self.emit(.idle)
        }
    }

    /// 在局域网里寻找正在等待配对的设备，结果通过 `.nearby` 给出。
    public func browseForNearbyDevices(_ enabled: Bool) {
        queue.async { self.transport.browseForPairing(enabled) }
    }

    /// 加入附近那台设备所在的同步空间。自己先建了一个、还没有别的设备时也可以，原来的不要了。
    public func pair(withNearby id: String) {
        queue.async {
            guard let endpoint = self.transport.endpoint(ofNearby: id) else { return self.emit(.failed(.cannotConnect)) }
            self.beginJoining(endpoint)
        }
    }

    /// 按地址加入，用于 Tailscale 等发现不了对方的网络。
    public func pair(at endpoint: SyncEndpoint) {
        queue.async {
            if let target = endpoint.networkEndpoint { self.beginJoining(target) }
        }
    }

    /// 用户核对 6 位数字的结果。
    public func confirmPairing(matches: Bool) {
        queue.async {
            guard let session = self.pairing.session, let digits = session.digits, !session.isConfirmed else { return }
            guard matches else {
                self.send(.init(step: .cancel), session)
                session.link.closeAfterSending()
                self.endPairing(countsAsFailure: true)
                return self.emit(.idle)
            }
            session.isConfirmed = true
            self.emit(.verifying(digits: digits, deviceName: session.peerName, platform: session.peerPlatform, confirmed: true))
            if session.isHost {
                self.welcomeIfReady(session)
            } else {
                var record = self.selfRecord
                record.addedAt = SyncClock.wallMillis
                self.send(.init(step: .confirm, device: record), session)
            }
        }
    }

    // MARK: - 流程

    func closePairing() {
        guard pairing.windowUntil != nil || pairing.session != nil || pairing.attempt != nil || pairing.visit != nil else { return }
        if let session = pairing.session {
            send(.init(step: .cancel), session)
            session.link.closeAfterSending()
        }
        pairing.attempt?.onClose = nil
        pairing.attempt?.close()
        endPairing(countsAsFailure: false)
    }

    /// 开始用连接码加入。正在配对时返回 nil。
    func beginVisit() -> Int? {
        guard pairing.session == nil, pairing.attempt == nil, pairing.visit == nil else { return nil }
        pairing.visit = makeLinkNumber()
        emit(.connecting)
        return pairing.visit
    }

    func isVisiting(_ visit: Int) -> Bool { pairing.visit == visit }
    func hold(_ link: SyncLink) { pairing.attempt = link }

    func endVisit(_ failure: SyncPairingFailure) {
        endPairing(countsAsFailure: false)
        emit(.failed(failure))
    }

    /// 正等着局域网里的电脑，它却用连接码加入了：不用再等。
    func finishWaiting(_ guest: SyncDeviceRecord) {
        guard pairing.windowUntil != nil, pairing.session == nil else { return }
        endPairing(countsAsFailure: false)
        emit(.finished(deviceName: guest.name))
    }

    private func endPairing(countsAsFailure: Bool) {
        if countsAsFailure { pairing.failures.append(SyncClock.now) }
        (pairing.session, pairing.windowUntil, pairing.attempt, pairing.visit) = (nil, nil, nil, nil)
        transport.refreshAdvertisement()
    }

    private func emit(_ state: SyncPairingState) { emitter.yield(.pairing(state)) }

    private func beginJoining(_ endpoint: NWEndpoint) {
        guard vault.state.devices.isEmpty, pairing.session == nil, pairing.attempt == nil, pairing.visit == nil else { return }
        emit(.connecting)
        let link = SyncLink(number: makeLinkNumber(), dialing: endpoint, mode: .pairing, identity: vault.identity, queue: queue)
        pairing.attempt = link
        link.onOpen = { [weak self] link in
            guard let self else { return }
            self.pairing.attempt = nil
            let session = self.beginSession(link, isHost: false)
            self.send(.init(
                step: .offer, name: self.vault.state.name, platform: .mac, value: SyncPairingCode.commitment(for: session.nonce)
            ), session)
        }
        link.onClose = { [weak self] _, _ in
            guard let self, self.pairing.attempt != nil else { return }
            self.pairing.attempt = nil
            self.emit(.failed(.cannotConnect))
        }
        link.start(timeout: configuration.timing.handshake)
    }

    func hostPairing(on link: SyncLink) {
        guard pairing.acceptsConnections else { return link.close() }
        // 两台同时点了对方。只留一条，两边算出来的是同一条。
        if pairing.isReachingOut {
            guard let theirs = link.remotePublicKey, theirs.lexicographicallyPrecedes(vault.identity.publicKey) else {
                // 让它自己收起这一条。真是另一台来连，过一会儿再回绝。
                return queue.asyncAfter(deadline: .now() + 3) { link.close() }
            }
            for own in [pairing.attempt, pairing.session?.link] {
                own?.onClose = nil
                own?.close()
            }
            (pairing.attempt, pairing.session) = (nil, nil)
        }
        _ = beginSession(link, isHost: true)
        transport.refreshAdvertisement()
    }

    private func beginSession(_ link: SyncLink, isHost: Bool) -> SyncPairingSession {
        let session = SyncPairingSession(link: link, isHost: isHost)
        pairing.session = session
        link.onFrame = { [weak self] link, frame in
            guard let self, let session = self.pairing.session, session.link === link else { return }
            guard let message = Self.pairingMessage(in: frame) else { return link.close(.malformed) }
            self.receive(message, session)
        }
        link.onClose = { [weak self] link, _ in
            guard let self, let session = self.pairing.session, session.link === link else { return }
            // 对方加入成功后会先断开；主人已经交出钥匙，就按成功处理。
            if session.isHost, session.sentWelcome { return self.finishHosting(session) }
            self.endPairing(countsAsFailure: session.digits != nil)
            self.emit(.failed(.connectionLost))
        }
        queue.asyncAfter(deadline: .now() + Self.verificationTimeout) { [weak self, weak session] in
            guard let self, let session, self.pairing.session === session else { return }
            session.link.onClose = nil
            session.link.close(.timedOut)
            self.endPairing(countsAsFailure: true)
            self.emit(.failed(.expired))
        }
        return session
    }

    private func send(_ message: SyncPairingMessage, _ session: SyncPairingSession) { send(message, on: session.link) }

    func send(_ message: SyncPairingMessage, on link: SyncLink) {
        if let data = try? SyncJSON.encode(message) { link.send(pairing: data) }
    }

    static func pairingMessage(in frame: SyncLink.Frame) -> SyncPairingMessage? {
        guard case let .pairing(data) = frame else { return nil }
        return try? SyncJSON.decode(SyncPairingMessage.self, from: data)
    }

    private func receive(_ message: SyncPairingMessage, _ session: SyncPairingSession) {
        switch (message.step, session.isHost) {
        case (.offer, true) where session.commitment == nil:
            guard message.value?.count == 32 else { return session.link.close(.malformed) }
            session.commitment = message.value
            introduce(message, session)
            send(.init(step: .nonce, name: vault.state.name, platform: .mac, value: session.nonce), session)
        case (.nonce, false) where session.digits == nil:
            guard let theirs = message.value, theirs.count == 32 else { return session.link.close(.malformed) }
            introduce(message, session)
            send(.init(step: .reveal, value: session.nonce), session)
            verify(session, joiner: session.nonce, host: theirs)
        case (.reveal, true) where session.digits == nil:
            // 公开的随机数必须和一开始承诺的一致，否则就是中间人在试探。
            guard let theirs = message.value, let commitment = session.commitment, SyncPairingCode.commitment(for: theirs) == commitment else {
                return session.link.close(.authenticationFailed)
            }
            verify(session, joiner: theirs, host: session.nonce)
        case (.confirm, true) where session.digits != nil:
            guard let record = message.device, record.isValid, record.publicKey == session.link.remotePublicKey else {
                return session.link.close(.authenticationFailed)
            }
            session.peerRecord = record
            welcomeIfReady(session)
        case (.welcome, false) where session.isConfirmed:
            join(session, message.space)
        case (.done, true) where session.sentWelcome:
            session.link.close()
        case (.cancel, _):
            session.link.onClose = nil
            session.link.close()
            endPairing(countsAsFailure: session.digits != nil)
            emit(.failed(.cancelledByPeer))
        default:
            session.link.close(.malformed)
        }
    }

    private func introduce(_ message: SyncPairingMessage, _ session: SyncPairingSession) {
        let name = Self.cleanName(message.name ?? "")
        session.peerName = name.isEmpty ? L10n.unknownDevice : name
        session.peerPlatform = message.platform ?? .mac
    }

    private func verify(_ session: SyncPairingSession, joiner: Data, host: Data) {
        guard let transcript = session.link.transcript else { return session.link.close(.malformed) }
        let digits = SyncPairingCode.digits(transcript: transcript, joinerNonce: joiner, hostNonce: host)
        session.digits = digits
        emit(.verifying(digits: digits, deviceName: session.peerName, platform: session.peerPlatform, confirmed: false))
    }

    /// 两边的用户都确认了，才交出空间密钥。
    private func welcomeIfReady(_ session: SyncPairingSession) {
        guard session.isConfirmed, session.peerRecord != nil, !session.sentWelcome, let space = vault.space else { return }
        session.sentWelcome = true
        send(.init(step: .welcome, space: handover(space)), session)
    }

    private func finishHosting(_ session: SyncPairingSession) {
        if let record = session.peerRecord, record.id != vault.identity.id { admit(record) }
        endPairing(countsAsFailure: false)
        emit(.finished(deviceName: session.peerName))
    }

    private func join(_ session: SyncPairingSession, _ space: SyncRekey?) {
        guard let handover = accept(space, from: session.link) else { return session.link.close(.malformed) }
        send(.init(step: .done), session)
        vault.state.reachable[handover.host.id] = session.link.remoteEndpoint
        session.link.onClose = nil
        session.link.closeAfterSending()
        move(into: handover, relay: nil)
    }

    // MARK: - 交接

    struct Handover {
        let key: SyncSpaceKey
        let space: SyncRekey
        /// 交出钥匙的那台。
        let host: SyncDeviceRecord
    }

    func handover(_ key: SyncSpaceKey) -> SyncRekey {
        SyncRekey(epoch: vault.state.epoch, seed: key.seed, devices: [selfRecord] + vault.state.devices, removed: vault.state.removed)
    }

    /// 对方交来的空间。交出它的那台必须在名单里。
    func accept(_ space: SyncRekey?, from link: SyncLink) -> Handover? {
        guard let space, let key = SyncSpaceKey(seed: space.seed), SyncProtocol.epochs.contains(space.epoch),
              let host = space.devices.first(where: { $0.publicKey == link.remotePublicKey }), space.devices.allSatisfy(\.isValid)
        else { return nil }
        return Handover(key: key, space: space, host: host)
    }

    /// 新电脑拿到了钥匙，记进名单。
    func admit(_ record: SyncDeviceRecord) {
        if self.record(record.id) == nil {
            vault.state.devices.append(record)
            saveSoon()
            broadcastInfo()
        }
        emitStatus()
    }

    func move(into handover: Handover, relay: SyncRelaySettings?) {
        endPairing(countsAsFailure: false)
        if vault.isConfigured {
            // 自己先建了一个，还没有别的电脑。正等着加入它的，拿的是旧恢复码。
            for approval in Array(approvals.values) { approval.link.close() }
            closeInvite()
            forgetCopies()
            vault.abandonSpace()
        }
        // 用那一组正在用的中继。它们没有时，把自己的带过去；它们只是试用、自己的是买来的，也带过去。
        let theirs = relay.flatMap { $0.isValid ? $0 : nil }
        var own = vault.relay
        own?.changedAt = 1
        let bringsOwn = theirs == nil || own?.outranksTrials == true && theirs?.isTrial == true
        vault.relay = bringsOwn ? own : theirs
        heldTrial = bringsOwn ? theirs : nil
        let space = handover.space
        join(handover.key, epoch: space.epoch, devices: space.devices, removed: space.removed)
        emit(.finished(deviceName: handover.host.name))
    }
}
