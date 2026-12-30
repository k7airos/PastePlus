using System.Globalization;
using System.Text;
using PastePlus.Core.Settings;

namespace PastePlus.Core.Presentation;

// 历史面板的预览窗：位置、按键、图片解码尺寸和文字识别。
// 对应 mac 版 Sources/PastePlusCore/RecordPreview.swift，只有规则、不碰界面。

/// <summary>预览窗在面板的哪一侧。</summary>
public enum RecordPreviewSide
{
    Above,
    Below,
    Left,
    Right,
}

/// <summary>屏幕或窗口矩形（Windows 坐标系：左上角为原点，向下为正）。</summary>
public readonly record struct PreviewRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public PreviewRect Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);

    public bool Intersects(PreviewRect other) =>
        X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
}

public static class RecordPreviewLayout
{
    /// <summary>预览窗和历史面板之间、和屏幕边缘之间的留白。</summary>
    public const double Gap = 12;
    public const double SideMargin = 24;
    /// <summary>矮屏幕上也要留出能看的地方，此时允许盖住面板一点。</summary>
    public const double MinimumHeight = 220;
    public const double MinimumWidth = 280;
    /// <summary>打开、收起时朝面板方向滑动的距离。</summary>
    public const double SlideDistance = 16;
    /// <summary>文字栏宽：一行太长不好读。</summary>
    public const double TextColumnWidth = 680;
    public const double TextInset = 24;
    public const double TextWidth = TextColumnWidth + TextInset * 2;
    /// <summary>文字窗口比这矮时，浮条只留关闭按钮。</summary>
    public const double CompactHeight = 120;
    /// <summary>图片再小，窗口也要放得下关闭按钮。</summary>
    public const double MinimumImageWidth = 120;
    public const double MinimumImageHeight = 64;
}

/// <summary>
/// 面板让出来的那块地方（Windows 左上角坐标系，Y 向下为正）。
/// 窗口大小跟着内容走，但始终靠着面板的那条边。
/// </summary>
public sealed record RecordPreviewStage
{
    private readonly PreviewRect _panel;
    private readonly PreviewRect _screen;

    public RecordPreviewSide Side { get; }

    /// <summary>窗口最大能用到的范围。</summary>
    public PreviewRect Region { get; }

    /// <param name="edge">面板贴着屏幕的哪条边。为 null 表示浮在屏幕中间（跟随光标、托盘下拉），预览放在左右较宽的一侧。</param>
    public RecordPreviewStage(PreviewRect panel, HistoryPanelPlacement? edge, PreviewRect screen)
    {
        _panel = panel;
        _screen = screen;

        if (edge is { } placement)
        {
            var width = Math.Floor(Math.Max(0, screen.Width - RecordPreviewLayout.SideMargin * 2));
            var x = Math.Round(screen.X + (screen.Width - width) / 2);
            if (placement == HistoryPanelPlacement.Top)
            {
                Side = RecordPreviewSide.Below;
                var top = panel.Bottom + RecordPreviewLayout.Gap;
                var height = Math.Floor(Math.Min(Math.Max(RecordPreviewLayout.MinimumHeight, screen.Bottom - RecordPreviewLayout.Gap - top), screen.Height));
                var y = Math.Min(top, screen.Bottom - height);
                Region = new PreviewRect(x, y, width, height);
            }
            else
            {
                Side = RecordPreviewSide.Above;
                var bottom = panel.Y - RecordPreviewLayout.Gap;
                var height = Math.Floor(Math.Min(Math.Max(RecordPreviewLayout.MinimumHeight, bottom - (screen.Y + RecordPreviewLayout.Gap)), screen.Height));
                var y = Math.Max(screen.Y, bottom - height);
                Region = new PreviewRect(x, y, width, height);
            }
            return;
        }

        var left = panel.X - screen.X;
        var right = screen.Right - panel.Right;
        Side = right >= left ? RecordPreviewSide.Right : RecordPreviewSide.Left;
        var sideWidth = Math.Floor(Math.Min(Math.Max(RecordPreviewLayout.MinimumWidth, Math.Max(left, right) - RecordPreviewLayout.Gap * 2), screen.Width));
        var sideX = Side == RecordPreviewSide.Right
            ? Math.Min(panel.Right + RecordPreviewLayout.Gap, screen.Right - sideWidth)
            : Math.Max(panel.X - RecordPreviewLayout.Gap - sideWidth, screen.X);
        Region = new PreviewRect(sideX, screen.Y + RecordPreviewLayout.Gap, sideWidth, Math.Max(0, screen.Height - RecordPreviewLayout.Gap * 2));
    }

