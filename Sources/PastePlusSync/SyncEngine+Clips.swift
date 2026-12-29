import Foundation

/// 收到的事件拆开、检查过之后的样子。
struct SyncClipDraft {
    enum Part {
        case inline(type: String, Data)
        case blob(type: String, SyncBlobReference)
        case files([SyncFileItem], SyncBlobReference?, inline: Data?)
    }

    let parts: [Part]
    let kind: SyncClipContent.Kind
    let summary: SyncClipSummary
    /// 需要另外去取的字节数。
    let transferSize: Int64

    /// 事件来自自己的设备，但仍然逐项检查：长度要对得上，清单不能超限，不认识的类型直接跳过。
    init?(_ event: SyncClipEvent, body: Data, platform: SyncPlatform) {
        var reader = SyncByteReader(body)
        var parts: [Part] = []
        var kind: SyncClipContent.Kind?
        var transferSize: Int64 = 0
        var files: [SyncFileItem] = []
        for item in event.representations.prefix(16) {
            var data: Data?
            if let length = item.length {
                guard let taken = try? reader.take(length) else { return nil }
                data = taken
            }
            if let blob = item.blob, !blob.isValid { return nil }
            if item.type == SyncRepresentation.Format.files {
                guard let list = item.files, !list.isEmpty, list.count <= SyncProtocol.maximumFileItems, files.isEmpty else { return nil }
                var total: Int64 = 0
                for file in list {
                    guard file.size >= 0, file.size < 1 << 50 else { return nil }
                    total += file.streamSize
                }
                guard (item.blob?.size ?? Int64(data?.count ?? 0)) == total else { return nil }
                files = list
                parts.append(.files(list, item.blob, inline: data))
                kind = kind ?? .files
            } else {
                guard Self.isUsable(item.type, on: platform) else { continue }
                if let data {
                    parts.append(.inline(type: item.type, data))
                } else if let blob = item.blob {
                    // 要整份放进内存的内容，不接受离谱的大小。
                    guard blob.size <= 1 << 30 else { return nil }
                    parts.append(.blob(type: item.type, blob))
                } else {
                    return nil
                }
                kind = kind ?? (item.type.hasPrefix("image/") ? .image : .text)
            }
            transferSize += item.blob?.size ?? 0
        }
        guard let kind else { return nil }
        self.parts = parts
        self.kind = kind
        self.transferSize = transferSize
        let tops = files.filter { !$0.path.contains("/") }
        let summaryKind: SyncClipSummary.Kind = switch kind {
        case .text: .text
        case .image: .image
        case .files: .files(names: tops.prefix(3).map(\.path), count: tops.count)
        }
        summary = SyncClipSummary(
            kind: summaryKind,
            size: transferSize > 0 ? transferSize : Int64(body.count)
        )
    }

    /// 需要另外去取的部分，本机手里的这份是不是都有。
    func isCovered(by content: SyncClipContent) -> Bool {
        typealias Format = SyncRepresentation.Format
        return parts.allSatisfy { part in
            guard case let .blob(type, blob) = part else {
                if case .files = part { return false }
                return true
            }
            return switch type {
            // 指纹不计较换行和首尾空白，所以还要看长度。
            case Format.text: content.text.map { Int64($0.utf8.count) == blob.size } ?? false
            case Format.html: content.html != nil
            case Format.rtf: content.rtf != nil
            case _ where type.hasPrefix("image/"): content.image != nil
            default: false
            }
        }
    }

    private static func isUsable(_ type: String, on platform: SyncPlatform) -> Bool {
        typealias Format = SyncRepresentation.Format
        return [Format.text, Format.html, Format.rtf, Format.url, Format.native(platform)].contains(type) || type.hasPrefix("image/")
    }
}

/// 有设备来补收的一份。
struct SyncRecall {
    let id: SyncTimestamp
    weak var link: SyncLink?
}

struct SyncPendingOffer {
    let event: SyncClipEvent
    let body: Data
    let draft: SyncClipDraft
    let peerID: String
    var offeredAt: TimeInterval
}

/// 一份正在取的内容落在哪里。只在 `files` 队列上使用。
private final class SyncTransferSink: @unchecked Sendable {
    private var data = Data()
    private var receiver: SyncFileReceiver?

    init(receiver: SyncFileReceiver?) {
        self.receiver = receiver
    }

    func write(_ chunk: Data) throws {
        if let receiver { try receiver.write(chunk) } else { data.append(chunk) }
    }

    func finish() throws -> (data: Data, files: [URL]) { (data, try receiver?.finish() ?? []) }

    func discard() {
        receiver?.discard()
        data = Data()
    }

    func settle() -> Int64? { receiver?.settle() }

    func suspend() { receiver?.suspend() }
}

/// 正在从另一台设备取的一次复制。
final class SyncTransfer: @unchecked Sendable {
    let event: SyncClipEvent
    let body: Data
    let draft: SyncClipDraft
    let peerID: String
    let isRequested: Bool
    var status: SyncTransferStatus
    /// 对方指定发来的编号，每一个都要回报结果。平时的同步是空的。
    var directs: [SyncTimestamp] = []
    /// 本机不在时错过、现在补进历史的，是什么时候复制的。
    var copiedAt: Date?
    /// 开始等待对方上线的时间。
    var waitingSince: TimeInterval?
    /// 流量用完时停在半路过，磁盘上记着一份。
    fileprivate var held: SyncHeldTransfer?

