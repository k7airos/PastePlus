using System.Net;
using System.Text;
using PastePlus.Updates;
using Velopack.Logging;
using Velopack.Sources;

namespace PastePlus.Tests;

public class SignedFeedSourceTests
{
    private const string Feed = """{"Assets":[{"PackageId":"PastePlus","Version":"0.1.1","Type":"Full","FileName":"PastePlus-0.1.1-full.nupkg","SHA256":"abc","Size":1}]}""";

    [Fact]
    public async Task AcceptsCorrectlySignedFeed()
    {
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        var downloader = new FakeDownloader(Feed, FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed)));
        var source = new SignedFeedSource("https://example.com/updates", publicKey, downloader);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win");

        Assert.Equal("https://example.com/updates/releases.win.json", downloader.RequestedFeed);
        Assert.Equal("0.1.1", Assert.Single(feed.Assets).Version.ToString());
    }

    [Fact]
    public async Task RejectsTamperedFeed()
    {
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        var signature = FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed));
        var downloader = new FakeDownloader(Feed.Replace("abc", "evil"), signature);
        var source = new SignedFeedSource("https://example.com/updates", publicKey, downloader);

        await Assert.ThrowsAsync<FeedSignatureException>(() => source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win"));
    }

    [Fact]
    public void RejectsSignatureFromAnotherKey()
    {
        var (otherPrivate, _) = FeedSignature.CreateKeyPair();
        var (_, publicKey) = FeedSignature.CreateKeyPair();
        var bytes = Encoding.UTF8.GetBytes(Feed);

        Assert.False(FeedSignature.Verify(publicKey, bytes, FeedSignature.Sign(otherPrivate, bytes)));
        Assert.False(FeedSignature.Verify(publicKey, bytes, "not base64!"));
        Assert.False(FeedSignature.Verify(publicKey, bytes, Convert.ToBase64String(new byte[10])));
    }

    [Fact]
    public void MatchesRfc8032TestVector()
    {
        // RFC 8032 §7.1 TEST 1：密钥是 32 字节原始私钥种子 / 公钥，换签名库后已生成的密钥仍然可用。
        var privateKey = Convert.ToBase64String(Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60"));
        var publicKey = Convert.ToBase64String(Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a"));
        var signature = Convert.ToBase64String(Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"));

        Assert.Equal(signature, FeedSignature.Sign(privateKey, []));
        Assert.True(FeedSignature.Verify(publicKey, [], signature));
    }

    [Fact]
    public async Task StableOnlyDoesNotFetchBetaFeedEvenWhenChannelIsWinBeta()
    {
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        var downloader = new MultiFeedDownloader(new Dictionary<string, (byte[] Body, string Sig)>
        {
            ["https://example.com/updates/releases.win.json"] = (
                Encoding.UTF8.GetBytes(Feed),
                FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed))),
        });
        var source = new SignedFeedSource("https://example.com/updates", publicKey, downloader)
        {
            IncludeBeta = false,
        };

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win-beta");

        Assert.Equal(["https://example.com/updates/releases.win.json", "https://example.com/updates/releases.win.json.sig"], downloader.RequestedUrls);
        Assert.Equal("0.1.1", Assert.Single(feed.Assets).Version.ToString());
    }

    [Fact]
    public async Task IncludeBetaMergesVerifiedStableAndBetaFeeds()
    {
        const string betaFeedJson = """{"Assets":[{"PackageId":"PastePlus","Version":"0.2.0-beta.1","Type":"Full","FileName":"PastePlus-0.2.0-beta.1-full.nupkg","SHA256":"def","Size":2}]}""";
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        var downloader = new MultiFeedDownloader(new Dictionary<string, (byte[] Body, string Sig)>
        {
            ["https://example.com/updates/releases.win.json"] = (
                Encoding.UTF8.GetBytes(Feed),
                FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed))),
            ["https://example.com/updates/releases.win-beta.json"] = (
                Encoding.UTF8.GetBytes(betaFeedJson),
                FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(betaFeedJson))),
        });
        var source = new SignedFeedSource("https://example.com/updates", publicKey, downloader)
        {
            IncludeBeta = true,
        };

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win");

        Assert.Equal(2, feed.Assets.Length);
        Assert.Contains(feed.Assets, a => a.Version.ToString() == "0.1.1");
        Assert.Contains(feed.Assets, a => a.Version.ToString() == "0.2.0-beta.1");
    }

    [Fact]
    public async Task IncludeBetaIgnoresMissingBetaFeed404()
    {
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        var downloader = new MultiFeedDownloader(new Dictionary<string, (byte[] Body, string Sig)>
        {
            ["https://example.com/updates/releases.win.json"] = (
                Encoding.UTF8.GetBytes(Feed),
                FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed))),
        });
        var source = new SignedFeedSource("https://example.com/updates", publicKey, downloader)
        {
            IncludeBeta = true,
        };

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win-beta");

        Assert.Equal("0.1.1", Assert.Single(feed.Assets).Version.ToString());
    }

    [Fact]
    public async Task IncludeBetaRejectsTamperedOrUnsignedBetaFeed()
    {
        const string betaFeedJson = """{"Assets":[{"PackageId":"PastePlus","Version":"0.2.0-beta.1","Type":"Full","FileName":"PastePlus-0.2.0-beta.1-full.nupkg","SHA256":"def","Size":2}]}""";
        var (privateKey, publicKey) = FeedSignature.CreateKeyPair();
        var (otherPrivate, _) = FeedSignature.CreateKeyPair();

        var tamperedDownloader = new MultiFeedDownloader(new Dictionary<string, (byte[] Body, string Sig)>
        {
            ["https://example.com/updates/releases.win.json"] = (
                Encoding.UTF8.GetBytes(Feed),
                FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed))),
            ["https://example.com/updates/releases.win-beta.json"] = (
                Encoding.UTF8.GetBytes(betaFeedJson),
                FeedSignature.Sign(otherPrivate, Encoding.UTF8.GetBytes(betaFeedJson))),
        });
        var tamperedSource = new SignedFeedSource("https://example.com/updates", publicKey, tamperedDownloader) { IncludeBeta = true };

        await Assert.ThrowsAsync<FeedSignatureException>(() => tamperedSource.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win"));

        var missingSigDownloader = new MultiFeedDownloader(new Dictionary<string, (byte[] Body, string Sig)>
        {
            ["https://example.com/updates/releases.win.json"] = (
                Encoding.UTF8.GetBytes(Feed),
                FeedSignature.Sign(privateKey, Encoding.UTF8.GetBytes(Feed))),
            ["https://example.com/updates/releases.win-beta.json"] = (
                Encoding.UTF8.GetBytes(betaFeedJson),
                ""),
        }, omitEmptySig: true);
        var missingSigSource = new SignedFeedSource("https://example.com/updates", publicKey, missingSigDownloader) { IncludeBeta = true };

        await Assert.ThrowsAsync<HttpRequestException>(() => missingSigSource.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win"));
    }

    private sealed class FakeDownloader(string feed, string signature) : IFileDownloader
    {
        public string? RequestedFeed { get; private set; }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            RequestedFeed = url;
            return Task.FromResult(Encoding.UTF8.GetBytes(feed));
        }

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30) =>
            Task.FromResult(url.EndsWith(".sig") ? signature : feed);

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class MultiFeedDownloader(
        Dictionary<string, (byte[] Body, string Sig)> feeds,
        bool omitEmptySig = false) : IFileDownloader
    {
        public List<string> RequestedUrls { get; } = [];

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            RequestedUrls.Add(url);
            if (feeds.TryGetValue(url, out var entry))
                return Task.FromResult(entry.Body);
            throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound);
        }

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            RequestedUrls.Add(url);
            if (url.EndsWith(".sig", StringComparison.Ordinal))
            {
                var feedUrl = url[..^4];
                if (feeds.TryGetValue(feedUrl, out var entry) && !(omitEmptySig && string.IsNullOrEmpty(entry.Sig)))
                    return Task.FromResult(entry.Sig);
            }
            throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound);
        }

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default) =>
            throw new NotSupportedException();
    }
}
