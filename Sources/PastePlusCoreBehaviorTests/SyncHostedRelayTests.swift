import Foundation
import PastePlusSync

/// 代管的中继：免费试用、上网卡、到期，以及不在同一个网络时用连接码添加电脑。
extension SyncRelayTests {
    static let hostedTests: [(String, @Sendable (String) async throws -> Void)] = [
        ("trial", trialStartsWithoutACode),
        ("paid code beats a trial", paidCodeBeatsATrial),
        ("trial beats a refunded code", trialBeatsARefundedCode),
        ("both click connect", bothClickConnect),
        ("renewal", renewalReachesEveryDevice),
        ("another pass", anotherPassIsNotARenewal),
        ("own server replaces a pass", ownServerReplacesAPass),
        ("expiry", expiryIsExplainedOnce),
        ("connection code", connectionCodeAddsADevice),
        ("used connection code", connectionCodeWorksOnce),
        ("connection code after a restart", connectionCodeSurvivesRestarts),
        ("missed copies", missedCopiesStaySmall),
    ]

    static let hostedWindowsTests: [(String, @Sendable (String, String) async throws -> Void)] = [
        ("windows trial", windowsStartsATrial),
        ("windows changes servers", windowsChangesServers),
        ("windows finds trials full", windowsFindsTrialsFull),
        ("windows brings a paid code", windowsBringsAPaidCode),
        ("windows follows a trial after a refund", windowsFollowsATrialAfterARefund),
        ("windows joins with a connection code", windowsJoinsWithAConnectionCode),
        ("windows gives a connection code", windowsGivesAConnectionCode),
    ]

    /// 开着试用的中继。名单和用量都在一个临时文件夹里，停下来以后可以直接改。
    private struct Shop {
        let relay: SyncTestRelay
        let folder: URL
        private let program: String

        init(_ program: String, extra: [String] = []) async throws {
            self.program = program
            folder = try SyncRelayTests.folder()
            try Data(#"{"codes":[]}"#.utf8).write(to: folder.appendingPathComponent("codes.json"))
            relay = try await SyncTestRelay(program, [
                "-trial-days", "14", "-codes", folder.appendingPathComponent("codes.json").path, "-usage", folder.appendingPathComponent("usage.json").path,
            ] + extra)
        }

        func close() {
            relay.stop()
            try? FileManager.default.removeItem(at: folder)
        }

        /// 和店主一样，用命令行生成一张上网卡。
        func sell(days: Int) throws -> String {
            let process = Process(), output = Pipe()
            process.executableURL = URL(fileURLWithPath: program)
            process.arguments = ["code", "-file", folder.appendingPathComponent("codes.json").path, "-name", "days\(days)", "-days", "\(days)"]
            process.standardOutput = output
            process.standardError = FileHandle.nullDevice
            try process.run()
            process.waitUntilExit()
            return String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        }

        /// 退款：停用一张上网卡。
        func refund(_ code: String) throws {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: program)
            process.arguments = ["code", "-file", folder.appendingPathComponent("codes.json").path, "-disable", code]
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            try process.run()
            process.waitUntilExit()
            expectEqual(process.terminationStatus, 0)
        }

        /// 当作所有人的期限都只剩这么久。
        func shorten(to seconds: TimeInterval) async throws {
            relay.stop()
            let file = folder.appendingPathComponent("usage.json")
            var usage = try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as! [String: Any]
            var plans = usage["plans"] as! [String: [String: Any]]
            for key in plans.keys { plans[key]!["until"] = Int(Date().timeIntervalSince1970 + seconds) }
            usage["plans"] = plans
            try JSONSerialization.data(withJSONObject: usage).write(to: file)
            try await relay.start()
        }
    }

    private static func days(_ plan: SyncRelayPlan?) -> Int? { plan.map { Int(($0.end.timeIntervalSinceNow / 86400).rounded()) } }

