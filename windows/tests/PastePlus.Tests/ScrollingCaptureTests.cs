using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

/// <summary>长截图拼接（mac ScrollingCaptureModels 的移植）：用一张合成的长页面模拟滚动取帧。</summary>
public sealed class ScrollingCaptureTests
{
    private const int Width = 160;
    private const int View = 300;
    private const int Footer = 36;

    /// <summary>有纹理的长页面：一行行“文字”的位置、长度、颜色都随机，再穿插图片块，像真实网页一样不重复。</summary>
    private static byte[] Page(int height)
    {
        var random = new Random(11);
        var page = new byte[Width * height * 4];
        var y = 0;
        while (y < height)
        {
            var kind = random.Next(5);
            var rows = kind == 0 ? 30 + random.Next(50) : 8 + random.Next(14);
            var background = (byte)(225 + random.Next(30));
            var start = random.Next(4, 40);
            var length = random.Next(30, Width - start);
            var ink = (B: (byte)random.Next(20, 120), G: (byte)random.Next(20, 120), R: (byte)random.Next(20, 120));
            var phase = random.Next(1000);
            for (var row = 0; row < rows && y < height; row++, y++)
            for (var x = 0; x < Width; x++)
            {
                var offset = (y * Width + x) * 4;
                byte b = background, g = background, r = background;
                if (kind == 0 && x >= start && x < start + length)
                {
                    // 图片块：平滑渐变 + 条纹
                    b = (byte)((x * 3 + row * 5 + phase) % 256); g = (byte)((row * 7 + phase) % 256); r = (byte)((x + phase) % 256);
                }
                else if (kind != 0 && row > 2 && row < rows - 2 && x >= start && x < start + length && (x * 7 + phase + row / 3) % 11 > 3)
                {
                    (b, g, r) = ink; // 一行“文字”
                }
                page[offset] = b; page[offset + 1] = g; page[offset + 2] = r; page[offset + 3] = 255;
            }
        }
        return page;
    }

    /// <summary>页面里从 <paramref name="offset"/> 开始的一屏，底部 <see cref="Footer"/> 行是不动的工具栏。</summary>
    private static byte[] Frame(byte[] page, int offset, bool footer = true)
    {
        var frame = new byte[Width * View * 4];
        Buffer.BlockCopy(page, offset * Width * 4, frame, 0, Width * View * 4);
        if (!footer) return frame;
        for (var y = View - Footer; y < View; y++)
        for (var x = 0; x < Width; x++)
        {
            var i = (y * Width + x) * 4;
            var icon = x % 30 < 12 && y > View - Footer + 8 && y < View - 8;
            frame[i] = (byte)(icon ? 250 : 30); frame[i + 1] = (byte)(icon ? 120 : 32); frame[i + 2] = (byte)(icon ? 20 : 36); frame[i + 3] = 255;
        }
        return frame;
    }

    [Fact]
    public void StitchesDownwardScrollAndKeepsFixedFooterOnce()
    {
        var page = Page(1600);
        var session = new ScrollingCaptureSession(Width, View);
        var offsets = new[] { 0, 0, 37, 74, 74, 120, 181, 240, 300, 355, 410 };
        foreach (var offset in offsets) session.Accept(Frame(page, offset));
        var image = session.Compose(out var height);

        // 内容 = 页面 [0, 410 + View - Footer) 行，后面接一份工具栏。
        var contentRows = 410 + View - Footer;
        Assert.Equal(contentRows + Footer, height);
        Assert.Equal(page.AsSpan(0, contentRows * Width * 4).ToArray(), image.AsSpan(0, contentRows * Width * 4).ToArray());
        Assert.Equal(Frame(page, 410).AsSpan((View - Footer) * Width * 4).ToArray(), image.AsSpan(contentRows * Width * 4).ToArray());
        Assert.False(session.CoverageGap);
    }

