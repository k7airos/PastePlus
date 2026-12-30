using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Native.Clipboard;
using Windows.Graphics;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>从哪种历史面板打开的预览窗：贴边的卡片栏/晾衣架，或跟随光标/托盘小面板。</summary>
internal enum RecordPreviewPlace
{
    Panel,
    Dropdown,
}

/// <summary>预览窗的位置计算上下文（以当前显示器工作区左上角为原点、DIP 坐标计算，再按缩放转物理像素）。</summary>
internal sealed record RecordPreviewStageContext(RecordPreviewStage Stage, double Scale, PointInt32 ScreenOrigin)
{
    public RectInt32 ToPhysical(PreviewRect rect) => new(
        ScreenOrigin.X + (int)Math.Round(rect.X * Scale),
        ScreenOrigin.Y + (int)Math.Round(rect.Y * Scale),
        Math.Max(1, (int)Math.Round(rect.Width * Scale)),
        Math.Max(1, (int)Math.Round(rect.Height * Scale)));
}

/// <summary>能带着预览窗一起工作的历史面板。</summary>
internal interface IRecordPreviewHost
{
    bool IsPreviewHostVisible { get; }
    RecordPreviewStageContext? PreviewStage { get; }
    Palette PreviewPalette { get; }
    void CloseHostPanel();
}

internal enum RecordPreviewZoomChange
{
    Larger,
    Smaller,
    Fit,
}

/// <summary>可预览的一条历史项目。</summary>
internal abstract record RecordPreviewItem(Guid Id, string FileName, string RelativeAge, string ContentSignature)
{
    public sealed record Record(ClipboardRecord Value, string? ImagePath, string Age)
        : RecordPreviewItem(
            Value.Id,
            Value.Kind == ClipboardKind.File && Value.FilePaths.Length == 1
                ? Path.GetFileName(Value.FilePaths[0].TrimEnd('\\'))
                : "",
            Age,
            $"{Value.Kind}:{Value.ContentHash}:{Value.Text?.Length}:{ImagePath}");

    public sealed record Todo(TodoRecord Value, string Age)
        : RecordPreviewItem(Value.Id, "", Age, $"todo:{Value.Title}:{Value.Detail}");

    public sealed record Qr(QrRecord Value, string ImagePath, string Age)
        : RecordPreviewItem(Value.Id, "", Age, $"qr:{Value.Content}:{ImagePath}");

    public sealed record Group(ClipboardGroupSummary Summary)
        : RecordPreviewItem(Summary.Id, Summary.Group.Name, "", $"group:{Summary.Id}:{Summary.MemberCount}");

    public sealed record Incoming(IncomingTransfer Transfer)
        : RecordPreviewItem(Guid.Empty, Transfer.Item.Title, "", $"incoming:{Transfer.Item.Title}");

    public static RecordPreviewItem FromRecord(ClipboardRecord record, string? imagePath, DateTimeOffset now) =>
        new Record(record, imagePath, TimeLabel.Format(record.CreatedAt, now));

    public static RecordPreviewItem FromTodo(TodoRecord todo, DateTimeOffset now) =>
        new Todo(todo, TimeLabel.Format(todo.Created, now));

    public static RecordPreviewItem FromQr(QrRecord qr, string imagePath, DateTimeOffset now) =>
        new Qr(qr, imagePath, TimeLabel.Format(qr.Created, now));
}

internal sealed record RecordPreviewRequest(RecordPreviewItem Item, string Query);

/// <summary>后台读好、排好版的预览内容。</summary>
internal abstract record RecordPreviewContent
{
    public bool IsImage => this is ImageContent;

    public sealed record ImageContent(string Path, int Width, int Height, RecordPreviewZoom Zoom) : RecordPreviewContent;

    public sealed record TextContent(
        string DisplayText,
        string? LinkUrl,
        IReadOnlyList<MarkdownBlock>? Blocks,
        IReadOnlyList<TextMatchRange> Matches,
        string Query,
        int CharCount,
        bool CanFormat,
        bool IsFormatted,
        bool IsTruncated) : RecordPreviewContent;

    public sealed record FilesContent(string[] Paths, FileRecordSummary Summary) : RecordPreviewContent;

    public sealed record MessageContent(string Glyph, string Text) : RecordPreviewContent;

    public string DetailText => this switch
    {
        ImageContent img => $"{img.Width} × {img.Height}",
        TextContent txt => txt.IsTruncated
            ? L($"只显示开头 {txt.CharCount} 字", $"First {txt.CharCount} chars only")
            : L($"{txt.CharCount} 个字符", $"{txt.CharCount} chars"),
        FilesContent files => files.Paths.Length == 1
            ? string.Join(" · ", new[] { files.Summary.TypeTitle, files.Summary.SizeText }.Where(s => !string.IsNullOrEmpty(s)))
            : L($"{files.Paths.Length} 个项目", $"{files.Paths.Length} items"),
        _ => "",
    };
}

