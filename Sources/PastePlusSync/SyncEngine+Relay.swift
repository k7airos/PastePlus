import Foundation
import Network

/// 想加入同步、正等着用户同意的设备。
public struct SyncJoinRequest: Sendable, Equatable, Identifiable {
    public let id: String
    public let name: String
    public let platform: SyncPlatform
    /// 两边屏幕上显示同样的 6 位数字，对得上才是同一台。
    public let digits: String
}

/// 本机正等着其他设备同意。
public struct SyncJoinWait: Sendable, Equatable {
    /// 要去哪台设备上点同意。
    public let name: String
    public let digits: String
}

/// 经过中继连接。
///
/// 中继只负责把两台设备的连接接在一起，之后仍是两台设备自己握手、加密，和直连是同一套做法。
/// 所以中继看不到内容，也冒充不了任何一台设备；有直连时始终优先直连。
extension SyncEngine {
    // MARK: - 设置

    /// 换上一个中继之前先问过它：填错一个字就存下来的话，所有电脑会一起断开。
    /// - Parameter isRenewal: 给现在用的这张上网卡续费，天数接在后面，一起用它的人也接着用。不是的话，原来那张不受影响。
    /// - Returns: 不能用的原因。能用时已经换好，其他设备会自动跟上。
    public func useRelay(address: String, code: String, isRenewal: Bool = false) async -> SyncRelayStatus.Problem? {
        var question = SyncRelayMessage(type: "redeem")
        question.access = code
        if isRenewal { question.renews = true }
        return await sign(question, at: address)
    }

    /// 开始免费试用。准入码由中继发，用户不用填。
    public func startTrial(at address: String) async -> SyncRelayStatus.Problem? {
        await sign(SyncRelayMessage(type: "trial"), at: address)
    }

    private func sign(_ question: SyncRelayMessage, at address: String) async -> SyncRelayStatus.Problem? {
        await withCheckedContinuation { continuation in
            queue.async { [self] in
                guard let server = SyncRelayAddress(userInput: address) else { return continuation.resume(returning: .unreachable) }
                var question = question
                if let old = vault.relay, SyncRelayAddress(userInput: old.address) == server { question.previous = old.code }
                SyncRelayErrand.run(question, at: server, on: queue) { [weak self] result in
                    guard let self else { return continuation.resume(returning: .unreachable) }
                    switch result {
                    case let .failure(problem):
                        self.log("relay turned down \(question.type): \(problem)")
                        continuation.resume(returning: problem)
                    case let .success(answer):
                        if self.vault.isConfigured {
                            self.adopt(relay: .init(
                                address: address, code: answer.access ?? question.access ?? "", changedAt: SyncClock.wallMillis,
                                isTrial: question.type == "trial" || answer.plan?.isTrial == true
                            ))
                            self.broadcastInfo()
                        }
                        continuation.resume(returning: nil)
                    }
                }
            }
        }
    }

    /// 快到期和到期各提醒一次。每台电脑各提醒各的：不知道用户在哪一台前面。
    func remindOfPlan() {
        guard let plan = relay.plan else { return }
        if plan.isTrial, vault.state.hasTried != true {
            vault.state.hasTried = true
            saveSoon()
            emitStatus()
        }
        let reminder = SyncPlanReminder(until: plan.until, isOver: plan.isOver)
        guard plan.end.timeIntervalSinceNow < 3 * 24 * 3600, vault.state.remindedPlan != reminder else { return }
        vault.state.remindedPlan = reminder
        saveSoon()
        emitter.yield(.notice(.relayPlan(plan)))
    }

    /// 换一个中继，不先问它；或者填空地址停用，这时准入码可以留着，以后好重新开启。其他设备会自动跟上。
    public func setRelay(address: String, code: String) {
        queue.async {
            guard self.vault.isConfigured else { return }
            self.adopt(relay: .init(address: address, code: code, changedAt: SyncClock.wallMillis))
            self.broadcastInfo()
        }
    }

    public var relaySettings: SyncRelaySettings? { queue.sync { vault.relay } }

