import Foundation
import PastePlusCore
import PastePlusSync

/// 中继服务器在界面上怎么说。官方的叫「早早集市」，用户自己架的叫「自己的服务器」。
///
/// 除了品牌名，都用大白话，不打比方。代码里的 market 就是中继服务器。
enum SyncMarket {
    /// 官方集市的地址。定下来之前是空的，界面上只有「自己的服务器」。
    static let officialAddress: String? = {
        #if PASTEPLUS_DEBUG_TOOLS
        if let address = ProcessInfo.processInfo.environment["PASTEPLUS_MARKET"] { return SyncRelayAddress(userInput: address)?.text }
        #endif
        return nil
    }()

    static var officialName: String { L("早早集市", "Zaozao Market") }

    /// 现在能选的服务器。
    static var choices: String {
        officialAddress == nil ? L("自己的服务器", "Your Own Server") : L("早早集市或自己的服务器", "Zaozao Market or Your Own Server")
    }

    static func isOfficial(_ address: String) -> Bool { officialAddress != nil && address == officialAddress }

    static func name(of relay: SyncRelayStatus) -> String {
        if isOfficial(relay.address) { return officialName }
        // 名字由架它的人起，不能让它冒充官方的。
        let isPretending = ["早早集市", "zaozao"].contains { relay.name.localizedCaseInsensitiveContains($0) }
        return relay.name.isEmpty || isPretending ? L("自己的服务器", "Your Own Server") : relay.name
    }

    /// 传得慢的时候告诉用户慢在哪里、要不要管。
    static func explain(_ slowness: SyncSlowness) -> String {
        switch slowness {
        case .here: L("这台电脑网速较慢", "This computer's network is slow")
        case .there: L("对方网速较慢", "The other computer's network is slow")
        case .limit: L("服务器限速，大文件会慢一些", "The server limits speed, so large files take longer")
        }
    }

    /// 右上角的小卡片里地方小，只说慢在哪里。
    static func brief(_ slowness: SyncSlowness) -> String {
        switch slowness {
        case .here: L("这台电脑网速较慢", "This computer's network is slow")
        case .there: L("对方网速较慢", "The other computer's network is slow")
        case .limit: L("服务器限速中", "Limited by the server")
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
