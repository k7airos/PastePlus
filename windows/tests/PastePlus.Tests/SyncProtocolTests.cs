using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PastePlus.Sync;

namespace PastePlus.Tests;

/// <summary>协议各层对篡改、越界和残缺内容的处理。两端结果一致的部分见 <see cref="SyncVectorTests"/>。</summary>
public class SyncProtocolTests
{
    private static void Rejects(SyncError expected, Action action) => Assert.Equal(expected, Assert.Throws<SyncException>(action).Error);

    [Fact]
    public void HandshakeRejectsStrangersAndTampering()
    {
        var keys = SyncSpaceKey.Create().LinkKeys;
        SyncHandshake Side(bool isInitiator, byte[][]? with) => new(isInitiator, with, SyncDeviceIdentity.Create().PrivateKey);
        // 不是同一空间的设备，第一条消息就解不开，不需要回复任何东西。
        foreach (var wrong in new[] { SyncSpaceKey.Create().LinkKeys, null })
        {
            var first = Side(true, wrong).Write();
            Rejects(SyncError.AuthenticationFailed, () => Side(false, keys).Read(first));
        }
        var (a, b) = (Side(true, keys), Side(false, keys));
        b.Read(a.Write());
        var second = b.Write();
        second[40] ^= 1;
        Rejects(SyncError.AuthenticationFailed, () => a.Read(second));
        Rejects(SyncError.Malformed, () => b.Write());
    }

    [Fact]
    public void EnvelopeRejectsTamperingAndOversizedContent()
    {
        var key = SyncSpaceKey.Create().EnvelopeKey;
        var header = SyncEnvelopeHeader.Create("0011223344556677", "a1b2c3d4e5f60718");
        byte[] Seal(byte[] body) => SyncEnvelope.Seal(header, "{}"u8.ToArray(), body, key);
        // 压不动的数据要按原样发送，对方不能收到空内容。
        var noise = RandomNumberGenerator.GetBytes(100_000);
        var sealedNoise = Seal(noise);
        Assert.Equal(noise, SyncEnvelope.Open(sealedNoise, key).Body);
        foreach (var index in new[] { 5, 20, 60, sealedNoise.Length - 1 })
        {
            var broken = sealedNoise.ToArray();
            broken[index] ^= 1;
            Assert.Throws<SyncException>(() => SyncEnvelope.Open(broken, key));
        }
        // 从任何一处截断都不能出别的错。
        foreach (var length in Enumerable.Range(0, 200).Append(sealedNoise.Length - 1)) Assert.Throws<SyncException>(() => SyncEnvelope.Open(sealedNoise.AsSpan(0, length), key));
        Rejects(SyncError.AuthenticationFailed, () => SyncEnvelope.Open(sealedNoise, SyncSpaceKey.Create().EnvelopeKey));
        Rejects(SyncError.TooLarge, () => Seal(new byte[SyncProtocol.MaximumMessage]));
        var future = SyncEnvelope.Seal(header with { V = 2 }, "{}"u8.ToArray(), [], key);
        var error = Assert.Throws<SyncException>(() => SyncEnvelope.Open(future, key));
        Assert.Equal((SyncError.UnsupportedVersion, 2), (error.Error, error.Version));
        // 短文字不暴露长度。
        Assert.Equal(Seal("a"u8.ToArray()).Length, Seal("一段稍长的文字"u8.ToArray()).Length);
    }

    [Fact]
    public void ChunksAreBoundToTheirPlace()
    {
        var content = RandomNumberGenerator.GetBytes(SyncProtocol.ChunkSize * 2 + 5);
        var blob = SyncBlobReference.Create(content.Length);
        Assert.Equal(3, blob.ChunkCount);
        var chunks = Enumerable.Range(0, 3).Select(index =>
        {
            var (start, length) = blob.ChunkRange(index);
            byte[] data = [.. new byte[SyncCipher.NonceSize], .. content.AsSpan((int)start, length), .. new byte[SyncCipher.TagSize]];
            SyncBlobCipher.SealInPlace(data, index, blob);
            return data;
        }).ToList();
        Assert.Equal(content, chunks.SelectMany((chunk, index) => SyncBlobCipher.OpenInPlace(chunk.ToArray(), index, blob).ToArray()).ToArray());
        Rejects(SyncError.AuthenticationFailed, () => SyncBlobCipher.OpenInPlace(chunks[1].ToArray(), 0, blob));
        Rejects(SyncError.AuthenticationFailed, () => SyncBlobCipher.OpenInPlace(chunks[0].ToArray(), 0, blob with { Size = blob.Size + 1 }));
        Rejects(SyncError.AuthenticationFailed, () => SyncBlobCipher.OpenInPlace(new byte[27], 0, blob));
        foreach (var index in new[] { -1, 3 }) Rejects(SyncError.Malformed, () => SyncBlobCipher.OpenInPlace(chunks[0].ToArray(), index, blob));
    }

