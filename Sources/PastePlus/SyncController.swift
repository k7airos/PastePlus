import AppKit
import Combine
import CryptoKit
import IOKit
import PastePlusCore
import PastePlusSync
import SystemConfiguration

/// 把同步引擎接到应用上：剪贴板、历史、设置页和屏幕角落的提示都通过它。
///
/// 没有开始同步的用户不会创建引擎：不读钥匙串、不监听端口，也不弹任何权限框。
@MainActor
final class SyncController: ObservableObject {
    static let shared = SyncController()

    @Published private(set) var status = SyncStatus()
    @Published private(set) var pairing = SyncPairingState.idle
    @Published private(set) var nearby: [SyncNearbyDevice] = []
    /// 同步打不开的原因，多半是钥匙串拒绝了访问。
    @Published private(set) var failure: String?

    let hud = SyncHUDController()

    /// 有内容正在设备之间走，设置页里的连线据此画出来。
    let pulses = PassthroughSubject<SyncPulse, Never>()
    private var lastPulses: [String: TimeInterval] = [:]

    /// 剪贴板上现在这份内容的指纹。
    private struct Current {
        let fingerprint: String
        let changeCount: Int
        let isFormatted: Bool
    }

    private weak var appState: AppState?
    private var engine: SyncEngine?
    private var opening: Task<SyncEngine, Error>?
    private var current: Current?
    /// `current` 记进历史后的内容哈希，用来看那条记录还在不在。没能记进去的为 nil。
    private var recorded: (fingerprint: String, hash: Task<String?, Never>)?
    private var sharing: Task<ClipboardSource?, Never>?
    private var shareNumber = 0
    private var publishedNumber = 0
    /// 发出去的复制在历史里的指纹。其他设备错过了、回头来补收时，靠它找到那条记录。
    private var published: [(id: SyncTimestamp, hash: Task<String?, Never>)] = []
    private var recording: Task<Void, Never>?
    /// 正在接收的内容，包括刚开始、还没在历史里占位的。
    private var incoming: [SyncTimestamp: IncomingTransfer] = [:]
    private var activity: NSObjectProtocol?
    private var historyWatch: AnyCancellable?

    private init() {
        hud.onAccept = { [weak self] in self?.engine?.acceptOffer($0) }
        hud.onDismiss = { [weak self] in self?.engine?.dismissOffer($0) }
        hud.onCancel = { [weak self] in self?.engine?.cancelTransfer($0) }
        hud.onCancelDelivery = { [weak self] in self?.cancel($0) }
        OutgoingDeliveries.shared.onFinish = { DeviceBar.shared.didFinish($0) }
        OutgoingDeliveries.shared.onPause = { [hud] in hud.didPause($0) }
    }

    nonisolated private static var directory: URL { AppPaths.supportDirectory.appendingPathComponent("Sync", isDirectory: true) }

    private var settings: SyncSettings { appState?.settings.sync ?? .default }

    // MARK: - 启停

    func configure(appState: AppState) {
        self.appState = appState
        NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { _ in
            Task { @MainActor in SyncController.shared.engine?.refreshConnections() }
        }
        keepReceivedFilesTidy(with: appState)
        guard FileManager.default.fileExists(atPath: Self.directory.appendingPathComponent("sync-state.json").path) else { return }
        withEngine { [weak self] engine in
            if self?.settings.isEnabled == true { engine.start() }
        }
    }

    func settingsDidChange() {
        guard let engine else { return }
        engine.update(preferences: preferences)
        settings.isEnabled ? engine.start() : engine.stop()
    }

    /// 退出应用前调用。
    func shutDown() {
        engine?.stop()
    }

    private var preferences: SyncPreferences {
        SyncPreferences(
            sends: settings.sendsClipboard, receives: settings.receivesClipboard,
            automaticLimit: Int64(settings.automaticLimitMB) << 20
        )
    }

