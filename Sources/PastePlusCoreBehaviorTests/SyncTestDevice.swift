import Foundation
import Network
import os
import PastePlusSync

/// 每一组测试各记各的日志，等不到结果时打印出来。
final class SyncTestLog: @unchecked Sendable {
    @TaskLocal static var current = SyncTestLog()
    private let lock = NSLock()
    private var lines: [String] = []
    private let start = SyncClock.now

    func add(_ line: String) {
        let time = String(format: "%7.3f ", SyncClock.now - start)
        lock.withLock { lines.append(time + line) }
        if Self.isLive { FileHandle.standardError.write(Data((time + line + "\n").utf8)) }
    }

    /// 边跑边打印，查时间花在哪一步时用。
    private static let isLive = CommandLine.arguments.contains("--verbose")

    func contains(_ text: String) -> Bool { count(of: text) > 0 }
    func count(of text: String) -> Int { lock.withLock { lines.count { $0.contains(text) } } }

    func fail(_ reason: String) -> Never {
        dump()
        fatalError(reason)
    }

    func dump() {
        let recent = lock.withLock { lines.suffix(300).map { $0 + "\n" }.joined() }
        FileHandle.standardError.write(Data(recent.utf8))
    }
}

/// 测试用的密钥存放处，不碰真实的钥匙串。
final class SyncMemorySecrets: SyncSecretStore, @unchecked Sendable {
    struct Refused: Error {}

    private let lock = NSLock()
    private var data: Data?
    private var refuses = false

    /// 像钥匙串锁着时一样，读得出来但存不进去。
    var isReadOnly: Bool {
        get { lock.withLock { refuses } }
        set { lock.withLock { refuses = newValue } }
    }

    func read() throws -> Data? { lock.withLock { data } }
    func write(_ data: Data) throws {
        try lock.withLock {
            if refuses { throw Refused() }
            self.data = data
        }
    }
}

/// 一台「设备」：真实的引擎加一块假剪贴板，设备之间走本机回环的真实连接。
final class SyncTestDevice: @unchecked Sendable {
    struct Snapshot {
        var status = SyncStatus()
        var pairing = SyncPairingState.idle
        var received: [SyncIncomingClip] = []
        /// 假剪贴板现在的内容指纹。
        var clipboard: String?
        var offers: [SyncOffer] = []
        var withdrawn: [SyncTimestamp] = []
        var transfers: [SyncTransferStatus] = []
        var deliveries: [SyncDeliveryStatus] = []
        var notices: [SyncNotice] = []
        var nearby: [SyncNearbyDevice] = []
    }

    let name: String
    let directory: URL
    let secrets: SyncMemorySecrets
    let configuration: SyncEngine.Configuration
    private(set) var engine: SyncEngine
    /// 假剪贴板。直接改它，相当于换上了一份没有交给引擎的内容，例如从历史粘贴。
    let clipboard = OSAllocatedUnfairLock<String?>(initialState: nil)
    /// 打开后像真实的应用一样记着自己复制过什么，别的设备来补收时拿得出来。
    var keepsHistory = false
    private let history = OSAllocatedUnfairLock<[SyncTimestamp: SyncLocalClip]>(initialState: [:])
    private let lock = NSLock()
    private var snapshot = Snapshot()
    private var reader: Task<Void, Never>?

    init(_ name: String, copyOf other: SyncTestDevice? = nil, configure: (inout SyncEngine.Configuration) -> Void = { _ in }) throws {
        self.name = name
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("pasteplus-sync-test-\(UUID().uuidString)")
        secrets = SyncMemorySecrets()
        if let other {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            try FileManager.default.copyItem(at: other.directory.appendingPathComponent("sync-state.json"), to: directory.appendingPathComponent("sync-state.json"))
            try secrets.write(other.secrets.read()!)
        }
        var configuration = SyncEngine.Configuration(directory: directory, secrets: secrets, deviceName: name, host: other?.configuration.host ?? name)
        configuration.port = 0
        configuration.isLoopbackOnly = true
        configuration.timing.heartbeat = 0.6
        // 太短的话，构建机器一忙就会误判成断线。
        configuration.timing.probe = 2
        configuration.timing.housekeeping = 0.1
        configuration.timing.retry = [(.infinity, 0.15)]
        configuration.timing.reconnecting = 0.5
        let log = SyncTestLog.current
        configuration.log = { log.add("\(name)  \($0)") }
        configuration.isOnClipboard = { [clipboard] fingerprint in clipboard.withLock { $0 == fingerprint } }
        configuration.recall = { [history] id in history.withLock { $0[id] } }
        configure(&configuration)
        self.configuration = configuration
        engine = try SyncEngine(configuration: configuration)
        listen()
    }