    /// 别的设备那里有一份更新的设置：跟上，再告诉其他设备。
    ///
    /// 只有一种不跟：它是试用，本机用的是买来的上网卡。两台各自开通过再凑到一起时，留下付过钱的那个。
    func follow(_ theirs: SyncRelaySettings, from id: String?) {
        guard theirs.isValid, theirs.changedAt > vault.relay?.changedAt ?? 0 else { return }
        if var own = vault.relay, own.outranksTrials, theirs.isTrial, !theirs.address.isEmpty {
            switch relay.state {
            // 本机的已经不能用了，例如退了款。
            case .failed(.expired), .failed(.accessDenied): break
            case .online:
                // 当成刚改过的，所有设备就都会跟上它。
                own.changedAt = theirs.changedAt + 1
                adopt(relay: own)
                return broadcastInfo()
            // 还不知道本机的能不能用，等服务器回话。
            default: return heldTrial = theirs
            }
        }
        adopt(relay: theirs)
        broadcastInfo(except: id)
    }

    /// 服务器回话了：记下现在用的是不是试用，再处理刚才没有决定的。
    private func reviewRelaySettings() {
        if relay.state == .online, let isTrial = vault.relay.map({ _ in relay.plan?.isTrial == true }), vault.relay?.isTrial != isTrial {
            vault.relay?.isTrial = isTrial
            saveSoon()
        }
        if let trial = heldTrial {
            heldTrial = nil
            follow(trial, from: nil)
        }
        // 退款或到期。换码之前接通的连接记在原来的码上，服务器不会替我们断开。
        if [.failed(.expired), .failed(.accessDenied)].contains(relay.state) {
            for link in links.values.filter(\.isRelayed) { link.close() }
        }
    }

    func adopt(relay settings: SyncRelaySettings) {
        guard settings.isValid else { return }
        heldTrial = nil
        vault.relay = settings
        saveNow()
        updateRelay()
        reviewInvite()
        emitStatus()
    }

    /// 钥匙、身份、设置和开关，任何一样变了都要重新登录。没有变化时什么也不做。
    func updateRelay() {
        guard isRunning, vault.isConfigured, let settings = vault.relay, !settings.address.isEmpty else { return relay.update(nil) }
        relay.update(.init(address: settings.address, code: settings.code, keys: vault.usableKeys, device: vault.identity.id))
    }

    func listenToRelay() {
        relay.log = { [weak self] in self?.log($0) }
        relay.onChange = { [weak self] in
            self?.reviewRelaySettings()
            self?.remindOfPlan()
            self?.reviewQuota()
            self?.emitStatus()
        }
        relay.onGuest = { [weak self] in self?.admitGuest($0) }
        relay.onPresent = { [weak self] key, tag in self?.didAppear(tag, in: key) }
        relay.onPace = { [weak self] key, tag, slowness in
            guard let self, let device = self.vault.state.devices.first(where: { key.relayTag(of: $0.id) == tag }) else { return }
            self.setSlowness(slowness, of: self.peer(device.id))
        }
        relay.onCall = { [weak self] caller, connection in self?.accept(caller, connection) }
    }

    var relayStatus: SyncRelayStatus {
        var status = SyncRelayStatus()
        status.address = vault.relay?.address ?? ""
        status.state = relay.state
        status.name = relay.name
        status.usage = relay.usage
        if relay.state == .online {
            status.onlineDevices = [vault.identity.id] + vault.state.devices.map(\.id).filter { relay.key(for: $0) != nil }
        }
        if relay.state == .online { status.exhaustion = relay.exhaustion }
        status.plan = relay.plan
        status.hasTried = vault.state.hasTried == true
        status.isPaused = vault.relay.map { $0.address.isEmpty && !$0.code.isEmpty } ?? false
        return status
    }

    /// 中继隔几秒说一次谁慢。好一阵没有再说，就是已经传完，或者那条连接不在了。
    private func setSlowness(_ slowness: SyncSlowness?, of peer: SyncPeer) {
        peer.slowness = slowness
        peer.slownessTimer?.cancel()
        peer.slownessTimer = nil
        if slowness != nil {
            let work = DispatchWorkItem { [weak self, weak peer] in
                if let self, let peer { self.setSlowness(nil, of: peer) }
            }
            peer.slownessTimer = work
            queue.asyncAfter(deadline: .now() + 8, execute: work)
        }
        emitStatus()
    }

