import CryptoKit
import Foundation

/// 中继服务器的地址。只接受加密的连接，自己家里的地址除外：内容本来就是端到端加密的，但准入码不能明文走公网。
public struct SyncRelayAddress: Equatable, Sendable {
    public let host: String
    public let port: UInt16
    public let isSecure: Bool

    /// 接受 `relay.example.com`、`https://relay.example.com:8443`、`ws://192.168.1.5:8080`。
    public init?(userInput: String) {
        var text = userInput.trimmingCharacters(in: .whitespacesAndNewlines)
        var isSecure = true
        if let range = text.range(of: "://") {
            switch text[..<range.lowerBound].lowercased() {
            case "https", "wss": break
            case "http", "ws": isSecure = false
            default: return nil
            }
            text = String(text[range.upperBound...])
        }
        while text.hasSuffix("/") { text.removeLast() }
        // 单独一个 IPv6 地址要写成 [地址]，否则分不清哪一段是端口。
        guard !text.contains("/"), text.hasPrefix("[") || text.filter({ $0 == ":" }).count <= 1 else { return nil }
        let hasPort = text.hasPrefix("[") ? !text.hasSuffix("]") : text.contains(":")
        guard let endpoint = SyncEndpoint(userInput: text), !endpoint.host.contains("%") else { return nil }
        host = endpoint.host.lowercased()
        port = hasPort ? endpoint.port : isSecure ? 443 : 80
        self.isSecure = isSecure
        if !isSecure, ![.loopback, .lan, .overlay, .linkLocal].contains(SyncAddress.kind(of: host)) { return nil }
    }

    private var authority: String {
        let name = host.contains(":") ? "[\(host)]" : host
        return port == (isSecure ? 443 : 80) ? name : "\(name):\(port)"
    }

    /// 给用户看，也用来保存。
    public var text: String { (isSecure ? "https://" : "http://") + authority }

    func url(_ path: String) -> URL? { URL(string: (isSecure ? "wss://" : "ws://") + authority + path) }
}

/// 中继的地址和准入码。整个空间共用一份：在一台设备上填好，其他设备自动跟上。
public struct SyncRelaySettings: Codable, Equatable, Sendable {
    /// 空的表示不用中继。
    public var address: String
    public var code: String
    /// 修改的时间，两边不一致时以较新的为准。
    package var changedAt: Int64
    private var trial: Bool?

    enum CodingKeys: String, CodingKey { case address = "url", code, changedAt = "at", trial }

    package init(address: String, code: String, changedAt: Int64, isTrial: Bool = false) {
        (self.address, self.code, self.changedAt, trial) = (address, code, changedAt, isTrial ? true : nil)
    }

    /// 免费试用领来的。
    package var isTrial: Bool {
        get { trial == true }
        set { trial = newValue ? true : nil }
    }

    /// 买来的上网卡，或者自己的服务器：别的电脑带来的试用不能把它换掉。
    var outranksTrials: Bool { !address.isEmpty && !isTrial }

    var isValid: Bool { code.utf8.count <= 128 && address.utf8.count <= 300 && (address.isEmpty || SyncRelayAddress(userInput: address) != nil) }
}

public struct SyncRelayStatus: Sendable, Equatable {
    public enum Problem: Error, Sendable, Equatable {
        /// 连不上服务器，会一直重试。
        case unreachable
        /// 准入码不对、已停用或已到期。
        case accessDenied
        /// 这个准入码下同时在线的设备太多。
        case tooManyDevices
        /// 服务器登记的域名和填的地址不一样，或两边的版本对不上。
        case incompatible
        /// 服务器正忙。
        case busy
        /// 整台服务器这个月的流量用完了。
        case closed
        /// 试用结束了，或者上网卡到期了。
        case expired
        /// 试用已经用过，或者这台服务器不提供。
        case trialUnavailable
        /// 免费试用的名额满了，过几天会空出来。只在要试用时有。
        case trialsFull
        /// 没有这个连接码。
        case unknownInvite
        /// 已经在用的上网卡，不能拿来给另一张续费。只在续费时有。
        case alreadyUsed

        /// 中继说的原因。被本机的另一条连接顶替，或者以后新增的原因，是 nil。
        init?(reason: String?) {
            switch reason {
            case "access": self = .accessDenied
            case "devices": self = .tooManyDevices
            case "version", "signature": self = .incompatible
            case "busy": self = .busy
            case "closed": self = .closed
            case "expired": self = .expired
            case "trial": self = .trialUnavailable
            case "full": self = .trialsFull
            case "invite": self = .unknownInvite
            case "used": self = .alreadyUsed
            default: return nil
            }
        }
    }

    /// 哪一份流量用完了。文字照常，大内容要等它恢复或直连。
    public enum Exhaustion: Sendable, Equatable {
        case day, month
        /// 整台服务器快到上限了，对谁都只传文字。
        case server
    }

