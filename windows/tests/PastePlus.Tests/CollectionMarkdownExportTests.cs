using System.Text;
using PastePlus.Core.Localization;
using PastePlus.Core.Models;
using PastePlus.Core.Platform;
using PastePlus.Core.Records;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.Tests;

public sealed class CollectionMarkdownExportTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 12, 9, 30, 15, TimeSpan.Zero);

    [Fact]
    public void SanitizeNameHandlesForbiddenCharsWhitespaceReservedNamesAndGraphemes()
    {
        using (WithResolvedLanguage(ResolvedAppLanguage.ZhHans))
        {
            Assert.Equal("收藏夹", CollectionMarkdownExport.SanitizeName(""));
            Assert.Equal("收藏夹", CollectionMarkdownExport.SanitizeName("   ...---   "));
        }
        using (WithResolvedLanguage(ResolvedAppLanguage.En))
        {
            Assert.Equal("Collection", CollectionMarkdownExport.SanitizeName("   "));
        }

        Assert.Equal("A-B-C-D", CollectionMarkdownExport.SanitizeName("  A/B\\C:D*?\"<>|  "));
        Assert.Equal("Line1-Line2", CollectionMarkdownExport.SanitizeName("Line1\r\nLine2\u0007"));
        Assert.Equal("Hello World-Test", CollectionMarkdownExport.SanitizeName("  Hello   World---Test  "));
        Assert.Equal("trimmed", CollectionMarkdownExport.SanitizeName(" . - trimmed - . "));

        // Windows 保留设备名加前缀 _
        Assert.Equal("_CON", CollectionMarkdownExport.SanitizeName("CON"));
        Assert.Equal("_con.txt", CollectionMarkdownExport.SanitizeName("con.txt"));
        Assert.Equal("_LPT9", CollectionMarkdownExport.SanitizeName("LPT9"));
        Assert.Equal("_COM1.md", CollectionMarkdownExport.SanitizeName("COM1.md"));

        // 64 个字素簇限制，不拆断复合 Emoji
        var emojiInput = new string('字', 63) + "👨‍👩‍👧" + "尾";
        var sanitized = CollectionMarkdownExport.SanitizeName(emojiInput);
        Assert.Equal(new string('字', 63) + "👨‍👩‍👧", sanitized);
    }

    [Fact]
    public void ExportsTextLinksFilesWithSafeInlineCodeWithoutBom()
    {
        using var dir = new TestData.TempDirectory();
        var records = new[]
        {
            new ClipboardRecord
            {
                Kind = ClipboardKind.Text,
                Preview = "hello world",
                Text = "\n  hello world  \r\n",
                ContentHash = "h-text",
                CreatedAt = FixedNow,
            },
            ClipboardRecordFactory.Create(new ClipboardPayload.Text("https://example.com/a?x=1"), ClipboardHistoryLimits.Default, FixedNow),
            new ClipboardRecord
            {
                Kind = ClipboardKind.Link,
                Preview = "note",
                Text = "see https://example.com <ref>",
                UrlString = "https://example.com",
                ContentHash = "h-link",
                CreatedAt = FixedNow,
            },
            new ClipboardRecord
            {
                Kind = ClipboardKind.File,
                Preview = "files",
                Text = "/tmp/plain.txt\n/tmp/with`tick.md\n`edge``ticks`",
                ContentHash = "h-file",
                CreatedAt = FixedNow,
            },
        };

        var result = CollectionMarkdownExport.Export("My:Work", records, dir.Path, now: FixedNow);

        Assert.Null(result.ImagesDirectoryPath);
        Assert.Equal(4, result.RecordCount);
        Assert.Equal(0, result.ExportedImageCount);
        Assert.Equal(0, result.MissingImageCount);
        Assert.False(result.UsedFallbackDirectory);
        Assert.EndsWith("My-Work.md", result.MarkdownFilePath);

        var bytes = File.ReadAllBytes(result.MarkdownFilePath);
        // UTF-8 无 BOM
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var markdown = Encoding.UTF8.GetString(bytes);
        var expected = string.Join("\n\n",
        [
            "  hello world  ",
            "<https://example.com/a?x=1>",
            "see https://example.com <ref>",
            "- `/tmp/plain.txt`\n- ``/tmp/with`tick.md``\n- ``` `edge``ticks` ```",
        ]) + "\n";
        Assert.Equal(expected, markdown);
    }

    [Fact]
    public void DeduplicatesImagesConvertsOtherFormatsAndHandlesMissingImages()
    {
        using var dir = new TestData.TempDirectory();
        using var _ = WithResolvedLanguage(ResolvedAppLanguage.ZhHans);

        var pngBytes = TestData.Png(32, 32, seed: 1);
        var jpgBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        var bmpBytes = new byte[] { 0x42, 0x4D, 1, 2, 3, 4 };
        var convertedPng = TestData.Png(16, 16, seed: 9);

        var pngPath = dir.File("shot.png");
        var jpgPath = dir.File("photo.JPG");
        var bmpPath = dir.File("legacy.bmp");
        File.WriteAllBytes(pngPath, pngBytes);
        File.WriteAllBytes(jpgPath, jpgBytes);
        File.WriteAllBytes(bmpPath, bmpBytes);

        var r1 = new ClipboardRecord { Kind = ClipboardKind.Image, Preview = "png", ImagePath = pngPath, ContentHash = "i1", CreatedAt = FixedNow };
        var r2 = new ClipboardRecord { Kind = ClipboardKind.Image, Preview = "png-dup", ImagePath = pngPath, ContentHash = "i1-dup", CreatedAt = FixedNow };
        var r3 = new ClipboardRecord { Kind = ClipboardKind.Image, Preview = "jpg", ImagePath = jpgPath, ContentHash = "i2", CreatedAt = FixedNow };
        var r4 = new ClipboardRecord { Kind = ClipboardKind.Image, Preview = "bmp", ImagePath = bmpPath, ContentHash = "i3", CreatedAt = FixedNow };
        var r5 = new ClipboardRecord { Kind = ClipboardKind.Image, Preview = "missing", ImagePath = dir.File("gone.png"), ContentHash = "i4", CreatedAt = FixedNow };

        var convertCalls = 0;
        var result = CollectionMarkdownExport.Export(
            "Images",
            [r1, r2, r3, r4, r5],
            dir.Path,
            convertToPng: path =>
            {
                convertCalls++;
                Assert.Equal(Path.GetFullPath(bmpPath), path);
                return convertedPng;
            },
            now: FixedNow);

        Assert.Equal(1, convertCalls);
        Assert.Equal(5, result.RecordCount);
        Assert.Equal(3, result.ExportedImageCount);
        Assert.Equal(1, result.MissingImageCount);
        Assert.NotNull(result.ImagesDirectoryPath);
        Assert.True(Directory.Exists(result.ImagesDirectoryPath));

        Assert.Equal(pngBytes, File.ReadAllBytes(Path.Combine(result.ImagesDirectoryPath!, "001.png")));
        Assert.Equal(jpgBytes, File.ReadAllBytes(Path.Combine(result.ImagesDirectoryPath!, "002.jpg")));
        Assert.Equal(convertedPng, File.ReadAllBytes(Path.Combine(result.ImagesDirectoryPath!, "003.png")));

        var md = File.ReadAllText(result.MarkdownFilePath, Encoding.UTF8);
        var expected = string.Join("\n\n",
        [
            "![](images/001.png)",
            "![](images/001.png)",
            "![](images/002.jpg)",
            "![](images/003.png)",
            "> [图片文件已缺失]",
        ]) + "\n";
        Assert.Equal(expected, md);
    }

    [Fact]
    public void HandlesEmptyCollectionsAndNameCollisions()
    {
        using var dir = new TestData.TempDirectory();
        Assert.Throws<EmptyCollectionExportException>(() =>
            CollectionMarkdownExport.Export("Empty", [], dir.Path, now: FixedNow));

        var blank = new ClipboardRecord
        {
            Kind = ClipboardKind.Text,
            Preview = "\n\n",
            Text = "\n\n",
            ContentHash = "blank",
            CreatedAt = FixedNow,
        };
        Assert.Throws<EmptyCollectionExportException>(() =>
            CollectionMarkdownExport.Export("Blank", [blank], dir.Path, now: FixedNow));

        var item = ClipboardRecordFactory.Create(new ClipboardPayload.Text("hello"), ClipboardHistoryLimits.Default, FixedNow);
        var first = CollectionMarkdownExport.Export("Notes", [item], dir.Path, now: FixedNow);
        var second = CollectionMarkdownExport.Export("Notes", [item], dir.Path, now: FixedNow);
        var third = CollectionMarkdownExport.Export("Notes", [item], dir.Path, now: FixedNow);

        var stamp = FixedNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");
        Assert.Equal($"Notes-{stamp}", Path.GetFileName(first.DirectoryPath));
        Assert.Equal($"Notes-{stamp}-1", Path.GetFileName(second.DirectoryPath));
        Assert.Equal($"Notes-{stamp}-2", Path.GetFileName(third.DirectoryPath));
    }

    [Fact]
    public void CancellationThrowsAndCleansUpStagingDirectories()
    {
        using var dir = new TestData.TempDirectory();
        var item = ClipboardRecordFactory.Create(new ClipboardPayload.Text("hello"), ClipboardHistoryLimits.Default, FixedNow);

        using var preCancelled = new CancellationTokenSource();
        preCancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            CollectionMarkdownExport.Export("Cancel", [item], dir.Path, now: FixedNow, cancellationToken: preCancelled.Token));

        var bmpPath = dir.File("source.bmp");
        File.WriteAllBytes(bmpPath, [0x42, 0x4D, 1, 2]);
        var bmpRecord = new ClipboardRecord { Kind = ClipboardKind.Image, Preview = "bmp", ImagePath = bmpPath, ContentHash = "b1", CreatedAt = FixedNow };

        using var midCancelled = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            CollectionMarkdownExport.Export(
                "MidCancel",
                [bmpRecord, item],
                dir.Path,
                convertToPng: _ =>
                {
                    midCancelled.Cancel();
                    return TestData.Png(8, 8);
                },
                now: FixedNow,
                cancellationToken: midCancelled.Token));

        Assert.Empty(Directory.GetDirectories(dir.Path, ".PastePlus-md-*.tmp"));
    }

    [Fact]
    public void ConfiguredDirectoryResolutionTracksFallbackFlag()
    {
        using var root = new TestData.TempDirectory();
        var fallback = Path.Combine(root.Path, "Downloads");
        var custom = Path.Combine(root.Path, "Custom");
        var occupiedFile = Path.Combine(root.Path, "not-a-dir");
        File.WriteAllText(occupiedFile, "x");

        var item = ClipboardRecordFactory.Create(new ClipboardPayload.Text("ok"), ClipboardHistoryLimits.Default, FixedNow);

        var defaultResult = CollectionMarkdownExport.ExportToConfiguredDirectory("A", [item], "", fallback, now: FixedNow);
        Assert.False(defaultResult.UsedFallbackDirectory);
        Assert.True(FolderLocations.SamePath(fallback, Path.GetDirectoryName(defaultResult.DirectoryPath)!));

        var customResult = CollectionMarkdownExport.ExportToConfiguredDirectory("B", [item], custom, fallback, now: FixedNow);
        Assert.False(customResult.UsedFallbackDirectory);
        Assert.True(FolderLocations.SamePath(custom, Path.GetDirectoryName(customResult.DirectoryPath)!));

        var invalidResult = CollectionMarkdownExport.ExportToConfiguredDirectory("C", [item], occupiedFile, fallback, now: FixedNow);
        Assert.True(invalidResult.UsedFallbackDirectory);
        Assert.True(FolderLocations.SamePath(fallback, Path.GetDirectoryName(invalidResult.DirectoryPath)!));

        var relativeResult = CollectionMarkdownExport.ExportToConfiguredDirectory("D", [item], "relative/path", fallback, now: FixedNow);
        Assert.True(relativeResult.UsedFallbackDirectory);
        Assert.True(FolderLocations.SamePath(fallback, Path.GetDirectoryName(relativeResult.DirectoryPath)!));
    }

    [Fact]
    public void SettingsCodecRoundTripsMarkdownExportDirectoryPath()
    {
        var defaults = SettingsCodec.Decode(SettingsCodec.Parse(null));
        Assert.Equal("", defaults.MarkdownExportDirectoryPath);

        var custom = new AppSettings { MarkdownExportDirectoryPath = @"  C:\Users\Test\Exports  " };
        var encoded = SettingsCodec.Encode(custom);
        var json = SettingsCodec.Parse(encoded);
        Assert.Equal(@"C:\Users\Test\Exports", json["markdownExportDirectoryPath"]!.GetValue<string>());

        var decoded = SettingsCodec.Decode(json);
        Assert.Equal(@"C:\Users\Test\Exports", decoded.MarkdownExportDirectoryPath);
    }

    [Fact]
    public async Task ListGroupRecordsForExportReturnsAllMembersWithoutPaginationLimit()
    {
        using var dir = new TestData.TempDirectory();
        var clock = new ManualClock(FixedNow);
        var images = new ImageFileStore(dir.File("Images"));
        using var store = HistoryStore.Open(dir.File("database.sqlite3"), images, clock);
        var settings = new SettingsService(store);
        await using var service = new HistoryService(store, images, settings, new FakeClipboard(), new FakeForeground(), new FakePasteTarget(), clock);

        var ids = new List<Guid>(210);
        for (var i = 0; i < 210; i++)
        {
            var record = ClipboardRecordFactory.Create(new ClipboardPayload.Text($"item-{i:D3}"), ClipboardHistoryLimits.Default, clock.GetUtcNow());
            store.Upsert(record, ClipboardHistoryLimits.Default);
            ids.Add(record.Id);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        var group = service.CreateGroup("Large", 0, ids);

        Assert.Equal(200, service.GroupMembers(group.Id).Count);
        var allForExport = service.ListGroupRecordsForExport(group.Id);
        Assert.Equal(210, allForExport.Count);
        Assert.Equal(ids, allForExport.Select(r => r.Id));
    }

    private sealed class FakeClipboard : IClipboard
    {
        public event EventHandler? Changed { add { } remove { } }
        public Task<ClipboardPayload?> ReadAsync(ClipboardHistoryLimits limits) => Task.FromResult<ClipboardPayload?>(null);
        public void WriteText(string text) { }
        public Task WriteImageAsync(byte[] png) => Task.CompletedTask;
    }

    private sealed class FakePasteTarget : IPasteTarget
    {
        public WindowHandle CaptureForeground() => new(1);
        public Task<PasteOutcome> PasteIntoAsync(WindowHandle target) => Task.FromResult(PasteOutcome.Pasted);
    }

    private sealed class FakeForeground : IForegroundApp
    {
        public SourceApp? Current() => null;
    }
}
