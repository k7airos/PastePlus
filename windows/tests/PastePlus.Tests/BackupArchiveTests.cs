using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using PastePlus.Core.Models;
using PastePlus.Core.Platform;
using PastePlus.Core.Records;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.Tests;

public sealed class BackupArchiveTests : IDisposable
{
    private readonly TestData.TempDirectory _dir = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    private (HistoryStore Store, ImageFileStore Images, string ImagesDir, string QrDir) OpenStore(string name)
    {
        var root = _dir.File(name);
        var imagesDir = Path.Combine(root, "Images");
        var qrDir = Path.Combine(root, "QRCodes");
        Directory.CreateDirectory(imagesDir);
        Directory.CreateDirectory(qrDir);
        var images = new ImageFileStore(imagesDir);
        var store = HistoryStore.Open(Path.Combine(root, "database.sqlite3"), images, _clock);
        return (store, images, imagesDir, qrDir);
    }

    private ClipboardRecord TextRecord(string text, DateTimeOffset? at = null) =>
        ClipboardRecordFactory.Create(new ClipboardPayload.Text(text), ClipboardHistoryLimits.Default, at ?? _clock.GetUtcNow());

    [Fact]
    public void ExportCreatesValidZipArchiveAndStripsSettings()
    {
        var (store, images, imagesDir, qrDir) = OpenStore("export");
        using var _ = store;

        store.SaveSettings(new AppSettings { IsMonitoringPaused = true, KeepHistoryOrderAfterPaste = true });

        var text = TextRecord("hello windows backup");
        store.Upsert(text, ClipboardHistoryLimits.Default);
        store.SetFavorite(text.Id, _clock.GetUtcNow().AddSeconds(5));

        var png = TestData.Png(12, 12, 7);
        var snapshot = Encoding.UTF8.GetBytes("win-raw-pasteboard");
        var imgRecord = ClipboardRecordFactory.Create(
            new ClipboardPayload.Image(png, snapshot),
            ClipboardHistoryLimits.Default,
            _clock.GetUtcNow().AddSeconds(10));
        store.Upsert(imgRecord, ClipboardHistoryLimits.Default, imageBytes: png, rawSnapshot: snapshot);

        var group = new ClipboardGroup
        {
            Id = Guid.NewGuid(),
            Name = "Work",
            ColorIndex = 1,
            CreatedAt = _clock.GetUtcNow(),
            UpdatedAt = _clock.GetUtcNow().AddSeconds(20),
        };
        store.CreateGroup(group, [text.Id]);

        var todo = new TodoRecord
        {
            Id = Guid.NewGuid(),
            Title = "Check backup",
            Detail = "verify zip",
            Category = "Work",
            Priority = "high",
            SourceId = text.Id,
            Created = _clock.GetUtcNow().AddSeconds(30),
        };
        store.SaveTodo(todo);

        const string qrFile = "qr-win.png";
        File.WriteAllBytes(Path.Combine(qrDir, qrFile), png);
        store.SaveQr(new QrRecord(Guid.NewGuid(), "https://akang.store", qrFile, text.Id, _clock.GetUtcNow().AddSeconds(40)));

        var archivePath = _dir.File("exported.ppbackup");
        var result = BackupArchive.Export(store, imagesDir, qrDir, archivePath, "0.28.0", _clock.GetUtcNow().AddSeconds(60));

        Assert.Equal(1, result.Manifest.FormatVersion);
        Assert.Equal(HistoryStore.SchemaVersion, result.Manifest.SchemaVersion);
        Assert.Equal("windows", result.Manifest.Platform);
        Assert.Equal("0.28.0", result.Manifest.AppVersion);
        Assert.Equal(2, result.Manifest.RecordCount);
        Assert.Equal(1, result.Manifest.FavoriteCount);
        Assert.Equal(1, result.Manifest.GroupCount);
        Assert.Equal(1, result.Manifest.TodoCount);
        Assert.Equal(1, result.Manifest.QrCodeCount);
        Assert.Equal(2, result.Manifest.ImageFileCount); // preview png + .pasteboard
        Assert.Equal(1, result.Manifest.QrCodeFileCount);

        var inspected = BackupArchive.Inspect(archivePath);
        Assert.Equal(result.Manifest, inspected.Manifest);

        using var zip = ZipFile.OpenRead(archivePath);
        var entryNames = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("manifest.json", entryNames);
        Assert.Contains("database.sqlite3", entryNames);
        Assert.Contains($"images/{imgRecord.ImagePath}", entryNames);
        Assert.Contains($"images/{ImageFileStore.SnapshotFileName(imgRecord.ImagePath!)}", entryNames);
        Assert.Contains($"qrcodes/{qrFile}", entryNames);

        var extractedDb = _dir.File("extracted.sqlite3");
        zip.GetEntry("database.sqlite3")!.ExtractToFile(extractedDb);
        using var conn = new SqliteConnection($"Data Source={extractedDb};Mode=ReadOnly;Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM settings";
        Assert.Equal(0L, cmd.ExecuteScalar());
    }

    [Fact]
    public void MergeImportDeduplicatesPreservesFavoritesLaterLastUsedAndLocalSettings()
    {
        var (srcStore, _, srcImagesDir, srcQrDir) = OpenStore("merge-src");
        var (dstStore, dstImages, dstImagesDir, dstQrDir) = OpenStore("merge-dst");
        using var _1 = srcStore;
        using var _2 = dstStore;

        var t0 = _clock.GetUtcNow();
        var sharedInSrc = TextRecord("shared content", t0) with { LastUsedAt = t0.AddMinutes(10) };
        srcStore.Upsert(sharedInSrc, ClipboardHistoryLimits.Default);

        var onlyInSrc = TextRecord("only in backup", t0.AddMinutes(1));
        srcStore.Upsert(onlyInSrc, ClipboardHistoryLimits.Default);
        srcStore.SetFavorite(onlyInSrc.Id, t0.AddMinutes(2));

        var png = TestData.Png(16, 16, 42);
        var snapshot = Encoding.UTF8.GetBytes("snapshot-payload");
        var imgInSrc = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png, snapshot), ClipboardHistoryLimits.Default, t0.AddMinutes(3));
        srcStore.Upsert(imgInSrc, ClipboardHistoryLimits.Default, imageBytes: png, rawSnapshot: snapshot);

