using System.Text;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

/// <summary>对齐 macOS PastePlusCoreBehaviorTests 中记录预览的位置、按键、图片缩放与文本/Markdown 规则。</summary>
public sealed class RecordPreviewTests
{
    [Fact]
    public void PlacementKeepsPreviewAdjacentAndOnScreen()
    {
        var screen = new PreviewRect(0, 0, 1470, 920);
        var bottomPanel = new PreviewRect(0, 620, 1470, 300);
        var above = new RecordPreviewStage(bottomPanel, HistoryPanelPlacement.Bottom, screen);
        Assert.Equal(RecordPreviewSide.Above, above.Side);
        Assert.False(above.Region.Intersects(bottomPanel));

        var aboveFrame = above.Frame(600, 400);
        Assert.Equal(above.Region.Bottom, aboveFrame.Bottom);
        Assert.Equal(aboveFrame.Y + RecordPreviewLayout.SlideDistance, above.Hidden(aboveFrame).Y);

        var topPanel = new PreviewRect(0, 0, 1470, 294);
        var below = new RecordPreviewStage(topPanel, HistoryPanelPlacement.Top, screen);
        Assert.Equal(RecordPreviewSide.Below, below.Side);
        Assert.False(below.Region.Intersects(topPanel));
        var belowFrame = below.Frame(600, 400);
        Assert.Equal(below.Region.Y, belowFrame.Y);
        Assert.Equal(belowFrame.Y - RecordPreviewLayout.SlideDistance, below.Hidden(belowFrame).Y);

        // 浮在屏幕中间的小面板：优先放较宽的一侧，并与面板顶边对齐。
        var leftDropdown = new PreviewRect(120, 180, 360, 440);
        var toRight = new RecordPreviewStage(leftDropdown, edge: null, screen);
        Assert.Equal(RecordPreviewSide.Right, toRight.Side);
        var rightFrame = toRight.Frame(500, 300);
        Assert.Equal(leftDropdown.Y, rightFrame.Y);
        Assert.Equal(toRight.Region.X, rightFrame.X);
        Assert.Equal(rightFrame.X - RecordPreviewLayout.SlideDistance, toRight.Hidden(rightFrame).X);

        var rightDropdown = new PreviewRect(1020, 180, 360, 440);
        var toLeft = new RecordPreviewStage(rightDropdown, edge: null, screen);
        Assert.Equal(RecordPreviewSide.Left, toLeft.Side);
        var leftFrame = toLeft.Frame(500, 300);
        Assert.Equal(toLeft.Region.Right, leftFrame.Right);
        Assert.Equal(leftFrame.X + RecordPreviewLayout.SlideDistance, toLeft.Hidden(leftFrame).X);

        // 副屏与矮屏：始终留在屏幕内且保底可读高度。
        foreach (var (panelHeight, screenHeight) in new[] { (300.0, 420.0), (300.0, 600.0), (500.0, 700.0) })
        {
            var small = new PreviewRect(-800, 100, 800, screenHeight);
            foreach (var edge in new[] { HistoryPanelPlacement.Top, HistoryPanelPlacement.Bottom })
            {
                var py = edge == HistoryPanelPlacement.Top ? small.Y : small.Bottom - panelHeight;
                var stage = new RecordPreviewStage(new PreviewRect(-800, py, 800, panelHeight), edge, small);
                Assert.True(stage.Region.X >= small.X && stage.Region.Right <= small.Right);
                Assert.True(stage.Region.Y >= small.Y && stage.Region.Bottom <= small.Bottom);
                Assert.True(stage.Region.Height >= RecordPreviewLayout.MinimumHeight);
            }
        }
    }

