using System.Buffers;
using System.Globalization;
using System.Text;
using PastePlus.Core.Services;

namespace PastePlus.Core.Presentation;

/// <summary>归一化坐标点（0..1，左上角原点）。</summary>
public readonly record struct OcrNormalizedPoint(double X, double Y);

/// <summary>归一化选区高亮矩形（0..1，左上角原点）。</summary>
public readonly record struct OcrHighlightRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double MidX => X + Width * 0.5;
    public double MidY => Y + Height * 0.5;
    public bool IsValid =>
        double.IsFinite(X)
        && double.IsFinite(Y)
        && double.IsFinite(Width)
        && double.IsFinite(Height)
        && Width > 0
        && Height > 0;
}

/// <summary>按阅读顺序整理后的单个 OCR 文本块布局。</summary>
public readonly record struct OcrTextBlockLayout(
    int Index,
    int RowIndex,
    int ColumnIndex,
    string Text,
    OcrHighlightRect Bounds);

/// <summary>文本块与字符边界光标（CharIndex 永远落在有效 UTF-16 标量边界，不切开代理对）。</summary>
public readonly record struct OcrTextCursor(int BlockIndex, int CharIndex) : IComparable<OcrTextCursor>
{
    public int CompareTo(OcrTextCursor other)
    {
        var blockCmp = BlockIndex.CompareTo(other.BlockIndex);
        return blockCmp != 0 ? blockCmp : CharIndex.CompareTo(other.CharIndex);
    }

    public static bool operator <(OcrTextCursor left, OcrTextCursor right) => left.CompareTo(right) < 0;
    public static bool operator <=(OcrTextCursor left, OcrTextCursor right) => left.CompareTo(right) <= 0;
    public static bool operator >(OcrTextCursor left, OcrTextCursor right) => left.CompareTo(right) > 0;
    public static bool operator >=(OcrTextCursor left, OcrTextCursor right) => left.CompareTo(right) >= 0;
}

/// <summary>指针命中测试结果。</summary>
public readonly record struct OcrHitResult(
    int BlockIndex,
    int CharIndex,
    bool IsDirectHit,
    OcrHighlightRect BlockBounds);

/// <summary>交互式划选结果：选中文本 + 各片段高亮矩形。</summary>
public sealed record OcrSelectionResult(
    string Text,
    IReadOnlyList<OcrHighlightRect> Highlights,
    OcrTextCursor? Start,
    OcrTextCursor? End)
{
    public static OcrSelectionResult Empty { get; } = new(string.Empty, [], null, null);
    public bool IsEmpty => string.IsNullOrEmpty(Text) || Highlights.Count == 0;
}

/// <summary>
/// 截图原图 OCR 交互式选字模型（纯托管、Native AOT 友好）：
/// 将系统 OCR 或 PP-OCRv6 返回的归一化文字块按阅读顺序聚类，并按 CJK/ASCII 相对字宽估算字符水平位置，
/// 即使引擎只返回整行框，也支持准确的行内局部划选、正反向跨行拖拽、双击选块与全选。
/// </summary>
public sealed class OcrTextSelection
{
    public const double DefaultHitToleranceX = 0.004;
    public const double DefaultHitToleranceY = 0.004;
    private const double MinValidExtent = 1e-6;

    public static OcrTextSelection Empty { get; } = new([]);

    private readonly record struct CharSpan(int Start, int End, double Left, double Right);

    private sealed class BlockEntry
    {
        public required OcrTextBlockLayout Layout { get; init; }
        public required double[] CharEdges { get; init; }
        public required CharSpan[] Spans { get; init; }
    }

    private sealed class VisualRow
    {
        public required int RowIndex { get; init; }
        public required BlockEntry[] Blocks { get; init; }
        public required double Top { get; init; }
        public required double Bottom { get; init; }
        public double MidY => (Top + Bottom) * 0.5;
    }

    private readonly BlockEntry[] _entries;
    private readonly VisualRow[] _rows;
    private readonly OcrTextBlockLayout[] _layouts;

