import CryptoKit
import Foundation
import PastePlusSync

/// 跨设备同步核心层的精简属性与对抗测试：
/// 聚焦在共享固定向量无法穷举的高状态空间边界：
/// 1. 加密信封/分块/握手/恢复码的随机载荷、对齐、篡改与截断对抗；
/// 2. 文件名清洗不变量（macOS & Windows）与符号链接越界结构性对抗；
/// 3. `SyncFileReceiver` 任意切分点多次 `settle -> suspend -> resume` 真实落盘字节级验证。
///
/// 跨端契约（地址解析、防循环策略、连接码、消息编解码等）由 `sync-vectors-v1.json` 统一守护。
/// 单独运行：`swift run PastePlusCoreBehaviorTests --sync-pbt`
enum SyncPropertyTests {
    private static func envUInt64(_ key: String) -> UInt64? {
        ProcessInfo.processInfo.environment[key].flatMap { UInt64($0) }
    }

    private static func envInt(_ key: String) -> Int? {
        ProcessInfo.processInfo.environment[key].flatMap { Int($0) }
    }

    static func runAll(verbose: Bool = false) throws {
        let singleSeed = envUInt64("PASTEPLUS_SYNC_PBT_SEED")
        let overrideTrials = envInt("PASTEPLUS_SYNC_PBT_TRIALS")

        if verbose { print("[sync-pbt] 1/3 CryptoAdversarial...") }
        try runCryptoAdversarialSuite(singleSeed: singleSeed, trials: overrideTrials ?? 80)

        if verbose { print("[sync-pbt] 2/3 FileNamesAndSymlinks...") }
        runFileNamesAndSymlinksSuite(singleSeed: singleSeed, trials: overrideTrials ?? 120)

        if verbose { print("[sync-pbt] 3/3 ReceiverResumable...") }
        try runReceiverResumableSuite(singleSeed: singleSeed, trials: overrideTrials ?? 40)

        if verbose { print("[sync-pbt] done (failures=0)") }
    }

    // MARK: - 1. 恢复码 / 信封 / 分块 / 握手 对抗测试

    private static func runParallelSeeds(_ seeds: [UInt64], _ body: @Sendable (Int, UInt64) throws -> Void) throws {
        if seeds.count <= 1 {
            for (idx, seed) in seeds.enumerated() { try body(idx, seed) }
            return
        }
        nonisolated(unsafe) let errors = UnsafeMutablePointer<Error?>.allocate(capacity: seeds.count)
        errors.initialize(repeating: nil, count: seeds.count)
        defer {
            errors.deinitialize(count: seeds.count)
            errors.deallocate()
        }
        DispatchQueue.concurrentPerform(iterations: seeds.count) { idx in
            do {
                try body(idx, seeds[idx])
            } catch {
                errors[idx] = error
            }
        }
        for idx in 0..<seeds.count {
            if let error = errors[idx] { throw error }
        }
    }

