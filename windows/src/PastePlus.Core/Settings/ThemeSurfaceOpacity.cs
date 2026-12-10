using System.Collections.ObjectModel;

namespace PastePlus.Core.Settings;

/// <summary>
/// 全主题形态通用的表面不透明度策略（0.50–1.00，与 macOS ThemeSurfaceOpacity 严格对齐）。
/// 流光玻璃默认 0.78，其余 4 套形态默认 1.00；同时保留旧版 solidity (0..1) 双向换算接口。
/// </summary>
public static class ThemeSurfaceOpacity
{
    /// <summary>表面不透明度安全下限（50%），防止过度透明导致文字难以辨认。</summary>
    public const double MinimumOpacity = 0.50;
    public const double MaximumOpacity = 1.0;
    /// <summary>低于此阈值视为半透明状态，普通窗口自动启用系统毛玻璃。</summary>
    public const double TranslucentThreshold = 0.995;
    /// <summary>流光玻璃形态的默认表面不透明度（78%）。</summary>
    public const double GlassDefaultOpacity = 0.78;

    /// <summary>兼容旧版 solidity（0..1）夹紧。</summary>
    public static double Clamped(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    /// <summary>新版通用表面不透明度（0.50..1.00）夹紧；非法浮点回落到 1.00。</summary>
    public static double ClampedOpacity(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinimumOpacity, MaximumOpacity) : MaximumOpacity;

    /// <summary>各主题形态默认不透明度：流光玻璃 0.78，其余 1.00。</summary>
    public static double DefaultOpacity(ThemeStyle style) => style == ThemeStyle.Glass
        ? GlassDefaultOpacity
        : MaximumOpacity;

    public static bool IsTranslucent(double surfaceOpacity) =>
        ClampedOpacity(surfaceOpacity) < TranslucentThreshold;

    /// <summary>兼容旧接口：按 solidity 把原本的透明度往 1 推：<c>alpha + (1 - alpha) * solidity</c>。</summary>
    public static double Alpha(double alpha, double solidity)
    {
        var a = Math.Clamp(alpha, 0, 1);
        return a + (1 - a) * Clamped(solidity);
    }

    /// <summary>兼容旧接口：把 solidity（0..1）吸附到 5% 步进。</summary>
    public static double Step(double value) =>
        Math.Round(Clamped(value) * 20.0) / 20.0;

    /// <summary>把通用不透明度（0.50..1.00）吸附到 5% 步进。</summary>
    public static double StepOpacity(double value) =>
        ClampedOpacity(Math.Round(ClampedOpacity(value) * 20.0) / 20.0);

    /// <summary>旧版 solidity（0 = 形态默认透度，1 = 全实）无损迁移为新版通用不透明度。</summary>
    public static double OpacityFromLegacySolidity(double solidity, ThemeStyle style)
    {
        var s = Clamped(solidity);
        var baseOpacity = DefaultOpacity(style);
        return ClampedOpacity(baseOpacity + (1.0 - baseOpacity) * s);
    }

    /// <summary>新版通用不透明度反向映射为旧版 solidity（用于写回兼容键）。</summary>
    public static double LegacySolidityFromOpacity(double opacity, ThemeStyle style)
    {
        var baseOpacity = DefaultOpacity(style);
        var op = ClampedOpacity(opacity);
        if (baseOpacity >= 0.999 || op <= baseOpacity) return 0;
        return Clamped((op - baseOpacity) / (1.0 - baseOpacity));
    }

    /// <summary>
    /// 计算单个表面颜色在目标不透明度下的最终 alpha（与 macOS ThemeSurfaceOpacity.effectiveAlpha 严格一致）。
    /// </summary>
    public static double EffectiveAlpha(
        double baseAlpha,
        double surfaceOpacity,
        ThemeStyle style,
        bool isElevatedSurface = false)
    {
        var alpha = Math.Clamp(baseAlpha, 0, 1);
        var target = ClampedOpacity(surfaceOpacity);
        if (style == ThemeStyle.Glass)
        {
            if (alpha >= 0.999) return target;
            var defaultOp = DefaultOpacity(ThemeStyle.Glass);
            if (target >= defaultOp)
            {
                var t = (target - defaultOp) / Math.Max(0.001, 1.0 - defaultOp);
                return alpha + (1.0 - alpha) * t;
            }
            var ratio = target / Math.Max(0.001, defaultOp);
            return Math.Max(0.32, alpha * ratio);
        }
        if (target >= 0.999) return alpha;
        if (isElevatedSurface)
        {
            return alpha * Math.Min(1.0, target + (1.0 - target) * 0.14);
        }
        return alpha * target;
    }
}

/// <summary>
/// 按主题形态保存的第二层配色选择映射，不可变且按值比较。
/// 等于形态默认配色的项会自动省略，保持规范化与值相等性稳定。
/// </summary>
public sealed class ThemePaletteMap : IEquatable<ThemePaletteMap>
{
    public static ThemePaletteMap Empty { get; } = new(new Dictionary<ThemeStyle, ThemeColorSelection>());

