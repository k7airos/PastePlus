using System.Text;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;

namespace PastePlus.Tests;

public class OcrTextSelectionTests
{
    [Fact]
    public void SortsBlocksIntoVisualReadingOrderWithRowClustering()
    {
        // 故意打乱输入顺序，并在同一视觉行里加入轻微垂直抖动（如不同字形基线偏差）
        var blocks = new StructuredOcrBlock[]
        {
            new("world", 0.32, 0.104, 0.16, 0.040),
            new("Line 2", 0.10, 0.250, 0.20, 0.040),
            new("Hello", 0.10, 0.100, 0.18, 0.042),
            new("tail", 0.55, 0.255, 0.14, 0.036),
        };

        var selection = new OcrTextSelection(blocks);

        Assert.False(selection.IsEmpty);
        Assert.Equal(2, selection.RowCount);
        Assert.Equal(4, selection.Blocks.Count);
        Assert.Equal(["Hello", "world", "Line 2", "tail"], selection.Blocks.Select(b => b.Text).ToArray());
        Assert.Equal([0, 0, 1, 1], selection.Blocks.Select(b => b.RowIndex).ToArray());
        Assert.Equal([0, 1, 0, 1], selection.Blocks.Select(b => b.ColumnIndex).ToArray());
        Assert.Equal("Hello world\nLine 2 tail", selection.FullText);
    }

    [Fact]
    public void EstimatesCjkAndAsciiRelativeWidthsForIntraLineSelection()
    {
        // PP-OCRv6 整行框：前 5 个英文字符 ("iiiii") 明显窄于后 2 个汉字 ("世界")
        var line = new StructuredOcrBlock("iiiii世界", 0.10, 0.20, 0.80, 0.06);
        var model = new OcrTextSelection([line]);

        var asciiWeight = OcrTextSelection.EstimateCharacterWeight(new Rune('i'));
        var cjkWeight = OcrTextSelection.EstimateCharacterWeight(new Rune('世'));
        Assert.True(cjkWeight > asciiWeight * 2.5);

        // 5 * 0.30 = 1.50 vs 2 * 1.0 = 2.00，因此 5 个 'i' 应只占不到一半宽度，而不是均分的 5/7
        var boundaryX = model.GetCharLeft(0, 5);
        Assert.InRange(boundaryX, 0.10 + 0.80 * 0.35, 0.10 + 0.80 * 0.49);

        // 拖拽选中后半段汉字 "世界"
        var cjkOnly = model.SelectRange(
            new OcrNormalizedPoint(boundaryX + 0.002, 0.23),
            new OcrNormalizedPoint(0.90, 0.23));
        Assert.Equal("世界", cjkOnly.Text);
        var rect = Assert.Single(cjkOnly.Highlights);
        Assert.InRange(rect.X, boundaryX - 1e-6, boundaryX + 1e-6);
        Assert.InRange(rect.Right, 0.90 - 1e-6, 0.90 + 1e-6);

        // 拖拽选中混合片段 "ii世"
        var startX = model.GetCharLeft(0, 3) + 0.001;
        var endX = model.GetCharLeft(0, 6) - 0.001;
        var mixed = model.SelectRange(
            new OcrNormalizedPoint(startX, 0.23),
            new OcrNormalizedPoint(endX, 0.23));
        Assert.Equal("ii世", mixed.Text);
    }

    [Fact]
    public void SupportsForwardAndBackwardMultiWordAndMultiLineDragEquivalently()
    {
        var blocks = new StructuredOcrBlock[]
        {
            new("Alpha", 0.10, 0.10, 0.20, 0.05),
            new("Beta", 0.36, 0.10, 0.18, 0.05),
            new("中文", 0.10, 0.25, 0.16, 0.05),
            new("测试", 0.27, 0.25, 0.16, 0.05), // 紧密相邻的中文词块不插入多余空格
            new("End", 0.10, 0.40, 0.15, 0.05),
        };
        var model = new OcrTextSelection(blocks);

        // 从第 1 行 Alpha 中间拖到第 3 行 End 末尾
        var anchor = new OcrNormalizedPoint(model.GetCharLeft(0, 2) + 0.001, 0.125);
        var active = new OcrNormalizedPoint(0.30, 0.425);

        var forward = model.SelectRange(anchor, active);
        var backward = model.SelectRange(active, anchor);

        Assert.False(forward.IsEmpty);
        Assert.Equal("pha Beta\n中文测试\nEnd", forward.Text);
        Assert.Equal(forward.Text, backward.Text);
        Assert.Equal(forward.Highlights.Count, backward.Highlights.Count);
        Assert.Equal(5, forward.Highlights.Count);
        for (var i = 0; i < forward.Highlights.Count; i++)
            Assert.Equal(forward.Highlights[i], backward.Highlights[i]);
    }

