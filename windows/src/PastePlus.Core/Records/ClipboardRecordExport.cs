using System.Text;
using PastePlus.Core.Models;
using PastePlus.Core.Settings;

namespace PastePlus.Core.Records;

/// <summary>导出原始历史内容，支持自动命名下载（不覆盖）与显式路径另存为。</summary>
public static class ClipboardRecordExport
{
    /// <summary>若文件记录仅包含单个已存在的本地图片文件，返回其路径；否则返回 null。</summary>
    public static string? SingleImageFilePath(ClipboardRecord record) =>
        SingleRegularFilePath(record) is { } path && ClipboardContentPolicy.IsImageFile(path) ? path : null;

    /// <summary>记录是否可按图片导出（图片记录本身，或指向单个已存在图片文件的文件记录）。</summary>
    public static bool IsImageExportable(ClipboardRecord record) =>
        record.Kind == ClipboardKind.Image || SingleImageFilePath(record) is not null;

    /// <summary>为「另存为…」保存框推算默认扩展名（不含前导点，且满足 Win32 SaveFileDialog 校验规则）。</summary>
    public static string SuggestedSaveAsExtension(ClipboardRecord record, ImageExportFormat format = ImageExportFormat.Png)
    {
        if (IsImageExportable(record))
            return ImageExport.FileExtension(format);
        if (SingleRegularFilePath(record) is { } filePath)
        {
            var extension = Path.GetExtension(filePath).TrimStart('.');
            if (extension.Length is > 0 and <= 32
                && extension.IndexOfAny(['\0', '\\', '/', ':', '*', '?', '"', '<', '>', '|', ';', '.']) < 0)
            {
                return extension.ToLowerInvariant();
            }
        }
        return "txt";
    }

    public static string Save(ClipboardRecord record, string? imagePath, string directory) =>
        SaveAsync(record, imagePath, directory, ImageExportFormat.Png).GetAwaiter().GetResult();

