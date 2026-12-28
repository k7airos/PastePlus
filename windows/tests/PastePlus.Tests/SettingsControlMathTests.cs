using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using Xunit;

namespace PastePlus.Tests;

public sealed class SettingsControlMathTests
{
    [Fact]
    public void SettingsWindowIsCenteredOnTheDisplayWhereItWasOpened()
    {
        // 左侧 150% 缩放的屏幕：大小按那块屏幕换算。
        Assert.Equal((-1889, 90, 1218, 900), SettingsLayout.CenteredFrame(-2560, 0, 2560, 1080, 812, 600, 1.5));
        // 小屏幕放不下时缩到工作区。
        Assert.Equal((1920, 0, 1000, 700), SettingsLayout.CenteredFrame(1920, 0, 1000, 700, 812, 600, 2));
    }

    [Fact]
    public void SegmentedSlideMath_ClampsAndEasesMonotonically()
    {
        Assert.Equal(0.0, SegmentedSlideMath.CubicOut(-0.5), 6);
        Assert.Equal(0.0, SegmentedSlideMath.CubicOut(0.0), 6);
        Assert.Equal(1.0, SegmentedSlideMath.CubicOut(1.0), 6);
        Assert.Equal(1.0, SegmentedSlideMath.CubicOut(2.0), 6);
        Assert.Equal(1.0, SegmentedSlideMath.CubicOut(double.NaN), 6);

        var prev = 0.0;
        for (var i = 1; i <= 20; i++)
        {
            var value = SegmentedSlideMath.CubicOut(i / 20.0);
            Assert.True(value > prev);
            prev = value;
        }
        // Cubic-out starts fast: at t=0.5 it is 0.875.
        Assert.Equal(0.875, SegmentedSlideMath.CubicOut(0.5), 6);
    }

    [Fact]
    public void SegmentedSlideMath_InterpolatesUnequalSegmentWidths()
    {
        var start = SegmentedSlideMath.InterpolatePill(0, 72, 146, 58, 0.0);
        Assert.Equal(0.0, start.X, 6);
        Assert.Equal(72.0, start.Width, 6);

        var mid = SegmentedSlideMath.InterpolatePill(0, 72, 146, 58, 0.5);
        Assert.Equal(146 * 0.875, mid.X, 6);
        Assert.Equal(72 + (58 - 72) * 0.875, mid.Width, 6);

        var end = SegmentedSlideMath.InterpolatePill(0, 72, 146, 58, 1.0);
        Assert.Equal(146.0, end.X, 6);
        Assert.Equal(58.0, end.Width, 6);
    }

    [Fact]
    public void SurfaceSolidityEditState_CoalescesRapidDragIntoSingleCommit()
    {
        var state = new SurfaceSolidityEditState();
        Assert.True(state.SyncExternal(AppTheme.Glass, 0.0));

        // Same 5% step deduplicates.
        Assert.False(state.TryStagePercent(AppTheme.Glass, 1.0, out _));
        Assert.False(state.HasPending);

        // Rapid drag across several steps.
        Assert.True(state.TryStagePercent(AppTheme.Glass, 20.0, out var s1));
        Assert.Equal(0.20, s1, 6);
        Assert.False(state.TryStagePercent(AppTheme.Glass, 21.0, out _));
        Assert.True(state.TryStagePercent(AppTheme.Glass, 65.0, out var s2));
        Assert.Equal(0.65, s2, 6);
        Assert.True(state.HasPending);

        // External sync for the same theme while dragging must not overwrite slider thumb.
        Assert.False(state.SyncExternal(AppTheme.Glass, 0.0));
        Assert.Equal(0.65, state.CurrentDisplaySolidity, 6);

        // Single debounced commit takes only the latest value.
        Assert.True(state.TryTakeCommit(out var theme, out var committed));
        Assert.Equal(AppTheme.Glass, theme);
        Assert.Equal(0.65, committed, 6);
        Assert.False(state.HasPending);

        // Second commit without further drag is a no-op.
        Assert.False(state.TryTakeCommit(out _, out _));
    }

    [Fact]
    public void SurfaceSolidityEditState_SuppressesNoOpCommitWhenDraggedBackToCommitted()
    {
        var state = new SurfaceSolidityEditState();
        state.SyncExternal(AppTheme.Glass, 0.40);

        Assert.True(state.TryStagePercent(AppTheme.Glass, 75.0, out _));
        Assert.True(state.TryStagePercent(AppTheme.Glass, 40.0, out _));
        Assert.False(state.TryTakeCommit(out _, out _));
        Assert.False(state.HasPending);
    }

    [Fact]
    public void SurfaceSolidityEditState_AllowsThemeSwitchToOverridePending()
    {
        var state = new SurfaceSolidityEditState();
        state.SyncExternal(AppTheme.Glass, 0.20);
        Assert.True(state.TryStagePercent(AppTheme.Glass, 55.0, out _));

        Assert.True(state.SyncExternal(AppTheme.Ink, 0.0));
        Assert.False(state.HasPending);
        Assert.Equal(AppTheme.Ink, state.ActiveTheme);
        Assert.Equal(0.0, state.CurrentDisplaySolidity, 6);
    }

    [Fact]
    public void SurfaceOpacityEditState_PreservesGlassDefaultAndCoalesces50To100Drag()
    {
        var state = new SurfaceOpacityEditState();
        // Preserves exact 78% Glass default without forcing 5% snap on initial sync.
        Assert.True(state.SyncExternal(ThemeStyle.Glass, 0.78));
        Assert.Equal(0.78, state.CurrentDisplayOpacity, 6);
        Assert.False(state.HasPending);

        // Rapid drag across 5% steps stages only distinct steps and ignores same-style external sync.
        Assert.True(state.TryStagePercent(ThemeStyle.Glass, 60.0, out var op1));
        Assert.Equal(0.60, op1, 6);
        Assert.False(state.TryStagePercent(ThemeStyle.Glass, 61.0, out _));
        Assert.True(state.TryStagePercent(ThemeStyle.Glass, 85.0, out var op2));
        Assert.Equal(0.85, op2, 6);
        Assert.True(state.HasPending);

        Assert.False(state.SyncExternal(ThemeStyle.Glass, 0.78));
        Assert.Equal(0.85, state.CurrentDisplayOpacity, 6);

        Assert.True(state.TryTakeCommit(out var style, out var committed));
        Assert.Equal(ThemeStyle.Glass, style);
        Assert.Equal(0.85, committed, 6);
        Assert.False(state.HasPending);
        Assert.False(state.TryTakeCommit(out _, out _));
    }

    [Fact]
    public void SurfaceOpacityEditState_ClampsBelow50AndAllowsStyleSwitchOverride()
    {
        var state = new SurfaceOpacityEditState();
        state.SyncExternal(ThemeStyle.Standard, 1.0);

        Assert.True(state.TryStagePercent(ThemeStyle.Standard, 20.0, out var clamped));
        Assert.Equal(0.50, clamped, 6);

        // Dragging back to committed 100% suppresses no-op commit.
        Assert.True(state.TryStagePercent(ThemeStyle.Standard, 100.0, out _));
        Assert.False(state.TryTakeCommit(out _, out _));

        // Pending drag on Standard is overridden cleanly when switching to Brutalism.
        Assert.True(state.TryStagePercent(ThemeStyle.Standard, 70.0, out _));
        Assert.True(state.SyncExternal(ThemeStyle.Brutalism, 1.0));
        Assert.False(state.HasPending);
        Assert.Equal(ThemeStyle.Brutalism, state.ActiveStyle);
        Assert.Equal(1.0, state.CurrentDisplayOpacity, 6);
    }
}
