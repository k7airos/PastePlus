import Foundation
import os

public enum AppLanguage: String, Codable, Equatable, Sendable, CaseIterable, Identifiable {
    case system
    case zhHans = "zh-Hans"
    case zhHant = "zh-Hant"
    case en

    public var id: String { rawValue }

    public func resolved(preferredLanguages: [String] = Locale.preferredLanguages) -> ResolvedAppLanguage {
        switch self {
        case .zhHans:
            return .zhHans
        case .zhHant:
            return .zhHant
        case .en:
            return .en
        case .system:
            for lang in preferredLanguages {
                let subtags = lang.lowercased().split { $0 == "-" || $0 == "_" }
                guard let primary = subtags.first else { continue }
                if primary == "zh" {
                    if subtags.contains("hant") || subtags.contains("cht") {
                        return .zhHant
                    }
                    if subtags.contains("hans") || subtags.contains("chs") {
                        return .zhHans
                    }
                    if subtags.contains("tw") || subtags.contains("hk") || subtags.contains("mo") {
                        return .zhHant
                    }
                    return .zhHans
                }
                if primary == "en" {
                    return .en
                }
            }
            return .en
        }
    }

    public var displayName: String {
        switch self {
        case .system:
            return L("跟随系统", "Follow System")
        case .zhHans:
            return "简体中文"
        case .zhHant:
            return "繁體中文"
        case .en:
            return "English"
        }
    }

    public var compactDisplayName: String {
        switch self {
        case .system:
            return L("跟随系统", "System")
        case .zhHans:
            return "简体中文"
        case .zhHant:
            return "繁體中文"
        case .en:
            return "English"
        }
    }
}

public enum ResolvedAppLanguage: String, Equatable, Sendable {
    case zhHans = "zh-Hans"
    case zhHant = "zh-Hant"
    case en

    public var foundationLocale: Locale {
        Locale(identifier: rawValue)
    }
}

public enum AppLocalization {
    private static let state = OSAllocatedUnfairLock<AppLanguage>(initialState: .system)
    private static let resolvedOverride = OSAllocatedUnfairLock<ResolvedAppLanguage?>(initialState: nil)

    public static var preference: AppLanguage {
        state.withLock { $0 }
    }

    public static var current: ResolvedAppLanguage {
        if let override = resolvedOverride.withLock({ $0 }) {
            return override
        }
        return preference.resolved()
    }

    public static var isEnglish: Bool {
        current == .en
    }

    public static var locale: Locale {
        current.foundationLocale
    }

    public static func setPreference(_ language: AppLanguage) {
        state.withLock { $0 = language }
    }

    /// Deterministic scope for unit/behavior tests regardless of the host macOS language.
    public static func withResolvedLanguage<T>(_ language: ResolvedAppLanguage, _ body: () throws -> T) rethrows -> T {
        let previous = resolvedOverride.withLock { current -> ResolvedAppLanguage? in
            let old = current
            current = language
            return old
        }
        defer {
            resolvedOverride.withLock { $0 = previous }
        }
        return try body()
    }

    public static func text(_ zh: String, _ en: String) -> String {
        switch current {
        case .zhHans:
            return zh
        case .zhHant:
            return TraditionalChineseConverter.convert(zh)
        case .en:
            return en
        }
    }

    public static func text(_ zhHans: String, _ zhHant: String, _ en: String) -> String {
        switch current {
        case .zhHans:
            return zhHans
        case .zhHant:
            return zhHant
        case .en:
            return en
        }
    }
}

@inlinable
public func L(_ zh: String, _ en: String) -> String {
    AppLocalization.text(zh, en)
}

@inlinable
public func L(_ zhHans: String, _ zhHant: String, _ en: String) -> String {
    AppLocalization.text(zhHans, zhHant, en)
}
