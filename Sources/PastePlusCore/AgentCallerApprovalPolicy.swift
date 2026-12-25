import Foundation

/// 外部 CLI / Agent 请求访问时的授权弹窗规则。按钮顺序固定：始终允许、允许到退出、拒绝。
public enum AgentCallerApprovalPolicy {
    public enum Decision: Equatable, Sendable {
        case allowAlways
        case allowUntilQuit
        case deny
    }

    /// 「允许到退出」在 PastePlus 退出前一直有效。回车只对应它，长期授权必须明确点击。
    public static let defaultButtonIndex = 1

    /// 弹窗刚出现或刚轮到前台时，忽略确认键这么久，连按回车不会顺带放行后面的请求。
    public static let keyGuardDuration: TimeInterval = 0.6

    /// 只有明确点了两个「允许」按钮才放行；Esc、关窗、被替换和应用退出都按拒绝。
    public static func decision(buttonIndex: Int) -> Decision {
        switch buttonIndex {
        case 0: .allowAlways
        case 1: .allowUntilQuit
        default: .deny
        }
    }

    /// 按住产生的重复按键一律忽略；回车、小键盘回车和空格在保护时间内也忽略。
    public static func ignoresKey(keyCode: UInt16, isRepeat: Bool, secondsSinceBecameKey: TimeInterval) -> Bool {
        if isRepeat { return true }
        let activationKeys: Set<UInt16> = [36, 76, 49]
        return activationKeys.contains(keyCode) && secondsSinceBecameKey < keyGuardDuration
    }
}
