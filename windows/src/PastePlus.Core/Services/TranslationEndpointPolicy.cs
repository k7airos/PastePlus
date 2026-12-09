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