    [Fact]
    public void FastScrollReportsGapAndRewindRecovers()
    {
        var page = Page(1600);
        var session = new ScrollingCaptureSession(Width, View);
        session.Accept(Frame(page, 0, footer: false));
        Assert.Equal(ScrollingStep.Kept, session.Accept(Frame(page, 60, footer: false)));
        // 一下滚过了一整屏：没有重叠，不能硬接。
        Assert.Equal(ScrollingStep.CoverageGap, session.Accept(Frame(page, 700, footer: false)));
        Assert.True(session.CoverageGap);
        Assert.Equal(View + 60, session.Height);
        // 往回滚到和上一段重叠的位置：断档消失，继续拼。
        var step = session.Accept(Frame(page, 140, footer: false));
        Assert.Contains(step, new[] { ScrollingStep.Kept, ScrollingStep.GapCleared });
        Assert.False(session.CoverageGap);
        session.Accept(Frame(page, 200, footer: false));
        var image = session.Compose(out var height);
        Assert.Equal(200 + View, height);
        Assert.Equal(page.AsSpan(0, height * Width * 4).ToArray(), image);
    }

    [Fact]
    public void IdenticalFramesDoNotGrowAndUpwardScrollIsIgnored()
    {
        var page = Page(1200);
        var session = new ScrollingCaptureSession(Width, View);
        session.Accept(Frame(page, 200, footer: false));
        Assert.Equal(ScrollingStep.Waiting, session.Accept(Frame(page, 200, footer: false)));
        Assert.Equal(ScrollingStep.Waiting, session.Accept(Frame(page, 150, footer: false)));
        Assert.Equal(View, session.Height);
        Assert.Equal(1, session.Strips);
        var (pixels, width, height) = session.Preview(80, 80);
        Assert.Equal(width * height * 4, pixels.Length);
        Assert.True(width <= 80 && height <= 80);
    }

    [Fact]
    public void AlignmentFindsExactShift()
    {
        var page = Page(900);
        var previous = new ScrollingFrameFeatures(Frame(page, 100, footer: false), Width, View);
        var next = new ScrollingFrameFeatures(Frame(page, 163, footer: false), Width, View);
        Assert.Equal(ScrollingAlignment.Down(63), ScrollingOverlap.Align(previous, next).Alignment(View));
        Assert.Equal(ScrollingAlignment.Up(63), ScrollingOverlap.Align(next, previous).Alignment(View));
        Assert.Equal(ScrollingAlignment.Identical, ScrollingOverlap.Align(previous, previous).Alignment(View));
    }

    // ---- 和 mac 端共用的画面 ----

    [Flags]
    private enum Extras
    {
        None = 0, Header = 1,
        /// <summary>第一帧之后才出现的顶栏</summary>
        LateHeader = 2,
        /// <summary>第一帧之后变矮的顶栏</summary>
        ShrinkingHeader = 4,
        GlassHeader = 8, Footer = 16, LateFooter = 32, Sidebar = 64, Video = 128, Button = 256,
        /// <summary>两边的侧栏先跟着页面走，走到 StickyTop 才停住；右栏最外侧只有个别长行有字</summary>
        StickySidebars = 512
    }

    /// <summary>
    /// 合成页面：全部用整数公式画出来，mac 的 PastePlusCoreBehaviorTests 用同样的公式，所以两端比对的是同一组画面。
    /// </summary>
    private sealed class LongPage
    {
        internal const int Width = 384, View = 400, Height = 2_400, HeaderRows = 36, FooterRows = 30, SidebarColumns = 110, StickyTop = 102;
        internal readonly byte[] Bgra = new byte[Width * Height * 4];

