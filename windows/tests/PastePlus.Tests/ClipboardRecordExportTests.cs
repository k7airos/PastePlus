using PastePlus.Core.Records;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.Tests;

public class ClipboardRecordExportTests
{
    [Fact]
    public void ExportsOriginalTextAndImageWithoutOverwriting()
    {
        using var directory = new TestData.TempDirectory();
        var text = ClipboardRecordFactory.Create(new ClipboardPayload.Text("原始内容\nsecond line"), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);
        var first = ClipboardRecordExport.Save(text, null, directory.Path);
        File.WriteAllText(first, "existing");
        var second = ClipboardRecordExport.Save(text, null, directory.Path);
        Assert.NotEqual(first, second);
        Assert.Equal("existing", File.ReadAllText(first));
        Assert.Equal(text.Text, File.ReadAllText(second));

        var png = TestData.Png(320, 200);
        var source = directory.File("source.png");
        File.WriteAllBytes(source, png);
        var image = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);
        var exported = ClipboardRecordExport.Save(image, source, directory.Path);
        Assert.Equal(png, File.ReadAllBytes(exported));
        Assert.Throws<FileNotFoundException>(() => ClipboardRecordExport.Save(image, directory.File("missing.png"), directory.Path));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public void SavePngWritesAtomicallyWithoutOverwriting()
    {
        using var directory = new TestData.TempDirectory();
        var png = TestData.Png(64, 48);
        var fixedNow = new DateTimeOffset(2026, 12, 3, 10, 20, 30, TimeSpan.Zero);

        var first = ClipboardRecordExport.SavePng(png, directory.Path, fixedNow);
        var second = ClipboardRecordExport.SavePng(png, directory.Path, fixedNow);

        Assert.NotEqual(first, second);
        Assert.EndsWith(".png", first, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("-1.png", second, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(png, File.ReadAllBytes(first));
        Assert.Equal(png, File.ReadAllBytes(second));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public void ExportDirectoryResolvesCreatesAndFallsBackGracefully()
    {
        using var root = new TestData.TempDirectory();
        var fallback = Path.Combine(root.Path, "Downloads");

        // 空路径回落默认下载目录并自动创建
        var fromEmpty = ExportDirectory.Resolve("", fallback);
        Assert.True(FolderLocations.SamePath(fallback, fromEmpty));
        Assert.True(Directory.Exists(fallback));

        // 有效自定义目录不存在时自动创建
        var custom = Path.Combine(root.Path, "Custom", "Exports");
        var resolvedCustom = ExportDirectory.Resolve(custom, fallback);
        Assert.True(FolderLocations.SamePath(custom, resolvedCustom));
        Assert.True(Directory.Exists(custom));

        // 相对路径、含空字符、或被普通文件占用时回落默认目录
        Assert.True(FolderLocations.SamePath(fallback, ExportDirectory.Resolve("relative/exports", fallback)));
        Assert.True(FolderLocations.SamePath(fallback, ExportDirectory.Resolve("bad\0path", fallback)));

        var filePath = Path.Combine(root.Path, "not-a-folder");
        File.WriteAllText(filePath, "occupied");
        Assert.True(FolderLocations.SamePath(fallback, ExportDirectory.Resolve(filePath, fallback)));

        if (!OperatingSystem.IsWindows())
        {
            var readOnlyDir = Path.Combine(root.Path, "ReadOnly");
            Directory.CreateDirectory(readOnlyDir);
            File.SetUnixFileMode(readOnlyDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                Assert.True(FolderLocations.SamePath(fallback, ExportDirectory.Resolve(readOnlyDir, fallback)));
            }
            finally
            {
                File.SetUnixFileMode(readOnlyDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Fact]
    public void ImageExportHelpersAndWhiteBackgroundCompositingMatchSpec()
    {
        Assert.Equal("png", ImageExport.FileExtension(ImageExportFormat.Png));
        Assert.Equal("jpg", ImageExport.FileExtension(ImageExportFormat.Jpeg));
        Assert.Equal("PNG", ImageExport.DisplayName(ImageExportFormat.Png));
        Assert.Equal("JPEG", ImageExport.DisplayName(ImageExportFormat.Jpeg));

        Assert.True(ImageExport.MatchesFormat("a.png", ImageExportFormat.Png));
        Assert.True(ImageExport.MatchesFormat("a.PNG", ImageExportFormat.Png));
        Assert.False(ImageExport.MatchesFormat("a.png", ImageExportFormat.Jpeg));
        Assert.True(ImageExport.MatchesFormat("a.jpg", ImageExportFormat.Jpeg));
        Assert.True(ImageExport.MatchesFormat("a.JPEG", ImageExportFormat.Jpeg));
        Assert.False(ImageExport.MatchesFormat("a.jpg", ImageExportFormat.Png));
        Assert.False(ImageExport.MatchesFormat(null, ImageExportFormat.Png));

        // 预乘 BGRA：全透明 -> 纯白；半透明黑色 (0,0,0,128) -> (127,127,127,255)；不透明保持原样
        byte[] premultiplied =
        [
            0, 0, 0, 0,
            10, 20, 30, 255,
            0, 0, 0, 128,
            0, 0, 128, 128,
        ];
        ImageExport.CompositePremultipliedBgraOverWhite(premultiplied);
        Assert.Equal([255, 255, 255, 255, 10, 20, 30, 255, 127, 127, 127, 255, 127, 127, 255, 255], premultiplied);

        // Straight BGRA：全透明 -> 纯白；半透明纯白 (255,255,255,128) -> 纯白；半透明黑 -> 灰
        byte[] straight =
        [
            0, 0, 0, 0,
            10, 20, 30, 255,
            0, 0, 0, 128,
            255, 255, 255, 128,
        ];
        ImageExport.CompositeStraightBgraOverWhite(straight);
        Assert.Equal([255, 255, 255, 255, 10, 20, 30, 255, 127, 127, 127, 255, 255, 255, 255, 255], straight);
    }

    [Fact]
    public async Task SaveAsyncCopiesMatchingFormatAndTranscodesMismatchWithoutOverwriting()
    {
        using var directory = new TestData.TempDirectory();
        var png = TestData.Png(64, 48);
        var pngSource = directory.File("source.png");
        File.WriteAllBytes(pngSource, png);
        var record = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);

        var transcoderCalls = 0;
        var directPng = await ClipboardRecordExport.SaveAsync(
            record,
            pngSource,
            directory.Path,
            ImageExportFormat.Png,
            _ => { transcoderCalls++; return Task.FromResult(Array.Empty<byte>()); });
        Assert.Equal(0, transcoderCalls);
        Assert.EndsWith(".png", directPng, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(png, File.ReadAllBytes(directPng));

        byte[] fakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        var exportedJpg = await ClipboardRecordExport.SaveAsync(
            record,
            pngSource,
            directory.Path,
            ImageExportFormat.Jpeg,
            path => { transcoderCalls++; Assert.Equal(pngSource, path); return Task.FromResult(fakeJpeg); });
        Assert.Equal(1, transcoderCalls);
        Assert.EndsWith(".jpg", exportedJpg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fakeJpeg, File.ReadAllBytes(exportedJpg));

        var jpgSource = directory.File("already.jpeg");
        File.WriteAllBytes(jpgSource, fakeJpeg);
        var directJpg = await ClipboardRecordExport.SaveAsync(
            record,
            jpgSource,
            directory.Path,
            ImageExportFormat.Jpeg,
            _ => { transcoderCalls++; return Task.FromResult(Array.Empty<byte>()); });
        Assert.Equal(1, transcoderCalls);
        Assert.EndsWith("-1.jpg", directJpg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fakeJpeg, File.ReadAllBytes(directJpg));

        var fixedNow = new DateTimeOffset(2026, 12, 3, 10, 20, 30, TimeSpan.Zero);
        var imageSave1 = ClipboardRecordExport.SaveImage(fakeJpeg, directory.Path, ImageExportFormat.Jpeg, fixedNow);
        var imageSave2 = ClipboardRecordExport.SaveImage(fakeJpeg, directory.Path, ImageExportFormat.Jpeg, fixedNow);
        Assert.EndsWith(".jpg", imageSave1, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("-1.jpg", imageSave2, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }
}
