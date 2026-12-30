namespace PastePlus.Core.Presentation;

public enum CaptureToolbarDock
{
    Below,
    Above,
    InsideBottom,
    Manual,
}

public readonly record struct CaptureToolbarRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + Width / 2;
    public double CenterY => Top + Height / 2;

    public bool Intersects(CaptureToolbarRect other) =>
        Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0
        && Left < other.Right && Right > other.Left
        && Top < other.Bottom && Bottom > other.Top;
}

public readonly record struct CaptureToolbarResult(
    double CenterX,
    double CenterY,
    CaptureToolbarDock Dock,
    CaptureToolbarRect Bounds);

public enum CaptureSizeBadgeDock
{
    Above,
    Below,
    Left,
    Right,
    InsideTopLeft,
    InsideTopRight,
    InsideBottomLeft,
    InsideBottomRight,
}

public readonly record struct CaptureSizeBadgeResult(
    double CenterX,
    double CenterY,
    CaptureSizeBadgeDock Dock,
    CaptureToolbarRect Bounds)
{
    public bool IsInsideSelection => Dock is CaptureSizeBadgeDock.InsideTopLeft
        or CaptureSizeBadgeDock.InsideTopRight
        or CaptureSizeBadgeDock.InsideBottomLeft
        or CaptureSizeBadgeDock.InsideBottomRight;
}

/// <summary>
/// 截图工具栏智能三段式排布与手动拖拽边界限制，与 mac 端 ScreenshotToolbarPlacement 对齐。
/// </summary>
public static class CaptureToolbarPlacement
{
    public const double ScreenMargin = 12;
    public const double SelectionGap = 10;
    public const double BottomEdgeSafeMargin = 26;
    public const double SizeBadgeScreenMargin = 8;
    public const double SizeBadgeSelectionGap = 5;
    public const double SizeBadgeToolbarPadding = 4;
    public const double SizeBadgeInsideInset = 10;
    public const double SizeBadgePointerProximityMargin = 24;

    public static double FitWidth(
        double contentWidth,
        double minimumWidth,
        double screenWidth,
        double screenMargin = ScreenMargin)
    {
        var available = Math.Max(1, screenWidth - screenMargin * 2);
        return Math.Min(Math.Max(contentWidth, minimumWidth), available);
    }

    public static (double X, double Y) ClampCenter(
        double x,
        double y,
        double toolbarWidth,
        double toolbarHeight,
        double canvasWidth,
        double canvasHeight,
        double screenMargin = ScreenMargin)
    {
        var halfW = toolbarWidth / 2;
        var minX = screenMargin + halfW;
        var maxX = canvasWidth - screenMargin - halfW;
        var clampedX = minX <= maxX ? Math.Clamp(x, minX, maxX) : canvasWidth / 2;

        var halfH = toolbarHeight / 2;
        var minY = screenMargin + halfH;
        var maxY = canvasHeight - screenMargin - halfH;
        var clampedY = minY <= maxY ? Math.Clamp(y, minY, maxY) : canvasHeight / 2;

        return (clampedX, clampedY);
    }