        private static int Mix(int a, int b, int c)
        {
            var h = unchecked((uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u ^ (uint)c * 0xC2B2AE3Du);
            h ^= h >> 15;
            h = unchecked(h * 0x2C1B3C6Du);
            h ^= h >> 12;
            h = unchecked(h * 0x297A2D39u);
            return (int)((h ^ (h >> 15)) & 0x7FFFFFFF);
        }

        /// <summary>8 像素宽的“字”：<paramref name="x"/>、<paramref name="y"/> 从这行字的左上角算起。</summary>
        private static bool Ink(int x, int y, int line, int count, int size = 12) =>
            x >= 0 && x < count * 8 && x % 8 < 6 && y >= 0 && y < size && Mix(Mix(line, x / 8, 1) % 64, x % 8 / 2, y / 2) % 4 != 0;

        private static int Triangle(int value, int period)
        {
            var v = value % period;
            return v * 2 < period ? v : period - v;
        }

        private static (int R, int G, int B) Pixel(string kind, int x, int y)
        {
            static (int, int, int) Gray(bool dark, int page = 250) => dark ? (40, 44, 52) : (page, page, page);
            switch (kind)
            {
                case "article" or "blank":
                {
                    if (kind == "blank" && y % 1_000 >= 340) return Gray(false);
                    var line = y / 20;
                    return Gray(line % 9 != 8 && Ink(x - 124, y % 20, line, 10 + Mix(line, 2, 0) % 20));
                }
                case "table" or "rows":
                {
                    var line = y / 28;
                    if (y % 28 == 27) return (214, 214, 220);
                    if (Ink(x - 124, y % 28 - 8, 900, 6) || Ink(x - 290, y % 28 - 8, 901, 5)) return Gray(true);
                    if (kind != "table" || x < 200 || x >= 224) return Gray(false);
                    var column = (x - 200) / 8;
                    var digit = column == 0 ? line / 100 : column == 1 ? line / 10 % 10 : line % 10;
                    int glyphX = (x - 200) % 8, glyphY = y % 28 - 8;
                    return Gray(glyphX < 6 && glyphY >= 0 && glyphY < 12 && Mix(1_000 + digit, glyphX / 2, glyphY / 2) % 2 == 0);
                }
                case "chat":
                {
                    int item = y / 84, seed = Mix(item, 3, 0), size = 5 + seed % 11;
                    var left = seed / 16 % 2 == 0 ? 124 : 368 - size * 8;
                    if (seed / 32 % 4 == 0 || y % 84 < 10 || y % 84 >= 40 || x < left - 8 || x >= left + size * 8 + 8) return Gray(false);
                    return Gray(Ink(x - left, y % 84 - 19, item, size), 222);
                }
                case "code":
                {
                    int line = y / 18, seed = Mix(line, 4, 0);
                    return Gray(line % 7 != 6 && Ink(x - 124 - seed % 5 * 16, y % 18, line, 2 + seed / 8 % 18, 10));
                }
                default:
                {
                    // 渐变上叠着大小不一的明暗块，像照片里的物体。
                    var light = Triangle(x * 2 + y, 620) / 4 + Triangle(y * 3 + 1_200 - x, 910) / 8;
                    var shade = light + Mix(x / 24, y / 17, 7) % 60 + Mix(x / 9, y / 11, 8) % 16;
                    return (30 + shade / 2, 24 + shade, 60 + shade / 3);
                }
            }
        }

        internal LongPage(string kind)
        {
            var index = 0;
            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++, index += 4)
            {
                var (r, g, b) = Pixel(kind, x, y);
                (Bgra[index], Bgra[index + 1], Bgra[index + 2], Bgra[index + 3]) = ((byte)b, (byte)g, (byte)r, 255);
            }
        }

