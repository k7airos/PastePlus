#if PASTEPLUS_DEBUG_TOOLS
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PastePlus.Core.Agents;
using PastePlus.Core.Search;

namespace PastePlus.Core.DebugTools;

/// <summary>
/// Windows 调试控制通道的 JSON-RPC 2.0 NDJSON 协议（与 macOS ControlPlaneProtocol 对齐，100% AOT 无反射）。
/// </summary>
public static class ControlRpcErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    public const int Unauthorized = -32001;
    public const int Forbidden = -32003;
    public const int Timeout = -32004;
    public const int NotFound = -32005;
}

public sealed record ControlRpcRequest(
    JsonNode? Id,
    string? Token,
    string Method,
    JsonObject Params);

public sealed record ControlRpcError(int Code, string Message);

public sealed record ControlRpcResponse(
    JsonNode? Id,
    JsonNode? Result,
    ControlRpcError? Error)
{
    public static ControlRpcResponse Success(JsonNode? id, JsonNode result) =>
        new(id?.DeepClone(), result, null);

    public static ControlRpcResponse Failure(JsonNode? id, int code, string message) =>
        new(id?.DeepClone(), null, new ControlRpcError(code, message));
}

public static class ControlPlaneProtocol
{
    public const int MaximumLineBytes = 16 * 1024 * 1024;
    public const string RunFolderName = "run";
    public const string PipeFileName = "control.pipe";
    public const string TokenFileName = "control.token";

    public static string PipeFilePath(string dataDir) => Path.Combine(dataDir, RunFolderName, PipeFileName);

    public static string TokenFilePath(string dataDir) => Path.Combine(dataDir, RunFolderName, TokenFileName);

    public static string FormatRequest(string method, JsonObject? parameters = null, string? token = null, JsonNode? id = null)
    {
        var root = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone() ?? JsonValue.Create(Guid.NewGuid().ToString("N")),
            ["method"] = method,
        };
        if (token is not null) root["token"] = token;
        if (parameters is not null) root["params"] = parameters.DeepClone();
        return AgentJson.Compact(root);
    }

    public static string FormatResponse(ControlRpcResponse response)
    {
        var root = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = response.Id?.DeepClone(),
        };
        if (response.Error is { } error)
        {
            root["error"] = new JsonObject
            {
                ["code"] = error.Code,
                ["message"] = error.Message,
            };
        }
        else
        {
            root["result"] = response.Result?.DeepClone() ?? new JsonObject();
        }
        return AgentJson.Compact(root);
    }

    public static (ControlRpcRequest? Request, ControlRpcResponse? Error) ParseRequest(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return (null, ControlRpcResponse.Failure(null, ControlRpcErrorCodes.InvalidRequest, "Empty request."));
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(line.TrimStart('\uFEFF'));
        }
        catch (JsonException error)
        {
            return (null, ControlRpcResponse.Failure(null, ControlRpcErrorCodes.ParseError, $"JSON parse error: {error.Message}"));
        }

        if (parsed is not JsonObject root)
        {
            return (null, ControlRpcResponse.Failure(null, ControlRpcErrorCodes.InvalidRequest, "Request must be a JSON object."));
        }

        var id = root["id"]?.DeepClone();
        var method = root["method"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m.Trim() : "";
        if (method.Length == 0)
        {
            return (null, ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidRequest, "Missing or invalid 'method'."));
        }

        var token = root["token"] is JsonValue tv && tv.TryGetValue<string>(out var t) ? t : null;
        JsonObject parameters;
        if (root["params"] is null)
        {
            parameters = new JsonObject();
        }
        else if (root["params"] is JsonObject obj)
        {
            parameters = obj.DeepClone().AsObject();
        }
        else
        {
            return (null, ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "'params' must be a JSON object."));
        }

        return (new ControlRpcRequest(id, token, method, parameters), null);
    }

    public static ControlRpcResponse ParseResponse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return ControlRpcResponse.Failure(null, ControlRpcErrorCodes.InternalError, "Empty response from control plane.");
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(line.TrimStart('\uFEFF'));
        }
        catch (JsonException error)
        {
            return ControlRpcResponse.Failure(null, ControlRpcErrorCodes.ParseError, $"Response JSON parse error: {error.Message}");
        }

        if (parsed is not JsonObject root)
        {
            return ControlRpcResponse.Failure(null, ControlRpcErrorCodes.InvalidRequest, "Response is not a JSON object.");
        }

        var id = root["id"]?.DeepClone();
        if (root["error"] is JsonObject errObj)
        {
            var code = errObj["code"] is JsonValue cv && cv.TryGetValue<int>(out var c) ? c : ControlRpcErrorCodes.InternalError;
            var msg = errObj["message"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m : "Unknown RPC error.";
            return ControlRpcResponse.Failure(id, code, msg);
        }

        return new ControlRpcResponse(id, root["result"]?.DeepClone(), null);
    }

    public static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancel)
    {
        using var line = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false);
            if (read == 0) break;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, read);
            line.Write(buffer, 0, end < 0 ? read : end);
            if (line.Length > MaximumLineBytes) throw new InvalidOperationException("Control RPC line exceeds size limit.");
            if (end >= 0) break;
        }
        return line.Length == 0 ? null : Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
    }

    public static async Task WriteLineAsync(Stream stream, string line, CancellationToken cancel)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes, cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
    }
}