    [Fact]
    public void LinksCannotEscape()
    {
        static bool Inside(params (string Path, string Target)[] links) =>
            SyncFileNameResolver.LinksStayInside(links.ToDictionary(link => link.Path, link => link.Target));

        Assert.True(Inside(("X.framework/Versions/Current", "A"), ("X.framework/X", "Versions/Current/X")));
        Assert.True(Inside(("d/a/b", "../c")));
        foreach (var target in new[] { "/etc/passwd", "../../x", "", "a/../../.." }) Assert.False(Inside(("d/link", target)), target);
        Assert.False(Inside(("link", "file")), "最外层的链接没有可以依附的文件夹");
        // 单看每一条都没有越界，串起来就绕到外面了。
        Assert.True(Inside(("d/a/b/up", "../..")));
        Assert.False(Inside(("d/a/b/up", "../.."), ("d/a/b/out", "up/..")));
        Assert.False(Inside(("d/x", "y"), ("d/y", "x")), "互相指向的链接");
    }

    [Fact]
    public void OnlyNearbyNetworksAreAccepted()
    {
        SyncAddress.Interface[] home = [new("192.168.1.5", 24), new("2408:8000:1:2::5", 64)];
        bool Accepts(string host) => SyncAddress.AcceptsInbound(host, allowsLoopback: false, () => home);
        foreach (var host in new[] { "192.168.1.9", "100.101.102.103", "fd7a:115c:a1e0::9", "fe80::1%12", "2408:8000:1:2:abcd::1" }) Assert.True(Accepts(host), host);
        foreach (var host in new[] { "8.8.8.8", "198.18.0.5", "127.0.0.1", "2408:8000:1:3::1", "2001:db8::1", "example.com" }) Assert.False(Accepts(host), host);
        // 说得准才写明是局域网还是 Tailscale。
        SyncAddress.Interface[] tailscale = [.. home, new("100.101.1.2", 32), new("fd7a:115c:a1e0::2", 128)];
        foreach (var host in new[] { "192.168.1.9", "fe80::1%12", "2408:8000:1:2:abcd::1" }) Assert.Equal((host, SyncConnection.Lan), (host, SyncAddress.Route(host, () => home)));
        foreach (var host in new[] { "192.168.7.9", "10.8.0.2", "100.101.102.103", "" }) Assert.Equal((host, SyncConnection.Other), (host, SyncAddress.Route(host, () => home)));
        foreach (var host in new[] { "100.101.102.103", "fd7a:115c:a1e0::9" }) Assert.Equal((host, SyncConnection.Tailscale), (host, SyncAddress.Route(host, () => tailscale)));
        Assert.True(SyncAddress.AcceptsInbound("127.0.0.1", allowsLoopback: true, () => []));
        Assert.DoesNotContain(SyncAddress.LocalAddresses(), host => SyncAddress.Kind(host) is SyncNetworkKind.Loopback or SyncNetworkKind.LinkLocal);
    }

    [Fact]
    public void RelayRulesRememberAcrossRestarts()
    {
        var policy = new SyncRelayPolicy("aa");
        var old = new SyncTimestamp(9_000_000, 3, "bb");
        Assert.Equal(SyncRemoteDecision.Write, policy.DecideRemote(old, "x", now: 0));
        var restarted = new SyncRelayPolicy("aa", policy.Latest, policy.Remembered);
        Assert.Equal(SyncRemoteDecision.Duplicate, restarted.DecideRemote(old, "x", now: 0));
        Assert.True(restarted.DecideLocal("y", SyncPresence.Acting, now: 50, wallMillis: 1, out _) > old);
        foreach (var text in new[] { "", "1766500000123-0000-", "176650000012-0000-aa", "1766500000123-000x-aa", "+766500000123-0000-aa" }) Assert.Null(SyncTimestamp.Parse(text));
    }

