import Foundation
import PastePlusCore
import PastePlusSync

/// 界面上把中继服务器叫做「集市」：两台电脑不在同一个网络时，到那里碰面。
///
/// 官方的那个叫「早早集市」，用户自己架的叫「自己的集市」。技术上的名字写在说明里，找得到也查得到。
enum SyncMarket {
    /// 官方集市的地址。定下来之前是空的，界面上只有「自己的集市」。
    static let officialAddress: String? = {
        #if PASTEPLUS_DEBUG_TOOLS
        if let address = ProcessInfo.processInfo.environment["PASTEPLUS_MARKET"] { return SyncRelayAddress(userInput: address)?.text }
        #endif
        return nil
    }()

    static var officialName: String { L("早早集市", "Zaozao Market") }

    static func isOfficial(_ address: String) -> Bool { officialAddress != nil && address == officialAddress }

    static func name(of relay: SyncRelayStatus) -> String {
        if isOfficial(relay.address) { return officialName }
        // 名字由架它的人起，不能让它冒充官方的。
        let isPretending = ["早早集市", "zaozao"].contains { relay.name.localizedCaseInsensitiveContains($0) }
        return relay.name.isEmpty || isPretending ? L("自己的集市", "Your Own Market") : relay.name
    }

    /// 传得慢的时候告诉用户慢在哪里、要不要管。
    static func explain(_ slowness: SyncSlowness) -> String {
        switch slowness {
        case .here: L("这台电脑的网络较慢，会多花一点时间", "This computer's network is slow, so it takes longer")
        case .there: L("对方的网络较慢，不影响你的其他设备", "The other computer's network is slow. Your other devices aren't affected")
        case .limit: L("集市对每个人都限速，大文件要多等一会儿", "The market limits everyone's speed, so large files take longer")
        }
    }

    /// 右上角的小卡片里地方小，只说慢在哪里。
    static func brief(_ slowness: SyncSlowness) -> String {
        switch slowness {
        case .here: L("慢在这台电脑的网络", "Slowed by this computer's network")
        case .there: L("慢在对方的网络", "Slowed by the other computer's network")
        case .limit: L("集市限速中", "Limited by the market")
        }
    }

    enum Source {
        private static let repository = "https://github.com/k7airos/PastePlus"
        static let encryption = URL(string: "\(repository)/tree/main/Sources/PastePlusSync")!
        static let market = URL(string: "\(repository)/tree/main/relay")!
        static let design = URL(string: "\(repository)/blob/main/docs/superpowers/specs/2026-12-23-cross-device-sync-design.md")!
        static let hosting = URL(string: "\(repository)/blob/main/relay/README.md")!
    }
}