        /// <summary>滚到 <paramref name="top"/> 时的一屏。<paramref name="tick"/> 是第几帧，影响视频内容和中途出现的栏。</summary>
        internal byte[] Frame(int top, Extras extras = Extras.None, int tick = 0)
        {
            var result = Bgra.AsSpan(top * Width * 4, View * Width * 4).ToArray();
            void Set(int x, int y, int value) => result.AsSpan((y * Width + x) * 4, 3).Fill((byte)value);
            if (extras.HasFlag(Extras.Video))
            {
                for (var y = 0; y < View; y++)
                {
                    if ((top + y) % 700 is < 160 or >= 260) continue;
                    for (var x = 200; x < 320; x++) Set(x, y, Mix(x / 8, (top + y) / 8, 50 + tick) % 256);
                }
            }
            if (extras.HasFlag(Extras.Sidebar))
            {
                for (var y = 0; y < View; y++) for (var x = 0; x < SidebarColumns; x++) Set(x, y, Ink(x - 8, y % 24 - 6, 2_000 + y / 24, 9) ? 60 : 236);
            }
            if (extras.HasFlag(Extras.StickySidebars))
            {
                for (var y = 0; y < View; y++)
                {
                    int row = y + Math.Min(top, StickyTop), line = row / 24;
                    for (var x = 0; x < SidebarColumns; x++) Set(x, y, Ink(x - 8, row % 24 - 6, 2_000 + line, 9) ? 60 : 236);
                    for (var x = 288; x < Width; x++) Set(x, y, Ink(x - 296, row % 24 - 6, 2_600 + line, line % 6 == 0 ? 10 : 6) ? 60 : 250);
                }
            }
            var glass = extras.HasFlag(Extras.GlassHeader);
            var header = extras.HasFlag(Extras.Header) || glass || extras.HasFlag(Extras.LateHeader) && tick > 0 ? HeaderRows
                : extras.HasFlag(Extras.ShrinkingHeader) ? (tick > 0 ? HeaderRows / 2 : HeaderRows) : 0;
            for (var y = 0; y < header; y++)
            for (var x = 0; x < Width; x++)
            {
                if (Ink(x - 16, y - header / 3, 3_000, 26)) Set(x, y, 235);
                else if (glass) Set(x, y, (60 * 7 + result[(y * Width + x) * 4 + 2]) / 8);
                else Set(x, y, 45);
            }
            if (extras.HasFlag(Extras.Footer) || extras.HasFlag(Extras.LateFooter) && tick > 0)
            {
                for (var y = 0; y < FooterRows; y++) for (var x = 0; x < Width; x++) Set(x, View - FooterRows + y, Ink(x - 30, y - 9, 4_000, 30) ? 250 : 70);
            }
            if (extras.HasFlag(Extras.Button))
            {
                for (var y = 0; y < 32; y++) for (var x = 0; x < 32; x++) if ((x - 16) * (x - 16) + (y - 16) * (y - 16) < 256) Set(Width - 48 + x, View - 90 + y, 90);
            }
            return result;
        }

        /// <summary>从 <paramref name="start"/> 拼到 <paramref name="end"/>（最后一屏的顶部）应有的样子：顶栏只在最上面，底栏只在最下面。</summary>
        internal byte[] Ideal(int start, int end, Extras extras)
        {
            var result = Bgra.AsSpan(start * Width * 4, (end + View - start) * Width * 4).ToArray();
            if ((extras & (Extras.Header | Extras.GlassHeader | Extras.ShrinkingHeader)) != 0) Frame(start, extras).AsSpan(0, HeaderRows * Width * 4).CopyTo(result);
            if ((extras & (Extras.Footer | Extras.LateFooter)) != 0)
            {
                Frame(end, extras, 1).AsSpan((View - FooterRows) * Width * 4).CopyTo(result.AsSpan(result.Length - FooterRows * Width * 4));
            }
            return result;
        }

        /// <summary>隔 7 个像素取一个的 32 位 FNV-1a，只看颜色。证明两端比对的是同一组画面。</summary>
        internal static string Hash(byte[] bgra)
        {
            var hash = 2_166_136_261u;
            for (var pixel = 0; pixel < bgra.Length; pixel += 28)
            for (var channel = 2; channel >= 0; channel--)
            {
                hash = unchecked((hash ^ bgra[pixel + channel]) * 16_777_619u);
            }
            return hash.ToString("x");
        }
    }