    [Fact]
    public void DeviceRecordMergeAndColorsFollowRules()
    {
        var pubA = Enumerable.Repeat((byte)0x11, 32).ToArray();
        var pubB = Enumerable.Repeat((byte)0x22, 32).ToArray();
        var baseline = new SyncDeviceRecord(
            "a1b2c3d4e5f60718", "甲", 10, SyncPlatform.Mac, pubA, 50,
            [new SyncEndpoint("10.0.0.1")], 10, Color: 1, ColoredAt: 10);

        // 1. 公钥不同：拒绝合并，内容不变。
        var alien = new SyncDeviceRecord(
            baseline.Id, "冒充", 999, SyncPlatform.Mac, pubB, 1,
            [new SyncEndpoint("10.0.0.9")], 999, Color: 5, ColoredAt: 999);
        var guarded = baseline.Merge(alien, out var alienChanged);
        Assert.False(alienChanged);
        Assert.Equal(baseline.Name, guarded.Name);
        Assert.Equal(baseline.Color, guarded.Color);
        Assert.Equal(baseline.AddedAt, guarded.AddedAt);
        Assert.Equal(baseline.Addresses, guarded.Addresses);

        // 2. 名字、颜色、地址各取较新，AddedAt 取较小，两个方向合并结果相同。
        var peer = new SyncDeviceRecord(
            baseline.Id, "乙", 20, SyncPlatform.Mac, pubA, 30,
            [new SyncEndpoint("10.0.0.2")], 5, Color: 4, ColoredAt: 25);
        var ab = baseline.Merge(peer, out var abChanged);
        var ba = peer.Merge(baseline, out var baChanged);
        Assert.True(abChanged);
        Assert.True(baChanged);
        Assert.Equal((ab.Name, ab.RenamedAt, ab.AddedAt, ab.Color, ab.ColoredAt, ab.AddressesAt),
            (ba.Name, ba.RenamedAt, ba.AddedAt, ba.Color, ba.ColoredAt, ba.AddressesAt));
        Assert.Equal(ab.Addresses, ba.Addresses);
        Assert.Equal("乙", ab.Name);
        Assert.Equal([new SyncEndpoint("10.0.0.1")], ab.Addresses);
        Assert.Equal(30, ab.AddedAt);

        // 3. 时间戳相同：保留自己，返回 false。
        var tie = new SyncDeviceRecord(
            baseline.Id, "同刻名", 10, SyncPlatform.Mac, pubA, 50,
            [new SyncEndpoint("10.0.0.3")], 10, Color: 3, ColoredAt: 10);
        var tied = baseline.Merge(tie, out var tieChanged);
        Assert.False(tieChanged);
        Assert.Equal(baseline.Name, tied.Name);
        Assert.Equal(baseline.Color, tied.Color);
        Assert.Equal(baseline.Addresses, tied.Addresses);

        // 4. Assign 与输入顺序无关；Settle 不改用户选的颜色（ColoredAt >= 1000）。
        var d1 = new SyncDeviceRecord("0000000000000001", "一", 1, SyncPlatform.Mac, pubA, 1, [], 0, Color: 2, ColoredAt: 10_000);
        var d2 = new SyncDeviceRecord("0000000000000002", "二", 1, SyncPlatform.Mac, pubB, 2, [], 0);
        var d3 = new SyncDeviceRecord("0000000000000003", "三", 1, SyncPlatform.Windows, pubB, 2, [], 0);
        Assert.Equal(SyncDeviceColor.Assign([d1, d2, d3]), SyncDeviceColor.Assign([d3, d1, d2]));
        var collidingAuto = new SyncDeviceRecord("0000000000000000", "先来", 1, SyncPlatform.Mac, pubB, 0, [], 0, Color: 2, ColoredAt: 1);
        Assert.Null(SyncDeviceColor.Settle(d1, [collidingAuto]));
    }