    fileprivate let startedAt = SyncClock.now
    fileprivate var jobs: [(blob: SyncBlobReference, partIndex: Int, sink: SyncTransferSink)] = []
    fileprivate var current = 0
    fileprivate var nextRequest = 0
    fileprivate var nextArrival = 0
    /// 已经收到、还没写进磁盘的块数。
    fileprivate var unwritten = 0
    /// 收齐了的那些块一共多少字节。
    fileprivate var arrived: Int64 = 0
    fileprivate var pace = SyncTransferPace()
    fileprivate var link: SyncLink?
    fileprivate var fallback: DispatchWorkItem?
    fileprivate var isOver = false
    /// 临时文件夹的名字，完成后的文件夹也叫这个。
    fileprivate var folder = ""
    fileprivate var reportedAt: TimeInterval = 0
    fileprivate var toldAt: TimeInterval = 0

    init(event: SyncClipEvent, body: Data, draft: SyncClipDraft, peerID: String, origin: SyncClipOrigin, isRequested: Bool) {
        self.event = event
        self.body = body
        self.draft = draft
        self.peerID = peerID
        self.isRequested = isRequested
        status = SyncTransferStatus(
            id: event.id, origin: origin, summary: draft.summary,
            completed: 0, phase: .running, isRequested: isRequested
        )
    }

    /// 不大，不值得为它另开一条连接。
    /// 停在半路的话，过一天还能接着传。截图和文字不行，那台电脑不会为它们占一天内存。
    fileprivate var canHold: Bool { draft.kind == .files && jobs.count == 1 && copiedAt == nil && !isSmall }
    fileprivate var isSmall: Bool { draft.transferSize <= 64 << 10 }
    /// 正在取的那一份。全部取完后是 nil。
    fileprivate var blob: SyncBlobReference? { current < jobs.count ? jobs[current].blob : nil }
}

extension SyncEngine {
    // MARK: - 发送

    /// 本机剪贴板上有了新的内容。是否真的发送由防循环规则决定，返回时已经决定好了。
    @discardableResult
    public func publish(_ clip: SyncLocalClip) async -> SyncPublication {
        await withCheckedContinuation { continuation in
            queue.async { continuation.resume(returning: self.send(clip)) }
        }
    }

    /// 写入剪贴板之前问一声：这次复制还是最新的吗？取大内容要花时间，这期间可能又有了新的复制。
    public func isCurrent(_ id: SyncTimestamp) async -> Bool {
        await withCheckedContinuation { continuation in
            queue.async { continuation.resume(returning: self.policy.isCurrent(id)) }
        }
    }

    private func send(_ clip: SyncLocalClip) -> SyncPublication {
        guard isRunning else { return .init() }
        lastLocal = clip.content.kind == .files ? nil : clip
        let decision = policy.decideLocal(
            fingerprint: clip.fingerprint, presence: clip.presence, now: clip.capturedAt, wallMillis: SyncClock.wallMillis
        )
        let origin: SyncClipOrigin? = currentArrival.flatMap { arrival -> SyncClipOrigin? in
            arrival.fingerprint == clip.fingerprint ? self.origin(of: arrival) : nil
        }
        finishTransfers(of: clip.fingerprint, with: clip.content)
        guard case let .send(id) = decision else {
            log("kept a local copy: \(decision)")
            guard preferences.sends else { return .init(origin: origin) }
            if decision == .skip(.carriedByAnotherTool) { noticeCarrier() }
            if decision == .skip(.startedPause) { emitter.yield(.notice(.sendingPaused)) }
            return .init(origin: origin)
        }
        if origin == nil { currentArrival = nil }
        // 就算关闭了发送，本机的复制也算最新内容。正在传的旧内容照常传完，只进历史，不会把它盖掉。
        if clip.content.kind == .files { withdrawOffers(before: id) }
        saveSoon()
        guard preferences.sends, !vault.state.devices.isEmpty else { return .init(origin: origin) }
        let entry = entry(for: clip, id: id)
        outgoing.add(entry)
        for peer in peers.values { if let link = peer.main { send(.clip(entry.event, body: entry.body), on: link) } }
        return .init(isSent: true, id: id, origin: origin)
    }

    func origin(of event: SyncClipEvent) -> SyncClipOrigin {
        SyncClipOrigin(
            deviceID: event.id.device, deviceName: name(of: event.id.device), application: event.source.app, applicationID: event.source.id
        )
    }

    /// 走组网工具时一秒可能只有几 KB，随事件一起发的话，对方要等全部收完才知道有东西来了，所以只放一个来回就能送到的。
    /// 中继快得多，但一个来回要小半秒：带着格式的文字随事件一起发，省掉再来要的那一趟。
    private var inlineBudget: Int {
        if let budget = configuration.inlineBudget { return budget }
        let distances = peers.values.compactMap { $0.main.map(distance) }
        return distances.contains(.overlay) ? 12 << 10 : distances.contains(.relay) ? 64 << 10 : SyncProtocol.inlineBudget
    }