    /// 正用着上网卡，直接换成自己的服务器。两台只靠服务器相连，另一台也要跟着换过去，不能留在原来那边。
    private static func ownServerReplacesAPass(_ program: String) async throws {
        let shop = try await Shop(program), own = try await SyncTestRelay(program)
        let a = try device("甲"), b = try device("乙")
        defer { [a, b].forEach { $0.shutDown() }; shop.close(); own.stop() }
        await a.createSpace()
        expectNil(await a.engine.useRelay(address: shop.relay.address, code: try shop.sell(days: 30)))
        await a.expect("登录中继") { $0.status.relay.state == .online }
        try await connect(b, to: a)
        await expectRelayed(a, b)
        // 填错了就还在原来那边。
        expectEqual(await a.engine.useRelay(address: own.address, code: "wrong-code-0000"), .accessDenied)
        expectEqual(a.status.relay.address, shop.relay.address)
        expectNil(await a.engine.useRelay(address: own.address, code: SyncTestRelay.code))
        for each in [a, b] {
            await each.expect("都换到自己的服务器") {
                $0.status.relay.address == own.address && $0.status.relay.state == .online && $0.status.devices.first?.connection.isConnected == true
            }
            expectNil(each.status.relay.plan)
        }
        let fingerprint = try await b.copy("换过去以后")
        await a.expect("照常收到") { $0.clipboard == fingerprint }
    }

    /// 哪一台换都行：PC 换到自己的服务器，Mac 跟过去；Mac 再换到另一台，PC 也跟过去。
    private static func windowsChangesServers(_ program: String, _ windows: String) async throws {
        let shop = try await Shop(program), own = try await SyncTestRelay(program), another = try await SyncTestRelay(program)
        let mac = try device("Mac"), pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        defer { mac.shutDown(); pc.shutDown(); shop.close(); own.stop(); another.stop() }
        await pc.expect("启动") { $0.status?.id != nil }
        await mac.createSpace()
        expectNil(await mac.engine.useRelay(address: shop.relay.address, code: try shop.sell(days: 30)))
        await mac.expect("登录中继") { $0.status.relay.state == .online }
        mac.engine.createInvite()
        await mac.expect("有了连接码") { $0.status.invite != nil }
        pc.run("enter", ["code": mac.status.invite!.invite.text(omitting: nil)])
        await expectRelayed(mac, pc)
        await pc.expect("用着上网卡") { $0.status?.relay == "Online" && $0.status?.plan != nil }
        expectEqual(await pc.ask("use", ["relay": own.address, "access": "wrong-code-0000"]).reason, "AccessDenied")
        expectEqual(await pc.ask("use", ["relay": own.address, "access": SyncTestRelay.code]).reason, nil)
        await mac.expect("Mac 跟过去") { $0.status.relay.address == own.address && $0.status.relay.state == .online && $0.status.relay.plan == nil }
        // 原来那台关掉也不影响，说明真的不再靠它了。
        shop.relay.stop()
        await expectRelayed(mac, pc)
        expectNil(await mac.engine.useRelay(address: another.address, code: SyncTestRelay.code))
        await mac.expect("Mac 换好") { $0.status.relay.address == another.address && $0.status.relay.state == .online }
        await waitUntil("PC 跟过去", within: 20) { mac.status.relay.onlineDevices.count == 2 }
        own.stop()
        await expectRelayed(mac, pc)
        let fromMac = try await mac.copy("换过去以后")
        await pc.expect("收到") { $0.clipboard == fromMac }
        let fromPC = await pc.copy("PC 也照常")
        await mac.expect("收到") { $0.clipboard == fromPC }
    }

    /// 第一台开始试用，用连接码加入的第二台什么都不用填。
    private static func trialStartsWithoutACode(_ program: String) async throws {
        let shop = try await Shop(program)
        let a = try device("甲"), b = try device("乙")
        defer { [a, b].forEach { $0.shutDown() }; shop.close() }
        await a.createSpace()
        expectTrue(!a.status.relay.hasTried)
        let problem = await a.engine.startTrial(at: shop.relay.address)
        expectNil(problem)
        await a.expect("登录中继") { $0.status.relay.state == .online && $0.status.relay.hasTried }
        expectTrue(a.status.relay.plan!.isTrial)
        expectEqual(days(a.status.relay.plan), 14)
        try await connect(b, to: a)
        await expectRelayed(a, b)
        await b.expect("也知道还剩几天") { $0.status.relay.plan == a.status.relay.plan }
        expectTrue(a.now.notices.allSatisfy { if case .relayPlan = $0 { false } else { true } }, "还早，不用提醒")
        // 丙自己先建了一个，也试用过，后来才在同一个 Wi-Fi 下加入：用那一组正在用的，不会反过来把它们的换掉。
        let c = try device("丙")
        defer { c.shutDown() }
        await c.createSpace()
        expectNil(await c.engine.startTrial(at: shop.relay.address))
        let code = a.engine.relaySettings?.code
        expectTrue(c.engine.relaySettings?.code != code)
        a.engine.openPairingWindow()
        await a.expect("等待配对") { if case .hosting = $0.pairing { true } else { false } }
        c.engine.pair(at: a.endpoint)
        await waitUntil("两边都显示数字") { [a, c].allSatisfy { if case .verifying = $0.now.pairing { true } else { false } } }
        [a, c].forEach { $0.engine.confirmPairing(matches: true) }
        await expectRelayed(b, c)
        expectTrue([a, b, c].allSatisfy { $0.engine.relaySettings?.code == code })
        // 退出以后也记得用过试用。
        a.engine.leaveSpace()
        await a.expect("退出") { !$0.status.isConfigured }
        expectTrue(a.status.relay.hasTried)
    }

