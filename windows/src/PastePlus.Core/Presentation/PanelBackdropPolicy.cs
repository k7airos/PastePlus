using System.Text;
using System.Text.Json.Nodes;

namespace PastePlus.Core.Presentation;

/// <summary>
/// 自定义面板背景图配置（与 macOS <c>PanelBackdropModels.swift</c> 的 <c>PanelBackdropSettings</c> 逐字段对齐）。
/// 仅持久化归档后的文件名（存放在 <c>custom-backdrop/</c> 下），避免大图进入设置 JSON 或数据库。
/// </summary>
public sealed record PanelBackdropSettings
{
    public const double DefaultImageIntensity = 0.45;
    public const double DefaultVerticalPosition = 0.5;
    public const double DefaultBlurRadius = 0.0;

    public static PanelBackdropSettings Default { get; } = new();

    public bool IsEnabled { get; init; }
    public string? ImageFileName { get; init; }

    /// <summary>每次导入或清除图片单调递增，确保同名替换（如 <c>source.png</c>）也能令位图缓存失效。</summary>
    public int ImageRevision { get; init; }

    /// <summary>背景图显影度（0..1，越大背景图越清晰、主题遮罩越淡）。</summary>
    public double ImageIntensity { get; init; } = DefaultImageIntensity;

    /// <summary>纵向裁切锚点（0..1，0 为顶部、0.5 为居中、1 为底部）。</summary>
    public double VerticalPosition { get; init; } = DefaultVerticalPosition;

    /// <summary>可选高斯模糊半径（0..20 pt），烘焙到缓存位图中。</summary>
    public double BlurRadius { get; init; } = DefaultBlurRadius;

    public bool HasImage => !string.IsNullOrWhiteSpace(ImageFileName);

    public bool IsActive => IsEnabled && HasImage;

    public static PanelBackdropSettings Create(
        bool isEnabled = false,
        string? imageFileName = null,
        int imageRevision = 0,
        double imageIntensity = DefaultImageIntensity,
        double verticalPosition = DefaultVerticalPosition,
        double blurRadius = DefaultBlurRadius) =>
        new PanelBackdropSettings
        {
            IsEnabled = isEnabled,
            ImageFileName = imageFileName,
            ImageRevision = imageRevision,
            ImageIntensity = imageIntensity,
            VerticalPosition = verticalPosition,
            BlurRadius = blurRadius,
        }.Clamped();

    public PanelBackdropSettings Clamped()
    {
        var trimmed = ImageFileName?.Trim();
        return new PanelBackdropSettings
        {
            IsEnabled = IsEnabled,
            ImageFileName = string.IsNullOrEmpty(trimmed) ? null : trimmed,
            ImageRevision = Math.Max(0, ImageRevision),
            ImageIntensity = PanelBackdropPolicy.ClampedIntensity(ImageIntensity),
            VerticalPosition = PanelBackdropPolicy.ClampedVerticalPosition(VerticalPosition),
            BlurRadius = PanelBackdropPolicy.ClampedBlurRadius(BlurRadius),
        };
    }
}