    public static CaptureToolbarResult Resolve(
        double selectionLeft,
        double selectionTop,
        double selectionRight,
        double selectionBottom,
        double previewPadding,
        double toolbarWidth,
        double toolbarHeight,
        double canvasWidth,
        double canvasHeight,
        (double X, double Y)? manualCenter = null)
    {
        if (manualCenter is { } manual)
        {
            var clamped = ClampCenter(manual.X, manual.Y, toolbarWidth, toolbarHeight, canvasWidth, canvasHeight);
            var bounds = new CaptureToolbarRect(
                clamped.X - toolbarWidth / 2,
                clamped.Y - toolbarHeight / 2,
                toolbarWidth,
                toolbarHeight);
            return new CaptureToolbarResult(clamped.X, clamped.Y, CaptureToolbarDock.Manual, bounds);
        }

        if (selectionRight < selectionLeft) (selectionLeft, selectionRight) = (selectionRight, selectionLeft);
        if (selectionBottom < selectionTop) (selectionTop, selectionBottom) = (selectionBottom, selectionTop);

        var (autoX, _) = ClampCenter(
            (selectionLeft + selectionRight) / 2,
            0,
            toolbarWidth,
            toolbarHeight,
            canvasWidth,
            canvasHeight);
        var outerTop = selectionTop - previewPadding;
        var outerBottom = selectionBottom + previewPadding;

        // 1. 选区外部下方
        var belowTop = outerBottom + SelectionGap;
        if (belowTop + toolbarHeight <= canvasHeight - ScreenMargin)
        {
            var (_, cy) = ClampCenter(autoX, belowTop + toolbarHeight / 2, toolbarWidth, toolbarHeight, canvasWidth, canvasHeight);
            return new CaptureToolbarResult(
                autoX,
                cy,
                CaptureToolbarDock.Below,
                new CaptureToolbarRect(autoX - toolbarWidth / 2, cy - toolbarHeight / 2, toolbarWidth, toolbarHeight));
        }

        // 2. 选区外部上方
        var aboveTop = outerTop - SelectionGap - toolbarHeight;
        if (aboveTop >= ScreenMargin)
        {
            var (_, cy) = ClampCenter(autoX, aboveTop + toolbarHeight / 2, toolbarWidth, toolbarHeight, canvasWidth, canvasHeight);
            return new CaptureToolbarResult(
                autoX,
                cy,
                CaptureToolbarDock.Above,
                new CaptureToolbarRect(autoX - toolbarWidth / 2, cy - toolbarHeight / 2, toolbarWidth, toolbarHeight));
        }

        // 3. 选区内部底侧 + 底部安全通道（露出底边与中点圆点）
        var safeBottomLimit = Math.Max(ScreenMargin + toolbarHeight, canvasHeight - BottomEdgeSafeMargin);
        var targetBottom = Math.Min(selectionBottom - BottomEdgeSafeMargin, safeBottomLimit);
        var rawCenterY = targetBottom - toolbarHeight / 2;
        var clampedInside = ClampCenter(autoX, rawCenterY, toolbarWidth, toolbarHeight, canvasWidth, canvasHeight);
        return new CaptureToolbarResult(
            clampedInside.X,
            clampedInside.Y,
            CaptureToolbarDock.InsideBottom,
            new CaptureToolbarRect(
                clampedInside.X - toolbarWidth / 2,
                clampedInside.Y - toolbarHeight / 2,
                toolbarWidth,
                toolbarHeight));
    }