    /// 在同一个 Wi-Fi 下加入：两边核对数字。
    private static func pairNearby(_ guest: SyncTestDevice, with host: SyncTestDevice) async {
        host.engine.openPairingWindow()
        await host.expect("等待配对") { if case .hosting = $0.pairing { true } else { false } }
        guest.engine.pair(at: host.endpoint)
        await confirm(guest, host)
    }

    private static func confirm(_ a: SyncTestDevice, _ b: SyncTestDevice) async {
        await waitUntil("两边都显示数字") { [a, b].allSatisfy { if case .verifying = $0.now.pairing { true } else { false } } }
        [a, b].forEach { $0.engine.confirmPairing(matches: true) }
    }

    /// 一台买了上网卡，另一台点了试用，然后才凑到一起：不管谁加入谁，都用买来的那个。退款以后两台都断开。
    private static func paidCodeBeatsATrial(_ program: String) async throws {
        let shop = try await Shop(program)
        defer { shop.close() }
        for (days, joinsNearby, paidJoins) in [(365, true, true), (0, false, true), (30, true, false)] {
            let paid = try device("买了的"), trial = try device("试用的")
            defer { [paid, trial].forEach { $0.shutDown() } }
            await paid.createSpace()
            await trial.createSpace()
            let code = try shop.sell(days: days)
            expectNil(await paid.engine.useRelay(address: shop.relay.address, code: code))
            // 试用的后开通，时间更新。
            try await Task.sleep(for: .milliseconds(20))
            expectNil(await trial.engine.startTrial(at: shop.relay.address))
            for each in [paid, trial] { await each.expect("登录中继") { $0.status.relay.state == .online } }
            let (guest, host) = paidJoins ? (paid, trial) : (trial, paid)
            if joinsNearby { await pairNearby(guest, with: host) } else { try await connect(guest, to: host) }
            await waitUntil("两台都用买来的", within: 20) {
                [paid, trial].allSatisfy { $0.engine.relaySettings?.code == code && $0.status.relay.state == .online && $0.status.relay.plan?.isTrial != true }
            }
            // 在同一个 Wi-Fi 下是直连的，不经过服务器，退款以后也照常。
            if joinsNearby { await waitUntil("连上了") { paid.isConnected(to: trial) && trial.isConnected(to: paid) } } else { await expectRelayed(paid, trial) }
            try shop.refund(code)
            await waitUntil("退款后两台都断开", within: 20) { [paid, trial].allSatisfy { $0.status.relay.state == .failed(.accessDenied) } }
            if !joinsNearby { await waitUntil("彼此也断开了", within: 20) { !paid.isConnected(to: trial) && !trial.isConnected(to: paid) } }
        }
    }

    /// 买来的已经退款，就不能再顶掉别人的试用。
    private static func trialBeatsARefundedCode(_ program: String) async throws {
        let shop = try await Shop(program)
        let a = try device("退款的"), b = try device("试用的")
        defer { [a, b].forEach { $0.shutDown() }; shop.close() }
        await a.createSpace()
        await b.createSpace()
        let code = try shop.sell(days: 365)
        expectNil(await a.engine.useRelay(address: shop.relay.address, code: code))
        await a.expect("登录中继") { $0.status.relay.state == .online }
        try shop.refund(code)
        // 界面上不能还写着能用多少天。
        await a.expect("停用了", within: 20) { $0.status.relay.state == .failed(.accessDenied) && $0.status.relay.plan == nil && $0.status.relay.usage.deviceLimit == 0 }
        expectNil(await b.engine.startTrial(at: shop.relay.address))
        await b.expect("登录中继") { $0.status.relay.state == .online }
        let trial = b.engine.relaySettings!.code
        try await connect(a, to: b)
        await waitUntil("都用试用的", within: 20) { [a, b].allSatisfy { $0.engine.relaySettings?.code == trial && $0.status.relay.state == .online } }
        await expectRelayed(a, b)
    }