    /// <summary>Windows 全新安装默认：默认现代形态下跟随系统深浅色。</summary>
    public static ThemePaletteMap WindowsDefault { get; } =
        Empty.With(ThemeStyle.Standard, ThemeColorSelection.System);

    private readonly Dictionary<ThemeStyle, ThemeColorSelection> _entries;
    private readonly ReadOnlyDictionary<ThemeStyle, ThemeColorSelection> _readOnly;

    private ThemePaletteMap(Dictionary<ThemeStyle, ThemeColorSelection> entries)
    {
        _entries = entries;
        _readOnly = new ReadOnlyDictionary<ThemeStyle, ThemeColorSelection>(_entries);
    }

    public IReadOnlyDictionary<ThemeStyle, ThemeColorSelection> Entries => _readOnly;

    public ThemeColorSelection Get(ThemeStyle style) =>
        _entries.TryGetValue(style, out var selection)
            ? style.NormalizeSelection(selection)
            : style.DefaultSelection();

    public bool TryGetExplicit(ThemeStyle style, out ThemeColorSelection selection) =>
        _entries.TryGetValue(style, out selection);

    public ThemePaletteMap With(ThemeStyle style, ThemeColorSelection selection)
    {
        var normalized = style.NormalizeSelection(selection);
        if (normalized == style.DefaultSelection())
        {
            return Without(style);
        }
        if (_entries.TryGetValue(style, out var existing) && existing == normalized) return this;
        var next = new Dictionary<ThemeStyle, ThemeColorSelection>(_entries) { [style] = normalized };
        return new ThemePaletteMap(next);
    }

    public ThemePaletteMap Without(ThemeStyle style)
    {
        if (!_entries.ContainsKey(style)) return this;
        var reduced = new Dictionary<ThemeStyle, ThemeColorSelection>(_entries);
        reduced.Remove(style);
        return reduced.Count == 0 ? Empty : new ThemePaletteMap(reduced);
    }