    [Fact]
    public void InsertsSpaceBetweenDistantCjkColumnsOnSameRow()
    {
        var blocks = new StructuredOcrBlock[]
        {
            new("项目", 0.10, 0.20, 0.10, 0.04),
            new("状态", 0.55, 0.20, 0.10, 0.04),
        };
        var model = new OcrTextSelection(blocks);

        var all = model.SelectAll();
        Assert.Equal("项目 状态", all.Text);
    }

    [Fact]
    public void HitTestRespectsToleranceAndPrefersDirectHit()
    {
        var blocks = new StructuredOcrBlock[]
        {
            new("Left", 0.10, 0.20, 0.15, 0.05),
            new("Right", 0.26, 0.20, 0.15, 0.05),
        };
        var model = new OcrTextSelection(blocks);

        // 直接命中
        var direct = model.HitTest(0.15, 0.22);
        Assert.NotNull(direct);
        Assert.Equal(0, direct.Value.BlockIndex);
        Assert.True(direct.Value.IsDirectHit);

        // 容差命中（略在左边界外）
        var near = model.HitTest(0.097, 0.22, toleranceX: 0.005, toleranceY: 0.005);
        Assert.NotNull(near);
        Assert.Equal(0, near.Value.BlockIndex);
        Assert.False(near.Value.IsDirectHit);

        // 空白处未命中
        Assert.Null(model.HitTest(0.80, 0.80));

        // NaN / Infinity 安全返回 null
        Assert.Null(model.HitTest(double.NaN, 0.22));
        Assert.Null(model.HitTest(0.15, double.PositiveInfinity));
    }

    [Fact]
    public void DoubleClickSelectsEntireBlockAndSelectAllCoversAllBlocks()
    {
        var blocks = new StructuredOcrBlock[]
        {
            new("First", 0.10, 0.10, 0.20, 0.05),
            new("Second", 0.40, 0.10, 0.22, 0.05),
            new("Third", 0.10, 0.22, 0.20, 0.05),
        };
        var model = new OcrTextSelection(blocks);

        var clicked = model.SelectBlockAt(0.50, 0.12);
        Assert.Equal("Second", clicked.Text);
        var singleRect = Assert.Single(clicked.Highlights);
        Assert.Equal(0.40, singleRect.X, precision: 9);
        Assert.Equal(0.10, singleRect.Y, precision: 9);
        Assert.Equal(0.22, singleRect.Width, precision: 9);
        Assert.Equal(0.05, singleRect.Height, precision: 9);

        // 空白处双击返回空
        Assert.True(model.SelectBlockAt(0.90, 0.90).IsEmpty);

        // 全选覆盖全部 3 块
        var all = model.SelectAll();
        Assert.Equal("First Second\nThird", all.Text);
        Assert.Equal(3, all.Highlights.Count);
    }

    [Fact]
    public void HandlesEmptyWhitespaceDegenerateAndMultilineBoxesSafely()
    {
        Assert.True(OcrTextSelection.Empty.IsEmpty);
        Assert.True(OcrTextSelection.Empty.SelectAll().IsEmpty);
        Assert.True(OcrTextSelection.Empty.SelectRange(new(0, 0), new(1, 1)).IsEmpty);
        Assert.Null(OcrTextSelection.Empty.HitTest(0.5, 0.5));

        var noisy = new StructuredOcrBlock[]
        {
            new("   ", 0.1, 0.1, 0.2, 0.05),
            new("ZeroW", 0.1, 0.2, 0.0, 0.05),
            new("NegH", 0.1, 0.2, 0.2, -0.05),
            new("NaN", double.NaN, 0.2, 0.2, 0.05),
            new("Inf", 0.1, 0.2, double.PositiveInfinity, 0.05),
            new("OutOfBounds", 1.2, 0.2, 0.2, 0.05),
            new("Clamped", -0.1, 0.10, 0.30, 0.05), // 钳制后为 X=0, Width=0.20
            new("RowA\r\nRowB", 0.10, 0.30, 0.30, 0.10), // 内嵌换行拆成两行
        };

        var model = new OcrTextSelection(noisy);
        Assert.Equal(3, model.Blocks.Count);
        Assert.Equal("Clamped", model.Blocks[0].Text);
        Assert.InRange(model.Blocks[0].Bounds.X, 0, 1e-9);
        Assert.InRange(model.Blocks[0].Bounds.Width, 0.20 - 1e-6, 0.20 + 1e-6);
        Assert.Equal("RowA", model.Blocks[1].Text);
        Assert.Equal("RowB", model.Blocks[2].Text);
        Assert.Equal("Clamped\nRowA\nRowB", model.FullText);
    }