    public OcrTextSelection(IReadOnlyList<StructuredOcrBlock>? blocks)
    {
        if (blocks is null || blocks.Count == 0)
        {
            _entries = [];
            _rows = [];
            _layouts = [];
            FullText = string.Empty;
            return;
        }

        var normalized = NormalizeBlocks(blocks);
        if (normalized.Count == 0)
        {
            _entries = [];
            _rows = [];
            _layouts = [];
            FullText = string.Empty;
            return;
        }

        var clusteredRows = ClusterReadingRows(normalized);
        var entries = new List<BlockEntry>(normalized.Count);
        var layouts = new List<OcrTextBlockLayout>(normalized.Count);
        var rows = new VisualRow[clusteredRows.Count];

        for (var rowIdx = 0; rowIdx < clusteredRows.Count; rowIdx++)
        {
            var rawRow = clusteredRows[rowIdx];
            var rowEntries = new BlockEntry[rawRow.Count];
            var rowTop = double.MaxValue;
            var rowBottom = double.MinValue;

            for (var colIdx = 0; colIdx < rawRow.Count; colIdx++)
            {
                var block = rawRow[colIdx];
                var bounds = new OcrHighlightRect(block.X, block.Y, block.Width, block.Height);
                var layout = new OcrTextBlockLayout(entries.Count, rowIdx, colIdx, block.Text, bounds);
                var (edges, spans) = BuildCharacterMap(block.Text, bounds.X, bounds.Right);
                var entry = new BlockEntry
                {
                    Layout = layout,
                    CharEdges = edges,
                    Spans = spans,
                };
                entries.Add(entry);
                layouts.Add(layout);
                rowEntries[colIdx] = entry;
                if (bounds.Y < rowTop) rowTop = bounds.Y;
                if (bounds.Bottom > rowBottom) rowBottom = bounds.Bottom;
            }

            rows[rowIdx] = new VisualRow
            {
                RowIndex = rowIdx,
                Blocks = rowEntries,
                Top = rowTop,
                Bottom = rowBottom,
            };
        }

        _entries = [.. entries];
        _layouts = [.. layouts];
        _rows = rows;
        FullText = SelectAll().Text;
    }

    public IReadOnlyList<OcrTextBlockLayout> Blocks => _layouts;
    public int RowCount => _rows.Length;
    public bool IsEmpty => _entries.Length == 0;
    public string FullText { get; }

    /// <summary>
    /// 命中测试：判断指针是否落在文字块上（允许指定水平/垂直容差），用于切换 I-Beam 光标与悬停高亮。
    /// </summary>
    public OcrHitResult? HitTest(
        double normX,
        double normY,
        double toleranceX = DefaultHitToleranceX,
        double toleranceY = DefaultHitToleranceY)
    {
        if (_entries.Length == 0 || !double.IsFinite(normX) || !double.IsFinite(normY))
            return null;

        var tolX = double.IsFinite(toleranceX) ? Math.Max(0, toleranceX) : DefaultHitToleranceX;
        var tolY = double.IsFinite(toleranceY) ? Math.Max(0, toleranceY) : DefaultHitToleranceY;

        BlockEntry? best = null;
        var bestDirect = false;
        var bestDistSq = double.PositiveInfinity;
        var bestCenterDistSq = double.PositiveInfinity;

        for (var i = 0; i < _entries.Length; i++)
        {
            var entry = _entries[i];
            var b = entry.Layout.Bounds;
            var direct = normX >= b.X && normX <= b.Right && normY >= b.Y && normY <= b.Bottom;
            if (!direct)
            {
                if (normX < b.X - tolX || normX > b.Right + tolX || normY < b.Y - tolY || normY > b.Bottom + tolY)
                    continue;
            }

            var dx = normX < b.X ? b.X - normX : (normX > b.Right ? normX - b.Right : 0);
            var dy = normY < b.Y ? b.Y - normY : (normY > b.Bottom ? normY - b.Bottom : 0);
            var distSq = dx * dx + dy * dy;
            var cdx = normX - b.MidX;
            var cdy = normY - b.MidY;
            var centerDistSq = cdx * cdx + cdy * cdy;

            var better = best is null
                || (direct && !bestDirect)
                || (direct == bestDirect && (distSq < bestDistSq - 1e-12
                    || (Math.Abs(distSq - bestDistSq) <= 1e-12 && centerDistSq < bestCenterDistSq)));

            if (better)
            {
                best = entry;
                bestDirect = direct;
                bestDistSq = distSq;
                bestCenterDistSq = centerDistSq;
            }
        }

        if (best is null)
            return null;

        var charIndex = CharIndexAtX(best, normX);
        return new OcrHitResult(best.Layout.Index, charIndex, bestDirect, best.Layout.Bounds);
    }