    func entry(for clip: SyncLocalClip, id: SyncTimestamp, isDirect: Bool = false) -> SyncOutgoingStore.Entry {
        let inlineBudget = inlineBudget
        typealias Format = SyncRepresentation.Format
        var representations: [SyncRepresentation] = []
        var body = Data()
        var blobs: [(SyncBlobReference, SyncBlobSource)] = []
        func add(_ type: String, _ data: Data?) {
            guard let data, !data.isEmpty else { return }
            if body.count + data.count <= inlineBudget {
                body.append(data)
                representations.append(.init(type: type, length: data.count))
            } else {
                let blob = SyncBlobReference(size: Int64(data.count))
                blobs.append((blob, .data(data)))
                representations.append(.init(type: type, blob: blob))
            }
        }
        // 主要内容排在最前面，对方据此决定记成哪一类。
        let content = clip.content
        if content.kind == .image { add(content.image?.type ?? "image/png", content.image?.data) }
        if let manifest = clip.files {
            if let small = clip.inlineFiles, small.count <= inlineBudget {
                body.append(small)
                representations.append(.init(type: Format.files, length: small.count, files: manifest.items))
            } else {
                let blob = SyncBlobReference(size: manifest.totalSize)
                blobs.append((blob, .files(manifest)))
                representations.append(.init(type: Format.files, blob: blob, files: manifest.items))
            }
        }
        add(Format.text, content.text.map { Data($0.utf8) })
        add(Format.html, content.html)
        add(Format.rtf, content.rtf)
        add(Format.url, content.url.map { Data($0.utf8) })
        if content.kind != .image { add(content.image?.type ?? "image/png", content.image?.data) }
        add(Format.native(.mac), content.native)
        let event = SyncClipEvent(
            id: id, fingerprint: clip.fingerprint, representations: representations,
            source: .init(app: clip.application, id: clip.applicationID), direct: isDirect ? true : nil
        )
        return .init(
            event: event, body: body, sentAt: SyncClock.now, blobs: blobs.map { ($0.0, $0.1) },
            takers: Set(peers.values.filter { $0.main != nil }.map(\.id))
        )
    }

    /// 刚连上的设备来要最近的一次复制，或者错过的。只有最初复制的那台设备会回应，收到的内容从不转发。
    func resend(_ id: SyncTimestamp, on link: SyncLink) {
        guard preferences.sends, let device = link.peerID else { return }
        if policy.isCurrent(id), let entry = outgoing.entry(id) {
            outgoing.resent(id, to: device, now: SyncClock.now)
            send(.clip(entry.event, body: entry.body), on: link)
        } else if outgoing.hasSent(id), recalls.count < 4 * SyncOutgoingStore.missedLimit {
            // 早一些的从历史里读：用户后来删掉的，就不该再发出去。
            recalls.append(.init(id: id, link: link))
            recallNext()
        }
    }

    private func recallNext() {
        guard !isRecalling, !recalls.isEmpty else { return }
        let recall = recalls.removeFirst()
        isRecalling = true
        Task { [self] in
            let clip = await configuration.recall(recall.id)
            queue.async { [self] in
                guard let clip, let link = recall.link, let device = link.peerID, !link.isClosed, isRunning, preferences.sends else { return finishRecall() }
                var entry = entry(for: clip, id: recall.id)
                entry.takers = [device]
                send(.clip(entry.event, body: entry.body), on: link)
                guard !entry.blobs.isEmpty else { return finishRecall() }
                outgoing.recalled = entry
                awaitRecall(recall.id)
            }
        }
    }

    /// 等它取完。对方不来取的话，过几秒就换下一份。
    private func awaitRecall(_ id: SyncTimestamp) {
        queue.asyncAfter(deadline: .now() + 0.2) { [weak self] in
            guard let self, let entry = self.outgoing.recalled, entry.event.id == id else { return }
            if entry.takers.isEmpty || SyncClock.now - entry.usedAt > 15 { self.finishRecall() } else { self.awaitRecall(id) }
        }
    }

    private func finishRecall() {
        outgoing.recalled = nil
        isRecalling = false
        recallNext()
    }

    func serve(_ fetch: SyncFetch, on link: SyncLink) {
        guard let blob = outgoing.blob(fetch.blob) ?? deliveredBlob(fetch.blob) ?? keptBlob(fetch.blob), fetch.index >= 0, fetch.index < blob.reference.chunkCount else {
            return link.send(chunk: nil, blob: fetch.blob, index: fetch.index)
        }
        let (reference, source) = blob
        let now = SyncClock.now
        if let device = link.peerID, let completed = outgoing.served(reference, fetch.index, to: device, now: now) {
            policy.didArrive(completed, now: now)
        }
        files.async { [queue] in
            let sealed = try? SyncBlobCipher.seal(source.read(reference.chunkRange(fetch.index)), index: fetch.index, of: reference)
            queue.async { link.send(chunk: sealed, blob: fetch.blob, index: fetch.index) }
        }
    }

    func expireOutgoing(now: TimeInterval) {
        outgoing.expire(now: now)
        expireDeliveries(now: now)
        for (id, offer) in offers where now - offer.offeredAt > Self.catchUpWindow { withdrawOffer(id) }
        for transfer in Array(transfers.values) {
            if let held = transfer.held {
                if abs(SyncClock.wallMillis - held.touchedAt) > SyncHeldStore.lifetime { fail(transfer, SyncError.timedOut) }
                continue
            }
            if let since = transfer.waitingSince, now - since > configuration.timing.transferPatience { fail(transfer, SyncError.timedOut) }
        }
    }

    // MARK: - 接收

