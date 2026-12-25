#if PASTEPLUS_DEBUG_TOOLS
using System.IO.Pipes;
using System.Security.Cryptography;
using PastePlus.Core.DebugTools;
using PastePlus.Core.Diagnostics;
using PastePlus.Native.Lifecycle;

namespace PastePlus.App.DebugTools;

/// <summary>
/// 调试版命名管道 JSON-RPC 2.0 控制服务（对应 macOS LocalControlServer）：
/// 仅限当前用户访问（CurrentUserOnly），并校验 256 位随机会话令牌；只在隔离数据目录中启动。
/// 先同步创建首批命名管道实例再原子落盘 control.pipe / control.token，杜绝外部就绪竞态。
/// </summary>
internal sealed class DebugControlServer : IDisposable
{
    private const int Listeners = 4;
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(15);

    private readonly string _dataDir;
    private readonly Func<ControlRpcRequest, CancellationToken, Task<ControlRpcResponse>> _handler;
    private readonly string _pipeName;
    private readonly string _sessionToken;
    private readonly string _pipeFile;
    private readonly string _tokenFile;
    private readonly List<Task> _listenerTasks = [];
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public DebugControlServer(string dataDir, string instanceId, Func<ControlRpcRequest, CancellationToken, Task<ControlRpcResponse>> handler)
    {
        _dataDir = dataDir;
        _handler = handler;
        _pipeName = SingleInstance.ScopedName($"PastePlus_DebugControl_{DebugLaunchOptions.StableHashHex(instanceId + "|" + dataDir.ToLowerInvariant())}");
        _sessionToken = GenerateToken();
        _pipeFile = ControlPlaneProtocol.PipeFilePath(dataDir);
        _tokenFile = ControlPlaneProtocol.TokenFilePath(dataDir);
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        if (_cts is not null) return;
        var runDir = Path.GetDirectoryName(_pipeFile)!;
        Directory.CreateDirectory(runDir);

        var cts = new CancellationTokenSource();
        var token = cts.Token;

        // 同步创建首批命名管道监听实例，确保外部看到 token 文件时管道已真实就绪。
        var initialPipes = new List<NamedPipeServerStream>(Listeners);
        try
        {
            for (var i = 0; i < Listeners; i++)
            {
                initialPipes.Add(CreatePipeServer());
            }
        }
        catch
        {
            foreach (var pipe in initialPipes) pipe.Dispose();
            cts.Dispose();
            throw;
        }

        _cts = cts;
        foreach (var initialPipe in initialPipes)
        {
            var first = initialPipe;
            _listenerTasks.Add(Task.Run(() => ListenLoopAsync(first, token)));
        }

        WriteFileAtomic(_pipeFile, _pipeName + "\n");
        WriteFileAtomic(_tokenFile, _sessionToken + "\n");
        Log.Info($"调试控制通道已启动：pipe={_pipeName}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TryDelete(_pipeFile);
        TryDelete(_tokenFile);

        if (_cts is { } cts)
        {
            _cts = null;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }

            if (_listenerTasks.Count > 0)
            {
                var snapshot = _listenerTasks.ToArray();
                _ = Task.WhenAll(snapshot).ContinueWith(
                    _ => { try { cts.Dispose(); } catch { } },
                    TaskScheduler.Default);
            }
            else
            {
                cts.Dispose();
            }
        }
    }

    private NamedPipeServerStream CreatePipeServer() => new(
        _pipeName,
        PipeDirection.InOut,
        Listeners,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenLoopAsync(NamedPipeServerStream? initialPipe, CancellationToken cancel)
    {
        var pendingPipe = initialPipe;
        while (!cancel.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = pendingPipe ?? CreatePipeServer();
                pendingPipe = null;
                await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false);
                await HandleClientAsync(pipe, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancel.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                if (error is not (IOException or OperationCanceledException))
                {
                    Log.Error("调试控制通道监听异常", error);
                }
                try { await Task.Delay(250, cancel).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
        if (pendingPipe is not null) await pendingPipe.DisposeAsync().ConfigureAwait(false);
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancel)
    {
        ControlRpcResponse response;
        try
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            readCts.CancelAfter(IoTimeout);
            var line = await ControlPlaneProtocol.ReadLineAsync(pipe, readCts.Token).ConfigureAwait(false);
            var (request, parseError) = ControlPlaneProtocol.ParseRequest(line);
            if (parseError is not null || request is null)
            {
                response = parseError ?? ControlRpcResponse.Failure(null, ControlRpcErrorCodes.InvalidRequest, "Invalid request.");
            }
            else if (!CryptographicOperations.FixedTimeEquals(
                         System.Text.Encoding.UTF8.GetBytes(request.Token ?? ""),
                         System.Text.Encoding.UTF8.GetBytes(_sessionToken)))
            {
                response = ControlRpcResponse.Failure(request.Id, ControlRpcErrorCodes.Unauthorized, "Invalid or missing session token.");
            }
            else
            {
                response = await _handler(request, cancel).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (ObjectDisposedException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Error("调试控制通道请求失败", error);
            response = ControlRpcResponse.Failure(null, ControlRpcErrorCodes.InternalError, error.Message);
        }

        try
        {
            using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            writeCts.CancelAfter(IoTimeout);
            await ControlPlaneProtocol.WriteLineAsync(pipe, ControlPlaneProtocol.FormatResponse(response), writeCts.Token).ConfigureAwait(false);
            await pipe.ReadAsync(new byte[1], writeCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // 客户端主动关闭、服务关闭或超时，忽略即可。
        }
    }

    private static void WriteFileAtomic(string destinationPath, string content)
    {
        var tmp = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, destinationPath, overwrite: true);
    }

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }
}
#endif
