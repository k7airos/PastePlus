import CryptoKit
import Foundation
import PastePlusSync

/// 一台真实的中继服务器，跑在单独的进程里，只听本机回环。
final class SyncTestRelay: @unchecked Sendable {
    static let code = "relay-test-code"
    let port = SyncTestDevice.freePort()
    private let program: String
    private let options: [String]
    private var process = Process()

    var address: String { "http://127.0.0.1:\(port)" }
    var settings: (address: String, code: String) { (address, Self.code) }

    init(_ program: String, _ options: [String] = []) async throws {
        (self.program, self.options) = (program, options)
        try await start()
    }

    func start() async throws {
        process = Process()
        process.executableURL = URL(fileURLWithPath: program)
        process.arguments = ["-listen", "127.0.0.1:\(port)", "-code", Self.code, "-memory-mb", "256"] + options
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        let deadline = SyncClock.now + 10
        while (try? await URLSession.shared.data(from: URL(string: address + "/healthz")!)) == nil {
            guard SyncClock.now < deadline else { SyncTestLog.current.fail("中继没有启动") }
            try await Task.sleep(for: .milliseconds(20))
        }
    }

    func stop() {
        process.terminate()
        process.waitUntilExit()
    }
}

/// 经过真实的中继服务器同步。需要 Go，由 Scripts/test-relay.sh 运行，不在日常测试里。
enum SyncRelayTests {
    static func runAll(relay: String, windows: String?) async throws {
        let wanted = CommandLine.arguments.firstIndex(of: "--only").map { CommandLine.arguments[($0 + 1)...] } ?? []
        try await withThrowingTaskGroup(of: String.self) { group in
            func add(_ name: String, _ test: @escaping @Sendable () async throws -> Void) {
                guard wanted.isEmpty || wanted.contains(name) else { return }
                group.addTask {
                    let start = SyncClock.now
                    try await SyncTestLog.$current.withValue(SyncTestLog()) { try await test() }
                    return "\(name) (\(String(format: "%.1f", SyncClock.now - start)) s)"
                }
            }
            for (name, test) in tests { add(name) { try await test(relay) } }
            if let windows { for (name, test) in windowsTests { add(name) { try await test(relay, windows) } } }
            for try await line in group { print(line) }
        }
        print("Sync relay checks passed")
    }

    private static let tests: [(String, @Sendable (String) async throws -> Void)] = [
        ("joining", joiningNeedsApproval),
        ("declined", declinedDeviceGetsNothing),
        ("content", contentArrivesIntactWithinTheLimits),
        ("quota", quotaStopsOnlyLargeContent),
        ("direct", directConnectionReplacesTheRelay),
        ("fallback", relayTakesOverWhenDirectIsLost),
        ("removal while offline", offlineDevicesLearnTheNewKey),
        ("settings", everyDeviceFollowsTheSettings),
        ("restart", devicesReturnAfterTheRelayRestarts),
        ("three devices", threeDevicesShareOneRelay),
    ]

    private static let windowsTests: [(String, @Sendable (String, String) async throws -> Void)] = []

    /// 互相不知道地址的设备，只能靠中继找到对方。
    static func device(_ name: String, automaticLimit: Int64 = 1 << 30) throws -> SyncTestDevice {
        try SyncTestDevice(name) {
            $0.sharesAddresses = false
            $0.preferences.automaticLimit = automaticLimit
            $0.timing.directRetry = 0.3
        }
    }

    static func host(_ name: String, _ relay: SyncTestRelay, automaticLimit: Int64 = 1 << 30) async throws -> SyncTestDevice {
        let device = try device(name, automaticLimit: automaticLimit)
        await device.createSpace()
        device.engine.setRelay(address: relay.address, code: SyncTestRelay.code)
        await device.expect("登录中继") { $0.status.relay.state == .online }
        return device
    }

    static func join(_ joiner: SyncTestDevice, to host: SyncTestDevice, _ relay: SyncTestRelay) async throws {
        try joiner.engine.joinSpace(recoveryCode: host.engine.recoveryCode!, relay: relay.settings)
        joiner.engine.start()
        await host.expect("问要不要同意") { !$0.status.joinRequests.isEmpty }
        host.engine.answerJoinRequest(host.status.joinRequests[0].id, approves: true)
        await expectRelayed(host, joiner)
    }

