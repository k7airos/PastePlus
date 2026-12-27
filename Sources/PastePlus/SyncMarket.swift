import Foundation
import PastePlusCore
import PastePlusSync

/// 中继服务器在界面上怎么说。官方的叫「早早集市」，用户自己架的叫「自己的服务器」。
///
/// 除了品牌名，都用大白话，不打比方。代码里的 market 就是中继服务器。
enum SyncMarket {
    /// 官方集市的地址。换服务器时把域名指过去就行，不用改这里。空着的话，界面上只有「自己的服务器」。
    static let officialAddress: String? = {
        #if PASTEPLUS_DEBUG_TOOLS
        if let address = ProcessInfo.processInfo.environment["PASTEPLUS_MARKET"] { return SyncRelayAddress(userInput: address)?.text }
        #endif
        return SyncRelayAddress(userInput: "relay.akang.store")?.text
    }()

    static var officialName: String { L("早早集市", "Zaozao Market") }

    /// 现在能选的服务器。
    static var choices: String {
        officialAddress == nil ? L("自己的服务器", "Your Own Server") : L("早早集市或自己的服务器", "Zaozao Market or Your Own Server")
    }

    /// 还能用多久。
    static func describe(_ plan: SyncRelayPlan) -> String {
        if plan.isOver { return plan.isTrial ? L("试用已结束", "Trial ended") : L("已到期", "Expired") }
        let days = Int((plan.end.timeIntervalSinceNow / 86400).rounded(.up))
        if plan.isTrial {
            return days > 1 ? L("试用还剩 \(days) 天", "\(days) days left in trial") : L("试用还剩不到 1 天", "Less than a day left in trial")
        }
        guard days <= 30 else {
            let date = plan.end.formatted(.dateTime.year().month().day().locale(AppLocalization.locale))
            return L("用到 \(date)", "Good until \(date)")
        }
        return days > 1 ? L("还有 \(days) 天到期", "\(days) days left") : L("还有不到 1 天到期", "Less than a day left")
    }

    /// 剪贴板上刚好是一个开通码，例如刚从订单里复制的。
    @MainActor
    static var copiedCode: String? {
        ClipboardCoordinator.shared.pasteboard.string(forType: .string)?
            .trimmingCharacters(in: .whitespacesAndNewlines).uppercased().wholeMatch(of: /[0-9A-Z]{5}(-[0-9A-Z]{5}){3}/).map { String($0.output.0) }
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

    /// 说明太长，不放在设置页里。
    enum Page {
        private static let files = "https://github.com/k7airos/PastePlus/blob/main"
        static var security: URL { URL(string: files + L("/docs/sync-security.md", "/docs/sync-security.en.md"))! }
        static var hosting: URL { URL(string: files + L("/relay/README.md", "/relay/README.md#english"))! }
        /// 买开通码的网页。空着的话，界面上不出现「购买」。
        static var shop: URL? {
            #if PASTEPLUS_DEBUG_TOOLS
            if let address = ProcessInfo.processInfo.environment["PASTEPLUS_SHOP"] { return URL(string: address) }
            #endif
            return URL(string: "https://akang.store" + L("/sync/", "/en/sync/"))
        }
    }
}
