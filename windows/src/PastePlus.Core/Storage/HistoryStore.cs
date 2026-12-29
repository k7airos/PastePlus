using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Records;
using PastePlus.Core.Search;
using PastePlus.Core.Settings;

namespace PastePlus.Core.Storage;

/// <summary>
/// SQLite 存储。表结构与 mac 版 SQLiteDatabaseStore（schemaVersion 2）完全一致，
/// 0.1.0 就建好全部表（包括后续版本才用到的 todos、qr_codes），之后的版本不做数据迁移。
/// </summary>
/// <remarks>
/// 只持有一个连接，所有方法用同一把锁串行执行，调用方可以在任意线程使用。
/// </remarks>
public sealed partial class HistoryStore : IDisposable
{
    public const int SchemaVersion = 2;
    /// <summary>未发布的开发版曾把新增 OCR 列记成版本 3；能读到 3，打开时写回 2，旧版本照样能打开（与 mac 一致）。</summary>
    private const int MaximumReadableSchemaVersion = 3;
    private const int BackupEveryChanges = 500;
    private const int SqliteChunkSize = 500;
    private static readonly TimeSpan BackupInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan BackupRetryBackoff = TimeSpan.FromMinutes(15);

    private const string RecordColumns =
        "id, kind, preview, text, url_string, image_path, source_name, source_bundle, " +
        "content_hash, created_at, last_used_at, favorited_at, ocr_text, ocr_indexed_at, has_rich_text, " +
        "source_device_id, source_device_name";

    private const string NotGroupedCondition =
        "NOT EXISTS (SELECT 1 FROM clipboard_group_members m WHERE m.record_id = clipboard_records.id)";

    private readonly SqliteConnection _connection;
    private readonly ImageFileStore _images;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private SqliteTransaction? _transaction;
    private JsonObject _settingsJson = new();
    private int _changesSinceBackup;
    private int _pendingChangesInTransaction;
    private DateTimeOffset _lastBackupAt;
    private DateTimeOffset _nextBackupRetryAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public string DatabasePath { get; }
    public string BackupPath => DatabasePath + ".bak";