    public bool Equals(ThemePaletteMap? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _entries.Count != other._entries.Count) return false;
        foreach (var (style, selection) in _entries)
        {
            if (!other._entries.TryGetValue(style, out var otherSelection) || selection != otherSelection) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ThemePaletteMap other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var style in ThemeStyles.All)
        {
            if (_entries.TryGetValue(style, out var selection))
            {
                hash.Add(style);
                hash.Add(selection);
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// 按主题形态保存的通用表面不透明度映射（0.50–1.00），不可变且按值比较。
/// 与形态默认不透明度相差小于 0.001 的项自动移除。
/// </summary>
public sealed class ThemeStyleOpacityMap : IEquatable<ThemeStyleOpacityMap>
{
    private const double DefaultTolerance = 0.001;

    public static ThemeStyleOpacityMap Empty { get; } = new(new Dictionary<ThemeStyle, double>());

    private readonly Dictionary<ThemeStyle, double> _entries;
    private readonly ReadOnlyDictionary<ThemeStyle, double> _readOnly;

    private ThemeStyleOpacityMap(Dictionary<ThemeStyle, double> entries)
    {
        _entries = entries;
        _readOnly = new ReadOnlyDictionary<ThemeStyle, double>(_entries);
    }

    public IReadOnlyDictionary<ThemeStyle, double> Entries => _readOnly;

    public double Get(ThemeStyle style) =>
        _entries.TryGetValue(style, out var value)
            ? ThemeSurfaceOpacity.ClampedOpacity(value)
            : ThemeSurfaceOpacity.DefaultOpacity(style);

    public bool HasCustom(ThemeStyle style) => _entries.ContainsKey(style);

    public ThemeStyleOpacityMap With(ThemeStyle style, double opacity)
    {
        var clamped = ThemeSurfaceOpacity.ClampedOpacity(opacity);
        if (Math.Abs(clamped - ThemeSurfaceOpacity.DefaultOpacity(style)) < DefaultTolerance)
        {
            return Without(style);
        }
        if (_entries.TryGetValue(style, out var existing) && Math.Abs(existing - clamped) < 1e-9) return this;
        var next = new Dictionary<ThemeStyle, double>(_entries) { [style] = clamped };
        return new ThemeStyleOpacityMap(next);
    }

    public ThemeStyleOpacityMap Without(ThemeStyle style)
    {
        if (!_entries.ContainsKey(style)) return this;
        var reduced = new Dictionary<ThemeStyle, double>(_entries);
        reduced.Remove(style);
        return reduced.Count == 0 ? Empty : new ThemeStyleOpacityMap(reduced);
    }

    public bool Equals(ThemeStyleOpacityMap? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _entries.Count != other._entries.Count) return false;
        foreach (var (style, value) in _entries)
        {
            if (!other._entries.TryGetValue(style, out var otherValue) || Math.Abs(value - otherValue) > 1e-9) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ThemeStyleOpacityMap other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var style in ThemeStyles.All)
        {
            if (_entries.TryGetValue(style, out var value))
            {
                hash.Add(style);
                hash.Add(Math.Round(value, 6));
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// 按主题形态保存的旧版表面实度映射（0..1），不可变且按值比较，用于跨版本兼容。
/// </summary>
public sealed class ThemeStyleSolidityMap : IEquatable<ThemeStyleSolidityMap>
{
    public static ThemeStyleSolidityMap Empty { get; } = new(new Dictionary<ThemeStyle, double>());

    private readonly Dictionary<ThemeStyle, double> _entries;
    private readonly ReadOnlyDictionary<ThemeStyle, double> _readOnly;

    private ThemeStyleSolidityMap(Dictionary<ThemeStyle, double> entries)
    {
        _entries = entries;
        _readOnly = new ReadOnlyDictionary<ThemeStyle, double>(_entries);
    }

    public IReadOnlyDictionary<ThemeStyle, double> Entries => _readOnly;

    public double Get(ThemeStyle style) =>
        _entries.TryGetValue(style, out var value) ? value : 0;

    public ThemeStyleSolidityMap With(ThemeStyle style, double solidity)
    {
        var clamped = ThemeSurfaceOpacity.Clamped(solidity);
        if (clamped <= 0) return Without(style);
        if (_entries.TryGetValue(style, out var existing) && Math.Abs(existing - clamped) < 1e-9) return this;
        var next = new Dictionary<ThemeStyle, double>(_entries) { [style] = clamped };
        return new ThemeStyleSolidityMap(next);
    }

    public ThemeStyleSolidityMap Without(ThemeStyle style)
    {
        if (!_entries.ContainsKey(style)) return this;
        var reduced = new Dictionary<ThemeStyle, double>(_entries);
        reduced.Remove(style);
        return reduced.Count == 0 ? Empty : new ThemeStyleSolidityMap(reduced);
    }

    public bool Equals(ThemeStyleSolidityMap? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _entries.Count != other._entries.Count) return false;
        foreach (var (style, value) in _entries)
        {
            if (!other._entries.TryGetValue(style, out var otherValue) || Math.Abs(value - otherValue) > 1e-9) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ThemeStyleSolidityMap other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var style in ThemeStyles.All)
        {
            if (_entries.TryGetValue(style, out var value))
            {
                hash.Add(style);
                hash.Add(Math.Round(value, 6));
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// 兼容旧接口：按一维 <see cref="AppTheme"/> 保存的表面不透明度映射，不可变且按值比较。
/// </summary>
public sealed class ThemeSurfaceSolidityMap : IEquatable<ThemeSurfaceSolidityMap>
{
    private static readonly AppTheme[] KnownThemes =
    [
        AppTheme.Ink,
        AppTheme.Paper,
        AppTheme.Sakura,
        AppTheme.Blueprint,
        AppTheme.Glass,
        AppTheme.Pixel,
        AppTheme.Brutalism,
    ];

    public static ThemeSurfaceSolidityMap Empty { get; } = new(new Dictionary<AppTheme, double>());

    private readonly Dictionary<AppTheme, double> _entries;
    private readonly ReadOnlyDictionary<AppTheme, double> _readOnly;

    private ThemeSurfaceSolidityMap(Dictionary<AppTheme, double> entries)
    {
        _entries = entries;
        _readOnly = new ReadOnlyDictionary<AppTheme, double>(_entries);
    }

    public IReadOnlyDictionary<AppTheme, double> Entries => _readOnly;

    public double Get(AppTheme theme)
    {
        if (theme == AppTheme.System) return 0;
        return _entries.TryGetValue(theme, out var value) ? value : 0;
    }

    public ThemeSurfaceSolidityMap With(AppTheme theme, double solidity)
    {
        if (theme == AppTheme.System) return this;
        var clamped = ThemeSurfaceOpacity.Clamped(solidity);
        if (clamped <= 0)
        {
            if (!_entries.ContainsKey(theme)) return this;
            var reduced = new Dictionary<AppTheme, double>(_entries);
            reduced.Remove(theme);
            return reduced.Count == 0 ? Empty : new ThemeSurfaceSolidityMap(reduced);
        }

        if (_entries.TryGetValue(theme, out var existing) && existing.Equals(clamped)) return this;
        var next = new Dictionary<AppTheme, double>(_entries) { [theme] = clamped };
        return new ThemeSurfaceSolidityMap(next);
    }

    public bool Equals(ThemeSurfaceSolidityMap? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _entries.Count != other._entries.Count) return false;
        foreach (var (theme, value) in _entries)
        {
            if (!other._entries.TryGetValue(theme, out var otherValue) || !value.Equals(otherValue)) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ThemeSurfaceSolidityMap other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var theme in KnownThemes)
        {
            if (_entries.TryGetValue(theme, out var value))
            {
                hash.Add(theme);
                hash.Add(value);
            }
        }
        return hash.ToHashCode();
    }
}