    private func listen() {
        let engine = engine
        reader = Task { [weak self] in
            for await event in engine.events { await self?.handle(event, from: engine) }
        }
    }

    private func handle(_ event: SyncEvent, from engine: SyncEngine) async {
        if case let .clip(clip) = event {
            // 和真实的应用一样：写入前再问一声。
            let isCurrent = await engine.isCurrent(clip.id)
            return lock.withLock {
                snapshot.received.append(clip)
                if isCurrent { clipboard.withLock { $0 = clip.fingerprint } }
            }
        }
        lock.withLock {
            switch event {
            case let .status(status): snapshot.status = status
            case let .notice(notice): snapshot.notices.append(notice)
            case let .pairing(state): snapshot.pairing = state
            case let .offer(offer): snapshot.offers.append(offer)
            case let .offerWithdrawn(id): snapshot.withdrawn.append(id)
            case let .transfer(status): snapshot.transfers.append(status)
            case let .delivery(status): snapshot.deliveries.append(status)
            case let .nearby(devices): snapshot.nearby = devices
            case .clip: break
            }
        }
    }

    var now: Snapshot {
        lock.withLock {
            var now = snapshot
            now.clipboard = clipboard.withLock { $0 }
            return now
        }
    }
    var status: SyncStatus { now.status }
    var endpoint: SyncEndpoint { SyncEndpoint(host: "127.0.0.1", port: status.port ?? 0) }

    /// 存盘的名单里已经有这段文字。
    func hasSaved(_ text: String) -> Bool {
        (try? String(contentsOf: directory.appendingPathComponent("sync-state.json"), encoding: .utf8))?.contains(text) == true
    }

    func isConnected(to other: SyncTestDevice) -> Bool {
        let id = other.status.deviceID
        return status.devices.contains { $0.id == id && $0.connection.isConnected }
    }

    func start() async {
        engine.start()
        // 刚打开时还没收到状态，不能把空状态当成「没有加入同步」。
        await expect("开始监听") { !$0.status.deviceID.isEmpty && (!$0.status.isConfigured || $0.status.port != nil) }
    }

    func createSpace() async {
        engine.start()
        engine.createSpace()
        await expect("建好同步空间") { $0.status.isConfigured && $0.status.port != nil }
    }

    /// 彻底退出再打开，状态从磁盘和「钥匙串」里恢复。
    func restart() async throws {
        engine.stop()
        reader?.cancel()
        lock.withLock { snapshot = Snapshot() }
        engine = try SyncEngine(configuration: configuration)
        listen()
        await start()
    }