    /// <summary>
    /// 按拖拽起止归一化坐标计算连续选区（支持正向与反向跨词、跨行选择，坐标越界自动钳制到 0..1）。
    /// </summary>
    public OcrSelectionResult SelectRange(OcrNormalizedPoint anchor, OcrNormalizedPoint active)
    {
        if (_entries.Length == 0
            || !double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y)
            || !double.IsFinite(active.X) || !double.IsFinite(active.Y))
        {
            return OcrSelectionResult.Empty;
        }

        var startCursor = ResolveDragCursor(
            Math.Clamp(anchor.X, 0.0, 1.0),
            Math.Clamp(anchor.Y, 0.0, 1.0));
        var endCursor = ResolveDragCursor(
            Math.Clamp(active.X, 0.0, 1.0),
            Math.Clamp(active.Y, 0.0, 1.0));
        return SelectCursorRange(startCursor, endCursor);
    }

    /// <summary>按阅读顺序起止光标构造选区（自动规范正反向顺序）。</summary>
    public OcrSelectionResult SelectCursorRange(OcrTextCursor anchor, OcrTextCursor active)
    {
        if (_entries.Length == 0)
            return OcrSelectionResult.Empty;

        var a = ClampCursor(anchor);
        var b = ClampCursor(active);
        if (a == b)
            return OcrSelectionResult.Empty;

        var start = a < b ? a : b;
        var end = a < b ? b : a;
        return BuildSelection(start, end);
    }

    /// <summary>双击命中位置选中整个词/行块。</summary>
    public OcrSelectionResult SelectBlockAt(
        double normX,
        double normY,
        double toleranceX = DefaultHitToleranceX,
        double toleranceY = DefaultHitToleranceY)
    {
        var hit = HitTest(normX, normY, toleranceX, toleranceY);
        return hit is { } matched ? SelectBlock(matched.BlockIndex) : OcrSelectionResult.Empty;
    }

    /// <summary>选中指定索引的完整文字块。</summary>
    public OcrSelectionResult SelectBlock(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= _entries.Length)
            return OcrSelectionResult.Empty;

        var entry = _entries[blockIndex];
        return BuildSelection(
            new OcrTextCursor(blockIndex, 0),
            new OcrTextCursor(blockIndex, entry.Layout.Text.Length));
    }

    /// <summary>全选所有识别出的文字。</summary>
    public OcrSelectionResult SelectAll()
    {
        if (_entries.Length == 0)
            return OcrSelectionResult.Empty;

        var lastIndex = _entries.Length - 1;
        return BuildSelection(
            new OcrTextCursor(0, 0),
            new OcrTextCursor(lastIndex, _entries[lastIndex].Layout.Text.Length));
    }

    /// <summary>返回指定文字块中某字符边界的估算归一化 X 坐标（用于界面绘制与单测验证）。</summary>
    public double GetCharLeft(int blockIndex, int charIndex)
    {
        if (blockIndex < 0 || blockIndex >= _entries.Length)
            return 0;
        var entry = _entries[blockIndex];
        var clamped = Math.Clamp(charIndex, 0, entry.Layout.Text.Length);
        return entry.CharEdges[clamped];
    }

    /// <summary>
    /// 估算单个 Unicode 标量的相对排版宽度权重（以 CJK 全角为 1.0），
    /// 使整行框（如 PP-OCRv6）在中英混排时也能准确按视觉比例切分字符区间。
    /// </summary>
    public static double EstimateCharacterWeight(Rune rune)
    {
        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format or UnicodeCategory.Control)
            return 0.0;

        var cp = rune.Value;
        if (IsFullWidthOrEmoji(cp))
            return 1.0;

        if (cp <= 0x7F)
        {
            return (char)cp switch
            {
                'i' or 'l' or 'I' or '1' or '|' or '!' or '.' or ',' or ':' or ';' or '\'' or '`' => 0.30,
                't' or 'f' or 'r' or 'j' or '(' or ')' or '[' or ']' or '{' or '}' or '/' or '\\' or '-' or ' ' => 0.38,
                'm' or 'w' or 'M' or 'W' or '@' or '%' or '#' or '&' => 0.72,
                >= 'A' and <= 'Z' => 0.60,
                _ => 0.52,
            };
        }

        return 0.56;
    }

    /// <summary>
    /// 计算 OCR 快捷胶囊的摆放位置（DIP）：优先选区下方或上方（避开工具栏且不遮挡原图文字），
    /// 全屏或极端空间下自动紧贴工具栏上方/下方。
    /// </summary>
    public static CaptureToolbarRect PlaceQuickCapsule(
        CaptureToolbarRect selection,
        double previewPadding,
        CaptureToolbarRect? toolbarBounds,
        double capsuleWidth,
        double capsuleHeight,
        double canvasWidth,
        double canvasHeight)
    {
        const double margin = 12;
        const double selectionGap = 10;
        const double toolbarGap = 8;

        var width = Math.Max(1, Math.Min(capsuleWidth, Math.Max(1, canvasWidth - margin * 2)));
        var height = Math.Max(1, Math.Min(capsuleHeight, Math.Max(1, canvasHeight - margin * 2)));
        var minX = margin;
        var maxX = Math.Max(minX, canvasWidth - margin - width);
        var minY = margin;
        var maxY = Math.Max(minY, canvasHeight - margin - height);
        var x = Math.Clamp(selection.CenterX - width / 2, minX, maxX);

        bool Fits(CaptureToolbarRect r) =>
            r.Top >= margin && r.Bottom <= canvasHeight - margin
            && r.Left >= margin && r.Right <= canvasWidth - margin;

        bool ClearOfToolbar(CaptureToolbarRect r)
        {
            if (toolbarBounds is not { Width: > 0, Height: > 0 } tb)
                return true;
            var padded = new CaptureToolbarRect(r.Left - 4, r.Top - 4, r.Width + 8, r.Height + 8);
            return !padded.Intersects(tb);
        }

        var outerTop = selection.Top - Math.Max(0, previewPadding);
        var outerBottom = selection.Bottom + Math.Max(0, previewPadding);

        // 1. 选区外部下方（不撞工具栏时）
        var belowSelection = new CaptureToolbarRect(x, outerBottom + selectionGap, width, height);
        if (Fits(belowSelection) && ClearOfToolbar(belowSelection))
            return belowSelection;

        // 2. 选区外部上方（工具栏在下方时，最清晰且完全不遮文字）
        var aboveSelection = new CaptureToolbarRect(x, outerTop - selectionGap - height, width, height);
        if (Fits(aboveSelection) && ClearOfToolbar(aboveSelection))
            return aboveSelection;

        // 3. 紧贴工具栏上方 / 下方（适配全屏或高选区时工具栏内嵌底部的情况）
        if (toolbarBounds is { Width: > 0, Height: > 0 } toolbar)
        {
            var toolbarX = Math.Clamp(toolbar.CenterX - width / 2, minX, maxX);
            var aboveToolbar = new CaptureToolbarRect(toolbarX, toolbar.Top - toolbarGap - height, width, height);
            if (Fits(aboveToolbar))
                return aboveToolbar;

            var belowToolbar = new CaptureToolbarRect(toolbarX, toolbar.Bottom + toolbarGap, width, height);
            if (Fits(belowToolbar))
                return belowToolbar;
        }

        // 4. 兜底：贴选区顶部内侧
        var fallbackY = Math.Clamp(selection.Top + 10, minY, maxY);
        return new CaptureToolbarRect(x, fallbackY, width, height);
    }

    private OcrTextCursor ResolveDragCursor(double x, double y)
    {
        if (y < _rows[0].Top)
            return new OcrTextCursor(0, 0);

        var lastRow = _rows[^1];
        if (y > lastRow.Bottom)
        {
            var lastEntry = _entries[^1];
            return new OcrTextCursor(lastEntry.Layout.Index, lastEntry.Layout.Text.Length);
        }

        var targetRow = FindRowForY(y);
        return ResolveCursorInRow(targetRow, x);
    }

    private VisualRow FindRowForY(double y)
    {
        VisualRow? containing = null;
        var bestContainingMidDist = double.PositiveInfinity;
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            if (y >= row.Top && y <= row.Bottom)
            {
                var dist = Math.Abs(y - row.MidY);
                if (dist < bestContainingMidDist)
                {
                    bestContainingMidDist = dist;
                    containing = row;
                }
            }
        }
        if (containing is not null)
            return containing;

        // 位于两行之间的空白带：取垂直边界更近的一行
        var bestRow = _rows[0];
        var bestGap = double.PositiveInfinity;
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var gap = y < row.Top ? row.Top - y : (y > row.Bottom ? y - row.Bottom : 0);
            if (gap < bestGap)
            {
                bestGap = gap;
                bestRow = row;
            }
        }
        return bestRow;
    }

    private static OcrTextCursor ResolveCursorInRow(VisualRow row, double x)
    {
        var blocks = row.Blocks;
        if (x <= blocks[0].Layout.Bounds.X)
            return new OcrTextCursor(blocks[0].Layout.Index, 0);

        var last = blocks[^1];
        if (x >= last.Layout.Bounds.Right)
            return new OcrTextCursor(last.Layout.Index, last.Layout.Text.Length);

        BlockEntry? bestContained = null;
        var bestCenterDist = double.PositiveInfinity;
        for (var i = 0; i < blocks.Length; i++)
        {
            var entry = blocks[i];
            var bounds = entry.Layout.Bounds;
            if (x >= bounds.X && x <= bounds.Right)
            {
                var dist = Math.Abs(x - bounds.MidX);
                if (dist < bestCenterDist)
                {
                    bestCenterDist = dist;
                    bestContained = entry;
                }
            }
        }
        if (bestContained is not null)
            return new OcrTextCursor(bestContained.Layout.Index, CharIndexAtX(bestContained, x));

        // 落在同行两个文字块之间的水平空白里：按中点归到左块尾或右块头
        for (var i = 0; i < blocks.Length - 1; i++)
        {
            var leftBlock = blocks[i];
            var rightBlock = blocks[i + 1];
            if (x >= leftBlock.Layout.Bounds.Right && x <= rightBlock.Layout.Bounds.X)
            {
                var mid = (leftBlock.Layout.Bounds.Right + rightBlock.Layout.Bounds.X) * 0.5;
                return x < mid
                    ? new OcrTextCursor(leftBlock.Layout.Index, leftBlock.Layout.Text.Length)
                    : new OcrTextCursor(rightBlock.Layout.Index, 0);
            }
        }

        return new OcrTextCursor(last.Layout.Index, last.Layout.Text.Length);
    }

    private static int CharIndexAtX(BlockEntry entry, double x)
    {
        var bounds = entry.Layout.Bounds;
        if (x <= bounds.X)
            return 0;
        if (x >= bounds.Right)
            return entry.Layout.Text.Length;

        var spans = entry.Spans;
        for (var i = 0; i < spans.Length; i++)
        {
            var span = spans[i];
            var mid = (span.Left + span.Right) * 0.5;
            if (x < mid)
                return span.Start;
        }
        return entry.Layout.Text.Length;
    }

    private OcrTextCursor ClampCursor(OcrTextCursor cursor)
    {
        var blockIndex = Math.Clamp(cursor.BlockIndex, 0, _entries.Length - 1);
        var entry = _entries[blockIndex];
        var len = entry.Layout.Text.Length;
        var charIndex = Math.Clamp(cursor.CharIndex, 0, len);
        // 避免落在代理对中间
        if (charIndex > 0 && charIndex < len && char.IsLowSurrogate(entry.Layout.Text[charIndex]))
            charIndex--;
        return new OcrTextCursor(blockIndex, charIndex);
    }

    private OcrSelectionResult BuildSelection(OcrTextCursor start, OcrTextCursor end)
    {
        var text = new StringBuilder();
        var highlights = new List<OcrHighlightRect>(end.BlockIndex - start.BlockIndex + 1);
        BlockEntry? previousBlock = null;
        string? previousSegment = null;

        for (var i = start.BlockIndex; i <= end.BlockIndex; i++)
        {
            var entry = _entries[i];
            var blockText = entry.Layout.Text;
            var c0 = i == start.BlockIndex ? start.CharIndex : 0;
            var c1 = i == end.BlockIndex ? end.CharIndex : blockText.Length;
            c0 = Math.Clamp(c0, 0, blockText.Length);
            c1 = Math.Clamp(c1, c0, blockText.Length);
            if (c1 <= c0)
                continue;

            var segment = blockText[c0..c1];
            if (previousBlock is not null && previousSegment is not null)
            {
                if (entry.Layout.RowIndex != previousBlock.Layout.RowIndex)
                {
                    text.Append('\n');
                }
                else if (ShouldInsertInlineSpace(previousBlock, previousSegment, entry, segment))
                {
                    text.Append(' ');
                }
            }

            text.Append(segment);
            var hx0 = entry.CharEdges[c0];
            var hx1 = entry.CharEdges[c1];
            var rect = c0 == 0 && c1 == blockText.Length
                ? entry.Layout.Bounds
                : new OcrHighlightRect(hx0, entry.Layout.Bounds.Y, Math.Max(0, hx1 - hx0), entry.Layout.Bounds.Height);
            if (rect.Width > 0 && rect.Height > 0)
            {
                highlights.Add(rect);
            }

            previousBlock = entry;
            previousSegment = segment;
        }

        if (text.Length == 0 || highlights.Count == 0)
            return OcrSelectionResult.Empty;

        return new OcrSelectionResult(text.ToString(), highlights, start, end);
    }

    private static bool ShouldInsertInlineSpace(
        BlockEntry prevBlock,
        string prevSegment,
        BlockEntry currBlock,
        string currSegment)
    {
        if (prevSegment.Length == 0 || currSegment.Length == 0)
            return false;
        if (char.IsWhiteSpace(prevSegment[^1]) || char.IsWhiteSpace(currSegment[0]))
            return false;

        var lastOk = Rune.DecodeLastFromUtf16(prevSegment, out var lastRune, out _) == OperationStatus.Done;
        var firstOk = Rune.DecodeFromUtf16(currSegment, out var firstRune, out _) == OperationStatus.Done;
        if (lastOk && firstOk)
        {
            var lastCjk = IsCjkCharacter(lastRune.Value);
            var firstCjk = IsCjkCharacter(firstRune.Value);
            var minH = Math.Min(prevBlock.Layout.Bounds.Height, currBlock.Layout.Bounds.Height);
            var gap = currBlock.Layout.Bounds.X - prevBlock.Layout.Bounds.Right;
            if (lastCjk && firstCjk && gap <= minH * 0.5)
                return false;
            if ((lastCjk || firstCjk) && gap <= minH * 0.2)
                return false;
        }
        return true;
    }

    private static (double[] Edges, CharSpan[] Spans) BuildCharacterMap(string text, double left, double right)
    {
        var width = Math.Max(0, right - left);
        var edges = new double[text.Length + 1];
        edges[0] = left;
        edges[text.Length] = right;

        var rawSpans = new List<(int Start, int End, double Weight)>(text.Length);
        var totalWeight = 0.0;
        var index = 0;
        while (index < text.Length)
        {
            var start = index;
            if (Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var consumed) != OperationStatus.Done || consumed <= 0)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }
            var end = Math.Min(text.Length, index + consumed);
            var weight = EstimateCharacterWeight(rune);
            rawSpans.Add((start, end, weight));
            totalWeight += weight;
            index = end;
        }

        if (rawSpans.Count == 0)
            return (edges, []);

        var fallbackUniform = totalWeight <= 1e-9;
        var spanCount = rawSpans.Count;
        var spans = new CharSpan[spanCount];
        var cumulative = 0.0;

        for (var i = 0; i < spanCount; i++)
        {
            var (start, end, weight) = rawSpans[i];
            var startFrac = fallbackUniform ? (double)i / spanCount : cumulative / totalWeight;
            cumulative += weight;
            var endFrac = fallbackUniform ? (double)(i + 1) / spanCount : cumulative / totalWeight;
            var spanLeft = left + width * startFrac;
            var spanRight = i == spanCount - 1 ? right : left + width * endFrac;
            spans[i] = new CharSpan(start, end, spanLeft, spanRight);
            for (var c = start; c < end; c++)
                edges[c] = spanLeft;
        }
        edges[text.Length] = right;
        return (edges, spans);
    }

    private static List<StructuredOcrBlock> NormalizeBlocks(IReadOnlyList<StructuredOcrBlock> blocks)
    {
        var result = new List<StructuredOcrBlock>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (string.IsNullOrWhiteSpace(block.Text))
                continue;
            if (!double.IsFinite(block.X) || !double.IsFinite(block.Y)
                || !double.IsFinite(block.Width) || !double.IsFinite(block.Height))
            {
                continue;
            }
            if (block.Width <= 0 || block.Height <= 0)
                continue;

            var x0 = Math.Clamp(block.X, 0.0, 1.0);
            var y0 = Math.Clamp(block.Y, 0.0, 1.0);
            var x1 = Math.Clamp(block.X + block.Width, x0, 1.0);
            var y1 = Math.Clamp(block.Y + block.Height, y0, 1.0);
            var w = block.X >= 0.0 && block.X + block.Width <= 1.0 ? block.Width : x1 - x0;
            var h = block.Y >= 0.0 && block.Y + block.Height <= 1.0 ? block.Height : y1 - y0;
            if (w <= MinValidExtent || h <= MinValidExtent)
                continue;

            if (block.Text.IndexOfAny(['\n', '\r']) < 0)
            {
                var trimmed = block.Text.Trim();
                if (trimmed.Length > 0)
                    result.Add(new StructuredOcrBlock(trimmed, x0, y0, w, h));
                continue;
            }

            var lines = block.Text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');
            var stepH = h / Math.Max(1, lines.Length);
            if (stepH <= MinValidExtent)
                continue;

            for (var lineIdx = 0; lineIdx < lines.Length; lineIdx++)
            {
                var trimmed = lines[lineIdx].Trim();
                if (trimmed.Length == 0)
                    continue;
                result.Add(new StructuredOcrBlock(trimmed, x0, y0 + lineIdx * stepH, w, stepH));
            }
        }
        return result;
    }

    private static List<List<StructuredOcrBlock>> ClusterReadingRows(List<StructuredOcrBlock> blocks)
    {
        blocks.Sort(static (lhs, rhs) =>
        {
            var midCmp = lhs.MidY.CompareTo(rhs.MidY);
            return midCmp != 0 ? midCmp : lhs.X.CompareTo(rhs.X);
        });

        var rows = new List<List<StructuredOcrBlock>>();
        var currentRow = new List<StructuredOcrBlock> { blocks[0] };
        var rowMidYSum = blocks[0].MidY;
        var rowTop = blocks[0].MinY;
        var rowBottom = blocks[0].MaxY;
        var rowMinHeight = blocks[0].Height;

        for (var i = 1; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var rowMidY = rowMidYSum / currentRow.Count;
            var minHeight = Math.Min(rowMinHeight, block.Height);
            var threshold = Math.Max(0.006, 0.50 * minHeight);
            var overlap = Math.Min(rowBottom, block.MaxY) - Math.Max(rowTop, block.MinY);
            var hasStrongOverlap = minHeight > 0 && overlap >= 0.50 * minHeight;

            if (Math.Abs(block.MidY - rowMidY) <= threshold || hasStrongOverlap)
            {
                currentRow.Add(block);
                rowMidYSum += block.MidY;
                rowTop = Math.Min(rowTop, block.MinY);
                rowBottom = Math.Max(rowBottom, block.MaxY);
                rowMinHeight = minHeight;
            }
            else
            {
                SortRowLeftToRight(currentRow);
                rows.Add(currentRow);
                currentRow = [block];
                rowMidYSum = block.MidY;
                rowTop = block.MinY;
                rowBottom = block.MaxY;
                rowMinHeight = block.Height;
            }
        }

        SortRowLeftToRight(currentRow);
        rows.Add(currentRow);
        return rows;
    }

    private static void SortRowLeftToRight(List<StructuredOcrBlock> row)
    {
        row.Sort(static (lhs, rhs) =>
        {
            var xCmp = lhs.X.CompareTo(rhs.X);
            return xCmp != 0 ? xCmp : lhs.Y.CompareTo(rhs.Y);
        });
    }

    private static bool IsCjkCharacter(int cp) =>
        (cp >= 0x4E00 && cp <= 0x9FFF)
        || (cp >= 0x3400 && cp <= 0x4DBF)
        || (cp >= 0x3000 && cp <= 0x303F)
        || (cp >= 0x3040 && cp <= 0x30FF)
        || (cp >= 0x3100 && cp <= 0x312F)
        || (cp >= 0xAC00 && cp <= 0xD7AF)
        || (cp >= 0xF900 && cp <= 0xFAFF)
        || (cp >= 0xFF01 && cp <= 0xFF60)
        || (cp >= 0xFFE0 && cp <= 0xFFE6)
        || (cp >= 0x20000 && cp <= 0x2FA1F);

    private static bool IsFullWidthOrEmoji(int cp) =>
        IsCjkCharacter(cp)
        || (cp >= 0x1100 && cp <= 0x11FF)
        || (cp >= 0x2600 && cp <= 0x27BF)
        || (cp >= 0x1F300 && cp <= 0x1FAFF);
}