    /// <summary>这么大的窗口放在哪里。上下放时左右居中；左右放时和面板顶边对齐，放不下再往上移。</summary>
    public PreviewRect Frame(double width, double height)
    {
        var w = Math.Round(Math.Min(width, Region.Width));
        var h = Math.Round(Math.Min(height, Region.Height));
        var centered = Math.Round(Region.X + (Region.Width - w) / 2);
        return Side switch
        {
            RecordPreviewSide.Above => new PreviewRect(centered, Region.Bottom - h, w, h),
            RecordPreviewSide.Below => new PreviewRect(centered, Region.Y, w, h),
            _ => new PreviewRect(
                Side == RecordPreviewSide.Right ? Region.X : Region.Right - w,
                Math.Clamp(_panel.Y, Region.Y, Math.Max(Region.Y, Region.Bottom - h)),
                w,
                h),
        };
    }

    /// <summary>打开前、收起后的位置：往面板那边退一点。</summary>
    public PreviewRect Hidden(PreviewRect frame) => Side switch
    {
        RecordPreviewSide.Above => frame.Offset(0, RecordPreviewLayout.SlideDistance),
        RecordPreviewSide.Below => frame.Offset(0, -RecordPreviewLayout.SlideDistance),
        RecordPreviewSide.Left => frame.Offset(RecordPreviewLayout.SlideDistance, 0),
        RecordPreviewSide.Right => frame.Offset(-RecordPreviewLayout.SlideDistance, 0),
        _ => frame,
    };
}

// ───────────── 按键 ─────────────

public enum RecordPreviewScrollStep
{
    LineUp,
    LineDown,
    PageUp,
    PageDown,
}

public enum RecordPreviewActionKind
{
    Toggle,
    Close,
    ZoomIn,
    ZoomOut,
    ZoomToFit,
    CopySelection,
    Scroll,
}

public readonly record struct RecordPreviewKeyAction(RecordPreviewActionKind Kind, RecordPreviewScrollStep ScrollStep = default)
{
    public static RecordPreviewKeyAction Toggle => new(RecordPreviewActionKind.Toggle);
    public static RecordPreviewKeyAction Close => new(RecordPreviewActionKind.Close);
    public static RecordPreviewKeyAction ZoomIn => new(RecordPreviewActionKind.ZoomIn);
    public static RecordPreviewKeyAction ZoomOut => new(RecordPreviewActionKind.ZoomOut);
    public static RecordPreviewKeyAction ZoomToFit => new(RecordPreviewActionKind.ZoomToFit);
    public static RecordPreviewKeyAction CopySelection => new(RecordPreviewActionKind.CopySelection);
    public static RecordPreviewKeyAction Scroll(RecordPreviewScrollStep step) => new(RecordPreviewActionKind.Scroll, step);
}

public readonly record struct RecordPreviewKeyContext(
    bool IsOpen,
    bool IsEditingText = false,
    bool IsSearchFocused = false,
    bool HasSelectedText = false);

public static class RecordPreviewKeys
{
    public const uint VkEscape = 0x1B;
    public const uint VkSpace = 0x20;
    public const uint VkPageUp = 0x21;
    public const uint VkPageDown = 0x22;
    public const uint VkUp = 0x26;
    public const uint VkDown = 0x28;
    public const uint VkNumber0 = 0x30;
    public const uint VkC = 0x43;
    public const uint VkY = 0x59;
    public const uint VkNumpad0 = 0x60;
    public const uint VkAdd = 0x6B;
    public const uint VkSubtract = 0x6D;
    public const uint VkOemPlus = 0xBB;
    public const uint VkOemMinus = 0xBD;

