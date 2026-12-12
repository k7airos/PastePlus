using Microsoft.UI.Dispatching;
using PastePlus.App.Views;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;
using PastePlus.Native.Clipboard;
using PastePlus.Native.Shell;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Services;

internal abstract record CollectionExportStatus(string GroupName)
{
    public sealed record Started(string GroupName) : CollectionExportStatus(GroupName);
    public sealed record AlreadyExporting(string GroupName) : CollectionExportStatus(GroupName);
    public sealed record Succeeded(string GroupName, CollectionMarkdownExportResult Result) : CollectionExportStatus(GroupName);
    public sealed record Empty(string GroupName) : CollectionExportStatus(GroupName);
    public sealed record Failed(string GroupName, string Reason) : CollectionExportStatus(GroupName);
}

internal readonly record struct CollectionExportBanner(
    string Message,
    string Glyph,
    Color Tint,
    string? ActionLabel = null,
    Action? Action = null);

/// <summary>
/// 收藏夹一键导出为 Markdown 的后台调度与状态追踪（对齐 macOS AppState+CollectionExport）。
/// </summary>
public sealed class CollectionExportService
{
    private readonly HistoryService _history;
    private readonly SettingsService _settings;
    private readonly Notifier _notifier;
    private readonly DispatcherQueue _dispatcher;
    private readonly Lock _gate = new();
    private readonly HashSet<Guid> _exportingGroupIds = [];
    private readonly Dictionary<Guid, CancellationTokenSource> _activeExports = [];
    private bool _disposed;

    internal CollectionExportService(
        HistoryService history,
        SettingsService settings,
        Notifier notifier,
        DispatcherQueue dispatcher)
    {
        _history = history;
        _settings = settings;
        _notifier = notifier;
        _dispatcher = dispatcher;
    }

    public event EventHandler? ExportingStateChanged;

    public bool IsExporting(Guid groupId)
    {
        lock (_gate)
        {
            return _exportingGroupIds.Contains(groupId);
        }
    }

    public void CancelAll()
    {
        List<CancellationTokenSource> pending;
        lock (_gate)
        {
            _disposed = true;
            pending = [.. _activeExports.Values];
            _activeExports.Clear();
            _exportingGroupIds.Clear();
        }
        foreach (var cts in pending)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        NotifyStateChanged();
    }

