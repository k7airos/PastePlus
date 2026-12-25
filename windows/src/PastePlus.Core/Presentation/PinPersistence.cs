using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PastePlus.Core.Presentation;

public enum PinContentKind
{
    Image,
    Text,
}

public sealed record PinStyleMetadata(
    double CornerRadius = 0,
    int Padding = 0,
    bool Shadow = false,
    uint Background = 0,
    double Scale = 1.0);

public sealed record PinCreationData(
    byte[] BasePng,
    byte[] DisplayPng,
    IReadOnlyList<CaptureAnnotation> Annotations,
    PinStyleMetadata Style);

public sealed record PersistedPinEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public PinContentKind Kind { get; init; } = PinContentKind.Image;
    public string? ImageFile { get; init; }
    public string? RenderedImageFile { get; init; }
    public string? Text { get; init; }
    public Guid? RecordId { get; init; }
    public double CenterX { get; init; }
    public double CenterY { get; init; }
    public double Zoom { get; init; } = 1.0;
    public double Opacity { get; init; } = PinLayout.DefaultOpacity;
    public bool IsClickThrough { get; init; }
    public PinStyleMetadata Style { get; init; } = new();
    public IReadOnlyList<CaptureAnnotation> Annotations { get; init; } = Array.Empty<CaptureAnnotation>();
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAtUtc { get; init; }
}

public sealed record PinManifest(
    int SchemaVersion,
    IReadOnlyList<PersistedPinEntry> OpenPins,
    IReadOnlyList<PersistedPinEntry> RecentlyClosedPins)
{
    public static readonly PinManifest Empty = new(PinPersistence.SchemaVersion, Array.Empty<PersistedPinEntry>(), Array.Empty<PersistedPinEntry>());
}

[JsonSerializable(typeof(JsonObject))]
internal sealed partial class PinPersistenceJsonContext : JsonSerializerContext;

/// <summary>
/// 贴图持久化编解码与磁盘管理（&lt;DataDir&gt;\Pins\manifest.json + &lt;pinId&gt;.png）。
/// 100% Native AOT 手写 JSON 编解码（零反射），原子写文件与孤立 PNG 清理。
/// </summary>
public static class PinPersistence
{
    public const int SchemaVersion = 1;
    public const string PinsFolderName = "Pins";
    public const string ManifestFileName = "manifest.json";
    public const int MaxRecentlyClosedPins = 5;

    public static string BaseImageFileName(Guid pinId) => $"{pinId:N}.png";
    public static string RenderedImageFileName(Guid pinId) => $"{pinId:N}-rendered.png";

    public static JsonObject Parse(byte[]? payload)
    {
        if (payload is null || payload.Length == 0) return new JsonObject();
        try
        {
            return JsonNode.Parse(payload) as JsonObject ?? new JsonObject();
        }
        catch (JsonException error)
        {
            Diagnostics.Log.Warn($"贴图清单 JSON 解析失败，回落为空清单：{error.Message}");
            return new JsonObject();
        }
    }

    public static PinManifest Decode(JsonObject root)
    {
        var version = ReadInt(root, "schemaVersion") ?? SchemaVersion;
        if (version > SchemaVersion)
        {
            Diagnostics.Log.Warn($"贴图清单版本 {version} 高于当前支持版本 {SchemaVersion}，忽略恢复。");
            return PinManifest.Empty;
        }

        var openPins = DecodeEntries(root["openPins"] as JsonArray, maxCount: int.MaxValue);
        var closedPins = DecodeEntries(root["recentlyClosedPins"] as JsonArray, maxCount: MaxRecentlyClosedPins);
        return new PinManifest(SchemaVersion, openPins, closedPins);
    }