    // MARK: - 接通

    private func didAppear(_ tag: String, in key: SyncSpaceKey) {
        guard isRunning else { return }
        guard let device = vault.state.devices.first(where: { key.relayTag(of: $0.id) == tag }) else {
            // 刚用恢复码加入、谁也不认识时，由本机去找别人。已经在同步里的等对方来，免得两边互相拨。
            if key == vault.space, vault.state.epoch == 0 { dialUnknown(relayTag: tag, key: key) }
            return
        }
        let peer = peer(device.id)
        peer.saidGoodbye = false
        // 服务器那边刚断过一次的话，正等着开的传输连接也作废了，马上再开。
        if peer.main?.isRelayed == true { resumeTransfers(from: device.id) }
        guard peer.main == nil || peer.main?.isAwaitingPong == true else { return }
        // 正在拨的都是直连地址，不等它们一个个超时。
        peer.attempt?.cancel()
        peer.attempt = nil
        scheduleDial(device.id, after: vault.identity.id < device.id ? 0 : 0.6, evenIfConnected: true)
    }

    /// 刚用恢复码加入，还没有被哪台设备认下：隔一会儿再问一遍在线的设备。
    func dialUnknownThroughRelay() {
        guard vault.state.epoch == 0, let space = vault.space else { return }
        for tag in relay.others(in: space) { dialUnknown(relayTag: tag, key: space) }
    }

    private func dialUnknown(relayTag tag: String, key: SyncSpaceKey) {
        let now = SyncClock.now
        guard now - (lastRelayedDial[tag] ?? -.infinity) > 15, !links.values.contains(where: { $0.isRelayed && !$0.isClosed && $0.relayTag == tag }) else { return }
        lastRelayedDial[tag] = now
        relay.call(tag, key: key, purpose: .main) { [weak self] result in
            guard let self, case let .success(connection) = result else { return }
            let link = self.relayed(connection, key: key, purpose: .main, tag: tag)
            self.links[link.number] = link
            link.onOpen = { [weak self] in self?.begin($0) }
            link.onClose = { [weak self] link, _ in self?.links[link.number] = nil }
            link.start(timeout: self.configuration.timing.handshake)
        }
    }

    private func relayed(_ connection: NWConnection, key: SyncSpaceKey, purpose: SyncHello.Purpose, tag: String, isInitiator: Bool = true) -> SyncLink {
        let link = SyncLink(number: makeLinkNumber(), relayed: connection, key: key, isInitiator: isInitiator, identity: vault.identity, queue: queue)
        link.purpose = purpose
        link.relayTag = tag
        return link
    }

    /// 作为一次拨号里的一条路线。
    func call(_ device: String, key: SyncSpaceKey, purpose: SyncHello.Purpose, reply: @escaping (SyncLink?, SyncRelayClient.Refusal?) -> Void) {
        let tag = key.relayTag(of: device)
        relay.call(tag, key: key, purpose: purpose) { [weak self] result in
            guard let self else { return }
            switch result {
            case let .success(connection):
                if purpose == .bulk { self.relay.didOpenBulk() }
                reply(self.relayed(connection, key: key, purpose: purpose, tag: tag), nil)
            case let .failure(error):
                self.log("relay refused \(purpose.rawValue) to \(device): \(error.reason.rawValue)")
                reply(nil, error.reason)
            }
        }
    }

    private func accept(_ caller: SyncRelayClient.Caller, _ connection: NWConnection) {
        let waiting = links.values.count { !$0.isInitiator && !$0.isRegistered && $0.purpose == .main }
        guard isRunning, waiting < 16 else { return }
        let link = relayed(connection, key: caller.key, purpose: caller.purpose, tag: caller.tag, isInitiator: false)
        links[link.number] = link
        link.onOpen = { [weak self] in self?.begin($0) }
        link.onClose = { [weak self] link, reason in
            self?.links[link.number] = nil
            self?.log("relayed #\(link.number) did not open: \(reason)")
        }
        link.start(timeout: configuration.timing.handshake)
    }