    func receive(_ event: SyncClipEvent, body: Data, from id: String, on link: SyncLink) {
        // 只接受最初复制的那台设备自己发来的。
        guard event.id.device == id else { return }
        send(.ack(event.id), on: link)
        if event.direct == true { return receiveDirect(event, body: body, from: id, on: link) }
        guard preferences.receives else {
            log("ignored a copy from \(id): receiving is off")
            // 以后打开了也不补。
            return policy.pass(event.id)
        }
        if let copiedAt = missed.removeValue(forKey: event.id), !policy.hasSeen(event.id) {
            guard let draft = SyncClipDraft(event, body: body, platform: .mac), draft.transferSize <= missedLimits(for: id).each else { return }
            let transfer = SyncTransfer(event: event, body: body, draft: draft, peerID: id, origin: origin(of: event), isRequested: false)
            transfer.copiedAt = copiedAt
            return begin(transfer)
        }
        let decision = policy.decideRemote(id: event.id, fingerprint: event.fingerprint, now: SyncClock.now)
        guard decision != .duplicate else { return }
        saveSoon()
        guard let draft = SyncClipDraft(event, body: body, platform: .mac) else { return }
        switch decision {
        case .duplicate: return
        case .write:
            currentArrival = event
        case .original:
            // 别的工具抢先把它搬到了本机，刚才被当成了本机的复制。接着往下走，把来源改过来。
            guard lastLocal?.fingerprint == event.fingerprint || draft.kind == .files else { return }
            currentArrival = event
            return accept(event, body, draft, from: id, isNewest: false)
        case .again:
            if transfers.values.contains(where: { $0.event.fingerprint == event.fingerprint && $0.waitingSince == nil }) { return }
            if let offer = offers.first(where: { $0.value.event.fingerprint == event.fingerprint })?.key {
                offers[offer]?.offeredAt = SyncClock.now
                return
            }
        case .historyOnly:
            // 本机的复制在外面转了一圈又回来，历史里已经有了。
            if outgoing.entries.contains(where: { $0.event.fingerprint == event.fingerprint }) { return }
            return accept(event, body, draft, from: id, isNewest: false)
        }
        // 剪贴板上可能已经是这份内容：本机的复制被别的工具搬到那台设备，又当成那边的新复制发了回来。不用再收，也不提示。
        let previous = checking
        checking = Task { [self] in
            await previous?.value
            let isHere = await configuration.isOnClipboard(event.fingerprint)
            queue.async { [self] in
                guard isRunning, record(id) != nil else { return }
                isHere ? log("already on the clipboard, copied again on \(id)") : accept(event, body, draft, from: id, isNewest: true)
            }
        }
    }

    // MARK: - 补收错过的

    /// 补收的只进历史，不急也不提示，所以比平时收得少：经过中继时别把一天的流量用在这上面。
    private func missedLimits(for id: String) -> (each: Int64, total: Int64) {
        guard let relay = relayLimits(for: id) else { return (preferences.automaticLimit, 200 << 20) }
        return (min(preferences.automaticLimit, relay.automatic, 2 << 20), 20 << 20)
    }

    /// 本机睡着、断网或者没开的时候，那台设备复制过这些。没见过的要过来，新的先要。
    func catchUp(_ recent: [SyncInfo.Missed], from id: String, on link: SyncLink) {
        missed = missed.filter { $0.key.device != id }
        let limits = missedLimits(for: id)
        var total: Int64 = 0
        for copy in recent.prefix(SyncOutgoingStore.missedLimit) where !policy.hasSeen(copy.id) && transfers[copy.id] == nil {
            guard preferences.receives else {
                policy.pass(copy.id)
                continue
            }
            let size = max(copy.size ?? 0, 0)
            guard size <= limits.each, total + size <= limits.total else { continue }
            total += size
            missed[copy.id] = Date(timeIntervalSinceNow: -Double(copy.age) / 1000)
            send(.want(copy.id), on: link)
        }
        if !missed.isEmpty { log("asked \(id) for \(missed.count) missed copies") }
    }

    /// 没补完就断开了：下次连上时重新要，不用一直等着。
    func stopCatchingUp(with id: String) {
        for transfer in Array(transfers.values) where transfer.peerID == id && transfer.copiedAt != nil { cancel(transfer) }
        if outgoing.recalled?.takers.contains(id) == true { finishRecall() }
    }

    /// - Parameter isNewest: 是不是最近的一次复制。不是的话只进历史。
    private func accept(_ event: SyncClipEvent, _ body: Data, _ draft: SyncClipDraft, from id: String, isNewest: Bool) {
        if isNewest, draft.kind == .files { withdrawOffers(before: event.id) }
        let transfer = SyncTransfer(event: event, body: body, draft: draft, peerID: id, origin: origin(of: event), isRequested: false)
        if draft.transferSize > 0, let lastLocal, lastLocal.fingerprint == event.fingerprint, draft.isCovered(by: lastLocal.content) {
            deliver(lastLocal.content, transfer)
        } else if let limit = relayLimits(for: id), draft.transferSize > limit.transfer {
            log("too large for the relay: \(draft.transferSize)")
            if isNewest { emitter.yield(.notice(.tooLargeForRelay(name: name(of: id), limit: limit.transfer))) }
        } else if draft.transferSize <= min(preferences.automaticLimit, relayLimits(for: id)?.automatic ?? .max) {
            // 已经有更新的复制也照样接收，传完只进历史。
            begin(transfer)
        } else if isNewest {
            offers[event.id] = SyncPendingOffer(event: event, body: body, draft: draft, peerID: id, offeredAt: SyncClock.now)
            emitter.yield(.offer(SyncOffer(
                id: event.id, origin: origin(of: event), summary: draft.summary,
                exceedsToday: draft.kind == .files && exceedsToday(draft.transferSize, with: id)
            )))
        }
    }

    /// 又复制了别的文件，之前等用户决定的就不用再问了。
    private func withdrawOffers(before id: SyncTimestamp) {
        for old in Array(offers.keys) where old < id { withdrawOffer(old) }
    }

    func withdrawOffer(_ id: SyncTimestamp) {
        guard offers.removeValue(forKey: id) != nil else { return }
        emitter.yield(.offerWithdrawn(id))
    }

    /// 用户点了「接收」。
    public func acceptOffer(_ id: SyncTimestamp) {
        queue.async {
            guard let offer = self.offers[id] else { return }
            self.withdrawOffer(id)
            self.begin(SyncTransfer(
                event: offer.event, body: offer.body, draft: offer.draft, peerID: offer.peerID, origin: self.origin(of: offer.event), isRequested: true
            ))
        }
    }