        var backupGroup = new ClipboardGroup
        {
            Id = Guid.NewGuid(),
            Name = "Backup Folder",
            ColorIndex = 2,
            CreatedAt = t0,
            UpdatedAt = t0.AddMinutes(4),
        };
        srcStore.CreateGroup(backupGroup, [sharedInSrc.Id]);

        var backupTodo = new TodoRecord
        {
            Id = Guid.NewGuid(),
            Title = "Follow up",
            Detail = "from backup",
            Category = "General",
            Priority = "normal",
            SourceId = sharedInSrc.Id,
            Created = t0.AddMinutes(5),
        };
        srcStore.SaveTodo(backupTodo);

        const string qrFile = "merge-qr.png";
        File.WriteAllBytes(Path.Combine(srcQrDir, qrFile), png);
        srcStore.SaveQr(new QrRecord(Guid.NewGuid(), "https://pasteplus.akang.store", qrFile, sharedInSrc.Id, t0.AddMinutes(6)));

        var archivePath = _dir.File("merge.ppbackup");
        BackupArchive.Export(srcStore, srcImagesDir, srcQrDir, archivePath, "0.28.0", t0.AddMinutes(7));

        // 目标库：自定义设置 + 同内容不同 UUID 的本地收藏记录 + 本地独有记录
        dstStore.SaveSettings(new AppSettings
        {
            IsMonitoringPaused = true,
            HistoryLimits = ClipboardHistoryLimits.Default with { MaximumRecordCount = 777 },
        });
        var sharedInDst = TextRecord("shared content", t0.AddMinutes(-5)) with
        {
            LastUsedAt = t0.AddMinutes(1),
            FavoritedAt = t0.AddMinutes(-2),
        };
        dstStore.Upsert(sharedInDst, ClipboardHistoryLimits.Default);
        var localOnly = TextRecord("local only", t0.AddMinutes(-1));
        dstStore.Upsert(localOnly, ClipboardHistoryLimits.Default);

