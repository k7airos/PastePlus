namespace PastePlus.Core.Presentation;

/// <summary>
/// 长截图自动滚动的纯逻辑策略与常量（与 mac `ScrollingCaptureAutoScrollPolicy` 完全对齐）。
/// </summary>
public static class ScrollingAutoScrollPolicy
{
    /// <summary>每次向下滚动脉冲的间隔（毫秒）。连续 5 次无推进约 1.40 秒。</summary>
    public const int PulseIntervalMs = 280;
    public static readonly TimeSpan PulseInterval = TimeSpan.FromMilliseconds(PulseIntervalMs);

    /// <summary>开始自动滚动、定位光标后发出首次脉冲前的短暂稳定延迟（毫秒）。</summary>
    public const int InitialPulseDelayMs = 60;
    public static readonly TimeSpan InitialPulseDelay = TimeSpan.FromMilliseconds(InitialPulseDelayMs);

    /// <summary>连续多少次向下脉冲无新增条带且无缺口后，判定触底（段数 &gt; 1）或区域不可滚动（段数 &lt;= 1）。</summary>
    public const int MaxStallPulses = 5;

    /// <summary>用户鼠标移动防抖阈值（逻辑像素 / DIP）；达到或超过此距离立即暂停自动滚动。</summary>
    public const double UserMoveThresholdPoints = 7.0;

    /// <summary>macOS 像素步长参数（保留在双端共享策略中以对齐测试）。</summary>
    public const double ViewportStepRatio = 0.28;
    public const double ViewportStepCapRatio = 0.40;
    public const int MinMacOSPixelStep = 12;
    public const double PreferredMinMacOSPixelStep = 24.0;
    public const double MaxMacOSPixelStep = 220.0;

    /// <summary>Windows 标准滚轮一格（WHEEL_DELTA）。</summary>
    public const int WindowsWheelDeltaUnit = 120;

    /// <summary>判断鼠标位移是否达到或超过用户接管防抖阈值。</summary>
    public static bool ExceedsMoveThreshold(double dx, double dy, double scale = 1.0)
    {
        var effectiveScale = Math.Max(scale, 0.5);
        var threshold = UserMoveThresholdPoints * effectiveScale;
        return dx * dx + dy * dy >= threshold * threshold;
    }

    /// <summary>计算 macOS 逻辑像素步长（与 Swift 端一致）。</summary>
    public static int MacOSPixelStep(double viewportPoints)
    {
        var clampedHeight = Math.Max(viewportPoints, 1.0);
        var ideal = Math.Round(clampedHeight * ViewportStepRatio, MidpointRounding.AwayFromZero);
        var cap = Math.Min(MaxMacOSPixelStep, Math.Round(clampedHeight * ViewportStepCapRatio, MidpointRounding.AwayFromZero));
        var step = Math.Max(Math.Min(ideal, cap), Math.Min(PreferredMinMacOSPixelStep, cap));
        return Math.Max(MinMacOSPixelStep, (int)step);
    }

    /// <summary>计算 Windows 滚轮脉冲幅值（正整数，调用方取负值向下滚；保证为 WHEEL_DELTA 整数倍以兼容传统 Win32 窗口）。</summary>
    public static int WindowsWheelDelta(double viewportDips)
    {
        var clampedHeight = Math.Max(viewportDips, 1.0);
        if (clampedHeight < 500.0) return WindowsWheelDeltaUnit;
        if (clampedHeight < 900.0) return WindowsWheelDeltaUnit * 2;
        return WindowsWheelDeltaUnit * 3;
    }

    /// <summary>在选区内挑选滚动注入目标点（优先中心，若被 HUD 遮挡则避开 HUD）。</summary>
    public static (int X, int Y) SafeTargetPoint(
        int selectionX,
        int selectionY,
        int selectionWidth,
        int selectionHeight,
        (int Left, int Top, int Right, int Bottom)? hudRect = null)
    {
        var midX = selectionX + selectionWidth / 2;
        var midY = selectionY + selectionHeight / 2;
        if (hudRect is not { } hud || hud.Right <= hud.Left || hud.Bottom <= hud.Top)
            return (midX, midY);

        static bool Contains((int Left, int Top, int Right, int Bottom) rect, int x, int y) =>
            x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;

        if (!Contains(hud, midX, midY)) return (midX, midY);

        Span<(int X, int Y)> candidates =
        [
            (midX, selectionY + selectionHeight * 3 / 4),
            (midX, selectionY + selectionHeight / 4),
            (selectionX + selectionWidth / 4, midY),
            (selectionX + selectionWidth * 3 / 4, midY),
        ];
        foreach (var candidate in candidates)
        {
            if (!Contains(hud, candidate.X, candidate.Y)) return candidate;
        }
        return (midX, midY);
    }
}

/// <summary>长截图自动滚动状态（与 mac ScrollingCaptureAutoScrollState 一一对应）。</summary>
public enum ScrollingAutoScrollState
{
    Manual,
    Running,
    PausedByUser,
    PausedByGap,
    PausedNotScrollable,
    FinishedAtBottom,
    FinishedAtLimit,
}

/// <summary>状态机返回给平台层的动作指令。</summary>
public enum ScrollingAutoScrollAction
{
    None,
    StartInjecting,
    InjectPulse,
    StopInjecting,
    StopAndFinish,
}