    /// <summary>预览自己的按键（Windows 用 Ctrl / Alt 对应 mac 的 ⌘ / ⌥）。空格另外判断（<see cref="TakesSpace"/>）。</summary>
    public static RecordPreviewKeyAction? Action(uint keyCode, uint modifiers, RecordPreviewKeyContext context)
    {
        // 正在填待办、改名字时，除了 Esc 都不抢。
        var isTyping = context.IsEditingText && !context.IsSearchFocused;
        if (keyCode == VkEscape) return context.IsOpen && modifiers == 0 ? RecordPreviewKeyAction.Close : null;
        if (isTyping) return null;
        if (modifiers == HotKey.ModControl && keyCode == VkY) return RecordPreviewKeyAction.Toggle;
        if (!context.IsOpen) return null;

        return (keyCode, modifiers) switch
        {
            (VkOemPlus, HotKey.ModControl) or (VkOemPlus, HotKey.ModControl | HotKey.ModShift) or (VkAdd, HotKey.ModControl) => RecordPreviewKeyAction.ZoomIn,
            (VkOemMinus, HotKey.ModControl) or (VkSubtract, HotKey.ModControl) => RecordPreviewKeyAction.ZoomOut,
            (VkNumber0, HotKey.ModControl) or (VkNumpad0, HotKey.ModControl) => RecordPreviewKeyAction.ZoomToFit,
            (VkC, HotKey.ModControl) => context.HasSelectedText ? RecordPreviewKeyAction.CopySelection : null,
            (VkPageUp, 0) => RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.PageUp),
            (VkPageDown, 0) => RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.PageDown),
            (VkUp, HotKey.ModAlt) => RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.LineUp),
            (VkDown, HotKey.ModAlt) => RecordPreviewKeyAction.Scroll(RecordPreviewScrollStep.LineDown),
            _ => null,
        };
    }

    /// <summary>
    /// 空格是不是交给卡片。搜索框默认就有光标，不能只看焦点在不在里面：
    /// 正在打搜索词时输入空格；还没打字，或者打完字已经用方向键挑卡片了，就归卡片。
    /// </summary>
    public static bool TakesSpace(uint modifiers, RecordPreviewKeyContext context, bool isTypingQuery) =>
        modifiers == 0 && (!context.IsEditingText || (context.IsSearchFocused && !isTypingQuery));
}

// ───────────── 图片 ─────────────

/// <summary>缩放统一用「一个图片像素占几个逻辑像素（DIP）」表示。</summary>
public readonly record struct RecordPreviewZoom(double Fit, double Initial, double Actual, bool IsTall)
{
    public double Minimum => Math.Min(Fit, Actual);
}

public static class RecordPreviewImagePolicy
{
    /// <summary>一张图最多解出多少像素，约 160 MB。</summary>
    public const double MaximumPixels = 40_000_000;
    /// <summary>停在一条记录上多久才读清晰的图。连着按方向键时只显示缩略图。</summary>
    public const double SettleDelaySeconds = 0.12;
    public const double MaximumZoom = 8;
    /// <summary>小图放大到多大为止：长边到这个长度，且不超过四倍。</summary>
    public const double ComfortableSide = 320;
    /// <summary>长截图至少按这个宽度显示，字才看得清。</summary>
    public const double TallWidthMin = 480;
    public const double TallWidthMax = 960;

    /// <summary>图片在这块地方里怎么摆。小图会适当放大；长截图改为按宽度铺满、从顶部看起。</summary>
    public static RecordPreviewZoom Zoom(double width, double height, double maxWidth, double maxHeight, double scale)
    {
        var actual = 1.0 / Math.Max(1.0, scale);
        if (width <= 0 || height <= 0 || maxWidth <= 0 || maxHeight <= 0)
        {
            return new RecordPreviewZoom(1, 1, actual, IsTall: false);
        }
        var natural = Math.Max(1.0, Math.Min(4.0, ComfortableSide / Math.Max(width, height)));
        var fit = Math.Min(Math.Min(maxWidth / width, maxHeight / height), natural);
        var isTall = height / width >= 2.5 && fit < natural && width * fit < 360;
        if (!isTall) return new RecordPreviewZoom(fit, fit, actual, IsTall: false);
        var readable = Math.Min(maxWidth, Math.Min(TallWidthMax, Math.Max(width * actual, Math.Min(width, TallWidthMin))));
        return new RecordPreviewZoom(fit, Math.Max(fit, readable / width), actual, IsTall: true);
    }

    /// <summary>放到这个倍数时窗口多大：贴着图片，到了边界就不再变大，改在窗口里移动。</summary>
    public static (double Width, double Height) WindowSize(double width, double height, double zoom, double maxWidth, double maxHeight) =>
    (
        Math.Round(Math.Min(maxWidth, Math.Max(RecordPreviewLayout.MinimumImageWidth, width * zoom))),
        Math.Round(Math.Min(maxHeight, Math.Max(RecordPreviewLayout.MinimumImageHeight, height * zoom)))
    );