    /// 引擎要读钥匙串，可能弹出授权框，所以放在后台打开。
    private func withEngine(_ action: @escaping @MainActor (SyncEngine) -> Void) {
        if let engine { return action(engine) }
        Task {
            do {
                let opening = opening ?? Self.open(preferences)
                self.opening = opening
                let engine = try await opening.value
                if self.engine == nil {
                    self.engine = engine
                    failure = nil
                    listen(to: engine)
                }
                action(engine)
            } catch {
                opening = nil
                failure = error.localizedDescription
                DiagnosticLogger.error(.sync, "engine unavailable: \(error.localizedDescription)")
            }
        }
    }

    private static func open(_ preferences: SyncPreferences) -> Task<SyncEngine, Error> {
        var secrets: SyncSecretStore = SyncKeychainStore()
        #if PASTEPLUS_DEBUG_TOOLS
        if DebugDataDirectory.isIsolated {
            secrets = SyncDebugSecretStore(file: directory.appendingPathComponent("debug-secrets.json"))
        }
        #endif
        var configuration = SyncEngine.Configuration(
            directory: directory, secrets: secrets, deviceName: computerName, host: hostID, preferences: preferences
        )
        configuration.log = { DiagnosticLogger.info(.sync, $0) }
        configuration.isOnClipboard = { await shared.holds($0) }
        configuration.recall = { await shared.recall($0) }
        #if PASTEPLUS_DEBUG_TOOLS
        if DebugToolsSession.syncLoopbackOnly {
            configuration.isLoopbackOnly = true
            configuration.port = 0
            // 互相不知道地址，只能经过中继连上，用来检查那时的样子。
            configuration.sharesAddresses = ProcessInfo.processInfo.environment["PASTEPLUS_SYNC_RELAY_ONLY"] == nil
        }
        #endif
        let ready = configuration
        return Task.detached(priority: .userInitiated) { try SyncEngine(configuration: ready) }
    }

    /// 「系统设置 → 通用 → 关于」里的电脑名称。
    static var computerName: String {
        SCDynamicStoreCopyComputerName(nil, nil) as String? ?? Host.current().localizedName ?? "Mac"
    }

    /// 主板编号的哈希，用来发现这份数据是迁移助理从另一台电脑搬过来的。
    private static var hostID: String {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPlatformExpertDevice"))
        defer { IOObjectRelease(service) }
        let uuid = IORegistryEntryCreateCFProperty(service, kIOPlatformUUIDKey as CFString, kCFAllocatorDefault, 0)?
            .takeRetainedValue() as? String ?? "unknown"
        return SHA256.hash(data: Data("pasteplus-host|\(uuid)".utf8)).prefix(8).map { String(format: "%02x", $0) }.joined()
    }

    private func listen(to engine: SyncEngine) {
        Task { [weak self] in
            for await event in engine.events { await self?.handle(event) }
        }
    }

    // MARK: - 引擎的消息

    private func handle(_ event: SyncEvent) async {
        switch event {
        case let .status(status):
            let before = self.status.joinRequests
            self.status = status
            for request in status.joinRequests where !before.contains(where: { $0.id == request.id }) { announce(request) }
            for request in before where !status.joinRequests.contains(where: { $0.id == request.id }) {
                hud.messages.first { $0.title == Self.title(of: request) }.map(hud.dismiss)
            }
            SyncDeviceDirectory.shared.update(status)
            updateActivity()
        case let .pairing(state): pairing = state
        case let .nearby(devices): nearby = devices
        case let .clip(clip): await receive(clip)
        case let .offer(offer): hud.add(offer)
        case let .offerWithdrawn(id): hud.removeOffer(id)
        case let .transfer(status):
            hud.update(status)
            follow(status)
        case let .notice(notice): show(notice)
        case let .delivery(status): OutgoingDeliveries.shared.handle(status)
        }
    }

    /// 有设备连着时不让系统把后台应用的计时器和网络放慢（App Nap），但不妨碍电脑睡眠。
    private func updateActivity() {
        let isConnected = status.devices.contains { $0.connection.isConnected || $0.connection == .connecting }
        if isConnected, activity == nil {
            activity = ProcessInfo.processInfo.beginActivity(
                options: .userInitiatedAllowingIdleSystemSleep, reason: "Realtime clipboard sync"
            )
        } else if !isConnected, let activity {
            ProcessInfo.processInfo.endActivity(activity)
            self.activity = nil
        }
    }

