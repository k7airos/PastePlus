using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class PinZoomPolicyTests
{
    // ───────────── M3: 光标锚点缩放 & 屏幕边缘柔和回落 ─────────────

    [Fact]
    public void ZoomedImageOriginKeepsAnchorPixelGluedAcrossZoomInAndOut()
    {
        var baseRect = new PinRect(200, 120, 600, 400);
        const double pointerX = 650.0; // u = 0.75
        const double pointerY = 220.0; // v = 0.25

        var zoomedOrigin = PinZoomPolicy.ZoomedImageOrigin(
            baseRect,
            newWidth: baseRect.Width * 3.5,
            newHeight: baseRect.Height * 3.5,
            anchorX: pointerX,
            anchorY: pointerY);

        var zoomedRect = new PinRect(zoomedOrigin.X, zoomedOrigin.Y, baseRect.Width * 3.5, baseRect.Height * 3.5);
        Assert.Equal(0.75, (pointerX - zoomedRect.X) / zoomedRect.Width, 6);
        Assert.Equal(0.25, (pointerY - zoomedRect.Y) / zoomedRect.Height, 6);

        var restoredOrigin = PinZoomPolicy.ZoomedImageOrigin(
            zoomedRect,
            newWidth: baseRect.Width,
            newHeight: baseRect.Height,
            anchorX: pointerX,
            anchorY: pointerY);

        Assert.Equal(baseRect.X, restoredOrigin.X, 6);
        Assert.Equal(baseRect.Y, restoredOrigin.Y, 6);
    }

    [Fact]
    public void ZoomedImageOriginClampsOutsideAnchorToUnitSquare()
    {
        var baseRect = new PinRect(200, 120, 600, 400);
        var origin = PinZoomPolicy.ZoomedImageOrigin(
            baseRect,
            newWidth: 300,
            newHeight: 200,
            anchorX: 50,
            anchorY: 700);

        Assert.Equal(50.0, origin.X, 6);
        Assert.Equal(500.0, origin.Y, 6);
    }

    [Fact]
    public void ZoomedImageOriginHandlesNonFiniteAnchorGracefully()
    {
        var baseRect = new PinRect(100, 100, 400, 200);
        var origin = PinZoomPolicy.ZoomedImageOrigin(
            baseRect,
            newWidth: 800,
            newHeight: 400,
            anchorX: double.NaN,
            anchorY: double.PositiveInfinity);

        // 回退到中心锚点 (300, 200) -> 800x400 的原点为 (-100, 0)。
        Assert.Equal(-100.0, origin.X, 6);
        Assert.Equal(0.0, origin.Y, 6);
    }

    [Fact]
    public void SettledImageOriginLeavesWellPlacedPinUntouched()
    {
        var visible = new PinRect(0, 0, 1440, 875);
        var inside = new PinRect(100, 100, 500, 400);

        var settled = PinZoomPolicy.SettledImageOrigin(inside, visible, margin: 8);
        Assert.Equal(inside.X, settled.X, 6);
        Assert.Equal(inside.Y, settled.Y, 6);
    }

    [Fact]
    public void SettledImageOriginPullsOffscreenSmallPinToDpiScaledMargin()
    {
        var visible = new PinRect(0, 0, 1920, 1040);
        var marginPx = PinZoomPolicy.DefaultEdgeMarginDip * 1.5; // 150% DPI -> 12px
        var offEdge = new PinRect(-120, 800, 400, 350);

        var settled = PinZoomPolicy.SettledImageOrigin(offEdge, visible, margin: marginPx);
        Assert.Equal(12.0, settled.X, 6);
        Assert.Equal(1040.0 - 12.0 - 350.0, settled.Y, 6);
    }

    [Fact]
    public void SettledImageOriginPreventsSingleSideGapOnOversizedPin()
    {
        var visible = new PinRect(0, 0, 1440, 875);

        // 已覆盖工作区两端时保持原位不跳动。
        var covering = new PinRect(-200, -150, 1800, 1200);
        var settledCovering = PinZoomPolicy.SettledImageOrigin(covering, visible, margin: 8);
        Assert.Equal(-200.0, settledCovering.X, 6);
        Assert.Equal(-150.0, settledCovering.Y, 6);

        // 左侧出现留白悬空时贴齐左边界。
        var leftGap = new PinRect(200, -100, 1800, 1200);
        var settledLeft = PinZoomPolicy.SettledImageOrigin(leftGap, visible, margin: 8);
        Assert.Equal(0.0, settledLeft.X, 6);
        Assert.Equal(-100.0, settledLeft.Y, 6);

        // 右侧出现留白悬空时贴齐右边界。
        var rightGap = new PinRect(-500, 50, 1800, 1200);
        var settledRight = PinZoomPolicy.SettledImageOrigin(rightGap, visible, margin: 8);
        Assert.Equal(1440.0 - 1800.0, settledRight.X, 6);
        Assert.Equal(0.0, settledRight.Y, 6);
    }

    [Fact]
    public void SettledImageOriginClampsTightFitPinInsideVisibleBoundsWithoutMarginOverflow()
    {
        // 图片略小于工作区但容不下双侧 8px 边距（例如 1432px 在 1440px 屏内）。
        var visible = new PinRect(0, 0, 1440, 900);
        var tight = new PinRect(-30, 40, 1432, 892);

        var settled = PinZoomPolicy.SettledImageOrigin(tight, visible, margin: 8);
        Assert.Equal(0.0, settled.X, 6);
        Assert.Equal(8.0, settled.Y, 6);
    }

    // ───────────── M2: 捏合、智能缩放与顺滑滚动过滤 ─────────────

    [Fact]
    public void ScaleAfterMagnificationMatchesExponentialClampContract()
    {
        Assert.True(PinZoomPolicy.ScaleAfterMagnification(1.0, 0.2) > 1.2);
        Assert.True(PinZoomPolicy.ScaleAfterMagnification(1.0, -0.2) < 0.85);
        Assert.Equal(PinLayout.MaxZoom, PinZoomPolicy.ScaleAfterMagnification(4.8, 0.5), 6);
        Assert.Equal(PinLayout.MinZoom, PinZoomPolicy.ScaleAfterMagnification(0.11, -0.5), 6);
        Assert.Equal(1.5, PinZoomPolicy.ScaleAfterMagnification(1.5, double.NaN), 6);
        Assert.Equal(1.5, PinZoomPolicy.ScaleAfterMagnification(1.5, double.PositiveInfinity), 6);
    }

    [Fact]
    public void ScaleAfterPinchFactorConvertsMultiplicativeDeltaSafely()
    {
        Assert.Equal(1.2, PinZoomPolicy.ScaleAfterPinchFactor(1.0, 1.2), 6);
        Assert.Equal(0.8, PinZoomPolicy.ScaleAfterPinchFactor(1.0, 0.8), 6);
        // 极端因子受 ±0.5 对数步进保护。
        Assert.Equal(Math.Exp(0.5), PinZoomPolicy.ScaleAfterPinchFactor(1.0, 10.0), 6);
        Assert.Equal(1.4, PinZoomPolicy.ScaleAfterPinchFactor(1.4, 0), 6);
        Assert.Equal(1.4, PinZoomPolicy.ScaleAfterPinchFactor(1.4, -1.0), 6);
    }

    [Fact]
    public void ScaleAfterScrollFiltersMomentumAndHorizontalDominantSwipes()
    {
        var preciseUp = PinZoomPolicy.ScaleAfterScroll(
            current: 1.0,
            deltaY: 12,
            deltaX: 0,
            isDirectionInverted: true,
            hasPreciseDeltas: true,
            isMomentum: false);
        Assert.NotNull(preciseUp);
        Assert.True(preciseUp!.Value > 1.0);

        var coarseDown = PinZoomPolicy.ScaleAfterScroll(
            current: 1.0,
            deltaY: 5,
            deltaX: 0,
            isDirectionInverted: false,
            hasPreciseDeltas: false,
            isMomentum: false);
        Assert.NotNull(coarseDown);
        Assert.True(coarseDown!.Value < 1.0);

        // 精确触控板惯性阶段被忽略。
        Assert.Null(PinZoomPolicy.ScaleAfterScroll(
            current: 1.2,
            deltaY: 10,
            deltaX: 0,
            isDirectionInverted: true,
            hasPreciseDeltas: true,
            isMomentum: true));

        // 精确触控板横向主导滑动被忽略。
        Assert.Null(PinZoomPolicy.ScaleAfterScroll(
            current: 1.2,
            deltaY: 4,
            deltaX: 12,
            isDirectionInverted: true,
            hasPreciseDeltas: true,
            isMomentum: false));

        // 微小抖动或非有限值被忽略。
        Assert.Null(PinZoomPolicy.ScaleAfterScroll(1.0, 0.005, 0, true, true, false));
        Assert.Null(PinZoomPolicy.ScaleAfterScroll(1.0, double.NaN, 0, true, false, false));
    }

    [Fact]
    public void ScaleAfterSmartMagnifyTogglesBetween100And150Percent()
    {
        Assert.Equal(1.5, PinZoomPolicy.ScaleAfterSmartMagnify(1.0), 6);
        Assert.Equal(1.5, PinZoomPolicy.ScaleAfterSmartMagnify(1.005), 6);
        Assert.Equal(1.0, PinZoomPolicy.ScaleAfterSmartMagnify(1.5), 6);
        Assert.Equal(1.0, PinZoomPolicy.ScaleAfterSmartMagnify(0.6), 6);
        Assert.Equal(1.0, PinZoomPolicy.ScaleAfterSmartMagnify(2.2), 6);
    }

    [Fact]
    public void WindowsScrollGestureFilterIgnoresHorizontalAndInertiaTailWithoutBlockingMouseWheel()
    {
        var filter = new PinScrollGestureFilter();

        // 常规鼠标滚轮（120 整倍数）始终正常放大/缩小。
        var notchUp = filter.ComputeNextZoom(1.0, 120, isHorizontal: false, timestampMs: 100);
        Assert.NotNull(notchUp);
        Assert.InRange(notchUp!.Value, 1.09, 1.12);

        var notchDown = filter.ComputeNextZoom(notchUp.Value, -120, isHorizontal: false, timestampMs: 250);
        Assert.NotNull(notchDown);
        Assert.Equal(1.0, notchDown!.Value, 4);

        // 纯横向滑动与紧随其后的小幅纵向分量被忽略。
        Assert.Null(filter.ComputeNextZoom(1.0, 24, isHorizontal: true, timestampMs: 500));
        Assert.Null(filter.ComputeNextZoom(1.0, 8, isHorizontal: false, timestampMs: 516));

        // 精确触控板快滑后单调衰减惯性尾段被过滤。
        filter.Reset();
        Assert.NotNull(filter.ComputeNextZoom(1.0, 40, isHorizontal: false, timestampMs: 1000));
        Assert.NotNull(filter.ComputeNextZoom(1.02, 28, isHorizontal: false, timestampMs: 1016));
        Assert.NotNull(filter.ComputeNextZoom(1.03, 18, isHorizontal: false, timestampMs: 1032));
        // 第 3 次连续衰减且落入 <=12 尾段 -> 判定为惯性尾段。
        Assert.Null(filter.ComputeNextZoom(1.04, 10, isHorizontal: false, timestampMs: 1048));
        Assert.Null(filter.ComputeNextZoom(1.04, 6, isHorizontal: false, timestampMs: 1064));

        // 停顿后开始新手势，恢复响应。
        var nextGesture = filter.ComputeNextZoom(1.04, 10, isHorizontal: false, timestampMs: 1300);
        Assert.NotNull(nextGesture);
        Assert.True(nextGesture!.Value > 1.04);
    }
}
