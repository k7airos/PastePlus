using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace PastePlus.App.Views;

/// <summary>
/// 统一动效门面（Design System 2.0 §5.2）：所有时长令牌集中管理，
/// 并实时读取系统“动画效果”开关（严禁静态只读缓存一次）。
/// </summary>
internal static class Motion
{
    public const int PressMs = 80;
    public const int HoverMs = 120;
    public const int SelectMs = 180;
    public const int PopoverInMs = 160;
    public const int PopoverOutMs = 100;
    public const int PanelInMs = 160;
    public const int PanelOutMs = 125;
    public const int DragReturnMs = 240;
    public const int PinHudMs = 1600;
    public const int TooltipInitialMs = 500;
    public const int TooltipChainedMs = 100;
    public const int TooltipGraceMs = 300;
    public const int AiHoverDelayMs = 250;
    public const int UndoBannerMs = 5000;
    public const int CaptureRestoreToastMs = 2500;

    private static readonly UISettings UiSettings = new();

    /// <summary>运行期实时读取系统“动画效果”开关（Reduce Motion 铁律 #5）。</summary>
    public static bool AnimationsEnabled => UiSettings.AnimationsEnabled;

    /// <summary>底色过渡（悬停 120ms、按下 80ms）；系统关闭动画时返回 null，颜色瞬时切换。</summary>
    public static BrushTransition? ColorTransition(int milliseconds) =>
        AnimationsEnabled ? new BrushTransition { Duration = TimeSpan.FromMilliseconds(milliseconds) } : null;

    /// <summary>兼容既有调用方别名，与 <see cref="AnimationsEnabled"/> 同步实时读取。</summary>
    public static bool IsEnabled => AnimationsEnabled;

    public static EasingFunctionBase Out => new CubicEase { EasingMode = EasingMode.EaseOut };
    public static EasingFunctionBase In => new CubicEase { EasingMode = EasingMode.EaseIn };
    /// <summary>略微冲过头再回来。</summary>
    public static EasingFunctionBase Spring(double amplitude = 0.5) => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = amplitude };

    /// <summary>面板滑入减速曲线 cubic-bezier(0.32, 0.72, 0, 1)。</summary>
    public static double EasePanelIn(double t) => EvaluateCubicBezier(t, 0.32, 0.72, 0.0, 1.0);

    /// <summary>通用退场加速曲线 cubic-bezier(0.3, 0, 1, 1)。</summary>
    public static double EaseAccelerateOut(double t) => EvaluateCubicBezier(t, 0.30, 0.0, 1.0, 1.0);

    /// <summary>浮层入场减速曲线 cubic-bezier(0, 0, 0, 1)。</summary>
    public static double EaseDecelerateIn(double t) => EvaluateCubicBezier(t, 0.0, 0.0, 0.0, 1.0);

    /// <summary>屏内切换标准曲线 cubic-bezier(0.2, 0, 0, 1)。</summary>
    public static double EaseStandard(double t) => EvaluateCubicBezier(t, 0.20, 0.0, 0.0, 1.0);

    /// <summary>由归一化时间 t∈[0,1] 牛顿迭代求解三次贝塞尔纵坐标。</summary>
    public static double EvaluateCubicBezier(double t, double x1, double y1, double x2, double y2)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        var s = t;
        for (var i = 0; i < 8; i++)
        {
            var slope = BezierDerivative(s, x1, x2);
            if (Math.Abs(slope) < 1e-6) break;
            s = Math.Clamp(s - (BezierSample(s, x1, x2) - t) / slope, 0.0, 1.0);
        }
        return BezierSample(s, y1, y2);
    }

    /// <param name="property">透明度或变换上的属性，例如 Opacity、TranslateY、ScaleX。</param>
    /// <param name="from">不写时从现在的值开始。</param>
    /// <param name="delay">等多少秒再开始，这期间保持现在的值。</param>
    public static void To(DependencyObject target, string property, double to, double seconds, EasingFunctionBase? easing = null, double? from = null, double delay = 0)
    {
        var enabled = AnimationsEnabled;
        // 关闭系统动画时：空间位移/缩放全部 0ms 直达终态；纯透明度过渡收敛至 ≤100ms（Reduce Motion 铁律 #1/#2）。
        var effectiveSeconds = enabled
            ? seconds
            : string.Equals(property, "Opacity", StringComparison.Ordinal)
                ? Math.Min(seconds, 0.10)
                : 0;
        var effectiveDelay = enabled ? delay : 0;
        Begin(target, property, new DoubleAnimation
        {
            From = enabled ? from : null,
            To = to,
            BeginTime = TimeSpan.FromSeconds(effectiveDelay),
            Duration = new Duration(TimeSpan.FromSeconds(Math.Max(0, effectiveSeconds))),
            EasingFunction = easing ?? Out,
        });
    }

    /// <param name="keys">第几秒走到哪个值。</param>
    public static void Through(DependencyObject target, string property, params (double At, double Value)[] keys)
    {
        if (keys.Length == 0) return;
        if (!AnimationsEnabled)
        {
            To(target, property, keys[^1].Value, 0);
            return;
        }
        var animation = new DoubleAnimationUsingKeyFrames();
        foreach (var (at, value) in keys)
        {
            animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at)), Value = value, EasingFunction = Out });
        }
        Begin(target, property, animation);
    }

    private static void Begin(DependencyObject target, string property, Timeline animation)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        var story = new Storyboard();
        story.Children.Add(animation);
        story.Begin();
    }

    private static double BezierSample(double s, double a, double b) =>
        3 * a * s * (1 - s) * (1 - s) + 3 * b * s * s * (1 - s) + s * s * s;

    private static double BezierDerivative(double s, double a, double b) =>
        3 * a * (1 - s) * (1 - s) + 6 * (b - a) * s * (1 - s) + 3 * (1 - b) * s * s;
}
