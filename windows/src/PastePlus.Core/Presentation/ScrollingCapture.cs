using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace PastePlus.Core.Presentation;

// 长截图拼接，与 mac 的 ScrollingCaptureModels、ScrollingCaptureAligner、ScrollingCaptureAccumulator 逐步对应：
// 只用整数运算，常量相同，同一组画面两端结果相同（两边的测试里有同一张对照表）。改一边必须同时改另一边。
// 像素是 BGRA、自上而下、紧凑排列。

/// <summary>参数与 mac ScrollingCapturePolicy 相同。</summary>
public static class ScrollingCapturePolicy
{
    public const int TargetFps = 30;
    public const int MaxStrips = 512;
    public const int MaxOutputHeight = 16_384;
    /// <summary>新内容至少占一屏的百分之几才拼。</summary>
    public const int MinNovelPercent = 1;
    /// <summary>两帧之间最多移动一屏的百分之几。</summary>
    public const int MaxNovelPercent = 84;

    // 以下为亮度差（0…255）和行数，见 ScrollingOverlap。
    /// <summary>每行缩成多少格亮度。</summary>
    public const int FeatureCellCount = 192;
    /// <summary>内容移动后，相差不超过这个值算相同。</summary>
    internal const int CellTolerance = 6;
    /// <summary>同一位置相差不超过这个值算没动。</summary>
    internal const int StillTolerance = 3;
    /// <summary>半透明顶栏、底栏在同一位置允许的差别。</summary>
    internal const int GlassTolerance = 48;
    internal const int DetailThreshold = 5;
    internal const int DetailReach = 4;
    /// <summary>逐行核对的位移个数。</summary>
    internal const int CandidateCount = 32;
    internal const int SearchRowCap = 1_500;
    /// <summary>离对不上的行这么近的行不算对上。</summary>
    internal const int MismatchReach = 8;

    public static int MinimumNovelRows(int viewHeight) => Math.Max(2, (viewHeight * MinNovelPercent + 99) / 100);

    public static int MaximumShift(int viewHeight) => viewHeight * MaxNovelPercent / 100;
}

/// <summary>
/// 一块 BGRA 像素（自上而下，紧凑）。放在托管堆外面，<see cref="Dispose"/> 时立刻还给系统：
/// 托管大数组要等下一次完整回收才放，拼长图时条带和成品会同时占着两份内存。
/// </summary>
internal sealed unsafe class ScrollingPixels : IDisposable
{
    private byte* _pixels;

    public ScrollingPixels(ReadOnlySpan<byte> bgra, int width, int height)
    {
        Width = width;
        Height = height;
        var source = bgra[..checked(width * height * 4)];
        _pixels = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, source.Length));
        source.CopyTo(new Span<byte>(_pixels, source.Length));
    }

    /// <summary>会话没有正常收尾时兜底。</summary>
    ~ScrollingPixels() => Free();

    public int Width { get; }
    public int Height { get; }

    /// <summary>只在持有这块像素期间使用，用完要 <see cref="GC.KeepAlive"/>。</summary>
    public ReadOnlySpan<byte> Bgra
    {
        get
        {
            ObjectDisposedException.ThrowIf(_pixels is null, this);
            return new(_pixels, Width * Height * 4);
        }
    }

    /// <summary>最上面的几行，另存一份。</summary>
    public ScrollingPixels Top(int rows)
    {
        var top = new ScrollingPixels(Bgra, Width, rows);
        GC.KeepAlive(this);
        return top;
    }

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    private void Free()
    {
        NativeMemory.Free(_pixels);
        _pixels = null;
    }
}

/// <summary>一帧缩成每行最多 192 格亮度，行数不变（mac ScrollingCaptureFrameFeatures）。</summary>
public sealed class ScrollingFrameFeatures
{
    internal readonly byte[] Cells;
    /// <summary>每格在上下相邻行里的范围，再放宽允许的误差。</summary>
    internal readonly byte[] Low;
    internal readonly byte[] High;
    /// <summary>和上下四行之外不一样的格子为 255，说明它能反映位置。</summary>
    internal readonly byte[] Detail;
    /// <summary>每行格数，补齐到 16 的倍数。</summary>
    internal readonly int Stride;
    private readonly int _count;

    public ScrollingFrameFeatures(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) throw new ArgumentException("画面大小不对");
        SourceWidth = width;
        Height = height;
        _count = Math.Min(width, ScrollingCapturePolicy.FeatureCellCount);
        Stride = (_count + 15) / 16 * 16;
        Cells = new byte[Stride * height];
        Low = new byte[Stride * height];
        High = new byte[Stride * height];
        Detail = new byte[Stride * height];
        Reduce(bgra);
        SummarizeNeighbours();
    }

    public int SourceWidth { get; }
    public int Height { get; }

    private void Reduce(ReadOnlySpan<byte> bgra)
    {
        // 1、2 或 4 个取样点，正好用移位求平均。
        var span = SourceWidth / _count;
        var samples = span >= 4 ? 4 : span >= 2 ? 2 : 1;
        var shift = samples == 4 ? 10 : samples == 2 ? 9 : 8;
        var offsets = new int[_count * samples];
        for (var cell = 0; cell < _count; cell++)
        {
            var start = cell * SourceWidth / _count;
            var end = (cell + 1) * SourceWidth / _count;
            for (var sample = 0; sample < samples; sample++) offsets[cell * samples + sample] = start + sample * (end - start) / samples;
        }
        for (var y = 0; y < Height; y++)
        {
            var row = MemoryMarshal.Cast<byte, uint>(bgra.Slice(y * SourceWidth * 4, SourceWidth * 4));
            var target = Cells.AsSpan(y * Stride, _count);
            var position = 0;
            for (var cell = 0; cell < target.Length; cell++)
            {
                uint blueAndRed = 0, green = 0;
                for (var sample = 0; sample < samples; sample++)
                {
                    var pixel = row[offsets[position++]];
                    blueAndRed += pixel & 0x00FF_00FF;
                    green += (pixel >> 8) & 0xFF;
                }
                target[cell] = (byte)(((blueAndRed & 0xFFFF) * 29 + green * 150 + (blueAndRed >> 16) * 77) >> shift);
            }
        }
    }

    private void SummarizeNeighbours()
    {
        var tolerance = Vector128.Create((byte)ScrollingCapturePolicy.CellTolerance);
        var ceiling = Vector128.Create((byte)(255 - ScrollingCapturePolicy.CellTolerance));
        var threshold = Vector128.Create((byte)ScrollingCapturePolicy.DetailThreshold);
        const int reach = ScrollingCapturePolicy.DetailReach;
        ref var cells = ref MemoryMarshal.GetArrayDataReference(Cells);
        for (var y = 0; y < Height; y++)
        {
            var row = y * Stride;
            var above = Math.Max(0, y - 1) * Stride;
            var below = Math.Min(Height - 1, y + 1) * Stride;
            var farAbove = Math.Max(0, y - reach) * Stride;
            var farBelow = Math.Min(Height - 1, y + reach) * Stride;
            for (var x = 0; x < Stride; x += 16)
            {
                var v = cells.Load(row + x);
                var a = cells.Load(above + x);
                var b = cells.Load(below + x);
                var low = Vector128.Min(Vector128.Min(v, a), b);
                var high = Vector128.Max(Vector128.Max(v, a), b);
                (Vector128.Max(low, tolerance) - tolerance).CopyTo(Low, row + x);
                (Vector128.Min(high, ceiling) + tolerance).CopyTo(High, row + x);
                var far = Vector128.Max(v.Distance(cells.Load(farAbove + x)), v.Distance(cells.Load(farBelow + x)));
                Vector128.GreaterThan(far, threshold).CopyTo(Detail, row + x);
            }
        }
    }
}

internal static class ScrollingVectors
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<byte> Load(this ref byte source, int offset) => Vector128.LoadUnsafe(ref source, (nuint)offset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<byte> Distance(this Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a, b) - Vector128.Min(a, b);

    /// <summary>相邻两格相加，得到 8 个 16 位数。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<ushort> PairSums(this Vector128<byte> value)
    {
        var pairs = value.AsUInt16();
        return (pairs & Vector128.Create((ushort)0xFF)) + (pairs >>> 8);
    }
}

