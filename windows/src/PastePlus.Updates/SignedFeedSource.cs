using System.Net;
using System.Text;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace PastePlus.Updates;

public sealed class FeedSignatureException(string message) : Exception(message);

/// <summary>
/// Velopack 的自定义更新源：先下载索引和签名并验签，通过后才把索引交给 Velopack；
/// 安装包用 <see cref="PackageDownloader"/> 下载（无数据超时、断点续传、字节级进度），下载完由 Velopack 校验 SHA256。
/// </summary>
public sealed class SignedFeedSource : IUpdateSource, IDisposable
{
    private readonly string _baseUrl;
    private readonly string _publicKey;
    private readonly IFileDownloader _downloader;
    private readonly PackageDownloader _packages;
    private readonly bool _ownsPackages;
    private volatile bool _includeBeta;

    public SignedFeedSource(string baseUrl, string publicKey, IFileDownloader? downloader = null, PackageDownloader? packages = null)
    {
        _baseUrl = baseUrl.TrimEnd('/') + "/";
        _publicKey = publicKey;
        _downloader = downloader ?? new HttpClientFileDownloader();
        _ownsPackages = packages is null;
        _packages = packages ?? new PackageDownloader();
    }

    /// <summary>为 true 时同时拉取并验签 <c>releases.{channel}-beta.json</c>，合并到更新候选里。</summary>
    public bool IncludeBeta
    {
        get => _includeBeta;
        set => _includeBeta = value;
    }

    /// <summary>安装包下载进度（后台线程，约每 250ms 一次）。</summary>
    public event Action<DownloadProgress>? DownloadProgressChanged;

    /// <summary>把 <c>win-beta</c> 规范化回基础稳定通道 <c>win</c>，确保 Beta 用户关闭开关后能回到稳定轨。</summary>
    public static string NormalizeStableChannel(string channel)
    {
        const string betaSuffix = "-beta";
        if (channel.EndsWith(betaSuffix, StringComparison.OrdinalIgnoreCase) && channel.Length > betaSuffix.Length)
        {
            return channel[..^betaSuffix.Length];
        }
        return channel;
    }

    public async Task<VelopackAssetFeed> GetReleaseFeed(
        IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocal = null)
    {
        var stableChannel = NormalizeStableChannel(channel);
        var stableFeed = await DownloadVerifiedFeedAsync(logger, stableChannel);
        if (!_includeBeta)
        {
            return stableFeed;
        }

        var betaChannel = $"{stableChannel}-beta";
        var betaFeed = await TryDownloadVerifiedBetaFeedAsync(logger, betaChannel);
        if (betaFeed is null || betaFeed.Assets.Length == 0)
        {
            return stableFeed;
        }

        var merged = new List<VelopackAsset>(stableFeed.Assets.Length + betaFeed.Assets.Length);
        var seen = new HashSet<(string Version, VelopackAssetType Type, string FileName)>();
        foreach (var asset in stableFeed.Assets)
        {
            if (seen.Add((asset.Version.ToString(), asset.Type, asset.FileName)))
                merged.Add(asset);
        }
        foreach (var asset in betaFeed.Assets)
        {
            if (seen.Add((asset.Version.ToString(), asset.Type, asset.FileName)))
                merged.Add(asset);
        }
        return new VelopackAssetFeed { Assets = [.. merged] };
    }

    private async Task<VelopackAssetFeed> DownloadVerifiedFeedAsync(IVelopackLogger logger, string channel)
    {
        var feedUrl = $"{_baseUrl}releases.{channel}.json";
        logger.Info($"下载更新索引 {feedUrl}");
        var feed = await _downloader.DownloadBytes(feedUrl);
        return await VerifyAndParseFeedAsync(feedUrl, feed);
    }

    private async Task<VelopackAssetFeed?> TryDownloadVerifiedBetaFeedAsync(IVelopackLogger logger, string betaChannel)
    {
        var feedUrl = $"{_baseUrl}releases.{betaChannel}.json";
        logger.Info($"下载 Beta 更新索引 {feedUrl}");
        byte[] feed;
        try
        {
            feed = await _downloader.DownloadBytes(feedUrl);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound
            || (ex.StatusCode is null && ex.Message.Contains("404", StringComparison.Ordinal)))
        {
            logger.Info($"未找到 Beta 更新索引（404），保持稳定通道：{feedUrl}");
            return null;
        }
        return await VerifyAndParseFeedAsync(feedUrl, feed);
    }

    private async Task<VelopackAssetFeed> VerifyAndParseFeedAsync(string feedUrl, byte[] feed)
    {
        var signature = await _downloader.DownloadString(feedUrl + ".sig");
        if (!FeedSignature.Verify(_publicKey, feed, signature))
        {
            throw new FeedSignatureException(L("更新索引签名校验失败，已拒绝本次更新。", "Update feed signature verification failed. The update was rejected."));
        }
        return VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(feed));
    }

    public Task DownloadReleaseEntry(
        IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
    {
        // FileName 一般是相对索引的文件名；写成完整地址时（如放到 CDN）直接用它。
        var url = new Uri(new Uri(_baseUrl), releaseEntry.FileName);
        logger.Info($"下载更新包 {url}");
        return _packages.DownloadAsync(url, localFile, releaseEntry.Size, report =>
        {
            progress(report.Percent);
            DownloadProgressChanged?.Invoke(report);
        }, cancelToken);
    }

    public void Dispose()
    {
        if (_ownsPackages) _packages.Dispose();
    }
}
