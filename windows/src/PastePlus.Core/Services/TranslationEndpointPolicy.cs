using System.Text.Json;
using System.Text.Json.Nodes;

namespace PastePlus.Core.Services;

/// <summary>
/// OpenAI 兼容翻译 API 地址规范化与错误报文提取（纯逻辑，跨平台可测）。
/// 支持用户填写完整 /chat/completions 地址或常见 Base URL（如 https://api.openai.com/v1），自动补齐路径；
/// 远程地址强制 HTTPS，仅本机回环地址（localhost / 127.0.0.1 / ::1）允许 HTTP，便于对接本地模型服务。
/// </summary>
public static class TranslationEndpointPolicy
{
    /// <summary>校验并规范化翻译 API 地址。</summary>
    public static bool TryNormalize(string? raw, out Uri? normalized, out string? error)
    {
        normalized = null;
        error = null;

        var trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = L("请填写翻译 API 地址。", "Enter a translation API endpoint URL.");
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            error = L("请输入有效的服务地址（例如 https://api.openai.com/v1）。", "Enter a valid API endpoint URL (for example, https://api.openai.com/v1).");
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = L("翻译地址不能包含用户名或密码。", "Endpoint URL cannot include a username or password.");
            return false;
        }

        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isLocalHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLocalHttp)
        {
            error = L("翻译地址必须使用 HTTPS（本机地址 localhost / 127.0.0.1 除外）。", "Endpoint URL must use HTTPS (except local loopback addresses).");
            return false;
        }

        var builder = new UriBuilder(uri);
        if (string.IsNullOrEmpty(builder.Query))
        {
            builder.Path = NormalizePath(builder.Path);
        }

        normalized = builder.Uri;
        return true;
    }

    /// <summary>用于 Windows 凭据库索引的稳定服务键（按主机与端口区分）。</summary>
    public static string CredentialKey(Uri uri) => uri.Authority;

    /// <summary>根据规范化后的对话接口地址推导 OpenAI 兼容的模型列表地址（/models）。</summary>
    public static bool TryDeriveModelsEndpoint(Uri chatEndpoint, out Uri? modelsEndpoint)
    {
        modelsEndpoint = null;
        if (chatEndpoint is null || !chatEndpoint.IsAbsoluteUri || string.IsNullOrEmpty(chatEndpoint.Host))
            return false;

        var builder = new UriBuilder(chatEndpoint) { Query = string.Empty, Fragment = string.Empty };
        var trimmed = builder.Path.TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            var prefix = trimmed[..^"/chat/completions".Length];
            builder.Path = prefix + "/models";
        }
        else if (trimmed.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
        {
            builder.Path = trimmed;
        }
        else if (trimmed.Length == 0)
        {
            builder.Path = "/v1/models";
        }
        else
        {
            builder.Path = trimmed + "/models";
        }

        modelsEndpoint = builder.Uri;
        return true;
    }

    /// <summary>解析 OpenAI 兼容 /models 响应中的可用模型 ID 列表（去重并排序）。</summary>
    public static IReadOnlyList<string> ParseModelIds(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return [];
        try
        {
            var root = JsonNode.Parse(body);
            var array = root?["data"] as JsonArray ?? root?["models"] as JsonArray;
            if (array is null || array.Count == 0) return [];

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new List<string>(array.Count);
            foreach (var item in array)
            {
                string? rawId = item switch
                {
                    JsonValue value => value.TryGetValue<string>(out var s) ? s : null,
                    JsonObject obj => TryReadString(obj, "id") ?? TryReadString(obj, "name"),
                    _ => null,
                };
                var id = rawId?.Trim();
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                    ids.Add(id);
            }
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            return ids;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    private static string? TryReadString(JsonObject obj, string property)
    {
        if (!obj.TryGetPropertyValue(property, out var node) || node is not JsonValue value) return null;
        return value.TryGetValue<string>(out var s) ? s : null;
    }

    /// <summary>从 OpenAI 兼容错误响应体中提取可读错误信息；解析失败返回 null。</summary>
    public static string? TryExtractErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            var node = JsonNode.Parse(body);
            var message = node?["error"]?["message"]?.GetValue<string>()
                ?? node?["message"]?.GetValue<string>()
                ?? node?["detail"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(message)) return null;
            var compact = message.ReplaceLineEndings(" ").Trim();
            return compact.Length > 240 ? compact[..240] + "…" : compact;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string NormalizePath(string path)
    {
        var trimmed = path.TrimEnd('/');
        if (trimmed.Length == 0)
            return "/v1/chat/completions";

        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        var lastSlash = trimmed.LastIndexOf('/');
        var lastSegment = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;
        if (IsVersionSegment(lastSegment))
            return trimmed + "/chat/completions";

        return path;
    }

    private static bool IsVersionSegment(string segment)
    {
        if (segment.Length < 2 || (segment[0] != 'v' && segment[0] != 'V'))
            return false;
        for (var i = 1; i < segment.Length; i++)
        {
            if (segment[i] is < '0' or > '9') return false;
        }
        return true;
    }
}