    private static func title(of request: SyncJoinRequest) -> String {
        L("“\(request.name)”想加入同步", "“\(request.name)” wants to join sync")
    }

    private func announce(_ request: SyncJoinRequest) {
        hud.show(
            Self.title(of: request),
            detail: L("是你在操作的话，请到设置里核对数字并同意。", "If this is you, compare the numbers in Settings and allow it."),
            symbol: "laptopcomputer", action: .openSettings
        )
    }

    private func show(_ notice: SyncNotice) {
        switch notice {
        case let .tooLargeForRelay(name, limit):
            hud.show(
                L("“\(name)”复制的内容太大，没有接收", "A copy on “\(name)” was too large to receive"),
                detail: L(
                    "不在同一 Wi-Fi 时，一次最多传 \(limit >> 20) MB。连同一个 Wi-Fi 后再复制一次。",
                    "On different networks, one copy can be up to \(limit >> 20) MB. Copy it again once both computers are on the same network."
                ),
                symbol: "exclamationmark.triangle"
            )
        case let .deviceJoined(name):
            hud.show(
                L("“\(name)”加入了同步", "“\(name)” joined sync"),
                detail: L("如果不是你添加的，请在设置里移除它。", "If this wasn't you, remove it in Settings."),
                symbol: "laptopcomputer", action: .openSettings
            )
        case let .deviceLeft(name):
            hud.show(L("“\(name)”退出了同步", "“\(name)” left sync"), symbol: "laptopcomputer")
        case .anotherToolIsCarrying:
            hud.show(
                L("还有别的工具在同步剪贴板", "Another tool is also syncing the clipboard"),
                detail: L(
                    "通用剪贴板、远程桌面等和 PastePlus 同时开着时，可能用旧内容盖掉新内容，建议只留一个。",
                    "Universal Clipboard, remote desktop and similar tools can overwrite newer content. Keep only one."
                ),
                symbol: "exclamationmark.triangle"
            )
        case .sendingPaused:
            hud.show(
                L("剪贴板变化太频繁，暂停发送 1 分钟", "Too many clipboard changes; sending is paused for 1 minute"),
                symbol: "stop.circle"
            )
        case let .peerNeedsUpgrade(name):
            hud.show(
                L("“\(name)”的 PastePlus 版本不同，请更新到最新版", "“\(name)” runs a different PastePlus version. Please update."),
                symbol: "square.and.arrow.down"
            )
        case let .relayPlan(plan):
            let name = SyncMarket.name(of: status.relay)
            // 上一次说的还没有人看到，已经过时了。
            hud.messages.filter { $0.symbol == "storefront" }.forEach(hud.dismiss)
            hud.show(
                L("\(name)：\(SyncMarket.describe(plan))", "\(name): \(SyncMarket.describe(plan))"),
                detail: plan.isOver
                    ? L("同一 Wi-Fi 下照常同步。想在别处也能用，可以续上，或者自己搭服务器。",
                        "Sync still works on the same network. To use it anywhere, renew or host your own server.")
                    : L("到期以后，同一 Wi-Fi 下照常同步。", "After that, sync still works on the same network."),
                symbol: "storefront", action: .openSettings
            )
        }
    }

    // MARK: - 发出本机的复制

    /// 是否要把本机的复制告诉引擎。关闭了「发送」时也要告诉，引擎靠它判断先后。
    var tracksClipboard: Bool { status.isRunning && !status.devices.isEmpty }

    /// 有设备正等着接收。
    var isLive: Bool {
        status.isRunning && settings.sendsClipboard && status.devices.contains { $0.connection.isConnected }
    }

    #if PASTEPLUS_DEBUG_TOOLS
    /// 自动测试时没有人动键盘鼠标，由测试脚本说明人在做什么。
    var debugPresence: SyncPresence?
    private var debugHoldsDeliveries = false
    #endif