    private static func runCryptoAdversarialSuite(singleSeed: UInt64?, trials: Int) throws {
        let seeds: [UInt64] = singleSeed.map { [$0] } ?? (0..<trials).map { 0x51C0_1001 &+ UInt64($0) }
        let keyForCrypto = SyncSpaceKey(seed: Data(repeating: 0x3C, count: 19))!

        try runParallelSeeds(seeds) { idx, seed in
            var rng = PBTSplitMix64(seed: seed)

            // SyncSpaceKey：随机 19B 种子往返、常见抄写混淆容错、单字符篡改必失败
            var rawSeed = rng.nextBytes(19)
            rawSeed[18] &= 0b1111_1100
            let space = SyncSpaceKey(seed: rawSeed)!
            let code = space.recoveryCode
            let messy = code.lowercased()
                .replacingOccurrences(of: "-", with: rng.nextBool() ? " " : "–")
                .replacingOccurrences(of: "0", with: "o")
                .replacingOccurrences(of: "1", with: "l")
            guard try SyncSpaceKey(recoveryCode: messy) == space else {
                fatalError("[sync-pbt] recoveryCode round-trip failed at seed=\(seed)")
            }
            var chars = Array(code)
            let pos = [0, 1, 2, 3, 5, 10, 20, chars.count - 1][rng.nextInt(8)]
            chars[pos] = chars[pos] == "A" ? "B" : "A"
            if (try? SyncSpaceKey(recoveryCode: String(chars))) != nil {
                fatalError("[sync-pbt] mutated recoveryCode accepted at seed=\(seed)")
            }

            // SyncEnvelope：往返、256B 补齐、任意位翻转与任意截断必拒
            let bodyLen = switch rng.nextInt(6) {
            case 0: 0
            case 1: rng.nextClosed(1...64)
            case 2: rng.nextClosed(500...560)
            case 3: rng.nextClosed(600...4096)
            case 4: rng.nextClosed(4096...32_768)
            default: rng.nextClosed(1...255)
            }
            let body: Data = rng.nextBool()
                ? Data(repeating: UInt8(rng.nextInt(256)), count: bodyLen)
                : rng.nextBytes(bodyLen)
            let meta = Data("{\"t\":\(idx)}".utf8)
            let header = SyncEnvelopeHeader(k: space.keyID, from: rng.nextHex(8), to: "*", mid: rng.nextHex(8))
            let sealed = try SyncEnvelope.seal(header: header, meta: meta, body: body, key: keyForCrypto.envelopeKey)
            let prefixLen = 8 + (try SyncJSON.encode(header)).count
            let ciphertextLen = sealed.count - prefixLen - 12 - 16
            guard ciphertextLen > 0, ciphertextLen % 256 == 0 else {
                fatalError("[sync-pbt] envelope plaintext not padded to 256B: \(ciphertextLen)")
            }
            let opened = try SyncEnvelope.open(sealed, key: keyForCrypto.envelopeKey)
            guard opened.header == header, opened.meta == meta, opened.body == body else {
                fatalError("[sync-pbt] envelope round-trip mismatch at seed=\(seed)")
            }
            var tampered = sealed
            tampered[rng.nextInt(sealed.count)] ^= UInt8(1 << rng.nextInt(8))
            if (try? SyncEnvelope.open(tampered, key: keyForCrypto.envelopeKey)) != nil {
                fatalError("[sync-pbt] tampered envelope accepted at seed=\(seed)")
            }
            let cutLen = rng.nextInt(sealed.count)
            if (try? SyncEnvelope.open(sealed.prefix(cutLen), key: keyForCrypto.envelopeKey)) != nil {
                fatalError("[sync-pbt] truncated envelope accepted at cut=\(cutLen)")
            }

            // SyncBlobCipher：分块往返与索引/长度绑定
            let blobSize = rng.nextClosed(1...(SyncProtocol.chunkSize * 2 + 137))
            let blobData = rng.nextBytes(blobSize)
            let blobRef = SyncBlobReference(id: rng.nextHex(8), size: Int64(blobSize), key: rng.nextBytes(32))
            var assembled = Data(capacity: blobSize)
            for chunkIndex in 0..<blobRef.chunkCount {
                let r = blobRef.chunkRange(chunkIndex)
                let plain = Data(blobData[Int(r.lowerBound)..<Int(r.upperBound)])
                let enc = try SyncBlobCipher.seal(plain, index: chunkIndex, of: blobRef)
                if chunkIndex == 0 && blobRef.chunkCount > 1 {
                    if (try? SyncBlobCipher.open(enc, index: 1, of: blobRef)) != nil {
                        fatalError("[sync-pbt] blob chunk accepted at wrong index")
                    }
                }
                assembled.append(try SyncBlobCipher.open(enc, index: chunkIndex, of: blobRef))
            }
            guard assembled == blobData else { fatalError("[sync-pbt] blob reassembly mismatch at seed=\(seed)") }

            // SyncHandshake：前 30 轮验证 link & pairing 握手与会话密文往返（篡改拒绝由 SyncBehaviorTests 覆盖）
            if idx < 30 {
                let mode: SyncHandshake.Mode = rng.nextBool() ? .link(space.linkKeys) : .pairing
                var a = SyncHandshake(initiator: true, mode: mode, staticKey: .init())
                var b = SyncHandshake(initiator: false, mode: mode, staticKey: .init())
                let m1 = try a.write()
                try b.read(m1)
                let m2 = try b.write()
                try a.read(m2)
                let m3 = try a.write()
                try b.read(m3)
                var sa = try a.finish()
                var sb = try b.finish()
                guard sa.transcript == sb.transcript else { fatalError("[sync-pbt] handshake transcript mismatch") }
                let msg = rng.nextBytes(rng.nextClosed(0...256))
                let enc = try sa.sending.seal(msg)
                guard try sb.receiving.open(enc) == msg else { fatalError("[sync-pbt] handshake decrypt mismatch") }
            }
        }
    }

