import Foundation
import Network

/// 让不在同一个网络的新电脑加入。
///
/// 一台给出连接码，另一台输入，两台经过中继碰头，用连接码当钥匙握手，然后交接空间密钥和中继设置。
/// 给出连接码的那台不用有人守着：只有拿着连接码的才握得上手，而它只能用一次。
extension SyncEngine {
    private static let inviteLifetime: TimeInterval = 24 * 3600

    // MARK: - 给出连接码

    /// 生成一个连接码，通过 `SyncStatus.invite` 给出。要先登录了中继。原来的那个作废。
    public func createInvite() {
        queue.async { [self] in
            guard vault.isConfigured, relay.state == .online, let settings = vault.relay else { return }
            vault.invite = SyncOpenInvite(invite: SyncInvite(relay: settings.address), until: Date().addingTimeInterval(Self.inviteLifetime))
            saveNow()
            registerInvite()
        }
    }

    public func withdrawInvite() {
        queue.async { self.closeInvite() }
    }

    /// 在中继上登记，拿着连接码的电脑才找得到这里。重启以后没过期的照样有效。
    func registerInvite() {
        guard isRunning, let open = vault.invite else { return }
        Task.detached { [weak self] in
            let key = open.invite.makeKey()
            self?.queue.async { [weak self] in
                guard let self, self.vault.invite == open else { return }
                self.inviteKey = key
                self.relay.invite = key.inviteID
                self.emitStatus()
            }
        }
    }

    func closeInvite() {
        (inviteKey, inviteGuest, relay.invite) = (nil, nil, nil)
        guard vault.invite != nil else { return }
        vault.invite = nil
        saveSoon()
        emitStatus()
    }

    /// 换了中继、过了期，连接码就没有用了。
    func reviewInvite() {
        guard let open = vault.invite else { return }
        if open.until < Date() || open.invite.relay != vault.relay?.address { closeInvite() }
    }

    /// 拿着连接码的电脑来了。
    func admitGuest(_ connection: NWConnection) {
        // 拿着连接码的人可以一直来敲门，同时只应付这么几个。
        guard isRunning, let inviteKey, guests.count < 3 else { return }
        let link = SyncLink(number: makeLinkNumber(), relayed: connection, key: inviteKey, isInitiator: false, identity: vault.identity, queue: queue)
        links[link.number] = link
        guests.insert(link.number)
        var guest: SyncDeviceRecord?
        link.onFrame = { [weak self] link, frame in
            guard let self else { return }
            guard let message = Self.pairingMessage(in: frame) else { return link.close(.malformed) }
            switch message.step {
            case .confirm where guest == nil:
                // 一个连接码只认第一台。它那句「加入好了」可能丢在路上，所以同一台还可以再来。
                guard let record = message.device, record.isValid, record.publicKey == link.remotePublicKey, record.id != self.vault.identity.id,
                      self.inviteGuest ?? record.id == record.id, let space = self.vault.space
                else { return link.close(.authenticationFailed) }
                guest = record
                self.inviteGuest = record.id
                // 拿着新钥匙连过来时不用再问。
                self.approved.insert(record.id)
                self.send(.init(step: .welcome, space: self.handover(space), relay: self.vault.relay), on: link)
            case .done:
                guard let guest else { return link.close(.malformed) }
                link.close()
                self.closeInvite()
                self.admit(guest)
                self.finishWaiting(guest)
                self.emitter.yield(.notice(.deviceJoined(name: guest.name)))
            default: link.close(.malformed)
            }
        }
        link.onClose = { [weak self] link, reason in
            self?.links[link.number] = nil
            self?.guests.remove(link.number)
            self?.log("guest #\(link.number) left: \(reason)")
        }
        link.start(timeout: configuration.timing.handshake)
        queue.asyncAfter(deadline: .now() + configuration.timing.handshake * 2) { [weak link] in link?.close(.timedOut) }
    }

    // MARK: - 用连接码加入

    /// 加入给出连接码的那台电脑所在的同步空间，经过通过 `.pairing` 给出。
    /// 已经和别的电脑在同步的要先退出，免得两组混在一起。
    public func join(with invite: SyncInvite) {
        queue.async { [self] in
            guard vault.state.devices.isEmpty, let visit = beginVisit() else { return }
            Task.detached { [weak self] in
                let key = invite.makeKey()
                self?.queue.async { [weak self] in self?.meet(invite, key, visit) }
            }
        }
    }

    private func meet(_ invite: SyncInvite, _ key: SyncSpaceKey, _ visit: Int) {
        guard isVisiting(visit) else { return }
        guard let address = SyncRelayAddress(userInput: invite.relay) else { return endVisit(.cannotConnect) }
        var question = SyncRelayMessage(type: "meet")
        question.id = key.inviteID
        SyncRelayErrand.run(question, at: address, on: queue) { [weak self] result in
            guard let self, self.isVisiting(visit) else { return }
            switch result {
            case let .success(answer):
                guard let token = answer.token, let connection = SyncRelayClient.open(address, "/v1/session", token: token) else {
                    return self.endVisit(.cannotConnect)
                }
                self.introduceItself(on: connection, key)
            case let .failure(problem):
                self.log("could not meet: \(problem)")
                self.endVisit(problem == .unknownInvite ? .unknownInvite : .cannotConnect)
            }
        }
    }

    private func introduceItself(on connection: NWConnection, _ key: SyncSpaceKey) {
        let link = SyncLink(number: makeLinkNumber(), relayed: connection, key: key, isInitiator: true, identity: vault.identity, queue: queue)
        hold(link)
        link.onOpen = { [weak self] link in
            guard let self else { return }
            var record = self.selfRecord
            record.addedAt = SyncClock.wallMillis
            self.send(.init(step: .confirm, device: record), on: link)
        }
        link.onFrame = { [weak self] link, frame in
            guard let self else { return }
            guard let message = Self.pairingMessage(in: frame), message.step == .welcome, let host = self.accept(message.space, from: link) else {
                return link.close(.malformed)
            }
            self.send(.init(step: .done), on: link)
            link.onClose = nil
            link.closeAfterSending()
            self.move(into: host, relay: message.relay)
        }
        link.onClose = { [weak self] _, _ in self?.endVisit(.connectionLost) }
        link.start(timeout: configuration.timing.handshake)
        queue.asyncAfter(deadline: .now() + configuration.timing.handshake * 2) { [weak link] in link?.close(.timedOut) }
    }
}
