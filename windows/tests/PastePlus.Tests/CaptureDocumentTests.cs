using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class CaptureDocumentTests
{
    private static readonly CaptureAnnotation Line = new(CaptureTool.Line, new(0.1, 0.2), new(0.8, 0.9), 0xFF3B30, 3);

    [Fact]
    public void RecolorTargetsSelectedThenLatestAndIsUndoable()
    {
        var document = new CaptureDocument();
        var arrow = Line with { Tool = CaptureTool.Arrow, Id = Guid.NewGuid() };
        var rectangle = Line with { Tool = CaptureTool.Rectangle, Id = Guid.NewGuid() };
        document.Add(arrow);
        document.Add(rectangle);
        // 没有点选：改最新添加的那条。
        Assert.True(document.Recolor(null, 0x337AFF));
        Assert.Equal(0x337AFFu, document.Annotations[1].Color);
        Assert.Equal(0xFF3B30u, document.Annotations[0].Color);
        // 点选了某条：改它。
        Assert.True(document.Recolor(arrow.Id, 0x33C759));
        Assert.Equal(0x33C759u, document.Annotations[0].Color);
        // 每次改色一个撤销节点。
        document.Undo();
        Assert.Equal(0xFF3B30u, document.Annotations[0].Color);
        // 颜色相同、马赛克、点选的已不存在：不改。
        Assert.False(document.Recolor(rectangle.Id, 0x337AFF));
        Assert.False(document.Recolor(Guid.NewGuid(), 0xFFFFFF));
        document.Add(Line with { Tool = CaptureTool.Mosaic, Id = Guid.NewGuid() });
        Assert.False(document.Recolor(null, 0xFFFFFF));
    }

    [Fact]
    public void UndoRedoPreservesOrderAndNewStrokeDiscardsRedo()
    {
        var document = new CaptureDocument();
        var rectangle = Line with { Tool = CaptureTool.Rectangle };
        document.Add(Line);
        document.Add(rectangle);
        document.Undo();
        Assert.Equal(new[] { Line }, document.Annotations);
        document.Redo();
        Assert.Equal(new[] { Line, rectangle }, document.Annotations);
        document.Undo();
        document.Add(Line with { Color = 0xFFFFFF });
        Assert.False(document.CanRedo);
        document.Clear();
        document.Undo();
        document.Redo();
        Assert.Empty(document.Annotations);
    }

    [Fact]
    public void EmptyDraftDoesNotDiscardRedoAndTextPreservesPastedContent()
    {
        var document = new CaptureDocument();
        document.Add(Line);
        document.Undo();
        document.Add(Line with { End = Line.Start });
        document.Add(Line with { Tool = CaptureTool.Text, Text = " \n " });
        Assert.True(document.CanRedo);
        document.Add(Line with { Tool = CaptureTool.Text, Text = "中文\n粘贴内容" });
        Assert.Equal("中文\n粘贴内容", Assert.Single(document.Annotations).Text);
    }

    [Fact]
    public void CoordinatesClampToCropAndArrowHeadUsesPhysicalAspectRatio()
    {
        Assert.Equal(new CapturePoint(0, 1), CapturePoint.Inside(-10, 300, 200, 100));
        Assert.Equal(new CapturePoint(0.5, 0.5), CapturePoint.Inside(100, 50, 200, 100));
        var arrow = Line with { Tool = CaptureTool.Arrow, Start = new(0, 0.5), End = new(1, 0.5) };
        var head = arrow.ArrowHead(200, 100)!.Value;
        Assert.Equal(189.5, head.Shaft.X, 5);
        Assert.Equal(50, head.Shaft.Y, 5);
        Assert.Equal(head.Left.Y - 50, 50 - head.Right.Y, 5);
        Assert.Null((arrow with { End = arrow.Start }).ArrowHead(200, 100));
        Assert.True((arrow with { End = new(0.01, 0.5) }).ArrowHead(200, 100)!.Value.Shaft.X >= 0);
    }

    [Fact]
    public void AllToolsShareNumberingAndDeletionUndoRestoresNumbers()
    {
        var document = new CaptureDocument();
        Assert.Equal(1, document.NextNumber);
        foreach (var tool in new[] { CaptureTool.Rectangle, CaptureTool.Line, CaptureTool.Arrow, CaptureTool.Text })
            document.Add(Line with { Id = Guid.NewGuid(), Tool = tool, Text = "步骤", SequenceNumber = document.NextNumber });
        var original = document.Annotations.ToArray();
        document.Add(Line with { Id = Guid.NewGuid() });
        document.Delete(original[1].Id);
        Assert.Equal(new int?[] { 1, 2, 3, null }, document.Annotations.Select(annotation => annotation.SequenceNumber));
        Assert.Equal(4, document.NextNumber);
        document.Undo();
        Assert.Equal(new int?[] { 1, 2, 3, 4, null }, document.Annotations.Select(annotation => annotation.SequenceNumber));
        document.Redo();
        Assert.DoesNotContain(document.Annotations, annotation => annotation.Id == original[1].Id);
        Assert.Equal("① 步骤", (original[3] with { SequenceNumber = 1 }).DisplayText);
        Assert.Equal("⑳", CaptureAnnotation.SequenceLabel(20));
        Assert.Equal("(21)", CaptureAnnotation.SequenceLabel(21));
    }

    [Fact]
    public void EditingAndMovingAreSingleUndoStepsAndNoOpPreservesRedo()
    {
        var document = new CaptureDocument();
        document.Add(Line);
        var edited = Line with { Tool = CaptureTool.Text, Text = "中文\n第二行", SequenceNumber = 1 };
        document.Replace(edited);
        document.Undo();
        Assert.Equal(Line, Assert.Single(document.Annotations));
        document.Replace(Line);
        Assert.True(document.CanRedo);
        document.Redo();
        var moved = edited.Moved(2, -2);
        Assert.Equal(1, moved.End.X, 6);
        Assert.Equal(0, moved.Start.Y, 6);
        Assert.Equal(edited.Id, moved.Id);
        document.Replace(moved);
        document.Undo();
        Assert.Equal(edited, Assert.Single(document.Annotations));
    }

    [Fact]
    public void RoundedRectangleAndBadgeUseMacGeometry()
    {
        var rectangle = Line with { Tool = CaptureTool.Rectangle, CornerRadius = 40 };
        Assert.Equal(35, rectangle.RectangleRadius(200, 100), 6);
        var badge = CaptureSequenceBadge.For(Line with { Start = new(0.5, 0.5) }, 600, 400);
        Assert.Equal(12.8, badge.FontSize, 6);
        Assert.True(badge.CenterY < 200);
        Assert.True(CaptureSequenceBadge.For(Line with { Start = new(0.5, 0) }, 600, 400).CenterY > 0);
        var numbered = Line with { SequenceNumber = 1 };
        var numberedBadge = CaptureSequenceBadge.For(numbered, 600, 400);
        Assert.True(numbered.Hits(new(numberedBadge.CenterX / 600, numberedBadge.CenterY / 400), 600, 400, 2));
        Assert.True(rectangle.Hits(new(0.1, 0.5), 200, 100, 3));
        Assert.False(rectangle.Hits(new(0.45, 0.55), 200, 100, 3));
        Assert.False(Line.Hits(new(0.8, 0.2), 1000, 100, 4));
    }

    [Fact]
    public void TextBoundsMoveInsideCropAndRejectOverflow()
    {
        var width = CaptureTextBounds.AvailableWidth(390, 400);
        Assert.Equal(160, width);
        var bounds = CaptureTextBounds.Place(new(390, 290), 400, 300, width, 80);
        Assert.Equal(new CaptureTextBounds(232, 215, 160, 80), bounds);
        Assert.True(bounds.Fits(400, 300));
        Assert.False(CaptureTextBounds.Place(new(0, 0), 100, 30, 84, 50).Fits(100, 30));
        Assert.Equal(24, CaptureTextBounds.AvailableWidth(35, 40));
    }

    [Fact]
    public void ResizingSelectionRebasesUndoAndRedoWithoutChangingPixelPositions()
    {
        var document = new CaptureDocument();
        var pen = Line with { Tool = CaptureTool.Pen, Points = [new(0.1, 0.2), new(0.8, 0.9)], CornerRadius = 8, SequenceNumber = 1 };
        document.Add(pen);
        var edited = pen with { Color = 0xFFFFFF };
        document.Replace(edited);
        var text = Line with { Id = Guid.NewGuid(), Tool = CaptureTool.Text, Text = "测试", SequenceNumber = 2 };
        document.Add(text);
        document.Undo();
        document.Undo();
        document.Rebase(new(10, 20, 100, 100), new(0, 0, 200, 200));
        var resized = Assert.Single(document.Annotations);
        Assert.Equal(new CapturePoint(0.1, 0.2), resized.Start);
        Assert.Equal(new CapturePoint(0.45, 0.55), resized.End);
        Assert.Equal(new CapturePoint(0.45, 0.55), resized.Points[1]);
        Assert.Equal(3, resized.Size);
        Assert.Equal(8, resized.CornerRadius);
        document.Redo();
        Assert.Equal(0xFFFFFFu, Assert.Single(document.Annotations).Color);
        document.Redo();
        Assert.Equal(text.Id, document.Annotations[1].Id);
        Assert.Equal(new CapturePoint(0.1, 0.2), document.Annotations[1].Start);
        document.Undo(); document.Undo(); document.Undo();
        Assert.Empty(document.Annotations);
        document.Redo();
        Assert.Equal(pen.Id, Assert.Single(document.Annotations).Id);
        document.Rebase(new(0, 0, 200, 200), new(40, 60, 20, 20));
        Assert.Equal(new CapturePoint(-1, -1), Assert.Single(document.Annotations).Start);
        document.Undo(); document.Redo();
        Assert.Equal(new CapturePoint(-1, -1), Assert.Single(document.Annotations).Start);
    }

    [Fact]
    public void MovingSelectionPreservesSizeAndClampsToImageBounds()
    {
        var region = new CaptureRegion(10, 20, 100, 80);
        Assert.Equal(new CaptureRegion(40, 60, 100, 80), region.Moved(30, 40, 200, 150));
        Assert.Equal(new CaptureRegion(100, 70, 100, 80), region.Moved(500, 500, 200, 150));
        Assert.Equal(new CaptureRegion(0, 0, 100, 80), region.Moved(-500, -500, 200, 150));
        Assert.Equal(region, region.Moved(0, 0, 200, 150));
    }

    [Fact]
    public void StepStampSupportsPlacementHitTestingRecolorAndRenumbering()
    {
        var document = new CaptureDocument();
        var s1 = new CaptureAnnotation(CaptureTool.StepStamp, new(0.25, 0.5), new(0.25, 0.5), 0xFF3B30, 4.8, SequenceNumber: document.NextNumber);
        Assert.True(s1.IsValid);
        Assert.False((s1 with { SequenceNumber = null }).IsValid);

        document.Add(s1);
        var s2 = new CaptureAnnotation(CaptureTool.StepStamp, new(0.75, 0.5), new(0.75, 0.5), 0x337AFF, 4.8, SequenceNumber: document.NextNumber);
        document.Add(s2);
        Assert.Equal(3, document.NextNumber);

        // Hit inside and near badge radius, miss far away.
        Assert.True(s1.Hits(new(0.25, 0.5), 400, 200, 2));
        Assert.True(s1.Hits(new(0.27, 0.5), 400, 200, 2));
        Assert.False(s1.Hits(new(0.45, 0.5), 400, 200, 2));

        // Recolor works on StepStamp.
        Assert.True(document.Recolor(s1.Id, 0x33C759));
        Assert.Equal(0x33C759u, document.Annotations[0].Color);

        // Delete first stamp and verify renumbering.
        document.Delete(s1.Id, renumber: true);
        Assert.Equal(1, Assert.Single(document.Annotations).SequenceNumber);
        Assert.Equal(2, document.NextNumber);

        document.Undo();
        Assert.Equal(new int?[] { 1, 2 }, document.Annotations.Select(a => a.SequenceNumber));
    }

    [Fact]
    public void EllipseHitsPerimeterAndSupportsSequenceBadges()
    {
        // 400x200 canvas; ellipse bbox [0.2..0.8] x [0.2..0.8] -> rx=120px, ry=60px, center=(200, 100)
        var ellipse = new CaptureAnnotation(CaptureTool.Ellipse, new(0.2, 0.2), new(0.8, 0.8), 0xFF3B30, 3, SequenceNumber: 1);
        Assert.True(ellipse.IsValid);
        Assert.True(CaptureAnnotation.SupportsSequenceNumber(CaptureTool.Ellipse));

        // Top, bottom, left, right perimeter points hit.
        Assert.True(ellipse.Hits(new(0.5, 0.2), 400, 200, 3));
        Assert.True(ellipse.Hits(new(0.5, 0.8), 400, 200, 3));
        Assert.True(ellipse.Hits(new(0.2, 0.5), 400, 200, 3));
        Assert.True(ellipse.Hits(new(0.8, 0.5), 400, 200, 3));

        // Diagonal point on ellipse: x = 200 + 120*cos(pi/4) = 284.85 -> 0.7121, y = 100 + 60*sin(pi/4) = 142.43 -> 0.7121
        Assert.True(ellipse.Hits(new(0.712, 0.712), 400, 200, 3));

        // Bounding-box corner (0.2, 0.2) is far outside an ellipse! Must NOT hit!
        Assert.False(ellipse.Hits(new(0.2, 0.2), 400, 200, 3));

        // Center (0.5, 0.5) is far inside the perimeter -> must NOT hit.
        Assert.False(ellipse.Hits(new(0.5, 0.5), 400, 200, 3));

        // Sequence badge hits.
        var badge = CaptureSequenceBadge.For(ellipse, 400, 200);
        Assert.True(ellipse.Hits(new(badge.CenterX / 400, badge.CenterY / 200), 400, 200, 2));
    }

    [Fact]
    public void HighlighterSupportsFreehandShiftSnapOpacityClampAndRectHit()
    {
        Assert.Equal(0.2, CaptureAnnotation.ClampHighlighterOpacity(0.05));
        Assert.Equal(0.7, CaptureAnnotation.ClampHighlighterOpacity(0.95));
        Assert.Equal(0.38, CaptureAnnotation.ClampHighlighterOpacity(double.NaN));

        // Point coalescing skips sub-threshold jitter.
        var points = new List<CapturePoint>();
        CaptureAnnotation.AppendCoalescedPoint(points, new(0.1, 0.5), 400, 200, 2.0);
        CaptureAnnotation.AppendCoalescedPoint(points, new(0.101, 0.501), 400, 200, 2.0); // ~0.45px -> skipped
        CaptureAnnotation.AppendCoalescedPoint(points, new(0.5, 0.5), 400, 200, 2.0);
        Assert.Equal(2, points.Count);

        // Shift snap snaps to dominant axis in physical pixels.
        var horiz = CaptureAnnotation.SnapHighlighterLineEnd(new(0.1, 0.5), new(0.6, 0.55), 400, 200);
        Assert.Equal(new CapturePoint(0.6, 0.5), horiz);
        var vert = CaptureAnnotation.SnapHighlighterLineEnd(new(0.5, 0.1), new(0.52, 0.8), 400, 200);
        Assert.Equal(new CapturePoint(0.5, 0.8), vert);

        var freehand = new CaptureAnnotation(CaptureTool.Highlighter, new(0.1, 0.5), new(0.5, 0.5), 0xFFD60A, 18)
        {
            HighlighterStyle = HighlighterStyle.Freehand,
            Opacity = 0.38,
            Points = [.. points],
        };
        Assert.True(freehand.IsValid);
        Assert.True(freehand.Hits(new(0.3, 0.5), 400, 200, 2));
        Assert.False(freehand.Hits(new(0.3, 0.8), 400, 200, 2));

        var rect = new CaptureAnnotation(CaptureTool.Highlighter, new(0.2, 0.2), new(0.6, 0.6), 0xFFD60A, 18)
        {
            HighlighterStyle = HighlighterStyle.Rectangle,
            Opacity = 0.45,
        };
        Assert.True(rect.IsValid);
        Assert.True(rect.Hits(new(0.4, 0.4), 400, 200, 2)); // interior hits
        Assert.False(rect.Hits(new(0.8, 0.8), 400, 200, 2));
    }

    [Fact]
    public void VectorEraserDeleteBatchProducesSingleUndoAndRestoreMaskPreservesOrder()
    {
        var document = new CaptureDocument();
        var s1 = new CaptureAnnotation(CaptureTool.StepStamp, new(0.1, 0.5), new(0.1, 0.5), 0xFF3B30, 4.8, SequenceNumber: document.NextNumber);
        document.Add(s1);
        var s2 = new CaptureAnnotation(CaptureTool.StepStamp, new(0.3, 0.5), new(0.3, 0.5), 0xFF3B30, 4.8, SequenceNumber: document.NextNumber);
        document.Add(s2);
        var s3 = new CaptureAnnotation(CaptureTool.StepStamp, new(0.5, 0.5), new(0.5, 0.5), 0xFF3B30, 4.8, SequenceNumber: document.NextNumber);
        document.Add(s3);
        var mask = new CaptureAnnotation(CaptureTool.Eraser, new(0.2, 0.5), new(0.4, 0.5), 0, 20)
        {
            EraserMode = EraserMode.RestoreMask,
            Points = [new(0.2, 0.5), new(0.4, 0.5)],
        };
        Assert.True(mask.IsValid);
        Assert.False(mask.Hits(new(0.3, 0.5), 400, 200, 5));

        document.Add(mask);
        Assert.False(document.Recolor(mask.Id, 0x337AFF));

        // Rebase transforms restore mask points too.
        document.Rebase(new(0, 0, 200, 200), new(0, 0, 400, 400));
        Assert.Equal(new CapturePoint(0.1, 0.25), document.Annotations[3].Points[0]);

        // Batch delete removes s1 & s3 in ONE undo step and renumbers s2 -> 1.
        var removed = document.DeleteBatch([s1.Id, s3.Id], renumber: true);
        Assert.Equal(2, removed);
        Assert.Equal(2, document.Annotations.Count);
        Assert.Equal(1, document.Annotations[0].SequenceNumber);
        Assert.Equal(mask.Id, document.Annotations[1].Id);

        // No-op DeleteBatch preserves redo.
        document.Undo();
        Assert.True(document.CanRedo);
        Assert.Equal(0, document.DeleteBatch([Guid.NewGuid()], renumber: true));
        Assert.True(document.CanRedo);

        // Redo reapplies batch delete; single Undo restores all 3 stamps + original numbers.
        document.Redo();
        Assert.Equal(2, document.Annotations.Count);
        document.Undo();
        Assert.Equal(4, document.Annotations.Count);
        Assert.Equal(new int?[] { 1, 2, 3, null }, document.Annotations.Select(a => a.SequenceNumber));
    }
}