/// <summary>16 个 16 位计数器，对应每行的 16 块。</summary>
internal readonly struct ScrollingCounts(Vector128<ushort> lower, Vector128<ushort> upper)
{
    private readonly Vector128<ushort> _lower = lower;
    private readonly Vector128<ushort> _upper = upper;

    /// <summary>每块 0 或 255 展开成 0 或 65535。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ScrollingCounts Widen(Vector128<byte> mask)
    {
        var (lower, upper) = Vector128.Widen(mask.AsSByte());
        return new(lower.AsUInt16(), upper.AsUInt16());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ScrollingCounts Create(ushort value) => new(Vector128.Create(value), Vector128.Create(value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ScrollingCounts operator +(ScrollingCounts a, ScrollingCounts b) => new(a._lower + b._lower, a._upper + b._upper);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ScrollingCounts operator &(ScrollingCounts a, ScrollingCounts b) => new(a._lower & b._lower, a._upper & b._upper);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ScrollingCounts operator |(ScrollingCounts a, ScrollingCounts b) => new(a._lower | b._lower, a._upper | b._upper);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ScrollingCounts operator ~(ScrollingCounts a) => new(~a._lower, ~a._upper);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ScrollingCounts IsAbove(ScrollingCounts other) =>
        new(Vector128.GreaterThan(_lower, other._lower), Vector128.GreaterThan(_upper, other._upper));

    internal int Sum => Vector128.Sum(_lower) + Vector128.Sum(_upper);

    internal int this[int block] => block < 8 ? _lower[block] : _upper[block - 8];
}

/// <summary>画面上下两端没有跟着滚动的行数。</summary>
public readonly record struct ScrollingBars(int Top, int Bottom);

public enum ScrollingAlignmentKind { Identical, Contained, ExtendDown, ExtendUp, Unmatched }

public readonly record struct ScrollingAlignment(ScrollingAlignmentKind Kind, int NovelRows = 0)
{
    public static readonly ScrollingAlignment Identical = new(ScrollingAlignmentKind.Identical);
    public static readonly ScrollingAlignment Contained = new(ScrollingAlignmentKind.Contained);
    public static readonly ScrollingAlignment Unmatched = new(ScrollingAlignmentKind.Unmatched);
    public static ScrollingAlignment Down(int rows) => new(ScrollingAlignmentKind.ExtendDown, rows);
    public static ScrollingAlignment Up(int rows) => new(ScrollingAlignmentKind.ExtendUp, rows);
}

/// <summary>后一帧相对前一帧的位置（mac ScrollingCaptureMatch）。</summary>
/// <param name="Shift">内容往上移了多少行，向下滚动时为正；没有可信结果时为 null。</param>
/// <param name="FooterRows">前一帧底部没有跟着内容移动的行数。</param>
/// <param name="Bars">两帧里都没动、并且有内容的顶栏和底栏。</param>
public readonly record struct ScrollingMatch(int? Shift, int FooterRows = 0, ScrollingBars Bars = default, bool IsIdentical = false)
{
    internal static readonly ScrollingMatch Unmatched = new(null);

    public ScrollingAlignment Alignment(int viewHeight)
    {
        if (Shift is not { } shift) return ScrollingAlignment.Unmatched;
        if (IsIdentical) return ScrollingAlignment.Identical;
        var minimum = ScrollingCapturePolicy.MinimumNovelRows(viewHeight);
        if (shift >= minimum) return ScrollingAlignment.Down(shift);
        if (shift <= -minimum) return ScrollingAlignment.Up(-shift);
        return ScrollingAlignment.Contained;
    }
}

/// <summary>
/// 两帧之间的上下位移（mac ScrollingCaptureAligner）。判断顺序：
/// 1. 每行缩成最多 192 格亮度；
/// 2. 去掉没有跟着滚动的列（侧栏）和滚动条滑块所在的窄列；
/// 3. 用抽样行给每个可能的位移打分，取最好的若干个；
/// 4. 逐行核对这些位移：重叠区里有内容的行要对得上，并且明显好过其它位移，否则算没对上。
/// </summary>
public static class ScrollingOverlap
{
    /// <param name="knownBars">上次滚动时的固定栏。有了它才能分清“页面停着、中间在放视频”和“只剩固定栏没变”。</param>
    public static ScrollingMatch Align(ScrollingFrameFeatures previous, ScrollingFrameFeatures next, ScrollingBars? knownBars = null)
    {
        if (previous.SourceWidth != next.SourceWidth || previous.Height != next.Height || next.Height < 16) return ScrollingMatch.Unmatched;
        using var comparison = new ScrollingComparison(previous, next);
        return comparison.Resolve(knownBars);
    }
}

/// <summary>比较一对画面时的中间数据（mac Comparison）。</summary>
internal sealed class ScrollingComparison : IDisposable
{
    private const int BlockCount = 16;

    /// <summary>逐行核对过的一个位移。</summary>
    private sealed class Candidate(int shift, int slot, ushort blocks)
    {
        internal readonly int Shift = shift;
        /// <summary>核对结果存在公用表的第几段。</summary>
        internal readonly int Slot = slot;
        /// <summary>按这个位移移动的块（每块一位）；其余的块属于自己单独移动的侧栏。</summary>
        internal readonly ushort Blocks = blocks;
        /// <summary>有内容并且对得上的行数。</summary>
        internal int Matching;
        /// <summary>第一行和最后一行对得上的位置，按下方那一帧的行号。</summary>
        internal int FirstMatch;
        internal int LastMatch;
        /// <summary>切掉变化顶栏、底栏后保留下来的正文行区间，按下方那一帧的行号。</summary>
        internal int SegmentStart;
        internal int SegmentEnd;
        internal ScrollingCounts Agreeing;
        /// <summary>零散对不上的行数（文字，不是整块图片）。</summary>
        internal ScrollingCounts Scattered;
        /// <summary>这些行散布在几个“八分之一屏”里。</summary>
        internal ScrollingCounts Places;
        /// <summary>散布到这么多处就算整块都不对。</summary>
        internal int Widespread = 5;
        /// <summary>对不上的行数，连续很长的只计到上限。</summary>
        internal ScrollingCounts Disagreeing;
        /// <summary>两端当作变了样的顶栏、底栏切掉的部分里，对不上最多的一块有几行。</summary>
        internal int ExcludedRows;
        /// <summary>切掉的两端里实际存在不一致的原始行数（不受 blockCap 封顶）。</summary>
        internal int ExcludedSpan;
        /// <summary>切掉的部分横贯画面，像一条栏。只有个别块对不上的，多半是内容本来就不同。</summary>
        internal bool IsExcludedWide;
        internal bool IsTrusted;

        internal bool Has(int block) => (Blocks >> block & 1) != 0;

        /// <summary>要么不一致的行太多，要么从上到下到处都有一点（每行都差一两个数字）。光标、按钮只会集中在一两处。</summary>
        internal bool Disagrees(int block) =>
            Scattered[block] >= 4 && (Places[block] >= Widespread || Scattered[block] * 2 > Agreeing[block]);

        internal static int Total(ScrollingCounts counts, ushort blocks)
        {
            var total = 0;
            for (var block = 0; block < BlockCount; block++) if ((blocks >> block & 1) != 0) total += counts[block];
            return total;
        }
    }

    private readonly ScrollingFrameFeatures _previous;
    private readonly ScrollingFrameFeatures _next;
    private readonly int _height;
    private readonly int _stride;
    /// <summary>上下两端两帧完全相同的行数。</summary>
    private int _stillTop;
    private int _stillBottom;
    /// <summary>其中有内容的部分：固定的顶栏、底栏。</summary>
    private int _topBar;
    private int _bottomBar;
    /// <summary>有些列被当成侧栏，其实里面有几格变了。</summary>
    private bool _hasDoubtfulColumns;
    /// <summary>参与比较的列为 255。</summary>
    private readonly byte[] _columns;
    /// <summary>第 0 位：两帧同一位置没变；第 1 位：没变并且不是页面底色（悬浮按钮、半截固定栏）。</summary>
    private readonly byte[] _pinned;
    /// <summary>每行每块 255 表示对得上 / 对不上。</summary>
    private readonly Vector128<byte>[] _agreements;
    private readonly Vector128<byte>[] _disagreements;

    internal ScrollingComparison(ScrollingFrameFeatures previous, ScrollingFrameFeatures next)
    {
        _previous = previous;
        _next = next;
        _height = next.Height;
        _stride = next.Stride;
        const int slots = ScrollingCapturePolicy.CandidateCount + 1;
        _columns = new byte[_stride];
        _pinned = ArrayPool<byte>.Shared.Rent(_stride * _height);
        _agreements = ArrayPool<Vector128<byte>>.Shared.Rent(slots * _height);
        _disagreements = ArrayPool<Vector128<byte>>.Shared.Rent(slots * _height);
    }

    public void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_pinned);
        ArrayPool<Vector128<byte>>.Shared.Return(_agreements);
        ArrayPool<Vector128<byte>>.Shared.Return(_disagreements);
    }

    internal ScrollingMatch Resolve(ScrollingBars? knownBars)
    {
        MeasureStillRows();
        if (_stillTop == _height) return new(0, IsIdentical: true);
        if (BarelyMoved() is { } moved) return new(moved);
        // 只有占多数的列都没动、变化的只是一小块（光标、加载动画）时，这里就能得出“没滚动”。
        if (!SelectColumns())
        {
            // 除了固定栏什么内容都没有时，空白滚过去也是这个样子，不能当作没滚动。
            var known = knownBars ?? default;
            return StillContentRows(known.Top, _height - known.Bottom) >= EvidenceRows(0) ? new(0) : ScrollingMatch.Unmatched;
        }

        MeasureBars(RowDetail(_previous));
        MarkPinnedCells();
        var bars = new ScrollingBars(_topBar, _bottomBar);
        var match = Search();
        // 重复的表格里，大部分列看起来没动，其实是一样的字换了行。连它们一起比，往往就能分清。
        if (match.Shift is null && IncludeStillColumns()) match = Search();
        match = match with { Bars = bars };
        if (match.Shift is null)
        {
            var known = knownBars ?? default;
            var bodyStill = ContentRows(known, bars) > _height / 6;
            // 大半个画面带着正文内容原地不动，变化的那段里还有别的列也没动：页面停着，只是局部在动。
            // 或者上次滚动时会动的内容现在原地不动（中间那段在放视频）。
            var pausedWithLocalMotion = (bars.Top > _height / 3 || bars.Bottom > _height / 3 || bars.Top + bars.Bottom > _height / 2)
                && HasStillColumnsInside()
                && bodyStill;
            var pausedBeyondKnownBars = knownBars is not null && bodyStill;
            if (pausedWithLocalMotion || pausedBeyondKnownBars)
            {
                match = match with { Shift = 0 };
            }
        }
        return match;
    }

    private ScrollingMatch Search()
    {
        var previousDetail = RowDetail(_previous);
        var nextDetail = RowDetail(_next);
        var candidates = new List<Candidate> { Check(0, 0) };
        foreach (var likely in LikelyShifts(previousDetail, nextDetail)) candidates.Add(Check(likely, candidates.Count));
        for (var index = 0; index < candidates.Count; index++) candidates[index] = Judge(candidates[index], candidates);
        var best = candidates.Find(candidate => candidate.IsTrusted);
        if (best is null) return ScrollingMatch.Unmatched;
        foreach (var candidate in candidates)
        {
            if (candidate.IsTrusted && candidate.Shift != best.Shift && IsBetter(candidate, best)) best = candidate;
        }
        foreach (var rival in candidates)
        {
            // 两个位移都说得通（重复行、大片空白）：不猜。
            if (Math.Abs(rival.Shift - best.Shift) > 2 && IsPlausible(rival, best.Blocks) && !IsBetter(best, rival)) return ScrollingMatch.Unmatched;
        }
        // 渐变画面里错开一两行也算“对得上”，用全部重叠行的累计差值找到最低点。
        var start = Math.Max(best.FirstMatch, 3);
        var end = Math.Max(start, best.LastMatch - 2);
        var offset = 0;
        var lowest = Difference(best.Shift, start, end, best.Blocks, best);
        foreach (var step in (ReadOnlySpan<int>)[-1, 1, -2, 2, -3, 3])
        {
            var sum = Difference(best.Shift + step, start, end, best.Blocks, best);
            if (sum < lowest) (lowest, offset) = (sum, step);
        }
        var shift = best.Shift + offset;
        var footer = FooterRows(best);
        // 静止的底栏整段留到最后；若底部完全跟着滚动内容走（footer == 0），只承认严格静止且含内容的部分（_stillBottom），
        // 不把靠 glassTolerance 放宽凑出的浅色表格线/空白误当成固定底栏，也不丢掉微滚下的真实底栏。
        var stillBar = Math.Min(_bottomBar, _stillBottom);
        var bar = footer > 0 ? _bottomBar : (stillBar > 0 && StillContentRows(_height - stillBar, _height) > 0 ? stillBar : 0);
        if (bar > footer && _height - bar - shift > best.FirstMatch) footer = bar;
        return new(shift, footer);
    }

    /// <summary>对得上的行数至少要这么多。位移越大，重叠越少，碰巧相同的概率越高，要求也越高。</summary>
    private int EvidenceRows(int shift) => Math.Max(Math.Min(12, _height / 5), (_height * 3 + Math.Max(0, Math.Abs(shift) - _height / 4) * 20) / 100);

    // ---- 固定区域 ----

    private void MeasureStillRows()
    {
        while (_stillTop < _height && IsStill(_stillTop, ScrollingCapturePolicy.StillTolerance)) _stillTop++;
        if (_stillTop == _height) return;
        while (IsStill(_height - 1 - _stillBottom, ScrollingCapturePolicy.StillTolerance)) _stillBottom++;
    }

    /// <summary>每一格都没超出上下相邻行的范围：最多动了一行。这时大部分格子看起来没变，按列挑选会把正文误当成侧栏。</summary>
    private int? BarelyMoved()
    {
        ref var a = ref MemoryMarshal.GetArrayDataReference(_previous.Cells);
        ref var b = ref MemoryMarshal.GetArrayDataReference(_next.Cells);
        ref var aLow = ref MemoryMarshal.GetArrayDataReference(_previous.Low);
        ref var aHigh = ref MemoryMarshal.GetArrayDataReference(_previous.High);
        ref var bLow = ref MemoryMarshal.GetArrayDataReference(_next.Low);
        ref var bHigh = ref MemoryMarshal.GetArrayDataReference(_next.High);
        for (var offset = 0; offset < _stride * _height; offset += 16)
        {
            Vector128<byte> p = a.Load(offset), q = b.Load(offset);
            var outside = Vector128.GreaterThan(q, aHigh.Load(offset)) | Vector128.LessThan(q, aLow.Load(offset))
                | Vector128.GreaterThan(p, bHigh.Load(offset)) | Vector128.LessThan(p, bLow.Load(offset));
            if (outside != Vector128<byte>.Zero) return null;
        }
        // 固定栏留在原处，不能让它替正文作证；剩下的几乎是空白时，两屏相像说明不了什么。
        var start = Math.Max(1, _stillTop);
        var end = Math.Max(start, _height - 1 - Math.Max(1, _stillBottom));
        var content = 0;
        for (var y = start; y < end; y++) if (_previous.Detail.AsSpan(y * _stride, _stride).ContainsAnyExcept((byte)0)) content++;
        if (content < EvidenceRows(0)) return null;
        // 完全没变的列是侧栏或空白，只看变了的列。
        var tolerance = Vector128.Create((byte)ScrollingCapturePolicy.StillTolerance);
        for (var x = 0; x < _stride; x += 16)
        {
            var moved = Vector128<byte>.Zero;
            for (var offset = x; offset < _stride * _height; offset += _stride) moved |= Vector128.GreaterThan(a.Load(offset).Distance(b.Load(offset)), tolerance);
            moved.CopyTo(_columns, x);
        }
        _pinned.AsSpan(0, _stride * _height).Clear();
        int up = Difference(-1, start, end, ushort.MaxValue), same = Difference(0, start, end, ushort.MaxValue), down = Difference(1, start, end, ushort.MaxValue);
        return up < same && up <= down ? -1 : down < same ? 1 : 0;
    }

    private bool IsStill(int row, int tolerance)
    {
        ref var a = ref MemoryMarshal.GetArrayDataReference(_previous.Cells);
        ref var b = ref MemoryMarshal.GetArrayDataReference(_next.Cells);
        var limit = Vector128.Create((byte)tolerance);
        for (var offset = row * _stride; offset < (row + 1) * _stride; offset += 16)
        {
            if (Vector128.GreaterThanAny(a.Load(offset).Distance(b.Load(offset)), limit)) return false;
        }
        return true;
    }

    /// <summary>固定栏里有内容并且没变的行数，不算已经知道的那部分。</summary>
    private int ContentRows(ScrollingBars known, ScrollingBars bars) =>
        StillContentRows(known.Top, bars.Top) + StillContentRows(_height - bars.Bottom, _height - known.Bottom);

    /// <summary>同一位置有内容并且没变的行数。</summary>
    private int StillContentRows(int start, int end)
    {
        ref var a = ref MemoryMarshal.GetArrayDataReference(_previous.Cells);
        ref var b = ref MemoryMarshal.GetArrayDataReference(_next.Cells);
        ref var aDetail = ref MemoryMarshal.GetArrayDataReference(_previous.Detail);
        ref var bDetail = ref MemoryMarshal.GetArrayDataReference(_next.Detail);
        var tolerance = Vector128.Create((byte)ScrollingCapturePolicy.StillTolerance);
        var count = 0;
        for (var y = start; y < end; y++)
        {
            var any = Vector128<byte>.Zero;
            for (var offset = y * _stride; offset < (y + 1) * _stride; offset += 16)
            {
                any |= Vector128.LessThanOrEqual(a.Load(offset).Distance(b.Load(offset)), tolerance) & aDetail.Load(offset) & bDetail.Load(offset);
            }
            if (any != Vector128<byte>.Zero) count++;
        }
        return count;
    }

    /// <summary>
    /// 两端没动的行里要真有内容才算固定栏；碰巧都是空白的页边不算。
    /// 半透明的栏会透出一点下面的内容，所以靠边的五分之一放宽到“只差一点”。
    /// </summary>
    private void MeasureBars(bool[] detail)
    {
        const int reach = ScrollingCapturePolicy.DetailReach;
        const int glass = ScrollingCapturePolicy.GlassTolerance;
        int top = _stillTop, bottom = _stillBottom;
        while (top < _height / 5 && IsStill(top, glass)) top++;
        while (bottom < _height / 5 && IsStill(_height - 1 - bottom, glass)) bottom++;
        bottom = Math.Min(bottom, _height - top);
        var last = top - reach - 1;
        while (last >= 0 && !detail[last]) last--;
        if (last >= 0) _topBar = top - last > reach * 2 + 1 && IsPageBackground(top - 1, top) ? last + 1 : top;
        last = bottom - reach - 1;
        while (last >= 0 && !detail[_height - 1 - last]) last--;
        if (last >= 0) _bottomBar = bottom - last > reach * 2 + 1 && IsPageBackground(_height - bottom, _height - 1 - bottom) ? last + 1 : bottom;
    }

    /// <summary>每列最常见的亮度当作页面底色；没动而且不是底色的格子才算“钉在原地”。</summary>
    private void MarkPinnedCells()
    {
        ref var a = ref MemoryMarshal.GetArrayDataReference(_previous.Cells);
        ref var b = ref MemoryMarshal.GetArrayDataReference(_next.Cells);
        var still = Vector128.Create((byte)ScrollingCapturePolicy.StillTolerance);
        var tolerance = Vector128.Create((byte)ScrollingCapturePolicy.CellTolerance);
        Span<int> counts = stackalloc int[256];
        for (var x = 0; x < _stride; x += 16)
        {
            counts.Clear();
            for (var y = 0; y < _height; y += 4)
            {
                foreach (var cell in _previous.Cells.AsSpan(y * _stride + x, 16)) counts[cell]++;
            }
            var background = 0;
            for (var value = 1; value < 256; value++) if (counts[value] > counts[background]) background = value;
            var page = Vector128.Create((byte)background);
            for (var y = 0; y < _height; y++)
            {
                var offset = y * _stride + x;
                var cells = a.Load(offset);
                var same = Vector128.LessThanOrEqual(cells.Distance(b.Load(offset)), still);
                var solid = same & Vector128.GreaterThan(cells.Distance(page), tolerance);
                ((same & Vector128.Create((byte)1)) | (solid & Vector128.Create((byte)2))).CopyTo(_pinned, offset);
            }
        }
    }

    /// <summary>纯色的一行和滚动部分连成一片时，它只是页面空白，不是栏的边缘。</summary>
    private bool IsPageBackground(int row, int beyond)
    {
        if (beyond < 0 || beyond >= _height) return false;
        var same = 0;
        for (var x = 0; x < _stride; x++)
        {
            if (Math.Abs(_next.Cells[row * _stride + x] - _next.Cells[beyond * _stride + x]) <= ScrollingCapturePolicy.StillTolerance) same++;
        }
        return same * 4 >= _stride * 3;
    }

    /// <summary>把看起来像侧栏的列放回来一起比。没有这种列时返回 false。</summary>
    private bool IncludeStillColumns()
    {
        if (!_hasDoubtfulColumns) return false;
        _columns.AsSpan().Fill(255);
        return true;
    }

    /// <summary>没有参与比较的列在两条固定栏之间有内容。</summary>
    private bool HasStillColumnsInside()
    {
        for (var y = _topBar; y < _height - _bottomBar; y++)
        for (var x = 0; x < _stride; x++)
        {
            if (_columns[x] == 0 && _previous.Detail[y * _stride + x] != 0 && _next.Detail[y * _stride + x] != 0) return true;
        }
        return false;
    }

    /// <summary>选出动过的列。除了局部小变化什么都没动时返回 false。</summary>
    private bool SelectColumns()
    {
        var changed = new int[_stride];
        var still = new int[_stride];
        var detailed = new int[_stride];
        ref var a = ref MemoryMarshal.GetArrayDataReference(_previous.Cells);
        ref var b = ref MemoryMarshal.GetArrayDataReference(_next.Cells);
        ref var aDetail = ref MemoryMarshal.GetArrayDataReference(_previous.Detail);
        ref var bDetail = ref MemoryMarshal.GetArrayDataReference(_next.Detail);
        var tolerance = Vector128.Create((byte)ScrollingCapturePolicy.StillTolerance);
        var one = Vector128.Create((byte)1);
        var bottom = _height - Math.Min(_stillBottom, _height / 3);
        for (var x = 0; x < _stride; x += 16)
        {
            var y = Math.Min(_stillTop, _height / 3);
            while (y < bottom)
            {
                // 8 位计数器最多累加 255 行再汇总。
                var end = Math.Min(bottom, y + 255);
                Vector128<byte> changedCount = default, stillCount = default, detailCount = default;
                for (; y < end; y++)
                {
                    var offset = y * _stride + x;
                    var moved = Vector128.GreaterThan(a.Load(offset).Distance(b.Load(offset)), tolerance);
                    var p = aDetail.Load(offset);
                    changedCount += moved & one;
                    stillCount += p & ~moved & one;
                    detailCount += (p | bDetail.Load(offset)) & one;
                }
                for (var lane = 0; lane < 16; lane++)
                {
                    changed[x + lane] += changedCount[lane];
                    still[x + lane] += stillCount[lane];
                    detailed[x + lane] += detailCount[lane];
                }
            }
        }

        // 侧栏：有内容的格子绝大多数没动。
        for (var x = 0; x < _stride; x++)
        {
            _columns[x] = still[x] > 0 && still[x] >= changed[x] * 8 ? (byte)0 : (byte)255;
            if (_columns[x] == 0 && changed[x] > 0) _hasDoubtfulColumns = true;
        }
        // 滚动条滑块：一两列里有大段变化，却几乎没有上下细节，走的也不是内容的位移。
        // 零零碎碎有很多处时，那是刚露出或快滚走的一行字，不是滑块。
        var narrow = Math.Max(1, _stride / 24);
        var thumbs = new List<int>();
        for (var x = 0; x < _stride;)
        {
            var end = x;
            while (end < _stride && _columns[end] != 0 && changed[end] > 0 && detailed[end] <= _height / 16) end++;
            if (end - x <= narrow) for (var column = x; column < end; column++) thumbs.Add(column);
            x = Math.Max(end, x + 1);
        }
        if (thumbs.Count <= narrow * 2) foreach (var column in thumbs) _columns[column] = 0;
        for (var x = 0; x < _stride; x++) if (_columns[x] != 0 && changed[x] > 0) return true;
        return false;
    }

    // ---- 粗找 ----

    /// <summary>每行选中列的亮度，从左到右最多分八组相加。</summary>
    private Vector128<ushort>[] GroupSums(ScrollingFrameFeatures frame)
    {
        var sums = new Vector128<ushort>[_height];
        var vectors = _stride / 16;
        ref var cells = ref MemoryMarshal.GetArrayDataReference(frame.Cells);
        ref var columns = ref MemoryMarshal.GetArrayDataReference(_columns);
        Span<ushort> row = stackalloc ushort[8];
        for (var y = 0; y < _height; y++)
        {
            row.Clear();
            for (var index = 0; index < vectors; index++)
            {
                var group = vectors <= 8 ? index : index * 8 / vectors;
                row[group] += Vector128.Sum((cells.Load(y * _stride + index * 16) & columns.Load(index * 16)).PairSums());
            }
            sums[y] = Vector128.Create((ReadOnlySpan<ushort>)row);
        }
        return sums;
    }

    private bool[] RowDetail(ScrollingFrameFeatures frame)
    {
        var result = new bool[_height];
        ref var detail = ref MemoryMarshal.GetArrayDataReference(frame.Detail);
        ref var columns = ref MemoryMarshal.GetArrayDataReference(_columns);
        for (var y = 0; y < _height; y++)
        {
            var any = Vector128<byte>.Zero;
            for (var x = 0; x < _stride; x += 16) any |= detail.Load(y * _stride + x) & columns.Load(x);
            result[y] = any != Vector128<byte>.Zero;
        }
        return result;
    }

    /// <summary>用抽样行给每个位移打分，返回最低的若干个局部最低点。</summary>
    private List<int> LikelyShifts(bool[] aDetail, bool[] bDetail)
    {
        var limit = ScrollingCapturePolicy.MaximumShift(_height);
        var a = GroupSums(_previous);
        var b = GroupSums(_next);
        var step = Math.Max(1, _height / 400);
        var costs = new uint[limit * 2 + 1];
        var innerCosts = new uint[limit * 2 + 1];
        for (var shift = -limit; shift <= limit; shift++)
        {
            // 固定的顶栏、底栏在哪个位移下都对不上，不计入。
            var start = Math.Max(0, -shift) + _topBar;
            var end = Math.Min(_height, _height - shift) - _bottomBar;
            if (start >= end)
            {
                costs[shift + limit] = innerCosts[shift + limit] = uint.MaxValue;
                continue;
            }
            // 两端各六分之一另外记账：顶栏、底栏变了样时，靠中间部分也能把真实位移选进来。
            var edge = Math.Min(_height / 6, (end - start) / 3);
            var head = SampleCost(a, b, aDetail, bDetail, shift, start, start + edge, step);
            var body = SampleCost(a, b, aDetail, bDetail, shift, start + edge, end - edge, step);
            var tail = SampleCost(a, b, aDetail, bDetail, shift, end - edge, end, step);
            var rows = head.Rows + body.Rows + tail.Rows;
            var needed = EvidenceRows(shift);
            costs[shift + limit] = (int)rows * step * 2 >= needed ? (head.Cost + body.Cost + tail.Cost) * 16 / (rows + 4) : uint.MaxValue;
            innerCosts[shift + limit] = (int)body.Rows * step * 2 >= needed ? body.Cost * 16 / (body.Rows + 4) : uint.MaxValue;
        }
        // 重复的表格里一大半位移的粗略得分都差不多，所以先多取一些，再按格子细看一遍排序。
        const int count = ScrollingCapturePolicy.CandidateCount;
        var pool = BestMinima(costs, limit).Take(count * 3).ToList();
        foreach (var shift in BestMinima(innerCosts, limit).Take(count)) if (!pool.Contains(shift)) pool.Add(shift);
        var ranked = pool.Select((shift, order) => (Mismatch: SampleMismatch(shift), Order: order, Shift: shift)).ToList();
        ranked.Sort((x, y) => (x.Mismatch, x.Order).CompareTo((y.Mismatch, y.Order)));
        var result = ranked.Take(count * 3 / 4).Select(item => item.Shift).ToList();
        foreach (var shift in pool)
        {
            if (result.Count >= count) break;
            if (!result.Contains(shift)) result.Add(shift);
        }
        return result;
    }

    /// <summary>抽样行里，有内容的块中对不上的比例（0…1024）。</summary>
    private int SampleMismatch(int shift)
    {
        var distance = Math.Abs(shift);
        var (upper, lower) = shift >= 0 ? (_previous, _next) : (_next, _previous);
        var pair = new Pair(upper, lower);
        ref var columns = ref MemoryMarshal.GetArrayDataReference(_columns);
        var end = _height - distance - _bottomBar;
        var step = Math.Max(1, (end - _topBar) / 160);
        int wrong = 0, right = 0;
        for (var y = _topBar; y < end; y += step)
        {
            int u = (y + distance) * _stride, l = y * _stride;
            for (var x = 0; x < _stride; x += 16)
            {
                var mask = columns.Load(x);
                if ((pair.Differs(u + x, l + x) & mask) != Vector128<byte>.Zero) wrong++;
                else if ((pair.Detail(u + x, l + x) & mask) != Vector128<byte>.Zero) right++;
            }
        }
        return wrong * 1024 / (wrong + right + 4);
    }

    /// <summary>抽样行的亮度差之和，每行封顶，只计有内容的行。</summary>
    private static (uint Cost, uint Rows) SampleCost(Vector128<ushort>[] a, Vector128<ushort>[] b, bool[] aDetail, bool[] bDetail, int shift, int start, int end, int step)
    {
        uint cost = 0, rows = 0;
        for (var y = start; y < end; y += step)
        {
            if (!(aDetail[y + shift] | bDetail[y])) continue;
            Vector128<ushort> p = a[y + shift], q = b[y];
            // 每组最多 8160，八组相加不会溢出。
            var difference = Vector128.Sum(Vector128.Max(p, q) - Vector128.Min(p, q));
            cost += Math.Min((uint)difference, ScrollingCapturePolicy.SearchRowCap);
            rows++;
        }
        return (cost, rows);
    }

    private static List<int> BestMinima(uint[] costs, int limit)
    {
        var minima = new List<(uint Cost, int Distance, int Shift)>();
        for (var index = 0; index <= limit * 2; index++)
        {
            if (costs[index] == uint.MaxValue || index == limit) continue;
            var left = index > 0 ? costs[index - 1] : uint.MaxValue;
            var right = index < limit * 2 ? costs[index + 1] : uint.MaxValue;
            if (costs[index] <= left && costs[index] <= right) minima.Add((costs[index], Math.Abs(index - limit), index - limit));
        }
        minima.Sort((x, y) => x.CompareTo(y));
        return minima.ConvertAll(item => item.Shift);
    }

    // ---- 逐行核对 ----

    /// <summary>页面里靠上和靠下的两帧，按各自的偏移取 16 格比较。</summary>
    private readonly ref struct Pair(ScrollingFrameFeatures upper, ScrollingFrameFeatures lower)
    {
        private readonly ref byte _upperCells = ref MemoryMarshal.GetArrayDataReference(upper.Cells);
        private readonly ref byte _upperLow = ref MemoryMarshal.GetArrayDataReference(upper.Low);
        private readonly ref byte _upperHigh = ref MemoryMarshal.GetArrayDataReference(upper.High);
        private readonly ref byte _upperDetail = ref MemoryMarshal.GetArrayDataReference(upper.Detail);
        private readonly ref byte _lowerCells = ref MemoryMarshal.GetArrayDataReference(lower.Cells);
        private readonly ref byte _lowerLow = ref MemoryMarshal.GetArrayDataReference(lower.Low);
        private readonly ref byte _lowerHigh = ref MemoryMarshal.GetArrayDataReference(lower.High);
        private readonly ref byte _lowerDetail = ref MemoryMarshal.GetArrayDataReference(lower.Detail);

        /// <summary>允许落在上下相邻行之间：有些应用滚动时会停在半个像素上。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector128<byte> Differs(int u, int l)
        {
            Vector128<byte> p = _upperCells.Load(u), q = _lowerCells.Load(l);
            return (Vector128.GreaterThan(q, _upperHigh.Load(u)) | Vector128.LessThan(q, _upperLow.Load(u)))
                & (Vector128.GreaterThan(p, _lowerHigh.Load(l)) | Vector128.LessThan(p, _lowerLow.Load(l)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector128<byte> Detail(int u, int l) => _upperDetail.Load(u) | _lowerDetail.Load(l);
    }

    /// <summary>按一个位移逐行逐块比较全部重叠行。</summary>
    private void CompareRows(int shift, int slot, bool ignoringPinned)
    {
        var distance = Math.Abs(shift);
        var (upper, lower) = shift >= 0 ? (_previous, _next) : (_next, _previous);
        var pair = new Pair(upper, lower);
        ref var pinned = ref MemoryMarshal.GetArrayDataReference(_pinned);
        ref var columns = ref MemoryMarshal.GetArrayDataReference(_columns);
        var forgiven = Vector128.Create((byte)(ignoringPinned ? 2 : 0));
        // 两边都原地没动的格子说明不了位移，只在比较“没滚动”时算数。
        var inert = Vector128.Create((byte)(distance == 0 ? 0 : 1));
        var one = Vector128.Create((byte)1);
        var rows = _height - distance;
        var agreements = MemoryMarshal.AsBytes(_agreements.AsSpan(slot * _height, rows));
        var disagreements = MemoryMarshal.AsBytes(_disagreements.AsSpan(slot * _height, rows));
        agreements.Clear();
        disagreements.Clear();
        for (var y = 0; y < rows; y++)
        {
            int u = (y + distance) * _stride, l = y * _stride;
            for (var x = 0; x < _stride; x += 16)
            {
                Vector128<byte> a = pinned.Load(u + x), b = pinned.Load(l + x);
                var isFixed = Vector128.GreaterThan((a | b) & forgiven, Vector128<byte>.Zero);
                var mask = columns.Load(x) & ~isFixed;
                var block = y * BlockCount + (x >> 4);
                if ((pair.Differs(u + x, l + x) & mask) != Vector128<byte>.Zero)
                {
                    disagreements[block] = 255;
                }
                else if (Vector128.Sum(isFixed & one) <= 8)
                {
                    var unmoved = Vector128.GreaterThan(a & b & inert, Vector128<byte>.Zero);
                    if ((pair.Detail(u + x, l + x) & mask & ~unmoved) != Vector128<byte>.Zero) agreements[block] = 255;
                }
            }
        }
    }

    private Candidate Check(int shift, int slot)
    {
        var distance = Math.Abs(shift);
        CompareRows(shift, slot, ignoringPinned: true);
        var rows = _height - distance;
        var agreements = _agreements.AsSpan(slot * _height, rows);
        var disagreements = _disagreements.AsSpan(slot * _height, rows);

        // 固定顶栏、底栏那几行既不算反证，碰巧对上了也不算证据。
        for (var y = 0; y < rows; y++)
        {
            if (y < _topBar || y + distance >= _height - _bottomBar) agreements[y] = disagreements[y] = default;
        }

        // 不一致的行旁边几行不算吻合。这样每行文字都差一两个字的错位（表格错开几行）攒不出“大部分吻合”。
        var one = Vector128.Create((byte)1);
        var old = Vector128.Create((byte)254);
        var reach = Vector128.Create((byte)ScrollingCapturePolicy.MismatchReach);
        var age = Vector128.Create((byte)255);
        for (var y = 0; y < rows; y++)
        {
            age = (Vector128.Min(age, old) + one) & ~disagreements[y];
            agreements[y] &= Vector128.GreaterThan(age, reach);
        }
        age = Vector128.Create((byte)255);
        for (var y = rows - 1; y >= 0; y--)
        {
            age = (Vector128.Min(age, old) + one) & ~disagreements[y];
            agreements[y] &= Vector128.GreaterThan(age, reach);
        }
        return Tally(shift, slot, ushort.MaxValue);
    }

    /// <summary>在部分块上汇总逐行核对的结果。</summary>
    private Candidate Tally(int shift, int slot, ushort blocks)
    {
        var distance = Math.Abs(shift);
        var rows = _height - distance;
        var agreements = _agreements.AsSpan(slot * _height, rows);
        var disagreements = _disagreements.AsSpan(slot * _height, rows);
        var mask = BlockMask(blocks);
        var eighth = Math.Max(1, _height / 8);
        var usableRows = Math.Max(0, rows - _topBar - _bottomBar);
        var candidate = new Candidate(shift, slot, blocks) { Widespread = Math.Max(1, Math.Min(5, usableRows / eighth)) };

        // 顶栏可能刚出现、变矮或还没吸住，底栏同理：允许从两端切掉一段对不上的行，再看剩下的部分。
        // 连成一片的不一致（动图、视频、还没加载的图片）只按一小段计，零散的不一致（文字对错行）逐行计。
        var barLimit = _height / 3;
        var cap = (ushort)Math.Max(8, _height / 20);
        var aboveCap = ScrollingCounts.Create(cap);
        var belowCap = ScrollingCounts.Create((ushort)(cap - 1));
        var one = ScrollingCounts.Create(1);
        var oneByte = Vector128.Create((byte)1);
        ScrollingCounts run = default;
        int score = 0, lowestPrefix = 0, segmentStart = 0;
        int bestScore = int.MinValue, bestStart = 0, bestEnd = 0;
        for (var y = 0; y < rows; y++)
        {
            if (y <= barLimit && score <= lowestPrefix) (lowestPrefix, segmentStart) = (score, y);
            var wrong = ScrollingCounts.Widen(disagreements[y] & mask);
            run = (run + one) & wrong;
            score += Vector128.Sum(agreements[y] & mask & oneByte) * 3;
            score -= (~run.IsAbove(aboveCap) & wrong & one).Sum * 7;
            if (y + 1 + distance >= _height - barLimit && score - lowestPrefix > bestScore)
                (bestScore, bestStart, bestEnd) = (score - lowestPrefix, segmentStart, y + 1);
        }
        if (bestScore == int.MinValue) return candidate;

        run = default;
        int first = -1, last = -1;
        ScrollingCounts agreeing = default, disagreeing = default, scattered = default, places = default, lastPlace = default;
        for (var y = 0; y <= rows; y++)
        {
            // 多走一行，把最后一段不一致也收尾。
            var isInside = y >= bestStart && y < bestEnd;
            var wrong = isInside ? ScrollingCounts.Widen(disagreements[y] & mask) : default;
            var ended = ~run.IsAbove(belowCap) & ~wrong;
            scattered += run & ended;
            var place = ScrollingCounts.Create((ushort)(y / eighth + 1));
            var isNew = run.IsAbove(default) & ended & place.IsAbove(lastPlace);
            places += isNew & one;
            lastPlace = (lastPlace & ~isNew) | (place & isNew);
            run = (run + one) & wrong;
            disagreeing += ~run.IsAbove(aboveCap) & wrong & one;
            if (!isInside) continue;
            var right = agreements[y] & mask;
            agreeing += ScrollingCounts.Widen(right) & one;
            if (right == Vector128<byte>.Zero) continue;
            candidate.Matching++;
            if (first < 0) first = y;
            last = y;
        }
        // 切掉的部分同样按段计。
        ScrollingCounts cut = default;
        var excludedSpan = 0;
        run = default;
        for (var y = 0; y < rows; y++)
        {
            if (y == bestStart)
            {
                run = default;
                y = bestEnd;
                if (y >= rows) break;
            }
            var wrongBytes = disagreements[y] & mask;
            if (wrongBytes != Vector128<byte>.Zero) excludedSpan++;
            var wrong = ScrollingCounts.Widen(wrongBytes);
            run = (run + one) & wrong;
            cut += ~run.IsAbove(aboveCap) & wrong & one;
        }
        candidate.ExcludedSpan = excludedSpan;
        int cutBlocks = 0, usedBlocks = 0;
        for (var block = 0; block < BlockCount; block++)
        {
            candidate.ExcludedRows = Math.Max(candidate.ExcludedRows, cut[block]);
            if (cut[block] > 0) cutBlocks++;
            if (block < _stride / 16 && candidate.Has(block)) usedBlocks++;
        }
        candidate.IsExcludedWide = cutBlocks * 4 >= usedBlocks * 3;
        candidate.Agreeing = agreeing;
        candidate.Disagreeing = disagreeing;
        candidate.Scattered = scattered;
        candidate.Places = places;
        candidate.FirstMatch = Math.Max(0, first);
        candidate.LastMatch = Math.Max(0, last);
        candidate.SegmentStart = bestStart;
        candidate.SegmentEnd = bestEnd;
        return candidate;
    }

    /// <summary>
    /// 判断一个位移说不说得通：每一块有内容的地方都要对得上，只差一列数字的错位也过不了。
    /// 对不上的块只有在自己跟着另一个更小的位移走时才放行：侧栏先跟着页面走一段再吸住时，同一时刻画面里有两种位移。
    /// </summary>
    private Candidate Judge(Candidate candidate, List<Candidate> candidates)
    {
        if (candidate.Matching < EvidenceRows(candidate.Shift)) return candidate;
        // 去掉侧栏后切掉的首尾会变，交界处可能又多出一块，所以最多重算两次。
        for (var pass = 0; ; pass++)
        {
            ushort wrong = 0;
            var count = 0;
            var isSpots = true;
            for (var block = 0; block < BlockCount; block++)
            {
                if (!candidate.Has(block) || !candidate.Disagrees(block)) continue;
                wrong |= (ushort)(1 << block);
                count++;
                if (candidate.Places[block] > 2 || candidate.Scattered[block] * 5 > candidate.Matching) isSpots = false;
            }
            if (wrong == 0) break;
            // 位移不大时重叠很多，一两处小地方（悬浮按钮的边、小动图旁边的字）对不上不影响结论。
            // 只在这几行上不同的重复表格不会因此错拼：错开几行的位移会同样说得通，最后按“分不清”处理。
            // 还有别的块对不上时不能先放过小块：它们往往是侧栏里字少的那一边，要和侧栏一起去掉。
            if (isSpots && Math.Abs(candidate.Shift) <= _height / 4 && count * 48 <= _stride) break;
            var layered = (ushort)(~candidate.Blocks | wrong);
            if (pass == 2 || !HasOwnMotion(layered, candidate, candidates)) return candidate;
            candidate = Tally(candidate.Shift, candidate.Slot, (ushort)~layered);
            if (candidate.Matching < EvidenceRows(candidate.Shift)) return candidate;
        }
        var agreeing = Candidate.Total(candidate.Agreeing, candidate.Blocks);
        var hasSolidBlock = false;
        for (var block = 0; block < BlockCount; block++)
        {
            if (candidate.Has(block) && candidate.Agreeing[block] >= EvidenceRows(candidate.Shift) / 2) hasSolidBlock = true;
        }
        var matchSpan = candidate.LastMatch - candidate.FirstMatch + 1;
        // 避免吸顶栏单独对上后把下方整片不匹配正文按 blockCap 折算成很小的 ExcludedRows 切掉误判通过。
        var spanOK = Math.Abs(candidate.Shift) > _height / 2
            ? matchSpan >= candidate.ExcludedSpan * 3
            : matchSpan * 2 >= candidate.ExcludedSpan * 3;
        candidate.IsTrusted = hasSolidBlock
            && agreeing * 3 >= Candidate.Total(candidate.Disagreeing, candidate.Blocks) * 7
            && candidate.Matching >= candidate.ExcludedRows * (candidate.IsExcludedWide ? 1 : Math.Abs(candidate.Shift) <= _height / 10 ? 2 : 3)
            && spanOK;
        return candidate;
    }

    /// <summary>这些块是左右两边的侧栏，并且一起跟着另一个更小的位移走。</summary>
    private bool HasOwnMotion(ushort layered, Candidate candidate, List<Candidate> candidates)
    {
        bool IsLayered(int block) => block is >= 0 and < BlockCount && (layered >> block & 1) != 0;

        // 侧栏只会在左右两边，剩下的块要连成一片。
        int first = -1, last = -1;
        for (var block = 0; block < BlockCount; block++)
        {
            if (IsLayered(block) || candidate.Agreeing[block] + candidate.Disagreeing[block] == 0) continue;
            if (first < 0) first = block;
            last = block;
        }
        if (first < 0) return false;
        for (var block = first + 1; block < last; block++) if (IsLayered(block)) return false;

        foreach (var side in candidates)
        {
            if (Math.Abs(side.Shift) >= Math.Abs(candidate.Shift) || Math.Abs(side.Shift) >= _height / 3 || side.Shift * candidate.Shift < 0) continue;
            // 小位移如果连正文也说得通，那它才是真正的位移，对不上的是另一个。
            var failsElsewhere = false;
            for (var block = 0; block < BlockCount; block++) if (!IsLayered(block) && side.Disagrees(block)) failsElsewhere = true;
            if (!failsElsewhere) continue;
            bool Owns(int block) => IsLayered(block) && side.Agreeing[block] >= EvidenceRows(0) / 2 && !side.Disagrees(block);
            // 两种位移交界的那一块可能两边都不完全吻合。
            bool any = false, all = true;
            for (var block = 0; block < BlockCount; block++)
            {
                if (!IsLayered(block)) continue;
                any |= Owns(block);
                all &= Owns(block) || Owns(block - 1) || Owns(block + 1);
            }
            if (any && all) return true;
        }
        return false;
    }

    /// <summary>最后一行对得上的内容下面，如果有没跟着动的东西，返回那一段的行数。</summary>
    private int FooterRows(Candidate candidate)
    {
        CompareRows(candidate.Shift, candidate.Slot, ignoringPinned: false);
        var rows = _height - Math.Abs(candidate.Shift);
        var mask = BlockMask(candidate.Blocks);
        for (var y = candidate.LastMatch + 1; y < rows; y++)
        {
            if ((_disagreements[candidate.Slot * _height + y] & mask) != Vector128<byte>.Zero) return rows - candidate.LastMatch - 1;
        }
        return 0;
    }

    private static Vector128<byte> BlockMask(ushort blocks)
    {
        Span<byte> mask = stackalloc byte[BlockCount];
        for (var block = 0; block < BlockCount; block++) mask[block] = (blocks >> block & 1) != 0 ? (byte)255 : (byte)0;
        return Vector128.Create((ReadOnlySpan<byte>)mask);
    }

    private bool IsPlausible(Candidate candidate, ushort blocks) =>
        candidate.Matching >= EvidenceRows(0)
            && candidate.Matching >= candidate.ExcludedRows
            && Candidate.Total(candidate.Agreeing, blocks) >= Candidate.Total(candidate.Disagreeing, blocks);

    /// <summary>只在两个位移都覆盖的行上比较，两边都对不上的动画区域不参与。</summary>
    private bool IsBetter(Candidate a, Candidate b)
    {
        var mask = BlockMask(a.Blocks);
        // 证据悬殊：一两行碰巧相同的内容，抵不过大面积吻合。
        if (a.IsTrusted && Candidate.Total(a.Agreeing, a.Blocks) >= Candidate.Total(b.Agreeing, a.Blocks) * 3) return true;
        var start = Math.Max(0, Math.Max(-a.Shift, -b.Shift));
        var end = _height - Math.Max(0, Math.Max(a.Shift, b.Shift));
        // 一个往上、一个往下时，除了固定栏可能没有共同的行可比：只有一边完全说得通时才认它。
        if (end - start - _topBar - _bottomBar < EvidenceRows(0))
        {
            var agreeing = Candidate.Total(a.Agreeing, a.Blocks);
            if (!a.IsTrusted || agreeing < Candidate.Total(a.Disagreeing, a.Blocks) * 10) return false;
            if (b.IsTrusted && agreeing < Candidate.Total(b.Agreeing, a.Blocks) * 3 / 2) return false;
            for (var block = 0; block < BlockCount; block++) if (a.Has(block) && (b.IsTrusted ? b.Scattered[block] >= 4 : b.Disagrees(block))) return true;
            return false;
        }
        // 吸顶顶栏/底栏会跟着页面走一段再停住：正文位移切掉这段整行栏后，别让只在栏里对得上、正文对不上的小位移反过来否决正文。
        var ignoreExcludedBar = a.IsTrusted && !b.IsTrusted && a.IsExcludedWide
            && Math.Abs(b.Shift) < Math.Abs(a.Shift) && a.Shift * b.Shift >= 0;
        var compareStart = ignoreExcludedBar ? Math.Max(start, a.SegmentStart - Math.Min(0, a.Shift)) : start;
        var compareEnd = ignoreExcludedBar ? Math.Min(end, a.SegmentEnd - Math.Min(0, a.Shift)) : end;
        int aBase = a.Slot * _height + Math.Min(0, a.Shift), bBase = b.Slot * _height + Math.Min(0, b.Shift);
        int onlyA = 0, onlyB = 0, shared = 0;
        for (var y = compareStart; y < compareEnd; y++)
        {
            var aAgrees = _agreements[aBase + y] & mask;
            var bAgrees = _agreements[bBase + y] & mask;
            if ((aAgrees & _disagreements[bBase + y]) != Vector128<byte>.Zero) onlyA++;
            if ((bAgrees & _disagreements[aBase + y]) != Vector128<byte>.Zero) onlyB++;
            if ((aAgrees & bAgrees) != Vector128<byte>.Zero) shared++;
        }
        if (onlyA >= Math.Max(4, EvidenceRows(0) / 4) && onlyA >= onlyB * 3) return true;
        if (onlyB != 0 || shared < EvidenceRows(0) / 2) return false;
        // 平滑渐变里相邻位移都“对得上”，按累计差值分高下。
        int aOffset = Math.Min(0, a.Shift), bOffset = Math.Min(0, b.Shift);
        return Difference(b.Shift, compareStart + bOffset, compareEnd + bOffset, a.Blocks)
            >= Difference(a.Shift, compareStart + aOffset, compareEnd + aOffset, a.Blocks) * 3 + shared * 16;
    }

    /// <summary>
    /// 下方那一帧若干行的亮度差之和，每行封顶，不算固定栏，也不算 <paramref name="ignoring"/> 里已经对不上的块
    /// （否则视频会盖过其它一切）。
    /// </summary>
    private int Difference(int shift, int start, int end, ushort blocks, Candidate? ignoring = null)
    {
        var distance = Math.Abs(shift);
        var (upper, lower) = shift >= 0 ? (_previous, _next) : (_next, _previous);
        ref var upperCells = ref MemoryMarshal.GetArrayDataReference(upper.Cells);
        ref var lowerCells = ref MemoryMarshal.GetArrayDataReference(lower.Cells);
        ref var pinned = ref MemoryMarshal.GetArrayDataReference(_pinned);
        ref var columns = ref MemoryMarshal.GetArrayDataReference(_columns);
        var solid = Vector128.Create((byte)2);
        end = Math.Min(end, _height - distance - _bottomBar);
        var total = 0;
        for (var y = Math.Max(start, _topBar); y < end; y++)
        {
            var sum = Vector128<ushort>.Zero;
            var skipped = ignoring is null ? default : _disagreements[ignoring.Slot * _height + y];
            for (var x = 0; x < _stride; x += 16)
            {
                if ((blocks >> (x >> 4) & 1) == 0 || skipped[x >> 4] != 0) continue;
                int u = (y + distance) * _stride + x, l = y * _stride + x;
                var isFixed = Vector128.GreaterThan((pinned.Load(u) | pinned.Load(l)) & solid, Vector128<byte>.Zero);
                sum += (upperCells.Load(u).Distance(lowerCells.Load(l)) & columns.Load(x) & ~isFixed).PairSums();
            }
            total += Math.Min((int)Vector128.Sum(sum), ScrollingCapturePolicy.SearchRowCap);
        }
        return total;
    }
}

/// <summary>一帧处理后的结果，界面据此更新提示。</summary>
public enum ScrollingStep { Waiting, Kept, CoverageGap, GapCleared, Limit }

/// <summary>
/// 长截图会话（mac ScrollingCaptureAccumulator）：只接受向下延伸；没对齐时不推进锚点，
/// 提示“滚动太快”，用户往回滚一点、重新对上后继续；达到 512 段或 16384 像素高时停止。
/// 约定：已拼内容 + 底栏始终等于“从第一屏顶部到锚点帧底部”。底部没有跟着滚动的行放在底栏里，
/// 每次按最近两帧重新判断，所以底栏中途出现、消失或变高都能改回来。
/// </summary>
public sealed class ScrollingCaptureSession : IDisposable
{
    private readonly int _maximumHeight;
    private readonly List<ScrollingPixels> _parts = [];
    /// <summary>锚点帧底部先留着、没放进 <see cref="_parts"/> 的行。</summary>
    private ScrollingPixels? _footer;
    /// <summary>最后一次拼进结果的画面。</summary>
    private ScrollingFrameFeatures? _anchor;
    /// <summary>用户往上翻时最后认出的画面，以及它离锚点多远（负数）。</summary>
    private (ScrollingFrameFeatures Frame, int Offset)? _rewound;
    /// <summary>页面上次滚动时的固定栏。</summary>
    private ScrollingBars? _bars;
    /// <summary>底栏持续存在期间观测到的最小底栏高度，用于截断帧剔除底栏上方偶发空白。</summary>
    private int? _confirmedFooterHeight;
    private bool _reachedLimit;

    public ScrollingCaptureSession(int width, int height, int maximumHeight = ScrollingCapturePolicy.MaxOutputHeight)
    {
        if (width < 8 || height < 16) throw new ArgumentException("长截图范围过小");
        Width = width;
        ViewHeight = height;
        _maximumHeight = maximumHeight;
    }

    public int Width { get; }
    public int ViewHeight { get; }
    /// <summary>已经拼好的高度（含固定底栏）。</summary>
    public int Height { get; private set; }
    public int Strips { get; private set; }
    public bool CoverageGap { get; private set; }
    public bool Truncated { get; private set; }

    /// <summary>处理一帧（BGRA，选区大小）。</summary>
    public ScrollingStep Accept(ReadOnlySpan<byte> frame)
    {
        // 到上限后不再拼，也不再报缺口。
        if (_reachedLimit) return ScrollingStep.Waiting;
        var features = new ScrollingFrameFeatures(frame, Width, ViewHeight);
        if (_anchor is null)
        {
            _anchor = features;
            _parts.Add(new ScrollingPixels(frame, Width, ViewHeight));
            Strips = 1;
            Height = ViewHeight;
            return ScrollingStep.Kept;
        }

        var match = ScrollingOverlap.Align(_anchor, features, _bars);
        var alignment = match.Alignment(ViewHeight);
        switch (alignment.Kind)
        {
            case ScrollingAlignmentKind.ExtendDown:
                return Commit(frame, features, match, alignment.NovelRows);
            case ScrollingAlignmentKind.Identical or ScrollingAlignmentKind.Contained:
                // 锚点不动，小位移累积到够大再一起拼。位置完全没变时只刷新比对用的画面，
                // 这样页面里慢慢加载或播放的内容不会越差越多、最后对不上。
                if (match.Shift == 0) _anchor = features;
                _rewound = null;
                return ClearGap();
            case ScrollingAlignmentKind.ExtendUp:
                // 只向下拼；记住回看到了哪里，继续往上翻时不误报缺口。
                _rewound = (features, -alignment.NovelRows);
                return ClearGap();
            default:
                if (_rewound is { } rewound && ScrollingOverlap.Align(rewound.Frame, features).Shift is { } shift && rewound.Offset + shift < 0)
                {
                    _rewound = (features, rewound.Offset + shift);
                    return ClearGap();
                }
                // 没对上：不跨过没看到的部分推进锚点，等用户往回滚到重叠处。
                if (CoverageGap) return ScrollingStep.Waiting;
                CoverageGap = true;
                return ScrollingStep.CoverageGap;
        }
    }

    private ScrollingStep ClearGap()
    {
        if (!CoverageGap) return ScrollingStep.Waiting;
        CoverageGap = false;
        return ScrollingStep.GapCleared;
    }

    private ScrollingStep Commit(ReadOnlySpan<byte> frame, ScrollingFrameFeatures features, ScrollingMatch match, int novelRows)
    {
        var remaining = _maximumHeight - Height;
        if (remaining <= 0)
        {
            CoverageGap = false;
            Truncated = true;
            _reachedLimit = true;
            return ScrollingStep.Limit;
        }
        var rows = Math.Min(novelRows, remaining);
        // 达到高度上限被截断时，底栏高度不超过静止固定底栏与此前已确认的最小底栏，避免截断帧把空白/周期行误留进底栏导致吞行。
        int footerRows;
        if (rows < novelRows)
        {
            var maxBar = match.Bars.Bottom;
            if (Strips > 1) maxBar = Math.Min(maxBar, _footer?.Height ?? 0);
            if (_confirmedFooterHeight is { } confirmed) maxBar = Math.Min(maxBar, confirmed);
            footerRows = Math.Min(match.FooterRows, maxBar);
        }
        else
        {
            footerRows = match.FooterRows;
        }
        HoldBack(footerRows);
        _parts.Add(Slice(frame, ViewHeight - footerRows - novelRows, rows));
        _footer?.Dispose();
        _footer = footerRows > 0 ? Slice(frame, ViewHeight - footerRows, footerRows) : null;
        if (footerRows == 0)
        {
            _confirmedFooterHeight = null;
        }
        else if (match.Bars.Bottom > 0)
        {
            var observed = Math.Min(footerRows, match.Bars.Bottom);
            _confirmedFooterHeight = _confirmedFooterHeight is { } prev ? Math.Min(prev, observed) : observed;
        }
        _anchor = features;
        _bars = match.Bars;
        _rewound = null;
        CoverageGap = false;
        Strips++;
        Height += rows;
        if (Strips < ScrollingCapturePolicy.MaxStrips && Height < _maximumHeight) return ScrollingStep.Kept;
        _reachedLimit = true;
        Truncated = novelRows > rows || Strips >= ScrollingCapturePolicy.MaxStrips;
        return ScrollingStep.Limit;
    }

    private ScrollingPixels Slice(ReadOnlySpan<byte> frame, int start, int rows) => new(frame[(start * Width * 4)..], Width, rows);

    /// <summary>在已拼内容和底栏之间挪动，直到底栏正好是锚点帧最下面的 <paramref name="rows"/> 行。</summary>
    private void HoldBack(int rows)
    {
        var held = _footer?.Height ?? 0;
        if (_footer is not null && rows < held) _parts.Add(_footer.Top(held - rows));
        var excess = rows - held;
        while (excess > 0 && _parts.Count > 0)
        {
            var last = _parts[^1];
            _parts.RemoveAt(_parts.Count - 1);
            if (last.Height > excess) _parts.Add(last.Top(last.Height - excess));
            excess -= last.Height;
            last.Dispose();
        }
    }

    /// <summary>拼好的长图（BGRA），只能调用一次：每段拷进结果后立刻释放，条带和成品不会同时占两份内存。</summary>
    public byte[] Compose(out int height)
    {
        height = _parts.Sum(piece => piece.Height) + (_footer?.Height ?? 0);
        // 不清零：清零会先把整块内存占满，后面边拷边放就没有意义了。申请失败时条带还在，可以重试。
        var result = GC.AllocateUninitializedArray<byte>(checked(Width * height * 4));
        if (_footer is not null) _parts.Add(_footer);
        _footer = null;
        _reachedLimit = true;
        var offset = 0;
        foreach (var piece in _parts)
        {
            piece.Bgra.CopyTo(result.AsSpan(offset));
            offset += piece.Width * piece.Height * 4;
            piece.Dispose();
        }
        _parts.Clear();
        for (var alpha = 3; alpha < result.Length; alpha += 4) result[alpha] = 255;
        return result;
    }

    /// <summary>放掉所有条带；之后送来的画面不再处理。</summary>
    public void Dispose()
    {
        _reachedLimit = true;
        foreach (var piece in _parts) piece.Dispose();
        _parts.Clear();
        _footer?.Dispose();
        _footer = null;
    }

    /// <summary>直接从拼接段取小图做实时预览，不为预览反复分配整张长图。</summary>
    public (byte[] Pixels, int Width, int Height) Preview(int maximumWidth = 240, int maximumHeight = 320)
    {
        var pieceCount = _parts.Count + (_footer is null ? 0 : 1);
        var total = 0;
        for (var i = 0; i < _parts.Count; i++) total += _parts[i].Height;
        if (_footer is not null) total += _footer.Height;
        if (pieceCount == 0 || total == 0) return (new byte[4], 1, 1);

        var scale = Math.Min(1, Math.Min(maximumWidth / (double)Width, maximumHeight / (double)Math.Max(1, total)));
        var width = Math.Max(1, (int)(Width * scale));
        var height = Math.Max(1, (int)(total * scale));
        var pixels = new byte[width * height * 4];
        Span<int> sourceColBytes = width <= 256 ? stackalloc int[width] : new int[width];
        for (var column = 0; column < width; column++)
            sourceColBytes[column] = Math.Min(Width - 1, (int)((long)column * Width / width)) * 4;

        var srcRowStride = Width * 4;
        var index = 0;
        var top = 0;
        var target = 0;
        for (var row = 0; row < height; row++)
        {
            var sourceRow = (int)((long)row * total / height);
            while (index < pieceCount - 1)
            {
                var currentHeight = (index < _parts.Count ? _parts[index] : _footer!).Height;
                if (sourceRow < top + currentHeight) break;
                top += currentHeight;
                index++;
            }
            var piece = index < _parts.Count ? _parts[index] : _footer!;
            var y = Math.Clamp(sourceRow - top, 0, piece.Height - 1);
            var srcBgra = piece.Bgra;
            var srcRowBase = y * srcRowStride;
            for (var column = 0; column < width; column++)
            {
                var src = srcRowBase + sourceColBytes[column];
                pixels[target] = srcBgra[src];
                pixels[target + 1] = srcBgra[src + 1];
                pixels[target + 2] = srcBgra[src + 2];
                pixels[target + 3] = 255;
                target += 4;
            }
        }
        return (pixels, width, height);
    }
}
