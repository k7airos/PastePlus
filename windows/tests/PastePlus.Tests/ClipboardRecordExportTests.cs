using PastePlus.Core.Models;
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

    [Fact]
    public void SingleImageFileDetectionAndSaveAsExtensionHandleAllRecordKinds()
    {
        using var directory = new TestData.TempDirectory();
        var pngPath = directory.File("photo.png");
        var jpgPath = directory.File("photo.jpg");
        var txtPath = directory.File("note.txt");
        var pdfPath = directory.File("report.PDF");
        var noExtPath = directory.File("README");
        var folderNamedPng = Path.Combine(directory.Path, "folder.png");
        File.WriteAllBytes(pngPath, TestData.Png(32, 32));
        File.WriteAllBytes(jpgPath, [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllText(txtPath, "hello");
        File.WriteAllText(pdfPath, "%PDF-1.4");
        File.WriteAllText(noExtPath, "readme");
        Directory.CreateDirectory(folderNamedPng);

        var singlePngFile = MakeFileRecord($"  {pngPath}\r\n");
        var singleTxtFile = MakeFileRecord(txtPath);
        var singlePdfFile = MakeFileRecord(pdfPath);
        var singleNoExtFile = MakeFileRecord(noExtPath);
        var multiFile = MakeFileRecord($"{pngPath}\n{jpgPath}");
        var missingFile = MakeFileRecord(directory.File("missing.png"));
        var dirNamedPng = MakeFileRecord(folderNamedPng);
        var imageRecord = ClipboardRecordFactory.Create(new ClipboardPayload.Image(TestData.Png(16, 16)), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);
        var textRecord = ClipboardRecordFactory.Create(new ClipboardPayload.Text("hello"), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);
        var linkRecord = ClipboardRecordFactory.Create(new ClipboardPayload.Text("https://example.com"), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);

        Assert.Equal(pngPath, ClipboardRecordExport.SingleImageFilePath(singlePngFile));
        Assert.Null(ClipboardRecordExport.SingleImageFilePath(singleTxtFile));
        Assert.Null(ClipboardRecordExport.SingleImageFilePath(multiFile));
        Assert.Null(ClipboardRecordExport.SingleImageFilePath(missingFile));
        Assert.Null(ClipboardRecordExport.SingleImageFilePath(dirNamedPng));
        Assert.Null(ClipboardRecordExport.SingleImageFilePath(imageRecord));

        Assert.True(ClipboardRecordExport.IsImageExportable(imageRecord));
        Assert.True(ClipboardRecordExport.IsImageExportable(singlePngFile));
        Assert.False(ClipboardRecordExport.IsImageExportable(singleTxtFile));
        Assert.False(ClipboardRecordExport.IsImageExportable(multiFile));
        Assert.False(ClipboardRecordExport.IsImageExportable(missingFile));
        Assert.False(ClipboardRecordExport.IsImageExportable(dirNamedPng));
        Assert.False(ClipboardRecordExport.IsImageExportable(textRecord));
        Assert.False(ClipboardRecordExport.IsImageExportable(linkRecord));

        Assert.Equal("png", ClipboardRecordExport.SuggestedSaveAsExtension(imageRecord, ImageExportFormat.Png));
        Assert.Equal("jpg", ClipboardRecordExport.SuggestedSaveAsExtension(imageRecord, ImageExportFormat.Jpeg));
        Assert.Equal("png", ClipboardRecordExport.SuggestedSaveAsExtension(singlePngFile, ImageExportFormat.Png));
        Assert.Equal("jpg", ClipboardRecordExport.SuggestedSaveAsExtension(singlePngFile, ImageExportFormat.Jpeg));
        Assert.Equal("pdf", ClipboardRecordExport.SuggestedSaveAsExtension(singlePdfFile, ImageExportFormat.Jpeg));
        Assert.Equal("txt", ClipboardRecordExport.SuggestedSaveAsExtension(singleNoExtFile, ImageExportFormat.Png));
        Assert.Equal("txt", ClipboardRecordExport.SuggestedSaveAsExtension(multiFile, ImageExportFormat.Png));
        Assert.Equal("txt", ClipboardRecordExport.SuggestedSaveAsExtension(textRecord, ImageExportFormat.Jpeg));
    }

    [Fact]
    public async Task SaveAsyncTranscodesSingleImageFileAndCopiesMultiOrNonImageFilesAsIs()
    {
        using var root = new TestData.TempDirectory();
        var output = Path.Combine(root.Path, "downloads");
        var png = TestData.Png(48, 32);
        byte[] fakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        var pngSource = root.File("clip.png");
        var webpSource = root.File("clip.webp");
        var txtSource = root.File("note.txt");
        File.WriteAllBytes(pngSource, png);
        File.WriteAllBytes(webpSource, [0x52, 0x49, 0x46, 0x46]);
        File.WriteAllText(txtSource, "raw note content");

        var singlePngRecord = MakeFileRecord(pngSource);
        var singleWebpRecord = MakeFileRecord(webpSource);
        var singleTxtRecord = MakeFileRecord(txtSource);
        var multiImageRecord = MakeFileRecord($"{pngSource}\n{webpSource}");
        var missingImageRecord = MakeFileRecord(root.File("gone.png"));

        var transcoderCalls = 0;
        var savedPng = await ClipboardRecordExport.SaveAsync(
            singlePngRecord,
            imagePath: null,
            output,
            ImageExportFormat.Png,
            _ => { transcoderCalls++; return Task.FromResult(Array.Empty<byte>()); });
        Assert.Equal(0, transcoderCalls);
        Assert.EndsWith(".png", savedPng, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(png, File.ReadAllBytes(savedPng));

        var savedJpg = await ClipboardRecordExport.SaveAsync(
            singlePngRecord,
            imagePath: null,
            output,
            ImageExportFormat.Jpeg,
            path => { transcoderCalls++; Assert.Equal(pngSource, path); return Task.FromResult(fakeJpeg); });
        Assert.Equal(1, transcoderCalls);
        Assert.EndsWith(".jpg", savedJpg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fakeJpeg, File.ReadAllBytes(savedJpg));

        var savedWebpAsPng = await ClipboardRecordExport.SaveAsync(
            singleWebpRecord,
            imagePath: null,
            output,
            ImageExportFormat.Png,
            path => { transcoderCalls++; Assert.Equal(webpSource, path); return Task.FromResult(png); });
        Assert.Equal(2, transcoderCalls);
        Assert.EndsWith(".png", savedWebpAsPng, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(png, File.ReadAllBytes(savedWebpAsPng));

        // 非图片文件与多文件保持原样复制进文件夹，不触发图片转码
        var savedTxtDir = await ClipboardRecordExport.SaveAsync(
            singleTxtRecord,
            imagePath: null,
            output,
            ImageExportFormat.Jpeg,
            _ => { transcoderCalls++; return Task.FromResult(Array.Empty<byte>()); });
        Assert.Equal(2, transcoderCalls);
        Assert.True(Directory.Exists(savedTxtDir));
        Assert.Equal("raw note content", File.ReadAllText(Path.Combine(savedTxtDir, "note.txt")));

        var savedMultiDir = await ClipboardRecordExport.SaveAsync(
            multiImageRecord,
            imagePath: null,
            output,
            ImageExportFormat.Jpeg,
            _ => { transcoderCalls++; return Task.FromResult(Array.Empty<byte>()); });
        Assert.Equal(2, transcoderCalls);
        Assert.True(Directory.Exists(savedMultiDir));
        Assert.Equal(png, File.ReadAllBytes(Path.Combine(savedMultiDir, "clip.png")));
        Assert.True(File.Exists(Path.Combine(savedMultiDir, "clip.webp")));

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            ClipboardRecordExport.SaveAsync(missingImageRecord, null, output, ImageExportFormat.Png));
        Assert.Empty(Directory.GetFiles(output, "*.tmp"));
    }

    [Fact]
    public async Task ExportToAsyncWritesExplicitPathCreatesParentAndOverwritesAtomically()
    {
        using var root = new TestData.TempDirectory();
        var png = TestData.Png(64, 48);
        byte[] fakeJpeg = [0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x12];
        var pngSource = root.File("source.png");
        var txtSource = root.File("memo.txt");
        File.WriteAllBytes(pngSource, png);
        File.WriteAllText(txtSource, "original file body");

        var imageRecord = ClipboardRecordFactory.Create(new ClipboardPayload.Image(png), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);
        var singleImageFileRecord = MakeFileRecord(pngSource);
        var singleTxtFileRecord = MakeFileRecord(txtSource);
        var multiFileRecord = MakeFileRecord($"{pngSource}\n{txtSource}");
        var textRecord = ClipboardRecordFactory.Create(new ClipboardPayload.Text("save-as-body"), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);

        // 1. 导出图片记录到嵌套子目录（格式匹配直接复制）
        var nestedPng = Path.Combine(root.Path, "custom", "nested", "save-as.png");
        var transcoderCalls = 0;
        await ClipboardRecordExport.ExportToAsync(
            imageRecord,
            pngSource,
            nestedPng,
            ImageExportFormat.Png,
            _ => { transcoderCalls++; return Task.FromResult(Array.Empty<byte>()); });
        Assert.Equal(0, transcoderCalls);
        Assert.Equal(png, File.ReadAllBytes(nestedPng));

        // 2. 覆盖已有目标文件 + 单图文件记录按目标格式转码
        var overwriteTarget = root.File("existing.jpg");
        File.WriteAllText(overwriteTarget, "stale-content");
        await ClipboardRecordExport.ExportToAsync(
            singleImageFileRecord,
            imagePath: null,
            overwriteTarget,
            ImageExportFormat.Jpeg,
            path => { transcoderCalls++; Assert.Equal(pngSource, path); return Task.FromResult(fakeJpeg); });
        Assert.Equal(1, transcoderCalls);
        Assert.Equal(fakeJpeg, File.ReadAllBytes(overwriteTarget));

        // 3. 覆盖源文件自身时走临时文件，不损坏原数据
        await ClipboardRecordExport.ExportToAsync(imageRecord, pngSource, pngSource, ImageExportFormat.Png);
        Assert.Equal(png, File.ReadAllBytes(pngSource));

        // 4. 单非图片文件另存为原样复制文件内容
        var copiedTxt = Path.Combine(root.Path, "exports", "memo-copy.txt");
        await ClipboardRecordExport.ExportToAsync(singleTxtFileRecord, null, copiedTxt, ImageExportFormat.Jpeg);
        Assert.Equal("original file body", File.ReadAllText(copiedTxt));

        // 5. 多文件记录与纯文本记录另存为 UTF-8（无 BOM）
        var multiTxt = Path.Combine(root.Path, "exports", "list.txt");
        await ClipboardRecordExport.ExportToAsync(multiFileRecord, null, multiTxt, ImageExportFormat.Png);
        Assert.Equal($"{pngSource}\n{txtSource}", File.ReadAllText(multiTxt));

        var customText = Path.Combine(root.Path, "exports", "note.txt");
        await ClipboardRecordExport.ExportToAsync(textRecord, null, customText, ImageExportFormat.Png);
        var textBytes = File.ReadAllBytes(customText);
        Assert.False(textBytes.Length >= 3 && textBytes[0] == 0xEF && textBytes[1] == 0xBB && textBytes[2] == 0xBF);
        Assert.Equal("save-as-body", System.Text.Encoding.UTF8.GetString(textBytes));

        // 6. 缺失图片源抛异常且不遗留临时文件
        var missingDest = Path.Combine(root.Path, "exports", "missing.png");
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            ClipboardRecordExport.ExportToAsync(imageRecord, root.File("nope.png"), missingDest, ImageExportFormat.Png));
        Assert.False(File.Exists(missingDest));
        Assert.Empty(Directory.GetFiles(Path.Combine(root.Path, "exports"), "*.tmp"));
    }

    [Fact]
    public void BuildExplorerRevealArgumentsSafelyQuotesAndHandlesFallbacks()
    {
        using var root = new TestData.TempDirectory();
        var spacedDir = Path.Combine(root.Path, "my exports, (1)");
        Directory.CreateDirectory(spacedDir);
        var file = Path.Combine(spacedDir, "clip & copy.png");
        File.WriteAllBytes(file, TestData.Png(8, 8));

        Assert.Equal($"/select,\"{file}\"", ClipboardRecordExport.BuildExplorerRevealArguments(file));
        // 目录尾随斜杠会被裁掉，避免 \" 转义闭合引号
        Assert.Equal($"/select,\"{spacedDir}\"", ClipboardRecordExport.BuildExplorerRevealArguments(spacedDir + Path.DirectorySeparatorChar));

        // 目标文件被删除时回退打开已存在的父目录
        var goneFile = Path.Combine(spacedDir, "deleted.png");
        Assert.Equal($"\"{spacedDir}\"", ClipboardRecordExport.BuildExplorerRevealArguments(goneFile));

        // 目标与父目录都不存在时返回 null
        Assert.Null(ClipboardRecordExport.BuildExplorerRevealArguments(Path.Combine(root.Path, "missing-dir", "a.png")));

        // 含引号、空字符、换行或空白路径一律拒绝
        Assert.Null(ClipboardRecordExport.BuildExplorerRevealArguments(null));
        Assert.Null(ClipboardRecordExport.BuildExplorerRevealArguments("   "));
        Assert.Null(ClipboardRecordExport.BuildExplorerRevealArguments(file + "\" /e"));
        Assert.Null(ClipboardRecordExport.BuildExplorerRevealArguments(file + "\0"));
        Assert.Null(ClipboardRecordExport.BuildExplorerRevealArguments(file + "\n/e"));
    }

    private static ClipboardRecord MakeFileRecord(string pathsText) => new()
    {
        Kind = ClipboardKind.File,
        Preview = Path.GetFileName(pathsText.Split('\n')[0].Trim()),
        Text = pathsText,
        ContentHash = Guid.NewGuid().ToString("N"),
        CreatedAt = DateTimeOffset.UtcNow,
    };
}
