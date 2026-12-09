using System.IO.Compression;
using System.Net;
using System.Net.Http;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.App.Services;

/// <summary>
/// 离线识别组件的下载与安装。运行时与档位无关、三档共用；模型按档位各装一份。
/// </summary>
/// <remarks>
/// 安装顺序固定为「校验 SHA-256 → 解压到临时目录 → 删旧标记 → 逐个补齐所需文件 → 最后写标记文件」：
/// 既防止第三方镜像篡改原生 DLL，也能确保中途失败不会留下“看起来已装好、实际缺文件”的目录。
/// </remarks>
public sealed class OcrPackInstaller
{
    private static readonly Uri GitHubProbeUri = new("https://github.com");
    private static readonly Lock ClientGate = new();
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    private static readonly Lock MirrorRankGate = new();
    private static readonly TimeSpan MirrorRankTtl = TimeSpan.FromMinutes(5);

    private static HttpClient? _client;
    private static string? _clientProxySignature;
    private static string[]? _rankedPrefixes;
    private static DateTimeOffset _rankedPrefixesAt;

    /// <summary>
    /// 候选镜像前缀（空字符串表示 GitHub 原始地址）。
    /// 所有下载均强制校验固定 SHA-256，校验不过直接丢弃并切换下一个源。
    /// </summary>
    private static readonly string[] SourcePrefixes =
    [
        "https://gh-proxy.com/",
        "https://ghfast.top/",
        "https://ghproxy.net/",
        "",
    ];

    private readonly AppPaths _paths;

    /// <summary>下载进度：完成比例与实测速度（设置页直接显示，用户据此判断是不是卡住了）。</summary>
    public readonly record struct OcrDownloadProgress(double Fraction, double BytesPerSecond, bool Probing = false);

    public OcrPackInstaller(AppPaths paths) => _paths = paths;

    public string DataRoot => _paths.Root;

    public bool RuntimeInstalled => OcrPackLayout.IsCurrentArchitectureSupported && OcrPackLayout.IsInstalled(
        OcrPackLayout.RuntimeDirectory(_paths.Root), OcrPackLayout.RuntimeFiles,
        OcrPackLayout.RuntimeMarker, OcrPackLayout.RuntimeMarkerValue);

    public bool ModelsInstalled(OcrModelVariant variant) => OcrPackLayout.IsInstalled(
        OcrPackLayout.ModelDirectory(_paths.Root, variant), OcrPackLayout.ModelFiles,
        OcrPackLayout.ModelMarker, OcrPackLayout.ModelMarkerValue(variant));

    public bool HasAnyModelsInstalled() => OcrPackLayout.AllVariants.Any(ModelsInstalled);

    public async Task InstallRuntimeAsync(IProgress<OcrDownloadProgress>? progress, CancellationToken token)
    {
        EnsureSupportedArchitecture();
        var target = OcrPackLayout.RuntimeDirectory(_paths.Root);
        // 运行时包里还有 VC 运行库，必须和主 DLL 同目录；api-ms-win-* 等系统组件按白名单排除。
        await InstallAsync(OcrPackLayout.RuntimeUrl, OcrPackLayout.RuntimeSha256, target, OcrPackLayout.RuntimeFiles,
            OcrPackLayout.RuntimeDependencies, OcrPackLayout.RuntimeMarker, OcrPackLayout.RuntimeMarkerValue, progress, token).ConfigureAwait(false);
    }

    public async Task InstallModelsAsync(OcrModelVariant variant, IProgress<OcrDownloadProgress>? progress, CancellationToken token)
    {
        EnsureSupportedArchitecture();
        var target = OcrPackLayout.ModelDirectory(_paths.Root, variant);
        await InstallAsync(OcrPackLayout.ModelUrl(variant), OcrPackLayout.ModelSha256(variant), target, OcrPackLayout.ModelFiles,
            null, OcrPackLayout.ModelMarker, OcrPackLayout.ModelMarkerValue(variant), progress, token).ConfigureAwait(false);
    }

    public void RemoveModels(OcrModelVariant variant)
    {
        DeleteDirectory(OcrPackLayout.ModelDirectory(_paths.Root, variant));
        // 所有模型都删空后顺带清理运行时，避免残留 16 MB 孤立文件。
        if (!HasAnyModelsInstalled()) RemoveRuntime();
    }

    public void RemoveRuntime() => DeleteDirectory(OcrPackLayout.RuntimeDirectory(_paths.Root));

    private static void EnsureSupportedArchitecture()
    {
        if (!OcrPackLayout.IsCurrentArchitectureSupported)
            throw new PlatformNotSupportedException(L("离线 PP-OCRv6 目前仅支持 Windows x64 设备。", "Offline PP-OCRv6 is currently supported on Windows x64 only."));
    }