    /// <summary>双击：在打开时的大小和 100% 之间换。两者差不多大时放到 200%，免得双击没有反应。</summary>
    public static double DoubleClickZoom(double current, RecordPreviewZoom zoom)
    {
        if (Math.Abs(current - zoom.Initial) > zoom.Initial * 0.02) return zoom.Initial;
        return Math.Abs(zoom.Actual - zoom.Initial) > zoom.Initial * 0.1 ? zoom.Actual : zoom.Actual * 2;
    }

    /// <summary>这个缩放需要把图片解码到原图的几分之几。</summary>
    public static double DecodeScale(double width, double height, double zoom, double scale)
    {
        if (width <= 0 || height <= 0) return 1;
        var limit = Math.Min(1.0, Math.Sqrt(MaximumPixels / (width * height)));
        return Math.Min(limit, Math.Max(zoom * scale, 0.01));
    }

    /// <summary>已经解出来的够不够清楚。</summary>
    public static bool NeedsMoreDetail(double decoded, double width, double height, double zoom, double scale) =>
        DecodeScale(width, height, zoom, scale) > decoded * 1.1;
}

/// <summary>
/// 预览窗静置销毁状态机（对齐 macOS RecordPreviewController.scheduleWindowRelease）：
/// 关闭预览后约 3 秒内未再次打开，销毁预览窗并触发内存修剪；期间重开立即取消，无缝复用窗口。
/// </summary>
public sealed class RecordPreviewIdleReleaseState
{
    public const double IdleReleaseDelaySeconds = 3.0;
    public static readonly TimeSpan IdleReleaseDelay = TimeSpan.FromSeconds(IdleReleaseDelaySeconds);

    private long _generation;
    private bool _isOpen;
    private bool _hasWindow;
    private bool _isPendingRelease;

    public bool IsOpen => _isOpen;
    public bool HasWindow => _hasWindow;
    public bool IsPendingRelease => _isPendingRelease;

    /// <summary>预览打开：取消待执行的静置销毁，若窗口仍存在则直接复用。</summary>
    public void OnOpened()
    {
        _isOpen = true;
        _isPendingRelease = false;
        _generation++;
    }

    /// <summary>预览窗实例已创建。</summary>
    public void OnWindowCreated() => _hasWindow = true;

    /// <summary>预览已关闭且退场完成（或未展示直接关闭）：若窗口存在则返回需安排静置销毁的代次令牌，否则返回 null。</summary>
    public long? OnClosedAndHidden()
    {
        _isOpen = false;
        if (!_hasWindow)
        {
            _isPendingRelease = false;
            return null;
        }
        _generation++;
        _isPendingRelease = true;
        return _generation;
    }

    /// <summary>静置计时到期：仅当代次匹配、预览仍关闭且窗口存在时返回 true 并标记窗口即将销毁。</summary>
    public bool TryConsumeIdleRelease(long token)
    {
        if (!_isPendingRelease || token != _generation || _isOpen || !_hasWindow) return false;
        _isPendingRelease = false;
        _hasWindow = false;
        _generation++;
        return true;
    }

    /// <summary>宿主面板隐藏后主动释放窗口：若预览未打开且窗口存在则标记销毁并取消静置计时。</summary>
    public bool TryReleaseImmediately()
    {
        if (_isOpen) return false;
        _isPendingRelease = false;
        _generation++;
        if (!_hasWindow) return false;
        _hasWindow = false;
        return true;
    }
}

// ───────────── 文字 ─────────────

public readonly record struct TextMatchRange(int Start, int Length)
{
    public int End => Start + Length;
}

public static class RecordPreviewText
{
    /// <summary>超过这么长的 Markdown 先显示原文，排版要等很久。</summary>
    public const int MaximumFormattedLength = 200_000;
    /// <summary>文本文件最多读这么多。</summary>
    public const int MaximumFileBytes = 2 * 1024 * 1024;
    public const int MaximumMatches = 500;
    /// <summary>一行超过这么长就折开显示，例如压缩过的 JSON。</summary>
    public const int MaximumLineLength = 4000;

    /// <summary>折行占位零宽标记：复制选区时还原原文。</summary>
    internal const string FoldMarker = "\u200B\n";