    /// - Parameter payload: 记进历史的样子。
    /// - Returns: 内容其实是别的设备复制、被其他工具搬到这里来的话，是在那台设备上的来源。
    func share(
        _ content: SyncClipContent, recordedAs payload: ClipboardPayload, changeCount: Int, presence: SyncPresence, source: ClipboardSource
    ) -> Task<ClipboardSource?, Never>? {
        guard let engine else { return nil }
        let capturedAt = SyncClock.now
        shareNumber += 1
        let (number, previous) = (shareNumber, sharing)
        let preparing = Task.detached(priority: .userInitiated) {
            try SyncLocalClip.prepare(
                ClipboardSyncContent.prepared(content), presence: presence, capturedAt: capturedAt,
                application: source.applicationName, applicationID: source.applicationBundleIdentifier
            )
        }
        let task = Task<ClipboardSource?, Never> {
            let clip: SyncLocalClip?
            do {
                clip = try await preparing.value
            } catch {
                explain(error)
                return nil
            }
            _ = await Self.settle(previous)
            // 前面的等不及了先走：等它终于准备好，已经不是最新的，不再发。
            guard let clip, number > publishedNumber else { return nil }
            publishedNumber = number
            current = Current(
                fingerprint: clip.fingerprint, changeCount: changeCount, isFormatted: content.html != nil || content.rtf != nil
            )
            let hash = contentHash(of: payload)
            recorded = (clip.fingerprint, hash)
            let publication = await engine.publish(clip)
            if let id = publication.id { published = published.suffix(49) + [(id, hash)] }
            if publication.isSent {
                for device in status.devices where device.connection.isConnected { pulses.send(SyncPulse(deviceID: device.id, isOutgoing: true)) }
            }
            return publication.origin?.source
        }
        sharing = task
        return task
    }

    private func contentHash(of payload: ClipboardPayload) -> Task<String?, Never> {
        let limits = settingsLimits
        return Task.detached(priority: .utility) { try? ClipboardRecordFactory.record(from: payload, limits: limits).contentHash }
    }

    private var settingsLimits: ClipboardHistoryLimits { appState?.settings.historyLimits ?? .default }

    /// 有设备错过了这次复制，现在来补收。已经从历史里删掉的就不给了。
    private func recall(_ id: SyncTimestamp) async -> SyncLocalClip? {
        guard let hash = await published.first(where: { $0.id == id })?.hash.value,
              let record = await appState?.fetchRecord(contentHash: hash) else { return nil }
        return try? await Self.clip(from: record, presence: .away)
    }

    /// 历史里的一条记录。要读图片和文件，在后台进行。
    nonisolated private static func clip(from record: ClipboardRecord, presence: SyncPresence) async throws -> SyncLocalClip? {
        try await Task.detached(priority: .userInitiated) {
            try SyncLocalClip.prepare(
                ClipboardSyncContent.prepared(ClipboardSyncContent.outgoing(record)), presence: presence, capturedAt: SyncClock.now,
                application: record.sourceApplicationName, applicationID: record.sourceApplicationBundleIdentifier
            )
        }.value
    }

    /// 剪贴板上现在是不是这份内容，历史里也还有。历史里已经删掉的要再收一次，不然能粘贴却找不到。
    private func holds(_ fingerprint: String) async -> Bool {
        let clipboard = ClipboardCoordinator.shared
        clipboard.checkNow()
        _ = await Self.settle(sharing)
        if let current, current.changeCount == clipboard.pasteboard.changeCount {
            guard current.fingerprint == fingerprint else { return false }
            return await isStillRecorded(fingerprint)
        }
        guard let content = clipboard.unsharedContent else { return false }
        return await Task.detached(priority: .userInitiated) {
            let clip = try? SyncLocalClip.prepare(
                ClipboardSyncContent.prepared(content), presence: .away, capturedAt: SyncClock.now, application: nil
            )
            return clip?.fingerprint == fingerprint
        }.value
    }