    /// <summary>
    /// 每行：页面、附加元素、起点、位移 | 结果位移（gap 表示对不上）、底部没动的行数、顶栏、底栏、后一帧的校验值。
    /// mac 的 PastePlusCoreBehaviorTests 里有同一张表，改一边必须同时改另一边。
    /// </summary>
    private const string Vectors = """
        article - 100 0 | 0 0 0 0 462339a7
        article - 100 1 | 1 0 0 0 e916945f
        article - 100 2 | 2 0 0 0 92ccbeed
        article - 100 3 | 3 0 0 0 7c1b3e7d
        article - 100 5 | 5 0 0 0 9c5b62d
        article - 100 60 | 60 0 0 0 1d76073d
        article - 100 237 | 237 0 0 0 9e13c3e5
        article - 100 336 | 336 0 0 0 54ed2807
        article - 100 337 | gap 0 0 0 632f6405
        article - 100 1200 | gap 0 0 0 ff4c5c4d
        article - 900 -60 | -60 0 0 0 1ccb1025
        article - 900 -300 | -300 0 0 0 a3ae5ca5
        article - 900 -340 | gap 0 0 0 7e38a33d
        article header 100 60 | 60 0 40 0 1849c19e
        article header 100 260 | 260 0 40 0 f9dd839c
        article header 100 700 | gap 0 40 0 9e1ebb8a
        article header+footer 100 60 | 60 30 40 30 889972ee
        article header+footer 100 260 | 260 30 40 30 55d6e97c
        article header+footer 100 900 | gap 0 40 30 1bc19ed8
        article header+footer 900 -200 | -200 30 40 30 62974652
        article lateHeader 100 60 | 60 0 0 0 1849c19e
        article shrinkingHeader 100 60 | 60 0 0 0 163e74fb
        article lateFooter 100 60 | 60 0 0 0 20eeea75
        article glassHeader 100 60 | 60 0 40 0 cc687992
        article glassHeader 100 200 | 200 0 40 0 af2b3e2e
        article sidebar 100 60 | 60 0 0 0 6374f88d
        article sidebar 100 230 | 230 0 0 0 9c65114d
        article sidebar 100 800 | gap 0 0 0 4fdc0afd
        article stickySidebars 100 40 | 40 0 0 0 7defba85
        article stickySidebars 100 90 | 90 0 0 0 b7aaba57
        article video 100 0 | 0 0 60 240 f26393d4
        article video 100 30 | 30 0 0 0 117a82ed
        article video 100 640 | gap 0 0 0 9bc43b17
        article button 100 45 | 45 0 0 0 12ac8d55
        table - 100 1 | 1 0 0 0 8ac32415
        table - 100 2 | 2 0 0 0 ea42ec9f
        table - 100 10 | 10 0 0 0 bfa7de5b
        table - 100 56 | 56 0 0 0 1b0a764d
        table - 100 140 | 140 0 0 0 1bf56ced
        table - 100 300 | 300 0 0 0 1d596cef
        table - 100 560 | gap 0 0 0 657b18c7
        table header+footer 100 84 | 84 32 48 32 abea6d36
        table header+footer 100 1120 | gap 0 48 32 430c8f94
        rows - 100 60 | gap 0 0 0 4aaeca3
        chat - 100 30 | 30 0 0 0 b2b5f905
        chat - 100 90 | 90 49 0 49 e2552065
        chat - 100 588 | gap 0 0 49 1d1c35ff
        chat header+footer 200 40 | 40 30 36 30 eb273e6
        code - 100 54 | 54 0 0 0 bd1d0f9d
        code - 100 250 | 250 0 0 0 813db4af
        code header 100 90 | 90 0 44 0 3bee3222
        code header 100 756 | gap 0 44 0 cb44030c
        code button 200 40 | 40 0 0 0 beade095
        blank - 100 60 | 60 0 0 0 72582a4d
        blank - 100 150 | 150 0 0 0 3a57d105
        blank - 100 1000 | gap 0 0 0 f68f9195
        blank header 280 90 | gap 0 40 0 ebd018de
        photo - 100 7 | 7 80 14 80 f48e347e
        photo - 100 90 | 90 0 0 0 e5ed33b3
        photo - 100 280 | 280 0 0 0 d40c474a
        photo - 100 910 | gap 0 0 0 106eea98
        photo header 100 60 | 60 0 36 0 e0a0433e
        photo footer 100 60 | 60 30 0 30 d4985d4c
        """;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LongPage> Pages = new();
    private static LongPage PageOf(string kind) => Pages.GetOrAdd(kind, name => new LongPage(name));