    // MARK: - 2. 文件名安全不变量 & 符号链接结构性对抗

    private static let windowsReserved: Set<String> = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"]

    private static func isWindowsReservedStem(_ name: String) -> Bool {
        let stem = name.split(separator: ".", maxSplits: 1, omittingEmptySubsequences: false).first.map {
            String($0).trimmingCharacters(in: CharacterSet(charactersIn: " ")).uppercased()
        } ?? ""
        if windowsReserved.contains(stem) { return true }
        return stem.unicodeScalars.count == 4
            && (stem.hasPrefix("COM") || stem.hasPrefix("LPT"))
            && "123456789¹²³".unicodeScalars.contains(stem.unicodeScalars.last!)
    }

    private static func randomAdversarialComponent(_ rng: inout PBTSplitMix64) -> String {
        switch rng.nextInt(12) {
        case 0: return ["CON", "prn.txt", "AUX   ", "nul.tar.gz", "COM1", "LPT9.log", "COM²", "CONIN$"][rng.nextInt(8)]
        case 1: return String(repeating: "a", count: 235) + String(repeating: ".", count: 20) + String(repeating: "x", count: 40)
        case 2: return String(repeating: " ", count: 242) + String(repeating: "x", count: 40)
        case 3: return "CON" + String(repeating: " ", count: 240) + String(repeating: "x", count: 40)
        case 4: return ".." + String(repeating: " ", count: 240) + String(repeating: "x", count: 40)
        case 5: return String(repeating: "中", count: 90) + ".png"
        case 6: return ["Report.txt", "report.txt", "REPORT.TXT", "cafe\u{0301}.txt", "caf\u{00E9}.txt"][rng.nextInt(5)]
        case 7: return "a<b:c>\"d\\e|f?g*\u{0001}\u{001F}\u{007F}.bin"
        case 8: return "...   "
        case 9: return "file-\(rng.nextClosed(0...5)).\(rng.nextBool() ? "txt" : "bin")"
        case 10: return ".hidden-\(rng.nextClosed(0...3))"
        default: return String(repeating: "b", count: rng.nextClosed(1...260)) + (rng.nextBool() ? ".json" : "")
        }
    }