        // 通过 HistoryService 执行导入并验证 Changed 事件触发
        var settingsService = new SettingsService(dstStore);
        var historyService = new HistoryService(
            dstStore,
            dstImages,
            settingsService,
            new DummyClipboard(),
            new DummyForegroundApp(),
            new DummyPasteTarget(),
            _clock);
        var changedCount = 0;
        historyService.Changed += (_, _) => changedCount++;

        var merged = historyService.ImportBackup(archivePath, dstQrDir, BackupImportMode.Merge, t0.AddMinutes(20));

        Assert.Equal(1, changedCount);
        Assert.Equal(2, merged.ImportedRecordCount);
        Assert.Equal(1, merged.MergedDuplicateRecordCount);
        Assert.Equal(1, merged.ImportedGroupCount);
        Assert.Equal(1, merged.ImportedTodoCount);
        Assert.Equal(1, merged.ImportedQrCodeCount);
        Assert.Equal(2, merged.CopiedImageFileCount);
        Assert.Equal(1, merged.CopiedQrCodeFileCount);
        Assert.Null(merged.SafetyBackupPath);

        // 本机设置保持不变
        var reloadedSettings = dstStore.LoadSettings();
        Assert.True(reloadedSettings.IsMonitoringPaused);
        Assert.Equal(777, reloadedSettings.HistoryLimits.MaximumRecordCount);

        // 去重记录保留本地 ID、收藏状态与更晚的 LastUsedAt，并进入备份分组
        Assert.Equal(4, dstStore.Usage().RecordCount);
        var mergedShared = dstStore.FindById(sharedInDst.Id);
        Assert.NotNull(mergedShared);
        Assert.Equal(t0.AddMinutes(-2), mergedShared!.FavoritedAt);
        Assert.Equal(t0.AddMinutes(10), mergedShared.LastUsedAt);

        var members = dstStore.FetchGroupMembers(backupGroup.Id);
        Assert.Equal([sharedInDst.Id], members.Select(m => m.Id));

        var todos = dstStore.Todos();
        Assert.Single(todos);
        Assert.Equal(sharedInDst.Id, todos[0].SourceId);

        var qrs = dstStore.QrCodes();
        Assert.Single(qrs);
        Assert.Equal(sharedInDst.Id, qrs[0].SourceId);

        Assert.True(File.Exists(Path.Combine(dstImagesDir, imgInSrc.ImagePath!)));
        Assert.True(File.Exists(Path.Combine(dstImagesDir, ImageFileStore.SnapshotFileName(imgInSrc.ImagePath!))));
        Assert.True(File.Exists(Path.Combine(dstQrDir, qrFile)));

