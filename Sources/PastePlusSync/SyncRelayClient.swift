import CryptoKit
import Foundation
import Network

/// 与中继之间常驻的控制连接：登录、知道谁在线、请中继接通另一台设备。内容不走这里。
///
/// 只在引擎的队列上使用。
final class SyncRelayClient: @unchecked Sendable {
    /// 只放登录要用的：设置修改的时间变了，不值得断开重来。
    struct Setup: Equatable {
        var address: String
        var code: String
        /// 现在的空间密钥在前，后面是还没过期的旧钥匙：离线很久的设备拿着旧钥匙回来，也要找得到它。
        var keys: [SyncSpaceKey]
        var device: String
    }

    enum Refusal: String {
        case offline, busy, quota, month, closed, access, unreachable

        var exhaustion: SyncRelayStatus.Exhaustion? {
            switch self {
            case .quota: .day
            case .month: .month
            case .closed: .server
            case .offline, .busy, .access, .unreachable: nil
            }
        }
    }

    struct Caller {
        let key: SyncSpaceKey
        let tag: String
        let purpose: SyncHello.Purpose
    }

    private static let pingInterval: TimeInterval = 25
    static let patience: TimeInterval = 12

    private let queue: DispatchQueue
    private(set) var setup: Setup?
    private(set) var limits = SyncRelayLimits()
    private(set) var state = SyncRelayStatus.State.off { didSet { if state != oldValue { onChange?() } } }

    private(set) var name = ""
    private(set) var usage = SyncRelayStatus.Usage() { didSet { if usage != oldValue { onChange?() } } }
    /// 中继不再传大内容的原因。
    private(set) var exhaustion: SyncRelayStatus.Exhaustion? { didSet { if exhaustion != oldValue { onChange?() } } }
    /// 用到什么时候。到期进不去以后也记着，好说清楚是哪天到的。
    private(set) var plan: SyncRelayPlan? { didSet { if plan != oldValue { onChange?() } } }
    /// 正等着拿连接码的新电脑来，这是连接码的代号。断线重连以后要重新登记。
    var invite: String? { didSet { if invite != oldValue, state == .online { register() } } }

    var onChange: (() -> Void)?
    /// 传给一台设备的大内容快不起来，或者又快了。
    var onPace: ((SyncSpaceKey, String, SyncSlowness?) -> Void)?
    /// 有设备上线了。第一个参数是它所在空间的钥匙。
    var onPresent: ((SyncSpaceKey, String) -> Void)?
    /// 另一台设备请中继接通本机。
    var onCall: ((Caller, NWConnection) -> Void)?
    /// 拿着连接码的新电脑来了。
    var onGuest: ((NWConnection) -> Void)?
    var log: ((String) -> Void)?

    private var address: SyncRelayAddress?
    private var connection: NWConnection?
    private var present: [Set<String>] = []
    private var requests: [String: (Result<NWConnection, RefusalError>) -> Void] = [:]
    private var failures = 0
    private var retry: DispatchWorkItem?
    private var timer: DispatchSourceTimer?
    private var lastHeard: TimeInterval = 0

    struct RefusalError: Error { let reason: Refusal }

    init(queue: DispatchQueue) {
        self.queue = queue
    }

    // MARK: - 启停

    /// 设置、钥匙或身份变了就重新登录，没变则什么也不做。nil 表示不用中继。
    func update(_ new: Setup?) {
        guard new != setup else { return }
        setup = new
        address = new.flatMap { SyncRelayAddress(userInput: $0.address) }
        failures = 0
        drop()
        // 上一份设置连不连得上，和这一份没有关系。先换状态，听到的人才不会把两份混在一起。
        state = address == nil ? .off : .connecting
        (name, usage, exhaustion, plan) = ("", .init(), nil, nil)
        connect()
    }

    /// 网络变了或刚唤醒：原来的连接多半已经不通，直接换一条。
    func reconnect() {
        guard address != nil else { return }
        failures = 0
        drop()
        connect()
    }

    private func drop() {
        retry?.cancel()
        retry = nil
        timer?.cancel()
        timer = nil
        connection?.stateUpdateHandler = nil
        connection?.cancel()
        connection = nil
        present = []
        let waiting = requests.values
        requests = [:]
        for reply in waiting { reply(.failure(.init(reason: .unreachable))) }
    }