    private static func runFileNamesAndSymlinksSuite(singleSeed: UInt64?, trials: Int) {
        let seeds: [UInt64] = singleSeed.map { [$0] } ?? (0..<trials).map { 0x51C0_2001 &+ UInt64($0) }

        try? runParallelSeeds(seeds) { _, seed in
            var rng = PBTSplitMix64(seed: seed)

            for platform in [SyncPlatform.mac, SyncPlatform.windows] {
                var resolver = SyncFileNameResolver(platform: platform)
                var seenResolved = Set<String>()
                var seenOriginals = Set<String>()
                let itemCount = rng.nextClosed(5...16)
                for _ in 0..<itemCount {
                    let depth = rng.nextClosed(1...3)
                    let comps = (0..<depth).map { _ in randomAdversarialComponent(&rng) }
                    for comp in comps {
                        let safe = SyncFileNameResolver.safeName(comp, platform: platform)
                        guard !safe.isEmpty, safe != ".", safe != "..", safe.utf8.count <= 240 else {
                            fatalError("[sync-pbt] safeName violated length/dot invariant: \(safe.debugDescription)")
                        }
                        if safe.unicodeScalars.contains(where: { $0.value < 0x20 || $0.value == 0x7F || $0 == "/" }) {
                            fatalError("[sync-pbt] safeName kept forbidden char: \(safe.debugDescription)")
                        }
                        if platform == .windows {
                            if safe.last == "." || safe.last == " " {
                                fatalError("[sync-pbt] Windows safeName has trailing dot/space: \(safe.debugDescription)")
                            }
                            if isWindowsReservedStem(safe) {
                                fatalError("[sync-pbt] Windows safeName produced reserved stem: \(safe.debugDescription)")
                            }
                            if safe.unicodeScalars.contains(where: { "<>:\"\\|?*".unicodeScalars.contains($0) }) {
                                fatalError("[sync-pbt] Windows safeName kept forbidden win char: \(safe.debugDescription)")
                            }
                        }
                    }
                    let rel = comps.joined(separator: "/")
                    guard let resolved = resolver.resolve(rel) else {
                        fatalError("[sync-pbt] valid relative path rejected: \(rel.debugDescription)")
                    }
                    let key = resolved.precomposedStringWithCanonicalMapping.lowercased()
                    if seenOriginals.insert(rel).inserted {
                        guard seenResolved.insert(key).inserted else {
                            fatalError("[sync-pbt] case-insensitive collision for \(rel) -> \(resolved)")
                        }
                    }
                }
                for bad in ["", "/a", "a/", "a//b", ".", "..", "a/../b", "a/./b", Array(repeating: "d", count: 65).joined(separator: "/")] {
                    guard resolver.resolve(bad) == nil else { fatalError("[sync-pbt] traversal accepted: \(bad)") }
                }
            }

            // 结构性符号链接不变量（不照抄生产实现）：
            // (1) 在 depth 层目录下向上跳 depth 次必逃出顶层目录 -> 必须返回 false；
            // (2) 向上跳 depth - 1 次指向顶层内文件 -> 必须返回 true；
            // (3) 任意 k 元环（k=2..5）必返回 false。
            let depth = rng.nextClosed(1...6)
            let dirSegments = (0..<depth).map { "d\($0)" }
            let linkPath = (["top"] + dirSegments + ["lnk"]).joined(separator: "/")
            let escapingTarget = Array(repeating: "..", count: depth + 1).joined(separator: "/") + "/outside"
            let stayingTarget = Array(repeating: "..", count: depth).joined(separator: "/") + "/inside.txt"
            guard !SyncFileNameResolver.linksStayInside([linkPath: escapingTarget]) else {
                fatalError("[sync-pbt] escaping symlink accepted: \(linkPath) -> \(escapingTarget)")
            }
            guard SyncFileNameResolver.linksStayInside([linkPath: stayingTarget]) else {
                fatalError("[sync-pbt] valid interior symlink rejected: \(linkPath) -> \(stayingTarget)")
            }
            let cycleLen = rng.nextClosed(2...5)
            var cycle: [String: String] = [:]
            for i in 0..<cycleLen {
                cycle["top/n\(i)"] = "n\((i + 1) % cycleLen)"
            }
            guard !SyncFileNameResolver.linksStayInside(cycle) else {
                fatalError("[sync-pbt] symlink cycle accepted: \(cycle)")
            }
            // 多跳串联逃逸：每步留在顶层内，但串起 2 跳就逃出顶层
            let upOnly = Array(repeating: "..", count: depth).joined(separator: "/")
            let chainEscape = [
                (["top"] + dirSegments + ["up"]).joined(separator: "/"): upOnly,
                (["top"] + dirSegments + ["out"]).joined(separator: "/"): "up/../outside",
            ]
            guard !SyncFileNameResolver.linksStayInside(chainEscape) else {
                fatalError("[sync-pbt] chained symlink escape accepted: \(chainEscape)")
            }
        }
    }

    // MARK: - 3. SyncFileReceiver 任意切分点多次断点续传（真实磁盘验证）

    private static func runReceiverResumableSuite(singleSeed: UInt64?, trials: Int) throws {
        let seeds: [UInt64] = singleSeed.map { [$0] } ?? (0..<trials).map { 0x51C0_3001 &+ UInt64($0) }
        try runParallelSeeds(seeds) { _, seed in
            var rng = PBTSplitMix64(seed: seed)
            try runReceiverResumableTrial(seed: seed, rng: &rng)
        }
    }

    private static func runReceiverResumableTrial(seed: UInt64, rng: inout PBTSplitMix64) throws {
        let base = FileManager.default.temporaryDirectory.appendingPathComponent("pp-sync-pbt-\(seed)-\(UUID().uuidString)")
        let workspace = base.appendingPathComponent("work", isDirectory: true)
        let dest = base.appendingPathComponent("dest", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: base) }