    private static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".mdown", ".mkd", ".mdx",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".heic", ".avif",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".json", ".jsonc", ".xml", ".yaml", ".yml", ".toml", ".ini", ".conf", ".cfg", ".env", ".lock",
        ".csv", ".tsv", ".sql", ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".bat", ".cmd",
        ".cs", ".fs", ".vb", ".swift", ".c", ".h", ".cc", ".cpp", ".hpp", ".m", ".mm",
        ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".py", ".rb", ".go", ".rs", ".java", ".kt", ".kts", ".php", ".lua",
        ".html", ".htm", ".css", ".scss", ".less", ".svg", ".vue", ".svelte", ".gradle", ".properties", ".gitignore", ".editorconfig",
        ".csproj", ".props", ".targets", ".sln", ".slnx", ".dockerfile",
    };

    public static bool IsMarkdownFile(string path) =>
        MarkdownExtensions.Contains(Path.GetExtension(path));

    public static bool IsImageFile(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path));

    public static bool IsTextFile(string path) =>
        IsMarkdownFile(path) || TextExtensions.Contains(Path.GetExtension(path));

    /// <summary>像不像 Markdown。宁可漏掉也不要把代码、日志排乱：一个标记不算，要有明确的写法或者几种一起出现。</summary>
    public static bool LooksLikeMarkdown(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var sample = text.Length > 20_000 ? text[..20_000] : text;
        var rawLines = sample.Split('\n');
        var lineCount = Math.Min(rawLines.Length, 400);
        int score = 0, headings = 0, listItems = 0, codeLines = 0, filled = 0;
        bool isInFence = false, hasFence = false, hasTable = false, hasTask = false, hasQuote = false, hasLink = false, hasBold = false;

        for (var index = 0; index < lineCount; index++)
        {
            var line = rawLines[index].Trim();
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                if (isInFence) hasFence = true;
                isInFence = !isInFence;
                continue;
            }
            if (isInFence || line.Length == 0) continue;
            filled++;
            var last = line[^1];
            if (last is '{' or '}' or ';' or ','
                || line.StartsWith("//", StringComparison.Ordinal)
                || line.StartsWith("#!", StringComparison.Ordinal)
                || line.StartsWith("#include", StringComparison.Ordinal))
            {
                codeLines++;
            }

            var marks = 0;
            while (marks < line.Length && line[marks] == '#') marks++;
            if (marks is >= 1 and <= 6 && marks < line.Length && line[marks] == ' ')
            {
                // 脚本和配置里的「# 注释」后面紧跟着代码，标题后面通常空一行。
                var next = index + 1 < lineCount ? rawLines[index + 1].Trim() : "";
                if (marks > 1 || next.Length == 0)
                {
                    headings++;
                    if (marks > 1 && headings == 1) score += 2;
                }
            }

            if (line.StartsWith("- [ ] ", StringComparison.Ordinal) || line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase)) hasTask = true;
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("+ ", StringComparison.Ordinal) || IsOrderedItem(line)) listItems++;
            if (line.StartsWith("> ", StringComparison.Ordinal)) hasQuote = true;
            if (IsTableRule(line) && index > 0 && rawLines[index - 1].Contains('|')) hasTable = true;
            if (line.Contains("](http", StringComparison.Ordinal) || line.Contains("](/", StringComparison.Ordinal) || line.Contains("](./", StringComparison.Ordinal) || line.Contains("![", StringComparison.Ordinal)) hasLink = true;
            if (CountOccurrences(line, "**") >= 2) hasBold = true;
        }

        if (hasFence || hasTable || hasTask) score += 2;
        if (hasLink) score += 2;
        if (headings > 0) score += 1;
        if (listItems > 1) score += 1;
        if (hasQuote) score += 1;
        if (hasBold) score += 1;
        if (filled > 3 && (double)codeLines / filled > 0.3) return false;
        return score >= 2;
    }

    private static bool IsOrderedItem(string line)
    {
        var digits = 0;
        while (digits < line.Length && line[digits] is >= '0' and <= '9') digits++;
        return digits is >= 1 and <= 3 && digits + 1 < line.Length && line[digits] == '.' && line[digits + 1] == ' ';
    }

    private static bool IsTableRule(string line)
    {
        if (!line.Contains('|') || !line.Contains("---", StringComparison.Ordinal)) return false;
        foreach (var ch in line)
        {
            if (ch is not ('|' or '-' or ':' or ' ')) return false;
        }
        return true;
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, from = 0;
        while (from < text.Length)
        {
            var found = text.IndexOf(value, from, StringComparison.Ordinal);
            if (found < 0) break;
            count++;
            from = found + value.Length;
        }
        return count;
    }

    /// <summary>搜索词在正文里的位置：先找整个词，找不到再按空格拆开找。</summary>
    public static IReadOnlyList<TextMatchRange> Matches(string query, string text)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0 || text.Length == 0) return [];

        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;

        List<TextMatchRange> Find(string needle, int limit)
        {
            var result = new List<TextMatchRange>();
            var from = 0;
            while (result.Count < limit && from < text.Length)
            {
                var rel = compare.IndexOf(text.AsSpan(from), needle.AsSpan(), options, out var matchLength);
                if (rel < 0 || matchLength <= 0) break;
                var found = from + rel;
                result.Add(new TextMatchRange(found, matchLength));
                from = found + matchLength;
            }
            return result;
        }

        var whole = Find(trimmed, MaximumMatches);
        if (whole.Count > 0) return whole;

        var words = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (words.Length <= 1) return [];

        var combined = new List<TextMatchRange>();
        foreach (var word in words) combined.AddRange(Find(word, MaximumMatches));
        combined.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Length.CompareTo(b.Length));
        if (combined.Count > MaximumMatches) combined.RemoveRange(MaximumMatches, combined.Count - MaximumMatches);
        return combined;
    }

    /// <summary>太长的行在哪些位置折开（UTF-16 索引，避开代理对）。</summary>
    public static IReadOnlyList<int> FoldPositions(string text)
    {
        if (text.Length <= MaximumLineLength) return [];
        var result = new List<int>();
        var lineStart = 0;
        while (lineStart < text.Length)
        {
            var newline = text.IndexOf('\n', lineStart);
            var lineEnd = newline < 0 ? text.Length : newline;
            var position = lineStart + MaximumLineLength;
            while (position < lineEnd)
            {
                var safe = position;
                if (safe > lineStart && char.IsLowSurrogate(text[safe]) && char.IsHighSurrogate(text[safe - 1])) safe--;
                if (safe <= lineStart) safe = position;
                result.Add(safe);
                position = safe + MaximumLineLength;
            }
            lineStart = lineEnd + 1;
        }
        return result;
    }

    /// <summary>将超长行插入可还原的折叠换行，供文本视图流畅渲染。</summary>
    public static string FoldLongLines(string text)
    {
        var positions = FoldPositions(text);
        if (positions.Count == 0) return text;
        var sb = new StringBuilder(text.Length + positions.Count * FoldMarker.Length);
        var last = 0;
        foreach (var pos in positions)
        {
            sb.Append(text, last, pos - last);
            sb.Append(FoldMarker);
            last = pos;
        }
        sb.Append(text, last, text.Length - last);
        return sb.ToString();
    }

    /// <summary>复制选区时还原折叠换行。</summary>
    public static string UnfoldForCopy(string selected) =>
        selected.Replace(FoldMarker, "", StringComparison.Ordinal).Replace("\u2028", "\n", StringComparison.Ordinal);

    /// <summary>文件内容读成文字。不是文字时返回 null。</summary>
    public static string? DecodeText(ReadOnlySpan<byte> raw, bool isTruncated)
    {
        if (raw.Length == 0) return null;
        if (raw.Length >= 2 && ((raw[0] == 0xFF && raw[1] == 0xFE) || (raw[0] == 0xFE && raw[1] == 0xFF)))
        {
            var encoding = raw[0] == 0xFF ? Encoding.Unicode : Encoding.BigEndianUnicode;
            var slice = raw[2..];
            if (isTruncated && slice.Length % 2 != 0) slice = slice[..^1];
            return encoding.GetString(slice);
        }

        var probeLength = Math.Min(raw.Length, 8192);
        if (raw[..probeLength].Contains((byte)0)) return null;

        var data = raw;
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
        {
            data = raw[3..];
        }

        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var trimmed = data;
        var maxTrim = isTruncated ? Math.Min(4, trimmed.Length) : 0;
        for (var drop = 0; drop <= maxTrim; drop++)
        {
            try
            {
                return strictUtf8.GetString(trimmed[..(trimmed.Length - drop)]);
            }
            catch (DecoderFallbackException)
            {
                if (drop == maxTrim) break;
            }
        }

        try
        {
            var gb18030 = Encoding.GetEncoding("GB18030");
            return gb18030.GetString(data);
        }
        catch (ArgumentException)
        {
            // 部分精简运行时未注册 CodePages 时退回宽松 UTF-8，避免崩溃。
            return Encoding.UTF8.GetString(data);
        }
    }
}