    public func dismissOffer(_ id: SyncTimestamp) {
        queue.async { self.withdrawOffer(id) }
    }

    public func cancelTransfer(_ id: SyncTimestamp) {
        queue.async { if let transfer = self.transfers[id] { self.cancel(transfer) } }
    }

    // MARK: - 取大内容

    private var incomingDirectory: URL { configuration.directory.appendingPathComponent("Incoming", isDirectory: true) }
    /// 收到的文件放在这里，剪贴板和历史引用的就是它们。
    private var receivedDirectory: URL { SyncReceivedFiles(in: configuration.directory).directory }

    func begin(_ transfer: SyncTransfer) {
        transfers[transfer.event.id] = transfer
        transfer.status.exceedsToday = transfer.draft.kind == .files && transfer.copiedAt == nil && exceedsToday(transfer.draft.transferSize, with: transfer.peerID)
        if transfer.draft.transferSize > 0 { log("receiving \(transfer.draft.transferSize) bytes from \(transfer.peerID)") }
        let stamp = Self.folderName(for: transfer.event)
        transfer.folder = stamp
        let (workspace, destination) = (incomingDirectory.appendingPathComponent(stamp), receivedDirectory.appendingPathComponent(stamp))
        let parts = transfer.draft.parts
        let needed = transfer.draft.transferSize
        let hasFiles = transfer.draft.kind == .files
        files.async { [self] in
            do {
                if hasFiles { try Self.checkFreeSpace(for: needed, at: configuration.directory) }
                var jobs: [(SyncBlobReference, Int, SyncTransferSink)] = []
                var ready: [Int: SyncTransferSink] = [:]
                for (index, part) in parts.enumerated() {
                    switch part {
                    case .inline: break
                    case let .blob(_, blob): jobs.append((blob, index, SyncTransferSink(receiver: nil)))
                    case let .files(items, blob, inline):
                        let sink = SyncTransferSink(receiver: try SyncFileReceiver(items: items, workspace: workspace, destination: destination))
                        if let blob {
                            jobs.append((blob, index, sink))
                        } else {
                            try sink.write(inline ?? Data())
                            ready[index] = sink
                        }
                    }
                }
                let (prepared, finished) = (jobs, ready)
                queue.async { [self] in
                    guard !transfer.isOver else { return files.async { prepared.forEach { $0.2.discard() } } }
                    transfer.jobs = prepared.map { (blob: $0.0, partIndex: $0.1, sink: $0.2) }
                    prepared.isEmpty ? assemble(transfer, extra: finished) : findLink(for: transfer)
                }
            } catch {
                queue.async { self.fail(transfer, error) }
            }
        }
    }