    /// <summary>
    /// 尺寸提示胶囊智能定位（画布局部坐标，左上角原点），与 mac 端 ScreenshotToolbarPlacement.resolveSizeBadge 对齐：
    /// 优先尝试选区外侧可用空位（上方居中/左右 → 下方居中/左右 → 左右两侧靠顶/居中/靠底 → 工具栏旁贴边位），
    /// 严格满足在画布安全边距内且不与选区、工具栏相交；仅当四周外侧都无容身空间时才作为最后兜底退入选区内部角落。
    /// </summary>
    public static CaptureSizeBadgeResult ResolveSizeBadge(
        double selectionLeft,
        double selectionTop,
        double selectionRight,
        double selectionBottom,
        double previewPadding,
        double badgeWidth,
        double badgeHeight,
        CaptureToolbarRect? toolbarBounds,
        double canvasWidth,
        double canvasHeight)
    {
        if (selectionRight < selectionLeft) (selectionLeft, selectionRight) = (selectionRight, selectionLeft);
        if (selectionBottom < selectionTop) (selectionTop, selectionBottom) = (selectionBottom, selectionTop);

        var sel = new CaptureToolbarRect(selectionLeft, selectionTop, selectionRight - selectionLeft, selectionBottom - selectionTop);
        var w = Math.Max(1, badgeWidth);
        var h = Math.Max(1, badgeHeight);
        var minCenterX = SizeBadgeScreenMargin + w / 2;
        var maxCenterX = Math.Max(minCenterX, canvasWidth - SizeBadgeScreenMargin - w / 2);
        var minCenterY = SizeBadgeScreenMargin + h / 2;
        var maxCenterY = Math.Max(minCenterY, canvasHeight - SizeBadgeScreenMargin - h / 2);

        CaptureToolbarRect BadgeRect(double cx, double cy) =>
            new(cx - w / 2, cy - h / 2, w, h);

        bool FitsInCanvas(double cx, double cy)
        {
            const double eps = 0.001;
            return cx - w / 2 >= SizeBadgeScreenMargin - eps
                && cx + w / 2 <= canvasWidth - SizeBadgeScreenMargin + eps
                && cy - h / 2 >= SizeBadgeScreenMargin - eps
                && cy + h / 2 <= canvasHeight - SizeBadgeScreenMargin + eps;
        }

        bool ClearsToolbar(double cx, double cy, double pad)
        {
            if (toolbarBounds is not { Width: > 0, Height: > 0 } tb) return true;
            var inflated = new CaptureToolbarRect(
                cx - w / 2 - pad,
                cy - h / 2 - pad,
                w + pad * 2,
                h + pad * 2);
            return !inflated.Intersects(tb);
        }

        bool ClearsSelection(double cx, double cy) => !BadgeRect(cx, cy).Intersects(sel);

        CaptureSizeBadgeResult? TryOutside(
            double outerLeft,
            double outerTop,
            double outerRight,
            double outerBottom,
            double toolbarPad)
        {
            var centeredX = Math.Clamp(sel.CenterX, minCenterX, maxCenterX);
            var spanLeftX = Math.Max(sel.Left + w / 2, minCenterX);
            var spanRightX = Math.Min(sel.Right - w / 2, maxCenterX);
            var spanLeftFits = spanLeftX + w / 2 <= sel.Right + 0.001;
            var spanRightFits = spanRightX - w / 2 >= sel.Left - 0.001;

            var aboveY = outerTop - SizeBadgeSelectionGap - h / 2;
            var belowY = outerBottom + SizeBadgeSelectionGap + h / 2;
            var leftX = outerLeft - SizeBadgeSelectionGap - w / 2;
            var rightX = outerRight + SizeBadgeSelectionGap + w / 2;
            var sideTopY = Math.Clamp(sel.Top + h / 2, minCenterY, maxCenterY);
            var sideMidY = Math.Clamp(sel.CenterY, minCenterY, maxCenterY);
            var sideBottomY = Math.Clamp(sel.Bottom - h / 2, minCenterY, maxCenterY);

            Span<(double X, double Y, CaptureSizeBadgeDock Dock)> candidates = stackalloc (double, double, CaptureSizeBadgeDock)[16];
            var count = 0;

            // 1. 选区上方（居中 → 贴左 → 贴右）
            candidates[count++] = (centeredX, aboveY, CaptureSizeBadgeDock.Above);
            if (spanLeftFits) candidates[count++] = (spanLeftX, aboveY, CaptureSizeBadgeDock.Above);
            if (spanRightFits) candidates[count++] = (spanRightX, aboveY, CaptureSizeBadgeDock.Above);

            // 2. 选区下方（居中 → 贴左 → 贴右）
            candidates[count++] = (centeredX, belowY, CaptureSizeBadgeDock.Below);
            if (spanLeftFits) candidates[count++] = (spanLeftX, belowY, CaptureSizeBadgeDock.Below);
            if (spanRightFits) candidates[count++] = (spanRightX, belowY, CaptureSizeBadgeDock.Below);

            // 3. 选区左右两侧（靠顶 → 居中 → 靠底）
            candidates[count++] = (leftX, sideTopY, CaptureSizeBadgeDock.Left);
            candidates[count++] = (rightX, sideTopY, CaptureSizeBadgeDock.Right);
            candidates[count++] = (leftX, sideMidY, CaptureSizeBadgeDock.Left);
            candidates[count++] = (rightX, sideMidY, CaptureSizeBadgeDock.Right);
            candidates[count++] = (leftX, sideBottomY, CaptureSizeBadgeDock.Left);
            candidates[count++] = (rightX, sideBottomY, CaptureSizeBadgeDock.Right);

            // 4. 宽选区贴近屏幕左右边时，尝试选区上方/下方紧邻工具栏两侧且仍锚定在选区边缘的位置
            if (toolbarBounds is { Width: > 0, Height: > 0 } tb)
            {
                var tbOffset = toolbarPad + 2;
                var tbLeftX = tb.Left - tbOffset - w / 2;
                var tbRightX = tb.Right + tbOffset + w / 2;
                var leftAnchored = tbLeftX + w / 2 >= sel.Left - 0.001;
                var rightAnchored = tbRightX - w / 2 <= sel.Right + 0.001;
                if (leftAnchored) candidates[count++] = (tbLeftX, aboveY, CaptureSizeBadgeDock.Above);
                if (rightAnchored) candidates[count++] = (tbRightX, aboveY, CaptureSizeBadgeDock.Above);
                if (leftAnchored) candidates[count++] = (tbLeftX, belowY, CaptureSizeBadgeDock.Below);
                if (rightAnchored) candidates[count++] = (tbRightX, belowY, CaptureSizeBadgeDock.Below);
            }

            for (var i = 0; i < count; i++)
            {
                var (cx, cy, dock) = candidates[i];
                if (FitsInCanvas(cx, cy) && ClearsSelection(cx, cy) && ClearsToolbar(cx, cy, toolbarPad))
                    return new CaptureSizeBadgeResult(cx, cy, dock, BadgeRect(cx, cy));
            }
            return null;
        }

        var pad = Math.Max(0, previewPadding);
        var outerLeft = sel.Left - pad;
        var outerTop = sel.Top - pad;
        var outerRight = sel.Right + pad;
        var outerBottom = sel.Bottom + pad;
        var hasOuterExpansion = pad > 0.001;

        ReadOnlySpan<double> toolbarPads = [SizeBadgeToolbarPadding, 0];
        foreach (var toolbarPad in toolbarPads)
        {
            if (TryOutside(outerLeft, outerTop, outerRight, outerBottom, toolbarPad) is { } placed)
                return placed;
            if (hasOuterExpansion && TryOutside(sel.Left, sel.Top, sel.Right, sel.Bottom, toolbarPad) is { } tightPlaced)
                return tightPlaced;
        }

        // 5. 最后兜底：四周外侧均无容身空间（如接近全屏选区），退入选区内部角落。
        var insideLeftX = Math.Clamp(sel.Left + SizeBadgeInsideInset + w / 2, minCenterX, maxCenterX);
        var insideRightX = Math.Clamp(sel.Right - SizeBadgeInsideInset - w / 2, minCenterX, maxCenterX);
        var insideTopY = Math.Clamp(sel.Top + SizeBadgeInsideInset + h / 2, minCenterY, maxCenterY);
        var insideBottomY = Math.Clamp(sel.Bottom - SizeBadgeInsideInset - h / 2, minCenterY, maxCenterY);

        Span<(double X, double Y, CaptureSizeBadgeDock Dock)> insideCandidates =
        [
            (insideLeftX, insideTopY, CaptureSizeBadgeDock.InsideTopLeft),
            (insideRightX, insideTopY, CaptureSizeBadgeDock.InsideTopRight),
            (insideLeftX, insideBottomY, CaptureSizeBadgeDock.InsideBottomLeft),
            (insideRightX, insideBottomY, CaptureSizeBadgeDock.InsideBottomRight),
        ];

        foreach (var toolbarPad in toolbarPads)
        {
            foreach (var (cx, cy, dock) in insideCandidates)
            {
                if (ClearsToolbar(cx, cy, toolbarPad))
                    return new CaptureSizeBadgeResult(cx, cy, dock, BadgeRect(cx, cy));
            }
        }

        return new CaptureSizeBadgeResult(
            insideLeftX,
            insideTopY,
            CaptureSizeBadgeDock.InsideTopLeft,
            BadgeRect(insideLeftX, insideTopY));
    }