    [Fact]
    public void AlignmentMatchesSharedVectors()
    {
        var expected = Vectors.ReplaceLineEndings("\n").Split('\n');
        var actual = new List<string>();
        foreach (var line in expected)
        {
            var input = line.Split(" | ")[0];
            var fields = input.Split(' ');
            var extras = fields[1] == "-" ? Extras.None : Enum.Parse<Extras>(fields[1].Replace('+', ','), ignoreCase: true);
            int top = int.Parse(fields[2]), shift = int.Parse(fields[3]);
            var next = PageOf(fields[0]).Frame(top + shift, extras, tick: 1);
            var match = ScrollingOverlap.Align(
                new ScrollingFrameFeatures(PageOf(fields[0]).Frame(top, extras), LongPage.Width, LongPage.View),
                new ScrollingFrameFeatures(next, LongPage.Width, LongPage.View));
            // 没有重叠时必须报缺口；有重叠时要么算对，要么报缺口。
            if (Math.Abs(shift) > ScrollingCapturePolicy.MaximumShift(LongPage.View)) Assert.Null(match.Shift);
            else Assert.True(match.Shift is null || match.Shift == shift, $"{line}: got {match.Shift}");
            actual.Add($"{input} | {match.Shift?.ToString() ?? "gap"} {match.FooterRows} {match.Bars.Top} {match.Bars.Bottom} {LongPage.Hash(next)}");
        }
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ComposeAndDisposeReleaseStripsAndStopAccepting()
    {
        var page = PageOf("article");
        var stitched = Stitch("article", Extras.Footer, [100, 200, 300]).Session;
        Assert.Equal(page.Ideal(100, 300, Extras.Footer), stitched.Compose(out var height));
        Assert.Equal(LongPage.View + 200, height);
        // 条带已经放掉：不再接画面，也没有第二份成品。
        Assert.Equal(ScrollingStep.Waiting, stitched.Accept(page.Frame(400, Extras.Footer)));
        Assert.Empty(stitched.Compose(out height));
        Assert.Equal(0, height);

        var cancelled = Stitch("article", Extras.Footer, [100, 200]).Session;
        cancelled.Dispose();
        cancelled.Dispose();
        Assert.Equal(ScrollingStep.Waiting, cancelled.Accept(page.Frame(300, Extras.Footer)));
    }

    private static (ScrollingStep[] Steps, ScrollingCaptureSession Session) Stitch(string kind, Extras extras, int[] tops, int maximumHeight = ScrollingCapturePolicy.MaxOutputHeight)
    {
        var session = new ScrollingCaptureSession(LongPage.Width, LongPage.View, maximumHeight);
        return (tops.Select((top, tick) => session.Accept(PageOf(kind).Frame(top, extras, tick))).ToArray(), session);
    }

    [Theory]
    [InlineData("article", "None")]
    [InlineData("article", "Header")]
    [InlineData("article", "Header, Footer")]
    [InlineData("article", "LateHeader")]
    [InlineData("article", "ShrinkingHeader")]
    [InlineData("article", "LateFooter")]
    [InlineData("article", "Sidebar")]
    [InlineData("article", "Sidebar, Header, Footer")]
    [InlineData("table", "None")]
    [InlineData("table", "Header, Footer")]
    [InlineData("code", "Header")]
    [InlineData("photo", "Footer")]
    public void StitchesEachPageTypeExactly(string kind, string names)
    {
        var extras = Enum.Parse<Extras>(names);
        var (steps, session) = Stitch(kind, extras, [100, 112, 150, 300, 304, 520, 700, 742]);
        Assert.DoesNotContain(ScrollingStep.CoverageGap, steps);
        var image = session.Compose(out var height);
        var ideal = PageOf(kind).Ideal(100, 742, extras);
        Assert.Equal(ideal.Length / LongPage.Width / 4, height);
        // 侧栏停在每一屏的同一位置，只能比较右边的内容。
        var from = extras.HasFlag(Extras.Sidebar) ? LongPage.SidebarColumns * 4 : 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * LongPage.Width * 4;
            Assert.True(image.AsSpan(row + from, LongPage.Width * 4 - from).SequenceEqual(ideal.AsSpan(row + from, LongPage.Width * 4 - from)), $"row {y} differs");
        }
    }

    [Theory]
    [InlineData("chat", "Header")]
    [InlineData("article", "Video")]
    [InlineData("code", "Button")]
    [InlineData("article", "GlassHeader")]
    public void SparseAnimatedAndFloatingContentKeepsExactHeight(string kind, string names)
    {
        var (steps, session) = Stitch(kind, Enum.Parse<Extras>(names), [200, 212, 240, 262, 300, 340, 378, 420]);
        Assert.DoesNotContain(ScrollingStep.CoverageGap, steps);
        Assert.Equal(LongPage.View + 220, session.Height);
        session.Compose(out var height);
        Assert.Equal(session.Height, height);
    }