    /// 两台都点了「连接另一台电脑」，又同时点了对方：照样只出来一组数字。
    private static func bothClickConnect(_: String) async throws {
        for _ in 0..<5 {
            let a = try device("甲"), b = try device("乙")
            defer { [a, b].forEach { $0.shutDown() } }
            for each in [a, b] {
                await each.createSpace()
                each.engine.openPairingWindow()
                await each.expect("等待配对") { if case .hosting = $0.pairing { true } else { false } }
            }
            let (toA, toB) = (a.endpoint, b.endpoint)
            a.engine.pair(at: toB)
            b.engine.pair(at: toA)
            await waitUntil("两边都显示数字") { [a, b].allSatisfy { if case .verifying = $0.now.pairing { true } else { false } } }
            guard case let .verifying(one, _, _, _) = a.now.pairing, case let .verifying(two, _, _, _) = b.now.pairing else { continue }
            expectEqual(one, two)
            [a, b].forEach { $0.engine.confirmPairing(matches: true) }
            await waitUntil("都加好了") { a.status.devices.count == 1 && b.status.devices.count == 1 }
            expectEqual(a.engine.recoveryCode, b.engine.recoveryCode)
        }
    }

    private static func renewalReachesEveryDevice(_ program: String) async throws {
        let shop = try await Shop(program)
        let a = try device("甲"), b = try device("乙")
        defer { [a, b].forEach { $0.shutDown() }; shop.close() }
        await a.createSpace()
        expectNil(await a.engine.startTrial(at: shop.relay.address))
        await a.expect("登录中继") { $0.status.relay.state == .online }
        try await connect(b, to: a)
        await expectRelayed(a, b)
        // 填错的不会存下来，原来的照样用。
        let trial = b.engine.relaySettings
        expectEqual(await b.engine.useRelay(address: shop.relay.address, code: "wrong-code-0000"), .accessDenied)
        expectEqual(b.engine.relaySettings, trial)
        expectEqual(await b.engine.useRelay(address: "http://127.0.0.1:1", code: "any-code-000000"), .unreachable)
        expectEqual(b.engine.relaySettings, trial)
        expectTrue(a.isConnected(to: b))
        // 在一台上续费，另一台跟着换，试用没用完的天数也算上。
        let code = try shop.sell(days: 365)
        expectNil(await b.engine.useRelay(address: shop.relay.address, code: code))
        await waitUntil("两台都知道", within: 20) { [a, b].allSatisfy { days($0.status.relay.plan) == 379 && $0.status.relay.state == .online } }
        expectTrue(!a.status.relay.plan!.isTrial)
        await expectRelayed(a, b)
        // 手里还是试用码也已经能用，重新连上以后才换成新的卡号。
        await waitUntil("换成新的卡号") { a.engine.relaySettings?.code == code }
        let text = try await a.copy("续费以后")
        await b.expect("收到") { $0.clipboard == text }
    }

    /// 用着朋友的卡，自己又买了一张：说了是续费才接上，不然两张各是各的。
    private static func anotherPassIsNotARenewal(_ program: String) async throws {
        let shop = try await Shop(program)
        let a = try device("甲"), b = try device("乙"), friend = try device("朋友")
        defer { [a, b, friend].forEach { $0.shutDown() }; shop.close() }
        let shared = try shop.sell(days: 100), mine = try shop.sell(days: 30), third = try shop.sell(days: 60)
        for each in [a, friend] {
            await each.createSpace()
            expectNil(await each.engine.useRelay(address: shop.relay.address, code: shared))
            await each.expect("登录中继") { $0.status.relay.state == .online && days($0.status.relay.plan) == 100 }
        }
        try await connect(b, to: a)
        await expectRelayed(a, b)
        func bothUse(_ code: String, _ left: Int) async {
            await waitUntil("两台都换了", within: 20) {
                [a, b].allSatisfy { $0.engine.relaySettings?.code == code && $0.status.relay.state == .online && days($0.status.relay.plan) == left }
            }
        }
        expectNil(await a.engine.useRelay(address: shop.relay.address, code: mine))
        await bothUse(mine, 30)
        // 朋友那张没有多出天数，也没有断过。
        expectTrue(friend.status.relay.state == .online && days(friend.status.relay.plan) == 100)
        // 已经在用的不能拿来续费，填成自己这一张也不行，原来的照样用。
        for used in [shared, mine] { expectEqual(await b.engine.useRelay(address: shop.relay.address, code: used, isRenewal: true), .alreadyUsed) }
        await bothUse(mine, 30)
        expectNil(await b.engine.useRelay(address: shop.relay.address, code: third, isRenewal: true))
        await bothUse(third, 90)
        await expectRelayed(a, b)
        let text = try await a.copy("续费以后")
        await b.expect("收到") { $0.clipboard == text }
        expectTrue(friend.status.relay.state == .online && days(friend.status.relay.plan) == 100)
    }