        // 第二次合并导入：幂等
        var second = historyService.ImportBackup(archivePath, dstQrDir, BackupImportMode.Merge, t0.AddMinutes(25));
        Assert.Equal(0, second.ImportedRecordCount);
        Assert.Equal(3, second.MergedDuplicateRecordCount);
        Assert.Equal(0, second.ImportedGroupCount);
        Assert.Equal(0, second.ImportedTodoCount);
        Assert.Equal(0, second.ImportedQrCodeCount);
        Assert.Equal(0, second.CopiedImageFileCount);
        Assert.Equal(0, second.CopiedQrCodeFileCount);
        Assert.Equal(4, dstStore.Usage().RecordCount);
    }

    [Fact]
    public void ReplaceImportCreatesSafetyBackupReplacesDataAndPreservesSettings()
    {
        var (srcStore, _, srcImagesDir, srcQrDir) = OpenStore("replace-src");
        var (dstStore, _, dstImagesDir, dstQrDir) = OpenStore("replace-dst");
        using var _1 = srcStore;
        using var _2 = dstStore;

        var t0 = _clock.GetUtcNow();
        var backupRec = TextRecord("restored content", t0);
        srcStore.Upsert(backupRec, ClipboardHistoryLimits.Default);
        var archivePath = _dir.File("replace.ppbackup");
        BackupArchive.Export(srcStore, srcImagesDir, srcQrDir, archivePath, "0.28.0", t0);

        dstStore.SaveSettings(new AppSettings { KeepHistoryOrderAfterPaste = true });
        var oldRec = TextRecord("old local content", t0);
        dstStore.Upsert(oldRec, ClipboardHistoryLimits.Default);

        var result = BackupArchive.Import(archivePath, dstStore, dstImagesDir, dstQrDir, BackupImportMode.Replace, t0.AddMinutes(5));

        Assert.Equal(1, result.ImportedRecordCount);
        Assert.NotNull(result.SafetyBackupPath);
        Assert.Contains(".pre-restore-", result.SafetyBackupPath!);
        Assert.True(File.Exists(result.SafetyBackupPath!));

        // 安全备份必须包含旧数据且完整可读
        using var safetyStore = HistoryStore.Open(result.SafetyBackupPath!, new ImageFileStore(dstImagesDir), _clock);
        Assert.Equal("old local content", safetyStore.FindById(oldRec.Id)?.Text);

        // 主库已替换，本机设置保留
        Assert.Null(dstStore.FindById(oldRec.Id));
        Assert.Equal("restored content", dstStore.FindById(backupRec.Id)?.Text);
        Assert.True(dstStore.LoadSettings().KeepHistoryOrderAfterPaste);
    }

    [Fact]
    public void LegacyAbsolutePathsAreNormalizedCrossPlatform()
    {
        Assert.Equal("foo.png", BackupArchive.NormalizeAssetFileName("/Users/alice/Images/foo.png"));
        Assert.Equal("bar.png", BackupArchive.NormalizeAssetFileName(@"C:\Users\bob\Images\bar.png"));
        Assert.Null(BackupArchive.NormalizeAssetFileName(".."));
        Assert.Null(BackupArchive.NormalizeAssetFileName("C:"));

        var (srcStore, _, srcImagesDir, srcQrDir) = OpenStore("legacy-src");
        var (dstStore, _, dstImagesDir, dstQrDir) = OpenStore("legacy-dst");
        using var _1 = srcStore;
        using var _2 = dstStore;

        var png = TestData.Png(8, 8, 9);
        const string imgName = "legacy-mac.png";
        const string qrName = "legacy-qr.png";
        File.WriteAllBytes(Path.Combine(srcImagesDir, imgName), png);
        File.WriteAllBytes(Path.Combine(srcQrDir, qrName), png);

        var rec = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png), ClipboardHistoryLimits.Default, _clock.GetUtcNow()) with
        {
            ImagePath = imgName,
        };
        srcStore.Upsert(rec, ClipboardHistoryLimits.Default);
        srcStore.SaveQr(new QrRecord(Guid.NewGuid(), "legacy", qrName, null, _clock.GetUtcNow()));

        // 直接篡改源快照中的 image_path 为历史遗留绝对路径（macOS + Windows 混合）
        var stageDb = _dir.File("legacy-stage.sqlite3");
        srcStore.ExportBackupSnapshot(stageDb);
        using (var conn = new SqliteConnection($"Data Source={stageDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clipboard_records SET image_path = '/Users/alice/Library/Application Support/PastePlus/Images/legacy-mac.png'; " +
                              "UPDATE qr_codes SET image_path = 'C:\\Users\\bob\\QRCodes\\legacy-qr.png';";
            cmd.ExecuteNonQuery();
        }

        var archivePath = _dir.File("legacy.ppbackup");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var mEntry = zip.CreateEntry("manifest.json");
            using (var w = new StreamWriter(mEntry.Open(), new UTF8Encoding(false)))
                w.Write("{\"formatVersion\":1,\"schemaVersion\":2,\"platform\":\"macos\",\"appVersion\":\"0.28.0\",\"createdAt\":\"2026-12-25T12:00:00Z\",\"recordCount\":1,\"favoriteCount\":0,\"groupCount\":0,\"todoCount\":0,\"qrCodeCount\":1,\"imageFileCount\":1,\"qrCodeFileCount\":1}");
            zip.CreateEntryFromFile(stageDb, "database.sqlite3");
            zip.CreateEntryFromFile(Path.Combine(srcImagesDir, imgName), $"images/{imgName}");
            zip.CreateEntryFromFile(Path.Combine(srcQrDir, qrName), $"qrcodes/{qrName}");
        }

        BackupArchive.Import(archivePath, dstStore, dstImagesDir, dstQrDir, BackupImportMode.Merge);

        Assert.Equal(imgName, dstStore.FindById(rec.Id)?.ImagePath);
        Assert.Equal(qrName, dstStore.QrCodes()[0].ImagePath);
    }

    [Fact]
    public void SecurityAndCorruptionGuardsRejectUnsafeOrBrokenArchives()
    {
        var (store, _, imagesDir, qrDir) = OpenStore("sec");
        using var _ = store;

        const string validManifest = "{\"formatVersion\":1,\"schemaVersion\":2,\"platform\":\"windows\",\"appVersion\":\"0.28.0\",\"createdAt\":\"2026-12-25T12:00:00Z\",\"recordCount\":0,\"favoriteCount\":0,\"groupCount\":0,\"todoCount\":0,\"qrCodeCount\":0,\"imageFileCount\":0,\"qrCodeFileCount\":0}";

        // 1. 路径穿越拒绝
        foreach (var badPath in new[] { "../evil.txt", "images/../../evil.png", @"images/a\b.png", "/abs/path.png", "other/file.txt" })
        {
            var path = _dir.File($"bad-{Guid.NewGuid():N}.ppbackup");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                WriteText(zip, "manifest.json", validManifest);
                WriteText(zip, "database.sqlite3", "SQLite format 3\0");
                WriteText(zip, badPath, "x");
            }
            Assert.Throws<BackupArchiveException>(() => BackupArchive.Inspect(path));
        }

        // 2. 符号链接条目拒绝
        var symlinkPath = _dir.File("symlink.ppbackup");
        using (var zip = ZipFile.Open(symlinkPath, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", validManifest);
            WriteText(zip, "database.sqlite3", "SQLite format 3\0");
            var link = zip.CreateEntry("images/link.png");
            link.ExternalAttributes = 0xA1FF << 16; // S_IFLNK | 0777
            using var s = link.Open();
            s.Write("/etc/passwd"u8);
        }
        Assert.Throws<BackupArchiveException>(() => BackupArchive.Inspect(symlinkPath));

        // 3. ZIP 炸弹 / 大小和条目数超限拒绝
        var bombPath = _dir.File("bomb.ppbackup");
        using (var zip = ZipFile.Open(bombPath, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", validManifest);
            var db = zip.CreateEntry("database.sqlite3", CompressionLevel.Optimal);
            using var s = db.Open();
            s.Write(new byte[16_384]);
        }
        Assert.Throws<BackupArchiveException>(() => BackupArchive.Inspect(bombPath, new BackupArchiveLimits(10, 1024, 2048)));
        Assert.Throws<BackupArchiveException>(() => BackupArchive.Inspect(bombPath, new BackupArchiveLimits(1, 1_000_000, 2_000_000)));

        // 4. 不支持的 formatVersion 拒绝
        var badVerPath = _dir.File("badver.ppbackup");
        using (var zip = ZipFile.Open(badVerPath, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", validManifest.Replace("\"formatVersion\":1", "\"formatVersion\":99"));
            WriteText(zip, "database.sqlite3", "SQLite format 3\0");
        }
        Assert.Throws<BackupArchiveException>(() => BackupArchive.Inspect(badVerPath));

        // 5. 损坏的 database.sqlite3 拒绝
        var corruptDbPath = _dir.File("corruptdb.ppbackup");
        using (var zip = ZipFile.Open(corruptDbPath, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", validManifest);
            WriteText(zip, "database.sqlite3", "not-a-valid-sqlite-file");
        }
        Assert.Throws<BackupArchiveException>(() => BackupArchive.Import(corruptDbPath, store, imagesDir, qrDir, BackupImportMode.Merge));

        // 6. 非 ZIP 损坏文件拒绝
        var garbagePath = _dir.File("garbage.ppbackup");
        File.WriteAllText(garbagePath, "broken-zip-content");
        Assert.Throws<BackupArchiveException>(() => BackupArchive.Inspect(garbagePath));
    }

    [Fact]
    public void CrossPlatformMacStyleArchiveImportsCleanlyAndSearchCatalogFindsBackup()
    {
        // 模拟 macOS 端生成的备份（platform: "macos" + `<img.png>.pasteboard` 附件 + 正斜杠条目）
        var (srcStore, _, srcImagesDir, srcQrDir) = OpenStore("mac-sim-src");
        var (dstStore, _, dstImagesDir, dstQrDir) = OpenStore("win-sim-dst");
        using var _1 = srcStore;
        using var _2 = dstStore;

        var png = TestData.Png(10, 10, 5);
        const string macImg = "mac-art.source.png";
        const string macSidecar = "mac-art.source.png.pasteboard";
        File.WriteAllBytes(Path.Combine(srcImagesDir, macImg), png);
        File.WriteAllBytes(Path.Combine(srcImagesDir, macSidecar), "mac-pasteboard"u8.ToArray());

        var rec = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png), ClipboardHistoryLimits.Default, _clock.GetUtcNow()) with
        {
            ImagePath = macImg,
        };
        srcStore.Upsert(rec, ClipboardHistoryLimits.Default);
        var snapshot = _dir.File("mac-snapshot.sqlite3");
        srcStore.ExportBackupSnapshot(snapshot);

        var macArchive = _dir.File("from-macos.ppbackup");
        using (var zip = ZipFile.Open(macArchive, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", "{\"formatVersion\":1,\"schemaVersion\":2,\"platform\":\"macos\",\"appVersion\":\"0.28.0\",\"createdAt\":\"2026-12-25T12:00:00Z\",\"recordCount\":1,\"favoriteCount\":0,\"groupCount\":0,\"todoCount\":0,\"qrCodeCount\":0,\"imageFileCount\":2,\"qrCodeFileCount\":0}");
            zip.CreateEntryFromFile(snapshot, "database.sqlite3");
            zip.CreateEntryFromFile(Path.Combine(srcImagesDir, macImg), $"images/{macImg}");
            zip.CreateEntryFromFile(Path.Combine(srcImagesDir, macSidecar), $"images/{macSidecar}");
        }

        var inspection = BackupArchive.Inspect(macArchive);
        Assert.Equal("macos", inspection.Manifest.Platform);

        var imported = BackupArchive.Import(macArchive, dstStore, dstImagesDir, dstQrDir, BackupImportMode.Merge);
        Assert.Equal(1, imported.ImportedRecordCount);
        Assert.Equal(2, imported.CopiedImageFileCount);
        Assert.True(File.Exists(Path.Combine(dstImagesDir, macImg)));
        Assert.True(File.Exists(Path.Combine(dstImagesDir, macSidecar)));

        // 验证设置搜索目录收录「备份与恢复」
        foreach (var query in new[] { "备份", "恢复", "导出", "导入", "backup", "restore", "export", "import" })
        {
            var hits = SettingsSearchCatalog.Search(query);
            Assert.Contains(hits, e => e.Id == "his.backup" && e.SectionId == "storage" && e.TargetId == "history_backup_restore");
        }
    }

    private static void WriteText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private sealed class DummyClipboard : IClipboard
    {
        public event EventHandler? Changed { add { } remove { } }
        public Task<ClipboardPayload?> ReadAsync(ClipboardHistoryLimits limits) => Task.FromResult<ClipboardPayload?>(null);
        public void WriteText(string text) { }
        public Task WriteImageAsync(byte[] png) => Task.CompletedTask;
        public Task WriteImageSnapshotAsync(byte[] rawSnapshot, byte[] previewPng) => Task.CompletedTask;
        public void WriteFiles(IReadOnlyList<string> paths) { }
    }

    private sealed class DummyForegroundApp : IForegroundApp
    {
        public SourceApp? Current() => null;
    }

    private sealed class DummyPasteTarget : IPasteTarget
    {
        public WindowHandle CaptureForeground() => default;
        public Task<PasteOutcome> PasteIntoAsync(WindowHandle target) => Task.FromResult(PasteOutcome.CopiedOnly);
    }
}