    /// <summary>几台设备先后宣布同一份内容，算最早的那台复制的，几个编号都是当前内容。</summary>
    [Fact]
    public void SameContentFromSeveralDevicesIsOneCopy()
    {
        var policy = new SyncRelayPolicy("aa");
        static SyncTimestamp Id(long millis) => new(millis, 0, "bb");
        var own = policy.DecideLocal("same", SyncPresence.Acting, now: 0, wallMillis: 9000, out _)!.Value;
        SyncTimestamp[] events = [Id(own.Millis - 1), own, Id(own.Millis + 1)];
        Assert.Equal(SyncRemoteDecision.Again, policy.DecideRemote(events[2], "same", now: 1));
        Assert.Equal(SyncRemoteDecision.Original, policy.DecideRemote(events[0], "same", now: 2));
        Assert.All(events, id => Assert.True(policy.IsCurrent(id)));
        Assert.Equal(SyncRemoteDecision.HistoryOnly, policy.DecideRemote(Id(own.Millis - 2), "更早的另一份", now: 3));
        Assert.Equal(SyncRemoteDecision.Write, policy.DecideRemote(Id(own.Millis + 2), "更新的另一份", now: 4));
        Assert.All(events, id => Assert.False(policy.IsCurrent(id)));
    }

    /// <summary>停在半路的文件，重开应用后从记下的位置接着写。</summary>
    [Fact]
    public void ReceivedFilesContinueWhereTheyStopped()
    {
        using var directory = new TestData.TempDirectory();
        var (workspace, destination) = (directory.File("Incoming"), directory.File("Received"));
        SyncFileItem[] items = [new("a", 3), new("文件夹", IsDirectory: true), new("文件夹/b", 4), new("空", 0), new("c", 2)];
        SyncFileReceiver Receiver(long? written) => new(items, workspace, destination, written);
        for (var stop = 0; stop <= 9; stop++)
        {
            // 记下位置以后又多写了一点才被关掉，多出来的不算。
            var first = Receiver(null);
            first.Write("123456789"u8[..stop]);
            Assert.Equal(stop, first.Settle());
            first.Write("123456789"u8[stop..Math.Min(stop + 2, 9)]);
            first.Suspend();

            var second = Receiver(stop);
            second.Write("123456789"u8[stop..]);
            second.Finish();
            Assert.Equal(["123", "4567", "", "89"], new[] { "a", "文件夹/b", "空", "c" }.Select(name => File.ReadAllText(Path.Combine(destination, name))));
            Directory.Delete(destination, recursive: true);
        }

        // 写好的部分被人删了或者截短了，不能拼出一份残缺的。
        var broken = Receiver(null);
        broken.Write("12345"u8);
        broken.Suspend();
        File.WriteAllText(Path.Combine(workspace, "文件夹", "b"), "4");
        Rejects(SyncError.SourceUnavailable, () => Receiver(5));
        Directory.Delete(workspace, recursive: true);
        Rejects(SyncError.SourceUnavailable, () => Receiver(5));
    }