    [Fact]
    public void ClampsOutOfBoundsDragCoordinatesAndPreservesSurrogatePairs()
    {
        var blocks = new StructuredOcrBlock[]
        {
            new("🚀Go", 0.20, 0.30, 0.40, 0.06),
        };
        var model = new OcrTextSelection(blocks);

        // 越界拖拽 (-0.5, -0.5) -> (1.5, 1.5) 应安全全选
        var clamped = model.SelectRange(new(-0.5, -0.5), new(1.5, 1.5));
        Assert.Equal("🚀Go", clamped.Text);

        // NaN 拖拽安全返回空
        Assert.True(model.SelectRange(new(double.NaN, 0.33), new(0.5, 0.33)).IsEmpty);

        // 代理对不会在中间被切开（"🚀" 占 UTF-16 索引 0..2）
        var afterEmoji = model.GetCharLeft(0, 2);
        var onlyEmoji = model.SelectRange(
            new OcrNormalizedPoint(0.20, 0.33),
            new OcrNormalizedPoint(afterEmoji, 0.33));
        Assert.Equal("🚀", onlyEmoji.Text);
        Assert.False(char.IsSurrogate(onlyEmoji.Text[^1]) && onlyEmoji.Text.Length == 1);

        // 强制传入落在低代理上的光标也会自动回退到有效标量边界
        var safeCursor = model.SelectCursorRange(new OcrTextCursor(0, 1), new OcrTextCursor(0, 4));
        Assert.Equal("🚀Go", safeCursor.Text);

        // 空白处短拖（都在所有文字下方）不会误选文字
        Assert.True(model.SelectRange(new(0.2, 0.8), new(0.6, 0.9)).IsEmpty);
    }

    [Fact]
    public void PlaceQuickCapsuleAvoidsToolbarAndStaysWithinCanvas()
    {
        const double canvasW = 1920, canvasH = 1080;
        var selection = new CaptureToolbarRect(500, 300, 600, 360);

        // 场景 1：工具栏在选区下方 -> 胶囊应放在选区上方，完全不遮挡原图且不与工具栏重叠
        var toolbarBelow = new CaptureToolbarRect(420, 670, 760, 88);
        var placedAbove = OcrTextSelection.PlaceQuickCapsule(selection, 0, toolbarBelow, 380, 42, canvasW, canvasH);
        Assert.True(placedAbove.Bottom <= selection.Top);
        Assert.False(placedAbove.Intersects(toolbarBelow));

        // 场景 2：工具栏在选区上方 -> 胶囊应放在选区下方
        var toolbarAbove = new CaptureToolbarRect(420, 202, 760, 88);
        var placedBelow = OcrTextSelection.PlaceQuickCapsule(selection, 0, toolbarAbove, 380, 42, canvasW, canvasH);
        Assert.True(placedBelow.Top >= selection.Bottom);
        Assert.False(placedBelow.Intersects(toolbarAbove));

        // 场景 3：全屏选区且工具栏内嵌底部 -> 胶囊应紧贴工具栏上方且不越出画布
        var fullScreen = new CaptureToolbarRect(0, 0, canvasW, canvasH);
        var toolbarInside = new CaptureToolbarRect(580, 966, 760, 88);
        var placedOverToolbar = OcrTextSelection.PlaceQuickCapsule(fullScreen, 0, toolbarInside, 380, 42, canvasW, canvasH);
        Assert.True(placedOverToolbar.Bottom <= toolbarInside.Top);
        Assert.True(placedOverToolbar.Top >= 12 && placedOverToolbar.Left >= 12 && placedOverToolbar.Right <= canvasW - 12);
    }
}