/// <summary>向调试调用方返回剪贴板/待办内容前的敏感片段脱敏器（对齐 macOS SecretRedactor）。</summary>
public static partial class DebugSecretRedactor
{
    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----(?:[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----|[\s\S]*\z)")]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9\-._~+/]+=*\b", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b(?:sk-(?:proj-|ant-)?[A-Za-z0-9_-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16})\b")]
    private static partial Regex ApiKeyRegex();

    public static (string Text, bool DidRedact) Redact(string text) => ApplyRules(text, stripped: false);

    /// <summary>
    /// 给外部调用方的剪贴板搜索摘要（与 macOS SecretRedactor.searchResultPreview 对齐）：
    /// 先对全文脱敏再截断；若条目含密钥且查询非空，仅在剔除密钥后的可见文本或来源应用仍命中查询时返回，
    /// 阻断逐字符搜索和 `[REDACTED:...]` 占位词侧信道探测。返回 null 表示不应返回该条记录。
    /// </summary>
    public static (string Text, bool DidRedact)? SearchResultPreview(
        string fullText,
        string query,
        string? sourceApplicationName,
        int limit = 240)
    {
        var (redacted, didRedact) = ApplyRules(fullText, stripped: false);
        var normalizedQuery = SearchText.Normalize(query);
        if (didRedact && normalizedQuery.Length > 0)
        {
            var (visibleOnly, _) = ApplyRules(fullText, stripped: true);
            var visibleMatch = SearchText.Matches(normalizedQuery, SearchText.Normalize(visibleOnly))
                || (!string.IsNullOrWhiteSpace(sourceApplicationName)
                    && SearchText.Matches(normalizedQuery, SearchText.Normalize(sourceApplicationName)));
            if (!visibleMatch) return null;
        }
        var clampedLimit = Math.Max(0, limit);
        var preview = redacted.Length > clampedLimit ? redacted[..clampedLimit] : redacted;
        return (preview, didRedact);
    }

    private static (string Text, bool DidRedact) ApplyRules(string text, bool stripped)
    {
        if (string.IsNullOrEmpty(text)) return (text, false);
        var current = text;
        var redacted = false;

        void Apply(Regex regex, string replacement)
        {
            var next = regex.Replace(current, replacement);
            if (!ReferenceEquals(next, current) && next != current)
            {
                redacted = true;
                current = next;
            }
        }

        Apply(PrivateKeyRegex(), stripped ? " " : "[REDACTED:PRIVATE_KEY]");
        Apply(BearerRegex(), stripped ? "Bearer " : "Bearer [REDACTED:TOKEN]");
        Apply(JwtRegex(), stripped ? " " : "[REDACTED:JWT]");
        Apply(ApiKeyRegex(), stripped ? " " : "[REDACTED:API_KEY]");
        return (current, redacted);
    }
}
#endif
