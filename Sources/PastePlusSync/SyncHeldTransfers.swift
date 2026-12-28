import Foundation

/// 今天的流量用完了，文件停在半路：对方不用再留着原来那次运行，两边各在磁盘上记一份，重开应用也能接着传。
///
/// 只有文件能这样等。截图和文字在发送方的内存里，不为它们占一天内存。
package struct SyncHeldTransfer: Codable, Sendable {
    package let event: SyncClipEvent
    let body: Data
    /// 另一头的设备。
    let device: String
    /// 上一次有进展的时间。
    var touchedAt: Int64
    /// 接收方：临时文件夹的名字，和已经写好的字节数。
    var folder: String?
    var received: Int64?
    var directs: [SyncTimestamp]?
    var isRequested: Bool?
    /// 发送方：原文件在哪里，与清单一一对应。
    var paths: [String]?

    fileprivate var name: String { "\(paths == nil ? "in" : "out")-\(event.id)-\(device).json" }
}

/// 停在半路的内容记在哪里。里面有文件路径和这份内容的钥匙，只有本人能读。
package struct SyncHeldStore: Sendable {
    /// 最多等三天。
    package static let lifetime: Int64 = 3 * 24 * 3600 * 1000

    private let directory: URL

    package init(in directory: URL) { self.directory = directory.appendingPathComponent("Held", isDirectory: true) }

    package func save(_ held: SyncHeldTransfer) throws {
        let manager = FileManager.default
        try manager.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let url = directory.appendingPathComponent(held.name)
        try JSONEncoder().encode(held).write(to: url, options: .atomic)
        try manager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }

    package func remove(_ held: SyncHeldTransfer) { try? FileManager.default.removeItem(at: directory.appendingPathComponent(held.name)) }

    package func removeAll() { try? FileManager.default.removeItem(at: directory) }

    /// 读出来，顺手清掉太久的和读不懂的。
    package func load(now: Int64) -> [SyncHeldTransfer] {
        let urls = (try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)) ?? []
        return urls.compactMap { url in
            if let data = try? Data(contentsOf: url), let held = try? JSONDecoder().decode(SyncHeldTransfer.self, from: data),
               held.name == url.lastPathComponent, abs(now - held.touchedAt) < Self.lifetime { return held }
            try? FileManager.default.removeItem(at: url)
            return nil
        }.sorted { $0.event.id < $1.event.id }
    }
}

/// 告诉发送的一方：这份内容停在半路，请留着原文件的位置；或者不用再留了。
package struct SyncHold: Codable, Equatable, Sendable {
    package var id: SyncTimestamp
    package var isOver: Bool?

    package init(id: SyncTimestamp, isOver: Bool = false) { (self.id, self.isOver) = (id, isOver ? true : nil) }

    enum CodingKeys: String, CodingKey { case id, isOver = "over" }
}

// MARK: - 发送方

extension SyncEngine {
    func receive(_ hold: SyncHold, from device: String) {
        guard hold.isOver != true else { return releaseKept(hold.id, for: device) }
        guard let entry = outgoing.entry(hold.id) ?? deliveries[hold.id]?.entry ?? kept.first(where: { $0.event.id == hold.id })?.entry,
              case let .files(manifest)? = entry.blobs.first?.source, entry.blobs.count == 1
        else { return }
        let held = SyncHeldTransfer(
            event: entry.event, body: entry.body, device: device, touchedAt: SyncClock.wallMillis, paths: manifest.locations.map(\.path)
        )
        kept.removeAll { $0.event.id == hold.id && $0.device == device }
        kept.append(.init(held: held, entry: entry))
        save(held)
        pauseDelivery(hold.id, to: device)
    }

    func releaseKept(_ id: SyncTimestamp, for device: String) {
        for item in kept where item.event.id == id && item.device == device { forget(item.held) }
        kept.removeAll { $0.event.id == id && $0.device == device }
    }

    func keptBlob(_ id: String) -> (reference: SyncBlobReference, source: SyncBlobSource)? {
        kept.lazy.flatMap(\.entry.blobs).first { $0.reference.id == id }
    }

    func save(_ held: SyncHeldTransfer) {
        files.async { [heldStore, weak self] in
            do { try heldStore.save(held) } catch { self?.log("cannot keep a paused transfer: \(error.localizedDescription)") }
        }
    }

    func forget(_ held: SyncHeldTransfer) { files.async { [heldStore] in heldStore.remove(held) } }

    /// 上次停在半路的。发送方接着留着原文件的位置，接收方等连上以后接着收。
    func restoreHeld() {
        let known = Set(vault.state.devices.map(\.id))
        for held in files.sync(execute: { heldStore.load(now: SyncClock.wallMillis) }) {
            guard known.contains(held.device) else { heldStore.remove(held); continue }
            guard let paths = held.paths else { restore(held); continue }
            guard let part = held.event.representations.first(where: { $0.blob != nil }), let blob = part.blob, let items = part.files,
                  let manifest = SyncFileManifest(items: items, locations: paths.map { URL(fileURLWithPath: $0) })
            else { heldStore.remove(held); continue }
            guard !kept.contains(where: { $0.event.id == held.event.id && $0.device == held.device }) else { continue }
            kept.append(.init(held: held, entry: .init(
                event: held.event, body: held.body, sentAt: SyncClock.now, blobs: [(blob, .files(manifest))], takers: []
            )))
        }
    }

    func expireKept() {
        let now = SyncClock.wallMillis
        for item in kept where abs(now - item.held.touchedAt) > SyncHeldStore.lifetime { releaseKept(item.event.id, for: item.device) }
    }

    // MARK: - 流量恢复

    /// 流量用完或恢复都会走到这里。新的一天开始时大家同时恢复，各自随机晚几分钟，免得一起挤上去。
    func reviewQuota() {
        guard relay.state == .online else { return }
        guard relay.exhaustion != .day else {
            exhaustedAt = relay.usage.day
            return
        }
        guard let exhaustedAt else { return }
        self.exhaustedAt = nil
        let isNewDay = relay.usage.day < exhaustedAt
        let delay = isNewDay ? Double.random(in: 0...configuration.timing.quotaSpread) : 0
        isSpreading = true
        queue.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self else { return }
            self.isSpreading = false
            for id in Set(self.transfers.values.map(\.peerID)) { self.resumeTransfers(from: id) }
        }
    }

    /// 经过服务器连着，而今天的流量用完了，或者刚恢复、还没轮到本机。
    func waitsForQuota(_ link: SyncLink) -> Bool { link.isRelayed && (relay.exhaustion == .day || isSpreading) }

    /// 今天剩下的流量传不完这么多，但明天可以接着传。
    func exceedsToday(_ size: Int64, with device: String) -> Bool {
        guard peers[device]?.main?.isRelayed == true, relay.usage.dayLimit > 0 else { return false }
        let usage = relay.usage
        return size > max(usage.dayLimit - usage.day, 0) && (usage.monthLimit == 0 || usage.monthLimit - usage.month >= size)
    }
}

/// 发送方为某一台设备留着的一份。
struct SyncKeptEntry {
    let held: SyncHeldTransfer
    let entry: SyncOutgoingStore.Entry
    var event: SyncClipEvent { held.event }
    var device: String { held.device }
}
