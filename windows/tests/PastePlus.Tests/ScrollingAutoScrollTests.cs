using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

/// <summary>长截图自动滚动纯逻辑策略与状态机测试（与 mac ScrollingCaptureAutoScrollTests 对齐）。</summary>
public sealed class ScrollingAutoScrollTests
{
    [Fact]
    public void PolicyConstantsAndCalculationsStayWithinSafeBounds()
    {
        Assert.Equal(280, ScrollingAutoScrollPolicy.PulseIntervalMs);
        Assert.Equal(5, ScrollingAutoScrollPolicy.MaxStallPulses);
        Assert.Equal(7.0, ScrollingAutoScrollPolicy.UserMoveThresholdPoints);

        // 位移防抖阈值（6–8 DIP）
        Assert.False(ScrollingAutoScrollPolicy.ExceedsMoveThreshold(4, 4, 1.0)); // ~5.66 < 7
        Assert.True(ScrollingAutoScrollPolicy.ExceedsMoveThreshold(7, 0, 1.0));
        Assert.True(ScrollingAutoScrollPolicy.ExceedsMoveThreshold(5, 5, 1.0));  // ~7.07 >= 7
        // 高 DPI 缩放
        Assert.False(ScrollingAutoScrollPolicy.ExceedsMoveThreshold(10, 0, 2.0)); // 10 < 14
        Assert.True(ScrollingAutoScrollPolicy.ExceedsMoveThreshold(14, 0, 2.0));

        // macOS 像素步长对齐检验
        Assert.Equal(220, ScrollingAutoScrollPolicy.MacOSPixelStep(1000));
        Assert.Equal(196, ScrollingAutoScrollPolicy.MacOSPixelStep(700));
        Assert.Equal(112, ScrollingAutoScrollPolicy.MacOSPixelStep(400));
        Assert.Equal(34, ScrollingAutoScrollPolicy.MacOSPixelStep(120));
        Assert.Equal(20, ScrollingAutoScrollPolicy.MacOSPixelStep(50));

        // Windows WHEEL_DELTA 步长
        Assert.Equal(120, ScrollingAutoScrollPolicy.WindowsWheelDelta(320));
        Assert.Equal(240, ScrollingAutoScrollPolicy.WindowsWheelDelta(700));
        Assert.Equal(360, ScrollingAutoScrollPolicy.WindowsWheelDelta(1080));
    }

