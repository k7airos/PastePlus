using PastePlus.Core.Settings;

namespace PastePlus.Core.Presentation;

/// <summary>分段选择器的滑块插值数学（与 macOS SettingsSegmentedPicker 的平滑滑动选中框对齐）。</summary>
public static class SegmentedSlideMath
{
    public const double DurationMilliseconds = 180.0;

    public static double CubicOut(double progress)
    {
        if (!double.IsFinite(progress)) return 1.0;
        var t = Math.Clamp(progress, 0.0, 1.0);
        var inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }

    public static double Lerp(double from, double to, double t) => from + (to - from) * t;

    public static (double X, double Width) InterpolatePill(
        double fromX,
        double fromWidth,
        double toX,
        double toWidth,
        double progress)
    {
        var eased = CubicOut(progress);
        return (Lerp(fromX, toX, eased), Math.Max(0.0, Lerp(fromWidth, toWidth, eased)));
    }
}

/// <summary>
/// 外观不透明度滑块的防抖与本地预览协调状态：
/// 拖动期间去重 5% 步进、屏蔽同主题的异步回写干扰，仅在停顿/松手时提交一次持久化与跨窗口刷新。
/// </summary>
public sealed class SurfaceSolidityEditState
{
    private const double Epsilon = 1e-6;

    private AppTheme _theme = AppTheme.Paper;
    private double _committed;
    private double? _pending;

    public AppTheme ActiveTheme => _theme;

    public bool HasPending => _pending.HasValue;

    public double CurrentDisplaySolidity => _pending ?? _committed;

    /// <summary>同步已落盘的外部设置。若用户正在拖动同一主题的滑块，返回 false 以避免回写拉扯滑块。</summary>
    public bool SyncExternal(AppTheme theme, double committedSolidity)
    {
        var clamped = ThemeSurfaceOpacity.Step(committedSolidity);
        if (_pending.HasValue && theme == _theme)
        {
            _committed = clamped;
            if (Math.Abs(_pending.Value - clamped) <= Epsilon)
            {
                _pending = null;
            }
            return false;
        }

        _theme = theme;
        _committed = clamped;
        _pending = null;
        return true;
    }

    /// <summary>记录一次滑块值变化（0..100 百分比）；若量化后的步进值未变化则返回 false。</summary>
    public bool TryStagePercent(AppTheme theme, double rawPercent, out double steppedSolidity)
    {
        steppedSolidity = ThemeSurfaceOpacity.Step(rawPercent / 100.0);
        if (theme == _theme && Math.Abs(steppedSolidity - CurrentDisplaySolidity) <= Epsilon)
        {
            return false;
        }

        if (theme != _theme)
        {
            _theme = theme;
            _committed = steppedSolidity;
            _pending = null;
            return true;
        }

        _pending = steppedSolidity;
        return true;
    }

    /// <summary>取出待提交的值（仅当相对已落盘值确有变化时返回 true），同时清除待提交标记。</summary>
    public bool TryTakeCommit(out AppTheme theme, out double solidity)
    {
        if (!_pending.HasValue)
        {
            theme = _theme;
            solidity = _committed;
            return false;
        }

        var candidate = _pending.Value;
        _pending = null;
        if (Math.Abs(candidate - _committed) <= Epsilon)
        {
            theme = _theme;
            solidity = _committed;
            return false;
        }

        _committed = candidate;
        theme = _theme;
        solidity = candidate;
        return true;
    }

    /// <summary>丢弃未提交的本地拖动状态（如点击恢复默认或切走主题前重置）。</summary>
    public void CancelPending() => _pending = null;
}

/// <summary>
/// 全主题形态通用的表面不透明度（50%–100%）防抖与本地预览协调状态：
/// 拖动期间按 5% 步进去重、屏蔽同形态异步回写干扰，仅在停顿 150ms 或松手时提交一次持久化与跨窗口刷新。
/// 保留外部默认精确值（如流光玻璃 78%），不被强制吸附到 5% 网格。
/// </summary>
public sealed class SurfaceOpacityEditState
{
    private const double Epsilon = 1e-6;

    private ThemeStyle _style = ThemeStyle.Standard;
    private double _committed = ThemeSurfaceOpacity.MaximumOpacity;
    private double? _pending;

    public ThemeStyle ActiveStyle => _style;

    public bool HasPending => _pending.HasValue;

    public double CurrentDisplayOpacity => _pending ?? _committed;

    /// <summary>同步已落盘的外部设置。若用户正在拖动同一形态的滑块，返回 false 以避免回写拉扯滑块。</summary>
    public bool SyncExternal(ThemeStyle style, double committedOpacity)
    {
        var clamped = ThemeSurfaceOpacity.ClampedOpacity(committedOpacity);
        if (_pending.HasValue && style == _style)
        {
            _committed = clamped;
            if (Math.Abs(_pending.Value - clamped) <= Epsilon)
            {
                _pending = null;
            }
            return false;
        }

        _style = style;
        _committed = clamped;
        _pending = null;
        return true;
    }

    /// <summary>记录一次滑块值变化（50..100 百分比）；若量化后的 5% 步进值未变化则返回 false。</summary>
    public bool TryStagePercent(ThemeStyle style, double rawPercent, out double steppedOpacity)
    {
        steppedOpacity = ThemeSurfaceOpacity.StepOpacity(rawPercent / 100.0);
        if (style == _style && Math.Abs(steppedOpacity - CurrentDisplayOpacity) <= Epsilon)
        {
            return false;
        }

        if (style != _style)
        {
            _style = style;
            _committed = steppedOpacity;
            _pending = null;
            return true;
        }

        _pending = steppedOpacity;
        return true;
    }

    /// <summary>取出待提交的值（仅当相对已落盘值确有变化时返回 true），同时清除待提交标记。</summary>
    public bool TryTakeCommit(out ThemeStyle style, out double opacity)
    {
        if (!_pending.HasValue)
        {
            style = _style;
            opacity = _committed;
            return false;
        }

        var candidate = _pending.Value;
        _pending = null;
        if (Math.Abs(candidate - _committed) <= Epsilon)
        {
            style = _style;
            opacity = _committed;
            return false;
        }

        _committed = candidate;
        style = _style;
        opacity = candidate;
        return true;
    }

    /// <summary>丢弃未提交的本地拖动状态（如点击恢复默认或切走形态前重置）。</summary>
    public void CancelPending() => _pending = null;
}
