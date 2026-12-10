namespace PastePlus.Core.Presentation;

/// <summary>屏幕或工作区坐标系下的浮点矩形（物理像素或 DIP，由调用方统一单位）。</summary>
public readonly record struct PinRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
}

/// <summary>屏幕坐标系下的二维浮点坐标点。</summary>
public readonly record struct PinPoint(double X, double Y);

/// <summary>
/// 贴图缩放与边缘回落计算策略（对齐 macOS <c>PinZoomPolicy</c>）：
/// 覆盖鼠标滚轮、精确触控板双指捏合、顺滑滑动过滤、智能缩放（100% ↔ 150%）、
/// 光标锚点缩放（零漂移）以及缩放结束后向屏幕工作区的柔和回落。
/// </summary>
/// <remarks>
/// 与 macOS 的差异：缩放范围沿用 Windows 既有的 <see cref="PinLayout.MinZoom"/>–<see cref="PinLayout.MaxZoom"/>（0.1–5.0，macOS 为 0.35–4.0），
/// 以与现有贴图持久化和历史兼容保持一致。
/// </remarks>
public static class PinZoomPolicy
{
    /// <summary>缩放回落时在屏幕工作区四周保留的默认安全边距（DIP / pt，与 macOS 8pt 对齐）。</summary>
    public const double DefaultEdgeMarginDip = 8.0;

    /// <summary>Windows 滚轮一格（120）换算到统一缩放步进的比例，使常规滚轮每格约缩放 10%。</summary>
    public const double WindowsWheelUnitsPerStep = 15.0;

    /// <summary>Windows 精确触控板捏合（Ctrl+Wheel）一格（120）对应的对数缩放倍率。</summary>
    public const double WindowsPinchMagnificationPerNotch = 0.14;

    public static double ScaleAfterMagnification(double current, double magnification)
    {
        var safeCurrent = PinLayout.ClampZoom(current);
        if (!double.IsFinite(magnification)) return safeCurrent;
        var clampedStep = Math.Clamp(magnification, -0.5, 0.5);
        return PinLayout.ClampZoom(safeCurrent * Math.Exp(clampedStep));
    }

    /// <summary>将 WinUI <c>ManipulationDelta.Scale</c> 乘数因子转换为对数捏合步进并夹紧。</summary>
    public static double ScaleAfterPinchFactor(double current, double scaleFactor)
    {
        var safeCurrent = PinLayout.ClampZoom(current);
        if (!double.IsFinite(scaleFactor) || scaleFactor <= 0) return safeCurrent;
        return ScaleAfterMagnification(safeCurrent, Math.Log(scaleFactor));
    }

    /// <summary>将 Windows 精确触控板投递的 Ctrl+Wheel 增量换算为捏合对数步进。</summary>
    public static double MagnificationFromWindowsPinchWheel(int wheelDelta) =>
        wheelDelta / 120.0 * WindowsPinchMagnificationPerNotch;

    public static double? ScaleAfterScroll(
        double current,
        double deltaY,
        double deltaX,
        bool isDirectionInverted,
        bool hasPreciseDeltas,
        bool isMomentum)
    {
        if (hasPreciseDeltas && isMomentum) return null;
        if (hasPreciseDeltas && Math.Abs(deltaX) > Math.Abs(deltaY)) return null;
        if (!double.IsFinite(deltaY) || Math.Abs(deltaY) <= 0.01) return null;

        var safeCurrent = PinLayout.ClampZoom(current);
        var direction = isDirectionInverted ? 1.0 : -1.0;
        var sensitivity = hasPreciseDeltas ? 0.006 : 0.012;
        var step = Math.Clamp(deltaY * direction * sensitivity, -0.35, 0.35);
        return PinLayout.ClampZoom(safeCurrent * Math.Exp(step));
    }

    /// <summary>智能缩放：偏离 100%（±1%）时回到 100%，在 100% 附近时放大到 150%。</summary>
    public static double ScaleAfterSmartMagnify(double current) =>
        Math.Abs(PinLayout.ClampZoom(current) - 1.0) > 0.01 ? 1.0 : 1.5;