    /// 现在没有人用的端口。重启后端口不变，和真实的应用一样。
    static func freePort() -> UInt16 {
        let socket = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        defer { close(socket) }
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { pointer in
                _ = bind(socket, pointer, length)
                _ = getsockname(socket, pointer, &length)
            }
        }
        return UInt16(bigEndian: address.sin_port)
    }

    func shutDown() {
        engine.stop()
        reader?.cancel()
        try? FileManager.default.removeItem(at: directory)
    }

    /// 在这台设备上复制。返回内容指纹。
    @discardableResult
    func copy(_ content: SyncClipContent, presence: SyncPresence = .acting) async throws -> String {
        try await capture(content, presence: presence).fingerprint
    }

    /// 这台设备的剪贴板上出现了新内容：用户复制的，或者别的工具搬来的。
    /// - Parameter delay: 当作过了这么多秒才出现。防循环规则按时间判断，测试不能真的等。
    func capture(
        _ content: SyncClipContent, presence: SyncPresence = .acting, after delay: TimeInterval = 0
    ) async throws -> (fingerprint: String, publication: SyncPublication) {
        let clip = try SyncLocalClip.prepare(
            content, presence: presence, capturedAt: SyncClock.now + delay, application: "测试应用", applicationID: "com.example.test"
        )!
        clipboard.withLock { $0 = clip.fingerprint }
        let publication = await engine.publish(clip)
        if keepsHistory, let id = publication.id { history.withLock { $0[id] = clip } }
        // 先后按毫秒比较。真实的人不可能在一毫秒内换一台电脑再复制一次。
        try await Task.sleep(for: .milliseconds(2))
        return (clip.fingerprint, publication)
    }

    /// 用户从历史里删掉了这一条。
    func forget(_ id: SyncTimestamp) { history.withLock { $0[id] = nil } }

    @discardableResult
    func copy(_ text: String, presence: SyncPresence = .acting) async throws -> String {
        try await copy(SyncClipContent(kind: .text, text: text), presence: presence)
    }

    /// 从历史里选一份内容，指定发给另一台设备。本机的剪贴板不变。
    @discardableResult
    func deliver(_ content: SyncClipContent, to other: SyncTestDevice) throws -> UUID { try deliver(content, to: other.status.deviceID) }

    @discardableResult
    func deliver(_ content: SyncClipContent, to device: String) throws -> UUID {
        let clip = try SyncLocalClip.prepare(content, presence: .acting, capturedAt: SyncClock.now, application: "测试应用")!
        let token = UUID()
        engine.deliver(clip, to: device, as: token)
        return token
    }

    /// 等到条件成立，太久就报错。
    func expect(_ what: String, within limit: TimeInterval = 15, line: Int = #line, _ condition: (Snapshot) -> Bool) async {
        await waitUntil("\(name)：\(what)", within: limit, line: line) { condition(self.now) }
    }
}

func waitUntil(_ what: String, within limit: TimeInterval = 15, line: Int = #line, _ condition: () -> Bool) async {
    let deadline = SyncClock.now + limit
    while !condition() {
        guard SyncClock.now < deadline else { SyncTestLog.current.fail("第 \(line) 行等不到：\(what)") }
        try? await Task.sleep(for: .milliseconds(2))
    }
}

/// 夹在两台设备中间的线路，可以剪断、冻住，用来模拟断网和「连着但不通」。
final class SyncTestCable: @unchecked Sendable {
    private let queue = DispatchQueue(label: "sync-test-cable")
    private let listener: NWListener
    private let target: SyncEndpoint
    private var pairs: [(NWConnection, NWConnection)] = []
    private var isCut = false
    private var isFrozen = false
    private var frozen: [NWConnection] = []
    private var bytesPerSecond: Int?
    private var latency: TimeInterval?
    private(set) var carried = 0
    private var snapPoints: [Int] = []
    private var tape: Data?

    init(to target: SyncEndpoint) async throws {
        self.target = target
        let parameters = NWParameters.tcp
        parameters.requiredInterfaceType = .loopback
        listener = try NWListener(using: parameters, on: .any)
        listener.newConnectionHandler = { [weak self] in self?.accept($0) }
        listener.start(queue: queue)
        let listener = listener
        await waitUntil("线路就绪") { (listener.port?.rawValue ?? 0) != 0 }
    }

    var endpoint: SyncEndpoint { SyncEndpoint(host: "127.0.0.1", port: listener.port!.rawValue) }
    var bytesCarried: Int { queue.sync { carried } }

    /// 从现在起录下另一头发回来的全部字节。
    func record() { queue.sync { tape = Data() } }
    var recording: Data { queue.sync { tape ?? Data() } }

    /// 断开现有连接，也不接受新的。
    func cut() {
        queue.sync {
            isCut = true
            for (a, b) in pairs { a.forceCancel(); b.forceCancel() }
            pairs = []
        }
    }

    /// 只断开现有连接，马上可以重连。
    func snap() {
        cut()
        restore()
    }

    /// 只断开最后拨通的那一条。
    /// - Parameter redials: 断开以后还能不能再拨。
    func snapNewest(redials: Bool = true) {
        queue.sync {
            isCut = !redials
            guard let (a, b) = pairs.popLast() else { return }
            a.forceCancel()
            b.forceCancel()
        }
    }

