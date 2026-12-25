using System.Text;
using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

/// <summary>
/// 长截图独立场景测试：从用户视角覆盖典型页面结构与滚动手法。
/// 核心不变量只有两条：最终长图与原页面逐行一致；或明确报告内容缺口（CoverageGap）。
/// 绝不允许悄悄漏行、重复行、把固定顶栏/底栏拼进正文，或滚动了却毫无反应也不提示。
/// 与 macOS 端 Sources/PastePlusCoreBehaviorTests/ScrollingCaptureScenarioTests.swift
/// 使用同一个确定性伪随机生成器与相同页面参数，生成逐像素一致的测试画面。
/// </summary>
public sealed class ScrollingCaptureScenarioTests
{
    private const int DefaultWidth = 160;
    private const int DefaultViewHeight = 240;

    // MARK: - Deterministic PRNG & RGB->BGRA Canvas (bit-identical with Swift)

    private struct DeterministicRng(ulong seed)
    {
        private ulong _state = seed;

        public ulong NextUInt64()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                var z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public int NextInt(int bound) => (int)(NextUInt64() % (ulong)bound);
        public int NextRange(int minInclusive, int maxExclusive) => minInclusive + NextInt(maxExclusive - minInclusive);
        public byte NextByte(int minInclusive, int maxExclusive) => (byte)NextRange(minInclusive, maxExclusive);
    }

    private readonly record struct Rgb(byte R, byte G, byte B);