    static func expectRelayed(_ a: SyncTestDevice, _ b: SyncTestDevice, within limit: TimeInterval = 15, line: Int = #line) async {
        await waitUntil("\(a.name) 与 \(b.name) 经过中继连上", within: limit, line: line) { state(a, b) == .relay && state(b, a) == .relay }
    }

    static func state(_ a: SyncTestDevice, _ b: SyncTestDevice) -> SyncDeviceStatus.Connection? {
        a.status.devices.first { $0.id == b.status.deviceID }?.connection
    }

    static func pair(_ relay: SyncTestRelay, automaticLimit: Int64 = 1 << 30) async throws -> (SyncTestDevice, SyncTestDevice) {
        let a = try await host("甲", relay, automaticLimit: automaticLimit)
        let b = try device("乙", automaticLimit: automaticLimit)
        try await join(b, to: a, relay)
        return (a, b)
    }

    static func file(_ size: Int, in folder: URL) throws -> URL {
        let url = folder.appendingPathComponent("\(size).bin")
        var data = Data(count: size)
        data.withUnsafeMutableBytes { arc4random_buf($0.baseAddress!, size) }
        try data.write(to: url)
        return url
    }

    static func folder() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("pasteplus-sync-relay-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    // MARK: - 加入

    private static func joiningNeedsApproval(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let a = try await host("书房 Mac", relay), b = try device("MacBook")
        defer { a.shutDown(); b.shutDown(); relay.stop() }
        let secret = try await a.copy("同意之前的内容")
        try b.engine.joinSpace(recoveryCode: a.engine.recoveryCode!, relay: relay.settings)
        b.engine.start()
        await a.expect("问要不要同意") { $0.status.joinRequests.first?.name == "MacBook" }
        await b.expect("知道在等谁") { $0.status.joinWaits.first?.name == "书房 Mac" }
        expectEqual(a.status.joinRequests[0].digits, b.status.joinWaits[0].digits, "两边数字一样")
        // 平时没登记的连接等不了这么久。
        try await Task.sleep(for: .seconds(3))
        expectEqual(a.status.joinRequests.count, 1)
        expectEqual(a.status.devices.count, 0, "同意之前不进名单")
        expectEqual(b.status.devices.count, 0, "同意之前看不到名单")
        expectTrue(b.now.received.isEmpty)
        a.engine.answerJoinRequest(a.status.joinRequests[0].id, approves: true)
        await expectRelayed(a, b)
        expectTrue(a.status.joinRequests.isEmpty)
        await b.expect("不用再等") { $0.status.joinWaits.isEmpty }
        expectTrue(b.now.clipboard != secret, "加入之前的复制不补发")
        let first = try await a.copy("从甲复制")
        await b.expect("收到") { $0.clipboard == first }
        let second = try await b.copy("从乙复制")
        await a.expect("收到") { $0.clipboard == second }
        // 认识以后不再问。
        try await b.restart()
        await expectRelayed(a, b)
        expectTrue(a.status.joinRequests.isEmpty)
    }

    private static func declinedDeviceGetsNothing(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let a = try await host("甲", relay), b = try device("陌生人"), c = try device("换个名字")
        defer { [a, b, c].forEach { $0.shutDown() }; relay.stop() }
        let code = a.engine.recoveryCode!
        try b.engine.joinSpace(recoveryCode: code, relay: relay.settings)
        b.engine.start()
        await a.expect("问要不要同意") { !$0.status.joinRequests.isEmpty }
        a.engine.answerJoinRequest(a.status.joinRequests[0].id, approves: false)
        await b.expect("知道被拒绝") { $0.status.issues == [.declined] && !$0.status.isConfigured }
        // 换个身份马上再来，不再打扰。
        try c.engine.joinSpace(recoveryCode: code, relay: relay.settings)
        c.engine.start()
        await c.expect("直接拒绝") { $0.status.issues == [.declined] }
        expectTrue(a.status.joinRequests.isEmpty)
        expectEqual(a.status.devices.count, 0)
    }

    // MARK: - 内容

    private static func contentArrivesIntactWithinTheLimits(_ program: String) async throws {
        let relay = try await SyncTestRelay(program, ["-auto-mb", "2", "-transfer-mb", "6", "-rate-kbps", "20000"])
        let source = try folder()
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }

        let long = String(repeating: "很长的一段文字 🍎\n", count: 20_000)
        let text = try await a.copy(long)
        await b.expect("长文字") { $0.clipboard == text && $0.received.last?.content.text == long }

        let small = try file(1 << 20, in: source)
        try await a.copy(SyncClipContent(kind: .files, files: [small]))
        await b.expect("自动接收") { $0.received.last?.content.files.count == 1 }
        expectTrue(FileManager.default.contentsEqual(atPath: small.path, andPath: b.now.received.last!.content.files[0].path))

        // 用户自己的上限更高，走中继时也要先问。
        let medium = try file(5 << 20, in: source)
        try await b.copy(SyncClipContent(kind: .files, files: [medium]))
        await a.expect("先问") { !$0.offers.isEmpty }
        a.engine.acceptOffer(a.now.offers[0].id)
        await a.expect("收全") { $0.received.last?.content.files.count == 1 }
        expectTrue(FileManager.default.contentsEqual(atPath: medium.path, andPath: a.now.received.last!.content.files[0].path))

        // 超过中继允许的大小：说清楚原因，不传。
        let large = SyncClipContent(kind: .files, files: [try file(7 << 20, in: source)])
        try await a.copy(large)
        await b.expect("告诉用户太大") { $0.notices.contains(.tooLargeForRelay(name: "甲", limit: 6 << 20)) }
        let token = try a.deliver(large, to: b)
        await a.expect("指定发送也不行") { $0.deliveries.contains { $0.id == token && $0.phase == .failed(.relayLimit) } }
        expectEqual(b.now.received.count, 2)

        let last = try await b.copy("之后照常")
        await a.expect("之后照常") { $0.clipboard == last }
    }