    /// 快到期和到期各说一次，重启也不重复；续费以后接着用。
    private static func expiryIsExplainedOnce(_ program: String) async throws {
        let shop = try await Shop(program)
        let a = try device("甲"), b = try device("乙")
        defer { [a, b].forEach { $0.shutDown() }; shop.close() }
        await a.createSpace()
        expectNil(await a.engine.startTrial(at: shop.relay.address))
        await a.expect("登录中继") { $0.status.relay.state == .online }
        try await connect(b, to: a)
        await expectRelayed(a, b)
        func reminders(_ device: SyncTestDevice) -> [SyncRelayPlan] {
            device.now.notices.compactMap { if case let .relayPlan(plan) = $0 { plan } else { nil } }
        }
        try await shop.shorten(to: 2 * 86400)
        await waitUntil("快到期时提醒", within: 30) { reminders(a).count == 1 && reminders(b).count == 1 }
        expectTrue(!reminders(a)[0].isOver)
        try await a.restart()
        await expectRelayed(a, b)
        expectTrue(reminders(a).isEmpty, "重启以后不再说")
        try await shop.shorten(to: -5)
        await waitUntil("到期了", within: 30) { [a, b].allSatisfy { $0.status.relay.state == .failed(.expired) && reminders($0).last?.isOver == true } }
        expectEqual(days(a.status.relay.plan), 0)
        let code = try shop.sell(days: 30)
        expectNil(await a.engine.useRelay(address: shop.relay.address, code: code))
        await a.expect("续费以后恢复") { $0.status.relay.state == .online && days($0.status.relay.plan) == 30 }
        // 另一台连不上中继，听不到新的上网卡。旧的那个照样有效，它下次再试就进得去。
        b.engine.refreshConnections()
        await expectRelayed(a, b)
        await b.expect("换成新的") { $0.status.relay.plan == a.status.relay.plan }
        expectEqual(b.engine.relaySettings?.code, code)
    }

    /// 在甲上生成连接码，乙输入它。
    private static func connect(_ guest: SyncTestDevice, to host: SyncTestDevice) async throws {
        host.engine.createInvite()
        await host.expect("有了连接码") { $0.status.invite != nil }
        guest.engine.join(with: SyncInvite(userInput: host.status.invite!.invite.text(omitting: nil), relay: nil)!)
        await guest.expect("加入") { $0.pairing == .finished(deviceName: host.name) }
    }

    /// 两台不在同一个网络，新电脑连中继的地址都没有：输入连接码就全都有了，也不用核对数字。
    private static func connectionCodeAddsADevice(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let a = try await host("书房 Mac", relay), b = try device("MacBook"), stranger = try device("陌生人")
        defer { [a, b, stranger].forEach { $0.shutDown() }; relay.stop() }
        let secret = try await a.copy("加入之前的内容")
        let before = try await b.copy("乙自己的")
        // 乙自己先点过「从这台电脑开始」，还没有别的电脑。
        await b.createSpace()
        // 甲还开着「添加设备」，等的就是它。
        a.engine.openPairingWindow()
        await a.expect("等待配对") { if case .hosting = $0.pairing { true } else { false } }
        try await connect(b, to: a)
        await a.expect("不用再等") { $0.pairing == .finished(deviceName: "MacBook") }
        await expectRelayed(a, b)
        expectEqual(b.engine.recoveryCode, a.engine.recoveryCode)
        expectEqual(b.engine.relaySettings, a.engine.relaySettings)
        expectTrue(a.status.joinRequests.isEmpty && b.status.joinWaits.isEmpty, "不用再点同意")
        await a.expect("告诉用户谁加入了") { $0.notices.contains(.deviceJoined(name: "MacBook")) }
        expectNil(a.status.invite, "用过就作废")
        expectTrue(b.now.clipboard == before && b.now.clipboard != secret, "加入之前的复制不补发")
        for (from, to) in [(a, b), (b, a)] {
            let text = try await from.copy("从\(from.name)复制")
            await to.expect("收到") { $0.clipboard == text }
        }
        // 连接码和准入码一样，不写进普通文件。
        a.engine.createInvite()
        await a.expect("有了连接码") { $0.status.invite != nil }
        expectTrue(!a.hasSaved(a.status.invite!.invite.code))
        // 猜的连接码谁也找不到。
        stranger.engine.join(with: SyncInvite(userInput: "K7M2P-9QXRT", relay: relay.address)!)
        await stranger.expect("说得出原因") { $0.pairing == .failed(.unknownInvite) }
        expectTrue(!stranger.status.isConfigured)
        // 中继不在的时候。
        stranger.engine.join(with: SyncInvite(userInput: "K7M2P-9QXRT@127.0.0.1:1", relay: nil)!)
        await stranger.expect("说得出原因") { $0.pairing == .failed(.cannotConnect) }
    }

