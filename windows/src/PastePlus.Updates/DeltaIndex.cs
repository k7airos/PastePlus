using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Velopack;

namespace PastePlus.Updates;

/// <summary>
/// 小包索引 <c>releases.{channel}.deltas.json</c>：每个小包都直接从某个旧版本升到最新版，不用一版一版补。
///
/// 不放进 <c>releases.{channel}.json</c>：Velopack 会把索引里比本机新的小包都连起来用，不核对起点。
/// 起点不对时通常打补丁失败、白下一次小包；标着“没变”的文件则根本不核对。旧客户端读不到这个文件，照旧下载完整包。
/// </summary>
public sealed class DeltaIndex
{
    private readonly Dictionary<string, VelopackAsset> _deltas;

    private DeltaIndex(SemanticVersion version, string contents, Dictionary<string, VelopackAsset> deltas)
    {
        Version = version;
        Contents = contents;
        _deltas = deltas;
    }

    /// <summary>这些小包升到的版本。</summary>
    public SemanticVersion Version { get; }

    /// <summary>新版本程序文件的摘要（<see cref="PackageContents"/>），打完补丁后核对。</summary>
    public string Contents { get; }

    /// <summary>从 <paramref name="version"/> 直接升上来的小包；没有就下载完整包。</summary>
    public VelopackAsset? From(SemanticVersion version) => _deltas.GetValueOrDefault(version.ToString());

    public static string FileName(string channel) => $"releases.{channel}.deltas.json";

    public static DeltaIndex Parse(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var packageId = Text(root, "PackageId");
        var version = SemanticVersion.Parse(Text(root, "Version"));
        var deltas = new Dictionary<string, VelopackAsset>();
        foreach (var delta in root.GetProperty("Deltas").EnumerateArray())
        {
            var fileName = Text(delta, "FileName");
            // 文件名会拼进本机路径。
            if (fileName != Path.GetFileName(fileName) || fileName.Contains('\\')) throw new FormatException($"小包文件名不对：{fileName}");
            deltas[SemanticVersion.Parse(Text(delta, "From")).ToString()] = new VelopackAsset
            {
                PackageId = packageId,
                Version = version,
                Type = VelopackAssetType.Delta,
                FileName = fileName,
                SHA1 = Text(delta, "SHA1"),
                SHA256 = Text(delta, "SHA256"),
                Size = delta.GetProperty("Size").GetInt64(),
            };
        }
        return new DeltaIndex(version, Text(root, "Contents"), deltas);
    }

    /// <summary>打包时生成索引；<paramref name="deltas"/> 是起点版本和小包文件。</summary>
    public static byte[] Create(string packageId, string version, string contents, IEnumerable<(string From, string File)> deltas)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("PackageId", packageId);
            writer.WriteString("Version", version);
            writer.WriteString("Contents", contents);
            writer.WriteStartArray("Deltas");
            foreach (var (from, file) in deltas)
            {
                var bytes = File.ReadAllBytes(file);
                writer.WriteStartObject();
                writer.WriteString("From", from);
                writer.WriteString("FileName", Path.GetFileName(file));
                writer.WriteString("SHA1", Convert.ToHexString(SHA1.HashData(bytes)));
                writer.WriteString("SHA256", Convert.ToHexString(SHA256.HashData(bytes)));
                writer.WriteNumber("Size", bytes.LongLength);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString() is { Length: > 0 } value ? value : throw new FormatException($"小包索引缺少 {name}");
}

/// <summary>更新包里程序文件（<c>lib/</c>）的摘要：只看路径和内容，与压缩方式、时间无关。</summary>
public static class PackageContents
{
    public static string Digest(string package)
    {
        using var archive = ZipFile.OpenRead(package);
        var lines = new List<string>();
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) || name.EndsWith('/')) continue;
            using var stream = entry.Open();
            lines.Add($"{Convert.ToHexString(SHA256.HashData(stream))}  {name}\n");
        }
        if (lines.Count == 0) throw new InvalidDataException($"{Path.GetFileName(package)} 里没有程序文件");
        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))));
    }
}
