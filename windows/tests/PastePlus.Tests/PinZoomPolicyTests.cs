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

    // ───────────── A3: Ctrl+Alt 穿透临时解锁状态机 ─────────────

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, true, true, false, false)]  // Ctrl+Alt+Shift 避开全局 Ctrl+Alt+Shift+P
    [InlineData(true, true, false, true, false)]  // Ctrl+Alt+Win 避开系统组合键
    [InlineData(true, true, true, true, false)]
    public void PinModifierKeysRequiresExactCtrlAndAltWithoutShiftOrWin(
        bool ctrl,
        bool alt,
        bool shift,
        bool win,
        bool expected)
    {
        var keys = new PinModifierKeys(ctrl, alt, shift, win);
        Assert.Equal(expected, keys.IsTemporaryUnlockHeld);
    }

    [Fact]
    public void ClickThroughUnlockStateOnlyMonitorsWhenClickThroughPinsExistAndLocksOnReleaseOrClear()
    {
        var state = new PinClickThroughUnlockState();
        Assert.False(state.IsMonitorActive);
        Assert.False(state.IsTemporarilyUnlocked);

        // 无穿透贴图时：即便收到 Ctrl+Alt 也不会解锁或激活监听。
        var ignored = state.UpdateModifiers(new PinModifierKeys(Ctrl: true, Alt: true, Shift: false, Win: false));
        Assert.False(ignored.ShouldMonitorBeActive);
        Assert.False(ignored.IsTemporarilyUnlocked);
        Assert.False(state.IsMonitorActive);

        // 存在穿透贴图时：按需启动监听。
        var started = state.UpdateHasClickThroughPins(true);
        Assert.True(started.ShouldMonitorBeActive);
        Assert.False(started.IsTemporarilyUnlocked);
        Assert.True(state.IsMonitorActive);

        // 按住 Ctrl+Alt -> 临时解锁。
        var unlocked = state.UpdateModifiers(new PinModifierKeys(Ctrl: true, Alt: true, Shift: false, Win: false));
        Assert.True(unlocked.UnlockedChanged);
        Assert.True(unlocked.IsTemporarilyUnlocked);
        Assert.True(state.IsTemporarilyUnlocked);

        // 额外按下 Shift（例如准备按 Ctrl+Alt+Shift+P）-> 立即恢复锁定。
        var shiftPressed = state.UpdateModifiers(new PinModifierKeys(Ctrl: true, Alt: true, Shift: true, Win: false));
        Assert.True(shiftPressed.UnlockedChanged);
        Assert.False(shiftPressed.IsTemporarilyUnlocked);

        // 再次仅按 Ctrl+Alt -> 重新临时解锁。
        Assert.True(state.UpdateModifiers(new PinModifierKeys(Ctrl: true, Alt: true, Shift: false, Win: false)).IsTemporarilyUnlocked);

        // 穿透贴图归零 -> 立即停监听并强制复位解锁态。
        var cleared = state.UpdateHasClickThroughPins(false);
        Assert.False(cleared.ShouldMonitorBeActive);
        Assert.True(cleared.UnlockedChanged);
        Assert.False(cleared.IsTemporarilyUnlocked);
        Assert.False(state.IsMonitorActive);
        Assert.False(state.IsTemporarilyUnlocked);
    }

    [Fact]
    public void ClickThroughUnlockStateForceLockResetsEverything()
    {
        var state = new PinClickThroughUnlockState();
        state.UpdateHasClickThroughPins(true);
        state.UpdateModifiers(new PinModifierKeys(Ctrl: true, Alt: true, Shift: false, Win: false));
        Assert.True(state.IsMonitorActive);
        Assert.True(state.IsTemporarilyUnlocked);

        var locked = state.ForceLock();
        Assert.False(locked.ShouldMonitorBeActive);
        Assert.True(locked.UnlockedChanged);
        Assert.False(locked.IsTemporarilyUnlocked);
        Assert.False(state.HasClickThroughPins);
        Assert.False(state.IsMonitorActive);
        Assert.False(state.IsTemporarilyUnlocked);
    }

    [Theory]
    [InlineData(false, false, false, false, false, false)] // 非穿透贴图：始终接收鼠标
    [InlineData(true, false, false, false, false, true)]   // 穿透贴图常规态：忽略鼠标
    [InlineData(true, true, false, false, false, false)]   // 穿透贴图 + 按住 Ctrl+Alt：临时接收鼠标
    [InlineData(true, false, true, false, false, false)]   // 穿透贴图拖拽中（即使中途松开 Ctrl+Alt）：继续完成拖拽
    [InlineData(true, false, false, true, false, false)]   // 穿透贴图右键菜单打开中：保持可点击直到关闭菜单
    [InlineData(true, false, false, false, true, false)]   // 穿透贴图内嵌模态浮层（新建收藏夹）打开中：松开 Ctrl+Alt 仍保持可交互
    public void ShouldIgnoreMouseInputRespectsTemporaryUnlockDragContextMenuAndModal(
        bool isClickThrough,
        bool isTemporarilyUnlocked,
        bool isDragging,
        bool isContextMenuOpen,
        bool isModalOpen,
        bool expectedIgnore)
    {
        Assert.Equal(
            expectedIgnore,
            PinClickThroughUnlockState.ShouldIgnoreMouseInput(
                isClickThrough,
                isTemporarilyUnlocked,
                isDragging,
                isContextMenuOpen,
                isModalOpen));
    }
}