    /// <summary>
    /// 显式接管代理并随系统代理变化自动刷新：Windows 上 HttpClient 默认不读系统代理（如本地代理端口），
    /// 实测直连与走代理速度差数倍；同时用户中途开关代理也不需要重启程序。
    /// </summary>
    private static HttpClient GetClient()
    {
        var (proxy, signature) = ResolveProxy();
        lock (ClientGate)
        {
            if (_client is not null && string.Equals(_clientProxySignature, signature, StringComparison.Ordinal))
                return _client;
            var handler = new HttpClientHandler();
            if (proxy is not null)
            {
                handler.Proxy = proxy;
                handler.UseProxy = true;
                Log.Info($"离线识别下载使用代理：{signature}");
            }
            else if (_client is not null)
            {
                Log.Info("离线识别下载切换为直连");
            }
            _client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
            _clientProxySignature = signature;
            return _client;
        }
    }

    private static (IWebProxy? Proxy, string Signature) ResolveProxy()
    {
        try
        {
            foreach (var name in new[] { "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy" })
            {
                var value = Environment.GetEnvironmentVariable(name)?.Trim();
                if (!string.IsNullOrWhiteSpace(value)) return (new WebProxy(value), $"env:{value}");
            }
            var system = WebRequest.GetSystemWebProxy();
            if (system is not null && !system.IsBypassed(GitHubProbeUri))
            {
                var uri = system.GetProxy(GitHubProbeUri);
                if (uri is not null) return (system, $"sys:{uri}");
            }
        }
        catch (Exception error)
        {
            // 代理探测失败不该让下载功能整个不可用，退回直连。
            Log.Info($"代理探测失败，改为直连：{error.Message}");
        }
        return (null, "direct");
    }

