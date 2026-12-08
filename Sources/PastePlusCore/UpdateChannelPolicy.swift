import Foundation

/// 更新通道策略与 Beta 版本号识别（macOS 与测试共享）。
public enum UpdateChannelPolicy {
    public static let betaChannelName = "beta"
    public static let receiveBetaUpdatesDefaultsKey = "PastePlusReceiveBetaUpdates"

    /// Sparkle 允许的自定义通道集合；默认空集合仅接收默认正式通道。
    public static func allowedChannels(receivesBetaUpdates: Bool) -> Set<String> {
        receivesBetaUpdates ? [betaChannelName] : []
    }

    /// 判断版本号是否带有 `-beta` 预发布后缀（忽略可选前导 `v`）。
    public static func isBetaVersion(_ version: String?) -> Bool {
        guard var trimmed = version?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty else {
            return false
        }
        if trimmed.hasPrefix("v") || trimmed.hasPrefix("V") {
            trimmed.removeFirst()
        }
        guard let dashIndex = trimmed.firstIndex(of: "-") else {
            return false
        }
        let prerelease = trimmed[trimmed.index(after: dashIndex)...].lowercased()
        return prerelease.hasPrefix("beta")
    }
}
