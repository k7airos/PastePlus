import Foundation

/// 等着其他设备来取的内容。
package enum SyncBlobSource: Sendable {
    case data(Data)
    case files(SyncFileManifest)

    func read(_ range: Range<Int64>) throws -> Data {
        switch self {
        case let .data(data): Data(data[Int(range.lowerBound)..<Int(range.upperBound)])
        case let .files(manifest): try manifest.read(range)
        }
    }

    var staysInMemory: Bool { if case .data = self { true } else { false } }
}

/// 本机最近发出的几次复制，留着给其他设备来取。
package struct SyncOutgoingStore {
    package struct Entry {
        package let event: SyncClipEvent
        let body: Data
        let sentAt: TimeInterval
        let blobs: [(reference: SyncBlobReference, source: SyncBlobSource)]
        /// 还没有取完的设备。
        var takers: Set<String>
        /// 上一次用到它的时间。
        var usedAt: TimeInterval

        package init(
            event: SyncClipEvent, body: Data, sentAt: TimeInterval,
            blobs: [(reference: SyncBlobReference, source: SyncBlobSource)], takers: Set<String>
        ) {
            (self.event, self.body, self.sentAt, self.blobs, self.takers) = (event, body, sentAt, blobs, takers)
            usedAt = sentAt
        }

        /// 停在半路的话，过一天还能接着传。
        var isResumable: Bool { blobs.count == 1 && bytesInMemory == 0 }

        /// 占着内存的字节数。文件只记了路径，不占。
        var bytesInMemory: Int64 { blobs.reduce(0) { $0 + ($1.source.staysInMemory ? $1.reference.size : 0) } }
    }

    /// 发过的一份复制。只记编号，要补发时再从历史里读。
    private struct Sent {
        let id: SyncTimestamp
        let at: TimeInterval
        let size: Int64
    }

    private static let memoryLimit: Int64 = 64 << 20
    static let missedLimit = 50

    package private(set) var entries: [Entry] = []
    private var sent: [Sent] = []
    /// 从历史里重新读出来、正在补发的那一份。一次只有一份，免得几十张截图一起占着内存。
    var recalled: Entry?

    package init() {}

    /// 慢线路上，一个视频传完之前用户可能又复制了几十次，不能只看新旧。
    package mutating func add(_ entry: Entry) {
        entries.append(entry)
        sent = (sent + [.init(id: entry.event.id, at: entry.sentAt, size: entry.blobs.reduce(0) { $0 + $1.reference.size })]).suffix(Self.missedLimit)
        var (small, files, memory) = (0, 0, Int64(0))
        let kept = entries.reversed().enumerated().filter { index, entry in
            if entry.blobs.isEmpty {
                small += 1
                return small <= 8
            }
            let bytes = entry.bytesInMemory
            guard bytes > 0 else {
                files += 1
                return files <= 32
            }
            memory += bytes
            return index == 0 || memory <= Self.memoryLimit
        }
        entries = kept.reversed().map(\.element)
    }

    /// 占内存的内容，所有设备都取完一分钟后放掉；有设备一直不来取，最多留 10 分钟。
    package mutating func expire(now: TimeInterval) {
        let latest = entries.last?.event.id
        entries.removeAll { entry in
            let lifetime = if entry.bytesInMemory == 0 { SyncEngine.contentLifetime }
            else if entry.takers.isEmpty, entry.event.id != latest { 60.0 }
            else { SyncEngine.catchUpWindow }
            return now - entry.usedAt > lifetime
        }
        sent.removeAll { now - $0.at > SyncEngine.contentLifetime }
    }

    func entry(_ id: SyncTimestamp) -> Entry? { entries.last { $0.event.id == id } }

    mutating func resent(_ id: SyncTimestamp, to device: String, now: TimeInterval) {
        guard let index = entries.lastIndex(where: { $0.event.id == id }) else { return }
        entries[index].takers.insert(device)
        entries[index].usedAt = now
    }

    /// 有设备取走了一块。它没取完的其他几份多半在排队，一起留着。
    /// - Returns: 如果这是最后一块，返回取完的那份内容的指纹。
    package mutating func served(_ blob: SyncBlobReference, _ index: Int, to device: String, now: TimeInterval) -> String? {
        var completed: String?
        if recalled?.takers.contains(device) == true {
            recalled?.usedAt = now
            if index + 1 == blob.chunkCount, recalled?.blobs.last?.reference.id == blob.id { recalled?.takers = [] }
        }
        for position in entries.indices where entries[position].takers.contains(device) {
            entries[position].usedAt = now
            if index + 1 == blob.chunkCount, entries[position].blobs.last?.reference.id == blob.id {
                entries[position].takers.remove(device)
                completed = entries[position].event.fingerprint
            }
        }
        return completed
    }

    func blob(_ id: String) -> (reference: SyncBlobReference, source: SyncBlobSource)? {
        entries.lazy.flatMap(\.blobs).first { $0.reference.id == id } ?? recalled?.blobs.first { $0.reference.id == id }
    }

    func hasSent(_ id: SyncTimestamp) -> Bool { sent.contains { $0.id == id } }

    /// 告诉刚连上的设备最近复制过什么。
    var missed: [SyncInfo.Missed] {
        sent.reversed().map { .init(id: $0.id, age: Int64((SyncClock.now - $0.at) * 1000), size: $0.size > 0 ? $0.size : nil) }
    }

    /// 只有仍是当前共享内容时，才告诉刚连上的设备。
    func latestInfo(_ policy: SyncRelayPolicy) -> SyncInfo.Latest? {
        guard let last = entries.last, policy.isCurrent(last.event.id) else { return nil }
        let age = SyncClock.now - last.sentAt
        return age <= SyncEngine.catchUpWindow ? .init(id: last.event.id, age: Int64(age * 1000)) : nil
    }
}