    /// <summary>
    /// 计算在屏幕坐标 <paramref name="anchorX"/>/<paramref name="anchorY"/> 处缩放后的图片左上角坐标，
    /// 使光标所指图像像素点在缩放前后保持静止不漂移；光标落在图像外时将锚点夹紧至 [0, 1]。
    /// </summary>
    public static PinPoint ZoomedImageOrigin(
        PinRect currentImageRect,
        double newWidth,
        double newHeight,
        double anchorX,
        double anchorY)
    {
        var safeAnchorX = double.IsFinite(anchorX) ? anchorX : currentImageRect.CenterX;
        var safeAnchorY = double.IsFinite(anchorY) ? anchorY : currentImageRect.CenterY;
        var safeNewWidth = double.IsFinite(newWidth) && newWidth > 0 ? newWidth : Math.Max(1.0, currentImageRect.Width);
        var safeNewHeight = double.IsFinite(newHeight) && newHeight > 0 ? newHeight : Math.Max(1.0, currentImageRect.Height);

        var u = currentImageRect.Width > 0
            ? Math.Clamp((safeAnchorX - currentImageRect.X) / currentImageRect.Width, 0.0, 1.0)
            : 0.5;
        var v = currentImageRect.Height > 0
            ? Math.Clamp((safeAnchorY - currentImageRect.Y) / currentImageRect.Height, 0.0, 1.0)
            : 0.5;

        return new PinPoint(safeAnchorX - u * safeNewWidth, safeAnchorY - v * safeNewHeight);
    }

    /// <summary>
    /// 缩放结束后柔和校准位置：能放进屏幕工作区时四周留出 <paramref name="margin"/> 安全边距；
    /// 单轴尺寸大于工作区时避免一侧留白悬空、另一侧却伸出屏外。
    /// </summary>
    public static PinPoint SettledImageOrigin(
        PinRect imageRect,
        PinRect visibleFrame,
        double margin = DefaultEdgeMarginDip)
    {
        var safeMargin = double.IsFinite(margin) && margin >= 0 ? margin : DefaultEdgeMarginDip;
        return new PinPoint(
            SettleAxis(imageRect.X, imageRect.Width, visibleFrame.X, visibleFrame.Right, safeMargin),
            SettleAxis(imageRect.Y, imageRect.Height, visibleFrame.Y, visibleFrame.Bottom, safeMargin));
    }

    /// <summary>缩放过程中的兜底安全边界：确保至少保留 <paramref name="minVisiblePx"/> 像素可见，不抢占结束后的柔和回落。</summary>
    public static PinPoint ClampOriginDuringZoom(
        double originX,
        double originY,
        double width,
        double height,
        PinRect visibleFrame,
        double minVisiblePx = PinLayout.MinimumVisibleEdgePx)
    {
        var safeW = Math.Max(1.0, double.IsFinite(width) ? width : 1.0);
        var safeH = Math.Max(1.0, double.IsFinite(height) ? height : 1.0);
        var visible = Math.Max(0.0, double.IsFinite(minVisiblePx) ? minVisiblePx : PinLayout.MinimumVisibleEdgePx);

        var minX = visibleFrame.X + visible - safeW;
        var maxX = visibleFrame.Right - visible;
        var minY = visibleFrame.Y + visible - safeH;
        var maxY = visibleFrame.Bottom - visible;

        var clampedX = minX <= maxX
            ? Math.Clamp(double.IsFinite(originX) ? originX : visibleFrame.X, minX, maxX)
            : visibleFrame.X + (visibleFrame.Width - safeW) / 2.0;
        var clampedY = minY <= maxY
            ? Math.Clamp(double.IsFinite(originY) ? originY : visibleFrame.Y, minY, maxY)
            : visibleFrame.Y + (visibleFrame.Height - safeH) / 2.0;

        return new PinPoint(clampedX, clampedY);
    }

    private static double SettleAxis(
        double minVal,
        double length,
        double boundsMin,
        double boundsMax,
        double margin)
    {
        var span = boundsMax - boundsMin;
        if (span <= 0) return boundsMin;

        var safeLength = Math.Max(0.0, double.IsFinite(length) ? length : 0.0);
        var safeMinVal = double.IsFinite(minVal) ? minVal : boundsMin;

        if (safeLength <= span - margin * 2.0)
        {
            return Math.Clamp(safeMinVal, boundsMin + margin, boundsMax - margin - safeLength);
        }
        if (safeLength <= span)
        {
            return Math.Clamp(safeMinVal, boundsMin, boundsMax - safeLength);
        }
        return Math.Clamp(safeMinVal, boundsMax - safeLength, boundsMin);
    }
}

