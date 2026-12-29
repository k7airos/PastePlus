import Foundation
import PastePlusCore
import SQLite3
import zlib

/// 剪贴板存储（SQLiteDatabaseStore）+ 预算清理（ClipboardHistoryBudget）+ 备份归档（ClipboardBackupArchive）
/// 内存参考模型状态机属性测试（Model-Based Stateful PBT）。
///
/// 与 Windows 端 `windows/tests/PastePlus.Tests/ClipboardStorePropertyTests.cs`
/// 共享相同的 SplitMix64 随机生成器、确定性 UUID、命令序列与 FNV-1a 跨端状态摘要，支持双端差分比对。
///
/// 环境变量：
/// - `PASTEPLUS_STORE_PBT_SEED=<uint64>`：只复现指定种子；
/// - `PASTEPLUS_STORE_PBT_TRIALS=<int>`：覆盖随机试验轮数；
/// - `PASTEPLUS_STORE_PBT_AUDIT=1`：跑完全部种子并汇总失败而不中断。
enum ClipboardStorePropertyTests {

    // MARK: - Entry Point

    static func runAll(printDigest: Bool = false) throws {
        let env = ProcessInfo.processInfo.environment
        let customSeed = env["PASTEPLUS_STORE_PBT_SEED"].flatMap(UInt64.init)
        let customTrials = env["PASTEPLUS_STORE_PBT_TRIALS"].flatMap(Int.init).map { max(1, $0) }
        let auditAll = env["PASTEPLUS_STORE_PBT_AUDIT"] == "1"

        func log(_ msg: String) {
            if printDigest {
                fputs("[store-pbt] \(msg)\n", stderr)
                fflush(stderr)
            }
        }

        var failures: [String] = []

        let budgetTrials = customTrials ?? 200
        log("1/4 BudgetCleanup (\(budgetTrials) trials)...")
        let budgetRes = try runBudgetCleanupProperties(seedOverride: customSeed, trials: budgetTrials, auditAll: auditAll)
        if let err = budgetRes.failure { failures.append(err) }

        let storeTrials = customTrials ?? 60
        log("2/4 StoreReferenceModel (\(storeTrials) trials)...")
        let storeRes = try runStoreReferenceModelProperties(seedOverride: customSeed, trials: storeTrials, auditAll: auditAll)
        if let err = storeRes.failure { failures.append(err) }

        let backupTrials = customTrials ?? 30
        log("3/4 BackupArchiveRoundTrip (\(backupTrials) trials)...")
        let backupRes = try runBackupArchiveRoundTripProperties(seedOverride: customSeed, trials: backupTrials, auditAll: auditAll)
        if let err = backupRes.failure { failures.append(err) }

        let advTrials = customTrials ?? 50
        log("4/4 BackupArchiveAdversarial (\(advTrials) trials)...")
        if let err = try runBackupArchiveAdversarialProperties(seedOverride: customSeed, trials: advTrials, auditAll: auditAll) {
            failures.append(err)
        }

        log("done (failures=\(failures.count))")
        if printDigest {
            print("STORE_PBT_DIGEST \(budgetRes.digest) \(storeRes.digest) \(backupRes.digest)")
            fflush(stdout)
        }

        if !failures.isEmpty {
            let report = "ClipboardStorePropertyTests 发现 \(failures.count) 处不变量违背:\n\n" + failures.joined(separator: "\n\n---\n\n")
            if printDigest {
                fputs(report + "\n", stderr)
                fflush(stderr)
                exit(1)
            }
            expectTrue(false, report)
        }
    }

    // MARK: - Deterministic PRNG, UUID, PNG & Shrinker (bit-identical with C#)

    struct SplitMix64 {
        private var state: UInt64

        init(seed: UInt64) { self.state = seed }

        mutating func nextUInt64() -> UInt64 {
            state &+= 0x9E3779B97F4A7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58476D1CE4E5B9
            z = (z ^ (z >> 27)) &* 0x94D049BB133111EB
            return z ^ (z >> 31)
        }

        mutating func nextInt(_ bound: Int) -> Int {
            precondition(bound > 0)
            return Int(nextUInt64() % UInt64(bound))
        }

        mutating func nextRange(_ minInclusive: Int, _ maxExclusive: Int) -> Int {
            minInclusive + nextInt(maxExclusive - minInclusive)
        }

        mutating func nextBool() -> Bool { (nextUInt64() & 1) == 1 }

        /// 确定性 RFC 4122 v4 UUID，与 Windows 端逐字符一致（大写连字符）。
        mutating func nextUUID() -> UUID {
            let hi = nextUInt64()
            let lo = nextUInt64()
            var bytes = [UInt8](repeating: 0, count: 16)
            for i in 0..<8 { bytes[i] = UInt8((hi >> (56 - i * 8)) & 0xFF) }
            for i in 0..<8 { bytes[8 + i] = UInt8((lo >> (56 - i * 8)) & 0xFF) }
            bytes[6] = (bytes[6] & 0x0F) | 0x40
            bytes[8] = (bytes[8] & 0x3F) | 0x80
            return UUID(uuid: (
                bytes[0], bytes[1], bytes[2], bytes[3],
                bytes[4], bytes[5], bytes[6], bytes[7],
                bytes[8], bytes[9], bytes[10], bytes[11],
                bytes[12], bytes[13], bytes[14], bytes[15]
            ))
        }
    }

    private struct Fnv1a64 {
        private(set) var value: UInt64 = 14695981039346656037

        mutating func mix(_ v: Int) {
            value ^= UInt64(bitPattern: Int64(v))
            value &*= 1099511628211
        }

        mutating func mix(_ v: Int64) {
            value ^= UInt64(bitPattern: v)
            value &*= 1099511628211
        }

        mutating func mix(_ v: UInt64) {
            value ^= v
            value &*= 1099511628211
        }

        mutating func mix(_ s: String) {
            mix(s.utf8.count)
            for b in s.utf8 {
                value ^= UInt64(b)
                value &*= 1099511628211
            }
        }

        mutating func mixOptional(_ s: String?) {
            if let s {
                mix(1)
                mix(s)
            } else {
                mix(0)
            }
        }

        var hex: String { String(format: "%016llx", value) }
    }

    private static func shrink<T>(
        _ items: [T],
        initialFailure: String,
        minLength: Int = 1,
        maxAttempts: Int = 80,
        stillFails: ([T]) -> String?
    ) -> ([T], String) {
        var current = items
        var lastFailure = initialFailure
        var chunkSize = max(1, current.count / 2)
        var attempts = 0

        while chunkSize >= 1 && current.count > minLength && attempts < maxAttempts {
            var improved = false
            var i = 0
            while i < current.count && current.count > minLength && attempts < maxAttempts {
                let end = min(current.count, i + chunkSize)
                if current.count - (end - i) >= minLength {
                    var candidate = current
                    candidate.removeSubrange(i..<end)
                    attempts += 1
                    if let failure = stillFails(candidate) {
                        current = candidate
                        lastFailure = failure
                        improved = true
                        continue
                    }
                }
                i += chunkSize
            }
            if !improved {
                if chunkSize == 1 { break }
                chunkSize = max(1, chunkSize / 2)
            }
        }
        return (current, lastFailure)
    }

    /// 构造标准合法 2x2 RGBA PNG（无压缩 DEFLATE 块 + 合法 CRC32 + Adler32），
    /// 同时兼容 macOS CGImageSource 与 Windows PngInfo，双端逐字节一致。
    private static func makeValidPng(seed: Int) -> Data {
        func appendBE32(_ out: inout Data, _ v: UInt32) {
            var be = v.bigEndian
            withUnsafeBytes(of: &be) { out.append(contentsOf: $0) }
        }
        func crc32Bytes(_ data: Data) -> UInt32 {
            data.withUnsafeBytes { raw in
                guard let ptr = raw.bindMemory(to: Bytef.self).baseAddress else { return 0 }
                return UInt32(zlib.crc32(0, ptr, uInt(raw.count)))
            }
        }
        func appendChunk(_ out: inout Data, type: String, payload: Data) {
            appendBE32(&out, UInt32(payload.count))
            var body = Data(type.utf8)
            body.append(payload)
            out.append(body)
            appendBE32(&out, crc32Bytes(body))
        }

        var png = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        var ihdr = Data()
        appendBE32(&ihdr, 2) // width
        appendBE32(&ihdr, 2) // height
        ihdr.append(contentsOf: [8, 6, 0, 0, 0]) // 8-bit RGBA
        appendChunk(&png, type: "IHDR", payload: ihdr)

        let r = UInt8((seed * 53 + 17) & 0xFF)
        let g = UInt8((seed * 97 + 41) & 0xFF)
        let b = UInt8((seed * 131 + 73) & 0xFF)
        var raw = Data()
        // 2 scanlines, each: filter=0 + 2 RGBA pixels = 9 bytes; total 18 bytes
        raw.append(contentsOf: [0, r, g, b, 255, g, b, r, 255])
        raw.append(contentsOf: [0, b, r, g, 255, r ^ 0x5A, g ^ 0x3C, b ^ 0x69, 255])

        var s1: UInt32 = 1
        var s2: UInt32 = 0
        for byte in raw {
            s1 = (s1 + UInt32(byte)) % 65521
            s2 = (s2 + s1) % 65521
        }
        let adler = (s2 << 16) | s1
        let len = UInt16(raw.count)
        let nlen = ~len
        var zlibStream = Data([0x78, 0x01, 0x01]) // zlib header + final stored block
        zlibStream.append(UInt8(len & 0xFF))
        zlibStream.append(UInt8((len >> 8) & 0xFF))
        zlibStream.append(UInt8(nlen & 0xFF))
        zlibStream.append(UInt8((nlen >> 8) & 0xFF))
        zlibStream.append(raw)
        appendBE32(&zlibStream, adler)
        appendChunk(&png, type: "IDAT", payload: zlibStream)

        // 可选填充 tEXt 块，让不同图片体积也有差异便于测字节统计
        let padLen = (seed % 5) * 23
        if padLen > 0 {
            var textChunk = Data("Comment\0".utf8)
            textChunk.append(contentsOf: repeatElement(UInt8(0x41 + (seed % 26)), count: padLen))
            appendChunk(&png, type: "tEXt", payload: textChunk)
        }
        appendChunk(&png, type: "IEND", payload: Data())
        return png
    }