    public static (double X, double Y) SizeBadgeCenter(
        double selectionLeft,
        double selectionTop,
        double selectionRight,
        double selectionBottom,
        double previewPadding,
        double badgeWidth,
        double badgeHeight,
        CaptureToolbarRect? toolbarBounds,
        double canvasWidth,
        double canvasHeight)
    {
        var resolved = ResolveSizeBadge(
            selectionLeft,
            selectionTop,
            selectionRight,
            selectionBottom,
            previewPadding,
            badgeWidth,
            badgeHeight,
            toolbarBounds,
            canvasWidth,
            canvasHeight);
        return (resolved.CenterX, resolved.CenterY);
    }

    public static bool IsPointNearSizeBadge(
        double x,
        double y,
        CaptureToolbarRect badgeBounds,
        double margin = SizeBadgePointerProximityMargin)
    {
        if (badgeBounds.Width <= 0 || badgeBounds.Height <= 0) return false;
        var pad = Math.Max(0, margin);
        return x >= badgeBounds.Left - pad
            && x <= badgeBounds.Right + pad
            && y >= badgeBounds.Top - pad
            && y <= badgeBounds.Bottom + pad;
    }

    /// <summary>
    /// 尺寸提示胶囊的隐藏/淡出判定（与 mac 端 ScreenshotToolbarPlacement.shouldHideSizeBadge 对齐）：
    /// OCR 模式隐藏；框选/移动/调整选区尺寸时始终清晰可见；绘制/擦除/移动/缩放标注或编辑文字时自动淡出；
    /// 被迫落在选区内部时，激活标注工具或取色时自动淡出；指针靠近胶囊附近时自动淡出避让。
    /// </summary>
    public static bool ShouldHideSizeBadge(
        CaptureSizeBadgeResult placement,
        bool isAdjustingSelection,
        bool isEditingAnnotation,
        bool hasActiveAnnotationTool,
        bool isPickingColor = false,
        bool isOcrActive = false,
        bool isPointerNearBadge = false)
    {
        if (isOcrActive) return true;
        if (isAdjustingSelection) return false;
        if (isEditingAnnotation) return true;
        if (placement.IsInsideSelection && (hasActiveAnnotationTool || isPickingColor)) return true;
        return isPointerNearBadge;
    }