    public static async Task<string> SaveAsync(
        ClipboardRecord record,
        string? imagePath,
        string directory,
        ImageExportFormat format = ImageExportFormat.Png,
        Func<string, Task<byte[]>>? transcodeImageAsync = null)
    {
        var singleImageFile = SingleImageFilePath(record);
        if (record.Kind == ClipboardKind.File && singleImageFile is null)
            return await Task.Run(() => SaveFiles(record, directory)).ConfigureAwait(false);

        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".PastePlus-{Guid.NewGuid():N}.tmp");
        try
        {
            var isImage = record.Kind == ClipboardKind.Image || singleImageFile is not null;
            var extension = isImage ? "." + ImageExport.FileExtension(format) : ".txt";
            if (isImage)
            {
                var sourcePath = record.Kind == ClipboardKind.Image ? imagePath : singleImageFile;
                await WriteImageToTemporaryAsync(sourcePath, temporary, format, transcodeImageAsync).ConfigureAwait(false);
            }
            else
            {
                await File.WriteAllTextAsync(temporary, record.Text ?? record.UrlString ?? record.Preview, new UTF8Encoding(false)).ConfigureAwait(false);
            }

            return MoveToUniqueDestination(temporary, directory, $"PastePlus-{record.Id:D}", extension);
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
        }
    }

    /// <summary>导出到用户指定的目标路径（另存为），允许覆盖用户已在保存框确认的同名文件。</summary>
    public static async Task ExportToAsync(
        ClipboardRecord record,
        string? imagePath,
        string destinationPath,
        ImageExportFormat format = ImageExportFormat.Png,
        Func<string, Task<byte[]>>? transcodeImageAsync = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var fullDestination = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullDestination);
        if (string.IsNullOrEmpty(directory))
            throw new IOException(L("无效的保存路径", "Invalid destination path"));

        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".PastePlus-{Guid.NewGuid():N}.tmp");
        try
        {
            if (record.Kind == ClipboardKind.Image)
            {
                await WriteImageToTemporaryAsync(imagePath, temporary, format, transcodeImageAsync).ConfigureAwait(false);
            }
            else if (record.Kind == ClipboardKind.File)
            {
                if (SingleImageFilePath(record) is { } singleImage)
                {
                    await WriteImageToTemporaryAsync(singleImage, temporary, format, transcodeImageAsync).ConfigureAwait(false);
                }
                else if (SingleRegularFilePath(record) is { } singleFile)
                {
                    await Task.Run(() =>
                    {
                        if (File.GetAttributes(singleFile).HasFlag(FileAttributes.ReparsePoint))
                            throw new IOException(L("暂不下载符号链接，请在资源管理器中复制", "Symbolic links are not downloaded. Copy them in File Explorer instead."));
                        File.Copy(singleFile, temporary, overwrite: true);
                    }).ConfigureAwait(false);
                }
                else
                {
                    await File.WriteAllTextAsync(temporary, record.Text ?? record.UrlString ?? record.Preview, new UTF8Encoding(false)).ConfigureAwait(false);
                }
            }
            else
            {
                await File.WriteAllTextAsync(temporary, record.Text ?? record.UrlString ?? record.Preview, new UTF8Encoding(false)).ConfigureAwait(false);
            }

            File.Move(temporary, fullDestination, overwrite: true);
        }
        finally
        {
            TryDeleteTemporaryFile(temporary);
        }
    }

    private static string? SingleRegularFilePath(ClipboardRecord record)
    {
        if (record.Kind != ClipboardKind.File || string.IsNullOrWhiteSpace(record.Text)) return null;
        var paths = record.Text
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        if (paths.Length != 1) return null;
        var path = paths[0];
        return File.Exists(path) && !Directory.Exists(path) ? path : null;
    }

    private static async Task WriteImageToTemporaryAsync(
        string? sourcePath,
        string temporary,
        ImageExportFormat format,
        Func<string, Task<byte[]>>? transcodeImageAsync)
    {
        if (sourcePath is null || !File.Exists(sourcePath))
            throw new FileNotFoundException(L("图片文件已不存在", "Image file no longer exists"));
        if (ImageExport.MatchesFormat(sourcePath, format))
        {
            await Task.Run(() => File.Copy(sourcePath, temporary, overwrite: true)).ConfigureAwait(false);
            return;
        }
        if (transcodeImageAsync is null)
            throw new InvalidOperationException("Image transcoder is required when exporting to a different format.");
        var encoded = await transcodeImageAsync(sourcePath).ConfigureAwait(false);
        await File.WriteAllBytesAsync(temporary, encoded).ConfigureAwait(false);
    }

    private static void TryDeleteTemporaryFile(string temporary)
    {
        try { if (File.Exists(temporary)) File.Delete(temporary); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 构造传给 <c>explorer.exe</c> 的安全定位参数（<c>/select,"&lt;path&gt;"</c>）。
    /// 拒绝包含引号或控制字符的路径并裁掉尾部斜杠，避免命令参数逃逸；目标不存在时回退打开已存在的父目录。
    /// </summary>
    public static string? BuildExplorerRevealArguments(
        string? path,
        Func<string, bool>? targetExists = null,
        Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path.IndexOfAny(['"', '\0', '\r', '\n']) >= 0) return null;

        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        if (fullPath.IndexOfAny(['"', '\0', '\r', '\n']) >= 0) return null;

        var checkTarget = targetExists ?? (p => File.Exists(p) || Directory.Exists(p));
        var checkDirectory = directoryExists ?? Directory.Exists;

        if (checkTarget(fullPath))
        {
            if (IsPathRoot(fullPath)) return fullPath;
            return $"/select,\"{fullPath.TrimEnd('\\', '/')}\"";
        }

        var parent = Path.GetDirectoryName(fullPath.TrimEnd('\\', '/'));
        if (!string.IsNullOrWhiteSpace(parent) && checkDirectory(parent))
        {
            if (IsPathRoot(parent)) return parent;
            return $"\"{parent.TrimEnd('\\', '/')}\"";
        }

        return null;
    }

    private static bool IsPathRoot(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        return !string.IsNullOrEmpty(root) && string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>直接导出原始 PNG 字节（用于未关联历史记录的钉图），不覆盖已有文件。</summary>
    public static string SavePng(byte[] png, string directory, DateTimeOffset? now = null) =>
        SaveImage(png, directory, ImageExportFormat.Png, now);

    /// <summary>直接导出编码后的图片字节（用于未关联历史记录的钉图），不覆盖已有文件。</summary>
    public static string SaveImage(byte[] imageBytes, string directory, ImageExportFormat format = ImageExportFormat.Png, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0) throw new ArgumentException(L("图片内容为空", "Image content is empty"), nameof(imageBytes));
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".PastePlus-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, imageBytes);
            var stamp = (now ?? DateTimeOffset.Now).ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var extension = "." + ImageExport.FileExtension(format);
            return MoveToUniqueDestination(temporary, directory, $"PastePlus-{stamp}", extension);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string MoveToUniqueDestination(string temporary, string directory, string baseName, string extension)
    {
        for (var suffix = 0; ; suffix++)
        {
            var name = baseName + (suffix == 0 ? "" : $"-{suffix}") + extension;
            var destination = Path.Combine(directory, name);
            try
            {
                File.Move(temporary, destination, overwrite: false);
                return destination;
            }
            catch (IOException) when (File.Exists(destination)) { }
        }
    }

    private static string SaveFiles(ClipboardRecord record, string directory)
    {
        var sources = record.FilePaths;
        if (sources.Length == 0 || sources.Any(path => !File.Exists(path) && !Directory.Exists(path))) throw new FileNotFoundException(L("文件已不存在", "File no longer exists"));
        var fullDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (sources.Any(source => Directory.Exists(source) && fullDirectory.StartsWith(Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new IOException(L("不能把文件夹下载到它自身内部，请选择其他下载位置", "Cannot download a folder into itself. Choose a different location."));
        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, ".PastePlus-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var source in sources)
            {
                if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(L("暂不下载符号链接，请在资源管理器中复制", "Symbolic links are not downloaded. Copy them in File Explorer instead."));
                var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar));
                if (string.IsNullOrEmpty(name)) throw new IOException(L("不能下载整个磁盘根目录", "Cannot download an entire drive root."));
                var target = Path.Combine(staging, name);
                for (var suffix = 1; File.Exists(target) || Directory.Exists(target); suffix++) target = Path.Combine(staging, $"{Path.GetFileNameWithoutExtension(name)}-{suffix}{Path.GetExtension(name)}");
                if (Directory.Exists(source)) CopyDirectory(source, target); else File.Copy(source, target);
            }
            for (var suffix = 0; ; suffix++)
            {
                var name = "PastePlus-files-" + record.Id.ToString("N") + (suffix == 0 ? "" : $"-{suffix}");
                var destination = Path.Combine(directory, name);
                if (Directory.Exists(destination) || File.Exists(destination)) continue;
                try
                {
                    Directory.Move(staging, destination);
                    return destination;
                }
                catch (IOException) when (Directory.Exists(destination) || File.Exists(destination)) { }
            }
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(L("暂不下载符号链接或目录联接，请在资源管理器中复制", "Symbolic links and junctions are not downloaded. Copy them in File Explorer instead."));
        Directory.CreateDirectory(destination);
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(L("目录含符号链接或目录联接，请在资源管理器中复制", "Folder contains symbolic links or junctions. Copy it in File Explorer instead."));
            var target = Path.Combine(destination, Path.GetFileName(path));
            if (Directory.Exists(path)) CopyDirectory(path, target); else File.Copy(path, target);
        }
    }
}