    private static func makeTempDir(_ label: String) throws -> URL {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("PastePlus-store-pbt-\(label)-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    // MARK: - 1. Pure Budget & Cleanup Properties

    private static func runBudgetCleanupProperties(
        seedOverride: UInt64?,
        trials: Int,
        auditAll: Bool
    ) throws -> (failure: String?, digest: String) {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xB070_0001 + $0) }
        var combined = Fnv1a64()
        var auditFailures: [String] = []

        let tempDir = try makeTempDir("budget-files")
        defer { try? FileManager.default.removeItem(at: tempDir) }

        // 预先准备 6 个固定大小的测试文件，与 Windows 端 CleanupPlanner 使用完全一致的字节数。
        let fileSizes = [60, 120, 180, 240, 300, 360]
        var fileURLs: [URL] = []
        for (i, size) in fileSizes.enumerated() {
            let url = tempDir.appendingPathComponent("img_\(i).png")
            try Data(repeating: UInt8(i + 1), count: size).write(to: url)
            fileURLs.append(url)
        }

        let baseNow = floor(Date().timeIntervalSince1970)
        for seed in seeds {
            var rng = SplitMix64(seed: seed)
            let count = rng.nextRange(1, 24)
            let retentionDays = [0, 7, 30][rng.nextInt(3)]
            let maxCount = rng.nextRange(1, 14)
            let maxTextBytes = Int64(rng.nextRange(40, 420))
            let maxImageBytes = Int64(rng.nextRange(100, 700))
            let limits = ClipboardHistoryLimits(
                retentionDays: retentionDays,
                maximumRecordCount: maxCount,
                maximumTextItemBytes: 1024,
                maximumTotalTextBytes: maxTextBytes,
                maximumImageBytes: 1024,
                maximumImagePixels: 1_000_000,
                maximumImageDiskBytes: maxImageBytes
            )

            var records: [ClipboardRecord] = []
            for idx in 0..<count {
                let id = rng.nextUUID()
                let isFav = rng.nextInt(4) == 0
                // 刻意避开 cutoff 边界 ±1 天，确保真实系统时钟与确定性模型完全一致
                let ageDays: Double = switch rng.nextInt(5) {
                case 0: Double(rng.nextRange(35, 90))
                case 1: Double(rng.nextRange(10, 25))
                default: Double(rng.nextRange(0, 5)) + Double(rng.nextInt(600)) / 86_400.0
                }
                let createdAt = Date(timeIntervalSince1970: baseNow - ageDays * 86_400.0 - Double(idx))
                let isImg = rng.nextInt(3) == 0
                if isImg {
                    let fileIdx = rng.nextInt(fileURLs.count)
                    records.append(ClipboardRecord(
                        id: id,
                        kind: .image,
                        preview: "img_\(fileIdx)",
                        imagePath: fileURLs[fileIdx].path,
                        contentHash: "hash-img-\(idx)-\(fileIdx)",
                        createdAt: createdAt,
                        favoritedAt: isFav ? createdAt : nil
                    ))
                } else {
                    let textLen = rng.nextRange(10, 95)
                    let text = String(repeating: "a", count: textLen)
                    records.append(ClipboardRecord(
                        id: id,
                        kind: .text,
                        preview: text,
                        text: text,
                        contentHash: "hash-txt-\(idx)",
                        createdAt: createdAt,
                        favoritedAt: isFav ? createdAt : nil
                    ))
                }
            }

            let preview = ClipboardHistoryBudget.cleanupPreview(records: records, limits: limits)
            var working = records
            let removed = ClipboardHistoryBudget.trim(&working, limits: limits)

            // 混合摘要用于双端差分校验
            combined.mix(removed.count)
            combined.mix(preview.textBytes)
            combined.mix(preview.imageBytes)
            for r in removed { combined.mix(r.id.uuidString) }

            func report(_ msg: String) -> String {
                "[BudgetCleanup PBT] seed=\(seed) limits(ret=\(retentionDays),cnt=\(maxCount),txt=\(maxTextBytes),img=\(maxImageBytes)):\n\(msg)"
            }

            var err: String?
            // 不变量 1：preview 与实际 trim 结果完全一致
            if preview.recordCount != removed.count {
                err = report("preview.recordCount(\(preview.recordCount)) != removed.count(\(removed.count))")
            }
            let actualRemovedText = removed.reduce(Int64(0)) { $0 + Int64($1.text?.utf8.count ?? 0) }
            if err == nil && preview.textBytes != actualRemovedText {
                err = report("preview.textBytes(\(preview.textBytes)) != actual(\(actualRemovedText))")
            }
            // 不变量 2：收藏记录绝不被淘汰
            if err == nil && removed.contains(where: \.isFavorite) {
                err = report("收藏记录被预算清理误删")
            }
            let origFavIDs = Set(records.filter(\.isFavorite).map(\.id))
            let keptFavIDs = Set(working.filter(\.isFavorite).map(\.id))
            if err == nil && origFavIDs != keptFavIDs {
                err = report("清理前后收藏集合发生变化")
            }
            // 不变量 3：清理后普通记录满足全部预算上限
            let keptNonFav = working.filter { !$0.isFavorite }
            if err == nil && keptNonFav.count > maxCount {
                err = report("清理后普通记录数(\(keptNonFav.count)) > maxCount(\(maxCount))")
            }
            let keptTextBytes = keptNonFav.reduce(Int64(0)) { $0 + Int64($1.text?.utf8.count ?? 0) }
            if err == nil && keptTextBytes > maxTextBytes {
                err = report("清理后普通文本总量(\(keptTextBytes)) > maxTextBytes(\(maxTextBytes))")
            }
            var keptImageByPath: [String: Int64] = [:]
            for r in keptNonFav {
                if let p = r.imagePath {
                    let sz = ClipboardImageStorage.size(at: URL(fileURLWithPath: p))
                    keptImageByPath[p] = max(keptImageByPath[p] ?? 0, sz)
                }
            }
            let keptImgBytes = keptImageByPath.values.reduce(0, +)
            if err == nil && keptImgBytes > maxImageBytes {
                err = report("清理后普通图片总量(\(keptImgBytes)) > maxImageBytes(\(maxImageBytes))")
            }
            if err == nil && retentionDays > 0 {
                let cutoff = baseNow - Double(retentionDays) * 86_400.0 - 60.0
                if keptNonFav.contains(where: { $0.createdAt.timeIntervalSince1970 < cutoff }) {
                    err = report("清理后仍残留超过 retentionDays=\(retentionDays) 的过期普通记录")
                }
            }
            // 不变量 4：共享图片引用安全——preview.imageBytes 必须等于“全部引用（含收藏）均被删除”的唯一图片字节之和
            if err == nil {
                var totalRefs: [String: Int] = [:]
                for r in records { if let p = r.imagePath { totalRefs[p, default: 0] += 1 } }
                var removedRefs: [String: Int] = [:]
                for r in removed { if let p = r.imagePath { removedRefs[p, default: 0] += 1 } }
                let expectedFreedBytes = removedRefs.reduce(Int64(0)) { acc, pair in
                    guard pair.value == totalRefs[pair.key] else { return acc }
                    return acc + ClipboardImageStorage.size(at: URL(fileURLWithPath: pair.key))
                }
                if preview.imageBytes != expectedFreedBytes {
                    err = report("preview.imageBytes(\(preview.imageBytes)) != expectedFreedBytes(\(expectedFreedBytes))")
                }
            }
            // 不变量 5：幂等性——对存活记录再清理一次必须删 0 条
            if err == nil {
                var again = working
                let secondRemoved = ClipboardHistoryBudget.trim(&again, limits: limits)
                if !secondRemoved.isEmpty {
                    err = report("清理不满足幂等性：第二次仍删掉 \(secondRemoved.count) 条")
                }
            }

            if let err {
                if auditAll { auditFailures.append(err); continue }
                return (err, combined.hex)
            }
        }
        if !auditFailures.isEmpty {
            return ("[BudgetCleanup PBT AUDIT] \(auditFailures.count)/\(seeds.count) failed:\n" + auditFailures.prefix(10).joined(separator: "\n"), combined.hex)
        }
        return (nil, combined.hex)
    }

    // MARK: - 2. Reference Model vs Live SQLiteDatabaseStore State Machine

    private enum StoreCommand: CustomStringConvertible {
        case upsertText(slot: Int, ageDays: Int, hasRichText: Bool, toGroupSlot: Int?)
        case upsertLink(slot: Int, toGroupSlot: Int?)
        case upsertImage(slot: Int, withSidecar: Bool, sharedSlot: Int?, toGroupSlot: Int?)
        case upsertToDeletedGroup(slot: Int)
        case setFavorite(pick: Int, isFavorite: Bool)
        case markUsed(pick: Int, preserveOrder: Bool)
        case updateImageOCR(pick: Int, ocrSlot: Int?)
        case deleteSingle(pick: Int)
        case deleteBatch(kind: HistoryQuery.Kind, favoritesOnly: Bool, includingFavorites: Bool)
        case createGroup(nameSlot: Int, color: Int, picks: [Int])
        case updateGroup(groupPick: Int, nameSlot: Int?, color: Int?)
        case setGroupMembership(groupPick: Int, picks: [Int], isMember: Bool)
        case deleteGroup(groupPick: Int)
        case saveTodo(slot: Int, sourcePick: Int?)
        case deleteTodo(pick: Int)
        case saveQR(slot: Int, sourcePick: Int?)
        case deleteQR(pick: Int)
        case updateLimitsAndEnforce(maxCount: Int, retentionDays: Int)
        case reopenDatabase

        var description: String {
            switch self {
            case let .upsertText(s, age, rich, g): "upsertText(slot=\(s),age=\(age)d,rich=\(rich),group=\(String(describing: g)))"
            case let .upsertLink(s, g): "upsertLink(slot=\(s),group=\(String(describing: g)))"
            case let .upsertImage(s, side, sh, g): "upsertImage(slot=\(s),sidecar=\(side),shared=\(String(describing: sh)),group=\(String(describing: g)))"
            case let .upsertToDeletedGroup(s): "upsertToDeletedGroup(slot=\(s))"
            case let .setFavorite(p, fav): "setFavorite(pick=\(p),fav=\(fav))"
            case let .markUsed(p, keep): "markUsed(pick=\(p),preserveOrder=\(keep))"
            case let .updateImageOCR(p, o): "updateImageOCR(pick=\(p),ocr=\(String(describing: o)))"
            case let .deleteSingle(p): "deleteSingle(pick=\(p))"
            case let .deleteBatch(k, fo, inc): "deleteBatch(kind=\(k),favOnly=\(fo),incFav=\(inc))"
            case let .createGroup(n, c, ps): "createGroup(name=\(n),color=\(c),picks=\(ps))"
            case let .updateGroup(gp, n, c): "updateGroup(group=\(gp),name=\(String(describing: n)),color=\(String(describing: c)))"
            case let .setGroupMembership(gp, ps, m): "setGroupMembership(group=\(gp),picks=\(ps),add=\(m))"
            case let .deleteGroup(gp): "deleteGroup(group=\(gp))"
            case let .saveTodo(s, sp): "saveTodo(slot=\(s),src=\(String(describing: sp)))"
            case let .deleteTodo(p): "deleteTodo(pick=\(p))"
            case let .saveQR(s, sp): "saveQR(slot=\(s),src=\(String(describing: sp)))"
            case let .deleteQR(p): "deleteQR(pick=\(p))"
            case let .updateLimitsAndEnforce(mc, rd): "updateLimitsAndEnforce(maxCount=\(mc),ret=\(rd)d)"
            case .reopenDatabase: "reopenDatabase"
            }
        }
    }

    private struct ModelRecord: Equatable {
        var id: UUID
        var kind: ClipboardKind
        var preview: String
        var text: String?
        var urlString: String?
        var imagePath: String?
        var imageBytes: Int64
        var contentHash: String
        var createdAt: Double
        var lastUsedAt: Double?
        var favoritedAt: Double?
        var ocrText: String?
        var ocrIndexedAt: Double?
        var hasRichText: Bool
        var sourceName: String?

        var isFavorite: Bool { favoritedAt != nil }
        var textBytes: Int64 { Int64(text?.utf8.count ?? 0) }
    }

    private struct ModelGroup: Equatable {
        var id: UUID
        var name: String
        var colorIndex: Int
        var createdAt: Double
        var updatedAt: Double
    }

    private struct ModelTodo: Equatable {
        var id: UUID
        var title: String
        var detail: String
        var isCompleted: Bool
        var categoryPath: String
        var priority: TodoPriority
        var sourceRecordID: UUID?
        var createdAt: Double
    }

    private struct ModelQR: Equatable {
        var id: UUID
        var content: String
        var imagePath: String
        var sourceRecordID: UUID?
        var createdAt: Double
    }

    private struct ReferenceModel {
        var records: [UUID: ModelRecord] = [:]
        var groups: [UUID: ModelGroup] = [:]
        /// groupID -> (recordID -> addedAt)
        var groupMembers: [UUID: [UUID: Double]] = [:]
        var todos: [UUID: ModelTodo] = [:]
        var qrCodes: [UUID: ModelQR] = [:]
        var deletedGroupIDs: [UUID] = []
        var limits: ClipboardHistoryLimits

        init(limits: ClipboardHistoryLimits) {
            self.limits = limits
        }

        func isGrouped(_ recordID: UUID) -> Bool {
            groupMembers.values.contains { $0[recordID] != nil }
        }

        func orderedRecords(favoritesOnly: Bool = false) -> [ModelRecord] {
            let list = favoritesOnly ? records.values.filter(\.isFavorite) : Array(records.values)
            return list.sorted { a, b in
                let ta = favoritesOnly ? (a.favoritedAt ?? a.createdAt) : a.createdAt
                let tb = favoritesOnly ? (b.favoritedAt ?? b.createdAt) : b.createdAt
                if ta != tb { return ta > tb }
                return a.id.uuidString > b.id.uuidString
            }
        }

        func orderedGroups() -> [ModelGroup] {
            groups.values.sorted { a, b in
                if a.updatedAt != b.updatedAt { return a.updatedAt > b.updatedAt }
                return a.id.uuidString > b.id.uuidString
            }
        }