    /// 专门传大内容的连接。用完额度时，正等着它的内容不用再等了。
    func openRelayedBulk(to id: String) {
        guard let peer = peers[id], !peer.isCallingBulk, !peer.bulk.contains(where: { !$0.isClosed }), let key = relay.key(for: id) else { return }
        peer.isCallingBulk = true
        call(id, key: key, purpose: .bulk) { [weak self, weak peer] link, refusal in
            peer?.isCallingBulk = false
            guard let self else { return }
            guard let link else {
                if let exhaustion = refusal?.exhaustion { self.stopRelayedTransfers(from: id, canResume: exhaustion == .day) }
                return
            }
            guard peer?.main != nil else { return link.close() }
            self.links[link.number] = link
            link.onOpen = { [weak self] in self?.begin($0) }
            link.onClose = { [weak self] link, _ in self?.links[link.number] = nil }
            link.start(timeout: self.configuration.timing.handshake)
        }
    }

    // MARK: - 新设备要先问过用户

    /// 恢复码走漏时，有了中继，任何地方的人都连得过来。所以没见过的设备经过中继加入时，要有人在已有的设备上点同意。
    ///
    /// 局域网和组网工具里的不用：能连到这里，已经说明在用户自己的网络里。
    func askToJoin(_ hello: SyncHello, on link: SyncLink) {
        if declinedUntil > SyncClock.now { return reject(link, .declined) }
        if let old = approvals[hello.device] { old.link.close() }
        guard approvals.count < 3, let transcript = link.transcript else { return link.close() }
        link.isWaitingForApproval = true
        let name = Self.cleanName(hello.name ?? "")
        approvals[hello.device] = SyncApproval(
            link: link, hello: hello,
            request: .init(id: hello.device, name: name.isEmpty ? L10n.unknownDevice : name, platform: hello.platform ?? .mac, digits: Self.approvalDigits(transcript))
        )
        log("asking the user about \(hello.device)")
        send(.wait(.init(name: vault.state.name)), on: link)
        emitStatus()
        queue.asyncAfter(deadline: .now() + configuration.timing.pairingWindow) { [weak link] in
            if let link, link.isWaitingForApproval { link.close(.timedOut) }
        }
    }

    func receive(_ wait: SyncWait, on link: SyncLink) {
        guard vault.state.epoch == 0, link.isInitiator, let transcript = link.transcript else { return }
        link.isWaitingForApproval = true
        joinWaits[link.number] = .init(name: Self.cleanName(wait.name), digits: Self.approvalDigits(transcript))
        emitStatus()
    }

    /// 6 位数字由握手摘要算出，每条连接都不同，中继和其他人算不出来。
    package static func approvalDigits(_ transcript: Data) -> String {
        let value = Data.syncSHA256(Data("pasteplus-approve-v1".utf8), transcript).prefix(8).reduce(UInt64(0)) { $0 << 8 | UInt64($1) }
        return String(format: "%06d", Int(value % 1_000_000))
    }

    /// 用户在这台设备上同意或拒绝了一台新设备。
    public func answerJoinRequest(_ id: String, approves: Bool) {
        queue.async {
            guard let approval = self.approvals[id] else { return }
            if approves { return self.approve(id) }
            self.approvals[id] = nil
            // 拿着恢复码的人可以换个身份马上再来，所以拒绝之后安静一会儿。
            self.declinedUntil = SyncClock.now + 60
            self.reject(approval.link, .declined)
            self.emitStatus()
        }
    }

    func approve(_ id: String) {
        guard let approval = approvals.removeValue(forKey: id) else { return }
        approval.link.isWaitingForApproval = false
        approved.insert(id)
        log("approved \(id)")
        welcome(approval.hello, on: approval.link)
        emitStatus()
    }

    func forgetApproval(of link: SyncLink) {
        joinWaits[link.number] = nil
        for (id, approval) in approvals where approval.link === link { approvals[id] = nil }
    }
}

struct SyncApproval {
    let link: SyncLink
    let hello: SyncHello
    let request: SyncJoinRequest
}