    private static func quotaStopsOnlyLargeContent(_ program: String) async throws {
        let relay = try await SyncTestRelay(program, ["-daily-mb", "2", "-rate-kbps", "20000"])
        let source = try folder()
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        let token = try a.deliver(SyncClipContent(kind: .files, files: [try file(5 << 20, in: source)]), to: b)
        await a.expect("额度用完") { $0.deliveries.contains { $0.id == token && $0.phase == .failed(.relayQuota) } }
        await waitUntil("有一边显示额度用完") { a.status.relay.isQuotaUsedUp || b.status.relay.isQuotaUsedUp }
        let text = try await a.copy("文字照常")
        await b.expect("文字照常") { $0.clipboard == text }
    }

    // MARK: - 直连优先

    private static func directConnectionReplacesTheRelay(_ program: String) async throws {
        let relay = try await SyncTestRelay(program, ["-rate-kbps", "1000"])
        let source = try folder()
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        // 走中继传到一半时换成直连：接着传，不从头来。
        let content = try file(9 << 20, in: source)
        try await a.copy(SyncClipContent(kind: .files, files: [content]))
        await b.expect("传了一部分") { $0.transfers.contains { $0.completed > 1 << 20 } }
        let start = SyncClock.now
        b.engine.connect(to: a.endpoint)
        await waitUntil("换成直连") { state(a, b) == .lan || state(a, b) == .other }
        await b.expect("收全") { $0.received.last?.content.files.count == 1 }
        expectTrue(SyncClock.now - start < 5, "后面的走直连，不受中继限速")
        expectTrue(FileManager.default.contentsEqual(atPath: content.path, andPath: b.now.received.last!.content.files[0].path))
        try await Task.sleep(for: .seconds(1))
        expectTrue(state(a, b) != .relay && state(b, a) != .relay, "不会再换回中继")
    }

