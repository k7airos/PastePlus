using PastePlus.Core.Settings;

namespace PastePlus.Core.Records;

/// <summary>图片导出格式后缀、格式匹配与透明像素白底合成工具。</summary>
public static class ImageExport
{
    public static string FileExtension(ImageExportFormat format) => format switch
    {
        ImageExportFormat.Jpeg => "jpg",
        _ => "png",
    };

    public static string DisplayName(ImageExportFormat format) => format switch
    {
        ImageExportFormat.Jpeg => "JPEG",
        _ => "PNG",
    };

    public static bool MatchesFormat(string? filePath, ImageExportFormat format)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        return format switch
        {
            ImageExportFormat.Jpeg => extension is ".jpg" or ".jpeg",
            _ => extension == ".png",
        };
    }

    /// <summary>
    /// 将预乘 BGRA8 像素就地合成到不透明白色背景上（用于 JPEG 导出，避免圆角、阴影或透明钉图变黑）。
    /// </summary>
    public static void CompositePremultipliedBgraOverWhite(Span<byte> bgraPixels)
    {
        if (bgraPixels.Length % 4 != 0)
            throw new ArgumentException("BGRA 像素缓冲区长度必须是 4 的倍数", nameof(bgraPixels));

        for (var offset = 0; offset < bgraPixels.Length; offset += 4)
        {
            var alpha = bgraPixels[offset + 3];
            if (alpha == 255) continue;
            var white = 255 - alpha;
            bgraPixels[offset] = (byte)Math.Min(255, bgraPixels[offset] + white);
            bgraPixels[offset + 1] = (byte)Math.Min(255, bgraPixels[offset + 1] + white);
            bgraPixels[offset + 2] = (byte)Math.Min(255, bgraPixels[offset + 2] + white);
            bgraPixels[offset + 3] = 255;
        }
    }

    /// <summary>
    /// 将非预乘（Straight）BGRA8 像素就地合成到不透明白色背景上。
    /// </summary>
    public static void CompositeStraightBgraOverWhite(Span<byte> bgraPixels)
    {
        if (bgraPixels.Length % 4 != 0)
            throw new ArgumentException("BGRA 像素缓冲区长度必须是 4 的倍数", nameof(bgraPixels));

        for (var offset = 0; offset < bgraPixels.Length; offset += 4)
        {
            var alpha = bgraPixels[offset + 3];
            if (alpha == 255) continue;
            var white = 255 * (255 - alpha);
            bgraPixels[offset] = (byte)((bgraPixels[offset] * alpha + white + 127) / 255);
            bgraPixels[offset + 1] = (byte)((bgraPixels[offset + 1] * alpha + white + 127) / 255);
            bgraPixels[offset + 2] = (byte)((bgraPixels[offset + 2] * alpha + white + 127) / 255);
            bgraPixels[offset + 3] = 255;
        }
    }
}