    private static func connectionCodeWorksOnce(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let a = try await host("甲", relay), b = try device("乙"), c = try device("丙")
        defer { [a, b, c].forEach { $0.shutDown() }; relay.stop() }
        a.engine.createInvite()
        await a.expect("有了连接码") { $0.status.invite != nil }
        let invite = a.status.invite!.invite
        b.engine.join(with: invite)
        await expectRelayed(a, b)
        c.engine.join(with: invite)
        await c.expect("用过的不行") { $0.pairing == .failed(.unknownInvite) }
        // 换一个、收回，原来的都不能再用。
        a.engine.createInvite()
        await a.expect("新的连接码") { $0.status.invite.map { $0.invite != invite } == true }
        let second = a.status.invite!.invite
        a.engine.createInvite()
        await a.expect("又换了一个") { $0.status.invite.map { $0.invite != second } == true }
        c.engine.join(with: second)
        await c.expect("换掉的不行") { $0.pairing == .failed(.unknownInvite) }
        let third = a.status.invite!.invite
        a.engine.withdrawInvite()
        await a.expect("收回") { $0.status.invite == nil }
        c.engine.join(with: third)
        await waitUntil("收回的不行") { c.now.pairing == .failed(.unknownInvite) }
        expectEqual(a.status.devices.count, 1)
        // 已经和别的电脑在同步的，不会被拉到另一组去。
        a.engine.createInvite()
        await a.expect("有了连接码") { $0.status.invite != nil }
        let other = try await host("丁", relay)
        defer { other.shutDown() }
        try await connect(c, to: other)
        await expectRelayed(c, other)
        c.engine.join(with: a.status.invite!.invite)
        try await Task.sleep(for: .seconds(1))
        expectEqual(c.engine.recoveryCode, other.engine.recoveryCode)
        expectEqual(a.status.devices.count, 1)
    }

    /// 发给另一台的人以后，自己的电脑重启过、中继也断过，连接码照样能用。
    private static func connectionCodeSurvivesRestarts(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let a = try await host("甲", relay), b = try device("乙")
        defer { [a, b].forEach { $0.shutDown() }; relay.stop() }
        a.engine.createInvite()
        await a.expect("有了连接码") { $0.status.invite != nil }
        let invite = a.status.invite!.invite
        try await a.restart()
        await a.expect("还在") { $0.status.invite?.invite == invite && $0.status.relay.state == .online }
        relay.stop()
        await a.expect("断开") { $0.status.relay.state != .online }
        try await relay.start()
        await a.expect("连回来", within: 30) { $0.status.relay.state == .online }
        try await Task.sleep(for: .milliseconds(300))
        b.engine.join(with: invite)
        await expectRelayed(a, b)
        // 换了中继，旧的连接码就找不到这里了。
        a.engine.createInvite()
        await a.expect("有了连接码") { $0.status.invite != nil }
        a.engine.setRelay(address: "", code: "")
        await a.expect("作废") { $0.status.invite == nil }
    }

    /// 经过中继补收时只要文字和不大的截图，别把一天的流量花在这上面。
    private static func missedCopiesStaySmall(_ program: String) async throws {
        let relay = try await SyncTestRelay(program)
        let source = try folder()
        let (a, b) = try await pair(relay)
        defer { a.shutDown(); b.shutDown(); relay.stop(); try? FileManager.default.removeItem(at: source) }
        a.keepsHistory = true
        b.engine.stop()
        await a.expect("乙离线") { $0.status.devices.first?.connection.isConnected == false }
        try await a.copy("离线时的文字")
        try await a.copy(SyncClipContent(kind: .files, files: [try file(1 << 20, in: source)]))
        try await a.copy(SyncClipContent(kind: .files, files: [try file(3 << 20, in: source)]))
        let last = try await a.copy("最后一条")
        b.engine.start()
        await b.expect("最近的一条照常") { $0.clipboard == last }
        await b.expect("补进历史") { $0.received.filter { $0.copiedAt != nil }.count == 2 }
        try await Task.sleep(for: .seconds(1))
        expectEqual(b.now.received.count, 3, "大的不补")
        expectEqual(b.now.clipboard, last)
    }