    private static void DeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // 引擎还占着文件时删不干净；下次启动会重新判定为未安装。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task InstallAsync(string url, string expectedSha256, string targetDirectory, IReadOnlyList<string> requiredFiles,
        IReadOnlyList<string>? optionalFiles, string markerName, string markerValue, IProgress<OcrDownloadProgress>? progress, CancellationToken token)
    {
        await InstallGate.WaitAsync(token).ConfigureAwait(false);
        var workspace = Path.Combine(Path.GetTempPath(), "pasteplus-ocr", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workspace);
            var zip = Path.Combine(workspace, "pack.zip");
            await DownloadAsync(url, expectedSha256, zip, progress, token).ConfigureAwait(false);
            var extract = Path.Combine(workspace, "extract");
            ZipFile.ExtractToDirectory(zip, extract, overwriteFiles: true);

            Directory.CreateDirectory(targetDirectory);
            // 先移除旧标记，防止拷贝中途失败留下“旧标记 + 残缺文件”。
            OcrPackLayout.TryDeleteMarker(targetDirectory, markerName);
            foreach (var name in requiredFiles)
            {
                var source = FindFile(extract, name)
                    ?? throw new InvalidDataException(L($"下载的包里缺少 {name}，可能下载不完整或版本不对。", $"Downloaded archive is missing {name}; the package may be incomplete or mismatched."));
                File.Copy(source, Path.Combine(targetDirectory, name), overwrite: true);
            }
            if (optionalFiles is not null)
            {
                // 同目录的依赖库（VC 运行库）一起带上，否则主 DLL 加载会失败；找不到就跳过，系统里多半也有。
                foreach (var name in optionalFiles)
                {
                    if (FindFile(extract, name) is not { } dependency) continue;
                    var destination = Path.Combine(targetDirectory, name);
                    if (!File.Exists(destination)) File.Copy(dependency, destination);
                }
            }
            OcrPackLayout.WriteMarker(targetDirectory, markerName, markerValue);
        }
        finally
        {
            DeleteDirectory(workspace);
            InstallGate.Release();
        }
    }

    private static string? FindFile(string root, string name)
    {
        foreach (var path in Directory.EnumerateFiles(root, name, SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)) return path;
        }
        return null;
    }

    private static async Task DownloadAsync(string url, string expectedSha256, string destination, IProgress<OcrDownloadProgress>? progress, CancellationToken token)
    {
        var client = GetClient();
        var prefixes = await GetRankedPrefixesAsync(client, url, progress, token).ConfigureAwait(false);
        Exception? last = null;
        foreach (var prefix in prefixes)
        {
            var candidate = prefix + url;
            try
            {
                await DownloadOnceAsync(client, candidate, destination, progress, token).ConfigureAwait(false);
                if (!LooksLikeZip(destination))
                {
                    TryDeleteFile(destination);
                    last = new InvalidDataException(L("下载到的不是有效的 zip 包，可能被代理拦截或网络中断。", "Downloaded file is not a valid zip archive; it may have been intercepted or truncated."));
                    continue;
                }
                if (!OcrPackLayout.VerifySha256(destination, expectedSha256))
                {
                    TryDeleteFile(destination);
                    Log.Warn($"离线识别包 SHA-256 校验失败，已丢弃并切换下一个源：{candidate}");
                    last = new InvalidDataException(L("下载文件完整性校验失败（SHA-256 不匹配）。", "Downloaded file failed integrity verification (SHA-256 mismatch)."));
                    continue;
                }
                return;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException && !token.IsCancellationRequested)
            {
                TryDeleteFile(destination);
                last = error;
            }
        }
        // 全部失败时清除测速缓存，下次重试重新测速。
        InvalidatePrefixCache();
        throw new InvalidOperationException(
            L($"下载失败：{last?.Message ?? "所有下载地址都不可用"}", $"Download failed: {last?.Message ?? "No download source available"}"),
            last);
    }

    /// <summary>并发测速所有候选源（最多 1.5 秒），按实测速度排队并在短时间内复用排序。</summary>
    private static async Task<string[]> GetRankedPrefixesAsync(HttpClient client, string url, IProgress<OcrDownloadProgress>? progress, CancellationToken token)
    {
        lock (MirrorRankGate)
        {
            if (_rankedPrefixes is not null && DateTimeOffset.UtcNow - _rankedPrefixesAt < MirrorRankTtl)
                return _rankedPrefixes;
        }

        progress?.Report(new OcrDownloadProgress(0, 0, Probing: true));
        var tasks = SourcePrefixes.Select(prefix => ProbeSpeedAsync(client, prefix, url, token)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var fast = results.Where(item => item.Speed > 0).OrderByDescending(item => item.Speed).Select(item => item.Prefix).ToList();
        // 未测出速度的源保留在末尾作兜底，避免瞬时抖动把官方源彻底剔除。
        foreach (var prefix in SourcePrefixes)
        {
            if (!fast.Contains(prefix, StringComparer.Ordinal)) fast.Add(prefix);
        }
        var ranked = fast.ToArray();
        lock (MirrorRankGate)
        {
            _rankedPrefixes = ranked;
            _rankedPrefixesAt = DateTimeOffset.UtcNow;
        }
        return ranked;
    }

    private static void InvalidatePrefixCache()
    {
        lock (MirrorRankGate)
        {
            _rankedPrefixes = null;
        }
    }

    private static async Task<(string Prefix, double Speed)> ProbeSpeedAsync(HttpClient client, string prefix, string url, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
            using var response = await client.GetAsync(prefix + url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return (prefix, 0);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            long received = 0;
            var started = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (received < 256 * 1024 && started.Elapsed < TimeSpan.FromMilliseconds(1500))
                {
                    var read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    received += read;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // 测速阶段到点截断属正常，按已读字节计速。
            }
            started.Stop();
            return received > 0 ? (prefix, received / Math.Max(started.Elapsed.TotalSeconds, 0.001)) : (prefix, 0);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException && !token.IsCancellationRequested)
        {
            return (prefix, 0);
        }
    }

    private static async Task DownloadOnceAsync(HttpClient client, string url, string destination, IProgress<OcrDownloadProgress>? progress, CancellationToken token)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var target = File.Create(destination);
        var buffer = new byte[81920];
        long received = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sinceReport = 0L;
        while (true)
        {
            var read = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0) break;
            await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            received += read;
            sinceReport += read;
            // 每 256 KB 报一次，够平滑也不至于每秒刷几百次界面。
            if (sinceReport >= 256 * 1024 || (total > 0 && received == total))
            {
                sinceReport = 0;
                var seconds = Math.Max(clock.Elapsed.TotalSeconds, 0.001);
                progress?.Report(new OcrDownloadProgress(total > 0 ? Math.Clamp((double)received / total, 0, 1) : 0, received / seconds));
            }
        }
        progress?.Report(new OcrDownloadProgress(1, received / Math.Max(clock.Elapsed.TotalSeconds, 0.001)));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>错误页、代理返回的 HTML 都很小；zip 头部两个位置都查一遍，避免把半截文件当成品。</summary>
    private static bool LooksLikeZip(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < 1024 * 1024) return false;
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[4];
        if (stream.Read(head) != 4) return false;
        if (head[0] != (byte)'P' || head[1] != (byte)'K') return false;
        var tailLength = (int)Math.Min(info.Length, 66_000);
        stream.Seek(-tailLength, SeekOrigin.End);
        var tail = new byte[tailLength];
        var read = stream.Read(tail, 0, tailLength);
        for (var index = 0; index + 3 < read; index++)
        {
            if (tail[index] == 'P' && tail[index + 1] == 'K' && tail[index + 2] == 5 && tail[index + 3] == 6) return true;
        }
        return false;
    }
}
