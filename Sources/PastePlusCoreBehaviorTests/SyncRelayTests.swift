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
    private var input = Pipe()

    /// 设备实际拨的端口。放了录音的线路在前面时，不是中继自己的。
    var front: UInt16?
    var address: String { "http://127.0.0.1:\(front ?? port)" }
    var settings: (address: String, code: String) { (address, Self.code) }

    init(_ program: String, _ options: [String] = []) async throws {
        (self.program, self.options) = (program, options)
        try await start()
    }

    func start() async throws {
        (process, input) = (Process(), Pipe())
        // 测试没通过时会当场退出，来不及关中继。隔着一层 shell，这头一断它就把中继关掉，不会留在后台。
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", #""$0" "$@" & read _; kill $!; wait"#, program, "-listen", "127.0.0.1:\(port)", "-code", Self.code, "-memory-mb", "256"] + options
        process.standardInput = input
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
        try? input.fileHandleForWriting.close()
        // waitUntilExit 要靠这个线程的 run loop 收到通知，在并发的测试里偶尔永远等不到。
        while process.isRunning { usleep(2000) }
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
            for (name, test) in tests + hostedTests { add(name) { try await test(relay) } }
            if let windows { for (name, test) in windowsTests + hostedWindowsTests { add(name) { try await test(relay, windows) } } }
            for try await line in group { print(line) }
        }
        print("Sync relay checks passed")
    }

    private static let tests: [(String, @Sendable (String) async throws -> Void)] = [
        ("joining", joiningNeedsApproval),
        ("declined", declinedDeviceGetsNothing),
        ("secrecy", relaySeesNoContent),
        ("content", contentArrivesIntactWithinTheLimits),
        ("quota", quotaStopsOnlyLargeContent),
        ("quota resumes", filesResumeWhenDataReturns),
        ("quota source", changedFilesAreNotResumed),
        ("quota cancelled", pausedFilesCanBeCancelled),
        ("quota direct", pausedFilesPreferTheLocalNetwork),
        ("server quota", serverQuotaIsExplained),
        ("slowness", slownessIsExplainedWhileItLasts),
        ("direct", directConnectionReplacesTheRelay),
        ("fallback", relayTakesOverWhenDirectIsLost),
        ("removal while offline", offlineDevicesLearnTheNewKey),
        ("settings", everyDeviceFollowsTheSettings),
        ("restart", devicesReturnAfterTheRelayRestarts),
        ("far away", distanceDoesNotBreakConnections),
        ("three devices", threeDevicesShareOneRelay),
        ("one code for friends", friendsShareOneCode),
    ]

    private static let windowsTests: [(String, @Sendable (String, String) async throws -> Void)] = [
        ("windows joins", windowsJoinsThroughTheRelay),
        ("windows approves", windowsApprovesNewDevices),
        ("windows content", windowsContentArrivesIntact),
        ("windows quota resumes", windowsResumesWhenDataReturns),
        ("windows slowness", windowsExplainsSlowTransfers),
        ("windows direct", windowsPrefersDirectConnections),
        ("windows key change", windowsLearnsTheNewKey),
    ]

    /// 量一量经过某台中继要等多久：文字、一张截图、一个文件。每种大小先冷后热：冷的要另开一条传大内容的连接。
    static func measure(address: String, code: String) async throws {
        try await SyncTestLog.$current.withValue(SyncTestLog()) {
            func device(_ name: String) throws -> SyncTestDevice {
                try SyncTestDevice(name) {
                    $0.sharesAddresses = false
                    $0.preferences.automaticLimit = 1 << 30
                    ($0.timing.heartbeat, $0.timing.probe, $0.timing.housekeeping) = (20, 15, 0.2)
                    $0.timing.bulkIdle = 2
                }
            }
            let a = try device("甲"), b = try device("乙"), folder = try folder()
            defer { [a, b].forEach { $0.shutDown() }; try? FileManager.default.removeItem(at: folder) }
            await a.createSpace()
            a.engine.setRelay(address: address, code: code)
            await a.expect("登录中继") { $0.status.relay.state == .online }
            try b.engine.joinSpace(recoveryCode: a.engine.recoveryCode!, relay: (address, code))
            b.engine.start()
            await a.expect("问要不要同意") { !$0.status.joinRequests.isEmpty }
            a.engine.answerJoinRequest(a.status.joinRequests[0].id, approves: true)
            await expectRelayed(a, b)
            func time(_ content: SyncClipContent) async throws -> String {
                let start = SyncClock.now
                let copied = try await a.copy(content)
                await b.expect("收到", within: 90) { $0.clipboard == copied }
                return String(format: "%.2f", SyncClock.now - start)
            }
            var texts: [String] = []
            for index in 0..<3 { texts.append(try await time(.init(kind: .text, text: "第 \(index) 段文字"))) }
            print("text \(texts.joined(separator: " "))")
            let sizes = CommandLine.arguments.firstIndex(of: "--kb").map { CommandLine.arguments[$0 + 1].split(separator: ",").compactMap { Int($0) } }
            for kilobytes in sizes ?? [100, 250, 1000, 3000, 9000] {
                try await Task.sleep(for: .seconds(3))
                var times: [String] = []
                // 名字和大小都一样的文件，会被当成别的工具搬来的同一份。
                for index in 0..<3 { times.append(try await time(.init(kind: .files, files: [try file(kilobytes << 10 + index, in: folder)]))) }
                print("\(kilobytes) KB  cold \(times[0])  warm \(times[1]) \(times[2])")
            }
        }
    }

    /// 互相不知道地址的设备，只能靠中继找到对方。
    static func device(_ name: String, automaticLimit: Int64 = 1 << 30) throws -> SyncTestDevice {
        try SyncTestDevice(name) {
            $0.sharesAddresses = false
            $0.preferences.automaticLimit = automaticLimit
            $0.timing.directRetry = 0.3
            $0.timing.quotaSpread = 0.2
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

    /// 设备发出去的一切，中继都原样递给了另一台。录下它递出来的全部字节，里面找不到任何原文。
    private static func relaySeesNoContent(_ program: String) async throws {
        let relay = try await SyncTestRelay(program, ["-rate-kbps", "0"])
        let cable = try await SyncTestCable(to: SyncEndpoint(host: "127.0.0.1", port: relay.port))
        cable.record()
        relay.front = cable.endpoint.port
        let source = try folder()
        // 名字长一点：只有几个字节的话，在一兆密文里会偶然撞上。
        let a = try await host("书房里的那台电脑", relay), b = try device("随身带的那台电脑")
        try await join(b, to: a, relay)
        defer { a.shutDown(); b.shutDown(); cable.close(); relay.stop(); try? FileManager.default.removeItem(at: source) }

        let secret = "只有自己的设备看得到 \(UUID().uuidString)"
        let text = try await a.copy(secret)
        await b.expect("文字") { $0.clipboard == text }
        let file = try file(1 << 20, in: source)
        try await b.copy(SyncClipContent(kind: .files, files: [file]))
        await a.expect("文件") { $0.received.last?.content.files.count == 1 }

        let tape = cable.recording, content = try Data(contentsOf: file)
        expectTrue(tape.count > content.count, "文件确实经过了这条线路")
        expectTrue(tape.range(of: Data("\"incoming\"".utf8)) != nil, "中继自己说的话录得到，说明录的是解开 TLS 之后的样子")
        let recoveryCode = a.engine.recoveryCode!
        for word in [secret, file.lastPathComponent, "测试应用", "com.example.test", a.name, b.name, recoveryCode, a.status.deviceID, b.status.deviceID] {
            expectTrue(tape.range(of: Data(word.utf8)) == nil, "中继看到了 \(word)")
        }
        for start in stride(from: 0, to: content.count - 16, by: 128 << 10) {
            expectTrue(tape.range(of: content[start..<start + 16]) == nil, "中继看到了文件内容")
        }
    }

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
        await a.expect("停在半路") { $0.deliveries.contains { $0.id == token && $0.phase == .paused && $0.exceedsToday } }
        await waitUntil("有一边显示额度用完") { a.status.relay.exhaustion == .day || b.status.relay.exhaustion == .day }
        let text = try await a.copy("文字照常")
        await b.expect("文字照常") { $0.clipboard == text }
    }

    /// 每天 2 MB 的中继，过一天就清零。
    private static func daily(_ program: String) async throws -> (relay: SyncTestRelay, nextDay: () async throws -> Void, folder: URL) {
        let folder = try folder(), usage = folder.appendingPathComponent("usage.json")
        let relay = try await SyncTestRelay(program, ["-daily-mb", "2", "-rate-kbps", "20000", "-usage", usage.path])
        return (relay, {
            relay.stop()
            try Data(#"{"day":"","today":{},"months":{}}"#.utf8).write(to: usage)
            try await relay.start()
        }, folder)
    }

    /// 发送方也把原文件的位置记到了磁盘上，这时退出才接得上。
    private static func waitUntilKept(by directory: URL) async {
        let held = directory.appendingPathComponent("Held").path
        await waitUntil("发送方也记下了") { (try? FileManager.default.contentsOfDirectory(atPath: held))?.contains { $0.hasPrefix("out-") } ?? false }
    }

    /// 一天一天地过，直到收全。断开时还在路上的不算收到，电脑忙的时候要多等一两天。
    private static func waitForDays(_ nextDay: () async throws -> Void, _ what: String, _ isDone: () -> Bool, isPaused: () -> Bool) async throws {
        for _ in 0..<4 {
            try await nextDay()
            await waitUntil("流量恢复") { isDone() || !isPaused() }
            await waitUntil(what) { isDone() || isPaused() }
            if isDone() { return }
        }
        SyncTestLog.current.fail("过了四天还没有\(what)")
    }

    /// 今天的流量用完：文件停在半路，两台电脑都重开过，流量恢复后从断开的地方接着传，内容一个字节不差。
    private static func filesResumeWhenDataReturns(_ program: String) async throws {
        let (relay, nextDay, source) = try await daily(program)
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        // 一个文件夹，断开的地方落在中间某个文件里。
        let bundle = source.appendingPathComponent("资料")
        try FileManager.default.createDirectory(at: bundle.appendingPathComponent("空的"), withIntermediateDirectories: true)
        for (index, size) in [700_000, 0, 900_001, 3_100_000, 5].enumerated() {
            try FileManager.default.moveItem(at: file(size, in: source), to: bundle.appendingPathComponent("\(index).bin"))
        }
        func expectSame(_ received: URL?) {
            for index in 0..<5 {
                let name = "\(index).bin"
                expectTrue(FileManager.default.contentsEqual(atPath: bundle.appendingPathComponent(name).path, andPath: received!.appendingPathComponent(name).path), name)
            }
        }
        for isDirect in [true, false] {
            if isDirect { try a.deliver(SyncClipContent(kind: .files, files: [bundle]), to: b) } else { try await a.copy(SyncClipContent(kind: .files, files: [bundle])) }
            await b.expect("停在半路") { $0.transfers.last.map { $0.phase == .paused && $0.completed > 0 && $0.exceedsToday } ?? false }
            await waitUntilKept(by: a.directory)
            let first = b.now.transfers.last!.completed
            try await a.restart()
            try await b.restart()
            await b.expect("重开以后还在") { $0.transfers.last.map { $0.phase == .paused && $0.completed > 0 && $0.completed <= first } ?? false }
            let kept = b.now.transfers.last!.completed
            await expectRelayed(a, b)
            try await nextDay()
            await b.expect("接着传，又用完") { $0.transfers.last.map { $0.phase == .paused && $0.completed > kept } ?? false }
            expectTrue(b.now.transfers.allSatisfy { $0.completed >= kept }, "从断开的地方接着传，不从头来")
            try await waitForDays(nextDay, "收全") { b.now.received.last?.isDirect == isDirect } isPaused: {
                b.now.transfers.last?.phase == .paused && (a.status.relay.exhaustion == .day || b.status.relay.exhaustion == .day)
            }
            expectEqual(b.now.received.last?.content.files.count, 1)
            expectSame(b.now.received.last?.content.files.first)
            expectEqual(b.now.received.last?.isDirect, isDirect)
            for device in [a, b] {
                let held = device.directory.appendingPathComponent("Held").path
                await waitUntil("磁盘上不再记着") { (try? FileManager.default.contentsOfDirectory(atPath: held))?.isEmpty ?? true }
            }
            let left = b.directory.appendingPathComponent("Incoming").path
            expectTrue((try? FileManager.default.contentsOfDirectory(atPath: left))?.isEmpty ?? true, "不留临时文件")
            try await nextDay()
            await expectRelayed(a, b)
            // 同一份内容马上再来一次会被当成别的工具搬来的，换一个文件。
            try Data("换了".utf8).write(to: bundle.appendingPathComponent("4.bin"))
        }
    }

    /// 等的时候原文件改过了：不能拼出一份新旧混杂的，要告诉用户重新发。
    private static func changedFilesAreNotResumed(_ program: String) async throws {
        let (relay, nextDay, source) = try await daily(program)
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        let original = try file(5 << 20, in: source)
        try await a.copy(SyncClipContent(kind: .files, files: [original]))
        await b.expect("停在半路") { $0.transfers.last?.phase == .paused }
        try Data(count: 5 << 20).write(to: original)
        try await nextDay()
        await b.expect("说得出原因") { $0.transfers.last?.phase == .failed(.sourceUnavailable) }
        expectTrue(b.now.received.isEmpty)
    }

    /// 停在半路时回到同一个 Wi-Fi：直接传完，不等流量。
    private static func pausedFilesPreferTheLocalNetwork(_ program: String) async throws {
        let (relay, _, source) = try await daily(program)
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        let original = try file(5 << 20, in: source)
        try await a.copy(SyncClipContent(kind: .files, files: [original]))
        await b.expect("停在半路") { $0.transfers.last?.phase == .paused }
        // 又特意发了一次：并到停着的那一份，发送方也知道在等流量，不会一直显示 0%。
        let token = try a.deliver(SyncClipContent(kind: .files, files: [original]), to: b)
        await a.expect("也停在半路") { $0.deliveries.last.map { $0.id == token && $0.phase == .paused } ?? false }
        b.engine.connect(to: a.endpoint)
        await b.expect("直接传完") { $0.received.last?.content.files.count == 1 && $0.received.last?.isDirect == true }
        await a.expect("得知送到") { $0.deliveries.last.map { $0.id == token && $0.phase == .delivered } ?? false }
        expectTrue(FileManager.default.contentsEqual(atPath: original.path, andPath: b.now.received.last!.content.files[0].path))
    }

    /// 停在半路时，两边都能取消，取消后不再占地方。
    private static func pausedFilesCanBeCancelled(_ program: String) async throws {
        let (relay, _, source) = try await daily(program)
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        for isSender in [true, false] {
            let token = try a.deliver(SyncClipContent(kind: .files, files: [file(isSender ? 5 << 20 : 6 << 20, in: source)]), to: b)
            await a.expect("停在半路") { $0.deliveries.last.map { $0.id == token && $0.phase == .paused } ?? false }
            if isSender { a.engine.cancelDelivery(token) } else { b.engine.cancelTransfer(b.now.transfers.last!.id) }
            await b.expect("取消") { $0.transfers.last?.phase == .cancelled }
            await a.expect("取消") { $0.deliveries.last?.phase == (isSender ? .cancelled : .cancelledByPeer) }
            for device in [a, b] {
                for name in ["Held", "Incoming"] {
                    let path = device.directory.appendingPathComponent(name).path
                    await waitUntil("\(name) 清空") { (try? FileManager.default.contentsOfDirectory(atPath: path))?.isEmpty ?? true }
                }
            }
        }
    }

    /// 整台服务器这个月的流量：快用完时只传文字，用完后谁也进不来，都要说得出原因。
    private static func serverQuotaIsExplained(_ program: String) async throws {
        let source = try folder()
        defer { try? FileManager.default.removeItem(at: source) }
        let usage = source.appendingPathComponent("usage.json")
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .current
        let now = calendar.dateComponents([.year, .month], from: Date())
        func spend(_ bytes: Int) throws {
            try Data(#"{"day":"","today":{},"months":{},"server":{"since":"\#(String(format: "%04d-%02d-01", now.year!, now.month!))","bytes":\#(bytes)}}"#.utf8).write(to: usage)
        }
        try spend(970_000_000)
        let relay = try await SyncTestRelay(program, ["-server-monthly-gb", "1", "-usage", usage.path, "-name", "家里的集市", "-monthly-mb", "500"])
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop() }
        expectEqual(a.status.relay.name, "家里的集市")
        expectEqual(a.status.relay.usage.monthLimit, 500 << 20)
        let token = try a.deliver(SyncClipContent(kind: .files, files: [try file(5 << 20, in: source)]), to: b)
        await a.expect("大内容不传") { $0.deliveries.contains { $0.id == token && $0.phase == .failed(.relayQuota) } }
        await waitUntil("知道是服务器的流量") { a.status.relay.exhaustion == .server || b.status.relay.exhaustion == .server }
        let text = try await a.copy("文字照常")
        await b.expect("文字照常") { $0.clipboard == text }
        relay.stop()
        try spend(1_000_000_000)
        try await relay.start()
        await a.expect("进不去，说得出原因") { $0.status.relay.state == .failed(.closed) }
    }

    /// 中继说慢在哪里，两边都听得到，传完就不再说。哪一台慢由中继判断，见 relay_test.go。
    private static func slownessIsExplainedWhileItLasts(_ program: String) async throws {
        let relay = try await SyncTestRelay(program, ["-rate-kbps", "600"])
        let source = try folder()
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        func slowness(_ a: SyncTestDevice, _ b: SyncTestDevice) -> SyncSlowness? { a.status.devices.first { $0.id == b.status.deviceID }?.slowness }
        try await a.copy(SyncClipContent(kind: .files, files: [try file(8 << 20, in: source)]))
        await waitUntil("两边都知道是限速") { slowness(a, b) == .limit && slowness(b, a) == .limit }
        await b.expect("收全", within: 30) { $0.received.last?.content.files.count == 1 }
        await waitUntil("传完不再说慢") { slowness(a, b) == nil && slowness(b, a) == nil }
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

    /// 中继很远，一个来回要小半秒。回音慢不等于断线：登录一次、连上一次就一直用，正在传的也不会断。
    private static func distanceDoesNotBreakConnections(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let cable = try await SyncTestCable(to: SyncEndpoint(host: "127.0.0.1", port: relay.port))
        cable.delay(by: 0.09)
        relay.front = cable.endpoint.port
        let source = try folder()
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); cable.close(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        let log = SyncTestLog.current, connected = log.count(of: "connected #")
        // 心跳每 0.6 秒一次，这几秒里有好几次正在等回音。
        for index in 0..<4 {
            let copied = try await a.copy(SyncClipContent(kind: .files, files: [try file(1 << 20 + index, in: source)]))
            await b.expect("收到") { $0.clipboard == copied }
            try await Task.sleep(for: .seconds(0.7))
        }
        expectEqual(log.count(of: "connected #"), connected, "一直是同一条连接")
        expectEqual(log.count(of: "relay ready"), 2, "加入时收到同样的设置，不用重新登录")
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

    /// 一个码分给朋友：各连各的，只看得到一共几台在线。满了以后进不来的那台也说得清楚，空出来就能进。
    private static func friendsShareOneCode(_ program: String) async throws {
        let relay = try await SyncTestRelay(program, ["-devices", "3"])
        let (a, b) = try await pair(relay)
        let friend = try await host("朋友", relay)
        defer { [a, b, friend].forEach { $0.shutDown() }; relay.stop() }
        func online(_ status: SyncStatus) -> [Int] {
            let relay = status.relay
            return [relay.onlineDevices.count, relay.usage.devices, relay.usage.deviceLimit]
        }
        // 心跳 25 秒一次。自己的设备上下线时马上就问，朋友的要等下一次心跳。
        await friend.expect("朋友看得到三台") { online($0.status) == [1, 3, 3] }
        expectEqual(friend.status.devices.count, 0, "互相看不到是哪几台")
        expectEqual(Set(a.status.relay.onlineDevices), [a.status.deviceID, b.status.deviceID])
        let late = try device("晚来的")
        defer { late.shutDown() }
        await late.createSpace()
        late.engine.setRelay(address: relay.address, code: SyncTestRelay.code)
        await late.expect("满了") { $0.status.relay.state == .failed(.tooManyDevices) && online($0.status) == [0, 3, 3] }
        b.engine.stop()
        await a.expect("马上知道少了一台") { online($0.status) == [1, 2, 3] }
    }

    // MARK: - 与 Windows 版

    private static func joinPC(_ pc: SyncWindowsPeer, to mac: SyncTestDevice, _ relay: SyncTestRelay) {
        pc.run("join", ["code": mac.engine.recoveryCode!, "relay": relay.address, "access": SyncTestRelay.code])
    }

    static func expectRelayed(_ mac: SyncTestDevice, _ pc: SyncWindowsPeer, line: Int = #line) async {
        await waitUntil("\(mac.name) 与 \(pc.name) 经过中继连上", line: line) {
            mac.status.devices.first { $0.id == pc.id }?.connection == .relay && pc.now.status?.devices?.first { $0.id == mac.status.deviceID }?.route == "Relay"
        }
    }

    private static func pairWithWindows(_ relay: SyncTestRelay, _ windows: String) async throws -> (SyncTestDevice, SyncWindowsPeer) {
        let mac = try await host("Mac", relay)
        let pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        await pc.expect("启动") { $0.status?.id != nil }
        joinPC(pc, to: mac, relay)
        await mac.expect("问要不要同意") { $0.status.joinRequests.first?.name == "PC" }
        await pc.expect("知道在等谁") { $0.status?.waits?.first?.name == "Mac" }
        expectEqual(mac.status.joinRequests[0].digits, pc.now.status!.waits![0].digits, "两边数字一样")
        expectEqual(mac.status.joinRequests[0].platform, .windows)
        mac.engine.answerJoinRequest(pc.id, approves: true)
        await expectRelayed(mac, pc)
        return (mac, pc)
    }

    private static func windowsJoinsThroughTheRelay(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program)
        let (mac, pc) = try await pairWithWindows(relay, windows)
        defer { mac.shutDown(); pc.shutDown(); relay.stop() }
        await pc.expect("知道几台在线") { $0.status?.online == "2 of 2/8" }
        let first = try await mac.copy("从 Mac 复制 🍎")
        await pc.expect("收到") { $0.clipboard == first }
        let second = await pc.copy("从 PC 复制 🪟")
        await mac.expect("收到") { $0.clipboard == second }
        // 重启后不用再同意；中继重启后自己连回来。
        pc.run("restart")
        await mac.expect("断开") { $0.status.devices.first?.connection.isConnected == false }
        await expectRelayed(mac, pc)
        relay.stop()
        await pc.expect("断开") { !$0.isConnected(to: mac.status.deviceID) }
        try await relay.start()
        await expectRelayed(mac, pc)
        let third = await pc.copy("重启以后")
        await mac.expect("收到") { $0.clipboard == third }
        // 在 Mac 上停用，PC 跟着停。
        mac.engine.setRelay(address: "", code: "")
        await pc.expect("跟着停用") { $0.status?.relay == "Off" }
    }

    private static func windowsApprovesNewDevices(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program)
        let pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        let mac = try device("Mac"), stranger = try device("陌生人")
        defer { [mac, stranger].forEach { $0.shutDown() }; pc.shutDown(); relay.stop() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        pc.run("relay", ["relay": relay.address, "access": SyncTestRelay.code])
        await pc.expect("登录中继") { $0.status?.relay == "Online" }
        let code = await pc.ask("code").text!
        try mac.engine.joinSpace(recoveryCode: code, relay: relay.settings)
        mac.engine.start()
        await mac.expect("等待同意") { $0.status.joinWaits.first?.name == "PC" }
        await pc.expect("问要不要同意") { $0.status?.requests?.first?.name == "Mac" }
        expectEqual(pc.now.status!.requests![0].digits, mac.status.joinWaits[0].digits)
        pc.run("answer", ["id": mac.status.deviceID, "approves": true])
        await expectRelayed(mac, pc)
        try stranger.engine.joinSpace(recoveryCode: code, relay: relay.settings)
        stranger.engine.start()
        await pc.expect("又问一次") { $0.status?.requests?.first?.name == "陌生人" }
        pc.run("answer", ["id": stranger.status.deviceID, "approves": false])
        await stranger.expect("知道被拒绝") { $0.status.issues == [.declined] && !$0.status.isConfigured }
        await mac.expect("不用再问") { $0.status.joinRequests.isEmpty }
        expectEqual(mac.status.devices.count, 1)
    }

    private static func windowsContentArrivesIntact(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program, ["-auto-mb", "10", "-transfer-mb", "12", "-rate-kbps", "20000"])
        let source = try folder()
        let (mac, pc) = try await pairWithWindows(relay, windows)
        defer { mac.shutDown(); pc.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        let content = try file(9 << 20, in: source)
        try await mac.copy(SyncClipContent(kind: .files, files: [content]))
        await pc.expect("收全") { $0.clips.last?.files?.count == 1 }
        expectTrue(FileManager.default.contentsEqual(atPath: content.path, andPath: pc.now.clips.last!.files![0]))
        let back = try file(8 << 20, in: source)
        await pc.copy(["kind": "files", "files": [back.path]])
        await mac.expect("收全") { $0.received.last?.content.files.count == 1 }
        expectTrue(FileManager.default.contentsEqual(atPath: back.path, andPath: mac.now.received.last!.content.files[0].path))
        let large = try file(13 << 20, in: source)
        try await mac.copy(SyncClipContent(kind: .files, files: [large]))
        await pc.expect("告诉用户太大") { $0.notices.contains { $0.text == "TooLargeForRelay" && $0.size == 12 << 20 } }
        let token = UUID().uuidString.lowercased()
        pc.run("deliver", ["kind": "files", "files": [large.path], "to": mac.status.deviceID, "token": token])
        await pc.expect("指定发送也不行") { $0.deliveries.contains { $0.id == token && $0.reason == "RelayLimit" } }
    }

    /// 今天的流量用完，两台电脑都重开过，恢复后从断开的地方接着传。两个方向各来一次。
    private static func windowsResumesWhenDataReturns(_ program: String, _ windows: String) async throws {
        let (relay, nextDay, source) = try await daily(program)
        let (mac, pc) = try await pairWithWindows(relay, windows)
        defer { mac.shutDown(); pc.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        func restart() async throws {
            try await mac.restart()
            pc.run("restart")
        }
        func expectNothingLeft() async {
            for directory in [mac.directory, pc.directory] {
                for name in ["Held", "Incoming"] {
                    let path = directory.appendingPathComponent(name).path
                    await waitUntil("\(name) 清空") { (try? FileManager.default.contentsOfDirectory(atPath: path))?.isEmpty ?? true }
                }
            }
        }

        let there = try file(3 << 20, in: source)
        try await mac.copy(SyncClipContent(kind: .files, files: [there]))
        await pc.expect("停在半路") { $0.transfers.last?.phase == "Paused" }
        // 又特意发了一次：并到停着的那一份，发送方也知道在等流量。
        try mac.deliver(SyncClipContent(kind: .files, files: [there]), to: pc.id)
        await mac.expect("停在半路") { $0.deliveries.last.map { $0.phase == .paused && $0.exceedsToday } ?? false }
        await pc.expect("停在半路") { $0.transfers.last.map { $0.phase == "Paused" && $0.completed! > 0 } ?? false }
        await waitUntilKept(by: mac.directory)
        try await restart()
        await pc.expect("重开以后还在") { $0.transfers.last?.phase == "Paused" }
        let kept = pc.now.transfers.last!.completed!, count = pc.now.transfers.count
        expectTrue(kept > 0)
        await expectRelayed(mac, pc)
        func isExhausted() -> Bool { mac.status.relay.exhaustion == .day || pc.now.status?.quota == "Day" }
        try await waitForDays(nextDay, "收全") { pc.now.clips.last?.files?.count == 1 } isPaused: { pc.now.transfers.last?.phase == "Paused" && isExhausted() }
        expectTrue(pc.now.transfers[count...].allSatisfy { $0.completed! >= kept }, "从断开的地方接着传，不从头来")
        expectTrue(FileManager.default.contentsEqual(atPath: there.path, andPath: pc.now.clips.last!.files![0]))
        await expectNothingLeft()

        try await nextDay()
        await expectRelayed(mac, pc)
        let back = try file(3_500_000, in: source)
        await pc.copy(["kind": "files", "files": [back.path]])
        await mac.expect("停在半路") { $0.transfers.last.map { $0.phase == .paused && $0.completed > 0 && $0.exceedsToday } ?? false }
        await waitUntilKept(by: pc.directory)
        try await restart()
        await mac.expect("重开以后还在") { $0.transfers.last.map { $0.phase == .paused && $0.completed > 0 } ?? false }
        await expectRelayed(mac, pc)
        try await waitForDays(nextDay, "收全") { mac.now.received.last?.content.files.count == 1 } isPaused: { mac.now.transfers.last?.phase == .paused && isExhausted() }
        expectTrue(FileManager.default.contentsEqual(atPath: back.path, andPath: mac.now.received.last!.content.files[0].path))
        await expectNothingLeft()

        // 停在半路时取消，另一头也知道。
        try await nextDay()
        await expectRelayed(mac, pc)
        let token = UUID().uuidString.lowercased()
        pc.run("deliver", ["kind": "files", "files": [try file(4 << 20, in: source).path], "to": mac.status.deviceID, "token": token])
        await pc.expect("停在半路") { $0.deliveries.last.map { $0.id == token && $0.phase == "Paused" } ?? false }
        mac.engine.cancelTransfer(mac.now.transfers.last!.id)
        await pc.expect("对方取消了") { $0.deliveries.last?.phase == "CancelledByPeer" }
        await expectNothingLeft()
    }

    private static func windowsExplainsSlowTransfers(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program, ["-rate-kbps", "600", "-daily-mb", "7"])
        let source = try folder()
        let (mac, pc) = try await pairWithWindows(relay, windows)
        defer { mac.shutDown(); pc.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        try await mac.copy(SyncClipContent(kind: .files, files: [try file(6 << 20, in: source)]))
        await waitUntil("两边都知道是限速") { mac.status.devices.first?.slowness == .limit && pc.now.status?.devices?.first?.slowness == "Limit" }
        await pc.expect("收全", within: 30) { $0.clips.last?.files?.count == 1 }
        await waitUntil("传完不再说慢") { mac.status.devices.first?.slowness == nil && pc.now.status?.devices?.first?.slowness == nil }
        await pc.copy(["kind": "files", "files": [try file(3 << 20, in: source).path]])
        await waitUntil("今天的份额用完了") { mac.status.relay.exhaustion == .day || pc.now.status?.quota == "Day" }
    }

    private static func windowsPrefersDirectConnections(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program)
        let (mac, pc) = try await pairWithWindows(relay, windows)
        let cable = try await SyncTestCable(to: mac.endpoint)
        defer { mac.shutDown(); pc.shutDown(); cable.close(); relay.stop() }
        pc.run("connect", ["port": Int(cable.endpoint.port)])
        await waitUntil("换成直连") { mac.status.devices.first?.connection == .lan || mac.status.devices.first?.connection == .other }
        await pc.expect("换成直连") { $0.status?.devices?.first?.route == "Other" }
        cable.cut()
        await expectRelayed(mac, pc)
        let text = await pc.copy("直连断了以后")
        await mac.expect("收到") { $0.clipboard == text }
    }

    private static func windowsLearnsTheNewKey(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program)
        let (mac, pc) = try await pairWithWindows(relay, windows)
        let other = try device("丙")
        defer { [mac, other].forEach { $0.shutDown() }; pc.shutDown(); relay.stop() }
        try await join(other, to: mac, relay)
        await pc.expect("认识丙") { $0.status?.devices?.count == 2 }
        pc.run("stop")
        await mac.expect("PC 离线") { $0.status.devices.first { $0.name == "PC" }?.connection.isConnected == false }
        mac.engine.remove(device: other.status.deviceID)
        await other.expect("知道被移除") { $0.status.issues == [.removed] }
        pc.run("start")
        await expectRelayed(mac, pc)
        let code = await pc.ask("code").text
        expectEqual(code, mac.engine.recoveryCode)
        let text = await pc.copy("换钥匙以后")
        await mac.expect("收到") { $0.clipboard == text }
    }
}
