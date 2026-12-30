using System.Text;

namespace PastePlus.Core.Presentation;

// 纯 C# 轻量 Markdown 解析器（100% Native AOT 兼容，零外部依赖）。
// 对齐 macOS RecordPreviewMarkdown：支持 YAML front matter、标题、段落、代码块、引用、
// 无序/有序列表、任务复选框、分隔线、表格、行内粗体/斜体/删除线/代码/链接，以及不加载网络图片的占位符。

public enum MarkdownInlineKind
{
    Text,
    Code,
    Link,
    ImagePlaceholder,
    LineBreak,
}

public readonly record struct MarkdownInline(
    MarkdownInlineKind Kind,
    string Text,
    bool Bold = false,
    bool Italic = false,
    bool Strikethrough = false,
    string? Url = null);

public abstract record MarkdownBlock
{
    public sealed record Heading(int Level, IReadOnlyList<MarkdownInline> Inlines, int QuoteDepth = 0) : MarkdownBlock;
    public sealed record Paragraph(IReadOnlyList<MarkdownInline> Inlines, int QuoteDepth = 0) : MarkdownBlock;
    public sealed record CodeBlock(string Code, int QuoteDepth = 0) : MarkdownBlock;
    public sealed record ThematicBreak(int QuoteDepth = 0) : MarkdownBlock;
    public sealed record ListItem(string Marker, int IndentLevel, IReadOnlyList<MarkdownInline> Inlines, int QuoteDepth = 0) : MarkdownBlock;
    public sealed record Table(IReadOnlyList<IReadOnlyList<MarkdownInline>> Headers, IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows, int QuoteDepth = 0) : MarkdownBlock;
}

public static class RecordPreviewMarkdownParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        normalized = FrontMatterAsCode(normalized);
        var lines = normalized.Split('\n');
        var blocks = new List<MarkdownBlock>();

        var index = 0;
        while (index < lines.Length)
        {
            var (quoteDepth, stripped) = StripQuotes(lines[index]);
            var trimmed = stripped.Trim();

            if (trimmed.Length == 0)
            {
                index++;
                continue;
            }

            // 1. 围栏代码块
            if (TryGetFence(trimmed, out var fenceChar, out var fenceLen))
            {
                index++;
                var codeLines = new List<string>();
                while (index < lines.Length)
                {
                    var (innerDepth, innerLine) = StripQuotes(lines[index]);
                    var innerTrim = innerLine.Trim();
                    if (innerDepth == quoteDepth && IsClosingFence(innerTrim, fenceChar, fenceLen))
                    {
                        index++;
                        break;
                    }
                    codeLines.Add(innerDepth >= quoteDepth ? innerLine : lines[index]);
                    index++;
                }
                blocks.Add(new MarkdownBlock.CodeBlock(string.Join("\n", codeLines), quoteDepth));
                continue;
            }

            // 2. 分隔线
            if (IsThematicBreak(trimmed))
            {
                blocks.Add(new MarkdownBlock.ThematicBreak(quoteDepth));
                index++;
                continue;
            }

            // 3. 标题
            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                blocks.Add(new MarkdownBlock.Heading(level, ParseInlines(headingText), quoteDepth));
                index++;
                continue;
            }

            // 4. 表格（当前行含 | 且下一行是分隔规则）
            if (trimmed.Contains('|') && index + 1 < lines.Length)
            {
                var (nextDepth, nextStripped) = StripQuotes(lines[index + 1]);
                if (nextDepth == quoteDepth && IsTableSeparator(nextStripped.Trim()))
                {
                    var headers = SplitTableRow(trimmed).Select(ParseInlines).ToList();
                    index += 2;
                    var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
                    while (index < lines.Length)
                    {
                        var (rowDepth, rowStripped) = StripQuotes(lines[index]);
                        var rowTrim = rowStripped.Trim();
                        if (rowDepth != quoteDepth || rowTrim.Length == 0 || !rowTrim.Contains('|')) break;
                        rows.Add(SplitTableRow(rowTrim).Select(ParseInlines).ToList());
                        index++;
                    }
                    blocks.Add(new MarkdownBlock.Table(headers, rows, quoteDepth));
                    continue;
                }
            }

            // 5. 列表项（无序 / 有序 / 任务）
            if (TryParseListItem(stripped, out var indent, out var marker, out var itemText))
            {
                var sb = new StringBuilder(itemText);
                index++;
                while (index < lines.Length)
                {
                    var (nextDepth, nextStripped) = StripQuotes(lines[index]);
                    var nextTrim = nextStripped.Trim();
                    if (nextDepth != quoteDepth || nextTrim.Length == 0
                        || TryGetFence(nextTrim, out _, out _)
                        || IsThematicBreak(nextTrim)
                        || TryParseHeading(nextTrim, out _, out _)
                        || TryParseListItem(nextStripped, out _, out _, out _))
                    {
                        break;
                    }
                    sb.Append('\n').Append(nextTrim);
                    index++;
                }
                blocks.Add(new MarkdownBlock.ListItem(marker, indent, ParseInlines(sb.ToString()), quoteDepth));
                continue;
            }

            // 6. 普通段落（合并连续非空普通行，保留原换行）
            var paragraph = new StringBuilder(trimmed);
            index++;
            while (index < lines.Length)
            {
                var (nextDepth, nextStripped) = StripQuotes(lines[index]);
                var nextTrim = nextStripped.Trim();
                if (nextDepth != quoteDepth || nextTrim.Length == 0
                    || TryGetFence(nextTrim, out _, out _)
                    || IsThematicBreak(nextTrim)
                    || TryParseHeading(nextTrim, out _, out _)
                    || TryParseListItem(nextStripped, out _, out _, out _))
                {
                    break;
                }
                // 下一行开始表格时结束当前段落
                if (nextTrim.Contains('|') && index + 1 < lines.Length)
                {
                    var (sepDepth, sepStripped) = StripQuotes(lines[index + 1]);
                    if (sepDepth == quoteDepth && IsTableSeparator(sepStripped.Trim())) break;
                }
                paragraph.Append('\n').Append(nextTrim);
                index++;
            }
            blocks.Add(new MarkdownBlock.Paragraph(ParseInlines(paragraph.ToString()), quoteDepth));
        }

        return blocks;
    }

    /// <summary>文章开头两行 `---` 之间的资料不是正文，照原样放进代码框（与 mac 一致）。</summary>
    private static string FrontMatterAsCode(string text)
    {
        if (!text.StartsWith("---\n", StringComparison.Ordinal)) return text;
        var end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        if (end < 4) return text;
        var body = text[4..end];
        var rest = text[(end + 5)..];
        return $"```\n{body}\n```\n\n{rest}";
    }

    private static (int Depth, string Content) StripQuotes(string line)
    {
        var depth = 0;
        var span = line.AsSpan();
        while (true)
        {
            var trimmed = span.TrimStart(' ');
            if (trimmed.Length > 0 && trimmed[0] == '>')
            {
                depth++;
                span = trimmed.Length > 1 && trimmed[1] == ' ' ? trimmed[2..] : trimmed[1..];
            }
            else
            {
                break;
            }
        }
        return (depth, depth == 0 ? line : span.ToString());
    }

    private static bool TryGetFence(string trimmed, out char fenceChar, out int fenceLen)
    {
        fenceChar = '\0';
        fenceLen = 0;
        if (trimmed.Length < 3 || trimmed[0] is not ('`' or '~')) return false;
        var ch = trimmed[0];
        var count = 0;
        while (count < trimmed.Length && trimmed[count] == ch) count++;
        if (count < 3) return false;
        // 反引号围栏的信息串不能再包含反引号
        if (ch == '`' && trimmed[count..].Contains('`')) return false;
        fenceChar = ch;
        fenceLen = count;
        return true;
    }

    private static bool IsClosingFence(string trimmed, char fenceChar, int fenceLen)
    {
        if (trimmed.Length < fenceLen) return false;
        var count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar) count++;
        return count >= fenceLen && count == trimmed.Length;
    }

    private static bool IsThematicBreak(string trimmed)
    {
        if (trimmed.Length < 3) return false;
        char mark = '\0';
        var count = 0;
        foreach (var ch in trimmed)
        {
            if (ch == ' ') continue;
            if (ch is not ('-' or '*' or '_')) return false;
            if (mark == '\0') mark = ch;
            else if (ch != mark) return false;
            count++;
        }
        return count >= 3;
    }

    private static bool TryParseHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        text = "";
        var marks = 0;
        while (marks < trimmed.Length && trimmed[marks] == '#') marks++;
        if (marks is < 1 or > 6 || marks >= trimmed.Length || trimmed[marks] != ' ') return false;
        level = marks;
        text = trimmed[(marks + 1)..].Trim().TrimEnd('#').TrimEnd();
        return true;
    }

    private static bool IsTableSeparator(string trimmed)
    {
        if (!trimmed.Contains('|') || !trimmed.Contains('-')) return false;
        var cells = SplitTableRow(trimmed);
        if (cells.Count == 0) return false;
        foreach (var cell in cells)
        {
            var c = cell.Trim();
            if (c.Length == 0) return false;
            var dashes = 0;
            for (var i = 0; i < c.Length; i++)
            {
                var ch = c[i];
                if (ch == '-') dashes++;
                else if (ch == ':' && (i == 0 || i == c.Length - 1)) continue;
                else return false;
            }
            if (dashes < 1) return false;
        }
        return true;
    }

    private static List<string> SplitTableRow(string row)
    {
        var trimmed = row.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];
        var cells = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i++;
            }
            else if (trimmed[i] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(trimmed[i]);
            }
        }
        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static bool TryParseListItem(string line, out int indentLevel, out string marker, out string text)
    {
        indentLevel = 0;
        marker = "";
        text = "";
        var spaces = 0;
        while (spaces < line.Length && (line[spaces] == ' ' || line[spaces] == '\t'))
        {
            spaces++;
        }
        var indentSpaces = 0;
        for (var i = 0; i < spaces; i++) indentSpaces += line[i] == '\t' ? 4 : 1;
        indentLevel = Math.Min(indentSpaces / 2, 4);

        var rest = line[spaces..];
        if (rest.Length >= 2 && rest[0] is '-' or '*' or '+' && rest[1] == ' ')
        {
            var body = rest[2..];
            if (body.StartsWith("[ ] ", StringComparison.Ordinal))
            {
                marker = "☐";
                text = body[4..];
                return true;
            }
            if (body.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
            {
                marker = "☑";
                text = body[4..];
                return true;
            }
            marker = indentLevel % 2 == 1 ? "◦" : "•";
            text = body;
            return true;
        }

        var digits = 0;
        while (digits < rest.Length && rest[digits] is >= '0' and <= '9') digits++;
        if (digits is >= 1 and <= 3 && digits + 1 < rest.Length && rest[digits] == '.' && rest[digits + 1] == ' ')
        {
            marker = rest[..(digits + 1)];
            text = rest[(digits + 2)..];
            return true;
        }

        return false;
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        var result = new List<MarkdownInline>();
        ParseInlinesInto(text, bold: false, italic: false, strike: false, result);
        return result;
    }

    private static void ParseInlinesInto(string text, bool bold, bool italic, bool strike, List<MarkdownInline> output)
    {
        var plain = new StringBuilder();
        void FlushPlain()
        {
            if (plain.Length == 0) return;
            output.Add(new MarkdownInline(MarkdownInlineKind.Text, plain.ToString(), bold, italic, strike));
            plain.Clear();
        }

        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];

            if (ch == '\n')
            {
                FlushPlain();
                output.Add(new MarkdownInline(MarkdownInlineKind.LineBreak, "\n"));
                i++;
                continue;
            }

            if (ch == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // 行内代码
            if (ch == '`')
            {
                var ticks = 0;
                while (i + ticks < text.Length && text[i + ticks] == '`') ticks++;
                var delim = text.Substring(i, ticks);
                var close = text.IndexOf(delim, i + ticks, StringComparison.Ordinal);
                if (close >= 0)
                {
                    FlushPlain();
                    var code = text[(i + ticks)..close];
                    if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ') code = code[1..^1];
                    output.Add(new MarkdownInline(MarkdownInlineKind.Code, code, bold, italic, strike));
                    i = close + ticks;
                    continue;
                }
            }

            // 图片占位（不加载网络图片）
            if (ch == '!' && i + 1 < text.Length && text[i + 1] == '[')
            {
                if (TryParseBracketLink(text, i + 1, out var alt, out _, out var endIndex))
                {
                    FlushPlain();
                    output.Add(new MarkdownInline(MarkdownInlineKind.ImagePlaceholder, alt));
                    i = endIndex;
                    continue;
                }
            }

            // 链接
            if (ch == '[')
            {
                if (TryParseBracketLink(text, i, out var label, out var url, out var endIndex))
                {
                    FlushPlain();
                    output.Add(new MarkdownInline(MarkdownInlineKind.Link, label.Length > 0 ? label : url, bold, italic, strike, url));
                    i = endIndex;
                    continue;
                }
            }

            // 粗斜体 ***
            if (!bold && !italic && MatchMarker(text, i, "***", out var closeBi))
            {
                FlushPlain();
                ParseInlinesInto(text[(i + 3)..closeBi], bold: true, italic: true, strike, output);
                i = closeBi + 3;
                continue;
            }

            // 粗体 ** 或 __
            if (!bold && (MatchMarker(text, i, "**", out var closeB) || MatchWordBoundaryMarker(text, i, "__", out closeB)))
            {
                FlushPlain();
                ParseInlinesInto(text[(i + 2)..closeB], bold: true, italic, strike, output);
                i = closeB + 2;
                continue;
            }

            // 删除线 ~~
            if (!strike && MatchMarker(text, i, "~~", out var closeS))
            {
                FlushPlain();
                ParseInlinesInto(text[(i + 2)..closeS], bold, italic, strike: true, output);
                i = closeS + 2;
                continue;
            }

            // 斜体 * 或 _
            if (!italic && (MatchSingleStar(text, i, out var closeI) || MatchWordBoundaryMarker(text, i, "_", out closeI)))
            {
                FlushPlain();
                ParseInlinesInto(text[(i + 1)..closeI], bold, italic: true, strike, output);
                i = closeI + 1;
                continue;
            }

            plain.Append(ch);
            i++;
        }

        FlushPlain();
    }

    private static bool IsEscapable(char ch) =>
        ch is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '.' or '!' or '|' or '~';

    private static bool TryParseBracketLink(string text, int openBracket, out string label, out string url, out int endIndex)
    {
        label = "";
        url = "";
        endIndex = openBracket;
        var closeBracket = text.IndexOf(']', openBracket + 1);
        if (closeBracket < 0 || closeBracket + 1 >= text.Length || text[closeBracket + 1] != '(') return false;
        var closeParen = text.IndexOf(')', closeBracket + 2);
        if (closeParen < 0) return false;
        var innerUrl = text[(closeBracket + 2)..closeParen].Trim();
        if (innerUrl.Contains('\n')) return false;
        // 去掉可选标题，例如 (https://example.com "title")
        var space = innerUrl.IndexOf(' ');
        if (space > 0) innerUrl = innerUrl[..space];
        if (innerUrl.StartsWith('<') && innerUrl.EndsWith('>') && innerUrl.Length > 2) innerUrl = innerUrl[1..^1];
        label = text[(openBracket + 1)..closeBracket];
        url = innerUrl;
        endIndex = closeParen + 1;
        return true;
    }

    private static bool MatchMarker(string text, int start, string marker, out int closeIndex)
    {
        closeIndex = -1;
        if (!text.AsSpan(start).StartsWith(marker.AsSpan(), StringComparison.Ordinal)) return false;
        var innerStart = start + marker.Length;
        if (innerStart >= text.Length || char.IsWhiteSpace(text[innerStart])) return false;
        var close = text.IndexOf(marker, innerStart, StringComparison.Ordinal);
        if (close <= innerStart || char.IsWhiteSpace(text[close - 1])) return false;
        closeIndex = close;
        return true;
    }

    private static bool MatchSingleStar(string text, int start, out int closeIndex)
    {
        closeIndex = -1;
        if (text[start] != '*' || (start + 1 < text.Length && text[start + 1] == '*')) return false;
        var innerStart = start + 1;
        if (innerStart >= text.Length || char.IsWhiteSpace(text[innerStart])) return false;
        var close = text.IndexOf('*', innerStart);
        if (close <= innerStart || char.IsWhiteSpace(text[close - 1])) return false;
        closeIndex = close;
        return true;
    }

    private static bool MatchWordBoundaryMarker(string text, int start, string marker, out int closeIndex)
    {
        closeIndex = -1;
        if (start > 0 && char.IsLetterOrDigit(text[start - 1])) return false;
        if (!MatchMarker(text, start, marker, out var close)) return false;
        var after = close + marker.Length;
        if (after < text.Length && char.IsLetterOrDigit(text[after])) return false;
        closeIndex = close;
        return true;
    }
}
