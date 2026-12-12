using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PastePlus.Core.Models;
using PastePlus.Core.Platform;
using PastePlus.Core.Records;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.Tests;

public sealed class ClipboardRawSnapshotTests : IAsyncDisposable
{
    private readonly TestData.TempDirectory _dir = new();
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero));
    private readonly ImageFileStore _images;
    private readonly HistoryStore _store;
    private readonly SettingsService _settings;
    private readonly SpyClipboard _clipboard = new();
    private readonly HistoryService _service;

    public ClipboardRawSnapshotTests()
    {
        _images = new ImageFileStore(_dir.File("Images"));
        _store = HistoryStore.Open(_dir.File("database.sqlite3"), _images, _clock);
        _settings = new SettingsService(_store);
        _service = new HistoryService(_store, _images, _settings, _clipboard, new FakeForeground(), new FakePasteTarget(), _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        _store.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void CodecRoundTripPreservesOrderFlagsAndPreviewDedup()
    {
        var emfData = new byte[] { 1, 0, 0, 0, 42, 99, 7, 8 };
        var aicbData = Encoding.UTF8.GetBytes("%!PS-Adobe-3.0\n%%EOF");
        var dibData = new byte[] { 40, 0, 0, 0, 2, 0, 0, 0 };

        ClipboardRawFormatEntry[] entries =
        [
            new(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng, []),
            new(ClipboardRawFormatPolicy.CfEnhMetaFile, null, ClipboardRawFormatFlags.IsEnhMetaFile, emfData),
            new(0, "AICB", ClipboardRawFormatFlags.None, aicbData),
            new(ClipboardRawFormatPolicy.CfDib, null, ClipboardRawFormatFlags.None, dibData),
        ];

        var encoded = ClipboardRawSnapshot.Encode(entries, maximumBytes: 4096);
        Assert.Equal("PPCS"u8.ToArray(), encoded[..4]);

        var decoded = ClipboardRawSnapshot.Decode(encoded, maximumBytes: 4096);
        Assert.Equal(4, decoded.Entries.Count);

        Assert.Equal("PNG", decoded.Entries[0].CustomFormatName);
        Assert.Equal(ClipboardRawFormatFlags.UsesPreviewPng, decoded.Entries[0].Flags);
        Assert.Empty(decoded.Entries[0].Data);

        Assert.Equal(ClipboardRawFormatPolicy.CfEnhMetaFile, decoded.Entries[1].StandardFormatId);
        Assert.Null(decoded.Entries[1].CustomFormatName);
        Assert.Equal(ClipboardRawFormatFlags.IsEnhMetaFile, decoded.Entries[1].Flags);
        Assert.Equal(emfData, decoded.Entries[1].Data);

        Assert.Equal("AICB", decoded.Entries[2].CustomFormatName);
        Assert.Equal(aicbData, decoded.Entries[2].Data);

        Assert.Equal(ClipboardRawFormatPolicy.CfDib, decoded.Entries[3].StandardFormatId);
        Assert.Equal(dibData, decoded.Entries[3].Data);
    }

    [Fact]
    public void CodecPreviewDedupDoesNotCountPreviewPayloadAgainstBudget()
    {
        var nativePayload = new byte[128];
        Random.Shared.NextBytes(nativePayload);
        ClipboardRawFormatEntry[] entries =
        [
            new(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng, []),
            new(0, "Figma", ClipboardRawFormatFlags.None, nativePayload),
        ];

        var encoded = ClipboardRawSnapshot.Encode(entries, maximumBytes: 512);
        Assert.True(encoded.Length < 256);
    }

    [Fact]
    public void CodecRejectsOversizedEncodeAndDecode()
    {
        ClipboardRawFormatEntry[] entries =
        [
            new(0, "AICB", ClipboardRawFormatFlags.None, new byte[200]),
        ];

        Assert.Throws<ClipboardRejectedException>(() => ClipboardRawSnapshot.Encode(entries, maximumBytes: 150));

        var valid = ClipboardRawSnapshot.Encode(entries, maximumBytes: 1024);
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(valid, maximumBytes: valid.Length - 1));
    }

    [Fact]
    public void CodecRejectsCorruptStreams()
    {
        var valid = ClipboardRawSnapshot.Encode(
        [
            new ClipboardRawFormatEntry(0, "AICB", ClipboardRawFormatFlags.None, [1, 2, 3, 4]),
        ], maximumBytes: 1024);

        // 截断头部
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(valid[..8]));

        // 魔数损坏
        var badMagic = valid.ToArray();
        badMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(badMagic));

        // 未知版本
        var badVersion = valid.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(badVersion.AsSpan(4, 4), 2);
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(badVersion));

        // 畸形数量（超过剩余字节）
        var badCount = valid.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(badCount.AsSpan(8, 4), 50);
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(badCount));

        // 未知标志位
        var badFlags = valid.ToArray();
        badFlags[16] = 0x80;
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(badFlags));

        // 尾部多余字节
        var trailing = new byte[valid.Length + 1];
        valid.CopyTo(trailing, 0);
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(trailing));

        // 无效 UTF-8 格式名
        var badUtf8 = valid.ToArray();
        badUtf8[21] = 0xFF;
        Assert.Throws<InvalidDataException>(() => ClipboardRawSnapshot.Decode(badUtf8));

        // UsesPreviewPng 不能带非空数据或 IsEnhMetaFile
        Assert.Throws<ArgumentException>(() => ClipboardRawSnapshot.Encode(
            [new ClipboardRawFormatEntry(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng, [1])], 1024));
        Assert.Throws<ArgumentException>(() => ClipboardRawSnapshot.Encode(
            [new ClipboardRawFormatEntry(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng | ClipboardRawFormatFlags.IsEnhMetaFile, [])], 1024));
    }

    [Theory]
    [InlineData(ClipboardRawFormatPolicy.CfBitmap, null)]
    [InlineData(ClipboardRawFormatPolicy.CfMetaFilePict, null)]
    [InlineData(ClipboardRawFormatPolicy.CfPalette, null)]
    [InlineData(0x0080u, null)] // CF_OWNERDISPLAY
    [InlineData(0x0082u, null)] // CF_DSPBITMAP
    [InlineData(0x0201u, null)] // CF_PRIVATEFIRST+1
    [InlineData(0x0305u, null)] // CF_GDIOBJFIRST+5
    [InlineData(0xC001u, "ExcludeClipboardContentFromMonitorProcessing")]
    [InlineData(0xC002u, "CanIncludeInClipboardHistory")]
    [InlineData(0xC003u, "Clipboard Viewer Ignore")]
    [InlineData(0xC004u, "CanUploadClipboardContentToCloud")]
    [InlineData(0xC005u, "DataObject")]
    [InlineData(0xC006u, "Ole Private Data")]
    [InlineData(0xC007u, "Object Descriptor")]
    [InlineData(0xC008u, "Link Source")]
    [InlineData(0xC009u, "Link Source Descriptor")]
    [InlineData(0xC00Au, "Preferred DropEffect")]
    [InlineData(0xC00Bu, "Performed DropEffect")]
    [InlineData(0xC00Cu, "InShellDragLoop")]
    [InlineData(0xC00Du, "DragImageBits")]
    [InlineData(0xC00Eu, "DragContext")]
    [InlineData(0xC00Fu, "FileContents")]
    [InlineData(0xC010u, "FileGroupDescriptor")]
    [InlineData(0xC011u, "FileGroupDescriptorW")]
    public void PolicyMarksEphemeralFormats(uint formatId, string? name)
    {
        Assert.True(ClipboardRawFormatPolicy.IsEphemeral(formatId, name));
        Assert.False(ClipboardRawFormatPolicy.IsCommodity(formatId, name));
        Assert.False(ClipboardRawFormatPolicy.IsNativeEditable(formatId, name));
    }

    [Theory]
    [InlineData(ClipboardRawFormatPolicy.CfText, null)]
    [InlineData(ClipboardRawFormatPolicy.CfOemText, null)]
    [InlineData(ClipboardRawFormatPolicy.CfDib, null)]
    [InlineData(ClipboardRawFormatPolicy.CfUnicodeText, null)]
    [InlineData(ClipboardRawFormatPolicy.CfHDrop, null)]
    [InlineData(ClipboardRawFormatPolicy.CfLocale, null)]
    [InlineData(ClipboardRawFormatPolicy.CfDibV5, null)]
    [InlineData(0xC001u, "PNG")]
    [InlineData(0xC002u, "JFIF")]
    [InlineData(0xC003u, "GIF")]
    [InlineData(0xC004u, "HTML Format")]
    [InlineData(0xC005u, "UniformResourceLocator")]
    [InlineData(0xC006u, "UniformResourceLocatorW")]
    [InlineData(0xC007u, "Chromium Web Custom MIME Data Format")]
    [InlineData(0xC008u, "text/html")]
    [InlineData(0xC009u, "text/plain")]
    public void PolicyMarksCommodityFormats(uint formatId, string? name)
    {
        Assert.False(ClipboardRawFormatPolicy.IsEphemeral(formatId, name));
        Assert.True(ClipboardRawFormatPolicy.IsCommodity(formatId, name));
        Assert.False(ClipboardRawFormatPolicy.IsNativeEditable(formatId, name));
    }

    [Theory]
    [InlineData(ClipboardRawFormatPolicy.CfEnhMetaFile, null)]
    [InlineData(0xC001u, "AICB")]
    [InlineData(0xC002u, "PDF")]
    [InlineData(0xC003u, "SVG")]
    [InlineData(0xC004u, "image/svg+xml")]
    [InlineData(0xC005u, "Adobe Illustrator 28")]
    [InlineData(0xC006u, "Art::GVML ClipFormat")]
    [InlineData(0xC007u, "Affinity Designer")]
    [InlineData(0xC008u, "CorelDRAW")]
    [InlineData(0xC009u, "Figma")]
    public void PolicyMarksNativeEditableFormats(uint formatId, string? name)
    {
        Assert.False(ClipboardRawFormatPolicy.IsEphemeral(formatId, name));
        Assert.False(ClipboardRawFormatPolicy.IsCommodity(formatId, name));
        Assert.True(ClipboardRawFormatPolicy.IsNativeEditable(formatId, name));
    }

    [Fact]
    public void NeedsRawSnapshotMatchesDesignAppsAndDoesNotHijackRichTextOrExcel()
    {
        // Illustrator 复制：带 AICB / PDF + PNG + DIB + Object Descriptor
        Assert.True(ClipboardRawFormatPolicy.NeedsRawSnapshot(
        [
            new(0xC001, "PNG"),
            new(ClipboardRawFormatPolicy.CfDib, null),
            new(0xC002, "AICB"),
            new(0xC003, "PDF"),
            new(0xC004, "Object Descriptor"),
        ], hasNonEmptyPlainText: false));

        // Figma 复制：即使同时带有非空纯文本（如 SVG 源码）和 PNG，只要有矢量/设计注册格式仍触发快照
        Assert.True(ClipboardRawFormatPolicy.NeedsRawSnapshot(
        [
            new(ClipboardRawFormatPolicy.CfUnicodeText, null),
            new(0xC001, "PNG"),
            new(0xC002, "image/svg+xml"),
            new(0xC003, "Figma"),
        ], hasNonEmptyPlainText: true));

        // 纯 EMF 矢量复制（无文本）
        Assert.True(ClipboardRawFormatPolicy.NeedsRawSnapshot(
        [
            new(ClipboardRawFormatPolicy.CfEnhMetaFile, null),
        ], hasNonEmptyPlainText: false));

        // 普通截图 / 浏览器复制图片：仅含通用格式
        Assert.False(ClipboardRawFormatPolicy.NeedsRawSnapshot(
        [
            new(0xC001, "PNG"),
            new(ClipboardRawFormatPolicy.CfDib, null),
            new(0xC002, "HTML Format"),
            new(0xC003, "Chromium Web Custom MIME Data Format"),
            new(0xC004, "UniformResourceLocatorW"),
        ], hasNonEmptyPlainText: false));

        // Word 富文本复制：纯文本 + RTF + HTML + EMF + DIB -> 保持文本，不劫持
        Assert.False(ClipboardRawFormatPolicy.NeedsRawSnapshot(
        [
            new(ClipboardRawFormatPolicy.CfUnicodeText, null),
            new(ClipboardRawFormatPolicy.CfDib, null),
            new(ClipboardRawFormatPolicy.CfEnhMetaFile, null),
            new(0xC001, "Rich Text Format"),
            new(0xC002, "HTML Format"),
        ], hasNonEmptyPlainText: true));

        // Excel 表格复制：纯文本 + RTF + Csv + Biff12 + XML Spreadsheet + HTML + EMF + DIB -> 保持文本，不劫持
        Assert.False(ClipboardRawFormatPolicy.NeedsRawSnapshot(
        [
            new(ClipboardRawFormatPolicy.CfUnicodeText, null),
            new(ClipboardRawFormatPolicy.CfDib, null),
            new(ClipboardRawFormatPolicy.CfEnhMetaFile, null),
            new(0xC001, "Rich Text Format"),
            new(0xC002, "Csv"),
            new(0xC003, "Biff12"),
            new(0xC004, "XML Spreadsheet"),
            new(0xC005, "HTML Format"),
            new(0xC006, "Object Descriptor"),
        ], hasNonEmptyPlainText: true));
    }

    [Fact]
    public void RecordFactoryUsesSourceNamingAndCombinedHashAndEnforcesBudget()
    {
        var png = TestData.Png(100, 80);
        var snapshot = ClipboardRawSnapshot.Encode(
        [
            new ClipboardRawFormatEntry(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng, []),
            new ClipboardRawFormatEntry(0, "AICB", ClipboardRawFormatFlags.None, [1, 2, 3, 4, 5]),
        ], maximumBytes: 4096);

        var record = ClipboardRecordFactory.Create(
            new ClipboardPayload.Image(png, snapshot),
            ClipboardHistoryLimits.Default,
            _clock.Now);

        Assert.EndsWith(".source.png", record.ImagePath);
        Assert.Equal(record.ImagePath, record.ContentHash);
        Assert.True(ImageFileStore.IsSourceImage(record.ImagePath));

        var expectedHash = ContentHasher.Hash(ClipboardKind.Image, [snapshot, png]) + ".source.png";
        Assert.Equal(expectedHash, record.ContentHash);

        // 与无快照图片哈希不同
        var plainRecord = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png), ClipboardHistoryLimits.Default, _clock.Now);
        Assert.NotEqual(plainRecord.ContentHash, record.ContentHash);

        // 总大小超过 MaximumImageBytes 时拒绝
        var tightLimits = ClipboardHistoryLimits.Default with { MaximumImageBytes = png.Length + snapshot.Length - 1 };
        Assert.Throws<ClipboardRejectedException>(() =>
            ClipboardRecordFactory.Create(new ClipboardPayload.Image(png, snapshot), tightLimits, _clock.Now));
    }

    [Fact]
    public void ImageFileStoreManagesSidecarWriteReadSizeAndDelete()
    {
        var imageName = "abcdef0123456789.source.png";
        var png = TestData.Png(20, 20);
        var snapshot = new byte[] { 10, 20, 30, 40, 50 };

        Assert.True(ImageFileStore.IsSourceImage(imageName));
        Assert.False(ImageFileStore.IsSourceImage("abcdef0123456789.png"));
        Assert.False(ImageFileStore.IsSourceImage(".source.png"));
        Assert.Equal("abcdef0123456789.source.pasteboard", ImageFileStore.SnapshotFileName(imageName));

        Assert.True(_images.Write(imageName, png));
        Assert.True(_images.WriteSnapshot(imageName, snapshot));
        Assert.False(_images.WriteSnapshot(imageName, snapshot));

        Assert.Equal(snapshot, _images.ReadSnapshot(imageName));
        Assert.Equal(png.Length + snapshot.Length, _images.SizeOf(imageName));

        // 即使主图已删，Delete 仍能清掉 sidecar
        File.Delete(_images.Resolve(imageName)!);
        Assert.Equal(snapshot.Length, _images.SizeOf(imageName));
        _images.Delete(imageName);
        Assert.Null(_images.ReadSnapshot(imageName));
        Assert.False(File.Exists(_images.Resolve(ImageFileStore.SnapshotFileName(imageName))!));
        Assert.Equal(0, _images.SizeOf(imageName));
    }

    [Fact]
    public async Task HistoryServiceIngestsCopiesRestoresAndCleansUpSourceSnapshot()
    {
        var png = TestData.Png(64, 64, seed: 7);
        var snapshot = ClipboardRawSnapshot.Encode(
        [
            new ClipboardRawFormatEntry(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng, []),
            new ClipboardRawFormatEntry(0, "AICB", ClipboardRawFormatFlags.None, [9, 8, 7, 6]),
        ], maximumBytes: 4096);

        _clipboard.Next = new ClipboardPayload.Image(png, snapshot);
        await _service.IngestCurrentAsync(new SourceApp("Illustrator", "Illustrator.exe"));

        var record = Assert.Single(_service.Query(new HistoryQuery()).Records);
        Assert.EndsWith(".source.png", record.ImagePath);

        var sidecarPath = _images.Resolve(ImageFileStore.SnapshotFileName(record.ImagePath!))!;
        Assert.True(File.Exists(sidecarPath));
        Assert.Equal(png.Length + snapshot.Length, _service.Usage().ImageBytes);

        // 复制时优先恢复原始剪贴板快照
        await _service.CopyAsync(record);
        Assert.Equal(snapshot, _clipboard.LastWrittenSnapshot);
        Assert.Equal(png, _clipboard.LastWrittenSnapshotPreview);
        Assert.Null(_clipboard.LastWrittenImage);

        // 删除记录时同时清理 .source.png 与 .source.pasteboard
        _service.Delete(record);
        Assert.False(File.Exists(_images.Resolve(record.ImagePath!)!));
        Assert.False(File.Exists(sidecarPath));
    }

    [Fact]
    public async Task HistoryServiceCopyFallsBackToPreviewWhenSidecarMissingOrRestoreFails()
    {
        var png = TestData.Png(48, 48, seed: 3);
        var snapshot = ClipboardRawSnapshot.Encode(
        [
            new ClipboardRawFormatEntry(0, "PNG", ClipboardRawFormatFlags.UsesPreviewPng, []),
            new ClipboardRawFormatEntry(0, "Figma", ClipboardRawFormatFlags.None, [1, 2, 3]),
        ], maximumBytes: 4096);

        _clipboard.Next = new ClipboardPayload.Image(png, snapshot);
        await _service.IngestCurrentAsync(new SourceApp("Figma", "Figma.exe"));
        var record = Assert.Single(_service.Query(new HistoryQuery()).Records);

        // 情况一：WriteImageSnapshotAsync 抛出异常 -> 回退到 WriteImageAsync(previewPng)
        _clipboard.WriteSnapshotError = new InvalidDataException("corrupt snapshot");
        await _service.CopyAsync(record);
        Assert.Equal(png, _clipboard.LastWrittenImage);

        // 情况二：sidecar 文件缺失 -> 直接走 WriteImageAsync(previewPng)
        _clipboard.ResetWrites();
        _clipboard.WriteSnapshotError = null;
        File.Delete(_images.Resolve(ImageFileStore.SnapshotFileName(record.ImagePath!))!);

        await _service.CopyAsync(record);
        Assert.Null(_clipboard.LastWrittenSnapshot);
        Assert.Equal(png, _clipboard.LastWrittenImage);
    }

    [Fact]
    public async Task BudgetCleanupRemovesExpiredSourceSnapshotAndSidecar()
    {
        var png = TestData.Png(32, 32, seed: 11);
        var snapshot = ClipboardRawSnapshot.Encode(
        [
            new ClipboardRawFormatEntry(0, "AICB", ClipboardRawFormatFlags.None, [4, 5, 6, 7]),
        ], maximumBytes: 4096);

        _clipboard.Next = new ClipboardPayload.Image(png, snapshot);
        await _service.IngestCurrentAsync(null);
        var first = Assert.Single(_service.Query(new HistoryQuery()).Records);
        var pngPath = _images.Resolve(first.ImagePath!)!;
        var sidecarPath = _images.Resolve(ImageFileStore.SnapshotFileName(first.ImagePath!))!;
        Assert.True(File.Exists(pngPath));
        Assert.True(File.Exists(sidecarPath));

        _clock.Advance(TimeSpan.FromMinutes(1));
        _clipboard.Next = new ClipboardPayload.Text("newer item");
        await _service.IngestCurrentAsync(null);

        _settings.Update(s => s with { HistoryLimits = s.HistoryLimits with { MaximumRecordCount = 1 } });

        Assert.Single(_service.Query(new HistoryQuery()).Records);
        Assert.False(File.Exists(pngPath));
        Assert.False(File.Exists(sidecarPath));
    }

    private sealed class SpyClipboard : IClipboard
    {
        public ClipboardPayload? Next { get; set; }
        public byte[]? LastWrittenImage { get; private set; }
        public byte[]? LastWrittenSnapshot { get; private set; }
        public byte[]? LastWrittenSnapshotPreview { get; private set; }
        public Exception? WriteSnapshotError { get; set; }

        public event EventHandler? Changed { add { } remove { } }

        public void ResetWrites()
        {
            LastWrittenImage = null;
            LastWrittenSnapshot = null;
            LastWrittenSnapshotPreview = null;
        }

        public Task<ClipboardPayload?> ReadAsync(ClipboardHistoryLimits limits) => Task.FromResult(Next);

        public void WriteText(string text) { }

        public Task WriteImageAsync(byte[] png)
        {
            LastWrittenImage = png;
            return Task.CompletedTask;
        }

        public Task WriteImageSnapshotAsync(byte[] snapshot, byte[] previewPng)
        {
            if (WriteSnapshotError is not null) return Task.FromException(WriteSnapshotError);
            LastWrittenSnapshot = snapshot;
            LastWrittenSnapshotPreview = previewPng;
            return Task.CompletedTask;
        }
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