/// <summary>
/// Windows 滚轮 / 精确触控板顺滑滚动过滤器：
/// 识别非 120 整倍数的精确触控板增量，过滤横向滑动分量及快滑松手后的惯性衰减尾段，
/// 再委托给 <see cref="PinZoomPolicy.ScaleAfterScroll"/> 计算缩放倍率。
/// </summary>
public sealed class PinScrollGestureFilter
{
    private const double GestureGapMs = 140.0;
    private const double HorizontalWindowMs = 50.0;
    private const double MomentumMaxIntervalMs = 45.0;
    private const int MomentumMinPeakAbs = 24;
    private const int MomentumTailThresholdAbs = 12;
    private const int MomentumDecaySamplesRequired = 3;

    private double _lastEventMs = double.NegativeInfinity;
    private double _lastPreciseMs = double.NegativeInfinity;
    private double _lastHorizontalMs = double.NegativeInfinity;
    private int _lastHorizontalAbs;
    private int _gestureSign;
    private int _gesturePeakAbs;
    private int _prevVerticalAbs;
    private int _strictDecayCount;
    private bool _inMomentumTail;

    public void Reset()
    {
        _lastEventMs = double.NegativeInfinity;
        _lastPreciseMs = double.NegativeInfinity;
        _lastHorizontalMs = double.NegativeInfinity;
        _lastHorizontalAbs = 0;
        _gestureSign = 0;
        _gesturePeakAbs = 0;
        _prevVerticalAbs = 0;
        _strictDecayCount = 0;
        _inMomentumTail = false;
    }

    public double? ComputeNextZoom(double currentZoom, int wheelDelta, bool isHorizontal, double timestampMs)
    {
        if (wheelDelta == 0) return null;

        var absDelta = Math.Abs(wheelDelta);
        var isNewGesture = timestampMs - _lastEventMs > GestureGapMs;
        if (isNewGesture)
        {
            _gestureSign = 0;
            _gesturePeakAbs = 0;
            _prevVerticalAbs = 0;
            _strictDecayCount = 0;
            _inMomentumTail = false;
        }

        if (isHorizontal)
        {
            _lastHorizontalMs = timestampMs;
            _lastHorizontalAbs = absDelta;
            if (absDelta % 120 != 0) _lastPreciseMs = timestampMs;
            _lastEventMs = timestampMs;
            return null;
        }

        var isPreciseDelta = absDelta % 120 != 0 || (timestampMs - _lastPreciseMs <= GestureGapMs);
        if (absDelta % 120 != 0) _lastPreciseMs = timestampMs;

        var intervalMs = timestampMs - _lastEventMs;
        _lastEventMs = timestampMs;

        var sign = Math.Sign(wheelDelta);
        if (sign != _gestureSign)
        {
            _gestureSign = sign;
            _gesturePeakAbs = absDelta;
            _prevVerticalAbs = absDelta;
            _strictDecayCount = 0;
            _inMomentumTail = false;
        }
        else if (isPreciseDelta)
        {
            if (absDelta > _gesturePeakAbs) _gesturePeakAbs = absDelta;

            if (_inMomentumTail)
            {
                // 新的加速推力（幅度显著回升）表示手指重新触碰滚动，解除惯性屏蔽。
                if (absDelta > _prevVerticalAbs + 2)
                {
                    _inMomentumTail = false;
                    _strictDecayCount = 0;
                }
            }
            else if (intervalMs <= MomentumMaxIntervalMs && absDelta <= _prevVerticalAbs)
            {
                if (absDelta < _prevVerticalAbs || absDelta <= MomentumTailThresholdAbs)
                {
                    _strictDecayCount++;
                }
                if (_gesturePeakAbs >= MomentumMinPeakAbs
                    && _strictDecayCount >= MomentumDecaySamplesRequired
                    && absDelta <= MomentumTailThresholdAbs)
                {
                    _inMomentumTail = true;
                }
            }
            else
            {
                _strictDecayCount = 0;
            }
            _prevVerticalAbs = absDelta;
        }

        var recentHorizontal = (timestampMs - _lastHorizontalMs <= HorizontalWindowMs) ? _lastHorizontalAbs : 0;
        var deltaY = wheelDelta / PinZoomPolicy.WindowsWheelUnitsPerStep;
        var deltaX = recentHorizontal / PinZoomPolicy.WindowsWheelUnitsPerStep;

        return PinZoomPolicy.ScaleAfterScroll(
            currentZoom,
            deltaY: deltaY,
            deltaX: deltaX,
            isDirectionInverted: true,
            hasPreciseDeltas: isPreciseDelta,
            isMomentum: isPreciseDelta && _inMomentumTail);
    }
}