    // MARK: - 与 Windows 版

    private static func windowsStartsATrial(_ program: String, _ windows: String) async throws {
        let shop = try await Shop(program)
        let pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false), mac = try device("Mac")
        defer { mac.shutDown(); pc.shutDown(); shop.close() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        expectEqual(await pc.ask("trial", ["relay": shop.relay.address]).reason, nil)
        await pc.expect("登录中继") { $0.status?.relay == "Online" && $0.status?.plan?.trial == true }
        pc.run("invite")
        await pc.expect("有了连接码") { $0.status?.invite != nil }
        mac.engine.join(with: SyncInvite(userInput: pc.now.status!.invite!, relay: nil)!)
        await expectRelayed(mac, pc)
        expectTrue(mac.status.relay.plan!.isTrial)
        expectEqual(pc.now.status!.plan!.until, mac.status.relay.plan!.until)
        // 在 Mac 上续费，PC 跟着换；PC 上填错的不会存下来。
        let code = try shop.sell(days: 365)
        expectNil(await mac.engine.useRelay(address: shop.relay.address, code: code))
        await pc.expect("也续上了", within: 20) { $0.status?.relay == "Online" && $0.status?.plan?.trial == false }
        expectEqual(await pc.ask("use", ["relay": shop.relay.address, "access": "wrong-code-0000"]).reason, "AccessDenied")
        await expectRelayed(mac, pc)
        try await shop.shorten(to: -5)
        await pc.expect("知道到期了", within: 30) { $0.status?.relay == "Expired" && $0.notices.contains { $0.text == "RelayPlan" } }
        let another = try shop.sell(days: 30)
        expectEqual(await pc.ask("use", ["relay": shop.relay.address, "access": code, "renews": true]).reason, "AlreadyUsed")
        expectEqual(await pc.ask("use", ["relay": shop.relay.address, "access": another, "renews": true]).reason, nil)
        await pc.expect("续费以后恢复") { $0.status?.relay == "Online" }
        mac.engine.refreshConnections()
        await expectRelayed(mac, pc)
        await waitUntil("Mac 也换成新的") { mac.engine.relaySettings?.code == another }
    }

