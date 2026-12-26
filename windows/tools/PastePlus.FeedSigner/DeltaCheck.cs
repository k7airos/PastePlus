using System.Net;
using System.Security.Cryptography;
using System.Text;
using PastePlus.Updates;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

/// <summary>
/// 打包后用客户端自己的更新代码、真实的更新包和 Update.exe 走一遍小包更新：
/// 只下载小包，拼出的内容与完整包一致；已下载好的旧版本能补成最新版。不碰更新服务器，也不需要正式私钥。
/// </summary>
internal static class DeltaCheck
{
    public static async Task RunAsync(string feedDirectory, string channel, string updateExe, IReadOnlyList<(string Version, string Package)> bases)
    {
        if (bases.Count == 0) throw new ArgumentException("没有要检查的旧版本");
        var full = VelopackAssetFeed.FromJson(File.ReadAllText(Path.Combine(feedDirectory, $"releases.{channel}.json"))).Assets.Single(asset => asset.Type == VelopackAssetType.Full);
        var contents = PackageContents.Digest(Path.Combine(feedDirectory, full.FileName));
        var index = DeltaIndex.Parse(File.ReadAllBytes(Path.Combine(feedDirectory, DeltaIndex.FileName(channel))));
        foreach (var (version, package) in bases)
        {
            var delta = index.From(SemanticVersion.Parse(version)) ?? throw new InvalidDataException($"索引里没有从 {version} 升级的小包");
            using (var client = new Client(channel, updateExe, installed: version))
            {
                client.AddPackage(package);
                client.Serve(feedDirectory);
                await client.Service.CheckAndDownloadAsync();
                client.Expect(full, contents, delta.Size, $"{version} → {full.Version}");
            }

            // 完整包已下载、还没安装时又出了新版本。
            using (var client = new Client(channel, updateExe, installed: "0.0.1"))
            {
                var waiting = Describe(version, package);
                client.Serve(Path.GetDirectoryName(Path.GetFullPath(package))!, waiting);
                await client.Service.CheckAndDownloadAsync();
                client.Expect(waiting, PackageContents.Digest(package), waiting.Size, $"下载 {version}");
                client.Serve(feedDirectory);
                await client.Service.ReplacePendingAsync();
                client.Expect(full, contents, delta.Size, $"等待安装的 {version} → {full.Version}");
            }
        }
    }

    private static VelopackAsset Describe(string version, string package)
    {
        var bytes = File.ReadAllBytes(package);
        return new VelopackAsset
        {
            PackageId = "PastePlus",
            Version = SemanticVersion.Parse(version),
            Type = VelopackAssetType.Full,
            FileName = Path.GetFileName(package),
            SHA1 = Convert.ToHexString(SHA1.HashData(bytes)),
            SHA256 = Convert.ToHexString(SHA256.HashData(bytes)),
            Size = bytes.LongLength,
        };
    }

    private sealed class Client : HttpMessageHandler, IFileDownloader
    {
        private readonly string _root = Directory.CreateTempSubdirectory("pp-delta-check-").FullName;
        private readonly string _privateKey;
        private readonly string _channel;
        private readonly SignedFeedSource _source;
        private string _directory = "";
        private byte[]? _feed;
        private long _served;

        public Client(string channel, string updateExe, string installed)
        {
            _channel = channel;
            (_privateKey, var publicKey) = FeedSignature.CreateKeyPair();
            Directory.CreateDirectory(Packages);
            // 更新成功后会用新包里的 Update.exe 覆盖它，所以用副本。
            var updater = Path.Combine(_root, Path.GetFileName(updateExe));
            File.Copy(updateExe, updater);
            _source = new SignedFeedSource("http://check.invalid/", publicKey, this, new PackageDownloader(this)) { IncludeBeta = channel.EndsWith("-beta", StringComparison.Ordinal) };
            Service = new UpdateService(new PackageUpdateManager(_source, new TestVelopackLocator("PastePlus", installed, Packages, null, _root, updater, channel)), _source);
        }

        public UpdateService Service { get; }
        private string Packages => Path.Combine(_root, "packages");

        public void AddPackage(string file) => File.Copy(file, Path.Combine(Packages, Path.GetFileName(file)));

        public void Serve(string directory, VelopackAsset? only = null)
        {
            _directory = directory;
            _served = 0;
            _feed = only is null ? null : Encoding.UTF8.GetBytes(
                $$"""{"Assets":[{"PackageId":"PastePlus","Version":"{{only.Version}}","Type":"Full","FileName":"{{only.FileName}}","SHA1":"{{only.SHA1}}","SHA256":"{{only.SHA256}}","Size":{{only.Size}}}]}""");
        }

        public void Expect(VelopackAsset target, string contents, long bytes, string what)
        {
            var state = Service.State;
            if (state.Status != UpdateStatus.ReadyToRestart || state.Version != target.Version.ToString())
                throw new InvalidDataException($"{what}：状态是 {state.Status} {state.Version} {state.Message}");
            var packages = Directory.GetFiles(Packages, "*.nupkg").Select(Path.GetFileName).ToArray();
            if (packages.Length != 1 || packages[0] != target.FileName) throw new InvalidDataException($"{what}：本机的包是 {string.Join("、", packages)}");
            if (_served != bytes) throw new InvalidDataException($"{what}：下载了 {_served} 字节，应为 {bytes}");
            if (PackageContents.Digest(Path.Combine(Packages, target.FileName)) != contents) throw new InvalidDataException($"{what}：内容与完整包不一致");
            Console.WriteLine($"✓ {what}：下载 {bytes / 1048576d:0.0} MB");
        }

        private byte[] Read(string url)
        {
            var name = Path.GetFileName(new Uri(url).AbsolutePath);
            if (name == $"releases.{SignedFeedSource.NormalizeStableChannel(_channel)}.json" && _channel.EndsWith("-beta", StringComparison.Ordinal)) return """{"Assets":[]}"""u8.ToArray();
            if (name == $"releases.{_channel}.json" && _feed is not null) return _feed;
            var file = Path.Combine(_directory, name);
            return File.Exists(file) ? File.ReadAllBytes(file) : throw new HttpRequestException($"没有 {name}", null, HttpStatusCode.NotFound);
        }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30) => Task.FromResult(Read(url));

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30) =>
            Task.FromResult(FeedSignature.Sign(_privateKey, Read(url[..^".sig".Length])));

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default) =>
            throw new NotSupportedException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = Read(request.RequestUri!.ToString());
            _served += body.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Service.Dispose();
                Directory.Delete(_root, recursive: true);
            }
            base.Dispose(disposing);
        }
    }
}
