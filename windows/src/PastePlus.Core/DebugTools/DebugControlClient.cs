#if PASTEPLUS_DEBUG_TOOLS
using System.IO.Pipes;
using System.Text.Json.Nodes;

namespace PastePlus.Core.DebugTools;

/// <summary>
/// 调试控制通道客户端：读取隔离数据目录里的 control.pipe 与 control.token，通过命名管道发一条 JSON-RPC 2.0 请求。
/// </summary>
public static class DebugControlClient
{
    public static string DefaultDataDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        DebugLaunchOptions.DefaultDebugFolderName);

    public static async Task<ControlRpcResponse> SendAsync(
        string dataDir,
        string method,
        JsonObject? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancel = default)
    {
        var pipeFile = ControlPlaneProtocol.PipeFilePath(dataDir);
        var tokenFile = ControlPlaneProtocol.TokenFilePath(dataDir);

        if (!File.Exists(pipeFile) || !File.Exists(tokenFile))
        {
            throw new FileNotFoundException(
                $"Control plane files not found in '{Path.Combine(dataDir, ControlPlaneProtocol.RunFolderName)}'. Start PastePlus debug build with --control-plane.");
        }

        var pipeName = (await File.ReadAllTextAsync(pipeFile, cancel).ConfigureAwait(false)).Trim();
        var token = (await File.ReadAllTextAsync(tokenFile, cancel).ConfigureAwait(false)).Trim();
        if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(token))
        {
            throw new InvalidOperationException("Control plane pipe name or session token is empty.");
        }

        return await SendToPipeAsync(pipeName, token, method, parameters, timeout, cancel).ConfigureAwait(false);
    }

    public static async Task<ControlRpcResponse> SendToPipeAsync(
        string pipeName,
        string token,
        string method,
        JsonObject? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancel = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));

        await using var client = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        await client.ConnectAsync(cts.Token).ConfigureAwait(false);

        var line = ControlPlaneProtocol.FormatRequest(method, parameters, token);
        await ControlPlaneProtocol.WriteLineAsync(client, line, cts.Token).ConfigureAwait(false);

        var reply = await ControlPlaneProtocol.ReadLineAsync(client, cts.Token).ConfigureAwait(false);
        return ControlPlaneProtocol.ParseResponse(reply);
    }
}
#endif