    /// 暂停记录，或者本来就没能记进去的，再收一次也不会有，算作还在。
    private func isStillRecorded(_ fingerprint: String) async -> Bool {
        guard let appState, !appState.settings.isMonitoringPaused,
              let recorded, recorded.fingerprint == fingerprint, let hash = await recorded.hash.value else { return true }
        return await appState.fetchRecord(contentHash: hash) != nil
    }

    private func explain(_ error: Error) {
        guard isLive else { return }
        let detail = switch error as? SyncError {
        case .tooLarge: L("一次最多同步 2000 个文件和文件夹。", "Up to 2,000 files and folders can be synced at once.")
        default: L("文件读不出来，可能没有访问权限。", "The files can't be read. Check access permissions.")
        }
        hud.show(L("这次复制没有发给其他设备", "This copy wasn't sent to your other devices"), detail: detail, symbol: "exclamationmark.triangle")
    }

    /// 等前面的处理完，但最多等一秒：读文件时系统可能弹出授权框，没人理会时不能让后面的一直卡着。
    static func settle(_ task: Task<ClipboardSource?, Never>?) async -> ClipboardSource? {
        guard let task else { return nil }
        let waiter = Waiter()
        return await withCheckedContinuation { continuation in
            waiter.continuation = continuation
            Task { waiter.finish(await task.value) }
            Task {
                try? await Task.sleep(for: .seconds(1))
                waiter.finish(nil)
            }
        }
    }

    @MainActor
    private final class Waiter {
        var continuation: CheckedContinuation<ClipboardSource?, Never>?

        func finish(_ value: ClipboardSource?) {
            continuation?.resume(returning: value)
            continuation = nil
        }
    }

    // MARK: - 发给指定的设备

    /// 可以指定发送的设备，能收到的排在前面。没有加入同步，或者关掉了同步时是空的，界面上也就没有任何入口。
    var deliveryTargets: [SyncDeviceStatus] {
        guard status.isRunning else { return [] }
        return status.devices.filter(\.takesDeliveries) + status.devices.filter { !$0.takesDeliveries }
    }

    /// 把历史里的内容发给一台设备。先发旧的，最后到的、能直接粘贴的就是最新的一条。
    @discardableResult
    func send(_ records: [ClipboardRecord], to device: String) -> OutgoingDelivery {
        let records = records.stableSorted { $0.createdAt < $1.createdAt }
        let delivery = OutgoingDelivery(records, to: device)
        OutgoingDeliveries.shared.add(delivery)
        #if PASTEPLUS_DEBUG_TOOLS
        if debugHoldsDeliveries { return delivery }
        #endif
        Task {
            for record in records {
                // 图片要先读进内存，一次只准备几份。
                while delivery.isBusy { try? await Task.sleep(for: .milliseconds(60)) }
                guard let token = delivery.token(for: record.id), delivery.unfinishedTokens.contains(token) else { continue }
                do {
                    guard let engine else { throw SyncError.closed }
                    let clip = try await Self.clip(from: record, presence: .acting)
                    guard delivery.unfinishedTokens.contains(token) else { continue }
                    guard let clip else { throw SyncError.sourceUnavailable }
                    delivery.markStarted(token)
                    engine.deliver(clip, to: device, as: token)
                    pulses.send(SyncPulse(deviceID: device, isOutgoing: true))
                } catch {
                    OutgoingDeliveries.shared.fail(token, error)
                }
            }
        }
        return delivery
    }

    func cancel(_ delivery: OutgoingDelivery) {
        for token in delivery.unfinishedTokens {
            engine?.cancelDelivery(token)
            // 还没交给引擎的，由这里收尾。
            OutgoingDeliveries.shared.cancel(token)
        }
    }

    // MARK: - 收到其他设备的复制