        var items: [SyncFileItem] = []
        var expectedByOriginal: [(path: String, data: Data)] = []
        var fullStream = Data()
        let rootName = "pkg-\(seed)"
        items.append(SyncFileItem(path: rootName, modifiedMillis: 1_766_500_000_000, isDirectory: true))
        let fileCount = rng.nextClosed(1...7)
        for i in 0..<fileCount {
            let inSub = rng.nextBool()
            let subName = "\(rootName)/sub\(i % 2)"
            if inSub && !items.contains(where: { $0.path == subName }) {
                items.append(SyncFileItem(path: subName, modifiedMillis: 1_766_500_000_000, isDirectory: true))
            }
            let leaf = i == 0 ? "file.bin" : (i == 1 ? "FILE.BIN" : "f\(i).dat")
            let path = inSub ? "\(subName)/\(leaf)" : "\(rootName)/\(leaf)"
            let size = switch rng.nextInt(4) {
            case 0: 0
            case 1: rng.nextClosed(1...17)
            case 2: rng.nextClosed(100...4096)
            default: rng.nextClosed(4096...24_000)
            }
            let payload = rng.nextBytes(size)
            items.append(SyncFileItem(
                path: path, size: Int64(size), modifiedMillis: 1_766_500_000_000,
                isExecutable: rng.nextBool(), isQuarantined: false
            ))
            expectedByOriginal.append((path, payload))
            fullStream.append(payload)
        }

        var pauseOffsets: [Int] = []
        let pauses = rng.nextClosed(1...2)
        for _ in 0..<pauses {
            pauseOffsets.append(fullStream.isEmpty ? 0 : rng.nextClosed(0...fullStream.count))
        }
        pauseOffsets.sort()

        var receiver = try SyncFileReceiver(items: items, workspace: workspace, destination: dest)
        var cursor = 0
        var nextPauseIdx = 0
        while cursor < fullStream.count {
            let targetEnd: Int
            var pauseNow = false
            if nextPauseIdx < pauseOffsets.count && pauseOffsets[nextPauseIdx] <= cursor + 4096 {
                targetEnd = max(cursor, pauseOffsets[nextPauseIdx])
                pauseNow = true
                nextPauseIdx += 1
            } else {
                targetEnd = min(fullStream.count, cursor + rng.nextClosed(1...4096))
            }
            if targetEnd > cursor {
                try receiver.write(Data(fullStream[cursor..<targetEnd]))
                cursor = targetEnd
            }
            if pauseNow {
                let settled = receiver.settle()
                guard settled == Int64(cursor) else {
                    fatalError("[sync-pbt] settle mismatch: got \(settled), expected \(cursor) at seed=\(seed)")
                }
                receiver.suspend()
                receiver = try SyncFileReceiver(items: items, workspace: workspace, destination: dest, resumingAt: settled)
            }
        }
        let top = try receiver.finish()
        guard top.count == 1, top[0].lastPathComponent == rootName else {
            fatalError("[sync-pbt] unexpected top-level output: \(top)")
        }
        var resolver = SyncFileNameResolver(platform: .mac)
        var resolvedPaths: [String: String] = [:]
        for item in items { resolvedPaths[item.path] = resolver.resolve(item.path)! }
        for (orig, expectedData) in expectedByOriginal {
            let finalURL = dest.appendingPathComponent(resolvedPaths[orig]!)
            let actual = try Data(contentsOf: finalURL)
            guard actual == expectedData else {
                fatalError("[sync-pbt] received file bytes mismatch for \(orig) at seed=\(seed)")
            }
        }

        // 多余流字节必须报错
        let extraWork = base.appendingPathComponent("extra-work", isDirectory: true)
        let extraDest = base.appendingPathComponent("extra-dest", isDirectory: true)
        let extraRecv = try SyncFileReceiver(items: items, workspace: extraWork, destination: extraDest)
        var threwExtra = false
        do {
            try extraRecv.write(fullStream + Data([0x42]))
        } catch SyncError.malformed {
            threwExtra = true
        }
        extraRecv.discard()
        guard threwExtra else { fatalError("[sync-pbt] extra trailing bytes were not rejected") }
    }
}
