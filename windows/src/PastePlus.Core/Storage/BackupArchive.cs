using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace PastePlus.Core.Storage;

public enum BackupImportMode
{
    Merge,
    Replace,
}

public sealed record BackupManifest
{
    [JsonPropertyName("formatVersion")]
    public int FormatVersion { get; init; } = BackupArchive.CurrentFormatVersion;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = HistoryStore.SchemaVersion;

    [JsonPropertyName("platform")]
    public string Platform { get; init; } = "windows";

    [JsonPropertyName("appVersion")]
    public string AppVersion { get; init; } = "0.0.0";

    [JsonPropertyName("createdAt")]
    public string CreatedAt { get; init; } = "";

    [JsonPropertyName("recordCount")]
    public int RecordCount { get; init; }

    [JsonPropertyName("favoriteCount")]
    public int FavoriteCount { get; init; }

    [JsonPropertyName("groupCount")]
    public int GroupCount { get; init; }

    [JsonPropertyName("todoCount")]
    public int TodoCount { get; init; }

    [JsonPropertyName("qrCodeCount")]
    public int QrCodeCount { get; init; }

    [JsonPropertyName("imageFileCount")]
    public int ImageFileCount { get; init; }

    [JsonPropertyName("qrCodeFileCount")]
    public int QrCodeFileCount { get; init; }

    public bool TryParseCreatedAt(out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParse(
            CreatedAt,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out timestamp);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(BackupManifest))]
internal sealed partial class BackupManifestJsonContext : JsonSerializerContext;

public sealed record BackupInspection(BackupManifest Manifest, long ArchiveSizeBytes);

public sealed record BackupExportResult(string ArchivePath, BackupManifest Manifest, long ArchiveSizeBytes);

public sealed record BackupImportResult(
    BackupImportMode Mode,
    BackupManifest Manifest,
    int ImportedRecordCount,
    int MergedDuplicateRecordCount,
    int ImportedGroupCount,
    int ImportedTodoCount,
    int ImportedQrCodeCount,
    int CopiedImageFileCount,
    int CopiedQrCodeFileCount,
    string? SafetyBackupPath);

public sealed record BackupArchiveLimits(int MaxEntries, long MaxEntryBytes, long MaxTotalBytes)
{
    public static BackupArchiveLimits Default { get; } = new(
        MaxEntries: 100_000,
        MaxEntryBytes: 2L * 1024 * 1024 * 1024,
        MaxTotalBytes: 4L * 1024 * 1024 * 1024);
}

public sealed class BackupArchiveException : Exception
{
    public BackupArchiveException(string message) : base(message) { }
    public BackupArchiveException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// 跨平台本地备份（<c>.ppbackup</c> 标准 PKZIP 归档）读写器。
/// 与 macOS <c>ClipboardBackupArchive</c> 100% 互通；使用 .NET 内置 <see cref="ZipArchive"/> 与源生成 JSON，零反射、完全兼容 Native AOT。
/// </summary>
public static class BackupArchive
{
    public const int CurrentFormatVersion = 1;
    public const int MaximumReadableSchemaVersion = 3;
    public const string FileExtension = "ppbackup";

    internal const string ManifestEntryName = "manifest.json";
    internal const string DatabaseEntryName = "database.sqlite3";
    internal const string ImagesPrefix = "images/";
    internal const string QrCodesPrefix = "qrcodes/";

    private static readonly byte[] SqliteMagic = "SQLite format 3\0"u8.ToArray();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 跨平台规范化历史遗留绝对路径（同时兼容 macOS <c>/</c> 与 Windows <c>\</c>），
    /// 返回安全的单层文件名；非法路径返回 null。
    /// </summary>
    public static string? NormalizeAssetFileName(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        var trimmed = rawPath.Trim();
        var segments = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        var candidate = segments[^1];
        return IsSafeSingleFileName(candidate) ? candidate : null;
    }