/// <summary>源图像素坐标系（左上角为原点）下的等比填满裁切矩形。</summary>
public readonly record struct PanelBackdropCropRect(double X, double Y, double Width, double Height)
{
    public static PanelBackdropCropRect Zero { get; } = new(0, 0, 0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// 预处理背景位图的确定性缓存键（与 macOS <c>PanelBackdropCacheKey</c> 一致）：
/// 刻意不包含 <see cref="PanelBackdropSettings.ImageIntensity"/>，因为显影度通过遮罩透明度实时调节。
/// </summary>
public readonly record struct PanelBackdropCacheKey(
    int ImageRevision,
    string ImageFileName,
    int PixelWidth,
    int PixelHeight,
    int VerticalPositionMilli,
    int BlurRadiusTenths)
{
    public static PanelBackdropCacheKey From(PanelBackdropSettings settings, int pixelWidth, int pixelHeight)
    {
        var clamped = (settings ?? PanelBackdropSettings.Default).Clamped();
        return new PanelBackdropCacheKey(
            Math.Max(0, clamped.ImageRevision),
            clamped.ImageFileName ?? "",
            Math.Max(1, pixelWidth),
            Math.Max(1, pixelHeight),
            (int)Math.Round(PanelBackdropPolicy.ClampedVerticalPosition(clamped.VerticalPosition) * 1000.0, MidpointRounding.AwayFromZero),
            (int)Math.Round(PanelBackdropPolicy.ClampedBlurRadius(clamped.BlurRadius) * 10.0, MidpointRounding.AwayFromZero));
    }
}

/// <summary>
/// 自定义面板背景图纯核心算法与校验策略（与 macOS <c>PanelBackdropPolicy</c> 1:1 对齐）。
/// </summary>
public static class PanelBackdropPolicy
{
    /// <summary>归档目录名（位于用户数据目录下，与 macOS <c>custom-backdrop</c> 保持一致）。</summary>
    public const string FolderName = "custom-backdrop";

    public const double MinIntensity = 0.0;
    public const double MaxIntensity = 1.0;
    public const double MinVerticalPosition = 0.0;
    public const double MaxVerticalPosition = 1.0;
    public const double MinBlurRadius = 0.0;
    public const double MaxBlurRadius = 20.0;

    /// <summary>背景图支持的常见图片扩展名（小写、含前导点）。</summary>
    public static IReadOnlyList<string> SupportedExtensions { get; } = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    public static double ClampedIntensity(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinIntensity, MaxIntensity) : PanelBackdropSettings.DefaultImageIntensity;

    public static double ClampedVerticalPosition(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinVerticalPosition, MaxVerticalPosition) : PanelBackdropSettings.DefaultVerticalPosition;

    public static double ClampedBlurRadius(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinBlurRadius, MaxBlurRadius) : PanelBackdropSettings.DefaultBlurRadius;

    /// <summary>显影度按 5% 步进取整（与 macOS 设置页滑块一致）。</summary>
    public static double StepIntensity(double value) =>
        Math.Round(ClampedIntensity(value) * 20.0, MidpointRounding.AwayFromZero) / 20.0;

    /// <summary>垂直位置按 2% 步进取整（与 macOS 设置页滑块一致）。</summary>
    public static double StepVerticalPosition(double value) =>
        Math.Round(ClampedVerticalPosition(value) * 50.0, MidpointRounding.AwayFromZero) / 50.0;

    /// <summary>模糊半径按 1 pt 步进取整（与 macOS 设置页滑块一致）。</summary>
    public static double StepBlurRadius(double value) =>
        Math.Round(ClampedBlurRadius(value), MidpointRounding.AwayFromZero);

    /// <summary>
    /// 晾衣架卡片、悬浮工具条及卡片栏顶栏上叠加的主题遮罩不透明度（Design System 2.0 §6.1）。
    /// 显影度越高，遮罩越淡以透出更多背景图，同时保持浅色 0.70 / 暗色 0.66 的可读性安全下限。
    /// </summary>
    public static double ScrimOpacity(double intensity, bool isDark, bool reduceTransparency = false)
    {
        if (reduceTransparency) return 1.0;
        var t = ClampedIntensity(intensity);
        return isDark ? (0.92 - t * 0.26) : (0.94 - t * 0.24);
    }

    /// <summary>标准横向卡片栏底板容器的主题遮罩不透明度。</summary>
    public static double CardBarPanelScrimOpacity(double intensity, bool isDark, bool reduceTransparency = false)
    {
        if (reduceTransparency) return 1.0;
        var t = ClampedIntensity(intensity);
        return isDark ? (0.82 - t * 0.46) : (0.84 - t * 0.44);
    }

    /// <summary>标准横向卡片栏内部单张卡片的主题遮罩不透明度。</summary>
    public static double CardBarCardScrimOpacity(double intensity, bool isDark, bool reduceTransparency = false)
    {
        if (reduceTransparency) return 1.0;
        var t = ClampedIntensity(intensity);
        return isDark ? (0.90 - t * 0.26) : (0.92 - t * 0.24);
    }

    /// <summary>晾衣架单卡背景切片上叠加的主题遮罩不透明度（与 macOS <c>ViewportBackdropSurface</c> 一致，复用 <see cref="ScrimOpacity"/>）。</summary>
    public static double ClotheslineCardScrimOpacity(double intensity, bool isDark, bool reduceTransparency = false) =>
        ScrimOpacity(intensity, isDark, reduceTransparency);

    /// <summary>
    /// 计算源图像素坐标系（左上角原点）下的等比填满（aspectFill）裁切矩形。
    /// 当源图比目标区域更“高”时（常见于 16:9 / 竖图铺进宽横向面板），按 <paramref name="verticalPosition"/> 在上下边缘之间平移；
    /// 当源图比目标区域更“宽”时，水平居中裁切。
    /// </summary>
    public static PanelBackdropCropRect AspectFillCropRect(
        double sourceWidth,
        double sourceHeight,
        double targetWidth,
        double targetHeight,
        double verticalPosition = PanelBackdropSettings.DefaultVerticalPosition)
    {
        if (!double.IsFinite(sourceWidth) || !double.IsFinite(sourceHeight) ||
            !double.IsFinite(targetWidth) || !double.IsFinite(targetHeight) ||
            sourceWidth <= 0 || sourceHeight <= 0 || targetWidth <= 0 || targetHeight <= 0)
        {
            return PanelBackdropCropRect.Zero;
        }

        var sourceAspect = sourceWidth / sourceHeight;
        var targetAspect = targetWidth / targetHeight;
        if (sourceAspect < targetAspect)
        {
            var cropWidth = sourceWidth;
            var cropHeight = Math.Min(sourceHeight, sourceWidth / targetAspect);
            var maxOffsetY = Math.Max(0.0, sourceHeight - cropHeight);
            var y = maxOffsetY * ClampedVerticalPosition(verticalPosition);
            return new PanelBackdropCropRect(0, y, cropWidth, cropHeight);
        }
        else
        {
            var cropHeight = sourceHeight;
            var cropWidth = Math.Min(sourceWidth, sourceHeight * targetAspect);
            var x = Math.Max(0.0, (sourceWidth - cropWidth) * 0.5);
            return new PanelBackdropCropRect(x, 0, cropWidth, cropHeight);
        }
    }

    /// <summary>
    /// 根据用户所选文件的扩展名生成安全的归档文件名（<c>source.&lt;ext&gt;</c>），与 macOS <c>sanitizedSourceFileName</c> 完全一致。
    /// </summary>
    public static string SanitizedSourceFileName(string? rawExtension)
    {
        if (string.IsNullOrWhiteSpace(rawExtension)) return "source.png";
        var filtered = new StringBuilder(8);
        foreach (var ch in rawExtension)
        {
            if (filtered.Length >= 8) break;
            var lower = char.ToLowerInvariant(ch);
            if ((lower is >= 'a' and <= 'z') || (lower is >= '0' and <= '9'))
            {
                filtered.Append(lower);
            }
        }
        return filtered.Length == 0 ? "source.png" : $"source.{filtered}";
    }

    /// <summary>校验路径或扩展名是否属于受支持的常见图片格式（PNG / JPG / JPEG / WebP / BMP）。</summary>
    public static bool IsSupportedImageExtension(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension)) return false;
        var trimmed = pathOrExtension.Trim();
        string ext;
        if (trimmed.IndexOfAny(['\\', '/']) >= 0 || (trimmed.Contains('.') && !trimmed.StartsWith('.')))
        {
            ext = Path.GetExtension(trimmed);
        }
        else
        {
            ext = trimmed.StartsWith('.') ? trimmed : "." + trimmed;
        }
        if (string.IsNullOrEmpty(ext)) return false;
        foreach (var supported in SupportedExtensions)
        {
            if (ext.Equals(supported, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>校验归档文件名是否为纯文件名（无路径分隔符或目录穿越片段），防止读取越界文件。</summary>
    public static bool IsValidArchiveFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var trimmed = fileName.Trim();
        if (trimmed != fileName) return false;
        if (trimmed is "." or ".." || trimmed.Contains("..", StringComparison.Ordinal)) return false;
        if (trimmed.IndexOfAny(['\\', '/', ':', '\0']) >= 0) return false;
        return Path.GetFileName(trimmed).Equals(trimmed, StringComparison.Ordinal);
    }
}

/// <summary>
/// <see cref="PanelBackdropSettings"/> 的无反射 AOT 安全 JSON 编解码器。
/// 键名与 macOS <c>PersistentSettings</c> 的 <c>panelBackdrop</c> 结构完全一致，便于接入 <c>SettingsCodec</c>。
/// </summary>
public static class PanelBackdropCodec
{
    public const string JsonKey = "panelBackdrop";

    public static JsonObject Encode(PanelBackdropSettings? settings)
    {
        var clamped = (settings ?? PanelBackdropSettings.Default).Clamped();
        var node = new JsonObject
        {
            ["enabled"] = clamped.IsEnabled,
            ["imageRevision"] = clamped.ImageRevision,
            ["imageIntensity"] = clamped.ImageIntensity,
            ["verticalPosition"] = clamped.VerticalPosition,
            ["blurRadius"] = clamped.BlurRadius,
        };
        if (clamped.ImageFileName is not null)
        {
            node["imageFileName"] = clamped.ImageFileName;
        }
        return node;
    }

    public static PanelBackdropSettings Decode(JsonNode? node)
    {
        if (node is not JsonObject obj) return PanelBackdropSettings.Default;

        var enabled = ReadBool(obj, "enabled") ?? false;
        var fileName = ReadString(obj, "imageFileName");
        var revision = ReadInt(obj, "imageRevision") ?? 0;
        var intensity = ReadDouble(obj, "imageIntensity") ?? PanelBackdropSettings.DefaultImageIntensity;
        var verticalPosition = ReadDouble(obj, "verticalPosition") ?? PanelBackdropSettings.DefaultVerticalPosition;
        var blurRadius = ReadDouble(obj, "blurRadius") ?? PanelBackdropSettings.DefaultBlurRadius;

        return PanelBackdropSettings.Create(
            isEnabled: enabled,
            imageFileName: fileName,
            imageRevision: revision,
            imageIntensity: intensity,
            verticalPosition: verticalPosition,
            blurRadius: blurRadius);
    }

    private static bool? ReadBool(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out bool result) ? result : null;

    private static string? ReadString(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out string? result) ? result : null;

    private static int? ReadInt(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value) return null;
        if (value.TryGetValue(out int direct)) return direct;
        if (value.TryGetValue(out long integer))
        {
            return integer is >= int.MinValue and <= int.MaxValue ? (int)integer : null;
        }
        return null;
    }

    private static double? ReadDouble(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value) return null;
        if (value.TryGetValue(out double d)) return double.IsFinite(d) ? d : null;
        if (value.TryGetValue(out long l)) return l;
        if (value.TryGetValue(out int i)) return i;
        return null;
    }
}