    [Theory]
    [InlineData("article")]
    [InlineData("table")]
    [InlineData("chat")]
    [InlineData("code")]
    [InlineData("photo")]
    public void JumpPastTheOverlapReportsGapAndRecovers(string kind)
    {
        foreach (var extras in new[] { Extras.Header, Extras.Header | Extras.Footer, Extras.Sidebar })
        {
            var (steps, session) = Stitch(kind, extras, [100, 700, 160, 200]);
            Assert.Equal([ScrollingStep.Kept, ScrollingStep.CoverageGap, ScrollingStep.Kept, ScrollingStep.Kept], steps);
            Assert.Equal(LongPage.View + 100, session.Height);
            Assert.False(session.CoverageGap);
        }
    }

    [Fact]
    public void UndecidablePagesReportGapInsteadOfGuessing()
    {
        // 每一行都一样的表格、滚过大片空白：分不清移动了多少，必须提示。
        Assert.Equal([ScrollingStep.Kept, ScrollingStep.CoverageGap], Stitch("rows", Extras.None, [100, 160]).Steps);
        Assert.Equal([ScrollingStep.Kept, ScrollingStep.CoverageGap], Stitch("blank", Extras.Header, [100, 500]).Steps);
        // 纯色画面不能被当作没滚动。
        var session = new ScrollingCaptureSession(LongPage.Width, LongPage.View);
        var start = PageOf("article").Frame(100);
        session.Accept(start);
        var solid = new byte[LongPage.Width * LongPage.View * 4];
        for (var index = 0; index < solid.Length; index += 4) (solid[index], solid[index + 1], solid[index + 2], solid[index + 3]) = (30, 200, 10, 255);
        Assert.Equal(ScrollingStep.CoverageGap, session.Accept(solid));
        Assert.Equal(ScrollingStep.Waiting, session.Accept(solid));
        Assert.Equal(LongPage.View, session.Height);
        Assert.Equal(ScrollingStep.GapCleared, session.Accept(start));
    }

    [Fact]
    public void RewindCreepAndPausedVideoNeitherGrowNorWarn()
    {
        // 向上回滚：不动已拼内容，翻回去多远都不误报；回到原处以后接着拼。
        var (steps, session) = Stitch("article", Extras.Header, [900, 960, 800, 600, 400, 200, 400, 600, 800, 960, 1_000]);
        Assert.Equal([ScrollingStep.Kept, ScrollingStep.Kept, .. Enumerable.Repeat(ScrollingStep.Waiting, 8), ScrollingStep.Kept], steps);
        Assert.Equal(PageOf("article").Ideal(900, 1_000, Extras.Header), session.Compose(out _));

        // 小于 1%（400 行里是 4 行）的移动先攒着，不会每帧丢几行。
        (steps, session) = Stitch("article", Extras.None, Enumerable.Range(100, 13).ToArray());
        Assert.Equal(4, steps.Count(step => step == ScrollingStep.Kept));
        Assert.Equal(PageOf("article").Ideal(100, 112, Extras.None), session.Compose(out _));

        // 页面停着、视频在放：不算滚动，也不算缺口。
        (steps, session) = Stitch("article", Extras.Video, [100, 100, 100, 130, 130, 130]);
        Assert.DoesNotContain(ScrollingStep.CoverageGap, steps);
        Assert.Equal(LongPage.View + 30, session.Height);
    }

    [Fact]
    public void HeightLimitKeepsTheFirstNewRowsAndThenStaysQuiet()
    {
        const int limit = LongPage.View + 150;
        var (steps, session) = Stitch("article", Extras.Footer, [0, 100, 200, 300, 1_500], limit);
        Assert.Equal([ScrollingStep.Kept, ScrollingStep.Kept, ScrollingStep.Limit, ScrollingStep.Waiting, ScrollingStep.Waiting], steps);
        Assert.True(session.Truncated);
        Assert.False(session.CoverageGap);
        var image = session.Compose(out var height);
        Assert.Equal(limit, height);
        var content = (limit - LongPage.FooterRows) * LongPage.Width * 4;
        Assert.True(image.AsSpan(0, content).SequenceEqual(PageOf("article").Bgra.AsSpan(0, content)));
    }
}