    private static func folderName(for event: SyncClipEvent) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        return formatter.string(from: Date()) + "-" + Data.syncRandom(3).syncHex
    }

    private static func checkFreeSpace(for size: Int64, at directory: URL) throws {
        guard size > 0 else { return }
        let values = try? directory.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        if let free = values?.volumeAvailableCapacityForImportantUsage, free > 0, free < size + 200 << 20 { throw SyncError.diskFull }
    }

    /// 大内容走单独的连接。实在等不到才用传消息的那条，一次只要一块，免得堵住小消息。
    /// 走组网工具的中转时，开一条连接要两秒左右，不能等得太短。
    private func findLink(for transfer: SyncTransfer) {
        guard !transfer.isOver, transfer.link == nil else { return }
        let peer = peers[transfer.peerID]
        let bulk = peer?.bulk.first { !$0.isClosed }
        guard let main = peer?.main ?? bulk else {
            if transfer.waitingSince == nil { transfer.waitingSince = SyncClock.now }
            return report(transfer, .waiting)
        }
        if let limit = relayLimits(for: transfer.peerID), transfer.draft.transferSize > limit.transfer { return fail(transfer, SyncError.relayLimit) }
        if transfer.held != nil, waitsForQuota(main) {
            transfer.waitingSince = nil
            return pause(transfer)
        }
        // 中继正忙时会来回试几次，一直没有接通的话要记着等了多久。
        if !main.isRelayed || transfer.isSmall { transfer.waitingSince = nil }
        report(transfer, .running)
        // 不大的直接走传消息的连接，不用等另一条连上，也不用排在大文件后面。
        if bulk.map(isBusy) ?? true, transfer.isSmall || isQuickOverRelay(transfer, main) { return use(main, for: transfer) }
        if let bulk { return use(bulk, for: transfer) }
        // 经过中继时两边都能请它接通，由要内容的一方来。
        if main.isInitiator || main.isRelayed { openBulk(to: transfer.peerID) } else { send(.dial, on: main) }
        transfer.fallback?.cancel()
        let work = DispatchWorkItem { [weak self, weak transfer] in
            guard let self, let transfer, transfer.link == nil, !transfer.isOver, let main = self.peers[transfer.peerID]?.main else { return }
            guard main.isRelayed else { return self.use(main, for: transfer) }
            // 中继给传消息的连接限了速，不能拿来传大内容，过一会儿再请它接通。
            if transfer.waitingSince == nil { transfer.waitingSince = SyncClock.now }
            self.findLink(for: transfer)
            if transfer.link == nil, !transfer.isOver { self.report(transfer, .waiting) }
        }
        transfer.fallback = work
        queue.asyncAfter(deadline: .now() + configuration.timing.bulkPatience, execute: work)
    }

    /// 经过中继时，另开一条连接要来回好几趟，得等两三秒。一张小截图借传消息的连接传，一眨眼就到。
    /// 中继给这条连接限了速，连着借的话会把文字堵住，所以隔几秒才借一次。流量用完后更慢，不能再借。
    private func isQuickOverRelay(_ transfer: SyncTransfer, _ main: SyncLink) -> Bool {
        guard main.isRelayed, relay.exhaustion == nil, transfer.copiedAt == nil, transfer.draft.transferSize <= SyncProtocol.chunkSize,
              SyncClock.now - main.lastPicture > 5
        else { return false }
        main.lastPicture = SyncClock.now
        return true
    }

    func openBulk(to id: String) {
        if peers[id]?.main?.isRelayed == true { return openRelayedBulk(to: id) }
        guard let peer = peers[id], let main = peer.main, let endpoint = main.endpoint, let record = record(id),
              !peer.bulk.contains(where: { !$0.isClosed })
        else { return }
        _ = open([endpoint], expecting: record.publicKey, purpose: .bulk) { [weak self] link in
            if let link { self?.begin(link) }
        }
    }

    /// 只能经过中继连上这台设备时，中继允许多大。
    func relayLimits(for id: String) -> SyncRelayLimits? { peers[id]?.main?.isRelayed == true ? relay.limits : nil }

    /// 流量用完了。今天的用完，文件停在这里，恢复后接着传；其他情况等也没有用。
    func stopRelayedTransfers(from id: String, canResume: Bool) {
        for transfer in Array(transfers.values) where transfer.peerID == id && transfer.link == nil && !transfer.jobs.isEmpty && !transfer.isSmall {
            canResume && transfer.canHold ? hold(transfer) : fail(transfer, SyncError.relayQuota)
        }
    }

    // MARK: - 停在半路

    func isHeld(_ transfer: SyncTransfer) -> Bool { transfer.held != nil }

    private func hold(_ transfer: SyncTransfer) {
        // 收到了一些才重新计时，免得一直没有进展还没完没了地等。
        if let held = transfer.held, held.received == transfer.arrived { return pause(transfer) }
        log("today's data is used up, holding at \(transfer.arrived) of \(transfer.draft.transferSize) bytes")
        keep(transfer)
        pause(transfer)
    }

    private func pause(_ transfer: SyncTransfer) {
        transfer.fallback?.cancel()
        transfer.waitingSince = nil
        report(transfer, .paused)
        tellHold(transfer)
    }

    /// 请发送的一方留着原文件的位置。
    func tellHold(_ transfer: SyncTransfer, isOver: Bool = false) {
        guard let link = peers[transfer.peerID]?.main else { return }
        for id in Set(transfer.directs + [transfer.event.id]) { send(.hold(.init(id: id, isOver: isOver)), on: link) }
    }

    /// 在磁盘上记下收到了哪里。
    func keep(_ transfer: SyncTransfer) {
        guard let sink = transfer.jobs.first?.sink else { return }
        let held = SyncHeldTransfer(
            event: transfer.event, body: transfer.body, device: transfer.peerID, touchedAt: SyncClock.wallMillis,
            folder: transfer.folder, received: transfer.arrived, directs: transfer.directs, isRequested: transfer.isRequested
        )
        transfer.held = held
        files.async { [heldStore, weak self] in
            // 排在前面的几块都写完了，写到哪里以磁盘上的为准。
            var settled = held
            settled.received = sink.settle()
            do { try heldStore.save(settled) } catch { self?.log("cannot keep a paused transfer: \(error.localizedDescription)") }
        }
    }

    /// 退出应用或关掉同步：写好的留着，下次接着收。
    func suspend(_ transfer: SyncTransfer) {
        guard !transfer.isOver, let sink = transfer.jobs.first?.sink else { return }
        keep(transfer)
        transfer.isOver = true
        transfer.fallback?.cancel()
        transfers[transfer.event.id] = nil
        files.async { sink.suspend() }
        report(transfer, .cancelled)
    }

    /// 上次停在半路的，重开以后接着等。
    func restore(_ held: SyncHeldTransfer) {
        guard transfers[held.event.id] == nil else { return }
        guard let folder = held.folder, folder.range(of: "^[0-9a-f-]+$", options: .regularExpression) != nil, let received = held.received,
              let draft = SyncClipDraft(held.event, body: held.body, platform: .mac), draft.kind == .files, draft.parts.count == 1,
              case let .files(items, blob?, _) = draft.parts[0], received >= 0, received < blob.size,
              let receiver = try? SyncFileReceiver(
                  items: items, workspace: incomingDirectory.appendingPathComponent(folder), destination: receivedDirectory.appendingPathComponent(folder),
                  resumingAt: received - received % Int64(SyncProtocol.chunkSize)
              )
        else {
            log("a paused transfer could not be picked up again")
            return heldStore.remove(held)
        }
        let transfer = SyncTransfer(
            event: held.event, body: held.body, draft: draft, peerID: held.device, origin: origin(of: held.event), isRequested: held.isRequested ?? false
        )
        transfer.held = held
        transfer.folder = folder
        transfer.directs = held.directs ?? []
        transfer.status.isDirect = !transfer.directs.isEmpty
        transfer.jobs = [(blob: blob, partIndex: 0, sink: SyncTransferSink(receiver: receiver))]
        transfer.nextArrival = Int(received / Int64(SyncProtocol.chunkSize))
        transfer.arrived = Int64(transfer.nextArrival) * Int64(SyncProtocol.chunkSize)
        transfer.status.completed = transfer.arrived
        transfers[held.event.id] = transfer
        report(transfer, .paused)
    }

    func attachBulk(_ link: SyncLink, to id: String) {
        guard !link.isRegistered else { return }
        guard let peer = peers[id], peer.main != nil, peer.bulk.count < 4 else { return link.close() }
        link.isRegistered = true
        peer.bulk.append(link)
        if !link.isInitiator || !link.didSendHello { acknowledgeBulk(link) }
        // 已经退回主连接的也换过来，把主连接让给小消息。还在准备的不能给：准备好以后它看到已经有连接，就不会再去要内容。
        for transfer in transfers.values
        where transfer.peerID == id && !transfer.jobs.isEmpty && !transfer.isSmall && (transfer.link == nil || transfer.link === peer.main) {
            use(link, for: transfer)
        }
    }

    func isBusy(_ link: SyncLink) -> Bool { transfers.values.contains { $0.link === link } }

    func resumeTransfers(from id: String) {
        for transfer in Array(transfers.values) where transfer.peerID == id && transfer.link == nil && !transfer.jobs.isEmpty { findLink(for: transfer) }
    }

    /// 断开的连接上正在传的内容改走别的连接。对方已经离线的话，正等着连接的也一起转为等待，太久就取消。
    func transferLinkClosed(_ link: SyncLink, to id: String) {
        for transfer in transfers.values where transfer.link === link { transfer.link = nil }
        resumeTransfers(from: id)
    }

    private func use(_ link: SyncLink, for transfer: SyncTransfer) {
        guard !transfer.isOver else { return }
        transfer.fallback?.cancel()
        transfer.link = link
        transfer.waitingSince = nil
        // 从已经收到的地方接着要；还在路上的旧数据按序号丢弃。
        transfer.nextRequest = transfer.nextArrival
        transfer.pace.note(transfer.status.completed, at: SyncClock.now)
        pump(link)
    }

    /// 在一条连接上接着要内容。最近的复制先传，更早的等它要完了再接着。
    private func pump(_ link: SyncLink) {
        guard !link.isClosed else { return }
        let window = link.purpose == .bulk ? link.fetches.window : 1
        for transfer in transfers.values.filter({ $0.link === link }).sorted(by: { $0.event.id > $1.event.id }) {
            guard let blob = transfer.blob else { continue }
            while transfer.nextRequest < blob.chunkCount {
                guard link.fetches.pending.count + transfer.unwritten < window else { return }
                send(.fetch(SyncFetch(blob: blob.id, index: transfer.nextRequest)), on: link)
                link.fetches.ask(blob.id, transfer.nextRequest, at: SyncClock.now)
                transfer.nextRequest += 1
            }
        }
    }

    private func transfer(taking blob: String, on link: SyncLink) -> SyncTransfer? {
        transfers.values.first { $0.link === link && $0.blob?.id == blob }
    }

    func receiveChunk(blob id: String, index: Int, sealed: Data?, on link: SyncLink) {
        link.fetches.arrived(id, index, at: SyncClock.now)
        guard let transfer = transfer(taking: id, on: link), index == transfer.nextArrival else { return pump(link) }
        guard let sealed else { return fail(transfer, SyncError.sourceUnavailable) }
        let job = transfer.jobs[transfer.current]
        transfer.nextArrival += 1
        transfer.unwritten += 1
        transfer.arrived += Int64(job.blob.chunkRange(index).count)
        advance(transfer)
        files.async { [self] in
            do {
                try job.sink.write(SyncBlobCipher.open(sealed, index: index, of: job.blob))
                queue.async { self.didWrite(index, of: job.blob, transfer) }
            } catch {
                queue.async { self.fail(transfer, error) }
            }
        }
    }

    /// 一块内容收到了一部分。慢线路上一块要收很久，等整块到了才动，看起来就像卡住了。
    /// - Parameter frame: 这一帧总共多少字节。传消息的连接上正在收的也可能是别的消息，长度对得上才算。
    func receivePartial(_ received: Int, of frame: Int, on link: SyncLink) {
        guard let next = link.fetches.pending.first, let transfer = transfer(taking: next.blob, on: link),
              let size = transfer.blob?.chunkRange(next.index).count, next.index == transfer.nextArrival, (size...size + 64).contains(frame)
        else { return }
        advance(transfer, partial: min(received, size))
    }

    private func didWrite(_ index: Int, of blob: SyncBlobReference, _ transfer: SyncTransfer) {
        guard !transfer.isOver else { return }
        transfer.unwritten -= 1
        if index + 1 == blob.chunkCount {
            transfer.current += 1
            (transfer.nextRequest, transfer.nextArrival) = (0, 0)
            if transfer.blob == nil { assemble(transfer, extra: [:]) }
        } else if transfer.held != nil, (index + 1) % 64 == 0 {
            keep(transfer)
        }
        if let link = transfer.link { pump(link) }
    }

    /// 全部到齐，拼成一次复制交给界面层。
    private func assemble(_ transfer: SyncTransfer, extra: [Int: SyncTransferSink]) {
        var sinks = extra
        for job in transfer.jobs { sinks[job.partIndex] = job.sink }
        let (parts, kind, collected) = (transfer.draft.parts, transfer.draft.kind, sinks)
        files.async { [self] in
            do {
                typealias Format = SyncRepresentation.Format
                var content = SyncClipContent(kind: kind)
                for (index, part) in parts.enumerated() {
                    let type: String, data: Data
                    switch part {
                    case let .inline(inlineType, inline): (type, data) = (inlineType, inline)
                    case let .blob(blobType, _): (type, data) = (blobType, try collected[index]?.finish().data ?? Data())
                    case .files:
                        content.files = try collected[index]?.finish().files ?? []
                        continue
                    }
                    switch type {
                    case Format.text: content.text = String(decoding: data, as: UTF8.self)
                    case Format.html: content.html = data
                    case Format.rtf: content.rtf = data
                    case Format.url: content.url = String(decoding: data, as: UTF8.self)
                    case Format.native(.mac): content.native = data
                    default: content.image = .init(type: type, data: data)
                    }
                }
                let assembled = content
                queue.async { self.deliver(assembled, transfer) }
            } catch {
                queue.async { self.fail(transfer, error) }
            }
        }
    }

    /// 同一份内容已经从别的渠道到了本机，正在传的就不用等了。
    private func finishTransfers(of fingerprint: String, with content: SyncClipContent) {
        for transfer in Array(transfers.values) where transfer.event.fingerprint == fingerprint && transfer.draft.isCovered(by: content) {
            deliver(content, transfer)
        }
    }

    func deliver(_ content: SyncClipContent, _ transfer: SyncTransfer) {
        guard !transfer.isOver else { return }
        transfer.isOver = true
        transfer.fallback?.cancel()
        transfers[transfer.event.id] = nil
        if transfer.copiedAt == nil {
            policy.didArrive(transfer.event.fingerprint, now: SyncClock.now)
        } else {
            // 到手了才算见过：中途断开的话，下次连上还会再要。
            policy.pass(transfer.event.id)
            saveSoon()
        }
        emitter.yield(.clip(SyncIncomingClip(
            id: transfer.event.id, fingerprint: transfer.event.fingerprint, content: content,
            origin: origin(of: transfer.event), wasRequested: transfer.isRequested, isDirect: !transfer.directs.isEmpty, copiedAt: transfer.copiedAt
        )))
        conclude(transfer, .done)
        letGo(transfer)
        guard !transfer.jobs.isEmpty else { return }
        let isEarly = transfer.blob != nil
        report(transfer, .finished)
        log("received \(transfer.draft.transferSize) bytes from \(transfer.peerID) in \(Int(SyncClock.now - transfer.startedAt)) s\(isEarly ? ", brought by another tool" : "")")
        if isEarly {
            let sinks = transfer.jobs.map(\.sink)
            files.async { sinks.forEach { $0.discard() } }
            release(transfer.link)
        }
        finishTransfers(of: transfer.event.fingerprint, with: content)
    }

    /// 有结果了，磁盘上不用再记着，发送的一方也不用再留着。
    private func letGo(_ transfer: SyncTransfer) {
        guard let held = transfer.held else { return }
        transfer.held = nil
        forget(held)
        tellHold(transfer, isOver: true)
    }

    func cancel(_ transfer: SyncTransfer) { end(transfer, .cancelled) }

    private func fail(_ transfer: SyncTransfer, _ error: Error) {
        let known = error as? SyncError ?? ((error as NSError).code == NSFileWriteOutOfSpaceError ? .diskFull : .sourceUnavailable)
        end(transfer, .failed(known))
    }

    private func end(_ transfer: SyncTransfer, _ phase: SyncTransferStatus.Phase) {
        guard !transfer.isOver else { return }
        transfer.isOver = true
        transfer.fallback?.cancel()
        transfers[transfer.event.id] = nil
        let sinks = transfer.jobs.map(\.sink)
        files.async { sinks.forEach { $0.discard() } }
        report(transfer, phase)
        if case let .failed(error) = phase { conclude(transfer, .failed, error: error) } else { conclude(transfer, .cancelled) }
        letGo(transfer)
        if transfer.draft.transferSize > 0 {
            log("stopped receiving from \(transfer.peerID) at \(transfer.status.completed) of \(transfer.draft.transferSize) bytes: \(phase)")
        }
        release(transfer.link)
    }

    /// 没传完就不要了。已经要了的几块还在路上，线路慢时会占很久：没有别人在用就断开，下次再开一条。
    private func release(_ link: SyncLink?) {
        guard let link else { return }
        if link.purpose == .bulk, !link.fetches.pending.isEmpty, !isBusy(link) { link.close() } else { pump(link) }
    }

    /// 又收到了一些。断线后重新收的那一块不让进度往回走。
    private func advance(_ transfer: SyncTransfer, partial: Int = 0) {
        transfer.status.completed = max(transfer.status.completed, transfer.arrived + Int64(partial))
        transfer.pace.note(transfer.status.completed, at: SyncClock.now)
        report(transfer, transfer.status.phase)
    }

    /// 进度每秒最多报 10 次，状态变化立即报。
    func report(_ transfer: SyncTransfer, _ phase: SyncTransferStatus.Phase, isForced: Bool = false) {
        let now = SyncClock.now
        guard isForced || phase != transfer.status.phase || now - transfer.reportedAt >= 0.1 else { return }
        transfer.status.phase = phase
        transfer.status.bytesPerSecond = phase == .running ? transfer.pace.bytesPerSecond(at: now) : nil
        transfer.reportedAt = now
        // 补收的不占位，也不显示进度。
        guard transfer.copiedAt == nil else { return }
        emitter.yield(.transfer(transfer.status))
        guard phase == .running, isForced || now - transfer.toldAt >= 0.25 else { return }
        transfer.toldAt = now
        tellSender(of: transfer)
    }

    /// 上次没传完就退出时留下的临时文件。
    func discardUnfinishedFiles() {
        let incoming = incomingDirectory
        // 停在半路的还要接着收。
        let wanted = Set(transfers.values.map(\.folder))
        files.async {
            for url in (try? FileManager.default.contentsOfDirectory(at: incoming, includingPropertiesForKeys: nil)) ?? []
            where !wanted.contains(url.lastPathComponent) { try? FileManager.default.removeItem(at: url) }
        }
    }
}