    [Fact]
    public void StartPauseToggleAndResumeFlow()
    {
        var machine = new ScrollingAutoScrollStateMachine();
        Assert.Equal(ScrollingAutoScrollState.Manual, machine.State);
        Assert.False(machine.IsRunning);
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordPulseTick());

        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Toggle());
        Assert.Equal(ScrollingAutoScrollState.Running, machine.State);
        Assert.True(machine.IsRunning);
        Assert.Equal(ScrollingAutoScrollAction.None, machine.Start());

        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());

        Assert.Equal(ScrollingAutoScrollAction.StopInjecting, machine.Toggle());
        Assert.Equal(ScrollingAutoScrollState.PausedByUser, machine.State);
        Assert.False(machine.IsRunning);
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordPulseTick());

        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Toggle());
        Assert.Equal(ScrollingAutoScrollState.Running, machine.State);
    }

    [Fact]
    public void UserInterruptionImmediatelyPausesAndAllowsManualTakeoverAndResume()
    {
        var machine = new ScrollingAutoScrollStateMachine();
        machine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());

        Assert.Equal(ScrollingAutoScrollAction.StopInjecting, machine.RecordUserInterruption());
        Assert.Equal(ScrollingAutoScrollState.PausedByUser, machine.State);
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordUserInterruption());

        // 用户手动接管继续滚动
        machine.RecordStripProgress(2);
        machine.RecordStripProgress(3);
        Assert.Equal(ScrollingAutoScrollState.PausedByUser, machine.State);
        Assert.Equal(3, machine.StripCount);

        // 再次开启自动滚动
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());
        Assert.Equal(ScrollingAutoScrollState.Running, machine.State);
        Assert.Equal(0, machine.StallPulseCount);
    }

    [Fact]
    public void CoverageGapPausesImmediatelyBlocksRestartAndAllowsResumeAfterRecovery()
    {
        var machine = new ScrollingAutoScrollStateMachine();
        machine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        machine.RecordStripProgress(2);

        // 出现内容缺口 → 立刻暂停
        Assert.Equal(ScrollingAutoScrollAction.StopInjecting, machine.RecordCoverageGap(true));
        Assert.Equal(ScrollingAutoScrollState.PausedByGap, machine.State);
        Assert.True(machine.HasUnresolvedGap);

        // 缺口未修复前拒绝重启自动滚动
        Assert.Equal(ScrollingAutoScrollAction.None, machine.Start());
        Assert.Equal(ScrollingAutoScrollState.PausedByGap, machine.State);

        // 回滚恢复重叠后回到手动就绪态，不强行擅自重启
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordCoverageGap(false));
        Assert.False(machine.HasUnresolvedGap);
        Assert.Equal(ScrollingAutoScrollState.Manual, machine.State);

        // 用户手动再次点击自动滚动 → 正常恢复
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());
        Assert.Equal(ScrollingAutoScrollState.Running, machine.State);
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
    }

    [Fact]
    public void BottomDetectionAutoFinishesWhenMultipleStripsCaptured()
    {
        var machine = new ScrollingAutoScrollStateMachine(maxStallPulses: 5);
        machine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());

        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        machine.RecordStripProgress(2);

        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(0, machine.StallPulseCount);
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(1, machine.StallPulseCount);
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(2, machine.StallPulseCount);
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(3, machine.StallPulseCount);
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(4, machine.StallPulseCount);

        // 连续 5 次脉冲无位移且段数 > 1 → 自动触底收尾
        Assert.Equal(ScrollingAutoScrollAction.StopAndFinish, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollState.FinishedAtBottom, machine.State);
        Assert.False(machine.IsRunning);
        Assert.Equal(ScrollingAutoScrollAction.None, machine.Start());
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordPulseTick());
    }

    [Fact]
    public void StallAtFirstStripPausesWithoutExporting()
    {
        var machine = new ScrollingAutoScrollStateMachine(maxStallPulses: 4);
        machine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());

        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        machine.RecordStripProgress(1); // 首段重复汇报不视为向下推进
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.StopInjecting, machine.RecordPulseTick());

        Assert.Equal(ScrollingAutoScrollState.PausedNotScrollable, machine.State);
        Assert.False(machine.IsRunning);

        // 调整焦点后可重新启动
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());
        Assert.Equal(ScrollingAutoScrollState.Running, machine.State);
    }

    [Fact]
    public void ProgressResetsStallCounterBeforeBottom()
    {
        var machine = new ScrollingAutoScrollStateMachine(maxStallPulses: 3);
        machine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());

        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(2, machine.StallPulseCount);

        machine.RecordStripProgress(2);
        Assert.Equal(0, machine.StallPulseCount);
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollState.Running, machine.State);
    }

    [Fact]
    public void LimitReachedStopsAutoScrollImmediately()
    {
        var machine = new ScrollingAutoScrollStateMachine();
        machine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, machine.Start());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, machine.RecordPulseTick());

        Assert.Equal(ScrollingAutoScrollAction.StopInjecting, machine.RecordLimitReached());
        Assert.Equal(ScrollingAutoScrollState.FinishedAtLimit, machine.State);
        Assert.False(machine.IsRunning);
        Assert.Equal(ScrollingAutoScrollAction.None, machine.Start());
        Assert.Equal(ScrollingAutoScrollAction.None, machine.RecordPulseTick());

        machine.Reset();
        Assert.Equal(ScrollingAutoScrollState.Manual, machine.State);
        Assert.Equal(0, machine.StripCount);
        Assert.False(machine.HasUnresolvedGap);
    }

    [Fact]
    public void StripProgressExitsPausedByGapAndTerminalStatesStayImmutable()
    {
        // Bug 4 regression: 新条带直接消除缺口时必须退出 PausedByGap -> Manual，不卡死在缺口暂停态。
        var gapMachine = new ScrollingAutoScrollStateMachine();
        gapMachine.RecordStripProgress(1);
        Assert.Equal(ScrollingAutoScrollAction.None, gapMachine.RecordCoverageGap(true));
        Assert.Equal(ScrollingAutoScrollAction.None, gapMachine.Start());
        Assert.Equal(ScrollingAutoScrollState.PausedByGap, gapMachine.State);
        gapMachine.RecordStripProgress(2);
        Assert.False(gapMachine.HasUnresolvedGap);
        Assert.Equal(ScrollingAutoScrollState.Manual, gapMachine.State);

        // Bug 5 regression: 终态 FinishedAtBottom 不得被迟到的 Limit / Gap 回调覆写。
        var terminalMachine = new ScrollingAutoScrollStateMachine(maxStallPulses: 2);
        terminalMachine.RecordStripProgress(2);
        Assert.Equal(ScrollingAutoScrollAction.StartInjecting, terminalMachine.Start());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, terminalMachine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.InjectPulse, terminalMachine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollAction.StopAndFinish, terminalMachine.RecordPulseTick());
        Assert.Equal(ScrollingAutoScrollState.FinishedAtBottom, terminalMachine.State);

        Assert.Equal(ScrollingAutoScrollAction.None, terminalMachine.RecordLimitReached());
        Assert.Equal(ScrollingAutoScrollState.FinishedAtBottom, terminalMachine.State);
        Assert.Equal(ScrollingAutoScrollAction.None, terminalMachine.RecordCoverageGap(true));
        Assert.False(terminalMachine.HasUnresolvedGap);
        Assert.Equal(ScrollingAutoScrollState.FinishedAtBottom, terminalMachine.State);
    }

    [Fact]
    public void SafeTargetPointAvoidsHudOverlap()
    {
        var center = ScrollingAutoScrollPolicy.SafeTargetPoint(100, 100, 600, 500, (250, 10, 650, 80));
        Assert.Equal((400, 350), center);

        var avoided = ScrollingAutoScrollPolicy.SafeTargetPoint(100, 100, 600, 500, (200, 310, 600, 390));
        Assert.Equal((400, 475), avoided);
    }
}