        func findByHash(_ hash: String) -> ModelRecord? {
            records.values
                .filter { $0.contentHash == hash }
                .sorted { a, b in
                    if a.createdAt != b.createdAt { return a.createdAt > b.createdAt }
                    return a.id.uuidString > b.id.uuidString
                }
                .first
        }

        mutating func addMembership(recordIDs: [UUID], groupID: UUID, at timestamp: Double) {
            guard var group = groups[groupID] else { return }
            var members = groupMembers[groupID] ?? [:]
            for (offset, rid) in recordIDs.enumerated() {
                guard var rec = records[rid] else { continue }
                if rec.favoritedAt == nil {
                    rec.favoritedAt = timestamp
                    records[rid] = rec
                }
                if members[rid] == nil {
                    members[rid] = timestamp - Double(offset) * 0.000_001
                }
            }
            groupMembers[groupID] = members
            group.updatedAt = max(group.updatedAt, timestamp)
            groups[groupID] = group
        }

        /// 与双端 SQLite cleanupPlan 一致的参考清理计算：保留天数 -> 条数 -> 文本总量 -> 图片磁盘总量。
        func planCleanup(limits: ClipboardHistoryLimits, now: Double) -> (ids: [UUID], freedPaths: Set<String>, textBytes: Int64, imageBytes: Int64) {
            let all = records.values.sorted { a, b in
                if a.createdAt != b.createdAt { return a.createdAt < b.createdAt }
                return a.id.uuidString < b.id.uuidString
            }
            let candidates = all.filter { !$0.isFavorite && !isGrouped($0.id) }
            var removedSet = Set<UUID>()
            var removed: [ModelRecord] = []
            func mark(_ r: ModelRecord) {
                if removedSet.insert(r.id).inserted { removed.append(r) }
            }

            if limits.retentionDays > 0 {
                let cutoff = now - Double(limits.retentionDays) * 86_400.0
                for c in candidates where c.createdAt < cutoff { mark(c) }
            }
            var extra = max(0, candidates.count - removed.count - limits.maximumRecordCount)
            for c in candidates where extra > 0 {
                guard !removedSet.contains(c.id) else { continue }
                mark(c)
                extra -= 1
            }
            var remaining = candidates.filter { !removedSet.contains($0.id) }
            var textUsage = remaining.reduce(Int64(0)) { $0 + $1.textBytes }
            for c in remaining where textUsage > limits.maximumTotalTextBytes {
                guard !removedSet.contains(c.id), c.textBytes > 0 else { continue }
                mark(c)
                textUsage -= c.textBytes
            }
            remaining = candidates.filter { !removedSet.contains($0.id) }
            var imgByPath: [String: Int64] = [:]
            for c in remaining {
                if let p = c.imagePath { imgByPath[p] = max(imgByPath[p] ?? 0, c.imageBytes) }
            }
            var imgUsage = imgByPath.values.reduce(0, +)
            let groupsByPath = Dictionary(grouping: remaining.compactMap { c -> (String, ModelRecord)? in
                guard let p = c.imagePath else { return nil }
                return (p, c)
            }, by: \.0)
                .map { (path: $0.key, list: $0.value.map(\.1).sorted { a, b in
                    a.createdAt != b.createdAt ? a.createdAt < b.createdAt : a.id.uuidString < b.id.uuidString
                }) }
                .sorted { a, b in
                    let l = a.list[0], r = b.list[0]
                    return l.createdAt != r.createdAt ? l.createdAt < r.createdAt : l.id.uuidString < r.id.uuidString
                }
            for g in groupsByPath where imgUsage > limits.maximumImageDiskBytes {
                guard let bytes = imgByPath[g.path], bytes > 0 else { continue }
                for m in g.list where !removedSet.contains(m.id) { mark(m) }
                imgUsage -= bytes
            }

            var totalRefCount: [String: Int] = [:]
            var bytesByPath: [String: Int64] = [:]
            for r in all {
                if let p = r.imagePath {
                    totalRefCount[p, default: 0] += 1
                    bytesByPath[p] = max(bytesByPath[p] ?? 0, r.imageBytes)
                }
            }
            var removedRefCount: [String: Int] = [:]
            for r in removed {
                if let p = r.imagePath { removedRefCount[p, default: 0] += 1 }
            }
            let freed = Set(removedRefCount.compactMap { p, c in c == totalRefCount[p] ? p : nil })
            let freedBytes = freed.reduce(Int64(0)) { $0 + (bytesByPath[$1] ?? 0) }
            let textBytes = removed.reduce(Int64(0)) { $0 + $1.textBytes }
            return (removed.map(\.id), freed, textBytes, freedBytes)
        }

        mutating func applyCleanup(limits: ClipboardHistoryLimits, now: Double) -> (count: Int, textBytes: Int64, imageBytes: Int64) {
            let plan = planCleanup(limits: limits, now: now)
            for id in plan.ids {
                records.removeValue(forKey: id)
                for gid in Array(groupMembers.keys) { groupMembers[gid]?.removeValue(forKey: id) }
            }
            return (plan.ids.count, plan.textBytes, plan.imageBytes)
        }

        func expectedUsage() -> (count: Int, textBytes: Int64, imageBytes: Int64, imageCount: Int) {
            var imgByPath: [String: Int64] = [:]
            var textBytes: Int64 = 0
            var imgCount = 0
            for r in records.values {
                textBytes += r.textBytes
                if r.kind == .image { imgCount += 1 }
                if let p = r.imagePath { imgByPath[p] = max(imgByPath[p] ?? 0, r.imageBytes) }
            }
            return (records.count, textBytes, imgByPath.values.reduce(0, +), imgCount)
        }

        func digest(baseNow: Double) -> UInt64 {
            var h = Fnv1a64()
            let recs = orderedRecords()
            h.mix(recs.count)
            for r in recs {
                h.mix(r.id.uuidString)
                h.mix(r.kind.rawValue)
                h.mix(r.contentHash)
                h.mixOptional(r.text)
                h.mixOptional(r.imagePath)
                h.mix(Int64((r.createdAt - baseNow).rounded()))
                h.mix(r.isFavorite ? 1 : 0)
                h.mixOptional(r.ocrText)
                h.mix(r.hasRichText ? 1 : 0)
            }
            let grps = orderedGroups()
            h.mix(grps.count)
            for g in grps {
                h.mix(g.id.uuidString)
                h.mix(g.name)
                h.mix(g.colorIndex)
                let mems = (groupMembers[g.id] ?? [:]).keys.map(\.uuidString).sorted()
                h.mix(mems.count)
                for m in mems { h.mix(m) }
            }
            let tds = todos.values.sorted { $0.id.uuidString < $1.id.uuidString }
            h.mix(tds.count)
            for t in tds {
                h.mix(t.id.uuidString)
                h.mix(t.title)
                h.mixOptional(t.sourceRecordID?.uuidString)
            }
            let qrs = qrCodes.values.sorted { $0.id.uuidString < $1.id.uuidString }
            h.mix(qrs.count)
            for q in qrs {
                h.mix(q.id.uuidString)
                h.mix(q.content)
                h.mix(q.imagePath)
                h.mixOptional(q.sourceRecordID?.uuidString)
            }
            return h.value
        }
    }

    private static let textPool = [
        "alpha note", "beta snippet", "gamma swift csharp", "delta clipboard",
        "epsilon 中文搜索", "zeta 日本語テスト", "eta emoji 🚀🔥", "theta multi\nline",
        "iota spaces   trim", "kappa duplicate-target"
    ]
    private static let linkPool = [
        "https://akang.store/pasteplus", "https://example.com/docs?v=1",
        "https://github.com/akang-store/pasteplus", "https://swift.org/blog"
    ]
    private static let groupNamePool = ["Work", "Design", "  ", "收藏夹A", "Pinned Snippets", "Refs"]
    private static let ocrPool = ["invoice 2026", "截图文字识别", "   ", "hello ocr world"]

    private static func generateStoreCommands(rng: inout SplitMix64, count: Int) -> [StoreCommand] {
        var cmds: [StoreCommand] = []
        for _ in 0..<count {
            let roll = rng.nextInt(100)
            if roll < 22 {
                let ageDays = rng.nextInt(6) == 0 ? [35, 12][rng.nextInt(2)] : 0
                let toGroup = rng.nextInt(4) == 0 ? rng.nextInt(4) : nil
                cmds.append(.upsertText(slot: rng.nextInt(textPool.count), ageDays: ageDays, hasRichText: rng.nextBool(), toGroupSlot: toGroup))
            } else if roll < 31 {
                let toGroup = rng.nextInt(5) == 0 ? rng.nextInt(4) : nil
                cmds.append(.upsertLink(slot: rng.nextInt(linkPool.count), toGroupSlot: toGroup))
            } else if roll < 46 {
                let slot = rng.nextInt(5)
                let shared: Int? = rng.nextInt(4) == 0 ? rng.nextInt(3) : nil
                let toGroup = rng.nextInt(5) == 0 ? rng.nextInt(4) : nil
                cmds.append(.upsertImage(slot: slot, withSidecar: rng.nextBool(), sharedSlot: shared, toGroupSlot: toGroup))
            } else if roll < 49 {
                cmds.append(.upsertToDeletedGroup(slot: rng.nextInt(textPool.count)))
            } else if roll < 58 {
                cmds.append(.setFavorite(pick: rng.nextInt(12), isFavorite: rng.nextBool()))
            } else if roll < 63 {
                cmds.append(.markUsed(pick: rng.nextInt(12), preserveOrder: rng.nextBool()))
            } else if roll < 67 {
                let ocrSlot: Int? = rng.nextInt(4) == 0 ? nil : rng.nextInt(ocrPool.count)
                cmds.append(.updateImageOCR(pick: rng.nextInt(12), ocrSlot: ocrSlot))
            } else if roll < 73 {
                cmds.append(.deleteSingle(pick: rng.nextInt(12)))
            } else if roll < 78 {
                let kinds: [HistoryQuery.Kind] = [.all, .text, .link, .image, .textAndLink]
                let kind = kinds[rng.nextInt(kinds.count)]
                let favOnly = rng.nextInt(3) == 0
                let incFav = favOnly || rng.nextInt(3) == 0
                cmds.append(.deleteBatch(kind: kind, favoritesOnly: favOnly, includingFavorites: incFav))
            } else if roll < 84 {
                let picks = (0..<rng.nextRange(0, 4)).map { _ in rng.nextInt(12) }
                cmds.append(.createGroup(nameSlot: rng.nextInt(groupNamePool.count), color: rng.nextRange(-2, 10), picks: picks))
            } else if roll < 87 {
                let nameSlot: Int? = rng.nextBool() ? rng.nextInt(groupNamePool.count) : nil
                let color: Int? = rng.nextBool() ? rng.nextRange(-1, 9) : nil
                cmds.append(.updateGroup(groupPick: rng.nextInt(6), nameSlot: nameSlot, color: color))
            } else if roll < 92 {
                let picks = (0..<rng.nextRange(1, 4)).map { _ in rng.nextInt(12) }
                cmds.append(.setGroupMembership(groupPick: rng.nextInt(6), picks: picks, isMember: rng.nextBool()))
            } else if roll < 94 {
                cmds.append(.deleteGroup(groupPick: rng.nextInt(6)))
            } else if roll < 96 {
                let srcPick: Int? = rng.nextBool() ? rng.nextInt(12) : nil
                if rng.nextBool() { cmds.append(.saveTodo(slot: rng.nextInt(4), sourcePick: srcPick)) }
                else { cmds.append(.saveQR(slot: rng.nextInt(4), sourcePick: srcPick)) }
            } else if roll < 97 {
                if rng.nextBool() { cmds.append(.deleteTodo(pick: rng.nextInt(6))) }
                else { cmds.append(.deleteQR(pick: rng.nextInt(6))) }
            } else if roll < 99 {
                let mc = rng.nextRange(2, 10)
                let rd = [0, 7, 30][rng.nextInt(3)]
                cmds.append(.updateLimitsAndEnforce(maxCount: mc, retentionDays: rd))
            } else {
                cmds.append(.reopenDatabase)
            }
        }
        return cmds
    }