    /// 这个准入码用了多少字节，有几台设备在线。上限为 0 表示不限，或者服务器没有说。
    public struct Usage: Codable, Sendable, Equatable {
        public var day: Int64 = 0
        public var dayLimit: Int64 = 0
        public var month: Int64 = 0
        public var monthLimit: Int64 = 0
        /// 用这个准入码的都算，包括分给别人的。
        public var devices = 0
        public var deviceLimit = 0

        package init() {}

        private enum CodingKeys: CodingKey { case day, dayLimit, month, monthLimit, devices, deviceLimit }

        public init(from decoder: Decoder) throws {
            let values = try decoder.container(keyedBy: CodingKeys.self)
            day = try values.decode(Int64.self, forKey: .day)
            dayLimit = try values.decode(Int64.self, forKey: .dayLimit)
            month = try values.decode(Int64.self, forKey: .month)
            monthLimit = try values.decode(Int64.self, forKey: .monthLimit)
            // 旧的服务器不说这两样。
            devices = try values.decodeIfPresent(Int.self, forKey: .devices) ?? 0
            deviceLimit = try values.decodeIfPresent(Int.self, forKey: .deviceLimit) ?? 0
        }

        var exhaustion: Exhaustion? { monthLimit > 0 && month >= monthLimit ? .month : dayLimit > 0 && day >= dayLimit ? .day : nil }
    }

    public enum State: Sendable, Equatable {
        case off, connecting, online
        case failed(Problem)
    }

    public var state = State.off
    public var address = ""
    /// 架它的人给它起的名字，可能没有。
    public var name = ""
    public var usage = Usage()
    /// 自己的设备里，正连着服务器的那几台，包括这一台。
    public var onlineDevices: [String] = []
    public var exhaustion: Exhaustion?
    /// 用到什么时候。没有期限时是 nil。
    public var plan: SyncRelayPlan?
    /// 这台电脑用过免费试用。
    public var hasTried = false
    /// 停用了，但准入码还留着，可以直接重新开启。
    public var isPaused = false

    public init() {}
}

/// 准入码用到什么时候。
public struct SyncRelayPlan: Codable, Equatable, Sendable {
    /// 1970 年以来的秒数。
    package var until: Int64
    private var trial: Bool?

    package init(until: Int64, isTrial: Bool = false) { (self.until, trial) = (until, isTrial ? true : nil) }

    public var end: Date { Date(timeIntervalSince1970: TimeInterval(until)) }
    public var isTrial: Bool { trial == true }
    public var isOver: Bool { end <= Date() }
}

/// 中继说的「多大以内」。中继看不懂内容，所以由两端自己遵守；不守规矩的，还有限速和每日流量兜底。
package struct SyncRelayLimits: Codable, Equatable, Sendable {
    /// 多大以内自动传。
    package var automatic: Int64 = 10 << 20
    /// 一次复制最大多少。
    package var transfer: Int64 = 100 << 20

    enum CodingKeys: String, CodingKey { case automatic = "auto", transfer }

    package init() {}
}

/// 控制连接上的消息，都是一行 JSON。字段名和 `relay/server.go` 一致。
package struct SyncRelayMessage: Codable, Sendable {
    package struct Claim: Codable, Sendable {
        var key: String
        var device: String
        var sig: String
    }

    package struct Presence: Codable, Sendable {
        var space: Int
        var device: String
    }

    package var type: String
    var v: Int?
    var nonce: String?
    var access: String?
    var id: String?
    var space: Int?
    var device: String?
    var kind: String?
    var token: String?
    var reason: String?
    var spaces: [Claim]?
    var present: [Presence]?
    var limits: SyncRelayLimits?
    var name: String?
    var quota: SyncRelayStatus.Usage?
    var slow: String?
    /// 原来用的准入码。是试用的话，没用完的天数会接上。
    var previous: String?
    /// 用户说了要给原来那个续费。买来的只有这样才会接上：它可能是朋友的，两张并成一张就分不开了。
    var renews: Bool?
    var plan: SyncRelayPlan?

    init(type: String) { self.type = type }
}

package extension SyncSpaceKey {
    /// 登录中继用的签名钥匙。中继只见到公钥，从它推不出空间密钥，也认不出换钥匙前后是同一组设备。
    var relayKey: Curve25519.Signing.PrivateKey {
        // 任意 32 字节都是有效的 Ed25519 私钥。
        try! Curve25519.Signing.PrivateKey(rawRepresentation: derive("relay-auth"))
    }

    /// 设备在中继上的代号。只有同一空间的设备对得上是谁，换钥匙后跟着变。
    func relayTag(of device: String) -> String {
        Data(HMAC<SHA256>.authenticationCode(for: Data(device.utf8), using: derive("relay-tag"))).prefix(16).map { String(format: "%02x", $0) }.joined()
    }

    /// 登录时签名的内容。带着服务器的名字：别的中继骗到签名，也不能拿去冒充。
    static func relayChallenge(host: String, nonce: Data, tag: String) -> Data {
        Data("pasteplus-relay-v1\n\(host)\n".utf8) + nonce + Data(tag.utf8)
    }
}