    public static byte[] Encode(PinManifest manifest)
    {
        var closed = (manifest.RecentlyClosedPins ?? Array.Empty<PersistedPinEntry>())
            .Take(MaxRecentlyClosedPins)
            .ToArray();
        var open = manifest.OpenPins ?? Array.Empty<PersistedPinEntry>();
        var root = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["openPins"] = new JsonArray(open.Select(entry => (JsonNode)EncodeEntry(entry)).ToArray()),
            ["recentlyClosedPins"] = new JsonArray(closed.Select(entry => (JsonNode)EncodeEntry(entry)).ToArray()),
        };
        return JsonSerializer.SerializeToUtf8Bytes(root, PinPersistenceJsonContext.Default.JsonObject);
    }

    /// <summary>启动恢复安全规则：点击穿透在重开程序时必须强制复位为 false。</summary>
    public static PinManifest NormalizeForLaunch(PinManifest manifest)
    {
        var open = manifest.OpenPins.Select(entry => entry with { IsClickThrough = false }).ToArray();
        var closed = manifest.RecentlyClosedPins.Take(MaxRecentlyClosedPins)
            .Select(entry => entry with { IsClickThrough = false })
            .ToArray();
        return new PinManifest(SchemaVersion, open, closed);
    }

    public static PinManifest RecordClosedPin(PinManifest manifest, PersistedPinEntry closedEntry)
    {
        var entry = closedEntry with { IsClickThrough = false, ClosedAtUtc = closedEntry.ClosedAtUtc ?? DateTimeOffset.UtcNow };
        var open = manifest.OpenPins.Where(existing => existing.Id != entry.Id).ToArray();
        var closed = new List<PersistedPinEntry>(MaxRecentlyClosedPins) { entry };
        foreach (var existing in manifest.RecentlyClosedPins)
        {
            if (existing.Id == entry.Id) continue;
            closed.Add(existing with { IsClickThrough = false });
            if (closed.Count >= MaxRecentlyClosedPins) break;
        }
        return new PinManifest(SchemaVersion, open, closed);
    }

    public static (PersistedPinEntry? Popped, PinManifest Updated) PopRecentlyClosed(PinManifest manifest)
    {
        if (manifest.RecentlyClosedPins.Count == 0) return (null, manifest);
        var popped = manifest.RecentlyClosedPins[0] with { IsClickThrough = false, ClosedAtUtc = null };
        var remaining = manifest.RecentlyClosedPins.Skip(1).ToArray();
        var open = manifest.OpenPins.Where(existing => existing.Id != popped.Id).Append(popped).ToArray();
        return (popped, new PinManifest(SchemaVersion, open, remaining));
    }

    public static PinManifest Load(string pinsDirectory)
    {
        if (string.IsNullOrWhiteSpace(pinsDirectory)) return PinManifest.Empty;
        var manifestPath = Path.Combine(pinsDirectory, ManifestFileName);
        if (!File.Exists(manifestPath)) return PinManifest.Empty;
        try
        {
            return Decode(Parse(File.ReadAllBytes(manifestPath)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Diagnostics.Log.Warn($"读取贴图清单失败，回落为空清单：{error.Message}");
            return PinManifest.Empty;
        }
    }

    public static void SaveAtomic(string pinsDirectory, PinManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(pinsDirectory)) return;
        Directory.CreateDirectory(pinsDirectory);
        var manifestPath = Path.Combine(pinsDirectory, ManifestFileName);
        var payload = Encode(manifest);
        var tempPath = Path.Combine(pinsDirectory, $"{ManifestFileName}.tmp-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tempPath, payload);
            File.Move(tempPath, manifestPath, overwrite: true);
            tempPath = "";
            CleanupOrphanedImages(pinsDirectory, manifest);
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempPath)) TryDelete(tempPath);
        }
    }

    public static void SaveImageAtomic(string pinsDirectory, string fileName, byte[] png)
    {
        if (string.IsNullOrWhiteSpace(pinsDirectory)) return;
        var safe = SanitizeFileName(fileName) ?? throw new ArgumentException("Invalid pin image filename.", nameof(fileName));
        Directory.CreateDirectory(pinsDirectory);
        var targetPath = Path.Combine(pinsDirectory, safe);
        var tempPath = Path.Combine(pinsDirectory, $"{safe}.tmp-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tempPath, png);
            File.Move(tempPath, targetPath, overwrite: true);
            tempPath = "";
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempPath)) TryDelete(tempPath);
        }
    }

    public static void CleanupOrphanedImages(string pinsDirectory, PinManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(pinsDirectory) || !Directory.Exists(pinsDirectory)) return;
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.OpenPins) CollectRetained(entry, retained);
        foreach (var entry in manifest.RecentlyClosedPins.Take(MaxRecentlyClosedPins)) CollectRetained(entry, retained);

        try
        {
            foreach (var filePath in Directory.EnumerateFiles(pinsDirectory, "*.png"))
            {
                var name = Path.GetFileName(filePath);
                if (!retained.Contains(name)) TryDelete(filePath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Log.Warn($"清理孤立贴图文件失败：{error.Message}");
        }
    }

    private static void CollectRetained(PersistedPinEntry entry, HashSet<string> retained)
    {
        if (SanitizeFileName(entry.ImageFile) is { } baseName) retained.Add(baseName);
        if (SanitizeFileName(entry.RenderedImageFile) is { } renderedName) retained.Add(renderedName);
    }

    private static IReadOnlyList<PersistedPinEntry> DecodeEntries(JsonArray? array, int maxCount)
    {
        if (array is null || array.Count == 0) return Array.Empty<PersistedPinEntry>();
        var result = new List<PersistedPinEntry>();
        var seen = new HashSet<Guid>();
        foreach (var node in array.OfType<JsonObject>())
        {
            if (result.Count >= maxCount) break;
            if (DecodeEntry(node) is not { } entry || !seen.Add(entry.Id)) continue;
            result.Add(entry);
        }
        return result.Count == 0 ? Array.Empty<PersistedPinEntry>() : result.ToArray();
    }

    private static PersistedPinEntry? DecodeEntry(JsonObject node)
    {
        if (!Guid.TryParse(ReadString(node, "id"), out var id)) return null;
        var kind = ReadString(node, "kind")?.ToLowerInvariant() == "text" ? PinContentKind.Text : PinContentKind.Image;
        var imageFile = SanitizeFileName(ReadString(node, "imageFile"));
        var renderedImageFile = SanitizeFileName(ReadString(node, "renderedImageFile"));
        var text = ReadString(node, "text");

        if (kind == PinContentKind.Image && imageFile is null) return null;
        if (kind == PinContentKind.Text && string.IsNullOrWhiteSpace(text)) return null;

        Guid? recordId = Guid.TryParse(ReadString(node, "recordId"), out var parsedRecordId) ? parsedRecordId : null;
        var centerX = ReadFiniteDouble(node, "centerX", 0);
        var centerY = ReadFiniteDouble(node, "centerY", 0);
        var zoom = PinLayout.ClampZoom(ReadFiniteDouble(node, "zoom", 1.0));
        var opacity = PinLayout.ClampOpacity(ReadFiniteDouble(node, "opacity", PinLayout.DefaultOpacity));
        var isClickThrough = ReadBool(node, "isClickThrough") ?? false;
        var style = DecodeStyle(node["style"] as JsonObject);
        var annotations = DecodeAnnotations(node["annotations"] as JsonArray);
        var createdAt = ReadTimestamp(node, "createdAtUtc") ?? DateTimeOffset.UtcNow;
        var closedAt = ReadTimestamp(node, "closedAtUtc");

        return new PersistedPinEntry
        {
            Id = id,
            Kind = kind,
            ImageFile = imageFile,
            RenderedImageFile = renderedImageFile,
            Text = text,
            RecordId = recordId,
            CenterX = centerX,
            CenterY = centerY,
            Zoom = zoom,
            Opacity = opacity,
            IsClickThrough = isClickThrough,
            Style = style,
            Annotations = annotations,
            CreatedAtUtc = createdAt,
            ClosedAtUtc = closedAt,
        };
    }

    private static JsonObject EncodeEntry(PersistedPinEntry entry)
    {
        var obj = new JsonObject
        {
            ["id"] = entry.Id.ToString("D").ToUpperInvariant(),
            ["kind"] = entry.Kind == PinContentKind.Text ? "text" : "image",
            ["centerX"] = FiniteOr(entry.CenterX, 0),
            ["centerY"] = FiniteOr(entry.CenterY, 0),
            ["zoom"] = PinLayout.ClampZoom(entry.Zoom),
            ["opacity"] = PinLayout.ClampOpacity(entry.Opacity),
            ["isClickThrough"] = entry.IsClickThrough,
            ["createdAtUtc"] = entry.CreatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        };
        if (SanitizeFileName(entry.ImageFile) is { } imageFile) obj["imageFile"] = imageFile;
        if (SanitizeFileName(entry.RenderedImageFile) is { } renderedImageFile) obj["renderedImageFile"] = renderedImageFile;
        if (!string.IsNullOrEmpty(entry.Text)) obj["text"] = entry.Text;
        if (entry.RecordId is { } recordId) obj["recordId"] = recordId.ToString("D").ToUpperInvariant();
        if (entry.ClosedAtUtc is { } closedAt) obj["closedAtUtc"] = closedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        obj["style"] = EncodeStyle(entry.Style);
        if (entry.Annotations.Count > 0)
            obj["annotations"] = new JsonArray(entry.Annotations.Select(annotation => (JsonNode)EncodeAnnotation(annotation)).ToArray());
        return obj;
    }

    private static PinStyleMetadata DecodeStyle(JsonObject? node)
    {
        if (node is null) return new PinStyleMetadata();
        var radius = Math.Clamp(ReadFiniteDouble(node, "cornerRadius", 0), 0, 200);
        var padding = Math.Clamp(ReadInt(node, "padding") ?? 0, 0, 120);
        var shadow = ReadBool(node, "shadow") ?? false;
        var background = (uint)Math.Clamp(ReadLong(node, "background") ?? 0, 0, uint.MaxValue);
        var scale = ReadFiniteDouble(node, "scale", 1.0);
        if (scale <= 0 || scale > 8) scale = 1.0;
        return new PinStyleMetadata(radius, padding, shadow, background, scale);
    }

    private static JsonObject EncodeStyle(PinStyleMetadata style) => new()
    {
        ["cornerRadius"] = Math.Clamp(FiniteOr(style.CornerRadius, 0), 0, 200),
        ["padding"] = Math.Clamp(style.Padding, 0, 120),
        ["shadow"] = style.Shadow,
        ["background"] = style.Background,
        ["scale"] = style.Scale > 0 && double.IsFinite(style.Scale) ? style.Scale : 1.0,
    };

    private static IReadOnlyList<CaptureAnnotation> DecodeAnnotations(JsonArray? array)
    {
        if (array is null || array.Count == 0) return Array.Empty<CaptureAnnotation>();
        var list = new List<CaptureAnnotation>(array.Count);
        foreach (var node in array.OfType<JsonObject>())
        {
            if (DecodeAnnotation(node) is { IsValid: true } annotation) list.Add(annotation);
        }
        return list.Count == 0 ? Array.Empty<CaptureAnnotation>() : list.ToArray();
    }

    private static CaptureAnnotation? DecodeAnnotation(JsonObject node)
    {
        var tool = DecodeTool(ReadString(node, "tool"));
        if (tool is null || tool == CaptureTool.Select) return null;
        if (DecodePoint(node["start"] as JsonObject) is not { } start) return null;
        if (DecodePoint(node["end"] as JsonObject) is not { } end) return null;
        var color = DecodeColor(node["color"]);
        var size = Math.Clamp(ReadFiniteDouble(node, "size", 4.8), 1, 200);
        var text = ReadString(node, "text") ?? "";
        var sequence = ReadInt(node, "sequenceNumber");
        var cornerRadius = Math.Clamp(ReadFiniteDouble(node, "cornerRadius", 0), 0, 200);
        var points = DecodePoints(node["points"] as JsonArray);
        var lineStyle = ReadString(node, "lineStyle") is "dashed" or "wavy" ? ReadString(node, "lineStyle")! : "solid";
        var curvature = Math.Clamp(ReadFiniteDouble(node, "curvature", 0), -2, 2);
        var highlighterStyle = ReadString(node, "highlighterStyle") == "rectangle" ? HighlighterStyle.Rectangle : HighlighterStyle.Freehand;
        var opacity = CaptureAnnotation.ClampHighlighterOpacity(ReadFiniteDouble(node, "opacity", CaptureAnnotation.DefaultHighlighterOpacity));
        var eraserMode = ReadString(node, "eraserMode") == "restoreMask" ? EraserMode.RestoreMask : EraserMode.Vector;
        var mosaicStyle = ReadString(node, "mosaicStyle") switch
        {
            "gaussianBlur" => MosaicStyle.GaussianBlur,
            _ => MosaicStyle.Pixelate,
        };
        var spotlightOpacity = CaptureAnnotation.ClampSpotlightOpacity(ReadFiniteDouble(node, "spotlightOpacity", CaptureAnnotation.DefaultSpotlightOpacity));
        var id = Guid.TryParse(ReadString(node, "id"), out var parsedId) ? parsedId : Guid.NewGuid();

        return new CaptureAnnotation(tool.Value, start, end, color, size, text, sequence, cornerRadius)
        {
            Id = id,
            Points = points,
            LineStyle = lineStyle,
            Curvature = curvature,
            HighlighterStyle = highlighterStyle,
            Opacity = opacity,
            EraserMode = eraserMode,
            MosaicStyle = mosaicStyle,
            SpotlightOpacity = spotlightOpacity,
        };
    }

    private static JsonObject EncodeAnnotation(CaptureAnnotation annotation)
    {
        var obj = new JsonObject
        {
            ["id"] = annotation.Id.ToString("D").ToUpperInvariant(),
            ["tool"] = EncodeTool(annotation.Tool),
            ["start"] = EncodePoint(annotation.Start),
            ["end"] = EncodePoint(annotation.End),
            ["color"] = AnnotationColors.Encode(annotation.Color),
            ["size"] = FiniteOr(annotation.Size, 4.8),
            ["text"] = annotation.Text,
            ["cornerRadius"] = FiniteOr(annotation.CornerRadius, 0),
            ["lineStyle"] = annotation.LineStyle,
            ["curvature"] = FiniteOr(annotation.Curvature, 0),
            ["highlighterStyle"] = annotation.HighlighterStyle == HighlighterStyle.Rectangle ? "rectangle" : "freehand",
            ["opacity"] = CaptureAnnotation.ClampHighlighterOpacity(annotation.Opacity),
            ["eraserMode"] = annotation.EraserMode == EraserMode.RestoreMask ? "restoreMask" : "vector",
            ["mosaicStyle"] = annotation.MosaicStyle == MosaicStyle.GaussianBlur ? "gaussianBlur" : "pixelate",
            ["spotlightOpacity"] = CaptureAnnotation.ClampSpotlightOpacity(annotation.SpotlightOpacity),
        };
        if (annotation.SequenceNumber is { } seq) obj["sequenceNumber"] = seq;
        if (annotation.Points.Length > 0)
            obj["points"] = new JsonArray(annotation.Points.Select(point => (JsonNode)EncodePoint(point)).ToArray());
        return obj;
    }

    private static CapturePoint? DecodePoint(JsonObject? node)
    {
        if (node is null) return null;
        var x = ReadNullableDouble(node, "x");
        var y = ReadNullableDouble(node, "y");
        if (x is null || y is null || !double.IsFinite(x.Value) || !double.IsFinite(y.Value)) return null;
        return new CapturePoint(Math.Clamp(x.Value, 0, 1), Math.Clamp(y.Value, 0, 1));
    }

    private static JsonObject EncodePoint(CapturePoint point) => new()
    {
        ["x"] = FiniteOr(point.X, 0),
        ["y"] = FiniteOr(point.Y, 0),
    };

    private static CapturePoint[] DecodePoints(JsonArray? array)
    {
        if (array is null || array.Count == 0) return [];
        var list = new List<CapturePoint>(array.Count);
        foreach (var node in array.OfType<JsonObject>())
        {
            if (DecodePoint(node) is { } point) list.Add(point);
        }
        return list.ToArray();
    }

    private static uint DecodeColor(JsonNode? node)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out string? str) && AnnotationColors.Decode(str) is { } parsed) return parsed;
            if (value.TryGetValue(out long numeric)) return (uint)Math.Clamp(numeric, 0, uint.MaxValue) & 0xFFFFFFu;
        }
        return AnnotationColors.Default;
    }

    private static CaptureTool? DecodeTool(string? value) => value switch
    {
        "line" => CaptureTool.Line,
        "pen" => CaptureTool.Pen,
        "rectangle" => CaptureTool.Rectangle,
        "ellipse" => CaptureTool.Ellipse,
        "arrow" => CaptureTool.Arrow,
        "mosaic" => CaptureTool.Mosaic,
        "spotlight" => CaptureTool.Spotlight,
        "text" => CaptureTool.Text,
        "stepStamp" => CaptureTool.StepStamp,
        "highlighter" => CaptureTool.Highlighter,
        "eraser" => CaptureTool.Eraser,
        _ => null,
    };

    private static string EncodeTool(CaptureTool tool) => tool switch
    {
        CaptureTool.Line => "line",
        CaptureTool.Pen => "pen",
        CaptureTool.Rectangle => "rectangle",
        CaptureTool.Ellipse => "ellipse",
        CaptureTool.Arrow => "arrow",
        CaptureTool.Mosaic => "mosaic",
        CaptureTool.Spotlight => "spotlight",
        CaptureTool.Text => "text",
        CaptureTool.StepStamp => "stepStamp",
        CaptureTool.Highlighter => "highlighter",
        CaptureTool.Eraser => "eraser",
        _ => "rectangle",
    };

    public static string? SanitizeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\')) return null;
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || !string.Equals(name, trimmed, StringComparison.Ordinal))
            return null;
        return name;
    }

    private static DateTimeOffset? ReadTimestamp(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value) return null;
        if (value.TryGetValue(out string? iso) && DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return parsed;
        if (value.TryGetValue(out long unixMs))
        {
            try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMs); }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        return null;
    }

    private static bool? ReadBool(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out bool result) ? result : null;

    private static string? ReadString(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out string? result) ? result : null;

    private static long? ReadLong(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out long result) ? result : null;

    private static int? ReadInt(JsonObject node, string key) =>
        ReadLong(node, key) is long value && value is >= int.MinValue and <= int.MaxValue ? (int)value : null;

    private static double? ReadNullableDouble(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value) return null;
        if (value.TryGetValue(out double d)) return d;
        if (value.TryGetValue(out long l)) return l;
        return null;
    }

    private static double ReadFiniteDouble(JsonObject node, string key, double fallback) =>
        ReadNullableDouble(node, key) is { } numeric && double.IsFinite(numeric) ? numeric : fallback;

    private static double FiniteOr(double value, double fallback) => double.IsFinite(value) ? value : fallback;

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