    private static func evaluateStoreCommands(
        seed: UInt64,
        commands: [StoreCommand]
    ) -> (failure: String?, digest: UInt64) {
        var idRng = SplitMix64(seed: seed ^ 0x5A5A_1234_5678_9ABC)
        let baseNow = floor(Date().timeIntervalSince1970)
        var stepTime = baseNow - 600.0
        var trace: [String] = []
        let initialLimits = ClipboardHistoryLimits(retentionDays: 30, maximumRecordCount: 6)
        var model = ReferenceModel(limits: initialLimits)

        let root: URL
        do { root = try makeTempDir("model-\(seed)") } catch { return ("无法创建临时目录: \(error)", 0) }
        defer { try? FileManager.default.removeItem(at: root) }

        let imagesDir = root.appendingPathComponent("Images", isDirectory: true)
        let qrsDir = root.appendingPathComponent("QRCodes", isDirectory: true)
        let dbURL = root.appendingPathComponent("database.sqlite3")
        do {
            try FileManager.default.createDirectory(at: imagesDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: qrsDir, withIntermediateDirectories: true)
        } catch {
            return ("初始化目录失败: \(error)", 0)
        }

        var store = SQLiteDatabaseStore(databaseURL: dbURL, imageDirectory: imagesDir, qrCodeDirectory: qrsDir)
        do { try store.open() } catch { return ("打开 SQLite 失败: \(error)", 0) }
        defer { store.close() }

        func fail(_ reason: String) -> (String?, UInt64) {
            ("seed=\(seed)\n\(reason)\nTrace:\n" + trace.joined(separator: "\n"), model.digest(baseNow: baseNow))
        }

        func managedDiskImageFiles() -> Set<String> {
            let names = (try? FileManager.default.contentsOfDirectory(atPath: imagesDir.path)) ?? []
            return Set(names.filter { !$0.hasSuffix(".pasteboard") && !$0.contains(".tmp-") })
        }

        func verifyEquivalence(stepLabel: String, checkBudgets: Bool) -> String? {
            do {
                // 1) Usage 精确核对
                let usage = try store.fetchUsage()
                let expUsage = model.expectedUsage()
                if usage.recordCount != expUsage.count || usage.textBytes != expUsage.textBytes
                    || usage.imageBytes != expUsage.imageBytes || usage.imageRecordCount != expUsage.imageCount {
                    return "\(stepLabel): fetchUsage 不一致 actual=(cnt=\(usage.recordCount),txt=\(usage.textBytes),img=\(usage.imageBytes),imgCnt=\(usage.imageRecordCount)) expected=(cnt=\(expUsage.count),txt=\(expUsage.textBytes),img=\(expUsage.imageBytes),imgCnt=\(expUsage.imageCount))"
                }

                // 2) 全量分页遍历（limit=3 压测 cursor 分页）+ 精确顺序/字段一致性
                func fetchAllPaged(kind: HistoryQuery.Kind, favoritesOnly: Bool, excludingFolderMembers: Bool) throws -> (records: [ClipboardRecord], totalCount: Int) {
                    var collected: [ClipboardRecord] = []
                    var seenIDs = Set<UUID>()
                    var cursor: HistoryCursor? = nil
                    var reportedTotal = 0
                    var pages = 0
                    while true {
                        pages += 1
                        if pages > 200 { throw SQLiteDatabaseError.invalidRow("分页死循环") }
                        let page = try store.fetchHistoryPage(HistoryQuery(
                            query: "",
                            kind: kind,
                            favoritesOnly: favoritesOnly,
                            excludingFolderMembers: excludingFolderMembers,
                            offset: 0,
                            limit: 3,
                            cursor: cursor
                        ))
                        if pages == 1 { reportedTotal = page.totalCount }
                        else if page.totalCount != reportedTotal {
                            throw SQLiteDatabaseError.invalidRow("分页期间 totalCount 漂移 \(reportedTotal) -> \(page.totalCount)")
                        }
                        for r in page.records {
                            if !seenIDs.insert(r.id).inserted {
                                throw SQLiteDatabaseError.invalidRow("分页出现重复记录 id=\(r.id)")
                            }
                            collected.append(r)
                        }
                        if !page.hasMore { break }
                        guard let next = page.nextCursor else {
                            throw SQLiteDatabaseError.invalidRow("hasMore=true 但 nextCursor=nil")
                        }
                        cursor = next
                    }
                    return (collected, reportedTotal)
                }

                let (actualAll, totalAll) = try fetchAllPaged(kind: .all, favoritesOnly: false, excludingFolderMembers: false)
                let expectedAll = model.orderedRecords(favoritesOnly: false)
                if totalAll != expectedAll.count || actualAll.count != expectedAll.count {
                    return "\(stepLabel): 总记录数不一致 actual=\(actualAll.count)(total=\(totalAll)) expected=\(expectedAll.count)"
                }
                for (a, e) in zip(actualAll, expectedAll) {
                    if a.id != e.id || a.kind != e.kind || a.contentHash != e.contentHash || a.text != e.text
                        || a.urlString != e.urlString || a.imagePath != e.imagePath
                        || a.isFavorite != e.isFavorite || a.ocrText != e.ocrText || a.hasRichText != e.hasRichText {
                        return "\(stepLabel): 记录不一致 id=\(a.id) vs \(e.id) hash=\(a.contentHash) vs \(e.contentHash) fav=\(a.isFavorite) vs \(e.isFavorite) img=\(String(describing: a.imagePath)) vs \(String(describing: e.imagePath)) ocr=\(String(describing: a.ocrText)) vs \(String(describing: e.ocrText))"
                    }
                }

                // 3) 收藏视图 + 排除收藏夹成员视图核对
                let (actualFavs, totalFavs) = try fetchAllPaged(kind: .all, favoritesOnly: true, excludingFolderMembers: false)
                let expectedFavs = model.orderedRecords(favoritesOnly: true)
                if totalFavs != expectedFavs.count || actualFavs.map(\.id) != expectedFavs.map(\.id) {
                    return "\(stepLabel): 收藏分页不一致 actual=\(actualFavs.map(\.id)) expected=\(expectedFavs.map(\.id))"
                }
                let (actualUngrouped, totalUngrouped) = try fetchAllPaged(kind: .all, favoritesOnly: false, excludingFolderMembers: true)
                let expectedUngrouped = expectedAll.filter { !model.isGrouped($0.id) }
                if totalUngrouped != expectedUngrouped.count || actualUngrouped.map(\.id) != expectedUngrouped.map(\.id) {
                    return "\(stepLabel): excludingFolderMembers 分页不一致"
                }

                // 4) 分组摘要与成员索引核对 + 「入分组必已收藏」不变量 + 零孤儿成员
                let actualGroups = try store.fetchGroups()
                let expectedGroups = model.orderedGroups()
                if actualGroups.map(\.group.id) != expectedGroups.map(\.id) {
                    return "\(stepLabel): 分组列表顺序或集合不一致 actual=\(actualGroups.map(\.group.id)) expected=\(expectedGroups.map(\.id))"
                }
                for (ag, eg) in zip(actualGroups, expectedGroups) {
                    let expMembers = model.groupMembers[eg.id] ?? [:]
                    if ag.group.name != eg.name || ag.group.colorIndex != eg.colorIndex || ag.memberCount != expMembers.count {
                        return "\(stepLabel): 分组 \(eg.id) 属性不一致 actual=(name=\(ag.group.name),color=\(ag.group.colorIndex),cnt=\(ag.memberCount)) expected=(name=\(eg.name),color=\(eg.colorIndex),cnt=\(expMembers.count))"
                    }
                    let members = try store.fetchAllGroupMembers(groupID: eg.id)
                    let expOrdered = expMembers.sorted { a, b in
                        a.value != b.value ? a.value > b.value : a.key.uuidString > b.key.uuidString
                    }.map(\.key)
                    if members.map(\.id) != expOrdered {
                        return "\(stepLabel): 分组 \(eg.id) 成员顺序不一致 actual=\(members.map(\.id)) expected=\(expOrdered)"
                    }
                    for m in members where !m.isFavorite {
                        return "\(stepLabel): 违背「收藏夹成员必已收藏」不变量 record=\(m.id) in group=\(eg.id)"
                    }
                }
                let idx = try store.fetchGroupMembershipIndex()
                for (rid, gids) in idx {
                    guard let rec = model.records[rid] else {
                        return "\(stepLabel): 发现孤儿分组成员 record=\(rid)"
                    }
                    if !rec.isFavorite {
                        return "\(stepLabel): 成员索引中存在未收藏记录 record=\(rid)"
                    }
                    for gid in gids where model.groups[gid] == nil {
                        return "\(stepLabel): 成员索引指向已删除分组 group=\(gid)"
                    }
                }

                // 5) 磁盘图片文件与 SQLite 引用 1:1 核对（零悬空引用 + 零泄漏文件）
                let expectedFiles = Set(model.records.values.compactMap(\.imagePath))
                let actualFiles = managedDiskImageFiles()
                if actualFiles != expectedFiles {
                    return "\(stepLabel): 磁盘图片文件与 SQLite 引用失同步 actual=\(actualFiles.sorted()) expected=\(expectedFiles.sorted())"
                }

                // 6) Todos 与 QRCodes 不受历史删除/清理影响且精确匹配
                let actualTodos = try store.fetchTodos()
                let expectedTodos = model.todos.values.sorted { a, b in
                    a.createdAt != b.createdAt ? a.createdAt > b.createdAt : a.id.uuidString > b.id.uuidString
                }
                if actualTodos.map(\.id) != expectedTodos.map(\.id) {
                    return "\(stepLabel): todos 集合不一致"
                }
                let actualQRs = try store.fetchQRCodes()
                let expectedQRs = model.qrCodes.values.sorted { a, b in
                    a.createdAt != b.createdAt ? a.createdAt > b.createdAt : a.id.uuidString > b.id.uuidString
                }
                if actualQRs.map(\.id) != expectedQRs.map(\.id) {
                    return "\(stepLabel): qr_codes 集合不一致"
                }

                // 7) 预算达标不变量
                if checkBudgets {
                    let nonFavNonGrouped = model.records.values.filter { !$0.isFavorite && !model.isGrouped($0.id) }
                    if nonFavNonGrouped.count > model.limits.maximumRecordCount {
                        return "\(stepLabel): 普通记录数(\(nonFavNonGrouped.count))超过上限(\(model.limits.maximumRecordCount))"
                    }
                    if model.limits.retentionDays > 0 {
                        let cutoff = baseNow - Double(model.limits.retentionDays) * 86_400.0 - 60.0
                        if nonFavNonGrouped.contains(where: { $0.createdAt < cutoff }) {
                            return "\(stepLabel): 仍有超过 retentionDays=\(model.limits.retentionDays) 的普通记录未清理"
                        }
                    }
                }
                return nil
            } catch {
                return "\(stepLabel): 校验过程抛出异常 \(error)"
            }
        }

        for (stepIdx, cmd) in commands.enumerated() {
            stepTime += 1.0
            let now = stepTime
            trace.append("  #\(stepIdx): \(cmd)")
            var shouldCheckBudgets = false

            do {
                switch cmd {
                case let .upsertText(slot, ageDays, hasRichText, toGroupSlot):
                    let text = textPool[slot]
                    let hash = ContentHasher.hash(kind: .text, bytes: Data(text.utf8))
                    let createdAt = ageDays > 0 ? (baseNow - Double(ageDays) * 86_400.0 - Double(stepIdx)) : now
                    let newID = idRng.nextUUID()
                    let groups = model.orderedGroups()
                    let targetGroupID = toGroupSlot.flatMap { groups.isEmpty ? nil : groups[$0 % groups.count].id }

                    let rec = ClipboardRecord(
                        id: newID,
                        kind: .text,
                        preview: String(text.prefix(240)),
                        text: text,
                        contentHash: hash,
                        createdAt: Date(timeIntervalSince1970: createdAt),
                        hasRichText: hasRichText
                    )
                    _ = try store.upsertRecordReturningResult(rec, limits: model.limits, addingToGroup: targetGroupID)

                    // 参考模型更新
                    let existing = model.findByHash(hash)
                    let canonicalID = existing?.id ?? newID
                    let mergedCreated = existing.map { max($0.createdAt, createdAt) } ?? createdAt
                    let merged = ModelRecord(
                        id: canonicalID,
                        kind: .text,
                        preview: String(text.prefix(240)),
                        text: text,
                        urlString: nil,
                        imagePath: existing?.imagePath,
                        imageBytes: existing?.imageBytes ?? 0,
                        contentHash: hash,
                        createdAt: mergedCreated,
                        lastUsedAt: existing?.lastUsedAt,
                        favoritedAt: existing?.favoritedAt,
                        ocrText: existing?.ocrText,
                        ocrIndexedAt: existing?.ocrIndexedAt,
                        hasRichText: hasRichText,
                        sourceName: existing?.sourceName
                    )
                    model.records[canonicalID] = merged
                    if let gid = targetGroupID {
                        model.addMembership(recordIDs: [canonicalID], groupID: gid, at: mergedCreated)
                    }
                    _ = model.applyCleanup(limits: model.limits, now: baseNow)
                    shouldCheckBudgets = true

                case let .upsertLink(slot, toGroupSlot):
                    let url = linkPool[slot]
                    let hash = ContentHasher.hash(kind: .link, bytes: Data(url.utf8))
                    let newID = idRng.nextUUID()
                    let groups = model.orderedGroups()
                    let targetGroupID = toGroupSlot.flatMap { groups.isEmpty ? nil : groups[$0 % groups.count].id }

                    let rec = ClipboardRecord(
                        id: newID,
                        kind: .link,
                        preview: url,
                        text: url,
                        urlString: url,
                        contentHash: hash,
                        createdAt: Date(timeIntervalSince1970: now)
                    )
                    _ = try store.upsertRecordReturningResult(rec, limits: model.limits, addingToGroup: targetGroupID)

                    let existing = model.findByHash(hash)
                    let canonicalID = existing?.id ?? newID
                    let mergedCreated = existing.map { max($0.createdAt, now) } ?? now
                    model.records[canonicalID] = ModelRecord(
                        id: canonicalID,
                        kind: .link,
                        preview: url,
                        text: url,
                        urlString: url,
                        imagePath: existing?.imagePath,
                        imageBytes: existing?.imageBytes ?? 0,
                        contentHash: hash,
                        createdAt: mergedCreated,
                        lastUsedAt: existing?.lastUsedAt,
                        favoritedAt: existing?.favoritedAt,
                        ocrText: existing?.ocrText,
                        ocrIndexedAt: existing?.ocrIndexedAt,
                        hasRichText: false,
                        sourceName: existing?.sourceName
                    )
                    if let gid = targetGroupID {
                        model.addMembership(recordIDs: [canonicalID], groupID: gid, at: mergedCreated)
                    }
                    _ = model.applyCleanup(limits: model.limits, now: baseNow)
                    shouldCheckBudgets = true

                case let .upsertImage(slot, withSidecar, sharedSlot, toGroupSlot):
                    let fileSeed = sharedSlot ?? slot
                    let png = makeValidPng(seed: fileSeed + 10)
                    let sidecar: Data? = withSidecar ? Data("pb-\(fileSeed)-\(slot)".utf8) : nil
                    let fileHash = ContentHasher.hash(kind: .image, bytes: png)
                    let fileName = "\(fileHash)\(withSidecar ? ".source" : "").png"
                    let hash = sharedSlot != nil
                        ? ContentHasher.hash(kind: .image, bytes: Data("shared-\(slot)-file-\(fileSeed)-\(withSidecar)".utf8)) + ".png"
                        : fileName
                    let imgURL = imagesDir.appendingPathComponent(fileName)
                    if !FileManager.default.fileExists(atPath: imgURL.path) {
                        try png.write(to: imgURL)
                    }
                    if let sidecar {
                        let scURL = ClipboardImageStorage.pasteboardURL(for: imgURL)
                        if !FileManager.default.fileExists(atPath: scURL.path) {
                            try sidecar.write(to: scURL)
                        }
                    }
                    let diskBytes = ClipboardImageStorage.size(at: imgURL)
                    let newID = idRng.nextUUID()
                    let groups = model.orderedGroups()
                    let targetGroupID = toGroupSlot.flatMap { groups.isEmpty ? nil : groups[$0 % groups.count].id }

                    let rec = ClipboardRecord(
                        id: newID,
                        kind: .image,
                        preview: "Image \(slot)",
                        imagePath: fileName,
                        contentHash: hash,
                        createdAt: Date(timeIntervalSince1970: now)
                    )
                    let res = try store.upsertRecordReturningResult(rec, limits: model.limits, addingToGroup: targetGroupID)
                    // 如果新图在同一事务内就被淘汰且没有任何记录引用，确认磁盘已清理
                    let existing = model.findByHash(hash)
                    let canonicalID = existing?.id ?? newID
                    let mergedCreated = existing.map { max($0.createdAt, now) } ?? now
                    model.records[canonicalID] = ModelRecord(
                        id: canonicalID,
                        kind: .image,
                        preview: "Image \(slot)",
                        text: nil,
                        urlString: nil,
                        imagePath: fileName,
                        imageBytes: diskBytes,
                        contentHash: hash,
                        createdAt: mergedCreated,
                        lastUsedAt: existing?.lastUsedAt,
                        favoritedAt: existing?.favoritedAt,
                        ocrText: existing?.ocrText,
                        ocrIndexedAt: existing?.ocrIndexedAt,
                        hasRichText: false,
                        sourceName: existing?.sourceName
                    )
                    if let gid = targetGroupID {
                        model.addMembership(recordIDs: [canonicalID], groupID: gid, at: mergedCreated)
                    }
                    let expectedCleanup = model.applyCleanup(limits: model.limits, now: baseNow)
                    if res.cleanup.recordCount != expectedCleanup.count {
                        return fail("步 #\(stepIdx): upsertImage 返回清理条数(\(res.cleanup.recordCount)) != 模型预期(\(expectedCleanup.count))")
                    }
                    shouldCheckBudgets = true

                case let .upsertToDeletedGroup(slot):
                    guard let staleGroupID = model.deletedGroupIDs.last else { continue }
                    let text = textPool[slot]
                    let hash = ContentHasher.hash(kind: .text, bytes: Data(text.utf8))
                    let newID = idRng.nextUUID()
                    let rec = ClipboardRecord(
                        id: newID,
                        kind: .text,
                        preview: String(text.prefix(240)),
                        text: text,
                        contentHash: hash,
                        createdAt: Date(timeIntervalSince1970: now)
                    )
                    // 收集模式指向已删除收藏夹时，记录必须正常入库而不能因外键约束崩掉！
                    _ = try store.upsertRecordReturningResult(rec, limits: model.limits, addingToGroup: staleGroupID)
                    let existing = model.findByHash(hash)
                    let canonicalID = existing?.id ?? newID
                    let mergedCreated = existing.map { max($0.createdAt, now) } ?? now
                    model.records[canonicalID] = ModelRecord(
                        id: canonicalID,
                        kind: .text,
                        preview: String(text.prefix(240)),
                        text: text,
                        urlString: nil,
                        imagePath: existing?.imagePath,
                        imageBytes: existing?.imageBytes ?? 0,
                        contentHash: hash,
                        createdAt: mergedCreated,
                        lastUsedAt: existing?.lastUsedAt,
                        favoritedAt: existing?.favoritedAt,
                        ocrText: existing?.ocrText,
                        ocrIndexedAt: existing?.ocrIndexedAt,
                        hasRichText: false,
                        sourceName: existing?.sourceName
                    )
                    _ = model.applyCleanup(limits: model.limits, now: baseNow)
                    shouldCheckBudgets = true

                case let .setFavorite(pick, isFavorite):
                    let recs = model.orderedRecords()
                    guard !recs.isEmpty else { continue }
                    var rec = recs[pick % recs.count]
                    let favDate: Date? = isFavorite ? Date(timeIntervalSince1970: now) : nil
                    try store.setFavorite(id: rec.id, date: favDate)
                    rec.favoritedAt = isFavorite ? now : nil
                    model.records[rec.id] = rec
                    if !isFavorite {
                        for gid in Array(model.groupMembers.keys) {
                            model.groupMembers[gid]?.removeValue(forKey: rec.id)
                        }
                        _ = try store.enforceBudgets(limits: model.limits)
                        _ = model.applyCleanup(limits: model.limits, now: baseNow)
                        shouldCheckBudgets = true
                    }

                case let .markUsed(pick, preserveOrder):
                    let recs = model.orderedRecords()
                    guard !recs.isEmpty else { continue }
                    var rec = recs[pick % recs.count]
                    try store.updateLastUsed(id: rec.id, date: Date(timeIntervalSince1970: now), preserveOrder: preserveOrder)
                    rec.lastUsedAt = now
                    if !preserveOrder { rec.createdAt = now }
                    model.records[rec.id] = rec

                case let .updateImageOCR(pick, ocrSlot):
                    let imgRecs = model.orderedRecords().filter { $0.kind == .image }
                    guard !imgRecs.isEmpty else { continue }
                    var rec = imgRecs[pick % imgRecs.count]
                    let rawOCR = ocrSlot.map { ocrPool[$0] }
                    let trimmed = rawOCR?.trimmingCharacters(in: .whitespacesAndNewlines)
                    let storedOCR = (trimmed?.isEmpty == false) ? trimmed : ""
                    try store.updateImageOCRText(id: rec.id, ocrText: rawOCR, indexedAt: Date(timeIntervalSince1970: now))
                    rec.ocrText = storedOCR
                    rec.ocrIndexedAt = now
                    model.records[rec.id] = rec

                case let .deleteSingle(pick):
                    let recs = model.orderedRecords()
                    guard !recs.isEmpty else { continue }
                    let target = recs[pick % recs.count]
                    try store.deleteRecord(id: target.id)
                    model.records.removeValue(forKey: target.id)
                    for gid in Array(model.groupMembers.keys) {
                        model.groupMembers[gid]?.removeValue(forKey: target.id)
                    }
                    if let path = target.imagePath {
                        let stillRefInModel = model.records.values.contains { $0.imagePath == path }
                        let stillRefInStore = try store.isImagePathReferenced(path)
                        if stillRefInModel != stillRefInStore {
                            return fail("步 #\(stepIdx): isImagePathReferenced(\(path)) 返回 \(stillRefInStore) != 模型预期 \(stillRefInModel)")
                        }
                        if !stillRefInStore {
                            try? ClipboardImageStorage.remove(at: imagesDir.appendingPathComponent(path))
                        }
                    }

                case let .deleteBatch(kind, favoritesOnly, includingFavorites):
                    let deletion = HistoryDeletion(kind: kind, favoritesOnly: favoritesOnly, includingFavorites: includingFavorites)
                    let predicted = try store.deletionCount(deletion)
                    let actual = try store.deleteRecords(deletion)
                    if predicted != actual {
                        return fail("步 #\(stepIdx): deletionCount(\(predicted)) != deleteRecords(\(actual))")
                    }
                    let matchingIDs = model.records.values.filter { r in
                        let kindOK: Bool = switch kind {
                        case .all: true
                        case .text: r.kind == .text
                        case .link: r.kind == .link
                        case .image: r.kind == .image
                        case .file: r.kind == .file
                        case .textAndLink: r.kind == .text || r.kind == .link
                        }
                        guard kindOK else { return false }
                        if favoritesOnly { return r.isFavorite }
                        if includingFavorites { return true }
                        return !r.isFavorite && !model.isGrouped(r.id)
                    }.map(\.id)
                    if actual != matchingIDs.count {
                        return fail("步 #\(stepIdx): 批量删除条数(\(actual)) != 模型预期(\(matchingIDs.count))")
                    }
                    for id in matchingIDs {
                        model.records.removeValue(forKey: id)
                        for gid in Array(model.groupMembers.keys) {
                            model.groupMembers[gid]?.removeValue(forKey: id)
                        }
                    }
                    if kind == .all && (favoritesOnly || includingFavorites) {
                        model.deletedGroupIDs.append(contentsOf: model.groups.keys)
                        model.groups.removeAll()
                        model.groupMembers.removeAll()
                    }

                case let .createGroup(nameSlot, color, picks):
                    let rawName = groupNamePool[nameSlot]
                    let name = rawName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? "New Folder" : rawName
                    let gid = idRng.nextUUID()
                    let recs = model.orderedRecords()
                    var memberIDs: [UUID] = []
                    for p in picks {
                        if !recs.isEmpty && p % 5 != 4 {
                            memberIDs.append(recs[p % recs.count].id)
                        } else {
                            // 混入不存在的 UUID 验证跳过语义
                            memberIDs.append(idRng.nextUUID())
                        }
                    }
                    let group = ClipboardGroup(
                        id: gid,
                        name: name,
                        colorIndex: color,
                        createdAt: Date(timeIntervalSince1970: now),
                        updatedAt: Date(timeIntervalSince1970: now)
                    )
                    try store.createGroup(group, recordIDs: memberIDs)
                    model.groups[gid] = ModelGroup(
                        id: gid,
                        name: name,
                        colorIndex: ClipboardGroupPalette.normalized(color),
                        createdAt: now,
                        updatedAt: now
                    )
                    model.groupMembers[gid] = [:]
                    model.addMembership(recordIDs: memberIDs, groupID: gid, at: now)

                case let .updateGroup(groupPick, nameSlot, color):
                    let grps = model.orderedGroups()
                    guard !grps.isEmpty else { continue }
                    var g = grps[groupPick % grps.count]
                    let newName = nameSlot.map { groupNamePool[$0] }
                    try store.updateGroup(id: g.id, name: newName, colorIndex: color, date: Date(timeIntervalSince1970: now))
                    if let n = newName {
                        let trimmed = n.trimmingCharacters(in: .whitespacesAndNewlines)
                        if !trimmed.isEmpty { g.name = trimmed }
                    }
                    if let c = color { g.colorIndex = ClipboardGroupPalette.normalized(c) }
                    g.updatedAt = max(g.updatedAt, now)
                    model.groups[g.id] = g

                case let .setGroupMembership(groupPick, picks, isMember):
                    let grps = model.orderedGroups()
                    let recs = model.orderedRecords()
                    guard !grps.isEmpty && !recs.isEmpty else { continue }
                    let g = grps[groupPick % grps.count]
                    let memberIDs = picks.map { recs[$0 % recs.count].id }
                    try store.setGroupMembership(recordIDs: memberIDs, groupID: g.id, isMember: isMember, date: Date(timeIntervalSince1970: now))
                    if isMember {
                        model.addMembership(recordIDs: memberIDs, groupID: g.id, at: now)
                    } else {
                        for rid in memberIDs { model.groupMembers[g.id]?.removeValue(forKey: rid) }
                    }

                case let .deleteGroup(groupPick):
                    let grps = model.orderedGroups()
                    guard !grps.isEmpty else { continue }
                    let g = grps[groupPick % grps.count]
                    try store.deleteGroup(id: g.id)
                    model.groups.removeValue(forKey: g.id)
                    model.groupMembers.removeValue(forKey: g.id)
                    model.deletedGroupIDs.append(g.id)

                case let .saveTodo(slot, sourcePick):
                    let recs = model.orderedRecords()
                    let srcID = sourcePick.flatMap { recs.isEmpty ? nil : recs[$0 % recs.count].id }
                    let id = idRng.nextUUID()
                    let todo = TodoItem(
                        id: id,
                        title: "Todo \(slot)",
                        detail: "Detail \(slot)",
                        isCompleted: slot % 2 == 1,
                        categoryPath: "Work",
                        priority: .normal,
                        sourceRecordID: srcID,
                        createdAt: Date(timeIntervalSince1970: now)
                    )
                    try store.saveTodo(todo)
                    model.todos[id] = ModelTodo(
                        id: id,
                        title: todo.title,
                        detail: todo.detail,
                        isCompleted: todo.isCompleted,
                        categoryPath: todo.categoryPath,
                        priority: todo.priority,
                        sourceRecordID: srcID,
                        createdAt: now
                    )

                case let .deleteTodo(pick):
                    let tds = model.todos.values.sorted { $0.id.uuidString < $1.id.uuidString }
                    guard !tds.isEmpty else { continue }
                    let t = tds[pick % tds.count]
                    try store.deleteTodo(id: t.id)
                    model.todos.removeValue(forKey: t.id)

                case let .saveQR(slot, sourcePick):
                    let recs = model.orderedRecords()
                    let srcID = sourcePick.flatMap { recs.isEmpty ? nil : recs[$0 % recs.count].id }
                    let id = idRng.nextUUID()
                    let fileName = "qr_\(id.uuidString).png"
                    try makeValidPng(seed: slot + 90).write(to: qrsDir.appendingPathComponent(fileName))
                    let qr = QRCodeRecord(
                        id: id,
                        content: "https://akang.store/qr/\(slot)",
                        imagePath: fileName,
                        sourceRecordID: srcID,
                        createdAt: Date(timeIntervalSince1970: now)
                    )
                    try store.saveQRCode(qr)
                    model.qrCodes[id] = ModelQR(
                        id: id,
                        content: qr.content,
                        imagePath: fileName,
                        sourceRecordID: srcID,
                        createdAt: now
                    )

                case let .deleteQR(pick):
                    let qrs = model.qrCodes.values.sorted { $0.id.uuidString < $1.id.uuidString }
                    guard !qrs.isEmpty else { continue }
                    let q = qrs[pick % qrs.count]
                    try store.deleteQRCode(id: q.id)
                    model.qrCodes.removeValue(forKey: q.id)

                case let .updateLimitsAndEnforce(maxCount, retentionDays):
                    let newLimits = ClipboardHistoryLimits(retentionDays: retentionDays, maximumRecordCount: maxCount)
                    let preview = try store.previewCleanup(for: newLimits)
                    var settings = try store.loadSettings()
                    settings.historyLimits = newLimits
                    let actual = try store.applyHistoryLimits(settings, expectedRevision: preview.revision)
                    if preview.recordCount != actual.recordCount || preview.textBytes != actual.textBytes || preview.imageBytes != actual.imageBytes {
                        return fail("步 #\(stepIdx): previewCleanup(\(preview)) != applyHistoryLimits(\(actual))")
                    }
                    model.limits = newLimits
                    let exp = model.applyCleanup(limits: newLimits, now: baseNow)
                    if actual.recordCount != exp.count || actual.textBytes != exp.textBytes || actual.imageBytes != exp.imageBytes {
                        return fail("步 #\(stepIdx): applyHistoryLimits(cnt=\(actual.recordCount),txt=\(actual.textBytes),img=\(actual.imageBytes)) != 模型预期(cnt=\(exp.count),txt=\(exp.textBytes),img=\(exp.imageBytes))")
                    }
                    shouldCheckBudgets = true

                case .reopenDatabase:
                    store.close()
                    store = SQLiteDatabaseStore(databaseURL: dbURL, imageDirectory: imagesDir, qrCodeDirectory: qrsDir)
                    try store.open()
                    try store.integrityCheck()
                }
            } catch {
                return fail("步 #\(stepIdx) 执行失败: \(error)")
            }

            if let err = verifyEquivalence(stepLabel: "步 #\(stepIdx) (\(cmd))", checkBudgets: shouldCheckBudgets) {
                return fail(err)
            }
        }

        return (nil, model.digest(baseNow: baseNow))
    }