/// <summary>预览内容的后台加载器（图片尺寸、文本文件读取、Markdown 解析、长行折行与搜索匹配）。</summary>
internal static class RecordPreviewLoader
{
    public static async Task<RecordPreviewContent> LoadAsync(
        RecordPreviewItem item,
        string query,
        bool prefersSource,
        Func<string, bool>? isReceivedFile,
        CancellationToken cancel)
    {
        return await Task.Run(async () =>
        {
            cancel.ThrowIfCancellationRequested();
            return item switch
            {
                RecordPreviewItem.Record rec => await LoadRecordAsync(rec.Value, rec.ImagePath, query, prefersSource, isReceivedFile, cancel).ConfigureAwait(false),
                RecordPreviewItem.Todo todo => LoadText(
                    string.IsNullOrWhiteSpace(todo.Value.Detail) ? todo.Value.Title : $"{todo.Value.Title}\n\n{todo.Value.Detail.Trim()}",
                    linkUrl: null,
                    isMarkdownFile: false,
                    isTruncated: false,
                    query,
                    prefersSource),
                RecordPreviewItem.Qr qr => await LoadImageAsync(qr.ImagePath, cancel).ConfigureAwait(false)
                    ?? new RecordPreviewContent.MessageContent(Icons.Image, L("图片文件不可用", "Image unavailable")),
                RecordPreviewItem.Group => new RecordPreviewContent.MessageContent(Icons.Folder, L("按空格或回车打开这个收藏夹", "Press Space or Enter to open this folder")),
                RecordPreviewItem.Incoming => new RecordPreviewContent.MessageContent(Icons.Clock, L("传完后才能查看", "Available once the transfer finishes")),
                _ => new RecordPreviewContent.MessageContent(Icons.Info, L("无法预览此记录", "Cannot preview this item")),
            };
        }, cancel).ConfigureAwait(false);
    }

    private static async Task<RecordPreviewContent> LoadRecordAsync(
        ClipboardRecord record,
        string? imagePath,
        string query,
        bool prefersSource,
        Func<string, bool>? isReceivedFile,
        CancellationToken cancel)
    {
        switch (record.Kind)
        {
            case ClipboardKind.Image:
                if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath))
                    return new RecordPreviewContent.MessageContent(Icons.Image, L("图片文件不可用", "Image unavailable"));
                return await LoadImageAsync(imagePath, cancel).ConfigureAwait(false)
                    ?? new RecordPreviewContent.MessageContent(Icons.Image, L("图片文件不可用", "Image unavailable"));

            case ClipboardKind.File:
                return await LoadFilesAsync(record.FilePaths, query, prefersSource, isReceivedFile, cancel).ConfigureAwait(false);

            case ClipboardKind.Link:
                return LoadText(record.Text ?? record.UrlString ?? record.Preview, record.UrlString, isMarkdownFile: false, isTruncated: false, query, prefersSource);

            default:
                return LoadText(record.Text ?? record.Preview, linkUrl: null, isMarkdownFile: false, isTruncated: false, query, prefersSource);
        }
    }

    private static async Task<RecordPreviewContent?> LoadImageAsync(string path, CancellationToken cancel)
    {
        if (!File.Exists(path)) return null;
        var size = await ImageCodec.TryReadPixelSizeAsync(path, cancel).ConfigureAwait(false);
        if (size is not { } s) return null;
        return new RecordPreviewContent.ImageContent(path, s.Width, s.Height, new RecordPreviewZoom(1, 1, 1, IsTall: false));
    }

    private static async Task<RecordPreviewContent> LoadFilesAsync(
        string[] paths,
        string query,
        bool prefersSource,
        Func<string, bool>? isReceivedFile,
        CancellationToken cancel)
    {
        var summary = FileRecordSummary.For(paths, FileRecordSummary.Read, isReceivedFile is null ? null : path => isReceivedFile(path));
        if (paths.Length != 1 || !summary.FirstExists) return new RecordPreviewContent.FilesContent(paths, summary);

        var path = paths[0];
        if (Directory.Exists(path)) return new RecordPreviewContent.FilesContent(paths, summary);

        if (RecordPreviewText.IsImageFile(path))
        {
            var img = await LoadImageAsync(path, cancel).ConfigureAwait(false);
            if (img is not null) return img;
            return new RecordPreviewContent.FilesContent(paths, summary);
        }

        if (!RecordPreviewText.IsTextFile(path)) return new RecordPreviewContent.FilesContent(paths, summary);

        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var limit = RecordPreviewText.MaximumFileBytes;
            var buffer = new byte[Math.Min((int)Math.Min(file.Length, limit + 1), limit + 1)];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await file.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancel).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }
            if (total == 0) return new RecordPreviewContent.FilesContent(paths, summary);
            var isTruncated = total > limit;
            var slice = buffer.AsSpan(0, isTruncated ? limit : total);
            var text = RecordPreviewText.DecodeText(slice, isTruncated);
            if (text is null) return new RecordPreviewContent.FilesContent(paths, summary);
            return LoadText(text, linkUrl: null, isMarkdownFile: RecordPreviewText.IsMarkdownFile(path), isTruncated, query, prefersSource);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            Log.Warn($"预览文本文件失败：{error.GetType().Name}");
            return new RecordPreviewContent.FilesContent(paths, summary);
        }
    }

    private static RecordPreviewContent LoadText(
        string text,
        string? linkUrl,
        bool isMarkdownFile,
        bool isTruncated,
        string query,
        bool prefersSource)
    {
        var isMarkdown = linkUrl is null && (isMarkdownFile || RecordPreviewText.LooksLikeMarkdown(text));
        var canFormat = isMarkdown && text.Length <= RecordPreviewText.MaximumFormattedLength;
        IReadOnlyList<MarkdownBlock>? blocks = null;
        if (canFormat && !prefersSource)
        {
            var parsed = RecordPreviewMarkdownParser.Parse(text);
            if (parsed.Count > 0) blocks = parsed;
        }
        var isFormatted = blocks is not null;
        var display = RecordPreviewText.FoldLongLines(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
        var matches = RecordPreviewText.Matches(query, display);
        return new RecordPreviewContent.TextContent(display, linkUrl, blocks, matches, query, text.Length, canFormat, isFormatted, isTruncated);
    }
}