/// <summary>贴图点击穿透临时解锁的修饰键快照。</summary>
public readonly record struct PinModifierKeys(bool Ctrl, bool Alt, bool Shift, bool Win)
{
    public static readonly PinModifierKeys None = new(false, false, false, false);

    /// <summary>
    /// Windows 临时解锁穿透组合键：同时按住左/右 Ctrl 与左/右 Alt，且未额外按 Shift/Win
    /// （避开全局 <c>Ctrl+Alt+Shift+P</c> 等热键误触发）。
    /// </summary>
    public bool IsTemporaryUnlockHeld => Ctrl && Alt && !Shift && !Win;
}

/// <summary>贴图鼠标穿透临时解锁状态机转换结果。</summary>
public readonly record struct PinClickThroughUnlockTransition(
    bool ShouldMonitorBeActive,
    bool UnlockedChanged,
    bool IsTemporarilyUnlocked);

/// <summary>
/// 贴图点击穿透临时解锁状态机：
/// 仅在存在至少 1 张穿透贴图时要求启动修饰键监听，全部关闭或重置时立即停监听并恢复锁定。
/// </summary>
public sealed class PinClickThroughUnlockState
{
    public bool HasClickThroughPins { get; private set; }
    public bool IsMonitorActive { get; private set; }
    public bool IsTemporarilyUnlocked { get; private set; }

    /// <summary>判断某张贴图当前是否应保持鼠标穿透（忽略鼠标输入）。</summary>
    public static bool ShouldIgnoreMouseInput(
        bool isClickThrough,
        bool isTemporarilyUnlocked,
        bool isDragging,
        bool isContextMenuOpen,
        bool isModalOpen = false) =>
        isClickThrough && !isTemporarilyUnlocked && !isDragging && !isContextMenuOpen && !isModalOpen;

    public PinClickThroughUnlockTransition UpdateHasClickThroughPins(bool hasClickThroughPins)
    {
        HasClickThroughPins = hasClickThroughPins;
        if (!hasClickThroughPins)
        {
            var wasUnlocked = IsTemporarilyUnlocked;
            IsMonitorActive = false;
            IsTemporarilyUnlocked = false;
            return new PinClickThroughUnlockTransition(
                ShouldMonitorBeActive: false,
                UnlockedChanged: wasUnlocked,
                IsTemporarilyUnlocked: false);
        }

        IsMonitorActive = true;
        return new PinClickThroughUnlockTransition(
            ShouldMonitorBeActive: true,
            UnlockedChanged: false,
            IsTemporarilyUnlocked: IsTemporarilyUnlocked);
    }

    public PinClickThroughUnlockTransition UpdateModifiers(PinModifierKeys keys)
    {
        if (!HasClickThroughPins || !IsMonitorActive)
        {
            var wasUnlocked = IsTemporarilyUnlocked;
            IsTemporarilyUnlocked = false;
            return new PinClickThroughUnlockTransition(
                ShouldMonitorBeActive: false,
                UnlockedChanged: wasUnlocked,
                IsTemporarilyUnlocked: false);
        }

        var nextUnlocked = keys.IsTemporaryUnlockHeld;
        var changed = nextUnlocked != IsTemporarilyUnlocked;
        IsTemporarilyUnlocked = nextUnlocked;
        return new PinClickThroughUnlockTransition(
            ShouldMonitorBeActive: true,
            UnlockedChanged: changed,
            IsTemporarilyUnlocked: nextUnlocked);
    }

    /// <summary>关闭/退出/异常兜底：强制停止监听并恢复穿透锁定。</summary>
    public PinClickThroughUnlockTransition ForceLock()
    {
        var wasUnlocked = IsTemporarilyUnlocked;
        HasClickThroughPins = false;
        IsMonitorActive = false;
        IsTemporarilyUnlocked = false;
        return new PinClickThroughUnlockTransition(
            ShouldMonitorBeActive: false,
            UnlockedChanged: wasUnlocked,
            IsTemporarilyUnlocked: false);
    }
}