    private static func runStoreReferenceModelProperties(
        seedOverride: UInt64?,
        trials: Int,
        auditAll: Bool
    ) throws -> (failure: String?, digest: String) {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0x5707_0001 + $0) }
        var combined = Fnv1a64()
        var auditFailures: [String] = []

        for seed in seeds {
            var rng = SplitMix64(seed: seed)
            let commands = generateStoreCommands(rng: &rng, count: rng.nextRange(28, 46))
            let eval = evaluateStoreCommands(seed: seed, commands: commands)
            combined.mix(eval.digest)
            if let failure = eval.failure {
                if auditAll {
                    let lines = failure.split(separator: "\n").prefix(2).joined(separator: " | ")
                    auditFailures.append("seed=\(seed): \(lines)")
                    continue
                }
                let (minimal, reason) = shrink(commands, initialFailure: failure, minLength: 1, maxAttempts: 48) { candidate in
                    evaluateStoreCommands(seed: seed, commands: candidate).failure
                }
                return ("[StoreReferenceModel PBT] seed=\(seed) 失败 (从 \(commands.count) 步缩减到 \(minimal.count) 步):\n\(reason)", combined.hex)
            }
        }
        if !auditFailures.isEmpty {
            return ("[StoreReferenceModel PBT AUDIT] \(auditFailures.count)/\(seeds.count) failed:\n" + auditFailures.joined(separator: "\n"), combined.hex)
        }
        return (nil, combined.hex)
    }

    // MARK: - 3. Backup Archive Round-Trip (Replace + Merge + Idempotence + Settings Isolation)

    private struct PopulatedSnapshot {
        let records: [ClipboardRecord]
        let groups: [ClipboardGroupSummary]
        let membersByGroup: [UUID: [UUID]]
        let todos: [TodoItem]
        let qrCodes: [QRCodeRecord]

        func canonicalDigest() -> UInt64 {
            var h = Fnv1a64()
            let recs = records.sorted { $0.id.uuidString < $1.id.uuidString }
            h.mix(recs.count)
            for r in recs {
                h.mix(r.id.uuidString)
                h.mix(r.kind.rawValue)
                h.mix(r.contentHash)
                h.mixOptional(r.text)
                h.mixOptional(r.imagePath)
                h.mix(r.isFavorite ? 1 : 0)
                h.mixOptional(r.ocrText)
                h.mix(r.hasRichText ? 1 : 0)
            }
            let grps = groups.sorted { $0.group.id.uuidString < $1.group.id.uuidString }
            h.mix(grps.count)
            for g in grps {
                h.mix(g.group.id.uuidString)
                h.mix(g.group.name)
                h.mix(g.group.colorIndex)
                let mems = (membersByGroup[g.group.id] ?? []).map(\.uuidString).sorted()
                h.mix(mems.count)
                for m in mems { h.mix(m) }
            }
            let tds = todos.sorted { $0.id.uuidString < $1.id.uuidString }
            h.mix(tds.count)
            for t in tds {
                h.mix(t.id.uuidString)
                h.mix(t.title)
                h.mixOptional(t.sourceRecordID?.uuidString)
            }
            let qrs = qrCodes.sorted { $0.id.uuidString < $1.id.uuidString }
            h.mix(qrs.count)
            for q in qrs {
                h.mix(q.id.uuidString)
                h.mix(q.content)
                h.mix(q.imagePath)
                h.mixOptional(q.sourceRecordID?.uuidString)
            }
            return h.value
        }
    }

    private static func readSnapshot(from store: SQLiteDatabaseStore) throws -> PopulatedSnapshot {
        let records = try store.fetchHistoryPage(HistoryQuery(limit: 5_000)).records
        let groups = try store.fetchGroups()
        var membersByGroup: [UUID: [UUID]] = [:]
        for g in groups {
            membersByGroup[g.group.id] = try store.fetchAllGroupMembers(groupID: g.group.id).map(\.id)
        }
        let todos = try store.fetchTodos()
        let qrs = try store.fetchQRCodes()
        return PopulatedSnapshot(records: records, groups: groups, membersByGroup: membersByGroup, todos: todos, qrCodes: qrs)
    }

    private static func populateRandomStore(
        store: SQLiteDatabaseStore,
        imagesDir: URL,
        qrsDir: URL,
        rng: inout SplitMix64,
        baseTime: Double,
        sharedGroupID: UUID?,
        sharedSourceRecords: [ClipboardRecord]
    ) throws {
        let unlimited = ClipboardHistoryLimits(retentionDays: 0, maximumRecordCount: 100)
        var createdRecordIDs: [UUID] = []
        let itemCount = rng.nextRange(3, 14)

        for i in 0..<itemCount {
            let t = Date(timeIntervalSince1970: baseTime + Double(i) * 5.0)
            let reuseSameRecord = !sharedSourceRecords.isEmpty && rng.nextInt(5) == 0
            let rec: ClipboardRecord
            if reuseSameRecord {
                // 模拟同一份历史记录此前备份后再次合并（同 ID + 同 contentHash，不同时间/收藏/OCR 元数据）
                var base = sharedSourceRecords[rng.nextInt(sharedSourceRecords.count)]
                if let fileName = base.imagePath {
                    let imgURL = imagesDir.appendingPathComponent(fileName)
                    if !FileManager.default.fileExists(atPath: imgURL.path) {
                        try makeValidPng(seed: i + 50).write(to: imgURL)
                    }
                }
                base.createdAt = t
                base.lastUsedAt = rng.nextBool() ? t.addingTimeInterval(Double(rng.nextRange(1, 200))) : nil
                base.favoritedAt = rng.nextInt(3) == 0 ? t : nil
                if base.kind == .image, rng.nextBool() {
                    base.ocrText = ocrPool[rng.nextInt(ocrPool.count)].trimmingCharacters(in: .whitespacesAndNewlines)
                    base.ocrIndexedAt = t
                }
                base.hasRichText = base.hasRichText || rng.nextBool()
                rec = base
            } else {
                let id = rng.nextUUID()
                let kindRoll = rng.nextInt(5)
                if kindRoll == 0 {
                    let imgSlot = rng.nextInt(5)
                    let withSidecar = rng.nextBool()
                    let png = makeValidPng(seed: imgSlot + 30)
                    let hash = ContentHasher.hash(kind: .image, bytes: png)
                    let fileName = "\(hash)\(withSidecar ? ".source" : "").png"
                    let imgURL = imagesDir.appendingPathComponent(fileName)
                    if !FileManager.default.fileExists(atPath: imgURL.path) { try png.write(to: imgURL) }
                    if withSidecar {
                        let scURL = ClipboardImageStorage.pasteboardURL(for: imgURL)
                        if !FileManager.default.fileExists(atPath: scURL.path) {
                            try Data("sidecar-\(imgSlot)".utf8).write(to: scURL)
                        }
                    }
                    rec = ClipboardRecord(
                        id: id,
                        kind: .image,
                        preview: "Img \(imgSlot)",
                        imagePath: fileName,
                        contentHash: fileName,
                        createdAt: t,
                        lastUsedAt: rng.nextBool() ? t.addingTimeInterval(Double(rng.nextRange(1, 200))) : nil,
                        favoritedAt: rng.nextInt(3) == 0 ? t : nil,
                        ocrText: rng.nextBool() ? ocrPool[rng.nextInt(ocrPool.count)].trimmingCharacters(in: .whitespacesAndNewlines) : nil,
                        ocrIndexedAt: rng.nextBool() ? t : nil
                    )
                } else if kindRoll == 1 {
                    let url = linkPool[rng.nextInt(linkPool.count)]
                    rec = ClipboardRecord(
                        id: id,
                        kind: .link,
                        preview: url,
                        text: url,
                        urlString: url,
                        contentHash: ContentHasher.hash(kind: .link, bytes: Data(url.utf8)),
                        createdAt: t,
                        lastUsedAt: rng.nextBool() ? t.addingTimeInterval(Double(rng.nextRange(1, 200))) : nil,
                        favoritedAt: rng.nextInt(3) == 0 ? t : nil
                    )
                } else {
                    let text = textPool[rng.nextInt(textPool.count)]
                    rec = ClipboardRecord(
                        id: id,
                        kind: .text,
                        preview: text,
                        text: text,
                        contentHash: ContentHasher.hash(kind: .text, bytes: Data(text.utf8)),
                        createdAt: t,
                        lastUsedAt: rng.nextBool() ? t.addingTimeInterval(Double(rng.nextRange(1, 200))) : nil,
                        favoritedAt: rng.nextInt(3) == 0 ? t : nil,
                        hasRichText: rng.nextBool()
                    )
                }
            }
            let res = try store.upsertRecordReturningResult(rec, limits: unlimited)
            if !createdRecordIDs.contains(res.record.id) { createdRecordIDs.append(res.record.id) }
        }

        let groupCount = rng.nextRange(0, 3)
        for g in 0..<groupCount {
            let gid = (g == 0 && sharedGroupID != nil && rng.nextBool()) ? sharedGroupID! : rng.nextUUID()
            let members = createdRecordIDs.filter { _ in rng.nextBool() }
            let group = ClipboardGroup(
                id: gid,
                name: "Group \(g)",
                colorIndex: rng.nextInt(6),
                createdAt: Date(timeIntervalSince1970: baseTime + Double(g)),
                updatedAt: Date(timeIntervalSince1970: baseTime + Double(g) + 10)
            )
            try store.createGroup(group, recordIDs: members)
        }

        for t in 0..<rng.nextRange(0, 3) {
            let src = !createdRecordIDs.isEmpty && rng.nextBool() ? createdRecordIDs[rng.nextInt(createdRecordIDs.count)] : nil
            let todo = TodoItem(
                id: rng.nextUUID(),
                title: "BackupTodo \(t)",
                detail: "d\(t)",
                categoryPath: "Work",
                priority: .normal,
                sourceRecordID: src,
                createdAt: Date(timeIntervalSince1970: baseTime + Double(t) * 3)
            )
            try store.saveTodo(todo)
        }

        for q in 0..<rng.nextRange(0, 3) {
            let src = !createdRecordIDs.isEmpty && rng.nextBool() ? createdRecordIDs[rng.nextInt(createdRecordIDs.count)] : nil
            let qid = rng.nextUUID()
            let fileName = "qr_\(qid.uuidString).png"
            try makeValidPng(seed: q + 70).write(to: qrsDir.appendingPathComponent(fileName))
            let qr = QRCodeRecord(
                id: qid,
                content: "https://akang.store/q/\(q)",
                imagePath: fileName,
                sourceRecordID: src,
                createdAt: Date(timeIntervalSince1970: baseTime + Double(q) * 4)
            )
            try store.saveQRCode(qr)
        }
    }

    private static func countSettingsRows(in sqliteURL: URL) throws -> Int {
        var db: OpaquePointer?
        guard sqlite3_open_v2(sqliteURL.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK, let db else {
            throw SQLiteDatabaseError.openFailed("cannot open exported sqlite")
        }
        defer { sqlite3_close(db) }
        var stmt: OpaquePointer?
        guard sqlite3_prepare_v2(db, "SELECT COUNT(*) FROM settings", -1, &stmt, nil) == SQLITE_OK else {
            throw SQLiteDatabaseError.sqlFailed("prepare settings count failed")
        }
        defer { sqlite3_finalize(stmt) }
        guard sqlite3_step(stmt) == SQLITE_ROW else { return 0 }
        return Int(sqlite3_column_int64(stmt, 0))
    }

    private static func runBackupArchiveRoundTripProperties(
        seedOverride: UInt64?,
        trials: Int,
        auditAll: Bool
    ) throws -> (failure: String?, digest: String) {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xBAC0_0001 + $0) }
        var combined = Fnv1a64()
        var auditFailures: [String] = []
        let baseNow = floor(Date().timeIntervalSince1970) - 3_600

        for seed in seeds {
            var rng = SplitMix64(seed: seed)
            let root = try makeTempDir("backup-\(seed)")
            defer { try? FileManager.default.removeItem(at: root) }

            func openEnv(_ name: String) throws -> (store: SQLiteDatabaseStore, images: URL, qrs: URL) {
                let dir = root.appendingPathComponent(name, isDirectory: true)
                let images = dir.appendingPathComponent("Images", isDirectory: true)
                let qrs = dir.appendingPathComponent("QRCodes", isDirectory: true)
                try FileManager.default.createDirectory(at: images, withIntermediateDirectories: true)
                try FileManager.default.createDirectory(at: qrs, withIntermediateDirectories: true)
                let store = SQLiteDatabaseStore(databaseURL: dir.appendingPathComponent("database.sqlite3"), imageDirectory: images, qrCodeDirectory: qrs)
                try store.open()
                return (store, images, qrs)
            }

            let src = try openEnv("src")
            let dstReplace = try openEnv("dst-replace")
            let dstMerge = try openEnv("dst-merge")
            defer {
                src.store.close()
                dstReplace.store.close()
                dstMerge.store.close()
            }

            var srcSettings = AppSettings()
            srcSettings.isMonitoringPaused = true
            srcSettings.historyLimits.maximumRecordCount = 321
            try src.store.saveSettings(srcSettings)

            var dstSettings = AppSettings()
            dstSettings.isMonitoringPaused = false
            dstSettings.keepHistoryOrderAfterPaste = true
            dstSettings.historyLimits.maximumRecordCount = 888
            try dstReplace.store.saveSettings(dstSettings)
            try dstMerge.store.saveSettings(dstSettings)

            let sharedGroupID = rng.nextUUID()
            try populateRandomStore(store: src.store, imagesDir: src.images, qrsDir: src.qrs, rng: &rng, baseTime: baseNow, sharedGroupID: sharedGroupID, sharedSourceRecords: [])
            let srcSnap = try readSnapshot(from: src.store)

            let targetRngSnapshot = rng
            var dstRng1 = targetRngSnapshot
            try populateRandomStore(store: dstReplace.store, imagesDir: dstReplace.images, qrsDir: dstReplace.qrs, rng: &dstRng1, baseTime: baseNow + 300, sharedGroupID: sharedGroupID, sharedSourceRecords: srcSnap.records)
            var dstRng2 = targetRngSnapshot
            try populateRandomStore(store: dstMerge.store, imagesDir: dstMerge.images, qrsDir: dstMerge.qrs, rng: &dstRng2, baseTime: baseNow + 300, sharedGroupID: sharedGroupID, sharedSourceRecords: srcSnap.records)
            rng = dstRng1

            let dstBeforeSnap = try readSnapshot(from: dstMerge.store)

            // 1) 导出 + 预检 + settings 清空验证
            let archiveURL = root.appendingPathComponent("src.ppbackup")
            let exported = try ClipboardBackupArchive.exportBackup(
                from: src.store,
                imagesDirectory: src.images,
                qrCodesDirectory: src.qrs,
                to: archiveURL,
                appVersion: "0.30.0",
                now: Date(timeIntervalSince1970: baseNow + 1000)
            )
            let inspected = try ClipboardBackupArchive.inspect(archiveURL: archiveURL)

            var err: String?
            func fail(_ msg: String) { if err == nil { err = "[BackupArchive PBT] seed=\(seed): \(msg)" } }

            if inspected.manifest != exported.manifest {
                fail("inspect manifest != export manifest")
            }
            if exported.manifest.recordCount != srcSnap.records.count
                || exported.manifest.favoriteCount != srcSnap.records.filter(\.isFavorite).count
                || exported.manifest.groupCount != srcSnap.groups.count
                || exported.manifest.todoCount != srcSnap.todos.count
                || exported.manifest.qrCodeCount != srcSnap.qrCodes.count {
                fail("manifest 计数与源库不一致")
            }

            // 校验归档内 database.sqlite3 的 settings 表为 0 行
            if err == nil {
                let reader = try PKZipReader(url: archiveURL)
                if let dbEntry = reader.entries.first(where: { $0.name == "database.sqlite3" }) {
                    let extDB = root.appendingPathComponent("check.sqlite3")
                    _ = try reader.extractEntryToFile(dbEntry, destinationURL: extDB, maxEntryBytes: 64 * 1024 * 1024, remainingTotalBytes: 64 * 1024 * 1024)
                    if try countSettingsRows(in: extDB) != 0 {
                        fail("导出备份中的 database.sqlite3 泄露了 settings 表")
                    }
                } else {
                    fail("归档缺少 database.sqlite3")
                }
            }

            // 2) Replace 模式导入验证：精确还原源库、生成安全快照、绝不修改本机 settings
            if err == nil {
                let repResult = try ClipboardBackupArchive.importBackup(
                    from: archiveURL,
                    into: dstReplace.store,
                    imagesDirectory: dstReplace.images,
                    qrCodesDirectory: dstReplace.qrs,
                    mode: .replace,
                    now: Date(timeIntervalSince1970: baseNow + 1200)
                )
                let afterReplaceSettings = try dstReplace.store.loadSettings()
                if afterReplaceSettings.isMonitoringPaused != dstSettings.isMonitoringPaused
                    || afterReplaceSettings.keepHistoryOrderAfterPaste != dstSettings.keepHistoryOrderAfterPaste
                    || afterReplaceSettings.historyLimits.maximumRecordCount != dstSettings.historyLimits.maximumRecordCount {
                    fail("replace 模式覆写了本机 settings")
                }
                guard let safetyPath = repResult.safetyBackupPath, FileManager.default.fileExists(atPath: safetyPath) else {
                    fail("replace 模式未生成安全备份文件")
                    continue
                }
                // 验证安全备份确实包含恢复前的目标库记录
                let safetyStore = SQLiteDatabaseStore(databaseURL: URL(fileURLWithPath: safetyPath), imageDirectory: dstReplace.images, qrCodeDirectory: dstReplace.qrs)
                try safetyStore.open()
                let safetySnap = try readSnapshot(from: safetyStore)
                safetyStore.close()
                if safetySnap.canonicalDigest() != dstBeforeSnap.canonicalDigest() {
                    fail("replace 生成的安全备份快照与恢复前目标库不一致")
                }

                let afterReplaceSnap = try readSnapshot(from: dstReplace.store)
                if afterReplaceSnap.canonicalDigest() != srcSnap.canonicalDigest() {
                    fail("replace 恢复后目标库状态与源库不一致")
                }
                for r in afterReplaceSnap.records where r.imagePath != nil {
                    if !FileManager.default.fileExists(atPath: dstReplace.images.appendingPathComponent(r.imagePath!).path) {
                        fail("replace 后缺失图片文件 \(r.imagePath!)")
                    }
                }
                for q in afterReplaceSnap.qrCodes {
                    if !FileManager.default.fileExists(atPath: dstReplace.qrs.appendingPathComponent(q.imagePath).path) {
                        fail("replace 后缺失二维码文件 \(q.imagePath)")
                    }
                }
                combined.mix(afterReplaceSnap.canonicalDigest())
            }

            // 3) Merge 模式导入验证：内容并集不丢数据、无重复 contentHash、settings 隔离、二次导入幂等
            if err == nil {
                _ = try ClipboardBackupArchive.importBackup(
                    from: archiveURL,
                    into: dstMerge.store,
                    imagesDirectory: dstMerge.images,
                    qrCodesDirectory: dstMerge.qrs,
                    mode: .merge,
                    now: Date(timeIntervalSince1970: baseNow + 1300)
                )
                let afterMergeSettings = try dstMerge.store.loadSettings()
                if afterMergeSettings.historyLimits.maximumRecordCount != dstSettings.historyLimits.maximumRecordCount
                    || afterMergeSettings.keepHistoryOrderAfterPaste != dstSettings.keepHistoryOrderAfterPaste {
                    fail("merge 模式覆写了本机 settings")
                }
                let merged1 = try readSnapshot(from: dstMerge.store)
                let expectedHashes = Set(srcSnap.records.map(\.contentHash)).union(dstBeforeSnap.records.map(\.contentHash))
                let actualHashes = Set(merged1.records.map(\.contentHash))
                if actualHashes != expectedHashes {
                    fail("merge 后 contentHash 并集不一致 actual=\(actualHashes.count) expected=\(expectedHashes.count)")
                }
                // 任一方收藏的 contentHash 在合并后必须保持收藏（除非同 ID 不同 hash 特殊碰撞，按 hash 核对）
                let srcFavHashes = Set(srcSnap.records.filter(\.isFavorite).map(\.contentHash))
                let dstFavHashes = Set(dstBeforeSnap.records.filter(\.isFavorite).map(\.contentHash))
                let mustFavHashes = srcFavHashes.union(dstFavHashes)
                for h in mustFavHashes {
                    if !merged1.records.contains(where: { $0.contentHash == h && $0.isFavorite }) {
                        fail("merge 丢失了已收藏记录的收藏态 hash=\(h)")
                    }
                }
                // 合并后所有分组的成员必须全部存在且已收藏
                let recordMap = Dictionary(uniqueKeysWithValues: merged1.records.map { ($0.id, $0) })
                for (gid, memIDs) in merged1.membersByGroup {
                    for rid in memIDs {
                        guard let rec = recordMap[rid], rec.isFavorite else {
                            fail("merge 后分组 \(gid) 包含缺失或未收藏成员 \(rid)")
                            break
                        }
                    }
                }
                // 合并后所有图片和二维码文件都必须在磁盘上存在
                for r in merged1.records where r.imagePath != nil {
                    if !FileManager.default.fileExists(atPath: dstMerge.images.appendingPathComponent(r.imagePath!).path) {
                        fail("merge 后缺失图片文件 \(r.imagePath!)")
                    }
                }
                for q in merged1.qrCodes {
                    if !FileManager.default.fileExists(atPath: dstMerge.qrs.appendingPathComponent(q.imagePath).path) {
                        fail("merge 后缺失二维码文件 \(q.imagePath)")
                    }
                }
                let digestAfterFirst = merged1.canonicalDigest()
                combined.mix(digestAfterFirst)

                // 二次 Merge 幂等性验证
                let second = try ClipboardBackupArchive.importBackup(
                    from: archiveURL,
                    into: dstMerge.store,
                    imagesDirectory: dstMerge.images,
                    qrCodesDirectory: dstMerge.qrs,
                    mode: .merge,
                    now: Date(timeIntervalSince1970: baseNow + 1400)
                )
                let merged2 = try readSnapshot(from: dstMerge.store)
                if second.importedRecordCount != 0 || second.importedGroupCount != 0
                    || second.importedTodoCount != 0 || second.importedQRCodeCount != 0
                    || merged2.canonicalDigest() != digestAfterFirst {
                    fail("二次 merge 不满足幂等性: rec=\(second.importedRecordCount),grp=\(second.importedGroupCount),todo=\(second.importedTodoCount),qr=\(second.importedQRCodeCount)")
                }
            }

            if let err {
                if auditAll { auditFailures.append(err); continue }
                return (err, combined.hex)
            }
        }
        if !auditFailures.isEmpty {
            return ("[BackupArchive PBT AUDIT] \(auditFailures.count)/\(seeds.count) failed:\n" + auditFailures.joined(separator: "\n"), combined.hex)
        }
        return (nil, combined.hex)
    }

    // MARK: - 4. Adversarial / Malformed Backup Archive Rejection

    private static func runBackupArchiveAdversarialProperties(
        seedOverride: UInt64?,
        trials: Int,
        auditAll: Bool
    ) throws -> String? {
        let seeds: [UInt64] = seedOverride.map { [$0] } ?? (0..<trials).map { UInt64(0xBAD0_0001 + $0) }
        var auditFailures: [String] = []
        let root = try makeTempDir("backup-adversarial")
        defer { try? FileManager.default.removeItem(at: root) }

        let imagesDir = root.appendingPathComponent("Images", isDirectory: true)
        let qrsDir = root.appendingPathComponent("QRCodes", isDirectory: true)
        try FileManager.default.createDirectory(at: imagesDir, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: qrsDir, withIntermediateDirectories: true)
        let store = SQLiteDatabaseStore(databaseURL: root.appendingPathComponent("database.sqlite3"), imageDirectory: imagesDir, qrCodeDirectory: qrsDir)
        try store.open()
        defer { store.close() }

        let baseRec = ClipboardRecord(
            kind: .text,
            preview: "sentinel",
            text: "sentinel",
            contentHash: ContentHasher.hash(kind: .text, bytes: Data("sentinel".utf8)),
            createdAt: Date()
        )
        _ = try store.upsertRecord(baseRec, limits: ClipboardHistoryLimits(retentionDays: 0))
        let baselineDigest = try readSnapshot(from: store).canonicalDigest()

        let hostileNames = [
            "../evil.txt",
            "/etc/passwd",
            "images/../escape.png",
            "images/sub/nested.png",
            "images\\win.png",
            "images/..",
            "qrcodes/a/b.png",
            "unknown/payload.bin",
            "images/bad\u{0001}name.png",
            "images/drive:name.png"
        ]

        for seed in seeds {
            var rng = SplitMix64(seed: seed)
            let kind = rng.nextInt(7)
            let archiveURL = root.appendingPathComponent("bad-\(seed).ppbackup")
            var limits = ClipboardBackupArchiveLimits.default

            switch kind {
            case 0:
                // 截断或随机垃圾字节
                let len = rng.nextRange(0, 128)
                var garbage = Data(count: len)
                for i in 0..<len { garbage[i] = UInt8(rng.nextInt(256)) }
                try garbage.write(to: archiveURL)
            case 1:
                // 合法 ZIP 含非法路径穿越或越权目录条目
                let badName = hostileNames[rng.nextInt(hostileNames.count)]
                let writer = try PKZipWriter(url: archiveURL, modificationDate: Date())
                try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: 1, schemaVersion: 2), compress: true)
                try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0corrupt".utf8), compress: false)
                try writer.addEntry(name: badName, data: Data("evil".utf8), compress: false)
                try writer.finish()
            case 2:
                // 缺少 manifest.json 或 database.sqlite3
                let writer = try PKZipWriter(url: archiveURL, modificationDate: Date())
                if rng.nextBool() {
                    try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0".utf8), compress: false)
                } else {
                    try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: 1, schemaVersion: 2), compress: true)
                }
                try writer.finish()
            case 3:
                // 不支持的 formatVersion / schemaVersion
                let badFormat = rng.nextBool() ? rng.nextRange(2, 99) : 1
                let badSchema = badFormat == 1 ? rng.nextRange(4, 99) : 2
                let writer = try PKZipWriter(url: archiveURL, modificationDate: Date())
                try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: badFormat, schemaVersion: badSchema), compress: true)
                try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0".utf8), compress: false)
                try writer.finish()
            case 4:
                // 重复条目
                let writer = try PKZipWriter(url: archiveURL, modificationDate: Date())
                try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: 1, schemaVersion: 2), compress: true)
                try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: 1, schemaVersion: 2), compress: true)
                try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0".utf8), compress: false)
                try writer.finish()
            case 5:
                // 超出 maxEntryBytes / maxTotalBytes 限制
                limits = ClipboardBackupArchiveLimits(maxEntries: 10, maxEntryBytes: 64, maxTotalBytes: 128)
                let writer = try PKZipWriter(url: archiveURL, modificationDate: Date())
                try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: 1, schemaVersion: 2), compress: true)
                try writer.addEntry(name: "database.sqlite3", data: Data(repeating: 0x42, count: 256), compress: true)
                try writer.finish()
            default:
                // 合法 manifest + 损坏的 SQLite 数据库内容 + 附带图片，验证导入失败时不会残留已拷贝图片
                let writer = try PKZipWriter(url: archiveURL, modificationDate: Date())
                try writer.addEntry(name: "manifest.json", data: validManifestJSON(formatVersion: 1, schemaVersion: 2), compress: true)
                try writer.addEntry(name: "database.sqlite3", data: Data("SQLite format 3\0not-a-real-db-payload".utf8), compress: false)
                try writer.addEntry(name: "images/leaked-\(seed).png", data: makeValidPng(seed: Int(seed % 100)), compress: false)
                try writer.finish()
            }

            var rejected = false
            do {
                _ = try ClipboardBackupArchive.importBackup(
                    from: archiveURL,
                    into: store,
                    imagesDirectory: imagesDir,
                    qrCodesDirectory: qrsDir,
                    mode: rng.nextBool() ? .merge : .replace,
                    limits: limits
                )
            } catch {
                rejected = true
            }

            var err: String?
            if !rejected {
                err = "[BackupAdversarial PBT] seed=\(seed) kind=\(kind): 畸形/恶意归档竟然被成功导入"
            } else if try readSnapshot(from: store).canonicalDigest() != baselineDigest {
                err = "[BackupAdversarial PBT] seed=\(seed) kind=\(kind): 拒绝恶意归档后破坏了目标数据库状态"
            } else {
                let leakedImgs = (try? FileManager.default.contentsOfDirectory(atPath: imagesDir.path)) ?? []
                let leakedQRs = (try? FileManager.default.contentsOfDirectory(atPath: qrsDir.path)) ?? []
                if !leakedImgs.isEmpty || !leakedQRs.isEmpty {
                    err = "[BackupAdversarial PBT] seed=\(seed) kind=\(kind): 导入失败后在磁盘残留未回滚文件 imgs=\(leakedImgs) qrs=\(leakedQRs)"
                }
            }
            try? FileManager.default.removeItem(at: archiveURL)
            if let err {
                if auditAll { auditFailures.append(err); continue }
                return err
            }
        }
        if !auditFailures.isEmpty {
            return "[BackupAdversarial PBT AUDIT] \(auditFailures.count)/\(seeds.count) failed:\n" + auditFailures.joined(separator: "\n")
        }
        return nil
    }

    private static func validManifestJSON(formatVersion: Int, schemaVersion: Int) -> Data {
        let json = """
        {
          "appVersion": "0.30.0",
          "createdAt": "2026-12-29T00:00:00Z",
          "favoriteCount": 0,
          "formatVersion": \(formatVersion),
          "groupCount": 0,
          "imageFileCount": 0,
          "platform": "macos",
          "qrCodeCount": 0,
          "qrCodeFileCount": 0,
          "recordCount": 0,
          "schemaVersion": \(schemaVersion),
          "todoCount": 0
        }
        """
        return Data(json.utf8)
    }
}