    [Fact]
    public void HeldTransfersSurviveOnDiskForThreeDays()
    {
        using var directory = new TestData.TempDirectory();
        var store = new SyncHeldStore(directory.File("Sync"));
        const long now = 1_800_000_000_000;
        SyncHeldTransfer Held(long id, long touchedAt, string[]? paths = null) => new(
            new SyncClipEvent(new SyncTimestamp(id, 0, "bb"), "fp", [], new SyncClipSource("甲")), [1, 2, 3], "a1b2c3d4e5f60718", touchedAt,
            Folder: paths is null ? "收着" : null, Received: paths is null ? 42 : null, Paths: paths);
        Assert.Empty(store.Load(now));
        store.Save(Held(2, now, [@"D:\资料\报告.pdf"]));
        store.Save(Held(1, now - 1));
        store.Save(Held(3, now - SyncHeldStore.Lifetime));
        File.WriteAllText(Path.Combine(directory.File("Sync"), "Held", "in-坏的.json"), "{");
        var found = store.Load(now);
        Assert.Equal([1L, 2L], found.Select(item => item.Event.Id.Millis));
        Assert.Equal((42L, "收着", null), (found[0].Received, found[0].Folder, found[0].Paths));
        Assert.Equal([1, 2, 3], found[0].Body);
        Assert.Equal([@"D:\资料\报告.pdf"], found[1].Paths);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(directory.File("Sync"), "Held")).Length);
        store.Remove(found[0]);
        Assert.Equal(2, Assert.Single(store.Load(now)).Event.Id.Millis);
    }

    [Fact]
    public void ReceivedFilesStayInTheirFolder()
    {
        using var directory = new TestData.TempDirectory();
        var (workspace, destination) = (directory.File("Incoming"), directory.File("Received"));
        SyncFileReceiver Receiver(params SyncFileItem[] items) => new(items, workspace, destination);
        foreach (var path in new[] { "../x", "/etc/passwd", "a/../../x", "C:\\x\\..\\..\\y/..", "", "." })
        {
            Rejects(SyncError.Malformed, () => Receiver(new SyncFileItem(path, 1)));
        }
        Rejects(SyncError.Malformed, () => Receiver());
        Rejects(SyncError.Malformed, () => Receiver(new SyncFileItem("a", 1), new SyncFileItem("a", 1)));
        Rejects(SyncError.Malformed, () => Receiver(new SyncFileItem("a", -1)));
        Rejects(SyncError.Malformed, () => Receiver([.. Enumerable.Range(0, SyncProtocol.MaximumFileItems + 1).Select(index => new SyncFileItem($"{index}", 1))]));

        // 内容比清单多或少，都不能当成收完了。
        Rejects(SyncError.Malformed, () => Receiver(new SyncFileItem("a", 3)).Write("1234"u8));
        var short_ = Receiver(new SyncFileItem("a", 3), new SyncFileItem("空", 0));
        short_.Write("12"u8);
        Rejects(SyncError.Malformed, () => short_.Finish());
        short_.Discard();
        Assert.False(Directory.Exists(workspace) || Directory.Exists(destination), "没收完的不能留下来");

        var done = Receiver(new SyncFileItem("文件夹", IsDirectory: true, ModifiedMillis: 1_600_000_000_000), new SyncFileItem("文件夹/a", 3), new SyncFileItem("空", 0));
        done.Write("12"u8);
        done.Write("3"u8);
        var files = done.Finish();
        Assert.Equal([Path.Combine(destination, "文件夹"), Path.Combine(destination, "空")], files);
        Assert.Equal("123", File.ReadAllText(Path.Combine(files[0], "a")));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_600_000_000_000).UtcDateTime, Directory.GetLastWriteTimeUtc(files[0]));
        Assert.False(Directory.Exists(workspace));
    }

    [Fact]
    public void ChangedFilesAreNotSent()
    {
        using var directory = new TestData.TempDirectory();
        var folder = directory.File("文件夹");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "a.txt");
        File.WriteAllText(file, "0123456789");
        File.WriteAllText(Path.Combine(folder, "desktop.ini"), "系统文件");
        var manifest = new SyncFileManifest([folder]);
        Assert.Equal(["文件夹", "文件夹/a.txt"], manifest.Items.Select(item => item.Path));
        var middle = new byte[4];
        manifest.Read(3, middle);
        Assert.Equal("3456"u8, middle);
        Rejects(SyncError.SourceUnavailable, () => manifest.Read(8, new byte[4]));
        Rejects(SyncError.TooLarge, () => new SyncFileManifest([folder], limit: 1));

        var modified = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "9876543210");
        File.SetLastWriteTimeUtc(file, modified.AddSeconds(2));
        Rejects(SyncError.SourceUnavailable, () => manifest.Read(0, new byte[4]));
        File.Delete(file);
        Rejects(SyncError.SourceUnavailable, () => manifest.Read(0, new byte[4]));
        Rejects(SyncError.SourceUnavailable, () => new SyncFileManifest([file]));
    }

    /// <summary>
    /// 已经配对的设备发来残缺或离谱的消息（版本不同、程序出错），最多断开这条连接，不能出意外的错误，也不能影响之后的复制。
    /// </summary>
    [Fact]
    public async Task BrokenMessagesAreHarmless()
    {
        using var bench = new SyncTestBench();
        var a = bench.Device("甲", configuration => configuration with { Preferences = new SyncPreferences(AutomaticLimit: 1 << 20) });
        await a.CreateSpaceAsync();
        var identity = SyncDeviceIdentity.Create();
        var id = new SyncTimestamp(1_766_500_000_000, 0, identity.Id);
        var record = new SyncDeviceRecord(identity.Id, "丙", 1, SyncPlatform.Mac, identity.PublicKey, 1, [new SyncEndpoint("127.0.0.1", 1)], 1);
        var blob = SyncBlobReference.Create(9);
        var clip = new SyncClipEvent(id, "坏", [
            new SyncRepresentation(SyncFormat.Text, 1), new SyncRepresentation("image/png", Blob: blob),
            new SyncRepresentation(SyncFormat.FileList, Blob: SyncBlobReference.Create(3), Files: [new SyncFileItem("a", IsDirectory: true), new SyncFileItem("a/b", 3, 7)]),
        ], new SyncClipSource("应用"));
        SyncHello Hello(SyncSpaceKey key) => new(identity.Id, 1, key.KeyId, SyncLinkPurpose.Main, "raw");
        var info = new SyncInfo([record], ["ffffffffffffffff"], id, new SyncLatest(id, 5));
        SyncMessage[] samples =
        [
            info, new SyncClipMessage(clip, "x"u8.ToArray()), new SyncWant(id), new SyncFetch(blob.Id, 0),
            new SyncRekey(2, SyncSpaceKey.Create().Seed, [record], []), Hello(SyncSpaceKey.Create()), new SyncAck(id), new SyncBye(SyncRejection.Stopped),
        ];

        SyncRawPeer? peer = null;
        var closed = Task.CompletedTask;
        var (sent, copies) = (0, 0);
        foreach (var sample in samples)
        {
            var (json, body) = sample.Encode();
            foreach (var broken in Damaged(JsonNode.Parse(json)).OfType<JsonObject>())
            {
                sent++;
                // 编号不能重复，否则会被当成同一次复制跳过。
                if (broken["id"]?.ToString() == id.ToString()) broken["id"] = new SyncTimestamp(id.Millis + sent, 0, identity.Id).ToString();
                if (!a.Status.IsConfigured) await a.CreateSpaceAsync();
                var key = SyncSpaceKey.FromRecoveryCode(a.RecoveryCode!);
                if (closed.IsCompleted)
                {
                    peer?.Dispose();
                    peer = await SyncRawPeer.ConnectAsync(a.Endpoint, key, identity);
                    closed = peer.UntilClosedAsync();
                    await peer.SendAsync(Hello(key), key);
                    await peer.SendAsync(info, key);
                }
                await peer!.SendAsync(Encoding.UTF8.GetBytes(broken.ToJsonString()), body, key);
                var text = $"完好的第 {sent} 条";
                var bytes = Encoding.UTF8.GetBytes(text);
                await peer.SendAsync(new SyncClipMessage(new SyncClipEvent(
                    new SyncTimestamp(id.Millis + 100_000 + sent, 0, identity.Id), text, [new SyncRepresentation(SyncFormat.Text, bytes.Length)], new SyncClipSource()), bytes), key);
                await a.Until($"处理完第 {sent} 条：{broken.ToJsonString()}", now => closed.IsCompleted || now.Received.Any(item => item.Fingerprint == text));
                if (a.Now.Received.LastOrDefault()?.Fingerprint == text) copies++;
                if (a.Now.Offers.LastOrDefault() is { } offer) a.Engine.AcceptOffer(offer.Id);
                if (a.Status.IsConfigured && sent % 50 == 0) a.Engine.Remove("0011223344556677");
            }
        }
        peer?.Dispose();
        Assert.True(sent > 300 && copies > 100, $"共 {sent} 条，其中 {copies} 条之后照常收到复制");
        await bench.UntilAsync($"没有意外的错误", () => bench.Count("unexpected") == 0, within: 0);

        var b = bench.Device("乙");
        if (!a.Status.IsConfigured) await a.CreateSpaceAsync();
        b.Join(a, a.Endpoint);
        await bench.ConnectedAsync(a, b);
        await b.ReceivedAsync(await a.CopyAsync("一切正常"));
    }

    /// <summary>把一段 JSON 里的每一处都改坏：去掉、置空、换类型、换成离谱的数。</summary>
    private static IEnumerable<JsonNode?> Damaged(JsonNode? value)
    {
        foreach (var other in new JsonNode?[]
        {
            null, "x", "", -1, long.MaxValue, long.MinValue, 1.5, true, new JsonArray(), new JsonArray((JsonNode?)null), new JsonObject(),
        }) yield return other;
        if (value is JsonObject fields)
        {
            foreach (var name in fields.Select(field => field.Key).ToList())
            {
                var without = (JsonObject)fields.DeepClone();
                without.Remove(name);
                yield return without;
                foreach (var other in Damaged(fields[name]))
                {
                    var copy = (JsonObject)fields.DeepClone();
                    copy[name] = other;
                    yield return copy;
                }
            }
        }
        else if (value is JsonArray list)
        {
            yield return new JsonArray([.. list.Concat(list).Select(item => item?.DeepClone())]);
            for (var index = 0; index < list.Count; index++)
            {
                foreach (var other in Damaged(list[index]))
                {
                    var copy = (JsonArray)list.DeepClone();
                    copy[index] = other;
                    yield return copy;
                }
            }
        }
    }
}