/// <summary>
/// 确定性、平台无关的长截图自动滚动状态机（与 mac ScrollingCaptureAutoScrollStateMachine 一致）。
/// </summary>
public sealed class ScrollingAutoScrollStateMachine
{
    private bool _awaitingPulseResult;
    private bool _progressedSinceLastPulse;

    public ScrollingAutoScrollStateMachine(int maxStallPulses = ScrollingAutoScrollPolicy.MaxStallPulses)
    {
        MaxStallPulses = Math.Max(1, maxStallPulses);
    }

    public int MaxStallPulses { get; }
    public ScrollingAutoScrollState State { get; private set; } = ScrollingAutoScrollState.Manual;
    public int StallPulseCount { get; private set; }
    public int StripCount { get; private set; }
    public bool HasUnresolvedGap { get; private set; }
    public bool IsRunning => State == ScrollingAutoScrollState.Running;

    public ScrollingAutoScrollAction Start()
    {
        switch (State)
        {
            case ScrollingAutoScrollState.Running:
            case ScrollingAutoScrollState.FinishedAtBottom:
            case ScrollingAutoScrollState.FinishedAtLimit:
                return ScrollingAutoScrollAction.None;

            default:
                if (HasUnresolvedGap)
                {
                    State = ScrollingAutoScrollState.PausedByGap;
                    return ScrollingAutoScrollAction.None;
                }
                State = ScrollingAutoScrollState.Running;
                ClearPulseTracking();
                return ScrollingAutoScrollAction.StartInjecting;
        }
    }

    public ScrollingAutoScrollAction PauseByUser()
    {
        if (State != ScrollingAutoScrollState.Running) return ScrollingAutoScrollAction.None;
        State = ScrollingAutoScrollState.PausedByUser;
        ClearPulseTracking();
        return ScrollingAutoScrollAction.StopInjecting;
    }

    public ScrollingAutoScrollAction Toggle() => IsRunning ? PauseByUser() : Start();

    public ScrollingAutoScrollAction RecordUserInterruption() => PauseByUser();

    public ScrollingAutoScrollAction RecordPulseTick()
    {
        if (State != ScrollingAutoScrollState.Running) return ScrollingAutoScrollAction.None;

        if (HasUnresolvedGap)
        {
            State = ScrollingAutoScrollState.PausedByGap;
            ClearPulseTracking();
            return ScrollingAutoScrollAction.StopInjecting;
        }

        if (_awaitingPulseResult)
        {
            if (_progressedSinceLastPulse)
            {
                StallPulseCount = 0;
            }
            else
            {
                StallPulseCount++;
                if (StallPulseCount >= MaxStallPulses)
                {
                    ClearPulseTracking();
                    if (StripCount > 1)
                    {
                        State = ScrollingAutoScrollState.FinishedAtBottom;
                        return ScrollingAutoScrollAction.StopAndFinish;
                    }
                    State = ScrollingAutoScrollState.PausedNotScrollable;
                    return ScrollingAutoScrollAction.StopInjecting;
                }
            }
        }

        _awaitingPulseResult = true;
        _progressedSinceLastPulse = false;
        return ScrollingAutoScrollAction.InjectPulse;
    }

    public void RecordStripProgress(int newStripCount)
    {
        var clamped = Math.Max(0, newStripCount);
        if (clamped > StripCount && clamped > 1)
        {
            StripCount = clamped;
            HasUnresolvedGap = false;
            if (State == ScrollingAutoScrollState.PausedByGap)
            {
                State = ScrollingAutoScrollState.Manual;
            }
            else if (State == ScrollingAutoScrollState.Running)
            {
                _progressedSinceLastPulse = true;
                StallPulseCount = 0;
            }
        }
        else if (clamped > StripCount)
        {
            StripCount = clamped;
        }
    }

    public ScrollingAutoScrollAction RecordCoverageGap(bool hasGap)
    {
        if (State is ScrollingAutoScrollState.FinishedAtBottom or ScrollingAutoScrollState.FinishedAtLimit)
            return ScrollingAutoScrollAction.None;
        HasUnresolvedGap = hasGap;
        if (hasGap)
        {
            if (State != ScrollingAutoScrollState.Running) return ScrollingAutoScrollAction.None;
            State = ScrollingAutoScrollState.PausedByGap;
            ClearPulseTracking();
            return ScrollingAutoScrollAction.StopInjecting;
        }
        if (State == ScrollingAutoScrollState.PausedByGap)
            State = ScrollingAutoScrollState.Manual;
        return ScrollingAutoScrollAction.None;
    }

    public ScrollingAutoScrollAction RecordLimitReached()
    {
        if (State is ScrollingAutoScrollState.FinishedAtBottom or ScrollingAutoScrollState.FinishedAtLimit)
            return ScrollingAutoScrollAction.None;
        var wasRunning = State == ScrollingAutoScrollState.Running;
        State = ScrollingAutoScrollState.FinishedAtLimit;
        HasUnresolvedGap = false;
        ClearPulseTracking();
        return wasRunning ? ScrollingAutoScrollAction.StopInjecting : ScrollingAutoScrollAction.None;
    }

    public void Reset()
    {
        State = ScrollingAutoScrollState.Manual;
        StripCount = 0;
        HasUnresolvedGap = false;
        ClearPulseTracking();
    }

    private void ClearPulseTracking()
    {
        StallPulseCount = 0;
        _awaitingPulseResult = false;
        _progressedSinceLastPulse = false;
    }
}