    /// 从现在起，每传到其中一个字节数就断开一次。不受电脑快慢影响，一定断在传输途中。
    func snap(after points: [Int]) { queue.sync { snapPoints = points.map { carried + $0 } } }
    var snapsLeft: Int { queue.sync { snapPoints.count } }

    /// 每条连接每个方向限速，像走组网工具的中转那样。
    /// - Parameter redials: 还能不能再开新的连接。
    func slowDown(to bytesPerSecond: Int, redials: Bool = true) {
        queue.sync {
            self.bytesPerSecond = bytesPerSecond
            isCut = !redials
        }
    }

    /// 每个方向都晚这么久才到，像隔着一片海。只对之后拨通的连接有效。
    func delay(by seconds: TimeInterval) { queue.sync { latency = seconds } }

    /// 连接都还在，但什么也传不过去。
    func freeze() { queue.sync { isFrozen = true } }

    /// 只有最早拨通的那一条（传消息的）什么也传不过去，像被大内容挤住了。
    func freezeOldest() { queue.sync { frozen = pairs.first.map { [$0.0, $0.1] } ?? [] } }

    func restore() {
        queue.sync {
            isCut = false
            isFrozen = false
        }
    }

    func close() {
        cut()
        listener.cancel()
    }

    private func accept(_ incoming: NWConnection) {
        guard !isCut, !isFrozen else { return incoming.cancel() }
        let outgoing = NWConnection(host: NWEndpoint.Host(target.host), port: NWEndpoint.Port(rawValue: target.port)!, using: .tcp)
        pairs.append((incoming, outgoing))
        incoming.start(queue: queue)
        outgoing.start(queue: queue)
        if let latency {
            carry(incoming, outgoing, latency, Queued())
            carry(outgoing, incoming, latency, Queued())
        } else {
            pump(incoming, outgoing, Pacing())
            pump(outgoing, incoming, Pacing())
        }
    }

    /// 还在路上的数据，先来的先到。nil 表示对方不再发了。
    private final class Queued: @unchecked Sendable { var data: [Data?] = [] }
    /// 按目标速率节流时的下一包发送时刻，避免高频极短定时器在高负载下累计漂移。
    private final class Pacing: @unchecked Sendable { var nextDeadlineNs: UInt64? }

    private func carry(_ from: NWConnection, _ to: NWConnection, _ latency: TimeInterval, _ line: Queued) {
        from.receive(minimumIncompleteLength: 1, maximumLength: 256 << 10) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            let isOver = isComplete || error != nil
            for item in [data.flatMap { $0.isEmpty ? nil : $0 }.map { $0 as Data? }, isOver ? .some(nil) : nil].compactMap(\.self) {
                line.data.append(item)
                self.queue.asyncAfter(deadline: .now() + latency) {
                    if let data = line.data.removeFirst() { to.send(content: data, completion: .contentProcessed { _ in }) } else { to.cancel() }
                }
            }
            if isOver { from.cancel() } else { self.carry(from, to, latency, line) }
        }
    }

    private func pump(_ from: NWConnection, _ to: NWConnection, _ pacing: Pacing) {
        // 限速时每片目标 ~25ms（最小 4 KiB 保持慢线进度细腻，最大 256 KiB），避免 4 MB/s 下 4 KiB 切片触发数千次亚毫秒定时器漂移。
        let maxLength = bytesPerSecond.map { min(256 << 10, max(4 << 10, $0 / 40)) } ?? (256 << 10)
        from.receive(minimumIncompleteLength: 1, maximumLength: maxLength) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            // 冻住的连接即使后来恢复，也不会再通。
            if self.isFrozen || self.frozen.contains(where: { $0 === from }) { return }
            if let data, !data.isEmpty {
                self.carried += data.count
                if self.tape != nil, self.pairs.contains(where: { $0.1 === from }) { self.tape?.append(data) }
                if let point = self.snapPoints.first, self.carried >= point {
                    self.snapPoints.removeFirst()
                    for (a, b) in self.pairs { a.forceCancel(); b.forceCancel() }
                    self.pairs = []
                    return
                }
                to.send(content: data, completion: .contentProcessed { [weak self] error in
                    guard let self, error == nil else { return from.cancel() }
                    guard let bytesPerSecond = self.bytesPerSecond else {
                        pacing.nextDeadlineNs = nil
                        return self.pump(from, to, pacing)
                    }
                    let nowNs = DispatchTime.now().uptimeNanoseconds
                    let sliceNs = UInt64(Double(data.count) / Double(bytesPerSecond) * 1_000_000_000)
                    let floorNs = nowNs > sliceNs ? nowNs - sliceNs : 0
                    let targetNs = max(pacing.nextDeadlineNs ?? nowNs, floorNs) + sliceNs
                    pacing.nextDeadlineNs = targetNs
                    if targetNs <= nowNs {
                        self.pump(from, to, pacing)
                    } else {
                        self.queue.asyncAfter(deadline: DispatchTime(uptimeNanoseconds: targetNs)) {
                            self.pump(from, to, pacing)
                        }
                    }
                })
            } else if isComplete || error != nil {
                from.cancel()
                to.send(content: nil, contentContext: .finalMessage, isComplete: true, completion: .contentProcessed { _ in to.cancel() })
            }
        }
    }
}

