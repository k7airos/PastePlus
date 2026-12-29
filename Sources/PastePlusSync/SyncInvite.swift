import CommonCrypto
import Foundation

/// 连接码：不在同一个网络的新电脑，输入它就能加入。10 个字符，只能用一次，过一天作废。
///
/// 它就是一把临时的钥匙。中继只见到由它算出来的代号，推不回连接码，所以看不懂、也改不了加入时交换的内容。
/// 50 比特不算长，所以故意让每试一个都要先算 60 万遍，在它作废之前试不出来。
public struct SyncInvite: Codable, Equatable, Sendable {
    private static let length = 10
    private static let salt = Data("pasteplus-invite-v1".utf8)
    private static let rounds: UInt32 = 600_000

    /// 例如 `K7M2P-9QXRT`。
    public let code: String
    /// 两台电脑在哪台中继上碰头。
    public let relay: String

    init(relay: String) {
        var symbols: [UInt8]
        // 至少有一个数字，不会和电脑的名字混淆。
        repeat { symbols = Data.syncRandom(Self.length).map { $0 & 31 } } while !symbols.contains { $0 < 10 }
        (code, self.relay) = (Self.text(symbols), relay)
    }

    /// 接受 `K7M2P-9QXRT`，在 `relay` 上碰头；自己架的写成 `K7M2P-9QXRT@relay.example.com`。
    /// 不是连接码时返回 nil，例如另一台电脑的地址。
    public init?(userInput: String, relay: String?) {
        let parts = userInput.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "@", maxSplits: 1).map(String.init)
        // 电脑的名字也可能凑巧是 10 个字符，例如 kairos-mac1，所以短横线要在正中间。
        guard let first = parts.first, [[Self.length], [Self.length / 2, Self.length / 2]].contains(first.filter { !$0.isWhitespace }.split { "-–—".contains($0) }.map(\.count)),
              let symbols = try? SyncSpaceKey.symbols(in: first), symbols.count == Self.length, symbols.contains(where: { $0 < 10 }),
              let relay = parts.count > 1 ? parts[1] : relay, let address = SyncRelayAddress(userInput: relay)
        else { return nil }
        (code, self.relay) = (Self.text(symbols), address.text)
    }

    /// 给新电脑输入的写法。和它默认用的是同一台中继时，不用带地址。
    public func text(omitting official: String?) -> String {
        if let official, SyncRelayAddress(userInput: official) == SyncRelayAddress(userInput: relay) { return code }
        return code + "@" + relay.replacingOccurrences(of: "https://", with: "")
    }

    private static func text(_ symbols: [UInt8]) -> String {
        let text = symbols.map { SyncSpaceKey.alphabet[Int($0)] }
        return String(text.prefix(length / 2)) + "-" + String(text.dropFirst(length / 2))
    }

    /// 要算零点几秒，不能在引擎的队列上调用。
    package func makeKey() -> SyncSpaceKey {
        let password = Array(code.utf8.filter { $0 != UInt8(ascii: "-") }.map(CChar.init(bitPattern:)))
        var seed = [UInt8](repeating: 0, count: 19)
        let salt = [UInt8](Self.salt)
        CCKeyDerivationPBKDF(
            CCPBKDFAlgorithm(kCCPBKDF2), password, password.count, salt, salt.count, CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), Self.rounds, &seed, seed.count
        )
        seed[18] &= 0b1111_1100
        return SyncSpaceKey(seed: Data(seed))!
    }
}

/// 已经给出去、还没有人用的连接码。
public struct SyncOpenInvite: Codable, Equatable, Sendable {
    public let invite: SyncInvite
    public let until: Date
}

package extension SyncSpaceKey {
    /// 连接码在中继上的代号。
    var inviteID: String { derive("invite", count: 16).syncData.syncHex }
}
