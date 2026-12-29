import Foundation

public struct SyncPreferences: Sendable, Equatable {
    /// 本机的复制是否发给其他设备。
    public var sends: Bool
    /// 是否接收其他设备的复制。
    public var receives: Bool
    /// 不超过这个大小的内容自动接收，更大的要用户点一下。
    public var automaticLimit: Int64

    public init(sends: Bool = true, receives: Bool = true, automaticLimit: Int64 = 50 << 20) {
        self.sends = sends
        self.receives = receives
        self.automaticLimit = automaticLimit
    }
}

/// 经过中继传大内容时，是谁让它慢下来的。
public enum SyncSlowness: String, Sendable, Equatable {
    /// 这台电脑的网络。
    case here = "self"
    /// 另一台的网络。
    case there = "peer"
    /// 中继给每个人限了速。
    case limit
}

public struct SyncDeviceStatus: Sendable, Equatable, Identifiable {
    public enum Connection: Sendable, Equatable {
        case offline
        /// 那台设备说过它要停了：退出了应用，或者关了同步。
        case stopped
        /// 刚断开不久，正在重新连；或者刚才还连着，现在问它没有回音。
        case connecting
        case lan
        case tailscale
        /// 经过中继服务器。
        case relay
        /// 连着，但说不准走的是哪种网络，例如别的组网工具。
        case other

        public var isConnected: Bool {
            switch self {
            case .lan, .tailscale, .relay, .other: true
            case .offline, .stopped, .connecting: false
            }
        }
    }

    /// 能不能指定发给它。
    public enum Direct: Sendable, Equatable {
        /// 还没有连上，不知道。
        case unknown
        case ready
        /// 那台设备关了接收。
        case off
        /// 那台设备的版本太旧，不认识。
        case outdated
    }

    public let id: String
    public var name: String
    /// 颜色的编号。没有选过的，是自动分到的那一种。
    public var color: Int
    public var platform: SyncPlatform
    public var connection: Connection
    public var lastSeen: Date?
    public var direct = Direct.unknown
    /// 正在传的内容快不起来的原因，不慢时没有。
    public var slowness: SyncSlowness?

    /// 现在就能发给它。
    public var takesDeliveries: Bool { connection.isConnected && direct == .ready }
}

/// 需要用户处理的问题，一直显示到解决为止。
public enum SyncIssue: Sendable, Equatable {
    /// 本机被其他设备移出了同步。
    case removed
    /// 输入的恢复码已经更换。
    case outdatedCode
    /// 用恢复码加入时，其他设备上的人没有同意。
    case declined
    /// macOS「本地网络」权限被拒绝。
    case localNetworkDenied
    case cannotListen
    /// 名单或钥匙存不进磁盘、钥匙串。这次运行期间照常同步，并且一直在重试。
    case cannotSave
}

public struct SyncStatus: Sendable, Equatable {
    public var isConfigured = false
    public var isRunning = false
    /// 用恢复码加入后，还没有连上过任何设备。
    public var isLookingForDevices = false
    public var deviceID = ""
    public var deviceName = ""
    public var deviceColor = 0
    public var devices: [SyncDeviceStatus] = []
    public var issues: [SyncIssue] = []
    public var port: UInt16?
    /// 其他设备手动添加本机时可以输入的地址。
    public var addresses: [String] = []
    public var relay = SyncRelayStatus()
    /// 这台电脑连着网络。
    public var hasNetwork = true
    /// 想加入的新设备，要用户在这里同意或拒绝。
    public var joinRequests: [SyncJoinRequest] = []
    /// 本机正等着其他设备上的人同意。
    public var joinWaits: [SyncJoinWait] = []
    /// 给出去、还没有人用的连接码。
    public var invite: SyncOpenInvite?

    public init() {}
}

/// 一次性的提示。
public enum SyncNotice: Sendable, Equatable {
    case deviceJoined(name: String)
    case deviceLeft(name: String)
    /// 通用剪贴板、远程桌面之类的工具也在搬运剪贴板。
    case anotherToolIsCarrying
    case sendingPaused
    case peerNeedsUpgrade(name: String)
    /// 只能走中继，而这份内容太大，没有接收。
    case tooLargeForRelay(name: String, limit: Int64)
    /// 中继快到期了，或者刚到期。每个到期时间各说一次。
    case relayPlan(SyncRelayPlan)
}

