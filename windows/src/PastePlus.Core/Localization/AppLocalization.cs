using System.Globalization;

namespace PastePlus.Core.Localization;

public enum AppLanguage
{
    System = 0,
    ZhHans = 1,
    ZhHant = 2,
    En = 3,
}

public enum ResolvedAppLanguage
{
    ZhHans = 0,
    ZhHant = 1,
    En = 2,
}

/// <summary>
/// 应用语言与中英文文案选择（Native AOT 友好，无反射）。
/// 与 macOS 版 AppLocalization 语义一致：默认跟随系统，非中文环境回落到英文。
/// </summary>
public static class AppLocalization
{
    private static volatile int _preference = (int)AppLanguage.System;
    private static readonly AsyncLocal<ResolvedAppLanguage?> Override = new();

    public static AppLanguage Preference => (AppLanguage)_preference;

    public static void SetPreference(AppLanguage language) => _preference = (int)language;

    public static ResolvedAppLanguage Resolve(AppLanguage language, string? uiCultureName = null)
    {
        switch (language)
        {
            case AppLanguage.ZhHans:
                return ResolvedAppLanguage.ZhHans;
            case AppLanguage.ZhHant:
                return ResolvedAppLanguage.ZhHant;
            case AppLanguage.En:
                return ResolvedAppLanguage.En;
            default:
            {
                var segments = (uiCultureName ?? CultureInfo.CurrentUICulture.Name)
                    .Trim()
                    .ToLowerInvariant()
                    .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length == 0 || segments[0] != "zh")
                {
                    return ResolvedAppLanguage.En;
                }
                if (Array.Exists(segments, s => s is "hant" or "cht"))
                {
                    return ResolvedAppLanguage.ZhHant;
                }
                if (Array.Exists(segments, s => s is "hans" or "chs"))
                {
                    return ResolvedAppLanguage.ZhHans;
                }
                if (Array.Exists(segments, s => s is "tw" or "hk" or "mo"))
                {
                    return ResolvedAppLanguage.ZhHant;
                }
                return ResolvedAppLanguage.ZhHans;
            }
        }
    }

    public static ResolvedAppLanguage Current => Override.Value ?? Resolve(Preference);

    public static bool IsEnglish => Current == ResolvedAppLanguage.En;

    public static string L(string zh, string en) => Current switch
    {
        ResolvedAppLanguage.En => en,
        ResolvedAppLanguage.ZhHant => TraditionalChineseConverter.Convert(zh),
        _ => zh,
    };

    public static string L(string zhHans, string zhHant, string en) => Current switch
    {
        ResolvedAppLanguage.En => en,
        ResolvedAppLanguage.ZhHant => zhHant,
        _ => zhHans,
    };

    /// <summary>在当前异步流里临时固定解析后的语言，供并行单元测试隔离使用。</summary>
    public static IDisposable WithResolvedLanguage(ResolvedAppLanguage language)
    {
        var previous = Override.Value;
        Override.Value = language;
        return new Scope(previous);
    }

    public static string Encode(AppLanguage language) =>
        language switch
        {
            AppLanguage.ZhHans => "zh-Hans",
            AppLanguage.ZhHant => "zh-Hant",
            AppLanguage.En => "en",
            _ => "system",
        };

    public static AppLanguage Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return AppLanguage.System;
        var trimmed = value.Trim();
        if (trimmed.Equals("zh-Hant", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_Hant", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_TW", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-HK", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_HK", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-MO", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_MO", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-CHT", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.ZhHant;
        }
        if (trimmed.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_Hans", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_CN", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-SG", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh_SG", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh-CHS", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.ZhHans;
        }
        if (trimmed.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.En;
        }
        return AppLanguage.System;
    }

    private sealed class Scope(ResolvedAppLanguage? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Override.Value = previous;
        }
    }
}