    private func connect() {
        guard let address, let connection = Self.open(address, "/v1/control") else { return }
        if case .failed = state {} else { state = .connecting }
        self.connection = connection
        connection.stateUpdateHandler = { [weak self, weak connection] change in
            guard let self, let connection, self.connection === connection else { return }
            switch change {
            case .ready: self.receive(on: connection)
            case .failed, .cancelled, .waiting: self.lose(.unreachable)
            default: break
            }
        }
        connection.start(queue: queue)
        queue.asyncAfter(deadline: .now() + Self.patience) { [weak self, weak connection] in
            guard let self, let connection, self.connection === connection, self.state != .online else { return }
            self.lose(.unreachable)
        }
    }

    /// 断开了，过一会儿再连。准入码不对之类的问题重试也没用，隔久一点。
    private func lose(_ problem: SyncRelayStatus.Problem?) {
        guard connection != nil else { return }
        drop()
        failures += 1
        let delay: TimeInterval = switch problem {
        case .accessDenied, .incompatible: 120
        // 说好了有电脑下线就自动连上，不能让人等太久。
        case .tooManyDevices: 45
        // 多半正在另一台电脑上续费，刚到期时问得勤一些。
        case .expired: [60, 120, 300, 600][min(failures, 4) - 1]
        // 流量已经用完，来问的次数也要省着。
        case .closed: 1800
        default: [1, 2, 5, 10, 30][min(failures, 5) - 1]
        }
        let work = DispatchWorkItem { [weak self] in self?.connect() }
        retry = work
        // 服务器重启后，不要让所有设备在同一刻涌回来。
        queue.asyncAfter(deadline: .now() + delay * .random(in: 0.7...1.3), execute: work)
        // 偶尔断一下不用说，连着几次都不行才算有问题。放在最后：听到的人可能马上换一个中继，那时就不用再重试了。
        if let problem, problem != .unreachable || failures >= 3 { state = .failed(problem) } else if state == .online { state = .connecting }
    }

    static func open(_ address: SyncRelayAddress, _ path: String, token: String? = nil) -> NWConnection? {
        guard let url = address.url(path) else { return nil }
        let options = NWProtocolWebSocket.Options()
        options.autoReplyPing = true
        options.maximumMessageSize = 1 << 20
        if let token { options.setAdditionalHeaders([("Authorization", "Bearer \(token)")]) }
        let parameters = SyncLink.parameters(tls: address.isSecure ? NWProtocolTLS.Options() : nil)
        parameters.defaultProtocolStack.applicationProtocols.insert(options, at: 0)
        return NWConnection(to: .url(url), using: parameters)
    }

    // MARK: - 收发

    private func receive(on connection: NWConnection) {
        connection.receiveMessage { [weak self] data, _, _, error in
            guard let self, self.connection === connection else { return }
            guard let data, error == nil, let message = try? SyncJSON.decode(SyncRelayMessage.self, from: data) else {
                return self.lose(.unreachable)
            }
            self.lastHeard = SyncClock.now
            self.handle(message)
            if self.connection === connection { self.receive(on: connection) }
        }
    }

    private func send(_ message: SyncRelayMessage) {
        if let connection { Self.send(message, on: connection) }
    }

    static func send(_ message: SyncRelayMessage, on connection: NWConnection) {
        guard let data = try? SyncJSON.encode(message) else { return }
        let context = NWConnection.ContentContext(identifier: "text", metadata: [NWProtocolWebSocket.Metadata(opcode: .text)])
        connection.send(content: data, contentContext: context, isComplete: true, completion: .contentProcessed { _ in })
    }