public struct SyncClipSummary: Sendable, Equatable {
    public enum Kind: Sendable, Equatable {
        case text, image
        case files(names: [String], count: Int)
    }

    public let kind: Kind
    public let size: Int64
}

/// 太大、没有自动接收的内容，等用户决定。
public struct SyncOffer: Sendable, Equatable, Identifiable {
    public let id: SyncTimestamp
    public let origin: SyncClipOrigin
    public let summary: SyncClipSummary
    /// 今天剩下的流量传不完，剩下的恢复后接着传。
    public var exceedsToday = false
}

public struct SyncTransferStatus: Sendable, Equatable, Identifiable {
    public enum Phase: Sendable, Equatable {
        case running
        /// 对方不在线，连上后继续。
        case waiting
        /// 今天的流量用完了，恢复后自动接着传。
        case paused
        case finished
        case cancelled
        case failed(SyncError)
    }

    public let id: SyncTimestamp
    public let origin: SyncClipOrigin
    public let summary: SyncClipSummary
    public var completed: Int64
    /// 最近的速度。刚开始、或者没在传的时候说不准，是 nil。
    public var bytesPerSecond: Int64?
    public var phase: Phase
    /// 由用户点了「接收」。
    public let isRequested: Bool
    /// 另一台设备上的人指定发到这里来的。
    public var isDirect = false
    /// 今天剩下的流量传不完，剩下的恢复后接着传。
    public var exceedsToday = false
}

/// 指定发给一台设备的内容，现在怎么样了。
public struct SyncDeliveryStatus: Sendable, Equatable, Identifiable {
    public enum Phase: Sendable, Equatable {
        case running
        /// 对方刚断开，连上后继续。
        case waiting
        /// 今天的流量用完了，恢复后自动接着传。
        case paused
        /// 对方已经收全。
        case delivered
        /// 对方关了接收。
        case declined
        case cancelled
        case cancelledByPeer
        /// `.closed` 是对方不在线，`.sourceUnavailable` 是原文件变了或不在了。
        case failed(SyncError)
    }

    /// 发送时由界面层给的编号。
    public let id: UUID
    public let deviceID: String
    /// 要另外传的字节数。很小的内容一次就到，是 0。
    public var total: Int64 = 0
    public var completed: Int64 = 0
    public var bytesPerSecond: Int64?
    public var phase = Phase.running
    /// 今天剩下的流量传不完，剩下的恢复后接着传。
    public var exceedsToday = false

    public init(id: UUID, deviceID: String) {
        (self.id, self.deviceID) = (id, deviceID)
    }
}

/// 正在等待配对的设备。
public struct SyncNearbyDevice: Sendable, Equatable, Identifiable {
    public let id: String
    public let name: String
    public let platform: SyncPlatform

    package init(id: String, name: String, platform: SyncPlatform) { (self.id, self.name, self.platform) = (id, name, platform) }
}

public enum SyncPairingFailure: Sendable, Equatable {
    case cannotConnect
    case cancelledByPeer
    case expired
    /// 10 分钟内失败次数太多。
    case tooManyAttempts
    case connectionLost
    /// 中继上没有这个连接码：输错了、用过了、过期了，或者给出它的电脑没有联网。
    case unknownInvite
}

public enum SyncPairingState: Sendable, Equatable {
    case idle
    /// 窗口已打开，等另一台设备来连。
    case hosting(until: Date)
    case connecting
    /// 两边核对 6 位数字。
    case verifying(digits: String, deviceName: String, platform: SyncPlatform, confirmed: Bool)
    case finished(deviceName: String)
    case failed(SyncPairingFailure)
}

public enum SyncEvent: Sendable {
    case status(SyncStatus)
    case notice(SyncNotice)
    case clip(SyncIncomingClip)
    case offer(SyncOffer)
    /// 有了更新的复制，或内容已经开始接收，之前的卡片可以收起。
    case offerWithdrawn(SyncTimestamp)
    case transfer(SyncTransferStatus)
    case delivery(SyncDeliveryStatus)
    case pairing(SyncPairingState)
    case nearby([SyncNearbyDevice])
}
