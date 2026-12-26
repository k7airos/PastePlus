using System.IO.Compression;
using System.Net;
using System.Text;
using PastePlus.Updates;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace PastePlus.Tests;

public sealed class DeltaUpdateTests : IDisposable
{
    private const string BaseUrl = "https://example.com/updates/";
    private readonly string _packages = Directory.CreateTempSubdirectory("pp-delta-").FullName;
    private readonly (string PrivateKey, string PublicKey) _keys = FeedSignature.CreateKeyPair();

    public void Dispose() => Directory.Delete(_packages, recursive: true);

    [Fact]
    public async Task OffersOnlyTheDeltaThatStartsAtTheLocalPackage()
    {
        var files = new FeedFiles(_keys.PrivateKey);
        files.Add("releases.win.json", Feed("0.3.0"));
        files.Add("releases.win.deltas.json", Index("0.3.0", "0.2.0", "0.1.0"));
        var source = Source(files);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, Full("0.1.0"));
        var delta = Assert.Single(feed.Assets, asset => asset.Type == VelopackAssetType.Delta);
        Assert.Equal("PastePlus-0.3.0-from-0.1.0-delta.nupkg", delta.FileName);
        Assert.Equal("0.3.0", delta.Version.ToString());

        // 起点不在索引里、本机没有完整包：只给完整包。
        foreach (var local in new[] { Full("0.1.5"), null })
        {
            feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, local);
            Assert.Equal(VelopackAssetType.Full, Assert.Single(feed.Assets).Type);
        }

        // 已是最新版：不多请求一次小包索引。
        files.Requested.Clear();
        await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, Full("0.3.0"));
        Assert.DoesNotContain(files.Requested, name => name.Contains("deltas"));
    }

    [Fact]
    public async Task FallsBackToFullWhenDeltaIndexIsMissingStaleBrokenOrTampered()
    {
        var (otherKey, _) = FeedSignature.CreateKeyPair();
        var evil = Index("0.3.0", "0.2.0").Replace("PastePlus-0.3.0-from-0.2.0-delta.nupkg", "../evil.nupkg");
        foreach (var (index, key) in new[]
                 {
                     ((string?)null, _keys.PrivateKey), (Index("0.2.9", "0.2.0"), _keys.PrivateKey), ("{", _keys.PrivateKey),
                     (evil, _keys.PrivateKey), (Index("0.3.0", "0.2.0"), otherKey),
                 })
        {
            var files = new FeedFiles(_keys.PrivateKey);
            files.Add("releases.win.json", Feed("0.3.0"));
            if (index is not null) files.Add("releases.win.deltas.json", index, key);
            var feed = await Source(files).GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, Full("0.2.0"));
            Assert.Equal(VelopackAssetType.Full, Assert.Single(feed.Assets).Type);
        }
    }

    [Fact]
    public async Task IgnoresDeltasInTheMainFeedAndUsesTheBetaIndexForBetaVersions()
    {
        var files = new FeedFiles(_keys.PrivateKey);
        files.Add("releases.win.json", Feed("0.3.0", """,{"PackageId":"PastePlus","Version":"0.3.0","Type":"Delta","FileName":"chain-delta.nupkg","SHA256":"x","Size":1}"""));
        files.Add("releases.win-beta.json", Feed("0.4.0-beta.1"));
        files.Add("releases.win-beta.deltas.json", Index("0.4.0-beta.1", "0.3.0"));
        var source = Source(files);

        var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, Full("0.2.0"));
        Assert.Equal(VelopackAssetType.Full, Assert.Single(feed.Assets).Type);

        source.IncludeBeta = true;
        feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, Full("0.3.0"));
        Assert.Equal("PastePlus-0.4.0-beta.1-from-0.3.0-delta.nupkg", Assert.Single(feed.Assets, asset => asset.Type == VelopackAssetType.Delta).FileName);
    }

    [Fact]
    public async Task PatchedPackageMustMatchThePublishedContents()
    {
        var published = Package("published.zip", ("lib/app/PastePlus.exe", "new"), ("lib/app/a.dll", "same"));
        // 顺序、分隔符、lib 以外的文件不影响；内容、文件多少都要对上。
        var rebuilt = Package("rebuilt.zip", ("lib\\app\\a.dll", "same"), ("lib/app/PastePlus.exe", "new"), ("other.xml", "x"));
        var mixed = Package("mixed.zip", ("lib/app/PastePlus.exe", "new"), ("lib/app/a.dll", "old"));
        var extra = Package("extra.zip", ("lib/app/PastePlus.exe", "new"), ("lib/app/a.dll", "same"), ("lib/app/b.dll", "left over"));
        Assert.Equal(PackageContents.Digest(published), PackageContents.Digest(rebuilt));

        var files = new FeedFiles(_keys.PrivateKey);
        files.Add("releases.win.json", Feed("0.3.0"));
        files.Add("releases.win.deltas.json", Index("0.3.0", PackageContents.Digest(published), ["0.2.0"]));
        var source = Source(files);
        var manager = new PackageUpdateManager(source, Locator());
        Assert.Throws<InvalidDataException>(() => manager.VerifyPatched(Full("0.3.0"), rebuilt));

        await source.GetReleaseFeed(NullVelopackLogger.Instance, "PastePlus", "win", null, Full("0.2.0"));
        manager.VerifyPatched(Full("0.3.0"), rebuilt);
        Assert.Throws<InvalidDataException>(() => manager.VerifyPatched(Full("0.3.0"), mixed));
        Assert.Throws<InvalidDataException>(() => manager.VerifyPatched(Full("0.3.0"), extra));
        Assert.Throws<InvalidDataException>(() => manager.VerifyPatched(Full("0.3.1"), rebuilt));
    }

    [Fact]
    public void IndexCreatedWhenPackagingIsReadableByTheClient()
    {
        var file = Path.Combine(_packages, "PastePlus-0.3.0-from-0.2.0-delta.nupkg");
        File.WriteAllText(file, "delta");
        var index = DeltaIndex.Parse(DeltaIndex.Create("PastePlus", "0.3.0", "ABC", [("0.2.0", file)]));
        Assert.Equal("ABC", index.Contents);
        var delta = index.From(SemanticVersion.Parse("0.2.0"))!;
        Assert.Equal((5, "PastePlus", VelopackAssetType.Delta), ((int)delta.Size, delta.PackageId, delta.Type));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("delta"u8)), delta.SHA256);
        Assert.Null(index.From(SemanticVersion.Parse("0.1.0")));
    }

    [Fact]
    public void FailedDownloadKeepsTheWaitingPackage()
    {
        var waiting = Touch("PastePlus-0.2.0-full.nupkg");
        var delta = Touch("PastePlus-0.3.0-from-0.2.0-delta.nupkg");
        var manager = new CleaningManager(Source(new FeedFiles(_keys.PrivateKey)), Locator());

        manager.Clean(Path.Combine(_packages, "PastePlus-0.3.0-full.nupkg")); // 没下载成功，文件不存在
        Assert.True(File.Exists(waiting));
        Assert.False(File.Exists(delta));

        var next = Touch("PastePlus-0.3.0-full.nupkg");
        manager.Pending = Full("0.2.0");
        manager.Clean(next);
        Assert.True(File.Exists(waiting) && File.Exists(next));

        manager.Pending = null;
        manager.Clean(next);
        Assert.False(File.Exists(waiting));
        Assert.True(File.Exists(next));
    }

    [Fact]
    public async Task WaitingVersionIsReplacedOnlyWhenASmallPackageExists()
    {
        var manager = new FakeManager(Source(new FeedFiles(_keys.PrivateKey)), Locator());
        using var service = new UpdateService(manager);
        manager.Next = Update("0.2.0", delta: false);
        await service.CheckAndDownloadAsync();
        Assert.Equal((UpdateStatus.ReadyToRestart, "0.2.0"), (service.State.Status, service.State.Version));
        var states = new List<UpdateStatus>();
        service.StateChanged += (_, state) => states.Add(state.Status);

        // 同一版本、只有完整包、关了自动安装：都不动。
        await service.ReplacePendingAsync();
        manager.Next = Update("0.3.0", delta: false);
        await service.ReplacePendingAsync();
        manager.Next = Update("0.3.0", delta: true);
        service.AutomaticInstall = false;
        await service.ReplacePendingAsync();
        Assert.Equal(["0.2.0"], manager.Downloaded);
        Assert.Empty(states);

        // 有小包但下载失败：仍是原来那一版，也没有删它。
        service.AutomaticInstall = true;
        manager.Fail = true;
        await service.ReplacePendingAsync();
        Assert.Equal((UpdateStatus.ReadyToRestart, "0.2.0"), (service.State.Status, service.State.Version));
        Assert.Empty(manager.Discarded);

        manager.Fail = false;
        await service.ReplacePendingAsync();
        Assert.Equal("0.3.0", service.State.Version);
        Assert.Equal([UpdateStatus.ReadyToRestart], states);
        Assert.Equal(["0.2.0"], manager.Discarded);
        Assert.Equal("0.2.0", manager.PendingWhileDownloading);
        Assert.Null(manager.Pending);
    }

    [Fact]
    public async Task WaitingVersionIsNotReplacedOnceInstallationHasStarted()
    {
        var manager = new FakeManager(Source(new FeedFiles(_keys.PrivateKey)), Locator()) { Next = Update("0.2.0", delta: false) };
        using var service = new UpdateService(manager);
        await service.CheckAndDownloadAsync();

        manager.Next = Update("0.3.0", delta: true);
        Assert.Equal("0.2.0", service.TakePendingForInstall()?.TargetFullRelease.Version.ToString());
        await service.ReplacePendingAsync();
        Assert.Empty(manager.Discarded);
        Assert.Equal("0.2.0", service.State.Version);
        Assert.Equal("0.2.0", service.TakePendingForInstall()?.TargetFullRelease.Version.ToString());
    }

    private SignedFeedSource Source(FeedFiles files) => new(BaseUrl, _keys.PublicKey, files);

    private TestVelopackLocator Locator() => new("PastePlus", "0.1.0", _packages, null, _packages, null);

    private string Touch(string name)
    {
        var file = Path.Combine(_packages, name);
        File.WriteAllText(file, name);
        return file;
    }

    private string Package(string name, params (string Name, string Text)[] entries)
    {
        var file = Path.Combine(_packages, name);
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return file;
    }

    private static VelopackAsset Full(string version) => new()
    {
        PackageId = "PastePlus", Version = SemanticVersion.Parse(version), Type = VelopackAssetType.Full, FileName = $"PastePlus-{version}-full.nupkg", Size = 1000,
    };

    private static UpdateInfo Update(string version, bool delta) => delta
        ? new UpdateInfo(Full(version), false, Full("0.2.0"), [new VelopackAsset { Type = VelopackAssetType.Delta, Version = SemanticVersion.Parse(version), FileName = "d-delta.nupkg" }])
        : new UpdateInfo(Full(version), false);

    private static string Feed(string version, string more = "") =>
        $$"""{"Assets":[{"PackageId":"PastePlus","Version":"{{version}}","Type":"Full","FileName":"PastePlus-{{version}}-full.nupkg","SHA256":"abc","Size":1000}{{more}}]}""";

    private static string Index(string version, params string[] from) => Index(version, "ABC", from);

    private static string Index(string version, string contents, string[] from) =>
        $$"""{"PackageId":"PastePlus","Version":"{{version}}","Contents":"{{contents}}","Deltas":[{{string.Join(",", from.Select(old =>
            $$"""{"From":"{{old}}","FileName":"PastePlus-{{version}}-from-{{old}}-delta.nupkg","SHA1":"a","SHA256":"b","Size":10}"""))}}]}""";

    private sealed class CleaningManager(SignedFeedSource source, IVelopackLocator locator) : PackageUpdateManager(source, locator)
    {
        public void Clean(string? keep) => CleanPackagesExcept(keep);
    }

    private sealed class FakeManager(SignedFeedSource source, IVelopackLocator locator) : PackageUpdateManager(source, locator)
    {
        public UpdateInfo? Next { get; set; }
        public bool Fail { get; set; }
        public List<string> Downloaded { get; } = [];
        public List<string> Discarded { get; } = [];
        public string? PendingWhileDownloading { get; private set; }

        public override Task<UpdateInfo?> CheckForUpdatesAsync() => Task.FromResult(Next);

        public override Task DownloadUpdatesAsync(UpdateInfo updates, Action<int>? progress = null, CancellationToken cancelToken = default)
        {
            if (Fail) throw new HttpRequestException("offline");
            PendingWhileDownloading = Pending?.Version.ToString();
            Downloaded.Add(updates.TargetFullRelease.Version.ToString());
            return Task.CompletedTask;
        }

        public override void Discard(VelopackAsset asset) => Discarded.Add(asset.Version.ToString());
    }

    private sealed class FeedFiles(string privateKey) : IFileDownloader
    {
        private readonly Dictionary<string, (byte[] Body, string Signature)> _files = [];
        public List<string> Requested { get; } = [];

        public void Add(string name, string body, string? key = null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            _files[BaseUrl + name] = (bytes, FeedSignature.Sign(key ?? privateKey, bytes));
        }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30) => Task.FromResult(Find(url).Body);

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30) => Task.FromResult(Find(url[..^".sig".Length]).Signature);

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default) =>
            throw new NotSupportedException();

        private (byte[] Body, string Signature) Find(string url)
        {
            Requested.Add(url);
            return _files.TryGetValue(url, out var file) ? file : throw new HttpRequestException("Not found", null, HttpStatusCode.NotFound);
        }
    }
}
