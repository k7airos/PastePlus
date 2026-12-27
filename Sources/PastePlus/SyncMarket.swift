import Foundation
import PastePlusCore
import PastePlusSync
import SwiftUI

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

    /// 官方的一张共享卡能让几台电脑同时用，买之前就要说清楚。真正算数的是服务器说的。
    static let officialSeats = 4

    /// 共享卡上的位置：几台是自己的，几台是朋友的，还空着几个。
    struct Seats: Equatable {
        /// 自己的设备的编号，这一台在最前面。
        let mine: [String]
        let others: Int
        let limit: Int

        var used: Int { mine.count + others }
        var isFull: Bool { used >= limit }
        /// 太多了就只写数字，不画出来。
        var fitsOnCard: Bool { limit <= 6 }
        var text: String { L("\(used) / \(limit) 台在用", "\(used) of \(limit) in use") }
    }

    /// 服务器没有说上限时是 nil。
    static func seats(of relay: SyncRelayStatus) -> Seats? {
        guard relay.usage.deviceLimit > 0 else { return nil }
        // 断线以后，之前听到的数目就不算数了。
        let isKnown = relay.state == .online || relay.state == .failed(.tooManyDevices)
        let used = isKnown ? min(relay.usage.devices, relay.usage.deviceLimit) : 0
        return Seats(mine: relay.onlineDevices, others: max(0, used - relay.onlineDevices.count), limit: relay.usage.deviceLimit)
    }

    /// 流量还剩几成。今天和本月的，看先用完的那个。没有上限时是 nil。
    static func dataLeft(of relay: SyncRelayStatus) -> Double? {
        gauges(of: relay).filter { $0.id != .time }.map(\.left).min()
    }

    /// 今天、本月、期限，各还剩多少。
    struct Gauge: Identifiable, Equatable {
        enum Kind: Hashable { case day, month, time }

        let id: Kind
        /// 还剩几成，0 到 1。
        let left: Double
        /// 还剩多少，写成字。
        let text: String

        var isLow: Bool { left <= 0.1 }
        var title: String {
            switch id {
            case .day: L("今天还能传", "Left today")
            case .month: L("本月还能传", "Left this month")
            case .time: L("还能用", "Time left")
            }
        }
    }

    /// 没有上限的不列。
    static func gauges(of relay: SyncRelayStatus) -> [Gauge] {
        // 服务器按 1024 进位设上限，照着显示才是整数。
        let style = ByteCountFormatStyle(style: .memory, spellsOutZero: false, locale: AppLocalization.locale)
        var gauges: [Gauge] = []
        func add(_ kind: Gauge.Kind, _ used: Int64, of limit: Int64) {
            guard limit > 0 else { return }
            let left = max(0, limit - used)
            gauges.append(Gauge(id: kind, left: Double(left) / Double(limit), text: left.formatted(style)))
        }
        add(.day, relay.usage.day, of: relay.usage.dayLimit)
        add(.month, relay.usage.month, of: relay.usage.monthLimit)
        if let plan = relay.plan {
            gauges.append(Gauge(id: .time, left: timeLeft(plan), text: remaining(plan)))
        } else if isOfficial(relay.address), relay.state == .online {
            gauges.append(Gauge(id: .time, left: 1, text: L("一直有效", "No end date")))
        }
        return gauges
    }

    /// 买来的平时是满的，最后 30 天才开始变短；试用从 14 天算起。
    static func timeLeft(_ plan: SyncRelayPlan, now: Date = Date()) -> Double {
        min(1, max(0, plan.end.timeIntervalSince(now) / 86400 / (plan.isTrial ? 14 : 30)))
    }

    private static func remaining(_ plan: SyncRelayPlan) -> String {
        if plan.isOver { return L("已到期", "Expired") }
        let days = Int((plan.end.timeIntervalSinceNow / 86400).rounded(.up))
        return days > 1 ? L("\(days) 天", "\(days) days") : L("不到 1 天", "Less than a day")
    }

    /// 剪贴板上刚好是一个共享卡卡号，例如刚从订单里复制的。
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
        /// 买共享卡的网页。空着的话，界面上不出现「购买」。
        static var shop: URL? {
            #if PASTEPLUS_DEBUG_TOOLS
            if let address = ProcessInfo.processInfo.environment["PASTEPLUS_SHOP"] { return URL(string: address) }
            #endif
            return URL(string: "https://akang.store" + L("/sync/", "/en/sync/"))
        }
    }
}