    private func receive(_ clip: SyncIncomingClip) async {
        guard let engine else { return }
        pulse(from: clip.origin.deviceID)
        if !clip.content.files.isEmpty { Task { await measureReceivedFiles() } }
        // 错过之后补收的只进历史，剪贴板不动。
        guard clip.copiedAt == nil else { return record(clip) }
        let isReady = await write(clip, from: engine)
        hud.didReceive(clip, isOnClipboard: isReady)
        if clip.isDirect { hud.announce(clip, isOnClipboard: isReady) }
        record(clip)
    }

    /// - Returns: 现在能不能直接粘贴。已经有更新的复制时不写。
    private func write(_ clip: SyncIncomingClip, from engine: SyncEngine) async -> Bool {
        let clipboard = ClipboardCoordinator.shared
        var deadline = SyncClock.now + 3
        while SyncClock.now < deadline {
            // 本机刚刚也有复制、还没轮到处理的，先处理完，再比较哪一份更新。
            clipboard.checkNow()
            _ = await Self.settle(sharing)
            let number = shareNumber
            guard await engine.isCurrent(clip.id) else { return false }
            if clipboard.isAboutToPaste {
                // 正从历史粘贴：这时换掉内容，粘贴出去的就不是用户选的那条。
                deadline = SyncClock.now + 3
            } else if shareNumber == number, !clipboard.hasUnseenChange, write(clip) {
                return true
            }
            try? await Task.sleep(for: .milliseconds(50))
        }
        DiagnosticLogger.warn(.sync, "clipboard write failed")
        return false
    }

    private func write(_ clip: SyncIncomingClip) -> Bool {
        let clipboard = ClipboardCoordinator.shared
        let isFormatted = clip.content.html != nil || clip.content.rtf != nil
        // 已经是同一份内容就不动它，免得惊动其他盯着剪贴板的工具。
        if let current, current.fingerprint == clip.fingerprint, current.changeCount == clipboard.pasteboard.changeCount,
           current.isFormatted || !isFormatted {
            return true
        }
        guard let changeCount = clipboard.writeFromOtherDevice(ClipboardSyncContent.pasteboardItems(for: clip.content)) else { return false }
        current = Current(fingerprint: clip.fingerprint, changeCount: changeCount, isFormatted: isFormatted)
        return true
    }

    /// 记进本机历史，来源是那台设备和当时在用的应用。一条一条来，不和本机的复制抢位置。
    private func record(_ clip: SyncIncomingClip) {
        // 有人指定发到这里来的，暂停记录时也要记下，不然找不到。
        guard let appState, clip.isDirect || !appState.settings.isMonitoringPaused else {
            DiagnosticLogger.info(.sync, "received \(clip.content.kind) not added to history: recording is paused")
            return forget(clip.id)
        }
        guard let payload = ClipboardSyncContent.payload(for: clip.content) else {
            DiagnosticLogger.warn(.sync, "received \(clip.content.kind) not added to history: unreadable")
            return forget(clip.id)
        }
        let transfer = incoming[clip.id]
        transfer?.hasArrived = true
        let previous = recording
        let saving = Task {
            await previous?.value
            return await appState.insertClipboardPayload(
                payload, source: clip.origin.source, replacing: transfer?.item, copiedAt: clip.copiedAt
            )
        }
        if clip.fingerprint == current?.fingerprint { recorded = (clip.fingerprint, Task { await saving.value?.contentHash }) }
        recording = Task {
            let saved = await saving.value
            if saved == nil { DiagnosticLogger.warn(.sync, "received \(clip.content.kind) not added to history: rejected or save failed") }
            if saved != nil, clip.copiedAt != nil { hud.didCatchUp(with: clip.origin.deviceID) }
            guard transfer != nil else { return }
            Task {
                // 下拉面板稍后才读到这条记录，占位的卡片多留一会儿，中间不出现空档。
                if saved != nil { try? await Task.sleep(for: .seconds(1)) }
                forget(clip.id)
            }
        }
    }

    // MARK: - 还没传完的内容

