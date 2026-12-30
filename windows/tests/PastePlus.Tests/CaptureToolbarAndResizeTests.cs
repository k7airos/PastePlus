using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class CaptureToolbarAndResizeTests
{
    [Fact]
    public void HitTestCoversAllEightHandlesAndPrioritizesCorners()
    {
        const double left = 100, top = 100, right = 300, bottom = 220;
        const double screenW = 1920, screenH = 1080;

        Assert.Equal(CaptureResizeHitTest.TopLeft, CaptureResizeHitTest.HitTest(100, 100, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Top, CaptureResizeHitTest.HitTest(200, 100, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.TopRight, CaptureResizeHitTest.HitTest(300, 100, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Right, CaptureResizeHitTest.HitTest(300, 160, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.BottomRight, CaptureResizeHitTest.HitTest(300, 220, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Bottom, CaptureResizeHitTest.HitTest(200, 220, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.BottomLeft, CaptureResizeHitTest.HitTest(100, 220, left, top, right, bottom, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Left, CaptureResizeHitTest.HitTest(100, 160, left, top, right, bottom, screenW, screenH));
        Assert.Equal(0, CaptureResizeHitTest.HitTest(200, 160, left, top, right, bottom, screenW, screenH));

        // 10 DIP from corner & 5 DIP from edge -> corner wins (cornerTolerance = 11).
        Assert.Equal(CaptureResizeHitTest.TopLeft, CaptureResizeHitTest.HitTest(110, 105, left, top, right, bottom, screenW, screenH));

        for (var i = 0; i < 8; i++)
        {
            var mask = i switch
            {
                0 => CaptureResizeHitTest.TopLeft,
                1 => CaptureResizeHitTest.Top,
                2 => CaptureResizeHitTest.TopRight,
                3 => CaptureResizeHitTest.Right,
                4 => CaptureResizeHitTest.BottomRight,
                5 => CaptureResizeHitTest.Bottom,
                6 => CaptureResizeHitTest.BottomLeft,
                _ => CaptureResizeHitTest.Left,
            };
            Assert.Equal(i, CaptureResizeHitTest.HandleIndex(mask));
        }
    }

    [Fact]
    public void HitTestExpandsInnerToleranceOnFlushScreenEdges()
    {
        const double screenW = 1920, screenH = 1080;

        // Non-flush bottom edge misses at 10 DIP inside (edgeTolerance = 8).
        Assert.Equal(0, CaptureResizeHitTest.HitTest(500, 790, 100, 100, 900, 800, screenW, screenH));

        // Full-screen flush bottom and right edges hit at 10 DIP inside (screenEdgeTolerance = 12).
        Assert.Equal(CaptureResizeHitTest.Bottom, CaptureResizeHitTest.HitTest(960, 1070, 0, 0, screenW, screenH, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Right, CaptureResizeHitTest.HitTest(1910, 540, 0, 0, screenW, screenH, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Top, CaptureResizeHitTest.HitTest(960, 10, 0, 0, screenW, screenH, screenW, screenH));
        Assert.Equal(CaptureResizeHitTest.Left, CaptureResizeHitTest.HitTest(10, 540, 0, 0, screenW, screenH, screenW, screenH));
    }

    [Fact]
    public void ToolbarPlacementFitsContentAndFollowsThreeTierDock()
    {
        Assert.Equal(760, CaptureToolbarPlacement.FitWidth(740, 760, 1920));
        Assert.Equal(976, CaptureToolbarPlacement.FitWidth(1200, 760, 1000));
        Assert.Equal(676, CaptureToolbarPlacement.FitWidth(760, 760, 700));

        var below = CaptureToolbarPlacement.Resolve(400, 200, 800, 500, 0, 760, 88, 1920, 1080);
        Assert.Equal(CaptureToolbarDock.Below, below.Dock);
        Assert.Equal(510, below.Bounds.Top);

        var above = CaptureToolbarPlacement.Resolve(400, 650, 800, 1040, 0, 760, 88, 1920, 1080);
        Assert.Equal(CaptureToolbarDock.Above, above.Dock);
        Assert.Equal(640, above.Bounds.Bottom);

        var fullScreen = CaptureToolbarPlacement.Resolve(0, 0, 1920, 1080, 0, 760, 88, 1920, 1080);
        Assert.Equal(CaptureToolbarDock.InsideBottom, fullScreen.Dock);
        Assert.Equal(1080 - CaptureToolbarPlacement.BottomEdgeSafeMargin, fullScreen.Bounds.Bottom);
        Assert.Equal(760, fullScreen.Bounds.Width);
    }

    [Fact]
    public void ManualPlacementClampsAndBadgeAvoidsToolbar()
    {
        var manual = CaptureToolbarPlacement.Resolve(
            0, 0, 1920, 1080, 0, 760, 88, 1920, 1080, manualCenter: (50, 10));
        Assert.Equal(CaptureToolbarDock.Manual, manual.Dock);
        Assert.Equal(CaptureToolbarPlacement.ScreenMargin, manual.Bounds.Left);
        Assert.Equal(CaptureToolbarPlacement.ScreenMargin, manual.Bounds.Top);

        var toolbarAbove = new CaptureToolbarRect(220, 60, 760, 88);
        var avoidedSel = new CaptureToolbarRect(200, 160, 800, 740);
        var avoidedBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            200, 160, 1000, 900, 0, 90, 22, toolbarAbove, 1920, 1080);
        Assert.False(avoidedBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Below, avoidedBadge.Dock);
        Assert.False(avoidedBadge.Bounds.Intersects(avoidedSel));
        Assert.False(avoidedBadge.Bounds.Intersects(toolbarAbove));

        Assert.True(CaptureToolbarPlacement.PreferFlyoutBelow(20, 88, 1080));
        Assert.False(CaptureToolbarPlacement.PreferFlyoutBelow(900, 88, 1080));

        var selection = new CaptureToolbarRect(400, 200, 400, 300);
        var outsideToolbar = new CaptureToolbarRect(220, 510, 760, 88);
        var insideToolbar = new CaptureToolbarRect(580, 966, 760, 88);
        var fullScreenSelection = new CaptureToolbarRect(0, 0, 1920, 1080);

        Assert.False(CaptureToolbarPlacement.ShouldDimDuringInteraction(outsideToolbar, selection, isInteracting: true));
        Assert.True(CaptureToolbarPlacement.ShouldDimDuringInteraction(insideToolbar, fullScreenSelection, isInteracting: true));
        Assert.False(CaptureToolbarPlacement.ShouldDimDuringInteraction(insideToolbar, fullScreenSelection, isInteracting: false));
    }

    [Fact]
    public void SizeBadgePrefersOutsideSlotsBeforeInsideFallback()
    {
        // Issue #32: bottom-left 512x231 corner with toolbar flipped above -> docks outside right, never inside.
        var bottomLeftToolbar = CaptureToolbarPlacement.Resolve(10, 840, 522, 1071, 0, 760, 88, 1920, 1080);
        Assert.Equal(CaptureToolbarDock.Above, bottomLeftToolbar.Dock);
        var bottomLeftSel = new CaptureToolbarRect(10, 840, 512, 231);
        var bottomLeftBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            10, 840, 522, 1071, 0, 90, 22, bottomLeftToolbar.Bounds, 1920, 1080);
        Assert.False(bottomLeftBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Right, bottomLeftBadge.Dock);
        Assert.False(bottomLeftBadge.Bounds.Intersects(bottomLeftSel));
        Assert.False(bottomLeftBadge.Bounds.Intersects(bottomLeftToolbar.Bounds));
        Assert.True(bottomLeftBadge.Bounds.Left >= CaptureToolbarPlacement.SizeBadgeScreenMargin);
        Assert.True(bottomLeftBadge.Bounds.Right <= 1920 - CaptureToolbarPlacement.SizeBadgeScreenMargin);

        // Bottom-right corner with toolbar above -> docks outside left.
        var bottomRightToolbar = CaptureToolbarPlacement.Resolve(1398, 840, 1910, 1071, 0, 760, 88, 1920, 1080);
        var bottomRightSel = new CaptureToolbarRect(1398, 840, 512, 231);
        var bottomRightBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            1398, 840, 1910, 1071, 0, 90, 22, bottomRightToolbar.Bounds, 1920, 1080);
        Assert.False(bottomRightBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Left, bottomRightBadge.Dock);
        Assert.False(bottomRightBadge.Bounds.Intersects(bottomRightSel));
        Assert.False(bottomRightBadge.Bounds.Intersects(bottomRightToolbar.Bounds));

        // Bottom-center with toolbar above and taskbar band (~49 DIP) below -> docks below centered.
        var taskbarToolbar = CaptureToolbarPlacement.Resolve(700, 800, 1212, 1031, 0, 760, 88, 1920, 1080);
        Assert.Equal(CaptureToolbarDock.Above, taskbarToolbar.Dock);
        var taskbarBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            700, 800, 1212, 1031, 0, 90, 22, taskbarToolbar.Bounds, 1920, 1080);
        Assert.False(taskbarBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Below, taskbarBadge.Dock);
        Assert.Equal(956, taskbarBadge.CenterX);

        // Top-left & top-right corners (with toolbar below, and without toolbar during selection).
        var topLeftToolbar = CaptureToolbarPlacement.Resolve(8, 8, 520, 239, 0, 760, 88, 1920, 1080);
        Assert.Equal(CaptureToolbarDock.Below, topLeftToolbar.Dock);
        var topLeftSel = new CaptureToolbarRect(8, 8, 512, 231);
        var topLeftBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            8, 8, 520, 239, 0, 90, 22, topLeftToolbar.Bounds, 1920, 1080);
        Assert.False(topLeftBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Right, topLeftBadge.Dock);
        Assert.False(topLeftBadge.Bounds.Intersects(topLeftSel));
        Assert.False(topLeftBadge.Bounds.Intersects(topLeftToolbar.Bounds));

        var topLeftSelecting = CaptureToolbarPlacement.ResolveSizeBadge(
            8, 8, 520, 239, 0, 90, 22, null, 1920, 1080);
        Assert.False(topLeftSelecting.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Below, topLeftSelecting.Dock);

        var topRightToolbar = CaptureToolbarPlacement.Resolve(1400, 8, 1912, 239, 0, 760, 88, 1920, 1080);
        var topRightBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            1400, 8, 1912, 239, 0, 90, 22, topRightToolbar.Bounds, 1920, 1080);
        Assert.False(topRightBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Left, topRightBadge.Dock);

        // Full-width bottom strip -> docks above left of toolbar within canvas margin.
        var wideToolbar = CaptureToolbarPlacement.Resolve(0, 840, 1920, 1080, 0, 760, 88, 1920, 1080);
        var wideSel = new CaptureToolbarRect(0, 840, 1920, 240);
        var wideBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            0, 840, 1920, 1080, 0, 90, 22, wideToolbar.Bounds, 1920, 1080);
        Assert.False(wideBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Above, wideBadge.Dock);
        Assert.False(wideBadge.Bounds.Intersects(wideSel));
        Assert.False(wideBadge.Bounds.Intersects(wideToolbar.Bounds));

        // Wide bottom selection with narrow side margins -> hugs toolbar left edge while staying outside.
        var huggingToolbar = new CaptureToolbarRect(110, 398, 740, 92);
        var huggingSel = new CaptureToolbarRect(50, 500, 860, 380);
        var huggingBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            50, 500, 910, 880, 0, 90, 22, huggingToolbar, 960, 900);
        Assert.False(huggingBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Above, huggingBadge.Dock);
        Assert.False(huggingBadge.Bounds.Intersects(huggingSel));
        Assert.False(huggingBadge.Bounds.Intersects(huggingToolbar));

        // Tiny top-left selection (30x20) with toolbar below -> stays outside without covering tiny crop.
        var tinyToolbar = CaptureToolbarPlacement.Resolve(0, 0, 30, 20, 0, 760, 88, 1920, 1080);
        var tinySel = new CaptureToolbarRect(0, 0, 30, 20);
        var tinyBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            0, 0, 30, 20, 0, 90, 22, tinyToolbar.Bounds, 1920, 1080);
        Assert.False(tinyBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.Right, tinyBadge.Dock);
        Assert.False(tinyBadge.Bounds.Intersects(tinySel));
        Assert.False(tinyBadge.Bounds.Intersects(tinyToolbar.Bounds));

        // Full-screen selection -> falls back to inside corner and avoids toolbar.
        var fullToolbar = CaptureToolbarPlacement.Resolve(0, 0, 1920, 1080, 0, 760, 88, 1920, 1080);
        var fullBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            0, 0, 1920, 1080, 0, 90, 22, fullToolbar.Bounds, 1920, 1080);
        Assert.True(fullBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.InsideTopLeft, fullBadge.Dock);
        Assert.False(fullBadge.Bounds.Intersects(fullToolbar.Bounds));

        // Full-screen with toolbar manually dragged onto top-left corner -> shifts to InsideTopRight.
        var manualTopLeftToolbar = new CaptureToolbarRect(12, 12, 760, 88);
        var fullAvoidManualBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            0, 0, 1920, 1080, 0, 90, 22, manualTopLeftToolbar, 1920, 1080);
        Assert.True(fullAvoidManualBadge.IsInsideSelection);
        Assert.Equal(CaptureSizeBadgeDock.InsideTopRight, fullAvoidManualBadge.Dock);
        Assert.False(fullAvoidManualBadge.Bounds.Intersects(manualTopLeftToolbar));
    }

    [Fact]
    public void SizeBadgeVisibilityAvoidsEditingAndInsideObstructionWhileStayingVisibleOnResize()
    {
        var outsideToolbar = CaptureToolbarPlacement.Resolve(10, 840, 522, 1071, 0, 760, 88, 1920, 1080);
        var outsideBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            10, 840, 522, 1071, 0, 90, 22, outsideToolbar.Bounds, 1920, 1080);
        var fullToolbar = CaptureToolbarPlacement.Resolve(0, 0, 1920, 1080, 0, 760, 88, 1920, 1080);
        var insideBadge = CaptureToolbarPlacement.ResolveSizeBadge(
            0, 0, 1920, 1080, 0, 90, 22, fullToolbar.Bounds, 1920, 1080);

        Assert.False(outsideBadge.IsInsideSelection);
        Assert.True(insideBadge.IsInsideSelection);

        // Outside badge: visible while idle, hidden when actively editing or pointer approaches.
        Assert.False(CaptureToolbarPlacement.ShouldHideSizeBadge(
            outsideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: true,
            isPickingColor: false, isOcrActive: false, pointerLocation: (200, 950)));
        Assert.True(CaptureToolbarPlacement.ShouldHideSizeBadge(
            outsideBadge, isAdjustingSelection: false, isEditingAnnotation: true, hasActiveAnnotationTool: true,
            isPickingColor: false, isOcrActive: false, pointerLocation: (200, 950)));
        Assert.True(CaptureToolbarPlacement.ShouldHideSizeBadge(
            outsideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: true,
            isPickingColor: false, isOcrActive: false, pointerLocation: (outsideBadge.CenterX, outsideBadge.CenterY)));

        // Inside badge: hidden when an annotation tool or color picker is active, or pointer approaches.
        Assert.True(CaptureToolbarPlacement.ShouldHideSizeBadge(
            insideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: true,
            isPickingColor: false, isOcrActive: false, pointerLocation: (960, 540)));
        Assert.True(CaptureToolbarPlacement.ShouldHideSizeBadge(
            insideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: false,
            isPickingColor: true, isOcrActive: false, pointerLocation: (960, 540)));
        Assert.False(CaptureToolbarPlacement.ShouldHideSizeBadge(
            insideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: false,
            isPickingColor: false, isOcrActive: false, pointerLocation: (960, 540)));
        Assert.True(CaptureToolbarPlacement.ShouldHideSizeBadge(
            insideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: false,
            isPickingColor: false, isOcrActive: false, pointerLocation: (insideBadge.CenterX + 10, insideBadge.CenterY + 10)));

        // Selection resize / move always keeps exact dimensions clearly visible.
        Assert.False(CaptureToolbarPlacement.ShouldHideSizeBadge(
            insideBadge, isAdjustingSelection: true, isEditingAnnotation: false, hasActiveAnnotationTool: true,
            isPickingColor: false, isOcrActive: false, pointerLocation: (insideBadge.CenterX, insideBadge.CenterY)));

        // OCR mode always hides the size badge.
        Assert.True(CaptureToolbarPlacement.ShouldHideSizeBadge(
            outsideBadge, isAdjustingSelection: false, isEditingAnnotation: false, hasActiveAnnotationTool: false,
            isPickingColor: false, isOcrActive: true, pointerLocation: null));
    }
}