    public static bool ShouldHideSizeBadge(
        CaptureSizeBadgeResult placement,
        bool isAdjustingSelection,
        bool isEditingAnnotation,
        bool hasActiveAnnotationTool,
        bool isPickingColor,
        bool isOcrActive,
        (double X, double Y)? pointerLocation,
        double proximityMargin = SizeBadgePointerProximityMargin)
    {
        var pointerNear = pointerLocation is { } pt
            && IsPointNearSizeBadge(pt.X, pt.Y, placement.Bounds, proximityMargin);
        return ShouldHideSizeBadge(
            placement,
            isAdjustingSelection,
            isEditingAnnotation,
            hasActiveAnnotationTool,
            isPickingColor,
            isOcrActive,
            pointerNear);
    }

    public static bool PreferFlyoutBelow(
        double toolbarTop,
        double toolbarHeight,
        double canvasHeight,
        double requiredSpace = 320)
    {
        var spaceAbove = Math.Max(0, toolbarTop);
        var spaceBelow = Math.Max(0, canvasHeight - (toolbarTop + toolbarHeight));
        return spaceAbove < requiredSpace && spaceBelow > spaceAbove;
    }

    public static bool ShouldDimDuringInteraction(
        CaptureToolbarRect? toolbarBounds,
        CaptureToolbarRect selection,
        bool isInteracting) =>
        isInteracting && toolbarBounds is { } tb && tb.Intersects(selection);
}