    /// 一开始传就在历史里放一张锁着的卡片，传完后原地换成真正的记录。
    private func follow(_ status: SyncTransferStatus) {
        switch status.phase {
        case .running, .waiting, .paused:
            if status.phase == .running { pulse(from: status.origin.deviceID) }
            if let transfer = incoming[status.id] {
                transfer.status = status
                return
            }
            guard let appState, status.isDirect || !appState.settings.isMonitoringPaused else { return }
            let transfer = IncomingTransfer(status)
            incoming[status.id] = transfer
            Task {
                // 一眨眼就传完的不占位，免得闪一下。
                try? await Task.sleep(for: .milliseconds(300))
                if incoming[status.id] === transfer, !transfer.hasArrived { appState.incomingItems.append(transfer.item) }
            }
        case .finished: break
        case .cancelled, .failed: forget(status.id)
        }
    }

    /// 大内容传着的时候进度一秒报告好几次，点隔一会儿走一趟就够了。
    private func pulse(from device: String) {
        let now = SyncClock.now
        guard now - (lastPulses[device] ?? 0) > 0.9 else { return }
        lastPulses[device] = now
        pulses.send(SyncPulse(deviceID: device, isOutgoing: false))
    }

    private func forget(_ id: SyncTimestamp) {
        guard let transfer = incoming.removeValue(forKey: id) else { return }
        appState?.incomingItems.removeAll { $0.id == transfer.item.id }
    }

    func transfer(of item: IncomingHistoryItem) -> IncomingTransfer? { incoming.values.first { $0.item.id == item.id } }

    func cancelTransfer(of item: IncomingHistoryItem) {
        if let id = transfer(of: item)?.status.id { engine?.cancelTransfer(id) }
    }

    // MARK: - 设置页

    var recoveryCode: String? { engine?.recoveryCode }

    // MARK: - 收到的文件

    nonisolated static let receivedFiles = SyncReceivedFiles(in: directory)

    /// 收到的文件一共占了多少，0 表示一个也没有。
    @Published private(set) var receivedSize: Int64 = 0

    func measureReceivedFiles() async {
        let size = await Task.detached(priority: .utility) { Self.receivedFiles.size }.value
        if size != receivedSize { receivedSize = size }
    }

    /// 收到的文件跟着历史走：启动后、每小时，以及历史变少时各清理一次。关掉同步以后也一样。
    private func keepReceivedFilesTidy(with appState: AppState) {
        historyWatch = appState.$historyUsage.map(\.recordCount)
            .scan((0, 0)) { ($0.1, $1) }
            .filter { $0.1 < $0.0 }
            .debounce(for: .seconds(2), scheduler: DispatchQueue.main)
            .sink { [weak self] _ in Task { await self?.tidyReceivedFiles() } }
        Task { [weak self] in
            try? await Task.sleep(for: .seconds(30))
            while let self {
                await self.tidyReceivedFiles()
                try? await Task.sleep(for: .seconds(3600))
            }
        }
    }

    func tidyReceivedFiles() async {
        let files = Self.receivedFiles
        // 说不准哪些还要用的时候，这次先不清理。
        guard !files.isEmpty, let history = await appState?.historyFiles() else { return await measureReceivedFiles() }
        // 卡片删了，文件可能还在剪贴板上等着粘贴。
        let copied = ClipboardCoordinator.shared.pasteboard
            .readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        let use = SyncReceivedFiles.Use(history: history.all + copied, favorites: history.favorites)
        await Task.detached(priority: .utility) { files.clean(keeping: use) }.value
        await measureReceivedFiles()
    }

    #if PASTEPLUS_DEBUG_TOOLS
    /// 隔离运行时找不到附近的电脑，放一台假的进来看样子。
    func debugNearby(_ devices: [SyncNearbyDevice]) { nearby = devices }

    /// 检查界面时放几台假设备进来，发送不经过引擎，进度由检查脚本给。
    func debugDevices(_ devices: [SyncDeviceStatus]) {
        debugHoldsDeliveries = true
        var status = status
        (status.isRunning, status.devices) = (true, devices)
        self.status = status
        SyncDeviceDirectory.shared.update(status)
    }
    #endif

    func createSpace() {
        turnOn()
        withEngine { $0.createSpace() }
    }