    private readonly record struct PixelRect(int X, int Y, int Width, int Height)
    {
        public bool Contains(int x, int y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
    }

    private sealed class PixelCanvas
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Bgra { get; }

        public PixelCanvas(int width, int height, Rgb background)
        {
            Width = width;
            Height = height;
            Bgra = new byte[checked(width * height * 4)];
            FillRect(0, 0, width, height, background);
        }

        public void SetPixel(int x, int y, Rgb color)
        {
            if (x < 0 || x >= Width || y < 0 || y >= Height) return;
            var i = (y * Width + x) * 4;
            Bgra[i] = color.B;
            Bgra[i + 1] = color.G;
            Bgra[i + 2] = color.R;
            Bgra[i + 3] = 255;
        }

        public void FillRect(int x, int y, int w, int h, Rgb color)
        {
            var x0 = Math.Max(0, x);
            var y0 = Math.Max(0, y);
            var x1 = Math.Min(Width, x + w);
            var y1 = Math.Min(Height, y + h);
            for (var py = y0; py < y1; py++)
            {
                var rowBase = py * Width * 4;
                for (var px = x0; px < x1; px++)
                {
                    var i = rowBase + px * 4;
                    Bgra[i] = color.B;
                    Bgra[i + 1] = color.G;
                    Bgra[i + 2] = color.R;
                    Bgra[i + 3] = 255;
                }
            }
        }

        public void DrawTextLine(int x, int y, int width, int height, Rgb ink, int seedPhase)
        {
            var x0 = Math.Max(0, x);
            var y0 = Math.Max(0, y);
            var x1 = Math.Min(Width, x + width);
            var y1 = Math.Min(Height, y + height);
            for (var py = y0; py < y1; py++)
            {
                var localY = py - y;
                for (var px = x0; px < x1; px++)
                {
                    var localX = px - x;
                    // Word gaps + glyph-like stroke modulation so every line has rich horizontal texture.
                    var inWordGap = ((localX + seedPhase) % 19) >= 16;
                    var stroke = ((localX * 5 + localY * 3 + seedPhase) % 7) != 0;
                    if (!inWordGap && stroke)
                    {
                        SetPixel(px, py, ink);
                    }
                }
            }
        }

        public void DrawCircle(int cx, int cy, int radius, Rgb color)
        {
            var r2 = radius * radius;
            for (var dy = -radius; dy <= radius; dy++)
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy <= r2)
                    SetPixel(cx + dx, cy + dy, color);
            }
        }

        public void BlitRowsFrom(PixelCanvas source, int srcY, int dstY, int rowCount)
        {
            var count = Math.Min(rowCount, Math.Min(source.Height - srcY, Height - dstY));
            if (count <= 0) return;
            Buffer.BlockCopy(
                source.Bgra,
                srcY * source.Width * 4,
                Bgra,
                dstY * Width * 4,
                count * Width * 4);
        }

        public void BlitRectFrom(PixelCanvas source, int srcX, int srcY, int dstX, int dstY, int w, int h)
        {
            for (var dy = 0; dy < h; dy++)
            {
                var sy = srcY + dy;
                var ty = dstY + dy;
                if (sy < 0 || sy >= source.Height || ty < 0 || ty >= Height) continue;
                for (var dx = 0; dx < w; dx++)
                {
                    var sx = srcX + dx;
                    var tx = dstX + dx;
                    if (sx < 0 || sx >= source.Width || tx < 0 || tx >= Width) continue;
                    var si = (sy * source.Width + sx) * 4;
                    var ti = (ty * Width + tx) * 4;
                    Bgra[ti] = source.Bgra[si];
                    Bgra[ti + 1] = source.Bgra[si + 1];
                    Bgra[ti + 2] = source.Bgra[si + 2];
                    Bgra[ti + 3] = 255;
                }
            }
        }

        public PixelCanvas SliceRows(int startY, int rowCount)
        {
            var outCanvas = new PixelCanvas(Width, rowCount, new Rgb(0, 0, 0));
            outCanvas.BlitRowsFrom(this, startY, 0, rowCount);
            return outCanvas;
        }
    }

    // MARK: - Deterministic Page & Chrome Builders

    private static PixelCanvas BuildArticlePage(int width, int height, ulong seed, bool darkTheme, int leftMargin = 8)
    {
        var rng = new DeterministicRng(seed);
        var bg = darkTheme ? new Rgb(22, 24, 30) : new Rgb(248, 249, 251);
        var cardBg = darkTheme ? new Rgb(32, 36, 46) : new Rgb(236, 240, 246);
        var divider = darkTheme ? new Rgb(54, 60, 74) : new Rgb(212, 218, 228);
        var canvas = new PixelCanvas(width, height, bg);

        var y = 6;
        var blockIndex = 0;
        var contentWidth = width - leftMargin - 8;
        while (y < height - 6)
        {
            var kind = rng.NextInt(10);
            if (kind == 0 && y + 48 < height)
            {
                // Embedded chart / media card with unique gradient + diagonal pattern
                var h = rng.NextRange(34, 56);
                var cardX = leftMargin + rng.NextRange(0, Math.Max(1, contentWidth / 6));
                var cardW = Math.Max(32, contentWidth - (cardX - leftMargin) - rng.NextRange(0, 12));
                var phase = rng.NextInt(500);
                var baseR = darkTheme ? rng.NextRange(40, 130) : rng.NextRange(70, 190);
                var baseG = darkTheme ? rng.NextRange(50, 150) : rng.NextRange(80, 200);
                var baseB = darkTheme ? rng.NextRange(70, 180) : rng.NextRange(90, 215);
                for (var py = 0; py < h && y + py < height; py++)
                for (var px = 0; px < cardW; px++)
                {
                    var r = (byte)((baseR + px * 3 + py * 2 + phase) % 256);
                    var g = (byte)((baseG + py * 5 + (px ^ py) + phase) % 256);
                    var b = (byte)((baseB + px * 2 + py * 4 + phase) % 256);
                    canvas.SetPixel(cardX + px, y + py, new Rgb(r, g, b));
                }
                y += h + rng.NextRange(8, 14);
            }
            else if (kind == 1 && y + 26 < height)
            {
                // Section heading with accent pill
                var accent = darkTheme
                    ? new Rgb(rng.NextByte(110, 230), rng.NextByte(130, 240), rng.NextByte(180, 255))
                    : new Rgb(rng.NextByte(20, 110), rng.NextByte(50, 140), rng.NextByte(130, 220));
                canvas.FillRect(leftMargin, y, 4, 12, accent);
                var headingW = rng.NextRange(Math.Max(24, contentWidth / 3), Math.Max(25, contentWidth - 4));
                var headingInk = darkTheme ? new Rgb(232, 236, 244) : new Rgb(24, 28, 36);
                canvas.DrawTextLine(leftMargin + 8, y + 2, headingW - 8, 8, headingInk, blockIndex * 13 + rng.NextInt(97));
                canvas.FillRect(leftMargin, y + 16, contentWidth, 1, divider);
                y += 22;
            }
            else if (kind == 2 && y + 30 < height)
            {
                // Callout / quote block
                var h = rng.NextRange(22, 34);
                canvas.FillRect(leftMargin, y, contentWidth, h, cardBg);
                canvas.FillRect(leftMargin, y, 3, h, darkTheme ? new Rgb(120, 170, 255) : new Rgb(48, 108, 210));
                var ink = darkTheme
                    ? new Rgb(rng.NextByte(175, 225), rng.NextByte(180, 230), rng.NextByte(190, 240))
                    : new Rgb(rng.NextByte(40, 85), rng.NextByte(45, 90), rng.NextByte(55, 105));
                canvas.DrawTextLine(leftMargin + 8, y + 5, Math.Max(20, contentWidth - 18 - rng.NextInt(20)), 5, ink, rng.NextInt(300));
                canvas.DrawTextLine(leftMargin + 8, y + 14, Math.Max(16, contentWidth - 24 - rng.NextInt(26)), 5, ink, rng.NextInt(300));
                y += h + 7;
            }
            else
            {
                // Normal text line
                var lineH = rng.NextRange(5, 8);
                var indent = rng.NextInt(5) == 0 ? 10 : 0;
                var maxW = Math.Max(16, contentWidth - indent);
                var lineW = rng.NextRange(Math.Max(12, maxW / 3), maxW + 1);
                var ink = darkTheme
                    ? new Rgb(rng.NextByte(180, 235), rng.NextByte(185, 238), rng.NextByte(195, 245))
                    : new Rgb(rng.NextByte(25, 95), rng.NextByte(28, 98), rng.NextByte(35, 108));
                canvas.DrawTextLine(leftMargin + indent, y, lineW, lineH, ink, blockIndex * 17 + rng.NextInt(251));
                y += lineH + rng.NextRange(5, 10);
            }
            blockIndex++;
        }

        return canvas;
    }

    private static PixelCanvas BuildDarkHeader(int width, int height, ulong seed)
    {
        var rng = new DeterministicRng(seed);
        var header = new PixelCanvas(width, height, new Rgb(24, 28, 38));
        // Brand circle + title + nav pills + bottom hairline
        header.DrawCircle(14, height / 2, Math.Min(6, height / 4), new Rgb(76, 154, 255));
        header.DrawTextLine(26, height / 2 - 3, 38, 6, new Rgb(236, 240, 248), rng.NextInt(100));
        header.FillRect(width - 54, height / 2 - 5, 28, 10, new Rgb(44, 52, 68));
        header.DrawTextLine(width - 50, height / 2 - 2, 20, 4, new Rgb(170, 182, 200), rng.NextInt(100));
        header.FillRect(width - 20, height / 2 - 5, 12, 10, new Rgb(62, 128, 240));
        header.FillRect(0, height - 2, width, 2, new Rgb(66, 76, 98));
        return header;
    }

    private static PixelCanvas BuildBottomInputBar(int width, int height, bool darkTheme)
    {
        var bg = darkTheme ? new Rgb(28, 32, 42) : new Rgb(238, 241, 246);
        var border = darkTheme ? new Rgb(64, 72, 90) : new Rgb(192, 199, 212);
        var fieldBg = darkTheme ? new Rgb(18, 20, 28) : new Rgb(255, 255, 255);
        var placeholder = darkTheme ? new Rgb(118, 128, 148) : new Rgb(142, 150, 165);
        var bar = new PixelCanvas(width, height, bg);
        bar.FillRect(0, 0, width, 2, border);
        bar.FillRect(8, 7, width - 46, height - 14, border);
        bar.FillRect(9, 8, width - 48, height - 16, fieldBg);
        bar.DrawTextLine(14, height / 2 - 2, Math.Max(20, width - 76), 4, placeholder, 42);
        bar.FillRect(width - 32, 8, 24, height - 16, new Rgb(48, 124, 246));
        bar.DrawTextLine(width - 27, height / 2 - 2, 14, 4, new Rgb(245, 248, 255), 7);
        return bar;
    }

    private static PixelCanvas BuildSidebar(int width, int height, bool darkTheme, ulong seed)
    {
        var rng = new DeterministicRng(seed);
        var bg = darkTheme ? new Rgb(26, 30, 40) : new Rgb(232, 236, 244);
        var border = darkTheme ? new Rgb(56, 64, 80) : new Rgb(196, 204, 218);
        var sidebar = new PixelCanvas(width, height, bg);
        sidebar.FillRect(width - 2, 0, 2, height, border);

        var y = 10;
        var item = 0;
        while (y + 18 < height)
        {
            var iconColor = new Rgb(rng.NextByte(60, 210), rng.NextByte(80, 220), rng.NextByte(100, 240));
            if (width <= 36)
            {
                // Narrow icon rail
                sidebar.FillRect(6, y, width - 14, 12, iconColor);
            }
            else
            {
                // Wide navigation panel with active highlight, icon, text, badge
                if (item == 2)
                {
                    sidebar.FillRect(4, y - 2, width - 10, 16, darkTheme ? new Rgb(45, 58, 86) : new Rgb(208, 222, 246));
                }
                sidebar.DrawCircle(12, y + 6, 4, iconColor);
                var labelInk = darkTheme ? new Rgb(205, 214, 228) : new Rgb(42, 50, 66);
                var labelW = Math.Max(12, width - 38 - rng.NextInt(14));
                sidebar.DrawTextLine(20, y + 3, labelW, 5, labelInk, item * 23 + rng.NextInt(40));
                sidebar.FillRect(width - 14, y + 3, 8, 6, darkTheme ? new Rgb(70, 80, 102) : new Rgb(186, 196, 214));
            }
            y += 22;
            item++;
        }
        return sidebar;
    }

    private static PixelCanvas BuildUniformTablePage(int width, int height, int rowHeight, ulong seed)
    {
        var rng = new DeterministicRng(seed);
        var page = new PixelCanvas(width, height, new Rgb(250, 251, 253));
        var evenBg = new Rgb(250, 251, 253);
        var oddBg = new Rgb(242, 245, 250);
        var grid = new Rgb(216, 222, 232);
        var textInk = new Rgb(42, 48, 62);
        var col1 = 36;
        var col2 = 96;
        var col3 = 128;

        for (var rowIdx = 0; rowIdx * rowHeight < height; rowIdx++)
        {
            var y = rowIdx * rowHeight;
            var h = Math.Min(rowHeight, height - y);
            page.FillRect(0, y, width, h, (rowIdx % 2 == 0) ? evenBg : oddBg);
            page.FillRect(0, y + h - 1, width, 1, grid);
            page.FillRect(col1, y, 1, h, grid);
            page.FillRect(col2, y, 1, h, grid);
            page.FillRect(col3, y, 1, h, grid);

            if (h < 12) continue;

            // Column 0: shared prefix + compact unique row index bit pattern
            page.FillRect(6, y + 7, 16, 6, new Rgb(90, 100, 120));
            for (var bit = 0; bit < 6; bit++)
            {
                if (((rowIdx >> bit) & 1) != 0)
                {
                    page.FillRect(23 + bit * 2, y + 7, 2, 6, new Rgb(42, 68, 128));
                }
            }

            // Column 1: mostly identical label across rows, only a short unique suffix
            page.DrawTextLine(col1 + 5, y + 7, 42, 6, textInk, 100);
            var tailW = rng.NextRange(6, 12);
            page.DrawTextLine(col1 + 48, y + 7, tailW, 6, textInk, rowIdx * 29 + rng.NextInt(113));

            // Column 2: mostly same status pill across consecutive rows (occasional variation)
            var statusKind = (rowIdx % 7 == 0) ? 1 : ((rowIdx % 11 == 0) ? 2 : 0);
            var pillColor = statusKind switch
            {
                0 => new Rgb(62, 152, 104),
                1 => new Rgb(218, 152, 46),
                _ => new Rgb(204, 78, 82)
            };
            page.FillRect(col2 + 6, y + 7, 18, 6, pillColor);

            // Column 3: shared currency/unit prefix + compact unique digits
            page.DrawTextLine(col3 + 4, y + 7, 10, 6, new Rgb(55, 65, 85), 77);
            var numW = rng.NextRange(6, 14);
            page.DrawTextLine(col3 + 16, y + 7, numW, 6, new Rgb(55, 65, 85), rowIdx * 37 + rng.NextInt(89));
        }

        return page;
    }

    private static PixelCanvas BuildIdenticalRepeatingRowsPage(int width, int height, int introHeight, int rowHeight, ulong seed)
    {
        var page = new PixelCanvas(width, height, new Rgb(246, 248, 250));
        // Unique intro at [0, introHeight)
        var intro = BuildArticlePage(width, introHeight, seed, darkTheme: false);
        page.BlitRowsFrom(intro, 0, 0, introHeight);

        // Single 20px rich row template repeated identically for the rest of the page
        var template = new PixelCanvas(width, rowHeight, new Rgb(244, 246, 250));
        template.FillRect(0, rowHeight - 1, width, 1, new Rgb(204, 210, 222));
        template.DrawCircle(14, rowHeight / 2, 5, new Rgb(78, 132, 220));
        template.DrawTextLine(26, 5, 72, 4, new Rgb(42, 48, 60), 19);
        template.DrawTextLine(26, 11, 54, 4, new Rgb(110, 118, 134), 31);
        template.FillRect(width - 34, 5, 24, 10, new Rgb(218, 226, 240));

        for (var y = introHeight; y < height; y += rowHeight)
        {
            page.BlitRowsFrom(template, 0, y, Math.Min(rowHeight, height - y));
        }

        return page;
    }

    private static PixelCanvas BuildSparseChatPage(int width, int height, ulong seed, bool darkTheme)
    {
        var rng = new DeterministicRng(seed);
        var bg = darkTheme ? new Rgb(20, 22, 28) : new Rgb(245, 247, 250);
        var incomingBg = darkTheme ? new Rgb(40, 44, 56) : new Rgb(228, 232, 240);
        var outgoingBg = darkTheme ? new Rgb(36, 92, 180) : new Rgb(56, 132, 246);
        var incomingInk = darkTheme ? new Rgb(224, 230, 240) : new Rgb(34, 40, 52);
        var outgoingInk = new Rgb(244, 248, 255);
        var page = new PixelCanvas(width, height, bg);

        var y = 14;
        var msg = 0;
        while (y + 30 < height)
        {
            var outgoing = (msg % 3 == 1) || (rng.NextInt(2) == 1);
            var lines = rng.NextRange(1, 4);
            var bubbleW = rng.NextRange(44, 96);
            var bubbleH = 8 + lines * 8;
            var bubbleX = outgoing ? (width - 10 - bubbleW) : 24;

            if (!outgoing)
            {
                var avatar = new Rgb(rng.NextByte(70, 210), rng.NextByte(70, 210), rng.NextByte(90, 220));
                page.DrawCircle(12, y + 8, 6, avatar);
            }

            page.FillRect(bubbleX, y, bubbleW, bubbleH, outgoing ? outgoingBg : incomingBg);
            for (var l = 0; l < lines; l++)
            {
                var lw = Math.Max(14, bubbleW - 12 - rng.NextInt(Math.Max(1, bubbleW / 4)));
                page.DrawTextLine(
                    bubbleX + 6,
                    y + 5 + l * 8,
                    lw,
                    4,
                    outgoing ? outgoingInk : incomingInk,
                    msg * 31 + l * 17 + rng.NextInt(97));
            }

            // Generous empty gap between bubbles to stress sparse vertical content
            y += bubbleH + rng.NextRange(22, 38);
            msg++;
        }

        return page;
    }

    private static PixelCanvas BuildLargeBlankPage(int width, int height, int blankStart, int blankHeight, ulong seed)
    {
        var bg = new Rgb(248, 249, 251);
        var page = BuildArticlePage(width, height, seed, darkTheme: false);
        page.FillRect(0, blankStart, width, blankHeight, bg);
        return page;
    }

    private static PixelCanvas BuildCodePage(int width, int height, ulong seed)
    {
        var rng = new DeterministicRng(seed);
        var bg = new Rgb(24, 26, 34);
        var gutterBg = new Rgb(30, 33, 43);
        var gutterBorder = new Rgb(50, 56, 70);
        var gutterW = 26;
        var page = new PixelCanvas(width, height, bg);
        page.FillRect(0, 0, gutterW, height, gutterBg);
        page.FillRect(gutterW, 0, 1, height, gutterBorder);

        var palette = new[]
        {
            new Rgb(198, 120, 221), // keyword purple
            new Rgb(97, 175, 239),  // function blue
            new Rgb(152, 195, 121), // string green
            new Rgb(229, 192, 123), // type yellow
            new Rgb(171, 178, 191), // identifier
            new Rgb(102, 112, 130)  // comment
        };

        var lineH = 14;
        for (var line = 0; line * lineH < height - 4; line++)
        {
            var y = line * lineH + 3;
            // Unique binary line-number glyph in gutter
            for (var bit = 0; bit < 7; bit++)
            {
                if ((((line + 1) >> bit) & 1) != 0)
                {
                    page.FillRect(4 + bit * 3, y + 1, 2, 6, new Rgb(118, 128, 150));
                }
            }

            if (line % 9 == 8) continue; // occasional blank line between code blocks

            var indent = (rng.NextInt(4)) * 8;
            var x = gutterW + 6 + indent;
            var tokens = rng.NextRange(2, 6);
            for (var t = 0; t < tokens && x + 10 < width - 6; t++)
            {
                var tokenW = rng.NextRange(8, Math.Min(34, width - 6 - x + 1));
                var color = palette[rng.NextInt(palette.Length)];
                page.DrawTextLine(x, y + 1, tokenW, 6, color, line * 41 + t * 13 + rng.NextInt(61));
                x += tokenW + 5;
            }
        }

        return page;
    }

    // MARK: - Viewport Renderers & Animation Overlay

    private static byte[] RenderPlainViewport(PixelCanvas page, int offset, int viewHeight)
        => page.SliceRows(offset, viewHeight).Bgra;

    private static byte[] RenderFixedHeaderViewport(PixelCanvas page, PixelCanvas header, int offset, int viewHeight)
    {
        var frame = page.SliceRows(offset, viewHeight);
        frame.BlitRowsFrom(header, 0, 0, header.Height);
        return frame.Bgra;
    }

    private static byte[] RenderDelayedStickyViewport(PixelCanvas page, PixelCanvas stickyNav, int stickAtOffset, int offset, int viewHeight)
    {
        var frame = page.SliceRows(offset, viewHeight);
        if (offset >= stickAtOffset)
        {
            frame.BlitRowsFrom(stickyNav, 0, 0, stickyNav.Height);
        }
        return frame.Bgra;
    }

    private static byte[] RenderShrinkingHeaderViewport(PixelCanvas page, PixelCanvas tallHeader, PixelCanvas shortHeader, int shrinkAtOffset, int offset, int viewHeight)
    {
        var frame = page.SliceRows(offset, viewHeight);
        var active = offset >= shrinkAtOffset ? shortHeader : tallHeader;
        frame.BlitRowsFrom(active, 0, 0, active.Height);
        return frame.Bgra;
    }

    private static byte[] RenderFixedFooterViewport(PixelCanvas page, PixelCanvas footer, int offset, int viewHeight)
    {
        var frame = page.SliceRows(offset, viewHeight);
        frame.BlitRowsFrom(footer, 0, viewHeight - footer.Height, footer.Height);
        return frame.Bgra;
    }

    private static byte[] RenderHeaderAndFooterViewport(PixelCanvas page, PixelCanvas header, PixelCanvas footer, int offset, int viewHeight)
    {
        var frame = page.SliceRows(offset, viewHeight);
        frame.BlitRowsFrom(header, 0, 0, header.Height);
        frame.BlitRowsFrom(footer, 0, viewHeight - footer.Height, footer.Height);
        return frame.Bgra;
    }

    private static byte[] RenderFixedSidebarViewport(PixelCanvas page, PixelCanvas sidebar, int offset, int viewHeight)
    {
        var frame = page.SliceRows(offset, viewHeight);
        frame.BlitRectFrom(sidebar, 0, 0, 0, 0, sidebar.Width, viewHeight);
        return frame.Bgra;
    }

    private static byte[] RenderAnimatedViewport(PixelCanvas page, PixelRect animPageRect, int offset, int viewHeight, int frameIndex)
    {
        var frame = page.SliceRows(offset, viewHeight);
        // Overlay wildly changing animation inside animPageRect when visible in viewport.
        var rng = new DeterministicRng((ulong)(frameIndex * 1009 + 77));
        var boxColor = new Rgb(rng.NextByte(30, 240), rng.NextByte(30, 240), rng.NextByte(30, 240));
        var stripeColor = new Rgb(rng.NextByte(30, 240), rng.NextByte(30, 240), rng.NextByte(30, 240));
        for (var py = animPageRect.Y; py < animPageRect.Y + animPageRect.Height; py++)
        {
            var vy = py - offset;
            if (vy < 0 || vy >= viewHeight) continue;
            for (var px = animPageRect.X; px < animPageRect.X + animPageRect.Width; px++)
            {
                var stripe = ((px + py + frameIndex * 7) % 12) < 6;
                frame.SetPixel(px, vy, stripe ? boxColor : stripeColor);
            }
        }
        return frame.Bgra;
    }

    // MARK: - Verification & Detailed Failure Diagnostics

    private static bool RowsMatch(
        ReadOnlySpan<byte> actual,
        int actualY,
        ReadOnlySpan<byte> expected,
        int expectedY,
        int width,
        int compareStartX,
        int compareEndX,
        PixelRect? ignoredMask)
    {
        var aBase = actualY * width * 4;
        var eBase = expectedY * width * 4;
        for (var x = compareStartX; x < compareEndX; x++)
        {
            if (ignoredMask is { } mask && mask.Contains(x, actualY)) continue;
            var ai = aBase + x * 4;
            var ei = eBase + x * 4;
            if (actual[ai] != expected[ei] || actual[ai + 1] != expected[ei + 1] || actual[ai + 2] != expected[ei + 2])
                return false;
        }
        return true;
    }

    private static int FindMatchingSourceRow(
        ReadOnlySpan<byte> actual,
        int actualY,
        ReadOnlySpan<byte> expected,
        int expectedHeight,
        int width,
        int compareStartX,
        int compareEndX,
        PixelRect? ignoredMask)
    {
        for (var ey = 0; ey < expectedHeight; ey++)
        {
            if (RowsMatch(actual, actualY, expected, ey, width, compareStartX, compareEndX, ignoredMask))
                return ey;
        }
        return -1;
    }

    private static string? CheckExactMatch(
        string scenario,
        string scrollPattern,
        byte[] actualBgra,
        int actualHeight,
        PixelCanvas expected,
        ScrollingCaptureSession session,
        IReadOnlyList<ScrollingStep> steps,
        int compareStartX = 0,
        int? compareEndX = null,
        PixelRect? ignoredMask = null)
    {
        var width = expected.Width;
        var endX = compareEndX ?? width;
        var heightDelta = actualHeight - expected.Height;
        var commonHeight = Math.Min(actualHeight, expected.Height);

        var firstMismatch = -1;
        for (var y = 0; y < commonHeight; y++)
        {
            if (!RowsMatch(actualBgra, y, expected.Bgra, y, width, compareStartX, endX, ignoredMask))
            {
                firstMismatch = y;
                break;
            }
        }

        if (heightDelta == 0 && firstMismatch == -1 && !session.CoverageGap)
            return null;

        var sb = new StringBuilder();
        sb.Append($"[{scenario} | {scrollPattern}] ");
        if (heightDelta < 0)
            sb.Append($"少了 {-heightDelta} 行 (expected={expected.Height}, actual={actualHeight})");
        else if (heightDelta > 0)
            sb.Append($"多了 {heightDelta} 行 (expected={expected.Height}, actual={actualHeight})");
        else if (firstMismatch >= 0)
            sb.Append($"高度一致 ({actualHeight}) 但像素不匹配");
        else
            sb.Append($"高度与像素一致 ({actualHeight})");

        if (session.CoverageGap)
            sb.Append(", 意外报告了 CoverageGap=true");

        if (firstMismatch >= 0)
        {
            var matchedRow = FindMatchingSourceRow(actualBgra, firstMismatch, expected.Bgra, expected.Height, width, compareStartX, endX, ignoredMask);
            if (matchedRow >= 0)
            {
                var shift = matchedRow - firstMismatch;
                var detail = shift > 0 ? $"跳过/少了 {shift} 行" : $"重复/多了 {-shift} 行";
                sb.Append($"; 首个不匹配行 y={firstMismatch} 实际对应期望行 {matchedRow} ({detail})");
            }
            else
            {
                sb.Append($"; 首个不匹配行 y={firstMismatch} 在期望页面中找不到对应行（可能混入固定栏或错拼）");
            }
        }

        sb.Append($"; strips={session.Strips}, truncated={session.Truncated}, steps=[");
        sb.Append(string.Join(", ", steps.Select((s, i) => $"{i}:{s}")));
        sb.Append(']');
        return sb.ToString();
    }

    private static void AssertExactStitch(
        string scenario,
        string scrollPattern,
        PixelCanvas expected,
        ScrollingCaptureSession session,
        IReadOnlyList<ScrollingStep> steps,
        int compareStartX = 0,
        int? compareEndX = null,
        PixelRect? ignoredMask = null)
    {
        var image = session.Compose(out var actualHeight);
        var error = CheckExactMatch(scenario, scrollPattern, image, actualHeight, expected, session, steps, compareStartX, compareEndX, ignoredMask);
        Assert.True(error is null, error);
    }

    private static void AssertExactOrExplicitGap(
        string scenario,
        string scrollPattern,
        PixelCanvas expected,
        ScrollingCaptureSession session,
        IReadOnlyList<ScrollingStep> steps,
        bool sawCoverageGap)
    {
        if (sawCoverageGap) return;
        var image = session.Compose(out var actualHeight);
        var error = CheckExactMatch(scenario, scrollPattern, image, actualHeight, expected, session, steps);
        Assert.True(
            error is null,
            $"{error} — 无法唯一对齐时必须明确报告 CoverageGap，不得悄悄错拼或静默忽略。");
    }

    private static int[] MakeSteadyOffsets(int start, int step, int count)
    {
        var result = new int[count];
        for (var i = 0; i < count; i++) result[i] = start + i * step;
        return result;
    }

    private static int[] AccumulateSteps(int start, params int[] deltas)
    {
        var result = new int[deltas.Length + 1];
        result[0] = start;
        for (var i = 0; i < deltas.Length; i++) result[i + 1] = result[i] + deltas[i];
        return result;
    }

    // MARK: - 1. Plain Article (Light & Dark) + Core Scroll Patterns

    [Fact]
    public void PlainArticleLight_SteadySlow()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "SteadySlow(12px)";
        var offsets = MakeSteadyOffsets(0, 12, 41); // 0..480
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 1001, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void PlainArticleDark_SteadySlow()
    {
        const string scenario = "PlainArticleDark";
        const string scroll = "SteadySlow(14px)";
        var offsets = MakeSteadyOffsets(0, 14, 36); // 0..490
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 1002, darkTheme: true);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void PlainArticleLight_FastSlowAlternating()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "FastSlowAlternating";
        var offsets = AccumulateSteps(0, 10, 145, 8, 160, 15, 130, 12, 150, 20, 110); // max 760
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 1003, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void PlainArticleLight_JumpOverViewportThenRewind()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "JumpOverViewportThenRewind";
        var offsets = new[] { 0, 60, 120, 500, 540, 200, 280, 360, 440, 520 };
        var page = BuildArticlePage(DefaultWidth, 540 + DefaultViewHeight, seed: 1004, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderPlainViewport(page, offsets[i], DefaultViewHeight));
            steps.Add(step);
            if (i == 3)
            {
                Assert.True(
                    step == ScrollingStep.CoverageGap && session.CoverageGap,
                    $"[{scenario} | {scroll}] 第 {i} 帧跳过超过一屏 (offset 120->500)，应报告 CoverageGap，实际 step={step}, CoverageGap={session.CoverageGap}");
                Assert.True(
                    session.Height == 120 + DefaultViewHeight,
                    $"[{scenario} | {scroll}] 第 {i} 帧出现缺口时不得硬拼，期望高度={120 + DefaultViewHeight}，实际={session.Height}（多了 {session.Height - (120 + DefaultViewHeight)} 行）");
            }
            else if (i == 4)
            {
                Assert.True(
                    session.CoverageGap && session.Height == 120 + DefaultViewHeight,
                    $"[{scenario} | {scroll}] 第 {i} 帧仍在缺口后 (offset 540)，应维持缺口且不硬拼，实际 CoverageGap={session.CoverageGap}, height={session.Height}");
            }
            else if (i == 5)
            {
                Assert.True(
                    !session.CoverageGap && (step is ScrollingStep.Kept or ScrollingStep.GapCleared),
                    $"[{scenario} | {scroll}] 第 {i} 帧回滚到重叠处 (offset 200) 应消除缺口，实际 step={step}, CoverageGap={session.CoverageGap}");
            }
        }

        var expected = page.SliceRows(0, 520 + DefaultViewHeight);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    [Fact]
    public void PlainArticleLight_MidScrollRewindUpThenDown()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "MidScrollRewindUpThenDown";
        var offsets = new[] { 0, 65, 130, 195, 260, 210, 150, 185, 240, 260, 325, 390, 455 };
        var page = BuildArticlePage(DefaultWidth, 455 + DefaultViewHeight, seed: 1005, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderPlainViewport(page, offsets[i], DefaultViewHeight));
            steps.Add(step);
            if (i >= 5 && i <= 9)
            {
                Assert.True(
                    session.Height == 260 + DefaultViewHeight,
                    $"[{scenario} | {scroll}] 第 {i} 帧向上回滚/重走已覆盖区 (offset={offsets[i]}) 不应增长高度，期望={260 + DefaultViewHeight}，实际={session.Height}（多了 {session.Height - (260 + DefaultViewHeight)} 行）");
            }
        }

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void PlainArticleLight_PauseSeveralFrames()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "PauseSeveralFrames";
        var offsets = new[] { 0, 55, 110, 110, 110, 110, 110, 110, 165, 220, 220, 220, 275, 330 };
        var page = BuildArticlePage(DefaultWidth, 330 + DefaultViewHeight, seed: 1006, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        var prevHeight = 0;
        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderPlainViewport(page, offsets[i], DefaultViewHeight));
            steps.Add(step);
            if (i > 0 && offsets[i] == offsets[i - 1])
            {
                Assert.True(
                    step == ScrollingStep.Waiting && session.Height == prevHeight,
                    $"[{scenario} | {scroll}] 第 {i} 帧停住未滚 (offset={offsets[i]}) 应返回 Waiting 且高度不变，实际 step={step}, height={session.Height} vs {prevHeight}");
            }
            prevHeight = session.Height;
        }

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void PlainArticleDark_BottomRepeatedFrames()
    {
        const string scenario = "PlainArticleDark";
        const string scroll = "BottomRepeatedFrames";
        var offsets = new[] { 0, 70, 140, 210, 280, 360, 360, 360, 360, 360, 360, 360, 360 };
        var page = BuildArticlePage(DefaultWidth, 360 + DefaultViewHeight, seed: 1007, darkTheme: true);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderPlainViewport(page, offsets[i], DefaultViewHeight));
            steps.Add(step);
            if (i >= 6)
            {
                Assert.True(
                    step == ScrollingStep.Waiting && session.Height == page.Height,
                    $"[{scenario} | {scroll}] 第 {i} 帧滚到底后收到重复帧，应返回 Waiting 且高度不变，实际 step={step}, height={session.Height} (多了 {session.Height - page.Height} 行)");
            }
        }

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void PlainArticleLight_ReachHeightLimit()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "ReachHeightLimit";
        const int width = 120;
        const int viewHeight = 400;
        const int stepSize = 240; // 40% overlap (160px)
        const int maxLimit = ScrollingCapturePolicy.MaxOutputHeight; // 16384
        var offsets = MakeSteadyOffsets(0, stepSize, 71); // 0..16800 -> total 17200 > 16384
        var page = BuildArticlePage(width, offsets[^1] + viewHeight, seed: 1008, darkTheme: false);
        var session = new ScrollingCaptureSession(width, viewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);
        var sawLimit = false;

        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderPlainViewport(page, offsets[i], viewHeight));
            steps.Add(step);
            if (step == ScrollingStep.Limit) sawLimit = true;
            Assert.True(
                session.Height <= maxLimit,
                $"[{scenario} | {scroll}] 第 {i} 帧超过高度上限 {maxLimit}，实际 height={session.Height}（多了 {session.Height - maxLimit} 行）");
        }

        Assert.True(sawLimit, $"[{scenario} | {scroll}] 滚动超过 {maxLimit} 行但从未返回 Limit 状态");
        Assert.True(session.Truncated, $"[{scenario} | {scroll}] 达到高度上限后 Truncated 应为 true");
        var expected = page.SliceRows(0, maxLimit);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    [Fact]
    public void PlainArticleLight_TrackpadMicroScroll()
    {
        const string scenario = "PlainArticleLight";
        const string scroll = "TrackpadMicroScroll(2px)";
        var offsets = MakeSteadyOffsets(0, 2, 101); // 0..200 in 2px micro-steps
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 1009, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    // MARK: - 2. Fixed Top Header & Sticky / Shrinking Nav

    [Fact]
    public void FixedDarkHeader_FastSlowAlternating()
    {
        const string scenario = "FixedDarkHeader(48px)";
        const string scroll = "FastSlowAlternating";
        const int headerHeight = 48;
        var offsets = AccumulateSteps(0, 12, 110, 18, 125, 10, 105, 25, 115); // max 520
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 2001, darkTheme: false);
        var header = BuildDarkHeader(DefaultWidth, headerHeight, seed: 20011);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderFixedHeaderViewport(page, header, offset, DefaultViewHeight)));

        var expected = page.SliceRows(0, page.Height);
        expected.BlitRowsFrom(header, 0, 0, headerHeight);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    [Fact]
    public void FixedDarkHeader_JumpOverViewportThenRewind()
    {
        const string scenario = "FixedDarkHeader(44px)";
        const string scroll = "JumpOverViewportThenRewind";
        const int headerHeight = 44;
        var offsets = new[] { 0, 55, 110, 480, 180, 250, 320, 390 };
        var page = BuildArticlePage(DefaultWidth, 480 + DefaultViewHeight, seed: 2002, darkTheme: false);
        var header = BuildDarkHeader(DefaultWidth, headerHeight, seed: 20021);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderFixedHeaderViewport(page, header, offsets[i], DefaultViewHeight));
            steps.Add(step);
            if (i == 3)
            {
                Assert.True(
                    step == ScrollingStep.CoverageGap && session.CoverageGap,
                    $"[{scenario} | {scroll}] 第 {i} 帧跳过超过一屏 (110->480)，固定顶栏不得干扰缺口检测，实际 step={step}, CoverageGap={session.CoverageGap}");
                Assert.True(
                    session.Height == 110 + DefaultViewHeight,
                    $"[{scenario} | {scroll}] 第 {i} 帧出现缺口时不得硬拼，期望高度={110 + DefaultViewHeight}，实际={session.Height}");
            }
            else if (i == 4)
            {
                Assert.True(
                    !session.CoverageGap && (step is ScrollingStep.Kept or ScrollingStep.GapCleared),
                    $"[{scenario} | {scroll}] 第 {i} 帧回滚到重叠处 (180) 应消除缺口，实际 step={step}, CoverageGap={session.CoverageGap}");
            }
        }

        var expected = page.SliceRows(0, 390 + DefaultViewHeight);
        expected.BlitRowsFrom(header, 0, 0, headerHeight);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    [Fact]
    public void DelayedStickyNav_SteadyModerate()
    {
        const string scenario = "DelayedStickyNav(sticks@68,h=28)";
        const string scroll = "SteadyModerate";
        const int stickAt = 68;
        const int navHeight = 28;
        var offsets = new[] { 0, 25, 50, 75, 105, 140, 180, 225, 270, 315, 360 };
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 2003, darkTheme: false);
        var nav = BuildDarkHeader(DefaultWidth, navHeight, seed: 20031);
        // Place nav naturally at [stickAt, stickAt + navHeight) in the page before scrolling sticks it.
        page.BlitRowsFrom(nav, 0, stickAt, navHeight);

        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderDelayedStickyViewport(page, nav, stickAt, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void ShrinkingStickyHeader_SteadyModerate()
    {
        const string scenario = "ShrinkingStickyHeader(48->24@40)";
        const string scroll = "SteadyModerate";
        const int tallH = 48;
        const int shortH = 24;
        const int shrinkAt = 40;
        var offsets = new[] { 0, 20, 40, 70, 110, 150, 195, 240, 290, 340 };
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 2004, darkTheme: false);
        var tallHeader = BuildDarkHeader(DefaultWidth, tallH, seed: 20041);
        var shortHeader = BuildDarkHeader(DefaultWidth, shortH, seed: 20042);

        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderShrinkingHeaderViewport(page, tallHeader, shortHeader, shrinkAt, offset, DefaultViewHeight)));

        var expected = page.SliceRows(0, page.Height);
        expected.BlitRowsFrom(tallHeader, 0, 0, tallH);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    // MARK: - 3. Fixed Bottom Input Bar & Header + Footer

    [Fact]
    public void FixedBottomInputBar_MidScrollRewindUpThenDown()
    {
        const string scenario = "FixedBottomInputBar(36px)";
        const string scroll = "MidScrollRewindUpThenDown";
        const int footerHeight = 36;
        var offsets = new[] { 0, 60, 120, 180, 135, 95, 140, 180, 240, 300, 360 };
        var page = BuildArticlePage(DefaultWidth, 360 + DefaultViewHeight, seed: 3001, darkTheme: false);
        var footer = BuildBottomInputBar(DefaultWidth, footerHeight, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderFixedFooterViewport(page, footer, offset, DefaultViewHeight)));

        var expected = page.SliceRows(0, page.Height);
        expected.BlitRowsFrom(footer, 0, expected.Height - footerHeight, footerHeight);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    [Fact]
    public void FixedBottomInputBarDark_BottomRepeatedFrames()
    {
        const string scenario = "FixedBottomInputBarDark(36px)";
        const string scroll = "BottomRepeatedFrames";
        const int footerHeight = 36;
        var offsets = new[] { 0, 65, 130, 195, 260, 340, 340, 340, 340, 340, 340 };
        var page = BuildArticlePage(DefaultWidth, 340 + DefaultViewHeight, seed: 3002, darkTheme: true);
        var footer = BuildBottomInputBar(DefaultWidth, footerHeight, darkTheme: true);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderFixedFooterViewport(page, footer, offsets[i], DefaultViewHeight));
            steps.Add(step);
            if (i >= 6)
            {
                Assert.True(
                    step == ScrollingStep.Waiting && session.Height == page.Height,
                    $"[{scenario} | {scroll}] 第 {i} 帧到底重复，应返回 Waiting 且高度不变，实际 step={step}, height={session.Height}");
            }
        }

        var expected = page.SliceRows(0, page.Height);
        expected.BlitRowsFrom(footer, 0, expected.Height - footerHeight, footerHeight);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    [Fact]
    public void FixedHeaderAndFooter_FastSlowAlternating()
    {
        const string scenario = "FixedHeader(32)+Footer(36)";
        const string scroll = "FastSlowAlternating";
        const int headerHeight = 32;
        const int footerHeight = 36;
        var offsets = AccumulateSteps(0, 14, 95, 10, 105, 18, 90, 22, 100); // max 454
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 3003, darkTheme: false);
        var header = BuildDarkHeader(DefaultWidth, headerHeight, seed: 30031);
        var footer = BuildBottomInputBar(DefaultWidth, footerHeight, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderHeaderAndFooterViewport(page, header, footer, offset, DefaultViewHeight)));

        var expected = page.SliceRows(0, page.Height);
        expected.BlitRowsFrom(header, 0, 0, headerHeight);
        expected.BlitRowsFrom(footer, 0, expected.Height - footerHeight, footerHeight);
        AssertExactStitch(scenario, scroll, expected, session, steps);
    }

    // MARK: - 4. Fixed Sidebars (Narrow & Half-Width)

    [Fact]
    public void FixedNarrowSidebar_SteadyModerate()
    {
        const string scenario = "FixedNarrowSidebar(28/160)";
        const string scroll = "SteadyModerate";
        const int sidebarWidth = 28;
        var offsets = new[] { 0, 45, 95, 150, 205, 260, 320, 380 };
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 4001, darkTheme: false, leftMargin: sidebarWidth + 6);
        var sidebar = BuildSidebar(sidebarWidth, DefaultViewHeight, darkTheme: false, seed: 40011);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderFixedSidebarViewport(page, sidebar, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps, compareStartX: sidebarWidth);
    }

    [Fact]
    public void FixedHalfWidthSidebar_FastSlowAlternating()
    {
        const string scenario = "FixedHalfWidthSidebar(80/160)";
        const string scroll = "FastSlowAlternating";
        const int sidebarWidth = 80;
        var offsets = AccumulateSteps(0, 15, 110, 12, 130, 20, 105, 18, 120); // max 530
        var page = BuildArticlePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 4002, darkTheme: false, leftMargin: sidebarWidth + 6);
        var sidebar = BuildSidebar(sidebarWidth, DefaultViewHeight, darkTheme: true, seed: 40021);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderFixedSidebarViewport(page, sidebar, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps, compareStartX: sidebarWidth);
    }

    // MARK: - 5. Tables, Repeating Rows, Chat, Blank Regions, Code, Animation

    [Fact]
    public void UniformSimilarTable_SteadySlow()
    {
        const string scenario = "UniformSimilarTable(row=22px)";
        const string scroll = "SteadySlow(16px)";
        var offsets = MakeSteadyOffsets(0, 16, 31); // 0..480 (16 is coprime to 22)
        var page = BuildUniformTablePage(DefaultWidth, offsets[^1] + DefaultViewHeight, rowHeight: 22, seed: 5001);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void IdenticalRepeatingRows_AmbiguousMustReportGap()
    {
        const string scenario = "IdenticalRepeatingRows(period=20px)";
        const string scroll = "SteadyNonMultiple(53px)";
        var offsets = new[] { 0, 40, 103, 156, 209, 262 };
        var page = BuildIdenticalRepeatingRowsPage(DefaultWidth, offsets[^1] + DefaultViewHeight, introHeight: 90, rowHeight: 20, seed: 5002);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);
        var sawCoverageGap = false;

        foreach (var offset in offsets)
        {
            var step = session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight));
            steps.Add(step);
            if (step == ScrollingStep.CoverageGap || session.CoverageGap)
                sawCoverageGap = true;
        }

        AssertExactOrExplicitGap(scenario, scroll, page, session, steps, sawCoverageGap);
    }

    [Fact]
    public void SparseChatBubbles_FastSlowAlternating()
    {
        const string scenario = "SparseChatBubblesLight";
        const string scroll = "FastSlowAlternating";
        var offsets = AccumulateSteps(0, 18, 72, 22, 88, 30, 95, 35, 90); // max 450
        var page = BuildSparseChatPage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 5003, darkTheme: false);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void LargeBlankWithinViewport_SteadyModerate()
    {
        const string scenario = "LargeBlankWithinViewport(140px)";
        const string scroll = "SteadyModerate(55px)";
        var offsets = MakeSteadyOffsets(0, 55, 11); // 0..550
        var page = BuildLargeBlankPage(DefaultWidth, offsets[^1] + DefaultViewHeight, blankStart: 250, blankHeight: 140, seed: 5004);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void FullViewportBlankGap_AmbiguousMustReportGap()
    {
        const string scenario = "FullViewportBlankGap(360px>240px)";
        const string scroll = "SteadyModerate(75px)";
        var offsets = MakeSteadyOffsets(0, 75, 10); // 0..675
        var page = BuildLargeBlankPage(DefaultWidth, offsets[^1] + DefaultViewHeight, blankStart: 250, blankHeight: 360, seed: 5005);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);
        var sawCoverageGap = false;

        foreach (var offset in offsets)
        {
            var step = session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight));
            steps.Add(step);
            if (step == ScrollingStep.CoverageGap || session.CoverageGap)
                sawCoverageGap = true;
        }

        AssertExactOrExplicitGap(scenario, scroll, page, session, steps, sawCoverageGap);
    }

    [Fact]
    public void CodeViewDark_SteadySlow()
    {
        const string scenario = "CodeViewDark";
        const string scroll = "SteadySlow(15px)";
        var offsets = MakeSteadyOffsets(0, 15, 33); // 0..480
        var page = BuildCodePage(DefaultWidth, offsets[^1] + DefaultViewHeight, seed: 5006);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        foreach (var offset in offsets)
            steps.Add(session.Accept(RenderPlainViewport(page, offset, DefaultViewHeight)));

        AssertExactStitch(scenario, scroll, page, session, steps);
    }

    [Fact]
    public void AnimatedRegion_PauseAndScroll()
    {
        const string scenario = "AnimatedRegion(48x60)";
        const string scroll = "PauseAndScroll";
        var offsets = new[] { 0, 45, 90, 90, 90, 90, 140, 195, 250, 305 };
        var page = BuildArticlePage(DefaultWidth, 305 + DefaultViewHeight, seed: 5007, darkTheme: false);
        var animRect = new PixelRect(100, 140, 48, 60);
        var session = new ScrollingCaptureSession(DefaultWidth, DefaultViewHeight);
        var steps = new List<ScrollingStep>(offsets.Length);

        var prevHeight = 0;
        for (var i = 0; i < offsets.Length; i++)
        {
            var step = session.Accept(RenderAnimatedViewport(page, animRect, offsets[i], DefaultViewHeight, frameIndex: i));
            steps.Add(step);
            if (i >= 3 && i <= 5)
            {
                Assert.True(
                    step == ScrollingStep.Waiting && session.Height == prevHeight && !session.CoverageGap,
                    $"[{scenario} | {scroll}] 第 {i} 帧页面停住仅局部动画变化 (offset={offsets[i]})，不应增长高度或报错，实际 step={step}, height={session.Height} vs {prevHeight}, CoverageGap={session.CoverageGap}");
            }
            prevHeight = session.Height;
        }

        AssertExactStitch(scenario, scroll, page, session, steps, ignoredMask: animRect);
    }
}
