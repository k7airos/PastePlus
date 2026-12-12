using System.Globalization;
using System.Text;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;

namespace PastePlus.Core.Storage;

public sealed record CollectionMarkdownExportResult
{
    public required string DirectoryPath { get; init; }
    public required string MarkdownFilePath { get; init; }
    public string? ImagesDirectoryPath { get; init; }
    public int RecordCount { get; init; }
    public int ExportedImageCount { get; init; }
    public int MissingImageCount { get; init; }
    public bool UsedFallbackDirectory { get; init; }
}

public sealed class EmptyCollectionExportException()
    : InvalidOperationException(L("收藏夹是空的，没有可导出的内容。", "Collection is empty; nothing to export."));

/// <summary>
/// 将收藏夹中的记录导出为包含 Markdown 文件与本地图片资源的独立文件夹（对齐 macOS ClipboardCollectionMarkdownExport）。
/// </summary>
public static class CollectionMarkdownExport
{
    private static readonly HashSet<char> ForbiddenFilenameChars =
        ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    private static readonly HashSet<string> WindowsReservedBasenames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly HashSet<string> DirectCopyImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg",
    };

    private static readonly char[] EdgeTrimChars = [' ', '.', '-'];
    private static readonly char[] NewlineTrimChars = ['\r', '\n', '\u0085', '\u2028', '\u2029'];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string SanitizeName(string? rawName)
    {
        var trimmed = (rawName ?? "").Trim();
        var replaced = new StringBuilder(trimmed.Length);
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if ((rune.IsBmp && ForbiddenFilenameChars.Contains((char)rune.Value))
                || Rune.IsControl(rune)
                || rune.Value is '\u0085' or '\u2028' or '\u2029')
            {
                replaced.Append('-');
            }
            else
            {
                replaced.Append(rune.ToString());
            }
        }

        // 连续空白合并为单个空格，连续 '-' 合并为单个 '-'。
        var collapsed = new StringBuilder(replaced.Length);
        var lastWasSpace = false;
        var lastWasDash = false;
        foreach (var rune in replaced.ToString().EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (!lastWasSpace)
                {
                    collapsed.Append(' ');
                    lastWasSpace = true;
                }
                lastWasDash = false;
            }
            else if (rune.Value == '-')
            {
                if (!lastWasDash)
                {
                    collapsed.Append('-');
                    lastWasDash = true;
                }
                lastWasSpace = false;
            }
            else
            {
                collapsed.Append(rune.ToString());
                lastWasSpace = false;
                lastWasDash = false;
            }
        }

        var cleaned = collapsed.ToString().Trim(EdgeTrimChars);

        // 按字素簇（grapheme cluster）截断至 64，避免拆断中文或复合 Emoji。
        cleaned = TruncateTextElements(cleaned, 64).Trim(EdgeTrimChars);
        if (cleaned.Length == 0) return L("收藏夹", "Collection");

        var dotIndex = cleaned.IndexOf('.');
        var basename = dotIndex >= 0 ? cleaned[..dotIndex] : cleaned;
        if (WindowsReservedBasenames.Contains(basename))
        {
            cleaned = TruncateTextElements("_" + cleaned, 64).Trim(EdgeTrimChars);
        }

        return cleaned.Length == 0 ? L("收藏夹", "Collection") : cleaned;
    }

    public static CollectionMarkdownExportResult Export(
        string collectionName,
        IReadOnlyList<ClipboardRecord> records,
        string parentDirectory,
        Func<ClipboardRecord, string?>? resolveImagePath = null,
        Func<string, byte[]?>? convertToPng = null,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);

        if (records.Count == 0) throw new EmptyCollectionExportException();
        cancellationToken.ThrowIfCancellationRequested();

        var safeName = SanitizeName(collectionName);
        var stamp = (now ?? DateTimeOffset.Now).ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var folderBase = $"{safeName}-{stamp}";

        var fullParent = Path.GetFullPath(parentDirectory);
        Directory.CreateDirectory(fullParent);

        var staging = Path.Combine(fullParent, $".PastePlus-md-{Guid.NewGuid():D}.tmp");
        Directory.CreateDirectory(staging);

        try
        {
            var imagesDir = Path.Combine(staging, "images");
            var createdImagesDir = false;
            var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var exportedImagesBySourcePath = new Dictionary<string, string>(pathComparer);
            var nextImageIndex = 1;
            var exportedImageCount = 0;
            var missingImageCount = 0;
            var blocks = new List<string>(records.Count);

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (record.Kind)
                {
                    case ClipboardKind.Text:
                    {
                        var content = (record.Text ?? record.Preview).Trim(NewlineTrimChars);
                        if (content.Length > 0) blocks.Add(content);
                        break;
                    }

                    case ClipboardKind.Link:
                    {
                        var raw = (record.Text ?? record.UrlString ?? record.Preview).Trim();
                        if (raw.Length > 0)
                        {
                            if (record.UrlString is { } url
                                && string.Equals(raw, url, StringComparison.Ordinal)
                                && !url.Any(ch => char.IsWhiteSpace(ch) || ch is '<' or '>'))
                            {
                                blocks.Add($"<{url}>");
                            }
                            else
                            {
                                blocks.Add(raw);
                            }
                        }
                        break;
                    }

                    case ClipboardKind.File:
                    {
                        var paths = (record.Text ?? "")
                            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                            .Select(line => line.TrimEnd('\r'))
                            .Where(line => line.Length > 0)
                            .ToArray();
                        if (paths.Length > 0)
                        {
                            blocks.Add(string.Join("\n", paths.Select(path => $"- {FormatInlineCode(path)}")));
                        }
                        break;
                    }

                    case ClipboardKind.Image:
                    {
                        var rawPath = resolveImagePath is not null ? resolveImagePath(record) : record.ImagePath;
                        if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                        {
                            missingImageCount++;
                            blocks.Add($"> [{L("图片文件已缺失", "Missing image file")}]");
                            continue;
                        }

                        var sourcePath = Path.GetFullPath(rawPath);
                        if (exportedImagesBySourcePath.TryGetValue(sourcePath, out var cachedRelativePath))
                        {
                            blocks.Add($"![]({cachedRelativePath})");
                            continue;
                        }

                        if (!createdImagesDir)
                        {
                            Directory.CreateDirectory(imagesDir);
                            createdImagesDir = true;
                        }

                        var stem = nextImageIndex.ToString("D3", CultureInfo.InvariantCulture);
                        var ext = Path.GetExtension(sourcePath).TrimStart('.').ToLowerInvariant();
                        string writtenFileName;

                        if (DirectCopyImageExtensions.Contains(ext))
                        {
                            writtenFileName = $"{stem}.{ext}";
                            File.Copy(sourcePath, Path.Combine(imagesDir, writtenFileName), overwrite: false);
                        }
                        else if (convertToPng?.Invoke(sourcePath) is { Length: > 0 } pngBytes)
                        {
                            writtenFileName = $"{stem}.png";
                            File.WriteAllBytes(Path.Combine(imagesDir, writtenFileName), pngBytes);
                        }
                        else
                        {
                            var fallbackExt = string.IsNullOrEmpty(ext) ? "png" : ext;
                            writtenFileName = $"{stem}.{fallbackExt}";
                            File.Copy(sourcePath, Path.Combine(imagesDir, writtenFileName), overwrite: false);
                        }

                        nextImageIndex++;
                        exportedImageCount++;
                        var relativePath = $"images/{writtenFileName}";
                        exportedImagesBySourcePath[sourcePath] = relativePath;
                        blocks.Add($"![]({relativePath})");
                        break;
                    }
                }
            }

            if (blocks.Count == 0) throw new EmptyCollectionExportException();

            var markdownFileName = $"{safeName}.md";
            var markdownText = string.Join("\n\n", blocks) + "\n";
            File.WriteAllText(Path.Combine(staging, markdownFileName), markdownText, Utf8NoBom);

            cancellationToken.ThrowIfCancellationRequested();

            var finalDirectory = MoveDirectoryNonOverwriting(staging, fullParent, folderBase);

            return new CollectionMarkdownExportResult
            {
                DirectoryPath = finalDirectory,
                MarkdownFilePath = Path.Combine(finalDirectory, markdownFileName),
                ImagesDirectoryPath = exportedImageCount > 0 ? Path.Combine(finalDirectory, "images") : null,
                RecordCount = blocks.Count,
                ExportedImageCount = exportedImageCount,
                MissingImageCount = missingImageCount,
                UsedFallbackDirectory = false,
            };
        }
        finally
        {
            TryDeleteStagingDirectory(staging);
        }
    }

    public static CollectionMarkdownExportResult ExportToConfiguredDirectory(
        string collectionName,
        IReadOnlyList<ClipboardRecord> records,
        string? configuredPath,
        string fallbackDirectory,
        Func<ClipboardRecord, string?>? resolveImagePath = null,
        Func<string, byte[]?>? convertToPng = null,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackDirectory);

        var trimmed = (configuredPath ?? "").Trim();
        string? requestedFull = null;
        if (trimmed.Length > 0 && !trimmed.Contains('\0') && Path.IsPathFullyQualified(trimmed))
        {
            try { requestedFull = FolderLocations.Normalize(trimmed); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                Log.Warn($"Markdown 导出路径无效（{trimmed}），回落默认目录：{error.Message}");
            }
        }

        var normalizedFallback = NormalizeOrOriginal(fallbackDirectory);
        var target = ExportDirectory.Resolve(trimmed, normalizedFallback);
        var fellBackDuringResolve = trimmed.Length > 0
            && (requestedFull is null || !SameDirectory(target, requestedFull));

        try
        {
            var result = Export(
                collectionName,
                records,
                target,
                resolveImagePath,
                convertToPng,
                now,
                cancellationToken);
            return result with { UsedFallbackDirectory = fellBackDuringResolve };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (EmptyCollectionExportException)
        {
            throw;
        }
        catch (Exception error)
        {
            if (SameDirectory(target, normalizedFallback)) throw;
            Log.Warn($"导出 Markdown 到目标目录失败（{target}），回落默认目录：{error.Message}");
            var fallbackResult = Export(
                collectionName,
                records,
                normalizedFallback,
                resolveImagePath,
                convertToPng,
                now,
                cancellationToken);
            return fallbackResult with { UsedFallbackDirectory = true };
        }
    }

    private static string FormatInlineCode(string text)
    {
        if (!text.Contains('`')) return $"`{text}`";
        var maxRun = 0;
        var currentRun = 0;
        foreach (var ch in text)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > maxRun) maxRun = currentRun;
            }
            else
            {
                currentRun = 0;
            }
        }
        var fence = new string('`', Math.Max(2, maxRun + 1));
        if (text.StartsWith('`') || text.EndsWith('`'))
        {
            return $"{fence} {text} {fence}";
        }
        return $"{fence}{text}{fence}";
    }

    private static string MoveDirectoryNonOverwriting(string staging, string parentDirectory, string folderBase)
    {
        for (var suffix = 0; ; suffix++)
        {
            var name = suffix == 0 ? folderBase : $"{folderBase}-{suffix}";
            var candidate = Path.Combine(parentDirectory, name);
            if (Directory.Exists(candidate) || File.Exists(candidate)) continue;
            try
            {
                Directory.Move(staging, candidate);
                return candidate;
            }
            catch (IOException) when (Directory.Exists(candidate) || File.Exists(candidate))
            {
                // 同名文件夹并发出现时顺延后缀。
            }
        }
    }

    private static string TruncateTextElements(string value, int maxElements)
    {
        if (value.Length <= maxElements) return value;
        var info = new StringInfo(value);
        return info.LengthInTextElements <= maxElements
            ? value
            : info.SubstringByTextElements(0, maxElements);
    }

    private static bool SameDirectory(string left, string right)
    {
        try { return FolderLocations.SamePath(left, right); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string NormalizeOrOriginal(string directory)
    {
        try { return FolderLocations.Normalize(directory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return directory;
        }
    }

    private static void TryDeleteStagingDirectory(string staging)
    {
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