    /// 等另一台电脑来，同时也找它：两台都这样做，点哪一台都行。已经有设备的只能等，免得两组混在一起。
    func meetAnotherComputer() {
        turnOn()
        withEngine { [weak self] engine in
            engine.createSpace()
            engine.openPairingWindow()
            if self?.status.devices.isEmpty == true { engine.browseForNearbyDevices(true) }
        }
    }

    /// 不加了。给出去的连接码也作废。
    func stopMeeting() {
        engine?.browseForNearbyDevices(false)
        engine?.withdrawInvite()
        engine?.cancelPairing()
    }

    var relaySettings: SyncRelaySettings? { engine?.relaySettings }

    /// 先问过服务器，它说行才保存。
    /// - Returns: 没有成功的原因。
    func useRelay(address: String, code: String, isRenewal: Bool = false) async -> SyncRelayStatus.Problem? {
        await engine?.useRelay(address: address, code: code, isRenewal: isRenewal)
    }

    func startTrial() async -> SyncRelayStatus.Problem? {
        guard let address = SyncMarket.officialAddress else { return .trialUnavailable }
        return await engine?.startTrial(at: address)
    }

    /// 停用，其他设备也跟着停用。官方的留着上网卡，之后点一下就能重新开启。
    func leaveRelay() { setRelay(address: "", code: SyncMarket.isOfficial(status.relay.address) ? relaySettings?.code ?? "" : "") }

    func resumeRelay() async -> SyncRelayStatus.Problem? {
        guard let address = SyncMarket.officialAddress else { return .unreachable }
        return await useRelay(address: address, code: relaySettings?.code ?? "")
    }

    /// 不先问服务器。
    func setRelay(address: String, code: String) { engine?.setRelay(address: address, code: code) }

    /// 给不在同一 Wi-Fi 的电脑一个连接码。要先连着服务器。
    func createInvite() { engine?.createInvite() }

    func withdrawInvite() { engine?.withdrawInvite() }

    func join(with invite: SyncInvite) {
        turnOn()
        withEngine { $0.join(with: invite) }
    }

    func answer(_ request: SyncJoinRequest, approves: Bool) { engine?.answerJoinRequest(request.id, approves: approves) }

    /// - Parameters:
    ///   - address: 不在同一局域网时，另一台设备的地址。
    ///   - relay: 两台连不上彼此时要经过的中继服务器。
    func joinSpace(recoveryCode: String, address: SyncEndpoint?, relay: (address: String, code: String)? = nil) throws {
        _ = try SyncSpaceKey(recoveryCode: recoveryCode)
        turnOn()
        withEngine { engine in
            try? engine.joinSpace(recoveryCode: recoveryCode, relay: relay)
            if let address { engine.connect(to: address) }
        }
    }

    private func turnOn() {
        if !settings.isEnabled { appState?.updateSettings { $0.sync.isEnabled = true } }
    }

    func leaveSpace() { engine?.leaveSpace() }

    func connect(to endpoint: SyncEndpoint) { engine?.connect(to: endpoint) }

    func rename(device id: String, to name: String) { engine?.rename(device: id, to: name) }

    func setColor(_ color: Int, of id: String) { engine?.setColor(color, of: id) }

    func watchConnections(_ isWatched: Bool) { engine?.watchConnections(isWatched) }

    func remove(device id: String) { engine?.remove(device: id) }

    func openPairingWindow() { engine?.openPairingWindow() }

    func cancelPairing() { engine?.cancelPairing() }

    func confirmPairing(matches: Bool) { engine?.confirmPairing(matches: matches) }

    func browseForNearbyDevices(_ enabled: Bool) {
        if !enabled, engine == nil { return }
        withEngine { $0.browseForNearbyDevices(enabled) }
    }

    func pair(withNearby id: String) {
        turnOn()
        withEngine { $0.pair(withNearby: id) }
    }

    func pair(at endpoint: SyncEndpoint) {
        turnOn()
        withEngine { $0.pair(at: endpoint) }
    }
}