    internal static bool IsSafeSingleFileName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or "..") return false;
        foreach (var ch in name)
        {
            if (ch < 0x20 || ch == 0x7F) return false;
            if (ch is '/' or '\\' or ':') return false;
        }
        return true;
    }

    /// <summary>预检 <c>.ppbackup</c> / <c>.zip</c> 归档：校验 ZIP 安全条目、大小限制与 <c>manifest.json</c>。</summary>
    public static BackupInspection Inspect(string archivePath, BackupArchiveLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        limits ??= BackupArchiveLimits.Default;
        var fullPath = Path.GetFullPath(archivePath);
        if (!File.Exists(fullPath))
        {
            throw new BackupArchiveException(L("找不到指定的备份文件。", "The specified backup file was not found."));
        }

        var archiveSize = new FileInfo(fullPath).Length;
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = OpenZipForRead(stream);
        var entriesByName = ValidateArchiveEntries(archive, limits);
        if (!entriesByName.TryGetValue(ManifestEntryName, out var manifestEntry))
        {
            throw new BackupArchiveException(L("备份文件缺少 manifest.json 清单。", "Backup archive is missing manifest.json."));
        }
        if (!entriesByName.ContainsKey(DatabaseEntryName))
        {
            throw new BackupArchiveException(L("备份文件缺少 database.sqlite3 数据库。", "Backup archive is missing database.sqlite3."));
        }

        var manifestBytes = ReadEntryBytesBounded(manifestEntry, Math.Min(limits.MaxEntryBytes, 4 * 1024 * 1024));
        var manifest = DecodeAndValidateManifest(manifestBytes);
        return new BackupInspection(manifest, archiveSize);
    }

    /// <summary>导出本机数据库快照（已清除 <c>settings</c> 表并规范化相对路径）及关联图片/二维码到 <c>.ppbackup</c>。</summary>
    public static BackupExportResult Export(
        HistoryStore store,
        string imagesDirectory,
        string qrCodesDirectory,
        string destinationPath,
        string appVersion,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(imagesDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(qrCodesDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var timestamp = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var fullDestination = Path.GetFullPath(destinationPath);
        var stagingDir = Path.Combine(Path.GetTempPath(), $"PastePlus-backup-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        try
        {
            var snapshotPath = Path.Combine(stagingDir, DatabaseEntryName);
            var summary = store.ExportBackupSnapshot(snapshotPath);

            var imageFiles = new List<(string EntryName, string SourcePath)>();
            var seenImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawPath in summary.ReferencedImagePaths.OrderBy(p => p, StringComparer.Ordinal))
            {
                var resolved = ResolveExistingAsset(rawPath, imagesDirectory);
                if (resolved is null) continue;
                var safeName = NormalizeAssetFileName(Path.GetFileName(resolved));
                if (safeName is null) continue;
                if (seenImages.Add(safeName))
                {
                    imageFiles.Add((ImagesPrefix + safeName, resolved));
                }

                // Windows 附件为 Path.ChangeExtension(image, ".pasteboard")；同时兼容导入自 macOS 的 `<image>.pasteboard`。
                string[] sidecarNames =
                [
                    ImageFileStore.SnapshotFileName(safeName),
                    safeName + ".pasteboard",
                ];
                foreach (var sidecarName in sidecarNames)
                {
                    if (!IsSafeSingleFileName(sidecarName)) continue;
                    var sidecarPath = Path.Combine(Path.GetDirectoryName(resolved)!, sidecarName);
                    if (File.Exists(sidecarPath) && seenImages.Add(sidecarName))
                    {
                        imageFiles.Add((ImagesPrefix + sidecarName, sidecarPath));
                    }
                }
            }

            var qrFiles = new List<(string EntryName, string SourcePath)>();
            var seenQrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawPath in summary.ReferencedQrCodePaths.OrderBy(p => p, StringComparer.Ordinal))
            {
                var resolved = ResolveExistingAsset(rawPath, qrCodesDirectory);
                if (resolved is null) continue;
                var safeName = NormalizeAssetFileName(Path.GetFileName(resolved));
                if (safeName is null) continue;
                if (seenQrs.Add(safeName))
                {
                    qrFiles.Add((QrCodesPrefix + safeName, resolved));
                }
            }

            var manifest = new BackupManifest
            {
                FormatVersion = CurrentFormatVersion,
                SchemaVersion = HistoryStore.SchemaVersion,
                Platform = "windows",
                AppVersion = string.IsNullOrWhiteSpace(appVersion) ? "0.0.0" : appVersion.Trim(),
                CreatedAt = timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                RecordCount = summary.RecordCount,
                FavoriteCount = summary.FavoriteCount,
                GroupCount = summary.GroupCount,
                TodoCount = summary.TodoCount,
                QrCodeCount = summary.QrCodeCount,
                ImageFileCount = imageFiles.Count,
                QrCodeFileCount = qrFiles.Count,
            };
            var manifestJson = JsonSerializer.SerializeToUtf8Bytes(manifest, BackupManifestJsonContext.Default.BackupManifest);

            var destDir = Path.GetDirectoryName(fullDestination);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            var tempArchivePath = Path.Combine(stagingDir, "archive.ppbackup.tmp");
            using (var stream = new FileStream(tempArchivePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Utf8NoBom))
            {
                WriteBytesEntry(archive, ManifestEntryName, manifestJson, CompressionLevel.Optimal, timestamp);
                WriteFileEntry(archive, DatabaseEntryName, snapshotPath, CompressionLevel.Optimal, timestamp);
                foreach (var (entryName, sourcePath) in imageFiles)
                {
                    WriteFileEntry(archive, entryName, sourcePath, CompressionForAsset(entryName), timestamp);
                }
                foreach (var (entryName, sourcePath) in qrFiles)
                {
                    WriteFileEntry(archive, entryName, sourcePath, CompressionForAsset(entryName), timestamp);
                }
            }

            File.Move(tempArchivePath, fullDestination, overwrite: true);
            var size = new FileInfo(fullDestination).Length;
            return new BackupExportResult(fullDestination, manifest, size);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    /// <summary>校验并导入 <c>.ppbackup</c> / <c>.zip</c> 归档到指定存储（绝不覆盖本机 <c>settings</c> 表）。</summary>
    public static BackupImportResult Import(
        string archivePath,
        HistoryStore store,
        string imagesDirectory,
        string qrCodesDirectory,
        BackupImportMode mode,
        DateTimeOffset? now = null,
        BackupArchiveLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(imagesDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(qrCodesDirectory);
        limits ??= BackupArchiveLimits.Default;

        var fullPath = Path.GetFullPath(archivePath);
        if (!File.Exists(fullPath))
        {
            throw new BackupArchiveException(L("找不到指定的备份文件。", "The specified backup file was not found."));
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"PastePlus-backup-import-{Guid.NewGuid():N}");
        var stagedImagesDir = Path.Combine(stagingDir, "images");
        var stagedQrsDir = Path.Combine(stagingDir, "qrcodes");
        Directory.CreateDirectory(stagedImagesDir);
        Directory.CreateDirectory(stagedQrsDir);

        try
        {
            BackupManifest manifest;
            var extractedDbPath = Path.Combine(stagingDir, DatabaseEntryName);
            var stagedImageNames = new List<string>();
            var stagedQrNames = new List<string>();

            using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = OpenZipForRead(stream))
            {
                var entriesByName = ValidateArchiveEntries(archive, limits);
                if (!entriesByName.TryGetValue(ManifestEntryName, out var manifestEntry))
                {
                    throw new BackupArchiveException(L("备份文件缺少 manifest.json 清单。", "Backup archive is missing manifest.json."));
                }
                if (!entriesByName.TryGetValue(DatabaseEntryName, out var dbEntry))
                {
                    throw new BackupArchiveException(L("备份文件缺少 database.sqlite3 数据库。", "Backup archive is missing database.sqlite3."));
                }

                var manifestBytes = ReadEntryBytesBounded(manifestEntry, Math.Min(limits.MaxEntryBytes, 4 * 1024 * 1024));
                manifest = DecodeAndValidateManifest(manifestBytes);

                long totalExtracted = manifestBytes.LongLength;
                totalExtracted += ExtractEntryToFileBounded(dbEntry, extractedDbPath, limits.MaxEntryBytes, limits.MaxTotalBytes - totalExtracted);
                ValidateExtractedSqliteDatabase(extractedDbPath);

                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith('/')) continue;
                    if (entry.FullName.StartsWith(ImagesPrefix, StringComparison.Ordinal))
                    {
                        var fileName = entry.FullName[ImagesPrefix.Length..];
                        var dest = Path.Combine(stagedImagesDir, fileName);
                        totalExtracted += ExtractEntryToFileBounded(entry, dest, limits.MaxEntryBytes, limits.MaxTotalBytes - totalExtracted);
                        stagedImageNames.Add(fileName);
                    }
                    else if (entry.FullName.StartsWith(QrCodesPrefix, StringComparison.Ordinal))
                    {
                        var fileName = entry.FullName[QrCodesPrefix.Length..];
                        var dest = Path.Combine(stagedQrsDir, fileName);
                        totalExtracted += ExtractEntryToFileBounded(entry, dest, limits.MaxEntryBytes, limits.MaxTotalBytes - totalExtracted);
                        stagedQrNames.Add(fileName);
                    }
                }
            }

            Directory.CreateDirectory(imagesDirectory);
            Directory.CreateDirectory(qrCodesDirectory);

            var newlyCreatedAssets = new List<string>();
            var copiedImages = 0;
            var copiedQrs = 0;
            try
            {
                var overwrite = mode == BackupImportMode.Replace;
                foreach (var fileName in stagedImageNames)
                {
                    if (InstallStagedAsset(Path.Combine(stagedImagesDir, fileName), Path.Combine(imagesDirectory, fileName), overwrite, newlyCreatedAssets))
                    {
                        copiedImages++;
                    }
                }
                foreach (var fileName in stagedQrNames)
                {
                    if (InstallStagedAsset(Path.Combine(stagedQrsDir, fileName), Path.Combine(qrCodesDirectory, fileName), overwrite, newlyCreatedAssets))
                    {
                        copiedQrs++;
                    }
                }

                var dbResult = store.RestoreFromBackupDatabase(extractedDbPath, mode, now);
                return new BackupImportResult(
                    Mode: mode,
                    Manifest: manifest,
                    ImportedRecordCount: dbResult.ImportedRecordCount,
                    MergedDuplicateRecordCount: dbResult.MergedDuplicateRecordCount,
                    ImportedGroupCount: dbResult.ImportedGroupCount,
                    ImportedTodoCount: dbResult.ImportedTodoCount,
                    ImportedQrCodeCount: dbResult.ImportedQrCodeCount,
                    CopiedImageFileCount: copiedImages,
                    CopiedQrCodeFileCount: copiedQrs,
                    SafetyBackupPath: dbResult.SafetyBackupPath);
            }
            catch
            {
                foreach (var path in newlyCreatedAssets)
                {
                    try { if (File.Exists(path)) File.Delete(path); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw;
            }
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    private static ZipArchive OpenZipForRead(Stream stream)
    {
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: Utf8NoBom);
        }
        catch (InvalidDataException error)
        {
            throw new BackupArchiveException(
                L($"备份文件无效或已损坏：{error.Message}", $"Backup archive is invalid or corrupted: {error.Message}"),
                error);
        }
    }

    private static Dictionary<string, ZipArchiveEntry> ValidateArchiveEntries(ZipArchive archive, BackupArchiveLimits limits)
    {
        if (archive.Entries.Count > limits.MaxEntries)
        {
            throw new BackupArchiveException(L(
                $"备份文件超出最大条目数限制（{archive.Entries.Count} > {limits.MaxEntries}）。",
                $"Backup archive exceeds maximum entry count ({archive.Entries.Count} > {limits.MaxEntries})."));
        }

        long declaredTotal = 0;
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            ValidateEntrySecurity(entry);
            if (entry.FullName.EndsWith('/')) continue;
            if (!map.TryAdd(entry.FullName, entry))
            {
                throw new BackupArchiveException(L(
                    $"备份文件包含重复条目：{entry.FullName}",
                    $"Backup archive contains duplicate entry: {entry.FullName}"));
            }

            if (entry.Length < 0 || entry.Length > limits.MaxEntryBytes)
            {
                throw new BackupArchiveException(L(
                    $"备份条目超出单文件大小限制：{entry.FullName}",
                    $"Backup entry exceeds size limit: {entry.FullName}"));
            }
            if (declaredTotal > limits.MaxTotalBytes - entry.Length)
            {
                throw new BackupArchiveException(L(
                    "备份解压总大小超出安全限制。",
                    "Backup archive total uncompressed size exceeds safety limit."));
            }
            declaredTotal += entry.Length;
        }
        return map;
    }

    private static void ValidateEntrySecurity(ZipArchiveEntry entry)
    {
        var name = entry.FullName;
        // 检测 Unix 符号链接位（S_IFLNK = 0o120000 = 0xA000）
        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixMode == 0xA000)
        {
            throw new BackupArchiveException(L(
                $"备份文件包含符号链接，已拒绝导入：{name}",
                $"Backup archive contains a symbolic link and was rejected: {name}"));
        }

        if (string.IsNullOrEmpty(name) || name.StartsWith('/') || name.StartsWith('\\') || name.Contains('\\') || name.Contains('\0'))
        {
            throw new BackupArchiveException(L(
                $"备份文件包含不安全路径，已拒绝导入：{name}",
                $"Backup archive contains an unsafe path and was rejected: {name}"));
        }

        foreach (var ch in name)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                throw new BackupArchiveException(L(
                    $"备份文件包含非法文件名，已拒绝导入：{name}",
                    $"Backup archive contains an invalid filename and was rejected: {name}"));
            }
        }

        foreach (var segment in name.Split('/'))
        {
            if (segment is "." or "..")
            {
                throw new BackupArchiveException(L(
                    $"备份文件包含路径穿越，已拒绝导入：{name}",
                    $"Backup archive contains path traversal and was rejected: {name}"));
            }
        }

        if (name.EndsWith('/'))
        {
            if (name is ImagesPrefix or QrCodesPrefix) return;
            throw new BackupArchiveException(L(
                $"备份文件包含未知目录条目：{name}",
                $"Backup archive contains unexpected directory entry: {name}"));
        }

        if (name is ManifestEntryName or DatabaseEntryName) return;

        if (name.StartsWith(ImagesPrefix, StringComparison.Ordinal))
        {
            if (IsSafeSingleFileName(name[ImagesPrefix.Length..])) return;
        }
        else if (name.StartsWith(QrCodesPrefix, StringComparison.Ordinal))
        {
            if (IsSafeSingleFileName(name[QrCodesPrefix.Length..])) return;
        }

        throw new BackupArchiveException(L(
            $"备份文件包含不被允许的条目路径：{name}",
            $"Backup archive contains disallowed entry path: {name}"));
    }

    private static BackupManifest DecodeAndValidateManifest(byte[] bytes)
    {
        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(bytes, BackupManifestJsonContext.Default.BackupManifest);
        }
        catch (JsonException error)
        {
            throw new BackupArchiveException(
                L($"manifest.json 格式无效：{error.Message}", $"Invalid manifest.json format: {error.Message}"),
                error);
        }
        if (manifest is null)
        {
            throw new BackupArchiveException(L("manifest.json 为空。", "manifest.json is empty."));
        }
        if (manifest.FormatVersion != CurrentFormatVersion)
        {
            throw new BackupArchiveException(L(
                $"备份格式版本 {manifest.FormatVersion} 不受当前版本支持，请升级 PastePlus。",
                $"Backup format version {manifest.FormatVersion} is not supported. Please update PastePlus."));
        }
        if (manifest.SchemaVersion is < 1 or > MaximumReadableSchemaVersion)
        {
            throw new BackupArchiveException(L(
                $"备份数据库版本 {manifest.SchemaVersion} 不受当前版本支持，请升级 PastePlus。",
                $"Backup database schema version {manifest.SchemaVersion} is not supported. Please update PastePlus."));
        }
        if (manifest.Platform is not ("macos" or "windows"))
        {
            throw new BackupArchiveException(L(
                $"备份来源平台无效：{manifest.Platform}",
                $"Invalid backup source platform: {manifest.Platform}"));
        }
        if (!manifest.TryParseCreatedAt(out _))
        {
            throw new BackupArchiveException(L(
                $"备份时间格式无效：{manifest.CreatedAt}",
                $"Invalid backup timestamp format: {manifest.CreatedAt}"));
        }
        return manifest;
    }

    private static byte[] ReadEntryBytesBounded(ZipArchiveEntry entry, long maxBytes)
    {
        using var input = OpenEntryStream(entry);
        using var output = new MemoryStream();
        CopyBounded(input, output, maxBytes, entry.FullName);
        return output.ToArray();
    }

    private static long ExtractEntryToFileBounded(ZipArchiveEntry entry, string destinationPath, long maxEntryBytes, long remainingTotalBytes)
    {
        var limit = Math.Min(maxEntryBytes, remainingTotalBytes);
        if (limit < 0)
        {
            throw new BackupArchiveException(L("备份解压总大小超出安全限制。", "Backup archive total uncompressed size exceeds safety limit."));
        }
        using var input = OpenEntryStream(entry);
        using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        return CopyBounded(input, output, limit, entry.FullName);
    }

    private static Stream OpenEntryStream(ZipArchiveEntry entry)
    {
        try
        {
            return entry.Open();
        }
        catch (InvalidDataException error)
        {
            throw new BackupArchiveException(
                L($"备份文件条目已损坏：{entry.FullName}", $"Backup archive entry is corrupted: {entry.FullName}"),
                error);
        }
    }

    private static long CopyBounded(Stream input, Stream output, long maxBytes, string entryName)
    {
        var buffer = new byte[65_536];
        long written = 0;
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                written += read;
                if (written > maxBytes)
                {
                    throw new BackupArchiveException(L(
                        $"备份条目解压体积超出安全限制：{entryName}",
                        $"Backup entry uncompressed size exceeds safety limit: {entryName}"));
                }
                output.Write(buffer, 0, read);
            }
        }
        catch (InvalidDataException error)
        {
            throw new BackupArchiveException(
                L($"备份文件数据损坏：{entryName}", $"Corrupted data in backup entry: {entryName}"),
                error);
        }
        return written;
    }

    private static void ValidateExtractedSqliteDatabase(string dbPath)
    {
        var header = new byte[SqliteMagic.Length];
        using (var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var read = fs.Read(header, 0, header.Length);
            if (read != SqliteMagic.Length || !header.AsSpan().SequenceEqual(SqliteMagic))
            {
                throw new BackupArchiveException(L("备份中的 database.sqlite3 不是有效的 SQLite 数据库。", "database.sqlite3 in backup is not a valid SQLite database."));
            }
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString();
            using var connection = new SqliteConnection(cs);
            connection.Open();

            using (var check = connection.CreateCommand())
            {
                check.CommandText = "PRAGMA integrity_check";
                var result = check.ExecuteScalar() as string;
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new BackupArchiveException(L(
                        $"备份数据库完整性检查失败：{result ?? "unknown"}",
                        $"Backup database integrity check failed: {result ?? "unknown"}"));
                }
            }

            using (var verCmd = connection.CreateCommand())
            {
                verCmd.CommandText = "PRAGMA user_version";
                var userVersion = Convert.ToInt32(verCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (userVersion > MaximumReadableSchemaVersion)
                {
                    throw new BackupArchiveException(L(
                        $"备份数据库版本 {userVersion} 不受当前版本支持，请升级 PastePlus。",
                        $"Backup database schema version {userVersion} is not supported. Please update PastePlus."));
                }
            }

            using (var tableCmd = connection.CreateCommand())
            {
                tableCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'clipboard_records'";
                var exists = Convert.ToInt64(tableCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (exists != 1)
                {
                    throw new BackupArchiveException(L("备份数据库缺少 clipboard_records 数据表。", "Backup database is missing clipboard_records table."));
                }
            }
        }
        catch (SqliteException error)
        {
            throw new BackupArchiveException(
                L($"备份数据库无法读取：{error.Message}", $"Backup database cannot be opened: {error.Message}"),
                error);
        }
    }

    private static bool InstallStagedAsset(string sourcePath, string destinationPath, bool overwrite, List<string> createdTracker)
    {
        if (File.Exists(destinationPath))
        {
            if (!overwrite) return false;
            var temp = destinationPath + ".restore-tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(sourcePath, temp, overwrite: true);
                File.Move(temp, destinationPath, overwrite: true);
                return true;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        File.Copy(sourcePath, destinationPath, overwrite: false);
        createdTracker.Add(destinationPath);
        return true;
    }

    private static string? ResolveExistingAsset(string rawPath, string rootDirectory)
    {
        var fullRoot = Path.GetFullPath(rootDirectory);
        var safeName = NormalizeAssetFileName(rawPath);
        if (safeName is not null)
        {
            var direct = Path.Combine(fullRoot, safeName);
            if (File.Exists(direct)) return direct;
        }
        try
        {
            if (Path.IsPathRooted(rawPath))
            {
                var full = Path.GetFullPath(rawPath);
                var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
                if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    return full;
                }
            }
        }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        catch (PathTooLongException) { }
        return null;
    }

    private static CompressionLevel CompressionForAsset(string entryName)
    {
        var ext = Path.GetExtension(entryName);
        return ext.ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".heic" or ".gif" or ".zip" or ".gz" => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal,
        };
    }

    private static void WriteBytesEntry(ZipArchive archive, string entryName, byte[] content, CompressionLevel level, DateTimeOffset timestamp)
    {
        var entry = archive.CreateEntry(entryName, level);
        entry.LastWriteTime = timestamp;
        entry.ExternalAttributes = 0b1000_0001_1010_0100 << 16; // 0o100644 regular file
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }

    private static void WriteFileEntry(ZipArchive archive, string entryName, string sourcePath, CompressionLevel level, DateTimeOffset timestamp)
    {
        var entry = archive.CreateEntry(entryName, level);
        entry.LastWriteTime = timestamp;
        entry.ExternalAttributes = 0b1000_0001_1010_0100 << 16; // 0o100644 regular file
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = entry.Open();
        input.CopyTo(output);
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