    private func handle(_ message: SyncRelayMessage) {
        guard let setup, let address else { return }
        switch message.type {
        case "challenge":
            guard let nonce = message.nonce.flatMap(Data.init(syncHex:)), nonce.count >= 16 else { return lose(.incompatible) }
            var login = SyncRelayMessage(type: "auth")
            login.v = 1
            login.access = setup.code
            login.spaces = setup.keys.compactMap { key in
                let tag = key.relayTag(of: setup.device), signer = key.relayKey
                guard let signature = try? signer.signature(for: SyncSpaceKey.relayChallenge(host: address.host, nonce: nonce, tag: tag)) else { return nil }
                return .init(key: signer.publicKey.rawRepresentation.syncHex, device: tag, sig: signature.syncHex)
            }
            send(login)
        case "ready":
            failures = 0
            limits = message.limits ?? .init()
            name = SyncEngine.cleanName(message.name ?? "")
            exhaustion = nil
            plan = message.plan
            learn(message.quota)
            present = setup.keys.map { _ in [] }
            for item in message.present ?? [] where present.indices.contains(item.space) { present[item.space].insert(item.device) }
            log?("relay ready, \(present.reduce(0) { $0 + $1.count }) others online")
            keepAlive()
            state = .online
            if invite != nil { register() }
            for (key, tags) in zip(setup.keys, present) { for tag in tags { onPresent?(key, tag) } }
        case "join":
            guard let (space, tag) = place(message) else { return }
            present[space].insert(tag)
            askUsage()
            onPresent?(setup.keys[space], tag)
        case "leave":
            guard let (space, tag) = place(message) else { return }
            present[space].remove(tag)
            askUsage()
        case "pong":
            learn(message.quota)
            // 另一台电脑续了费。
            if let plan = message.plan { self.plan = plan }
        case "pace":
            guard let (space, tag) = place(message) else { return }
            onPace?(setup.keys[space], tag, message.slow.flatMap(SyncSlowness.init))
        case "session":
            guard let reply = message.id.flatMap({ requests.removeValue(forKey: $0) }) else { return }
            guard let token = message.token, let connection = Self.open(address, "/v1/session", token: token) else {
                return reply(.failure(.init(reason: .unreachable)))
            }
            reply(.success(connection))
        case "refused":
            let reason = message.reason.flatMap(Refusal.init) ?? .busy
            if let reason = reason.exhaustion { exhaustion = reason }
            message.id.flatMap { requests.removeValue(forKey: $0) }?(.failure(.init(reason: reason)))
        case "incoming" where message.kind == "pair":
            guard message.id == invite, let token = message.token, let connection = Self.open(address, "/v1/session", token: token) else { return }
            onGuest?(connection)
        case "incoming":
            guard let (space, tag) = place(message), let token = message.token,
                  let connection = Self.open(address, "/v1/session", token: token)
            else { return }
            onCall?(Caller(key: setup.keys[space], tag: tag, purpose: message.kind == "bulk" ? .bulk : .main), connection)
        case "denied":
            log?("relay denied: \(message.reason ?? "?")")
            if let plan = message.plan { self.plan = plan }
            learn(message.quota)
            let problem = SyncRelayStatus.Problem(reason: message.reason)
            lose(problem)
            // 不认这个卡号了，剩多少、用到什么时候都不作数。
            if problem == .accessDenied { (plan, usage) = (nil, .init()) }
        default: break
        }
    }

    private func register() {
        var message = SyncRelayMessage(type: "invite")
        message.id = invite ?? ""
        send(message)
    }

    private func learn(_ usage: SyncRelayStatus.Usage?) {
        guard let usage else { return }
        self.usage = usage
        // 服务器那一份看不出来，等下一次能传大内容时才算恢复。
        if exhaustion != .server || usage.exhaustion != nil { exhaustion = usage.exhaustion }
    }

    func didOpenBulk() { exhaustion = nil }

    private func place(_ message: SyncRelayMessage) -> (Int, String)? {
        guard let space = message.space, present.indices.contains(space), let tag = message.device else { return nil }
        return (space, tag)
    }

    /// 心跳的回答里带着最新的用量和在线台数。
    private func askUsage() { send(SyncRelayMessage(type: "ping")) }

    private func keepAlive() {
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + Self.pingInterval, repeating: Self.pingInterval, leeway: .seconds(2))
        timer.setEventHandler { [weak self] in
            guard let self else { return }
            // 上一次问的还没有回音。
            if SyncClock.now - self.lastHeard > Self.pingInterval * 1.8 { return self.lose(.unreachable) }
            self.askUsage()
        }
        timer.resume()
        self.timer = timer
    }

    // MARK: - 接通

    /// 同一空间里在线的其他设备。
    func others(in key: SyncSpaceKey) -> Set<String> {
        guard let index = setup?.keys.firstIndex(of: key), present.indices.contains(index) else { return [] }
        return present[index]
    }

    /// 这台设备现在在哪个空间里。拿着新钥匙的优先。
    func key(for device: String) -> SyncSpaceKey? {
        guard state == .online, let setup else { return nil }
        return zip(setup.keys, present).first { $0.1.contains($0.0.relayTag(of: device)) }?.0
    }

    /// 请中继接通一台设备。成功时得到一条还没有打开的连接，打开后对面就是它。
    func call(_ tag: String, key: SyncSpaceKey, purpose: SyncHello.Purpose, reply: @escaping (Result<NWConnection, RefusalError>) -> Void) {
        guard state == .online, let space = setup?.keys.firstIndex(of: key) else { return reply(.failure(.init(reason: .unreachable))) }
        let id = Data.syncRandom(8).syncHex
        requests[id] = reply
        var message = SyncRelayMessage(type: "open")
        (message.id, message.space, message.device, message.kind) = (id, space, tag, purpose.rawValue)
        send(message)
        queue.asyncAfter(deadline: .now() + Self.patience) { [weak self] in
            self?.requests.removeValue(forKey: id)?(.failure(.init(reason: .unreachable)))
        }
    }
}