/// 直接按协议收发的一方，可以在任何一步不守规矩。
struct SyncRawPeer {
    let identity: SyncDeviceIdentity
    private let connection: NWConnection
    private(set) var session: SyncHandshake.Session

    /// 给出恢复码就作为已经加入的设备连接，否则请求配对。
    init(to endpoint: SyncEndpoint, key: SyncSpaceKey? = nil, identity: SyncDeviceIdentity = SyncDeviceIdentity()) async throws {
        self.identity = identity
        connection = NWConnection(host: NWEndpoint.Host(endpoint.host), port: NWEndpoint.Port(rawValue: endpoint.port)!, using: .tcp)
        connection.start(queue: DispatchQueue(label: "sync-raw-peer"))
        var handshake = SyncHandshake(initiator: true, mode: key.map { .link($0.linkKeys) } ?? .pairing, staticKey: identity.privateKey)
        Self.transmit(Data((key == nil ? "PPP1" : "PPL1").utf8) + (try handshake.write()), on: connection)
        guard let reply = await Self.frame(on: connection) else { throw SyncError.closed }
        try handshake.read(reply)
        Self.transmit(try handshake.write(), on: connection)
        session = try handshake.finish()
    }

    mutating func send(_ message: SyncPairingMessage) async throws {
        Self.transmit(try session.sending.seal(Data([6]) + SyncJSON.encode(message)), on: connection)
    }

    mutating func send(_ message: SyncMessage, key: SyncSpaceKey) throws {
        let (meta, body) = try message.encoded()
        try send(meta: meta, body: body, key: key)
    }

    mutating func send(meta: Data, body: Data = Data(), key: SyncSpaceKey) throws {
        let envelope = try SyncEnvelope.seal(header: .init(k: key.keyID, from: identity.id), meta: meta, body: body, key: key.envelopeKey)
        Self.transmit(try session.sending.seal(Data([1]) + envelope), on: connection)
    }

    /// 把收到的都丢掉，直到对方断开。
    func waitUntilClosed() async {
        while await Self.frame(on: connection) != nil {}
        connection.cancel()
    }

    /// 对方断开时返回 nil。
    mutating func receive() async throws -> SyncPairingMessage? {
        guard let frame = await Self.frame(on: connection) else { return nil }
        return try SyncJSON.decode(SyncPairingMessage.self, from: session.receiving.open(frame).dropFirst())
    }

    private static func transmit(_ data: Data, on connection: NWConnection) {
        connection.send(content: Data.bigEndian(UInt32(data.count)) + data, completion: .contentProcessed { _ in })
    }

    private static func frame(on connection: NWConnection) async -> Data? {
        guard let head = await take(4, connection) else { return nil }
        return await take(head.reduce(0) { $0 << 8 | Int($1) }, connection)
    }

    private static func take(_ count: Int, _ connection: NWConnection) async -> Data? {
        await withCheckedContinuation { continuation in
            connection.receive(minimumIncompleteLength: count, maximumLength: count) { data, _, _, _ in
                continuation.resume(returning: data?.count == count ? data : nil)
            }
        }
    }
}