    internal void ExportCollectionAsMarkdown(ClipboardGroup group, Action<CollectionExportStatus>? onStatus = null)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) return;
            if (!_exportingGroupIds.Add(group.Id))
            {
                DispatchStatus(onStatus, new CollectionExportStatus.AlreadyExporting(group.Name));
                return;
            }
            cts = new CancellationTokenSource();
            _activeExports[group.Id] = cts;
        }

        NotifyStateChanged();
        DispatchStatus(onStatus, new CollectionExportStatus.Started(group.Name));
        _ = Task.Run(() => RunExport(group, cts, onStatus));
    }

    public static void RevealExportedMarkdown(string markdownPath, string directoryPath)
    {
        var target = File.Exists(markdownPath) ? markdownPath : directoryPath;
        FileExplorer.Reveal(target);
    }

    internal static CollectionExportBanner FormatBanner(CollectionExportStatus status, Palette palette) => status switch
    {
        CollectionExportStatus.Started or CollectionExportStatus.AlreadyExporting =>
            new(L($"正在后台导出「{status.GroupName}」…", $"Exporting \"{status.GroupName}\" in background…"), Icons.Export, palette.Accent),
        CollectionExportStatus.Succeeded(var name, var result) =>
            new(
                result.MissingImageCount > 0
                    ? L($"已导出「{name}」（{result.RecordCount} 条，{result.MissingImageCount} 张图片缺失）", $"Exported \"{name}\" ({result.RecordCount} items, {result.MissingImageCount} missing images)")
                    : L($"已导出「{name}」（{result.RecordCount} 条）", $"Exported \"{name}\" ({result.RecordCount} items)"),
                Icons.Check,
                palette.Success,
                RecordExportActions.RevealLabel,
                () => RevealExportedMarkdown(result.MarkdownFilePath, result.DirectoryPath)),
        CollectionExportStatus.Empty(var name) =>
            new(L($"收藏夹「{name}」是空的，没有可导出的内容", $"Collection \"{name}\" is empty"), Icons.Folder, palette.TextMuted),
        CollectionExportStatus.Failed(var name, var reason) =>
            new(L($"导出「{name}」失败：{reason}", $"Failed to export \"{name}\": {reason}"), Icons.Warning, palette.Danger),
        _ => new("", Icons.Info, palette.TextMuted),
    };

    private void RunExport(ClipboardGroup group, CancellationTokenSource cts, Action<CollectionExportStatus>? onStatus)
    {
        try
        {
            var token = cts.Token;
            token.ThrowIfCancellationRequested();

            var configuredPath = _settings.Current.MarkdownExportDirectoryPath;
            var fallbackDirectory = ExportPaths.SystemDownloads();
            var records = _history.ListGroupRecordsForExport(group.Id);
            token.ThrowIfCancellationRequested();

            var result = CollectionMarkdownExport.ExportToConfiguredDirectory(
                group.Name,
                records,
                configuredPath,
                fallbackDirectory,
                resolveImagePath: _history.ImageFilePath,
                convertToPng: TryConvertImageToPng,
                cancellationToken: token);

            Log.Info($"导出收藏夹 Markdown 成功 id={group.Id} records={result.RecordCount} images={result.ExportedImageCount} missing={result.MissingImageCount} fallback={result.UsedFallbackDirectory}");

            var title = L($"已导出「{group.Name}」", $"Exported \"{group.Name}\"");
            var parentDir = Path.GetDirectoryName(result.DirectoryPath);
            var parentFolderName = ExportDirectory.DisplayFolderName(
                string.IsNullOrEmpty(parentDir) ? result.DirectoryPath : parentDir);
            var body = FormatNotificationBody(result, parentFolderName);
            var revealTarget = File.Exists(result.MarkdownFilePath) ? result.MarkdownFilePath : result.DirectoryPath;
            _notifier.ShowWithReveal(title, body, RecordExportActions.RevealLabel, revealTarget);
            DispatchStatus(onStatus, new CollectionExportStatus.Succeeded(group.Name, result));
        }
        catch (OperationCanceledException)
        {
            // 退出时主动取消，不弹出失败提示。
        }
        catch (EmptyCollectionExportException)
        {
            if (onStatus is not null)
            {
                DispatchStatus(onStatus, new CollectionExportStatus.Empty(group.Name));
            }
            else
            {
                _notifier.Show("PastePlus", L($"收藏夹「{group.Name}」是空的，没有可导出的内容。", $"Collection \"{group.Name}\" is empty; nothing to export."));
            }
        }
        catch (Exception error)
        {
            Log.Error($"导出收藏夹「{group.Name}」失败（id={group.Id}）", error);
            var title = L($"导出「{group.Name}」失败", $"Failed to export \"{group.Name}\"");
            _notifier.Show(title, error.Message);
            DispatchStatus(onStatus, new CollectionExportStatus.Failed(group.Name, error.Message));
        }
        finally
        {
            lock (_gate)
            {
                if (_activeExports.TryGetValue(group.Id, out var current) && ReferenceEquals(current, cts))
                {
                    _activeExports.Remove(group.Id);
                    _exportingGroupIds.Remove(group.Id);
                }
            }
            cts.Dispose();
            NotifyStateChanged();
        }
    }

    private static byte[]? TryConvertImageToPng(string path)
    {
        try
        {
            return ImageCodec.TranscodeFileAsync(path, ImageExportFormat.Png).GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            Log.Warn($"导出收藏夹图片转 PNG 失败（{path}）：{error.Message}");
            return null;
        }
    }

    private static string FormatNotificationBody(CollectionMarkdownExportResult result, string parentFolderName)
    {
        var zhParts = new List<string>(3) { $"共 {result.RecordCount} 条记录" };
        var enParts = new List<string>(3) { result.RecordCount == 1 ? "1 item" : $"{result.RecordCount} items" };
        if (result.ExportedImageCount > 0)
        {
            zhParts.Add($"{result.ExportedImageCount} 张图片");
            enParts.Add(result.ExportedImageCount == 1 ? "1 image" : $"{result.ExportedImageCount} images");
        }
        if (result.MissingImageCount > 0)
        {
            zhParts.Add($"{result.MissingImageCount} 张图片缺失");
            enParts.Add(result.MissingImageCount == 1 ? "1 missing image" : $"{result.MissingImageCount} missing images");
        }

        var zhSummary = string.Join("、", zhParts);
        var enSummary = string.Join(", ", enParts);

        var zhLocation = result.UsedFallbackDirectory
            ? $"原目录不可用，已保存到「{parentFolderName}」。点击在文件资源管理器中查看。"
            : $"已保存到「{parentFolderName}」。点击在文件资源管理器中查看。";
        var enLocation = result.UsedFallbackDirectory
            ? $"Configured folder unavailable; saved to \"{parentFolderName}\". Click to reveal in File Explorer."
            : $"Saved to \"{parentFolderName}\". Click to reveal in File Explorer.";

        return L($"{zhSummary}，{zhLocation}", $"{enSummary}. {enLocation}");
    }

    private void DispatchStatus(Action<CollectionExportStatus>? onStatus, CollectionExportStatus status)
    {
        if (onStatus is null) return;
        _dispatcher.TryEnqueue(() => onStatus(status));
    }

    private void NotifyStateChanged()
    {
        if (_dispatcher.HasThreadAccess) ExportingStateChanged?.Invoke(this, EventArgs.Empty);
        else _dispatcher.TryEnqueue(() => ExportingStateChanged?.Invoke(this, EventArgs.Empty));
    }
}