    private HistoryStore(string databasePath, ImageFileStore images, TimeProvider clock)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        _images = images;
        _clock = clock;
        // Pooling=False：Dispose 后立即释放文件句柄，备份、恢复时才能移动文件。
        // 用构建器转义路径：数据目录可被重定向，路径里的分号或引号不能被当成连接串参数。
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
    }

    /// <summary>
    /// 打开数据库；如果文件损坏且存在备份，就把坏文件改名保留，再从备份恢复。
    /// </summary>
    public static HistoryStore Open(string databasePath, ImageFileStore images, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        try
        {
            return OpenChecked(databasePath, images, clock);
        }
        catch (Exception error) when (
            File.Exists(databasePath) &&
            File.Exists(databasePath + ".bak") &&
            (error is InvalidDataException || error is SqliteException { SqliteErrorCode: 11 or 26 }))
        {
            var corrupt = $"{databasePath}.corrupt-{clock.GetUtcNow():yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
            File.Move(databasePath, corrupt);
            MoveIfExists(databasePath + "-wal", corrupt + "-wal");
            MoveIfExists(databasePath + "-shm", corrupt + "-shm");
            File.Copy(databasePath + ".bak", databasePath);
            var store = OpenChecked(databasePath, images, clock);
            store.RestoredFromBackup = corrupt;
            return store;
        }
    }

    private static void MoveIfExists(string source, string destination)
    {
        if (File.Exists(source)) File.Move(source, destination);
    }

    /// <summary>非空表示本次启动从备份恢复过，值为保留下来的损坏文件路径。</summary>
    public string? RestoredFromBackup { get; private set; }

    private static HistoryStore OpenChecked(string databasePath, ImageFileStore images, TimeProvider clock)
    {
        var store = new HistoryStore(databasePath, images, clock);
        try
        {
            store.Initialize();
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    private void Initialize()
    {
        _connection.Open();
        Execute("PRAGMA busy_timeout = 5000");
        var version = Scalar<long>("PRAGMA user_version");
        if (version > MaximumReadableSchemaVersion)
        {
            throw new NotSupportedException(L(
                $"数据库版本 {version} 比当前程序支持的版本更新，请升级 PastePlus。",
                $"Database version {version} is newer than this version of PastePlus supports. Please update PastePlus."));
        }
        if (Scalar<string>("PRAGMA integrity_check") != "ok")
        {
            throw new InvalidDataException("数据库完整性检查失败");
        }

        Execute("PRAGMA journal_mode = WAL");
        Execute("PRAGMA synchronous = FULL");
        Execute("PRAGMA secure_delete = FAST");
        Execute("PRAGMA foreign_keys = ON");

        InTransaction(() =>
        {
            CreateSchema();
            // 可空列只增不改，不升版本号：旧版本按列名读写，多出的列不影响它们打开同一个库。
            EnsureRecordColumn("ocr_text", "TEXT");
            EnsureRecordColumn("ocr_indexed_at", "REAL");
            EnsureRecordColumn("has_rich_text", "INTEGER");
            EnsureRecordColumn("source_device_id", "TEXT");
            EnsureRecordColumn("source_device_name", "TEXT");
            Execute("CREATE INDEX IF NOT EXISTS clipboard_unindexed_images_idx ON clipboard_records(created_at DESC, id DESC) WHERE kind = 'image' AND ocr_indexed_at IS NULL AND image_path IS NOT NULL");
            Execute($"PRAGMA user_version = {SchemaVersion}");
            Execute("INSERT OR IGNORE INTO metadata(key, value) VALUES('platform', 'windows')");
            Execute("INSERT OR IGNORE INTO metadata(key, value) VALUES('created_by_version', $v)",
                ("$v", typeof(HistoryStore).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"));
        });

        _lastBackupAt = File.Exists(BackupPath) ? File.GetLastWriteTimeUtc(BackupPath) : DateTimeOffset.MinValue;
    }

    private void CreateSchema()
    {
        Execute("CREATE TABLE IF NOT EXISTS metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        Execute("CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY CHECK(id = 1), payload BLOB NOT NULL, updated_at REAL NOT NULL)");
        Execute("CREATE TABLE IF NOT EXISTS clipboard_records (id TEXT PRIMARY KEY, kind TEXT NOT NULL, preview TEXT NOT NULL, text TEXT, url_string TEXT, image_path TEXT, source_name TEXT, source_bundle TEXT, content_hash TEXT NOT NULL, created_at REAL NOT NULL, last_used_at REAL, text_bytes INTEGER NOT NULL DEFAULT 0, image_bytes INTEGER NOT NULL DEFAULT 0, search_text TEXT NOT NULL DEFAULT '', favorited_at REAL, ocr_text TEXT, ocr_indexed_at REAL, has_rich_text INTEGER, source_device_id TEXT, source_device_name TEXT)");
        Execute("CREATE INDEX IF NOT EXISTS clipboard_favorite_idx ON clipboard_records(favorited_at DESC, id DESC) WHERE favorited_at IS NOT NULL");
        Execute("CREATE INDEX IF NOT EXISTS clipboard_created_idx ON clipboard_records(created_at DESC, id DESC)");
        Execute("CREATE INDEX IF NOT EXISTS clipboard_kind_created_idx ON clipboard_records(kind, created_at DESC, id DESC)");
        Execute("CREATE INDEX IF NOT EXISTS clipboard_hash_idx ON clipboard_records(content_hash)");
        Execute("CREATE TABLE IF NOT EXISTS todos (id TEXT PRIMARY KEY, title TEXT NOT NULL, detail TEXT NOT NULL, is_completed INTEGER NOT NULL, category_path TEXT NOT NULL, external_link TEXT, priority TEXT NOT NULL, due_date REAL, source_record_id TEXT, created_at REAL NOT NULL)");
        Execute("CREATE INDEX IF NOT EXISTS todos_created_idx ON todos(created_at DESC, id DESC)");
        Execute("CREATE TABLE IF NOT EXISTS qr_codes (id TEXT PRIMARY KEY, content TEXT NOT NULL, image_path TEXT NOT NULL, source_record_id TEXT, created_at REAL NOT NULL)");
        Execute("CREATE INDEX IF NOT EXISTS qr_created_idx ON qr_codes(created_at DESC, id DESC)");
        Execute("CREATE TABLE IF NOT EXISTS clipboard_groups (id TEXT PRIMARY KEY, name TEXT NOT NULL, color_index INTEGER NOT NULL, created_at REAL NOT NULL, updated_at REAL NOT NULL)");
        Execute("CREATE TABLE IF NOT EXISTS clipboard_group_members (group_id TEXT NOT NULL REFERENCES clipboard_groups(id) ON DELETE CASCADE, record_id TEXT NOT NULL REFERENCES clipboard_records(id) ON DELETE CASCADE, added_at REAL NOT NULL, PRIMARY KEY (group_id, record_id))");
        Execute("CREATE INDEX IF NOT EXISTS clipboard_group_members_record_idx ON clipboard_group_members(record_id)");
    }

    // ───────────────────────── 设置 ─────────────────────────

    public bool HasSavedSettings { get; private set; }

    public AppSettings LoadSettings()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var payload = Scalar<byte[]?>("SELECT payload FROM settings WHERE id = 1");
            HasSavedSettings = payload is { Length: > 0 };
            _settingsJson = SettingsCodec.Parse(payload);
            return SettingsCodec.Decode(_settingsJson);
        }
    }

    /// <summary>保存设置，并在同一个事务里按新的预算清理历史。</summary>
    public CleanupResult SaveSettings(AppSettings settings)
    {
        if (settings.HistoryLimits.ValidationError() is { } error) throw new ArgumentException(error, nameof(settings));
        lock (_gate)
        {
            ThrowIfDisposed();
            var payload = SettingsCodec.Encode(settings, _settingsJson);
            var plan = InTransaction(() =>
            {
                Execute(
                    "INSERT INTO settings(id, payload, updated_at) VALUES(1, $payload, $now) " +
                    "ON CONFLICT(id) DO UPDATE SET payload = excluded.payload, updated_at = excluded.updated_at",
                    ("$payload", payload), ("$now", Now()));
                RecordChange();
                return EnforceBudgetsInTransaction(settings.HistoryLimits);
            });
            _settingsJson = SettingsCodec.Parse(payload);
            HasSavedSettings = true;
            AfterWrite(plan);
            return plan.Result;
        }
    }

    // ───────────────────────── 写入 ─────────────────────────

    /// <summary>
    /// 写入一条记录；内容哈希相同的旧记录会被更新并移到最前（保留原 ID 和收藏状态），
    /// 收集模式下同时加入目标收藏夹，随后在同一事务里执行预算清理。
    /// 返回写入后的规范记录（命中去重时为原 ID 与保留的收藏状态；若在同一事务内被预算清理则返回 null）。
    /// </summary>
    public ClipboardRecord? Upsert(ClipboardRecord record, ClipboardHistoryLimits limits, Guid? addingToGroup = null, byte[]? imageBytes = null, byte[]? rawSnapshot = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var existing = FindByHash(record.ContentHash);
            var incoming = record with
            {
                Id = existing?.Id ?? record.Id,
                ImagePath = record.ImagePath ?? existing?.ImagePath,
                LastUsedAt = record.LastUsedAt ?? existing?.LastUsedAt,
                FavoritedAt = existing?.FavoritedAt ?? record.FavoritedAt,
                OcrText = record.OcrText ?? existing?.OcrText,
                OcrIndexedAt = record.OcrIndexedAt ?? existing?.OcrIndexedAt,
                // 从其他设备收到的内容按复制的时间入库，传完时可能已经有更近的一次复制。
                CreatedAt = existing?.CreatedAt > record.CreatedAt ? existing.CreatedAt : record.CreatedAt,
            };
            // 这次看不出来源，就还记着上次的。
            if (existing is not null && incoming is { SourceName: null, SourceBundle: null, SourceDevice: null })
            {
                incoming = incoming with { Source = existing.Source };
            }
            var textBytes = Encoding.UTF8.GetByteCount(incoming.Text ?? "");
            if (textBytes > limits.MaximumTextItemBytes) throw new ArgumentException("文本超过单条上限");
            var snapshot = rawSnapshot is { Length: > 0 } ? rawSnapshot : null;
            if ((imageBytes?.LongLength ?? 0) + (snapshot?.LongLength ?? 0) > limits.MaximumImageBytes)
                throw new ArgumentException("图片超过单张上限");

            var newlyWritten = false;
            CleanupPlan plan;
            try
            {
                if (imageBytes is not null && incoming.ImagePath is not null)
                {
                    newlyWritten |= _images.Write(incoming.ImagePath, imageBytes);
                    if (snapshot is not null && ImageFileStore.IsSourceImage(incoming.ImagePath))
                    {
                        newlyWritten |= _images.WriteSnapshot(incoming.ImagePath, snapshot);
                    }
                }
                var storedImageBytes = incoming.ImagePath is null ? 0 : _images.SizeOf(incoming.ImagePath);
                if (storedImageBytes > limits.MaximumImageBytes) throw new ArgumentException("图片超过单张上限");

                plan = InTransaction(() =>
                {
                    InsertOrReplace(incoming, textBytes, storedImageBytes);
                    if (addingToGroup is { } groupId && Scalar<long>("SELECT COUNT(*) FROM clipboard_groups WHERE id = $id", ("$id", Key(groupId))) > 0)
                    {
                        InsertMembership([incoming.Id], groupId, incoming.CreatedAt);
                    }
                    RecordChange();
                    return EnforceBudgetsInTransaction(limits);
                });
            }
            catch
            {
                if (newlyWritten && incoming.ImagePath is not null)
                {
                    try
                    {
                        if (Scalar<long>("SELECT COUNT(*) FROM clipboard_records WHERE image_path = $path", ("$path", incoming.ImagePath)) == 0)
                        {
                            _images.Delete(incoming.ImagePath);
                        }
                    }
                    catch (Exception cleanupError) when (cleanupError is SqliteException or IOException or UnauthorizedAccessException)
                    {
                        Log.Warn($"事务失败后清理图片失败：{cleanupError.Message}");
                    }
                }
                throw;
            }
            AfterWrite(plan);
            return FindByIdUnlocked(incoming.Id);
        }
    }

    /// <summary>
    /// 记下这次使用。默认把记录移到列表顶部（与 mac 一致：同时更新 created_at 和 last_used_at）；
    /// <paramref name="preserveOrder"/> 为真时只更新 last_used_at，位置和 created_at 不变。
    /// </summary>
    public void MarkUsed(Guid id, DateTimeOffset at, bool preserveOrder = false)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            InTransaction(() =>
            {
                Execute(preserveOrder
                        ? "UPDATE clipboard_records SET last_used_at = $at WHERE id = $id"
                        : "UPDATE clipboard_records SET created_at = $at, last_used_at = $at WHERE id = $id",
                    ("$at", UnixTime.ToSeconds(at)), ("$id", Key(id)));
                RecordChange();
            });
            AfterWrite(null);
        }
    }

    /// <summary>历史里的全部文件，以及其中收藏了的。一次读完，不分页：清理文件时漏掉一个就会误删。</summary>
    public (IReadOnlyList<string> All, IReadOnlyList<string> Favorites) FetchFiles()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var records = ReadRecords($"SELECT {RecordColumns} FROM clipboard_records WHERE kind = 'file'", []).ToList();
            return ([.. records.SelectMany(record => record.FilePaths)], [.. records.Where(record => record.IsFavorite).SelectMany(record => record.FilePaths)]);
        }
    }

    /// <summary>数据换了位置，从其他设备收到的文件也跟着搬走了，把历史里记的路径一起改过来。</summary>
    public void RelocateFiles(string from, string to)
    {
        var old = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from)) + Path.DirectorySeparatorChar;
        lock (_gate)
        {
            ThrowIfDisposed();
            InTransaction(() =>
            {
                foreach (var record in ReadRecords($"SELECT {RecordColumns} FROM clipboard_records WHERE kind = 'file'", []))
                {
                    var text = string.Join('\n', record.FilePaths.Select(path =>
                        path.StartsWith(old, StringComparison.OrdinalIgnoreCase) ? Path.Combine(to, path[old.Length..]) : path));
                    if (text == record.Text) continue;
                    var bytes = Encoding.UTF8.GetBytes(text);
                    InsertOrReplace(record with { Text = text, ContentHash = ContentHasher.Hash(ClipboardKind.File, bytes) }, bytes.Length, imageBytes: 0);
                }
                RecordChange();
            });
            AfterWrite(null);
        }
    }

    public IReadOnlyList<ClipboardRecord> FetchUnindexedImages(int limit)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return ReadRecords(
                $"SELECT {RecordColumns} FROM clipboard_records " +
                "WHERE kind = 'image' AND ocr_indexed_at IS NULL AND image_path IS NOT NULL " +
                "ORDER BY created_at DESC, id DESC LIMIT $limit",
                [("$limit", Math.Max(1, limit))]);
        }
    }

    public void UpdateImageOcrText(Guid id, string? ocrText, DateTimeOffset indexedAt)
    {
        var trimmed = ocrText?.Trim();
        var storedOcr = string.IsNullOrEmpty(trimmed) ? "" : trimmed;
        lock (_gate)
        {
            ThrowIfDisposed();
            InTransaction(() =>
            {
                var existing = FindByIdUnlocked(id);
                if (existing is null) return;
                var updated = existing with { OcrText = storedOcr, OcrIndexedAt = indexedAt };
                Execute(
                    "UPDATE clipboard_records SET ocr_text = $ocr, ocr_indexed_at = $indexedAt, search_text = $search WHERE id = $id",
                    ("$ocr", storedOcr),
                    ("$indexedAt", UnixTime.ToSeconds(indexedAt)),
                    ("$search", BuildSearchText(updated)),
                    ("$id", Key(id)));
                RecordChange();
            });
            AfterWrite(null);
        }
    }

    /// <summary>只改收藏时间；取消收藏时一并移出所有收藏夹，并按需要同时在单事务内执行预算清理。</summary>
    public void SetFavorite(Guid id, DateTimeOffset? at, ClipboardHistoryLimits? limits = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var plan = InTransaction(() =>
            {
                var key = Key(id);
                Execute("UPDATE clipboard_records SET favorited_at = $at WHERE id = $id",
                    ("$at", at is null ? null : UnixTime.ToSeconds(at.Value)), ("$id", key));
                if (at is null) Execute("DELETE FROM clipboard_group_members WHERE record_id = $id", ("$id", key));
                RecordChange();
                return at is null && limits is not null ? EnforceBudgetsInTransaction(limits) : null;
            });
            AfterWrite(plan);
        }
    }

    public void Delete(Guid id)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var imagePath = Scalar<string?>("SELECT image_path FROM clipboard_records WHERE id = $id", ("$id", Key(id)));
            InTransaction(() =>
            {
                Execute("DELETE FROM clipboard_records WHERE id = $id", ("$id", Key(id)));
                RecordChange();
            });
            AfterWrite(imagePath is null ? null : new CleanupPlan([], [imagePath], CleanupResult.None));
        }
    }

    /// <summary>按分类批量删除（面板删除按钮、设置里的清空历史），返回删除条数；只回收不再被引用的图片。</summary>
    public int DeleteRecords(HistoryDeletion deletion)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var (where, parameters) = BuildDeletionFilter(deletion);
            var removesGroups = deletion.Filter == HistoryFilter.All && deletion.IncludingFavorites;
            var removed = 0;
            List<string> imagePaths = [];
            InTransaction(() =>
            {
                using (var command = Command($"SELECT DISTINCT image_path FROM clipboard_records WHERE {where} AND image_path IS NOT NULL", [.. parameters]))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read()) imagePaths.Add(reader.GetString(0));
                }
                using var delete = Command($"DELETE FROM clipboard_records WHERE {where}", [.. parameters]);
                removed = delete.ExecuteNonQuery();
                if (removesGroups)
                {
                    using var deleteGroups = Command("DELETE FROM clipboard_groups");
                    if (deleteGroups.ExecuteNonQuery() > 0) RecordChange();
                }
                if (removed > 0) RecordChange();
            });
            AfterWrite(new CleanupPlan([], imagePaths, CleanupResult.None));
            return removed;
        }
    }

    /// <summary>批量删除前统计将删除的条数。</summary>
    public int CountRecords(HistoryDeletion deletion)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var (where, parameters) = BuildDeletionFilter(deletion);
            return (int)Scalar<long>($"SELECT COUNT(*) FROM clipboard_records WHERE {where}", [.. parameters]);
        }
    }

    private static (string Where, List<(string, object?)> Parameters) BuildDeletionFilter(HistoryDeletion deletion)
    {
        var (where, parameters) = BuildFilter(new HistoryQuery(Filter: deletion.Filter, FavoritesOnly: deletion.FavoritesOnly));
        if (!deletion.IncludingFavorites) where += $" AND favorited_at IS NULL AND {NotGroupedCondition}";
        return (where, parameters);
    }

    /// <summary>只读预览按新预算清理的结果，不修改数据库也不删除图片文件。</summary>
    public CleanupResult PreviewCleanup(ClipboardHistoryLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (limits.ValidationError() is { } error) throw new ArgumentException(error, nameof(limits));
        lock (_gate)
        {
            ThrowIfDisposed();
            return PlanCleanup(limits).Result;
        }
    }

    /// <summary>按预算清理（启动时和每天执行一次，用来处理按天数过期的记录）。</summary>
    public CleanupResult EnforceBudgets(ClipboardHistoryLimits limits)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var plan = InTransaction(() => EnforceBudgetsInTransaction(limits));
            AfterWrite(plan);
            return plan.Result;
        }
    }

    // ───────────────────────── 查询 ─────────────────────────

    /// <summary>按主键查询单条记录（钉图右键菜单实时读取收藏状态与存在性，不受当前分页筛选限制）。</summary>
    public ClipboardRecord? FindById(Guid id)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return FindByIdUnlocked(id);
        }
    }

    public HistoryPage Query(HistoryQuery query, CancellationToken cancellation = default)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var limit = Math.Clamp(query.Limit, 0, 10_000);
            var offset = Math.Max(0, query.Offset);
            var (where, parameters) = BuildFilter(query);
            var sortColumn = query.FavoritesOnly ? "favorited_at" : "created_at";
            var needle = SearchText.Normalize(query.Text);
            return needle.Length == 0
                ? QueryPlain(limit, offset, where, parameters, sortColumn)
                : QueryFuzzy(limit, offset, needle, where, parameters, sortColumn, cancellation);
        }
    }

    public HistoryUsage Usage()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var count = (int)Scalar<long>("SELECT COUNT(*) FROM clipboard_records");
            var textBytes = Scalar<long>("SELECT COALESCE(SUM(text_bytes), 0) FROM clipboard_records");
            var imageCount = (int)Scalar<long>("SELECT COUNT(*) FROM clipboard_records WHERE kind = 'image'");
            // 同一个图片文件可能被多条记录引用，按文件去重后再求和。
            var imageBytes = Scalar<long>(
                "SELECT COALESCE(SUM(bytes), 0) FROM " +
                "(SELECT MAX(image_bytes) AS bytes FROM clipboard_records WHERE image_path IS NOT NULL GROUP BY image_path)");
            return new HistoryUsage(count, textBytes, imageBytes, imageCount);
        }
    }

    private HistoryPage QueryPlain(int limit, int offset, string where, List<(string, object?)> parameters, string sortColumn)
    {
        var total = (int)Scalar<long>($"SELECT COUNT(*) FROM clipboard_records WHERE {where}", [.. parameters]);
        var records = ReadRecords(
            $"SELECT {RecordColumns} FROM clipboard_records WHERE {where} " +
            $"ORDER BY {sortColumn} DESC, id DESC LIMIT $limit OFFSET $offset",
            [.. parameters, ("$limit", limit + 1), ("$offset", offset)]);
        return ToPage(records, limit, total);
    }

    /// <summary>
    /// 模糊搜索不能用 SQL 的 LIKE 预筛（会漏掉 a…b…c 这类子序列命中），所以与 mac 一样逐行在内存里匹配。
    /// 排序同 mac：完整命中 → 连续命中 → 子序列命中，组内按时间倒序；最后是来源应用名包含关键词的记录。
    /// 按索引顺序只扫一遍、在内存里分组：不让 SQLite 对整张表计算 instr 再排序，也不必读两遍正文。
    /// </summary>
    private HistoryPage QueryFuzzy(
        int limit, int offset, string needle, string where, List<(string, object?)> parameters,
        string sortColumn, CancellationToken cancellation)
    {
        List<string>[] groups = [[], [], [], []];
        // 来源应用名重复得很多（同一个浏览器、聊天软件），归一化结果按名字缓存。
        var sources = new Dictionary<string, bool>(StringComparer.Ordinal);
        using (var command = Command(
            $"SELECT id, search_text, NULLIF(COALESCE(source_device_name || ' · ', '') || COALESCE(source_name, ''), '') FROM clipboard_records WHERE {where} ORDER BY {sortColumn} DESC, id DESC",
            [.. parameters]))
        using (var reader = command.ExecuteReader())
        {
            var scanned = 0;
            while (reader.Read())
            {
                if (++scanned % 64 == 0) cancellation.ThrowIfCancellationRequested();
                var text = reader.GetString(1);
                int group;
                if (text.Length == needle.Length && text == needle) group = 0;
                else if (text.Contains(needle, StringComparison.Ordinal)) group = 1;
                else if (SearchText.Matches(needle, text)) group = 2;
                else if (!reader.IsDBNull(2) && SourceMatches(reader.GetString(2))) group = 3;
                else continue;
                groups[group].Add(reader.GetString(0));
            }
        }
        cancellation.ThrowIfCancellationRequested();

        bool SourceMatches(string name)
        {
            if (!sources.TryGetValue(name, out var hit)) sources[name] = hit = SearchText.Normalize(name).Contains(needle, StringComparison.Ordinal);
            return hit;
        }

        var matched = groups.Sum(group => group.Count);
        // 多取一条，用来判断后面还有没有（ToPage 会去掉它）。
        var pageIds = groups.SelectMany(group => group).Skip(offset).Take(limit + 1).ToList();
        var records = new List<ClipboardRecord>();
        if (pageIds.Count > 0)
        {
            var byId = new Dictionary<string, ClipboardRecord>(StringComparer.OrdinalIgnoreCase);
            for (var start = 0; start < pageIds.Count; start += SqliteChunkSize)
            {
                var count = Math.Min(SqliteChunkSize, pageIds.Count - start);
                var names = new string[count];
                var idParameters = new (string, object?)[count];
                for (var i = 0; i < count; i++)
                {
                    names[i] = $"$id{i}";
                    idParameters[i] = (names[i], pageIds[start + i]);
                }
                foreach (var record in ReadRecords(
                    $"SELECT {RecordColumns} FROM clipboard_records WHERE id IN ({string.Join(", ", names)})",
                    idParameters))
                {
                    byId[Key(record.Id)] = record;
                }
            }
            records.AddRange(pageIds.Where(byId.ContainsKey).Select(id => byId[id]));
        }
        return ToPage(records, limit, matched);
    }

    private static HistoryPage ToPage(List<ClipboardRecord> records, int limit, int total)
    {
        var hasMore = records.Count > limit;
        if (hasMore) records.RemoveAt(records.Count - 1);
        return new HistoryPage(records, hasMore, total);
    }

    private static (string Where, List<(string, object?)> Parameters) BuildFilter(HistoryQuery query)
    {
        var conditions = new List<string> { "1 = 1" };
        var parameters = new List<(string, object?)>();
        if (query.FavoritesOnly) conditions.Add("favorited_at IS NOT NULL");
        if (query.ExcludingFolderMembers) conditions.Add(NotGroupedCondition);
        switch (query.Filter)
        {
            case HistoryFilter.Text:
            case HistoryFilter.Link:
            case HistoryFilter.Image:
            case HistoryFilter.File:
                conditions.Add("kind = $kind");
                var kind = query.Filter switch
                {
                    HistoryFilter.Link => ClipboardKind.Link,
                    HistoryFilter.Image => ClipboardKind.Image,
                    HistoryFilter.File => ClipboardKind.File,
                    _ => ClipboardKind.Text,
                };
                parameters.Add(("$kind", kind.ToStorage()));
                break;
            case HistoryFilter.TextAndLink:
                conditions.Add("kind IN ('text', 'link')");
                break;
        }
        return (string.Join(" AND ", conditions), parameters);
    }

    // ───────────────────────── 备份 ─────────────────────────

    public sealed record BackupSnapshotSummary(
        int RecordCount,
        int FavoriteCount,
        int GroupCount,
        int TodoCount,
        int QrCodeCount,
        IReadOnlyList<string> ReferencedImagePaths,
        IReadOnlyList<string> ReferencedQrCodePaths);

    public sealed record BackupDatabaseRestoreResult(
        int ImportedRecordCount,
        int MergedDuplicateRecordCount,
        int ImportedGroupCount,
        int ImportedTodoCount,
        int ImportedQrCodeCount,
        string? SafetyBackupPath);

    /// <summary>
    /// 使用 SQLite 在线备份接口导出一致性单文件快照，清除 <c>settings</c> 表并规范化媒体相对路径。
    /// </summary>
    public BackupSnapshotSummary ExportBackupSnapshot(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        lock (_gate)
        {
            ThrowIfDisposed();
            var recordCount = (int)Scalar<long>("SELECT COUNT(*) FROM clipboard_records");
            var favoriteCount = (int)Scalar<long>("SELECT COUNT(*) FROM clipboard_records WHERE favorited_at IS NOT NULL");
            var groupCount = (int)Scalar<long>("SELECT COUNT(*) FROM clipboard_groups");
            var todoCount = (int)Scalar<long>("SELECT COUNT(*) FROM todos");
            var qrCodeCount = (int)Scalar<long>("SELECT COUNT(*) FROM qr_codes");

            var imagePaths = new List<string>();
            using (var cmd = Command("SELECT DISTINCT image_path FROM clipboard_records WHERE image_path IS NOT NULL"))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read()) imagePaths.Add(reader.GetString(0));
            }
            var qrPaths = new List<string>();
            using (var cmd = Command("SELECT DISTINCT image_path FROM qr_codes"))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read()) qrPaths.Add(reader.GetString(0));
            }

            var fullDestination = Path.GetFullPath(destinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
            var temporary = $"{fullDestination}.tmp-{Guid.NewGuid():N}";
            try
            {
                WriteOnlineBackupUnlocked(temporary);

                using (var snapshotConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString()))
                {
                    snapshotConn.Open();
                    ExecuteOn(snapshotConn, null, "PRAGMA journal_mode = DELETE");
                    using var tx = snapshotConn.BeginTransaction(deferred: false);
                    // 绝不将本机 settings（快捷键、路径、同步密钥等）打包进跨端备份。
                    ExecuteOn(snapshotConn, tx, "DELETE FROM settings");

                    var recordUpdates = new List<(string Id, string Normalized)>();
                    using (var cmd = CreateCommand(snapshotConn, tx, "SELECT id, image_path FROM clipboard_records WHERE image_path IS NOT NULL"))
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var id = reader.GetString(0);
                            var rawPath = reader.GetString(1);
                            var normalized = BackupArchive.NormalizeAssetFileName(rawPath);
                            if (normalized is not null && !string.Equals(normalized, rawPath, StringComparison.Ordinal))
                            {
                                recordUpdates.Add((id, normalized));
                            }
                        }
                    }
                    foreach (var (id, normalized) in recordUpdates)
                    {
                        ExecuteOn(snapshotConn, tx, "UPDATE clipboard_records SET image_path = $path WHERE id = $id",
                            ("$path", normalized), ("$id", id));
                    }

                    var qrUpdates = new List<(string Id, string Normalized)>();
                    using (var cmd = CreateCommand(snapshotConn, tx, "SELECT id, image_path FROM qr_codes"))
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var id = reader.GetString(0);
                            var rawPath = reader.GetString(1);
                            var normalized = BackupArchive.NormalizeAssetFileName(rawPath);
                            if (normalized is not null && !string.Equals(normalized, rawPath, StringComparison.Ordinal))
                            {
                                qrUpdates.Add((id, normalized));
                            }
                        }
                    }
                    foreach (var (id, normalized) in qrUpdates)
                    {
                        ExecuteOn(snapshotConn, tx, "UPDATE qr_codes SET image_path = $path WHERE id = $id",
                            ("$path", normalized), ("$id", id));
                    }

                    tx.Commit();
                }

                DeleteIfExists(temporary + "-wal");
                DeleteIfExists(temporary + "-shm");
                File.Move(temporary, fullDestination, overwrite: true);
            }
            finally
            {
                DeleteIfExists(temporary);
                DeleteIfExists(temporary + "-wal");
                DeleteIfExists(temporary + "-shm");
            }

            return new BackupSnapshotSummary(recordCount, favoriteCount, groupCount, todoCount, qrCodeCount, imagePaths, qrPaths);
        }
    }

    /// <summary>
    /// 从已校验的备份 SQLite 数据库恢复数据（支持 <see cref="BackupImportMode.Merge"/> 与 <see cref="BackupImportMode.Replace"/>，绝不修改本机 <c>settings</c>）。
    /// </summary>
    public BackupDatabaseRestoreResult RestoreFromBackupDatabase(string backupDatabasePath, BackupImportMode mode, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDatabasePath);
        var payload = ReadBackupDatabasePayload(backupDatabasePath);
        var timestamp = (now ?? _clock.GetUtcNow()).ToUniversalTime();

        lock (_gate)
        {
            ThrowIfDisposed();

            string? safetyBackupPath = null;
            if (mode == BackupImportMode.Replace)
            {
                safetyBackupPath = $"{DatabasePath}.pre-restore-{timestamp:yyyyMMdd-HHmmss}.bak";
                var tempSafety = $"{safetyBackupPath}.tmp-{Guid.NewGuid():N}";
                try
                {
                    WriteOnlineBackupUnlocked(tempSafety);
                    File.Move(tempSafety, safetyBackupPath, overwrite: true);
                }
                finally
                {
                    DeleteIfExists(tempSafety);
                    DeleteIfExists(tempSafety + "-wal");
                    DeleteIfExists(tempSafety + "-shm");
                }
            }

            var importedRecords = 0;
            var mergedDuplicates = 0;
            var importedGroups = 0;
            var importedTodos = 0;
            var importedQrs = 0;

            InTransaction(() =>
            {
                if (mode == BackupImportMode.Replace)
                {
                    Execute("DELETE FROM clipboard_group_members");
                    Execute("DELETE FROM clipboard_groups");
                    Execute("DELETE FROM clipboard_records");
                    Execute("DELETE FROM todos");
                    Execute("DELETE FROM qr_codes");

                    var insertedRecordIds = new HashSet<Guid>();
                    foreach (var record in payload.Records)
                    {
                        var textBytes = Encoding.UTF8.GetByteCount(record.Text ?? "");
                        var imageBytes = record.ImagePath is null ? 0 : _images.SizeOf(record.ImagePath);
                        InsertOrReplace(record, textBytes, imageBytes);
                        insertedRecordIds.Add(record.Id);
                        importedRecords++;
                    }

                    var insertedGroupIds = new HashSet<Guid>();
                    foreach (var group in payload.Groups)
                    {
                        Execute(
                            "INSERT INTO clipboard_groups(id, name, color_index, created_at, updated_at) VALUES($id, $name, $color, $created, $updated) " +
                            "ON CONFLICT(id) DO UPDATE SET name = excluded.name, color_index = excluded.color_index, created_at = excluded.created_at, updated_at = excluded.updated_at",
                            ("$id", Key(group.Id)),
                            ("$name", group.Name),
                            ("$color", ClipboardGroupPalette.Normalize(group.ColorIndex)),
                            ("$created", UnixTime.ToSeconds(group.CreatedAt)),
                            ("$updated", UnixTime.ToSeconds(group.UpdatedAt)));
                        insertedGroupIds.Add(group.Id);
                        importedGroups++;
                    }

                    foreach (var member in payload.GroupMembers)
                    {
                        if (!insertedGroupIds.Contains(member.GroupId) || !insertedRecordIds.Contains(member.RecordId))
                            continue;
                        var addedSeconds = UnixTime.ToSeconds(member.AddedAt);
                        Execute(
                            "INSERT INTO clipboard_group_members(group_id, record_id, added_at) VALUES($gid, $rid, $added) " +
                            "ON CONFLICT(group_id, record_id) DO NOTHING",
                            ("$gid", Key(member.GroupId)),
                            ("$rid", Key(member.RecordId)),
                            ("$added", addedSeconds));
                        Execute(
                            "UPDATE clipboard_records SET favorited_at = $at WHERE id = $id AND favorited_at IS NULL",
                            ("$at", addedSeconds), ("$id", Key(member.RecordId)));
                    }

                    foreach (var todo in payload.Todos)
                    {
                        UpsertTodoInTransaction(todo);
                        importedTodos++;
                    }

                    foreach (var qr in payload.QrCodes)
                    {
                        UpsertQrInTransaction(qr);
                        importedQrs++;
                    }

                    RecordChange();
                }
                else
                {
                    var recordIdMap = new Dictionary<Guid, Guid>();
                    foreach (var incoming in payload.Records)
                    {
                        var existing = FindByIdUnlocked(incoming.Id) ?? FindByHash(incoming.ContentHash);
                        if (existing is not null)
                        {
                            recordIdMap[incoming.Id] = existing.Id;
                            var mergedSource = existing is { SourceName: null, SourceBundle: null, SourceDevice: null }
                                ? incoming.Source
                                : existing.Source;
                            var hasIncomingOcr = string.IsNullOrEmpty(existing.OcrText) && !string.IsNullOrEmpty(incoming.OcrText);
                            var mergedOcrText = hasIncomingOcr ? incoming.OcrText : existing.OcrText;
                            var mergedOcrIndexed = hasIncomingOcr
                                ? incoming.OcrIndexedAt
                                : (existing.OcrIndexedAt ?? incoming.OcrIndexedAt);
                            var merged = existing with
                            {
                                CreatedAt = incoming.CreatedAt > existing.CreatedAt ? incoming.CreatedAt : existing.CreatedAt,
                                LastUsedAt = LaterTime(existing.LastUsedAt, incoming.LastUsedAt),
                                FavoritedAt = existing.FavoritedAt ?? incoming.FavoritedAt,
                                ImagePath = existing.ImagePath ?? incoming.ImagePath,
                                OcrText = mergedOcrText,
                                OcrIndexedAt = mergedOcrIndexed,
                                HasRichText = existing.HasRichText || incoming.HasRichText,
                                Source = mergedSource,
                            };
                            var textBytes = Encoding.UTF8.GetByteCount(merged.Text ?? "");
                            var imageBytes = merged.ImagePath is null ? 0 : _images.SizeOf(merged.ImagePath);
                            InsertOrReplace(merged, textBytes, imageBytes);
                            mergedDuplicates++;
                        }
                        else
                        {
                            recordIdMap[incoming.Id] = incoming.Id;
                            var textBytes = Encoding.UTF8.GetByteCount(incoming.Text ?? "");
                            var imageBytes = incoming.ImagePath is null ? 0 : _images.SizeOf(incoming.ImagePath);
                            InsertOrReplace(incoming, textBytes, imageBytes);
                            importedRecords++;
                        }
                    }

                    foreach (var group in payload.Groups)
                    {
                        var exists = Scalar<long>("SELECT COUNT(*) FROM clipboard_groups WHERE id = $id", ("$id", Key(group.Id))) > 0;
                        if (exists)
                        {
                            TouchGroup(group.Id, group.UpdatedAt);
                        }
                        else
                        {
                            Execute(
                                "INSERT INTO clipboard_groups(id, name, color_index, created_at, updated_at) VALUES($id, $name, $color, $created, $updated)",
                                ("$id", Key(group.Id)),
                                ("$name", group.Name),
                                ("$color", ClipboardGroupPalette.Normalize(group.ColorIndex)),
                                ("$created", UnixTime.ToSeconds(group.CreatedAt)),
                                ("$updated", UnixTime.ToSeconds(group.UpdatedAt)));
                            importedGroups++;
                        }
                    }

                    foreach (var member in payload.GroupMembers)
                    {
                        var targetRecordId = recordIdMap.TryGetValue(member.RecordId, out var mapped) ? mapped : member.RecordId;
                        var groupExists = Scalar<long>("SELECT COUNT(*) FROM clipboard_groups WHERE id = $id", ("$id", Key(member.GroupId))) > 0;
                        var recordExists = Scalar<long>("SELECT COUNT(*) FROM clipboard_records WHERE id = $id", ("$id", Key(targetRecordId))) > 0;
                        if (!groupExists || !recordExists) continue;
                        var addedSeconds = UnixTime.ToSeconds(member.AddedAt);
                        Execute(
                            "INSERT INTO clipboard_group_members(group_id, record_id, added_at) VALUES($gid, $rid, $added) " +
                            "ON CONFLICT(group_id, record_id) DO NOTHING",
                            ("$gid", Key(member.GroupId)),
                            ("$rid", Key(targetRecordId)),
                            ("$added", addedSeconds));
                        Execute(
                            "UPDATE clipboard_records SET favorited_at = $at WHERE id = $id AND favorited_at IS NULL",
                            ("$at", addedSeconds), ("$id", Key(targetRecordId)));
                    }

                    foreach (var rawTodo in payload.Todos)
                    {
                        if (Scalar<long>("SELECT COUNT(*) FROM todos WHERE id = $id", ("$id", Key(rawTodo.Id))) > 0)
                            continue;
                        var todo = rawTodo.SourceId is { } src && recordIdMap.TryGetValue(src, out var mapped)
                            ? rawTodo with { SourceId = mapped }
                            : rawTodo;
                        UpsertTodoInTransaction(todo);
                        importedTodos++;
                    }

                    foreach (var rawQr in payload.QrCodes)
                    {
                        if (Scalar<long>("SELECT COUNT(*) FROM qr_codes WHERE id = $id", ("$id", Key(rawQr.Id))) > 0)
                            continue;
                        var qr = rawQr.SourceId is { } src && recordIdMap.TryGetValue(src, out var mapped)
                            ? rawQr with { SourceId = mapped }
                            : rawQr;
                        UpsertQrInTransaction(qr);
                        importedQrs++;
                    }

                    RecordChange();
                }
            });

            try { Backup(); }
            catch (Exception error) { Log.Warn($"恢复后刷新数据库备份失败：{error.Message}"); }

            return new BackupDatabaseRestoreResult(importedRecords, mergedDuplicates, importedGroups, importedTodos, importedQrs, safetyBackupPath);
        }
    }

    private sealed record BackupGroupMemberRow(Guid GroupId, Guid RecordId, DateTimeOffset AddedAt);

    private sealed record BackupDatabasePayload(
        List<ClipboardRecord> Records,
        List<ClipboardGroup> Groups,
        List<BackupGroupMemberRow> GroupMembers,
        List<TodoRecord> Todos,
        List<QrRecord> QrCodes);

    private static DateTimeOffset? LaterTime(DateTimeOffset? left, DateTimeOffset? right) => (left, right) switch
    {
        ({ } l, { } r) => l >= r ? l : r,
        ({ } l, null) => l,
        (null, { } r) => r,
        _ => null,
    };

    private static BackupDatabasePayload ReadBackupDatabasePayload(string backupDatabasePath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = backupDatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var conn = new SqliteConnection(cs);
        conn.Open();

        using (var check = CreateCommand(conn, null, "PRAGMA integrity_check"))
        {
            if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase))
                throw new BackupArchiveException(L("备份数据库完整性检查失败。", "Backup database integrity check failed."));
        }
        using (var version = CreateCommand(conn, null, "PRAGMA user_version"))
        {
            var userVersion = Convert.ToInt32(version.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (userVersion > MaximumReadableSchemaVersion)
                throw new BackupArchiveException(L($"备份数据库版本 {userVersion} 不受支持。", $"Backup database schema version {userVersion} is not supported."));
        }

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = CreateCommand(conn, null, "SELECT name FROM sqlite_master WHERE type = 'table'"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read()) tables.Add(reader.GetString(0));
        }
        if (!tables.Contains("clipboard_records"))
            throw new BackupArchiveException(L("备份数据库缺少 clipboard_records 数据表。", "Backup database is missing clipboard_records table."));

        var recordCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = CreateCommand(conn, null, "PRAGMA table_info(clipboard_records)"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read()) recordCols.Add(reader.GetString(1));
        }
        string Col(string name) => recordCols.Contains(name) ? name : "NULL";

        var records = new List<ClipboardRecord>();
        using (var cmd = CreateCommand(conn, null,
            $"SELECT id, kind, preview, text, url_string, image_path, source_name, source_bundle, content_hash, created_at, last_used_at, " +
            $"{Col("favorited_at")}, {Col("ocr_text")}, {Col("ocr_indexed_at")}, {Col("has_rich_text")}, {Col("source_device_id")}, {Col("source_device_name")} " +
            "FROM clipboard_records"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var record = ReadRecord(reader, offset: 0);
                var normalizedImage = record.ImagePath is null ? null : BackupArchive.NormalizeAssetFileName(record.ImagePath);
                records.Add(record with { ImagePath = normalizedImage });
            }
        }

        var groups = new List<ClipboardGroup>();
        if (tables.Contains("clipboard_groups"))
        {
            using var cmd = CreateCommand(conn, null, "SELECT id, name, color_index, created_at, updated_at FROM clipboard_groups");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                groups.Add(new ClipboardGroup
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    Name = reader.GetString(1),
                    ColorIndex = ClipboardGroupPalette.Normalize(reader.GetInt32(2)),
                    CreatedAt = UnixTime.FromSeconds(reader.GetDouble(3)),
                    UpdatedAt = UnixTime.FromSeconds(reader.GetDouble(4)),
                });
            }
        }

        var groupMembers = new List<BackupGroupMemberRow>();
        if (tables.Contains("clipboard_group_members"))
        {
            using var cmd = CreateCommand(conn, null, "SELECT group_id, record_id, added_at FROM clipboard_group_members");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                groupMembers.Add(new BackupGroupMemberRow(
                    Guid.Parse(reader.GetString(0)),
                    Guid.Parse(reader.GetString(1)),
                    UnixTime.FromSeconds(reader.GetDouble(2))));
            }
        }

        var todos = new List<TodoRecord>();
        if (tables.Contains("todos"))
        {
            using var cmd = CreateCommand(conn, null,
                "SELECT id, title, detail, is_completed, category_path, external_link, priority, due_date, source_record_id, created_at FROM todos");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var priority = reader.GetString(6);
                if (priority is not ("low" or "normal" or "high")) priority = "normal";
                todos.Add(new TodoRecord
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    Title = reader.GetString(1),
                    Detail = reader.GetString(2),
                    Completed = reader.GetInt64(3) != 0,
                    Category = reader.GetString(4),
                    Link = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Priority = priority,
                    Due = reader.IsDBNull(7) ? null : UnixTime.FromSeconds(reader.GetDouble(7)),
                    SourceId = reader.IsDBNull(8) ? null : Guid.Parse(reader.GetString(8)),
                    Created = UnixTime.FromSeconds(reader.GetDouble(9)),
                });
            }
        }

        var qrCodes = new List<QrRecord>();
        if (tables.Contains("qr_codes"))
        {
            using var cmd = CreateCommand(conn, null, "SELECT id, content, image_path, source_record_id, created_at FROM qr_codes");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var normalizedPath = BackupArchive.NormalizeAssetFileName(reader.GetString(2));
                if (normalizedPath is null) continue;
                qrCodes.Add(new QrRecord(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    normalizedPath,
                    reader.IsDBNull(3) ? null : Guid.Parse(reader.GetString(3)),
                    UnixTime.FromSeconds(reader.GetDouble(4))));
            }
        }

        return new BackupDatabasePayload(records, groups, groupMembers, todos, qrCodes);
    }

    private void UpsertTodoInTransaction(TodoRecord todo)
    {
        Execute(
            "INSERT INTO todos(id,title,detail,is_completed,category_path,external_link,priority,due_date,source_record_id,created_at) " +
            "VALUES($id,$title,$detail,$completed,$category,$link,$priority,$due,$source,$created) " +
            "ON CONFLICT(id) DO UPDATE SET title=excluded.title,detail=excluded.detail,is_completed=excluded.is_completed,category_path=excluded.category_path,external_link=excluded.external_link,priority=excluded.priority,due_date=excluded.due_date,source_record_id=excluded.source_record_id",
            ("$id", Key(todo.Id)),
            ("$title", string.IsNullOrWhiteSpace(todo.Title) ? "Untitled" : todo.Title.Trim()),
            ("$detail", todo.Detail),
            ("$completed", todo.Completed ? 1 : 0),
            ("$category", string.IsNullOrWhiteSpace(todo.Category) ? "最近待办" : todo.Category.Trim()),
            ("$link", todo.Link),
            ("$priority", todo.Priority is ("low" or "normal" or "high") ? todo.Priority : "normal"),
            ("$due", todo.Due is { } due ? UnixTime.ToSeconds(due) : null),
            ("$source", todo.SourceId is { } source ? Key(source) : null),
            ("$created", UnixTime.ToSeconds(todo.Created)));
    }

    private void UpsertQrInTransaction(QrRecord record)
    {
        Execute(
            "INSERT INTO qr_codes(id,content,image_path,source_record_id,created_at) VALUES($id,$content,$path,$source,$created) " +
            "ON CONFLICT(id) DO UPDATE SET content=excluded.content,image_path=excluded.image_path,source_record_id=excluded.source_record_id,created_at=excluded.created_at",
            ("$id", Key(record.Id)),
            ("$content", record.Content),
            ("$path", record.ImagePath),
            ("$source", record.SourceId is { } source ? Key(source) : null),
            ("$created", UnixTime.ToSeconds(record.Created)));
    }

    private void WriteOnlineBackupUnlocked(string destinationPath)
    {
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destinationPath, Pooling = false }.ToString());
        destination.Open();
        _connection.BackupDatabase(destination);
    }

    private static SqliteCommand CreateCommand(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return command;
    }

    private static void ExecuteOn(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = CreateCommand(connection, transaction, sql, parameters);
        command.ExecuteNonQuery();
    }

    private static void DeleteIfExists(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>用 SQLite 在线备份接口复制一份完整数据库到 .bak。</summary>
    public void Backup()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var temporary = $"{BackupPath}.tmp-{Guid.NewGuid():N}";
            try
            {
                using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString()))
                {
                    destination.Open();
                    _connection.BackupDatabase(destination);
                }
                File.Move(temporary, BackupPath, overwrite: true);
                _lastBackupAt = _clock.GetUtcNow();
                _changesSinceBackup = 0;
                _nextBackupRetryAt = DateTimeOffset.MinValue;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>与 mac 相同：累计 500 次改动，或距上次备份满 24 小时，就备份一次；失败后退避 15 分钟，不打断已提交写入。</summary>
    private void MaybeBackup()
    {
        var now = _clock.GetUtcNow();
        if (now < _nextBackupRetryAt) return;
        if (_changesSinceBackup >= BackupEveryChanges || now - _lastBackupAt >= BackupInterval)
        {
            try
            {
                Backup();
            }
            catch (Exception error)
            {
                _nextBackupRetryAt = now + BackupRetryBackoff;
                Log.Error("数据库备份失败，15 分钟后重试", error);
            }
        }
    }

    // ───────────────────────── 内部实现 ─────────────────────────

    private CleanupPlan EnforceBudgetsInTransaction(ClipboardHistoryLimits limits)
    {
        var plan = PlanCleanup(limits);
        if (plan.Ids.Count > 0)
        {
            DeleteIdsInChunks(plan.Ids);
            RecordChange();
        }
        return plan;
    }

    private CleanupPlan PlanCleanup(ClipboardHistoryLimits limits)
    {
        var now = Now();
        long nonFavCount = 0;
        long nonFavTextBytes = 0;
        long nonFavImageBytes = 0;
        double? oldestCreatedAt = null;
        using (var summary = Command(
            "SELECT COUNT(*), COALESCE(SUM(MAX(0, text_bytes)), 0), COALESCE(SUM(MAX(0, image_bytes)), 0), MIN(created_at) " +
            $"FROM clipboard_records WHERE favorited_at IS NULL AND {NotGroupedCondition}"))
        using (var reader = summary.ExecuteReader())
        {
            if (reader.Read())
            {
                nonFavCount = reader.GetInt64(0);
                nonFavTextBytes = reader.GetInt64(1);
                nonFavImageBytes = reader.GetInt64(2);
                oldestCreatedAt = reader.IsDBNull(3) ? null : reader.GetDouble(3);
            }
        }

        var cutoff = limits.RetentionDays > 0 ? now - limits.RetentionDays * 86_400.0 : double.NegativeInfinity;
        if (nonFavCount == 0 ||
            (nonFavCount <= limits.MaximumRecordCount &&
             nonFavTextBytes <= limits.MaximumTotalTextBytes &&
             nonFavImageBytes <= limits.MaximumImageDiskBytes &&
             (limits.RetentionDays <= 0 || oldestCreatedAt is null || oldestCreatedAt.Value >= cutoff)))
        {
            return new CleanupPlan([], [], CleanupResult.None);
        }

        var candidates = new List<CleanupCandidate>();
        using (var command = Command(
            "SELECT id, text_bytes, image_bytes, image_path, created_at, " +
            $"(favorited_at IS NOT NULL OR NOT {NotGroupedCondition}) " +
            "FROM clipboard_records ORDER BY created_at ASC, id ASC"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                candidates.Add(new CleanupCandidate(
                    reader.GetString(0),
                    Math.Max(0, reader.GetInt64(1)),
                    Math.Max(0, reader.GetInt64(2)),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetDouble(4),
                    reader.GetInt64(5) != 0));
            }
        }

        return CleanupPlanner.Plan(candidates, limits, now);
    }

    private void DeleteIdsInChunks(IReadOnlyList<string> ids)
    {
        for (var start = 0; start < ids.Count; start += SqliteChunkSize)
        {
            var count = Math.Min(SqliteChunkSize, ids.Count - start);
            var names = new string[count];
            var parameters = new (string, object?)[count];
            for (var i = 0; i < count; i++)
            {
                names[i] = $"$id{i}";
                parameters[i] = (names[i], ids[start + i]);
            }
            Execute($"DELETE FROM clipboard_records WHERE id IN ({string.Join(", ", names)})", parameters);
        }
    }

    /// <summary>事务提交后：删除已经没有引用的图片文件，再按需备份。</summary>
    private void AfterWrite(CleanupPlan? plan)
    {
        foreach (var path in plan?.FreedImagePaths ?? [])
        {
            // 清理期间如果有新记录又引用了同一个文件，就保留它。
            if (Scalar<long>("SELECT COUNT(*) FROM clipboard_records WHERE image_path = $path", ("$path", path)) == 0)
            {
                _images.Delete(path);
            }
        }
        MaybeBackup();
    }

    private void EnsureRecordColumn(string columnName, string definition)
    {
        using var command = Command("PRAGMA table_info(clipboard_records)");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }
        Execute($"ALTER TABLE clipboard_records ADD COLUMN {columnName} {definition}");
    }

    private static string BuildSearchText(ClipboardRecord record)
    {
        var primary = record.Text ?? record.UrlString ?? record.Preview;
        if (!string.IsNullOrEmpty(record.OcrText))
        {
            primary = primary + "\n" + record.OcrText;
        }
        return SearchText.Normalize(primary);
    }

    private void InsertOrReplace(ClipboardRecord record, long textBytes, long imageBytes)
    {
        Execute(
            "INSERT INTO clipboard_records(id, kind, preview, text, url_string, image_path, source_name, source_bundle, " +
            "content_hash, created_at, last_used_at, text_bytes, image_bytes, search_text, favorited_at, ocr_text, ocr_indexed_at, has_rich_text, " +
            "source_device_id, source_device_name) " +
            "VALUES($id, $kind, $preview, $text, $url, $image, $sourceName, $sourceBundle, " +
            "$hash, $created, $lastUsed, $textBytes, $imageBytes, $search, $favorited, $ocrText, $ocrIndexedAt, $hasRichText, $deviceId, $deviceName) " +
            "ON CONFLICT(id) DO UPDATE SET kind = excluded.kind, preview = excluded.preview, text = excluded.text, " +
            "url_string = excluded.url_string, image_path = excluded.image_path, source_name = excluded.source_name, " +
            "source_bundle = excluded.source_bundle, content_hash = excluded.content_hash, created_at = excluded.created_at, " +
            "last_used_at = excluded.last_used_at, text_bytes = excluded.text_bytes, image_bytes = excluded.image_bytes, " +
            "search_text = excluded.search_text, favorited_at = excluded.favorited_at, " +
            "ocr_text = excluded.ocr_text, ocr_indexed_at = excluded.ocr_indexed_at, has_rich_text = excluded.has_rich_text, " +
            "source_device_id = excluded.source_device_id, source_device_name = excluded.source_device_name",
            ("$id", Key(record.Id)),
            ("$kind", record.Kind.ToStorage()),
            ("$preview", record.Preview),
            ("$text", record.Text),
            ("$url", record.UrlString),
            ("$image", record.ImagePath),
            ("$sourceName", record.SourceName),
            ("$sourceBundle", record.SourceBundle),
            ("$hash", record.ContentHash),
            ("$created", UnixTime.ToSeconds(record.CreatedAt)),
            ("$lastUsed", record.LastUsedAt is { } used ? UnixTime.ToSeconds(used) : null),
            ("$textBytes", textBytes),
            ("$imageBytes", imageBytes),
            ("$search", BuildSearchText(record)),
            ("$favorited", record.FavoritedAt is { } fav ? UnixTime.ToSeconds(fav) : null),
            ("$ocrText", record.OcrText),
            ("$ocrIndexedAt", record.OcrIndexedAt is { } indexed ? UnixTime.ToSeconds(indexed) : null),
            ("$hasRichText", record.HasRichText ? 1 : 0),
            ("$deviceId", record.SourceDevice?.Id),
            ("$deviceName", record.SourceDevice?.Name));
    }

    private ClipboardRecord? FindByIdUnlocked(Guid id) =>
        ReadRecords(
            $"SELECT {RecordColumns} FROM clipboard_records WHERE id = $id LIMIT 1",
            [("$id", Key(id))]).FirstOrDefault();

    public ClipboardRecord? FindByContent(string contentHash)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return FindByHash(contentHash);
        }
    }

    private ClipboardRecord? FindByHash(string hash) =>
        ReadRecords(
            $"SELECT {RecordColumns} FROM clipboard_records WHERE content_hash = $hash ORDER BY created_at DESC, id DESC LIMIT 1",
            [("$hash", hash)]).FirstOrDefault();

    private List<ClipboardRecord> ReadRecords(string sql, (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var records = new List<ClipboardRecord>();
        while (reader.Read()) records.Add(ReadRecord(reader, offset: 0));
        return records;
    }

    private static ClipboardRecord ReadRecord(SqliteDataReader reader, int offset)
    {
        string? Text(int i) => reader.IsDBNull(offset + i) ? null : reader.GetString(offset + i);
        DateTimeOffset? Time(int i) => reader.IsDBNull(offset + i) ? null : UnixTime.FromSeconds(reader.GetDouble(offset + i));
        return new ClipboardRecord
        {
            Id = Guid.Parse(reader.GetString(offset + 0)),
            Kind = ClipboardKindNames.FromStorage(reader.GetString(offset + 1)),
            Preview = reader.GetString(offset + 2),
            Text = Text(3),
            UrlString = Text(4),
            ImagePath = Text(5),
            SourceName = Text(6),
            SourceBundle = Text(7),
            ContentHash = reader.GetString(offset + 8),
            CreatedAt = UnixTime.FromSeconds(reader.GetDouble(offset + 9)),
            LastUsedAt = Time(10),
            FavoritedAt = Time(11),
            OcrText = Text(12),
            OcrIndexedAt = Time(13),
            HasRichText = !reader.IsDBNull(offset + 14) && reader.GetInt64(offset + 14) != 0,
            SourceDevice = Text(15) is { } device && Text(16) is { } name ? new SourceDevice(device, name) : null,
        };
    }

    private void RecordChange()
    {
        var current = long.TryParse(
            Scalar<string?>("SELECT value FROM metadata WHERE key = 'change_count'"),
            NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
        Execute(
            "INSERT INTO metadata(key, value) VALUES('change_count', $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$v", (current + 1).ToString(CultureInfo.InvariantCulture)));
        if (_transaction is null) _changesSinceBackup++;
        else _pendingChangesInTransaction++;
    }

    private T InTransaction<T>(Func<T> body)
    {
        // deferred: false 对应 BEGIN IMMEDIATE，一开始就拿写锁，避免事务中途升级锁失败。
        _transaction = _connection.BeginTransaction(deferred: false);
        _pendingChangesInTransaction = 0;
        try
        {
            var result = body();
            _transaction.Commit();
            _changesSinceBackup += _pendingChangesInTransaction;
            return result;
        }
        catch
        {
            try { _transaction.Rollback(); }
            catch (Exception rollbackError) { Log.Warn($"事务回滚失败：{rollbackError.Message}"); }
            throw;
        }
        finally
        {
            _pendingChangesInTransaction = 0;
            _transaction.Dispose();
            _transaction = null;
        }
    }

    private void InTransaction(Action body) => InTransaction(() => { body(); return 0; });

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _transaction;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return command;
    }

    private void Execute(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private T Scalar<T>(string sql, params (string, object?)[] parameters)
    {
        using var command = Command(sql, parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? default! : (T)value;
    }

    private double Now() => UnixTime.ToSeconds(_clock.GetUtcNow());

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>ID 存大写带连字符的字符串，与 Swift 的 uuidString 一致。</summary>
    private static string Key(Guid id) => id.ToString("D").ToUpperInvariant();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Dispose();
        }
    }
}