    [Fact]
    public void PreviewKeysRespectSearchTypingAndBrowsing()
    {
        var search = new RecordPreviewKeyContext(IsOpen: false, IsEditingText: true, IsSearchFocused: true);
        Assert.True(RecordPreviewKeys.TakesSpace(0, search, isTypingQuery: false));
        Assert.False(RecordPreviewKeys.TakesSpace(0, search, isTypingQuery: true));
        Assert.False(RecordPreviewKeys.TakesSpace(HotKey.ModShift, search, isTypingQuery: false));

        var form = new RecordPreviewKeyContext(IsOpen: true, IsEditingText: true, IsSearchFocused: false);
        Assert.False(RecordPreviewKeys.TakesSpace(0, form, isTypingQuery: false));
        Assert.True(RecordPreviewKeys.TakesSpace(0, new RecordPreviewKeyContext(IsOpen: true), isTypingQuery: true));

        // Ctrl+Y 随时能开关（非其他表单）；关闭态不接缩放和滚动键。
        Assert.Equal(RecordPreviewKeyAction.Toggle, RecordPreviewKeys.Action(RecordPreviewKeys.VkY, HotKey.ModControl, search));
        Assert.Null(RecordPreviewKeys.Action(RecordPreviewKeys.VkY, HotKey.ModControl, form));
        Assert.Null(RecordPreviewKeys.Action(RecordPreviewKeys.VkEscape, 0, search));
        Assert.Null(RecordPreviewKeys.Action(RecordPreviewKeys.VkOemPlus, HotKey.ModControl, search));

        var open = search with { IsOpen = true };
        Assert.Equal(RecordPreviewKeyAction.Close, RecordPreviewKeys.Action(RecordPreviewKeys.VkEscape, 0, open));
        Assert.Equal(RecordPreviewKeyAction.ZoomIn, RecordPreviewKeys.Action(RecordPreviewKeys.VkOemPlus, HotKey.ModControl, open));
        Assert.Equal(RecordPreviewKeyAction.ZoomIn, RecordPreviewKeys.Action(RecordPreviewKeys.VkOemPlus, HotKey.ModControl | HotKey.ModShift, open));
        Assert.Equal(RecordPreviewKeyAction.ZoomOut, RecordPreviewKeys.Action(RecordPreviewKeys.VkOemMinus, HotKey.ModControl, open));
        Assert.Equal(RecordPreviewKeyAction.ZoomToFit, RecordPreviewKeys.Action(RecordPreviewKeys.VkNumber0, HotKey.ModControl, open));
        Assert.Equal(RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.PageUp), RecordPreviewKeys.Action(RecordPreviewKeys.VkPageUp, 0, open));
        Assert.Equal(RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.PageDown), RecordPreviewKeys.Action(RecordPreviewKeys.VkPageDown, 0, open));
        Assert.Equal(RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.LineUp), RecordPreviewKeys.Action(RecordPreviewKeys.VkUp, HotKey.ModAlt, open));
        Assert.Equal(RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.LineDown), RecordPreviewKeys.Action(RecordPreviewKeys.VkDown, HotKey.ModAlt, open));

        Assert.Null(RecordPreviewKeys.Action(RecordPreviewKeys.VkC, HotKey.ModControl, open));
        Assert.Equal(RecordPreviewKeyAction.CopySelection, RecordPreviewKeys.Action(RecordPreviewKeys.VkC, HotKey.ModControl, open with { HasSelectedText = true }));
    }

    [Fact]
    public void ImageZoomHandlesSmallNormalAndTallScreenshots()
    {
        // 小图放大到长边 320，最多 4 倍。
        var small = RecordPreviewImagePolicy.Zoom(64, 64, maxWidth: 900, maxHeight: 600, scale: 1);
        Assert.False(small.IsTall);
        Assert.Equal(4.0, small.Initial, precision: 3);

        // 长截图按宽度铺满、从顶部看起。
        var tall = RecordPreviewImagePolicy.Zoom(800, 6000, maxWidth: 1000, maxHeight: 600, scale: 1);
        Assert.True(tall.IsTall);
        Assert.True(tall.Initial > tall.Fit);
        var tallWindow = RecordPreviewImagePolicy.WindowSize(800, 6000, tall.Initial, maxWidth: 1000, maxHeight: 600);
        Assert.InRange(tallWindow.Width, RecordPreviewImagePolicy.TallWidthMin, RecordPreviewImagePolicy.TallWidthMax);
        Assert.Equal(600, tallWindow.Height);

        // 极小窗口保护。
        var tiny = RecordPreviewImagePolicy.WindowSize(10, 10, zoom: 1, maxWidth: 800, maxHeight: 600);
        Assert.Equal(RecordPreviewLayout.MinimumImageWidth, tiny.Width);
        Assert.Equal(RecordPreviewLayout.MinimumImageHeight, tiny.Height);

        // 双击切换 initial ↔ actual（两者相近时到 200%）。
        var normal = RecordPreviewImagePolicy.Zoom(2000, 1200, maxWidth: 800, maxHeight: 500, scale: 1);
        var zoomed = RecordPreviewImagePolicy.DoubleClickZoom(normal.Initial, normal);
        Assert.Equal(normal.Actual, zoomed, precision: 3);
        Assert.Equal(normal.Initial, RecordPreviewImagePolicy.DoubleClickZoom(zoomed, normal), precision: 3);

        // 解码上限遵守 4000 万像素限制。
        var hugeScale = RecordPreviewImagePolicy.DecodeScale(10000, 10000, zoom: 2, scale: 2);
        Assert.True(10000 * hugeScale * 10000 * hugeScale <= RecordPreviewImagePolicy.MaximumPixels + 1);
        Assert.True(RecordPreviewImagePolicy.NeedsMoreDetail(decoded: 0.25, width: 2000, height: 1000, zoom: 1, scale: 1));
    }

    [Fact]
    public void TextDetectionMatchingFoldingAndDecoding()
    {
        Assert.True(RecordPreviewText.IsMarkdownFile("README.md"));
        Assert.True(RecordPreviewText.IsMarkdownFile("notes.MDX"));
        Assert.False(RecordPreviewText.IsMarkdownFile("code.cs"));

        Assert.True(RecordPreviewText.LooksLikeMarkdown("# Title\n\n- item 1\n- item 2\n\n**bold** text"));
        Assert.True(RecordPreviewText.LooksLikeMarkdown("```csharp\nConsole.WriteLine(1);\n```"));
        Assert.False(RecordPreviewText.LooksLikeMarkdown("Just a single plain sentence."));
        Assert.False(RecordPreviewText.LooksLikeMarkdown("// comment\nint a = 1;\nint b = 2;\nif (a > 0) {\n    return b;\n}"));

        var matches = RecordPreviewText.Matches("PastePlus", "Welcome to pasteplus! PASTEPLUS works.");
        Assert.Equal(2, matches.Count);
        Assert.Equal((11, 9), (matches[0].Start, matches[0].Length));

        var multiWord = RecordPreviewText.Matches("alpha gamma", "gamma comes before alpha");
        Assert.Equal(2, multiWord.Count);
        Assert.Equal(0, multiWord[0].Start);

        // 超长行折行避开代理对且复制时无损还原。
        var longLine = new string('a', RecordPreviewText.MaximumLineLength - 1) + "😀" + new string('b', 100);
        var positions = RecordPreviewText.FoldPositions(longLine);
        Assert.Single(positions);
        Assert.Equal(RecordPreviewText.MaximumLineLength - 1, positions[0]);
        var folded = RecordPreviewText.FoldLongLines(longLine);
        Assert.Equal(longLine, RecordPreviewText.UnfoldForCopy(folded));

        // 文本解码：UTF-8、截断多字节、UTF-16 BOM 与二进制拒绝。
        var utf8 = Encoding.UTF8.GetBytes("你好世界");
        Assert.Equal("你好世界", RecordPreviewText.DecodeText(utf8, isTruncated: false));
        Assert.Equal("你好世", RecordPreviewText.DecodeText(utf8[..^1], isTruncated: true));
        Assert.Null(RecordPreviewText.DecodeText([0x89, 0x50, 0x4E, 0x47, 0x00, 0x01], isTruncated: false));
    }

    [Fact]
    public void MarkdownParserHandlesBlocksAndInlines()
    {
        const string sample = """
            ---
            title: Demo
            ---

            # Main Heading

            Paragraph with **bold**, *italic*, `code`, ~~del~~, [link](https://example.com), and ![pic](https://example.com/a.png).

            > Quoted line

            - [x] Done task
            - [ ] Pending task

            | Name | Value |
            | --- | --- |
            | A | 1 |

            ```js
            const x = 1;
            ```
            """;

        var blocks = RecordPreviewMarkdownParser.Parse(sample);
        Assert.Contains(blocks, b => b is MarkdownBlock.CodeBlock { Code: "title: Demo" });
        Assert.Contains(blocks, b => b is MarkdownBlock.Heading { Level: 1 });
        Assert.Contains(blocks, b => b is MarkdownBlock.ListItem { Marker: "☑" });
        Assert.Contains(blocks, b => b is MarkdownBlock.ListItem { Marker: "☐" });
        Assert.Contains(blocks, b => b is MarkdownBlock.Table { Headers.Count: 2, Rows.Count: 1 });
        Assert.Contains(blocks, b => b is MarkdownBlock.CodeBlock { Code: "const x = 1;" });

        var para = Assert.IsType<MarkdownBlock.Paragraph>(blocks.First(b => b is MarkdownBlock.Paragraph { QuoteDepth: 0 }));
        Assert.Contains(para.Inlines, i => i.Kind == MarkdownInlineKind.Text && i.Bold && i.Text == "bold");
        Assert.Contains(para.Inlines, i => i.Kind == MarkdownInlineKind.Code && i.Text == "code");
        Assert.Contains(para.Inlines, i => i.Kind == MarkdownInlineKind.Link && i.Url == "https://example.com");
        Assert.Contains(para.Inlines, i => i.Kind == MarkdownInlineKind.ImagePlaceholder && i.Text == "pic");
    }

    [Fact]
    public void IdleWindowReleaseStateSchedulesCancelsAndPreventsDoubleDestroy()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), RecordPreviewIdleReleaseState.IdleReleaseDelay);

        var state = new RecordPreviewIdleReleaseState();

        // 从未创建预览窗时关闭，不安排销毁计时。
        state.OnOpened();
        Assert.Null(state.OnClosedAndHidden());
        Assert.False(state.IsPendingRelease);
        Assert.False(state.TryReleaseImmediately());

        // 创建窗口并关闭后安排 3s 静置销毁；期间重开立即取消并复用既有窗口，旧令牌作废。
        state.OnOpened();
        state.OnWindowCreated();
        Assert.True(state.HasWindow);
        Assert.False(state.TryReleaseImmediately());

        var token1 = state.OnClosedAndHidden();
        Assert.NotNull(token1);
        Assert.True(state.IsPendingRelease);
        Assert.True(state.HasWindow);

        state.OnOpened();
        Assert.False(state.IsPendingRelease);
        Assert.True(state.HasWindow);
        Assert.False(state.TryConsumeIdleRelease(token1.Value));
        Assert.True(state.HasWindow);

        // 再次关闭且超过静置时间：旧令牌无效，新令牌消费一次后销毁窗口，不可重复消费。
        var token2 = state.OnClosedAndHidden();
        Assert.NotNull(token2);
        Assert.NotEqual(token1, token2);
        Assert.False(state.TryConsumeIdleRelease(token1.Value));
        Assert.True(state.TryConsumeIdleRelease(token2.Value));
        Assert.False(state.HasWindow);
        Assert.False(state.IsPendingRelease);
        Assert.False(state.TryConsumeIdleRelease(token2.Value));

        // 销毁后重新打开创建新窗口；若宿主面板隐藏满 2 秒提前释放，静置计时令牌自动失效。
        state.OnOpened();
        state.OnWindowCreated();
        var token3 = state.OnClosedAndHidden();
        Assert.NotNull(token3);
        Assert.True(state.TryReleaseImmediately());
        Assert.False(state.HasWindow);
        Assert.False(state.IsPendingRelease);
        Assert.False(state.TryConsumeIdleRelease(token3.Value));
        Assert.False(state.TryReleaseImmediately());
    }
}