    /// 只有一个名额，已经有人在用：两种电脑都说得出是满了，也不算试过。那一份换成上网卡以后，名额就空出来。
    private static func windowsFindsTrialsFull(_ program: String, _ windows: String) async throws {
        let shop = try await Shop(program, extra: ["-trials-max", "1"])
        let first = try device("先来的"), mac = try device("Mac"), pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        defer { [first, mac].forEach { $0.shutDown() }; pc.shutDown(); shop.close() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        await first.createSpace()
        await mac.createSpace()
        expectNil(await first.engine.startTrial(at: shop.relay.address))
        expectEqual(await mac.engine.startTrial(at: shop.relay.address), .trialsFull)
        expectEqual(await pc.ask("trial", ["relay": shop.relay.address]).reason, "TrialsFull")
        expectTrue(!mac.status.relay.hasTried && mac.engine.relaySettings == nil)
        expectNil(await first.engine.useRelay(address: shop.relay.address, code: try shop.sell(days: 30)))
        expectEqual(await pc.ask("trial", ["relay": shop.relay.address]).reason, nil)
        await pc.expect("开始试用") { $0.status?.relay == "Online" && $0.status?.plan?.trial == true }
    }

    /// PC 上买过上网卡，再用连接码加入正在试用的 Mac：Mac 也换成买来的。
    private static func windowsBringsAPaidCode(_ program: String, _ windows: String) async throws {
        let shop = try await Shop(program)
        let mac = try device("Mac"), pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        defer { mac.shutDown(); pc.shutDown(); shop.close() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        let code = try shop.sell(days: 365)
        expectEqual(await pc.ask("use", ["relay": shop.relay.address, "access": code]).reason, nil)
        await mac.createSpace()
        expectNil(await mac.engine.startTrial(at: shop.relay.address))
        await mac.expect("登录中继") { $0.status.relay.state == .online }
        mac.engine.createInvite()
        await mac.expect("有了连接码") { $0.status.invite != nil }
        pc.run("enter", ["code": mac.status.invite!.invite.text(omitting: nil)])
        await waitUntil("都用买来的", within: 20) { mac.engine.relaySettings?.code == code && pc.now.status?.plan?.trial == false }
        await expectRelayed(mac, pc)
    }

    /// PC 上买来的已经退款，再加入正在试用的 Mac：不能抱着用不了的那张不放。
    private static func windowsFollowsATrialAfterARefund(_ program: String, _ windows: String) async throws {
        let shop = try await Shop(program)
        let mac = try device("Mac"), pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        defer { mac.shutDown(); pc.shutDown(); shop.close() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        let code = try shop.sell(days: 365)
        expectEqual(await pc.ask("use", ["relay": shop.relay.address, "access": code]).reason, nil)
        await pc.expect("登录中继") { $0.status?.relay == "Online" && $0.status?.plan != nil }
        try shop.refund(code)
        await pc.expect("停用了", within: 20) { $0.status?.relay == "AccessDenied" && $0.status?.plan == nil }
        await mac.createSpace()
        expectNil(await mac.engine.startTrial(at: shop.relay.address))
        await mac.expect("登录中继") { $0.status.relay.state == .online }
        mac.engine.createInvite()
        await mac.expect("有了连接码") { $0.status.invite != nil }
        pc.run("enter", ["code": mac.status.invite!.invite.text(omitting: nil)])
        await pc.expect("换用试用", within: 20) { $0.status?.relay == "Online" && $0.status?.plan?.trial == true }
        await expectRelayed(mac, pc)
        expectTrue(mac.status.relay.plan?.isTrial == true)
    }

    private static func windowsJoinsWithAConnectionCode(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program)
        let mac = try await host("Mac", relay), pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false)
        defer { mac.shutDown(); pc.shutDown(); relay.stop() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        mac.engine.createInvite()
        await mac.expect("有了连接码") { $0.status.invite != nil }
        pc.run("enter", ["code": mac.status.invite!.invite.text(omitting: nil).lowercased()])
        await pc.expect("加入") { $0.pairing?.state == "Finished" && $0.pairing?.name == "Mac" }
        await expectRelayed(mac, pc)
        expectEqual(mac.status.devices.first?.name, "PC")
        expectNil(mac.status.invite)
        expectTrue(mac.status.joinRequests.isEmpty)
        let first = try await mac.copy("从 Mac 复制")
        await pc.expect("收到") { $0.clipboard == first }
        let second = await pc.copy("从 PC 复制")
        await mac.expect("收到") { $0.clipboard == second }
        pc.run("enter", ["code": "K7M2P-9QXRT@" + relay.address])
        // 已经在同步的不会被拉走。
        try await Task.sleep(for: .milliseconds(500))
        expectEqual(await pc.ask("code").text, mac.engine.recoveryCode)
    }

    private static func windowsGivesAConnectionCode(_ program: String, _ windows: String) async throws {
        let relay = try await SyncTestRelay(program)
        let pc = try SyncWindowsPeer("PC", program: windows, sharesAddresses: false), mac = try device("Mac"), late = try device("晚了一步")
        defer { [mac, late].forEach { $0.shutDown() }; pc.shutDown(); relay.stop() }
        await pc.expect("启动") { $0.status?.id != nil }
        pc.run("create")
        pc.run("relay", ["relay": relay.address, "access": SyncTestRelay.code])
        await pc.expect("登录中继") { $0.status?.relay == "Online" }
        pc.run("invite")
        await pc.expect("有了连接码") { $0.status?.invite != nil }
        let code = pc.now.status!.invite!
        // 重启以后照样有效。
        pc.run("restart")
        await pc.expect("退出") { $0.status?.invite == nil }
        await pc.expect("还在") { $0.status?.invite == code && $0.status?.relay == "Online" }
        mac.engine.join(with: SyncInvite(userInput: code, relay: nil)!)
        await mac.expect("加入") { $0.pairing == .finished(deviceName: "PC") }
        await expectRelayed(mac, pc)
        await pc.expect("用过就作废") { $0.status?.invite == nil && $0.notices.contains { $0.text == "DeviceJoined" && $0.name == "Mac" } }
        late.engine.join(with: SyncInvite(userInput: code, relay: nil)!)
        await late.expect("用过的不行") { $0.pairing == .failed(.unknownInvite) }
    }
}