    private static func relayTakesOverWhenDirectIsLost(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let a = try await host("甲", relay), b = try device("乙")
        let cable = try await SyncTestCable(to: a.endpoint)
        defer { a.shutDown(); b.shutDown(); cable.close(); relay.stop() }
        try b.engine.joinSpace(recoveryCode: a.engine.recoveryCode!)
        b.engine.start()
        b.engine.connect(to: cable.endpoint)
        await waitUntil("先直连") { a.isConnected(to: b) && b.isConnected(to: a) }
        await b.expect("自动拿到中继设置") { $0.status.relay.state == .online }
        expectTrue(state(a, b) != .relay)
        cable.cut()
        await expectRelayed(a, b)
        let text = try await a.copy("断网以后")
        await b.expect("收到") { $0.clipboard == text }
        cable.restore()
        await waitUntil("恢复以后换回直连") { a.isConnected(to: b) && state(a, b) != .relay && b.isConnected(to: a) && state(b, a) != .relay }
    }

    // MARK: - 空间

    /// 离线很久的设备拿着旧钥匙回来，也能在中继上找到其他设备，换上新钥匙。
    private static func offlineDevicesLearnTheNewKey(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let (a, b) = try await pair(relay)
        let c = try device("丙")
        defer { [a, b, c].forEach { $0.shutDown() }; relay.stop() }
        try await join(c, to: a, relay)
        await b.expect("认识丙") { $0.status.devices.count == 2 }
        b.engine.stop()
        await a.expect("乙离线") { _ in state(a, b)?.isConnected == false }
        let old = a.engine.recoveryCode
        a.engine.remove(device: c.status.deviceID)
        await c.expect("知道被移除") { $0.status.issues == [.removed] }
        expectTrue(a.engine.recoveryCode != old)
        b.engine.start()
        await expectRelayed(a, b)
        await waitUntil("乙换上新钥匙") { b.engine.recoveryCode == a.engine.recoveryCode }
        let text = try await b.copy("换钥匙以后")
        await a.expect("收到") { $0.clipboard == text }
    }

    private static func everyDeviceFollowsTheSettings(_ program: String) async throws {
        let relay = try await SyncTestRelay(program), other = try await SyncTestRelay(program)
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); other.stop() }
        b.engine.setRelay(address: other.address, code: SyncTestRelay.code)
        await waitUntil("两台都换过去") { [a, b].allSatisfy { $0.status.relay.address == other.address && $0.status.relay.state == .online } }
        await expectRelayed(a, b)
        a.engine.setRelay(address: other.address, code: "wrong")
        await a.expect("准入码不对") { $0.status.relay.state == .failed(.accessDenied) }
        a.engine.setRelay(address: other.address, code: SyncTestRelay.code)
        await a.expect("改对以后恢复") { $0.status.relay.state == .online }
        a.engine.setRelay(address: "", code: "")
        await a.expect("停用") { $0.status.relay.state == .off }
        try await a.restart()
        expectEqual(a.engine.relaySettings?.address, "", "停用后重启不会又打开")
        // 准入码和钥匙放在一起，不写进普通文件。
        expectTrue(!b.hasSaved(SyncTestRelay.code))
    }

    private static func devicesReturnAfterTheRelayRestarts(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop() }
        relay.stop()
        await waitUntil("都断开") { !a.isConnected(to: b) && !b.isConnected(to: a) }
        try await relay.start()
        await expectRelayed(a, b, within: 30)
        let text = try await a.copy("重启以后")
        await b.expect("收到") { $0.clipboard == text }
    }

    private static func threeDevicesShareOneRelay(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let (a, b) = try await pair(relay)
        let c = try device("丙")
        defer { [a, b, c].forEach { $0.shutDown() }; relay.stop() }
        // 两台都会问，在其中一台点同意就够了。
        try c.engine.joinSpace(recoveryCode: a.engine.recoveryCode!, relay: relay.settings)
        c.engine.start()
        await waitUntil("两台都问") { !a.status.joinRequests.isEmpty && !b.status.joinRequests.isEmpty }
        b.engine.answerJoinRequest(b.status.joinRequests[0].id, approves: true)
        await expectRelayed(b, c)
        await expectRelayed(a, c)
        expectTrue(a.status.joinRequests.isEmpty)
        for (from, to) in [(a, [b, c]), (b, [a, c]), (c, [a, b])] {
            let text = try await from.copy("从\(from.name)复制")
            for device in to { await device.expect("收到") { $0.clipboard == text } }
        }
    }
}
