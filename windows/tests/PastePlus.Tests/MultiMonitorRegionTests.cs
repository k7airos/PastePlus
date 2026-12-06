using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public sealed class MultiMonitorRegionTests
{
    [Fact]
    public void SingleMonitorSelectionUsesFastPathWithoutCompositeAllocation()
    {
        MonitorSurface[] monitors =
        [
            new(0, 0, 0, 1920, 1080, 1.0),
            new(1, 1920, 0, 2560, 1440, 1.5),
        ];

        var selection = MultiMonitorRegion.FromDrag(100, 120, 500, 420, monitors);
        var plan = MultiMonitorRegion.Plan(monitors, selection, preferredMonitorIndex: 0);

        Assert.True(plan.IsValid);
        Assert.True(plan.IsSingleMonitor);
        Assert.Equal(0, plan.PrimaryMonitorIndex);
        var slice = Assert.Single(plan.Slices);
        Assert.Equal(new CaptureRegion(100, 120, 400, 300), slice.SourceRect);
        Assert.Equal(400, plan.CompositeWidth);
        Assert.Equal(300, plan.CompositeHeight);
    }

    [Fact]
    public void CrossMonitorSelectionMapsMixedDpiOverlaysAndCompositesPixelsExactly()
    {
        // Left monitor at negative coordinates (100% DPI), right monitor at (0,0) (200% DPI)
        MonitorSurface[] monitors =
        [
            new(0, -100, 0, 100, 80, 1.0),
            new(1, 0, 0, 120, 100, 2.0),
        ];

        var bounds = MultiMonitorRegion.VirtualBounds(monitors);
        Assert.Equal((-100, 0, 220, 100), bounds);

        // Selection spans from x = -20..+30 (width 50), y = 10..50 (height 40)
        var selection = MultiMonitorRegion.FromDrag(-20, 10, 30, 50, monitors);
        Assert.Equal(new CaptureRegion(-20, 10, 50, 40), selection);

        var leftDip = MultiMonitorRegion.ToLocalDipRect(selection, monitors[0]);
        Assert.True(leftDip.Intersects);
        Assert.Equal(80, leftDip.DipX, 4);
        Assert.Equal(10, leftDip.DipY, 4);
        Assert.Equal(20, leftDip.DipWidth, 4);
        Assert.Equal(40, leftDip.DipHeight, 4);
        Assert.False(leftDip.ClipsLeft);
        Assert.True(leftDip.ClipsRight);

        var rightDip = MultiMonitorRegion.ToLocalDipRect(selection, monitors[1]);
        Assert.True(rightDip.Intersects);
        Assert.Equal(0, rightDip.DipX, 4);
        Assert.Equal(5, rightDip.DipY, 4);   // 10 / 2.0
        Assert.Equal(15, rightDip.DipWidth, 4); // 30 / 2.0
        Assert.Equal(20, rightDip.DipHeight, 4); // 40 / 2.0
        Assert.True(rightDip.ClipsLeft);
        Assert.False(rightDip.ClipsRight);

        Assert.Equal(0, MultiMonitorRegion.FindSizeOwnerMonitorIndex(monitors, selection, fallbackMonitorIndex: 1));

        var plan = MultiMonitorRegion.Plan(monitors, selection, preferredMonitorIndex: 0);
        Assert.True(plan.IsValid);
        Assert.False(plan.IsSingleMonitor);
        Assert.Equal(2, plan.Slices.Count);
        Assert.Equal(50, plan.CompositeWidth);
        Assert.Equal(40, plan.CompositeHeight);

        var leftFrame = FillSolidBgra(100, 80, 10, 20, 200, 255);
        var rightFrame = FillSolidBgra(120, 100, 220, 180, 30, 255);
        var composited = MultiMonitorRegion.Composite(
            plan,
            idx => idx == 0 ? leftFrame : rightFrame,
            idx => monitors[idx].Width,
            idx => monitors[idx].Height);

        Assert.Equal(50 * 40 * 4, composited.Length);
        // Pixel at (10, 5) came from left monitor
        var leftOff = (5 * 50 + 10) * 4;
        Assert.Equal((10, 20, 200, 255), (composited[leftOff], composited[leftOff + 1], composited[leftOff + 2], composited[leftOff + 3]));
        // Pixel at (25, 5) came from right monitor
        var rightOff = (5 * 50 + 25) * 4;
        Assert.Equal((220, 180, 30, 255), (composited[rightOff], composited[rightOff + 1], composited[rightOff + 2], composited[rightOff + 3]));
    }

    [Fact]
    public void MixedResolutionBackingFramesBilinearlyResampleWhenTargetScaleDiffers()
    {
        MonitorSurface[] monitors =
        [
            new(0, 0, 0, 100, 100, 1.0, FrameWidth: 100, FrameHeight: 100),
            new(1, 100, 0, 100, 100, 2.0, FrameWidth: 200, FrameHeight: 200),
        ];

        var selection = new CaptureRegion(80, 10, 40, 20);
        var plan = MultiMonitorRegion.Plan(monitors, selection, preferredMonitorIndex: 1, targetScale: 2.0);

        Assert.False(plan.IsSingleMonitor);
        Assert.Equal(80, plan.CompositeWidth);
        Assert.Equal(40, plan.CompositeHeight);
        Assert.Equal(new CaptureRegion(80, 10, 20, 20), plan.Slices[0].SourceRect);
        Assert.Equal(new CaptureRegion(0, 0, 40, 40), plan.Slices[0].DestRect);
        Assert.Equal(new CaptureRegion(0, 20, 40, 40), plan.Slices[1].SourceRect);
        Assert.Equal(new CaptureRegion(40, 0, 40, 40), plan.Slices[1].DestRect);

        var leftFrame = FillSolidBgra(100, 100, 40, 120, 200, 255);
        var rightFrame = FillSolidBgra(200, 200, 200, 80, 40, 255);
        var composited = MultiMonitorRegion.Composite(
            plan,
            idx => idx == 0 ? leftFrame : rightFrame,
            idx => monitors[idx].EffectiveFrameWidth,
            idx => monitors[idx].EffectiveFrameHeight);

        var leftSample = (20 * 80 + 15) * 4;
        Assert.Equal((40, 120, 200, 255), (composited[leftSample], composited[leftSample + 1], composited[leftSample + 2], composited[leftSample + 3]));
        var rightSample = (20 * 80 + 60) * 4;
        Assert.Equal((200, 80, 40, 255), (composited[rightSample], composited[rightSample + 1], composited[rightSample + 2], composited[rightSample + 3]));
    }

    [Fact]
    public void LShapedMonitorArrangementLeavesDeadSpaceTransparentWithoutOverflow()
    {
        MonitorSurface[] monitors =
        [
            new(0, 0, 0, 100, 60, 1.0),
            new(1, 100, 0, 100, 120, 1.0),
        ];

        var selection = new CaptureRegion(50, 20, 100, 80);
        var plan = MultiMonitorRegion.Plan(monitors, selection);

        Assert.False(plan.IsSingleMonitor);
        var f0 = FillSolidBgra(100, 60, 50, 60, 70, 255);
        var f1 = FillSolidBgra(100, 120, 80, 90, 100, 255);
        var composited = MultiMonitorRegion.Composite(plan, i => i == 0 ? f0 : f1, i => monitors[i].Width, i => monitors[i].Height);

        // Bottom-left dead space (x=10, y=60 in composite corresponds to virtual (60, 80), outside monitor 0)
        var deadOff = (60 * 100 + 10) * 4;
        Assert.Equal((0, 0, 0, 0), (composited[deadOff], composited[deadOff + 1], composited[deadOff + 2], composited[deadOff + 3]));
        // Bottom-right (x=70, y=60 in composite corresponds to virtual (120, 80), inside monitor 1)
        var liveOff = (60 * 100 + 70) * 4;
        Assert.Equal((80, 90, 100, 255), (composited[liveOff], composited[liveOff + 1], composited[liveOff + 2], composited[liveOff + 3]));
    }

    [Fact]
    public void OversizedCompositeThrowsBudgetException()
    {
        MonitorSurface[] monitors =
        [
            new(0, 0, 0, 6000, 8000, 1.0),
            new(1, 6000, 0, 6000, 8000, 1.0),
        ];
        var selection = new CaptureRegion(0, 0, 12000, 8000);
        var plan = MultiMonitorRegion.Plan(monitors, selection);

        Assert.Throws<InvalidOperationException>(() =>
            MultiMonitorRegion.Composite(plan, _ => [], _ => 0, _ => 0));
    }

    private static byte[] FillSolidBgra(int width, int height, byte b, byte g, byte r, byte a)
    {
        var buffer = new byte[width * height * 4];
        for (var i = 0; i < buffer.Length; i += 4)
        {
            buffer[i] = b;
            buffer[i + 1] = g;
            buffer[i + 2] = r;
            buffer[i + 3] = a;
        }
        return buffer;
    }
}
