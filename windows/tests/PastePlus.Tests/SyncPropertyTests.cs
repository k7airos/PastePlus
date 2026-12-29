using System.Globalization;
using System.Text;
using PastePlus.Sync;

namespace PastePlus.Tests;

/// <summary>
/// 跨设备同步核心层的精简属性与对抗测试：
/// 聚焦在共享固定向量无法穷举的高状态空间边界：
/// 1. 加密信封/分块/握手/恢复码的随机载荷、对齐、篡改与截断对抗；
/// 2. 文件名清洗不变量（macOS &amp; Windows）与符号链接越界结构性对抗；
/// 3. <see cref="SyncFileReceiver"/> 任意切分点多次 <c>Settle -&gt; Suspend -&gt; Resume</c> 真实落盘字节级验证。
///
/// 跨端契约（地址解析、防循环策略、连接码、消息编解码等）由 <c>sync-vectors-v1.json</c> 统一守护。
/// </summary>
public sealed class SyncPropertyTests
{
    private static ulong? EnvUInt64(string key) =>
        ulong.TryParse(Environment.GetEnvironmentVariable(key), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static int? EnvInt(string key) =>
        int.TryParse(Environment.GetEnvironmentVariable(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    // MARK: - 1. 恢复码 / 信封 / 分块 / 握手 对抗测试

    [Fact]
    public void CryptoAdversarialPropertiesHold()
    {
        var single = EnvUInt64("PASTEPLUS_SYNC_PBT_SEED");
        var trials = EnvInt("PASTEPLUS_SYNC_PBT_TRIALS") ?? 80;
        var seeds = single is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0x51C0_1001UL + (ulong)i).ToArray();
        var keyForCrypto = SyncSpaceKey.FromSeed(Enumerable.Repeat((byte)0x3C, 19).ToArray())!;

        for (var idx = 0; idx < seeds.Length; idx++)
        {
            var rng = new PbtSplitMix64(seeds[idx]);

            var rawSeed = rng.NextBytes(19);
            rawSeed[18] &= 0b1111_1100;
            var space = SyncSpaceKey.FromSeed(rawSeed)!;
            var code = space.RecoveryCode;
            var messy = code.ToLowerInvariant()
                .Replace("-", rng.NextBool() ? " " : "–", StringComparison.Ordinal)
                .Replace("0", "o", StringComparison.Ordinal)
                .Replace("1", "l", StringComparison.Ordinal);
            Assert.Equal(space, SyncSpaceKey.FromRecoveryCode(messy));
            var chars = code.ToCharArray();
            var pos = new[] { 0, 1, 2, 3, 5, 10, 20, chars.Length - 1 }[rng.NextInt(8)];
            chars[pos] = chars[pos] == 'A' ? 'B' : 'A';
            Assert.Throws<SyncCodeException>(() => SyncSpaceKey.FromRecoveryCode(new string(chars)));

            var bodyLen = rng.NextInt(6) switch
            {
                0 => 0,
                1 => rng.NextClosed(1, 64),
                2 => rng.NextClosed(500, 560),
                3 => rng.NextClosed(600, 4096),
                4 => rng.NextClosed(4096, 32_768),
                _ => rng.NextClosed(1, 255),
            };
            byte[] body;
            if (rng.NextBool())
            {
                body = new byte[bodyLen];
                Array.Fill(body, (byte)rng.NextInt(256));
            }
            else
            {
                body = rng.NextBytes(bodyLen);
            }
            var meta = Encoding.UTF8.GetBytes($"{{\"t\":{idx}}}");
            var header = new SyncEnvelopeHeader(SyncProtocol.Version, space.KeyId, rng.NextHex(8), "*", rng.NextHex(8));
            var sealedEnv = SyncEnvelope.Seal(header, meta, body, keyForCrypto.EnvelopeKey);
            var prefixLen = 8 + SyncJson.Encode(header, SyncJson.Wire.SyncEnvelopeHeader).Length;
            var ciphertextLen = sealedEnv.Length - prefixLen - SyncCipher.Overhead;
            Assert.True(ciphertextLen > 0 && ciphertextLen % 256 == 0);
            var opened = SyncEnvelope.Open(sealedEnv, keyForCrypto.EnvelopeKey);
            Assert.Equal(header, opened.Header);
            Assert.Equal(meta, opened.Meta);
            Assert.Equal(body, opened.Body);

            var tampered = sealedEnv.ToArray();
            tampered[rng.NextInt(tampered.Length)] ^= (byte)(1 << rng.NextInt(8));
            Assert.Throws<SyncException>(() => SyncEnvelope.Open(tampered, keyForCrypto.EnvelopeKey));
            var cutLen = rng.NextInt(sealedEnv.Length);
            Assert.Throws<SyncException>(() => SyncEnvelope.Open(sealedEnv.AsSpan(0, cutLen), keyForCrypto.EnvelopeKey));

            var blobSize = rng.NextClosed(1, SyncProtocol.ChunkSize * 2 + 137);
            var blobData = rng.NextBytes(blobSize);
            var blobRef = new SyncBlobReference(rng.NextHex(8), blobSize, rng.NextBytes(32));
            var assembled = new List<byte>(blobSize);
            for (long chunkIndex = 0; chunkIndex < blobRef.ChunkCount; chunkIndex++)
            {
                var (start, length) = blobRef.ChunkRange(chunkIndex);
                var frame = new byte[SyncCipher.NonceSize + length + SyncCipher.TagSize];
                blobData.AsSpan((int)start, length).CopyTo(frame.AsSpan(SyncCipher.NonceSize));
                SyncBlobCipher.SealInPlace(frame, chunkIndex, blobRef);
                if (chunkIndex == 0 && blobRef.ChunkCount > 1)
                {
                    var wrongIdx = frame.ToArray();
                    Assert.Throws<SyncException>(() => SyncBlobCipher.OpenInPlace(wrongIdx, 1, blobRef));
                }
                assembled.AddRange(SyncBlobCipher.OpenInPlace(frame, chunkIndex, blobRef).ToArray());
            }
            Assert.Equal(blobData, assembled.ToArray());

            if (idx < 30)
            {
                var psk = rng.NextBool() ? space.LinkKeys : null;
                var a = new SyncHandshake(true, psk, SyncDeviceIdentity.Create().PrivateKey);
                var b = new SyncHandshake(false, psk, SyncDeviceIdentity.Create().PrivateKey);
                b.Read(a.Write());
                a.Read(b.Write());
                b.Read(a.Write());
                var sa = a.Finish();
                var sb = b.Finish();
                Assert.Equal(sa.Transcript, sb.Transcript);
                var msg = rng.NextBytes(rng.NextClosed(0, 256));
                var enc = sa.Sending.Seal(msg);
                Assert.Equal(msg, sb.Receiving.Open(enc));
                sa.Sending.Dispose(); sa.Receiving.Dispose();
                sb.Sending.Dispose(); sb.Receiving.Dispose();
            }
        }
    }

    // MARK: - 2. 文件名安全不变量 & 符号链接结构性对抗

    private static readonly HashSet<string> WindowsReserved = new(StringComparer.Ordinal) { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };

    private static bool IsWindowsReservedStem(string name)
    {
        var stem = name.Split('.', 2)[0].Trim(' ').ToUpperInvariant();
        if (WindowsReserved.Contains(stem)) return true;
        return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "123456789¹²³".Contains(stem[3]);
    }

    private static string RandomAdversarialComponent(ref PbtSplitMix64 rng) => rng.NextInt(12) switch
    {
        0 => new[] { "CON", "prn.txt", "AUX   ", "nul.tar.gz", "COM1", "LPT9.log", "COM²", "CONIN$" }[rng.NextInt(8)],
        1 => new string('a', 235) + new string('.', 20) + new string('x', 40),
        2 => new string(' ', 242) + new string('x', 40),
        3 => "CON" + new string(' ', 240) + new string('x', 40),
        4 => ".." + new string(' ', 240) + new string('x', 40),
        5 => new string('中', 90) + ".png",
        6 => new[] { "Report.txt", "report.txt", "REPORT.TXT", "cafe\u0301.txt", "caf\u00E9.txt" }[rng.NextInt(5)],
        7 => "a<b:c>\"d\\e|f?g*\u0001\u001F\u007F.bin",
        8 => "...   ",
        9 => $"file-{rng.NextClosed(0, 5)}.{(rng.NextBool() ? "txt" : "bin")}",
        10 => $".hidden-{rng.NextClosed(0, 3)}",
        _ => new string('b', rng.NextClosed(1, 260)) + (rng.NextBool() ? ".json" : ""),
    };

    [Fact]
    public void FileNamesAndSymlinksPropertiesHold()
    {
        var single = EnvUInt64("PASTEPLUS_SYNC_PBT_SEED");
        var trials = EnvInt("PASTEPLUS_SYNC_PBT_TRIALS") ?? 120;
        var seeds = single is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0x51C0_2001UL + (ulong)i).ToArray();

        foreach (var seed in seeds)
        {
            var rng = new PbtSplitMix64(seed);

            foreach (var platform in new[] { SyncPlatform.Mac, SyncPlatform.Windows })
            {
                var resolver = new SyncFileNameResolver(platform);
                var seenResolved = new HashSet<string>(StringComparer.Ordinal);
                var seenOriginals = new HashSet<string>(StringComparer.Ordinal);
                var itemCount = rng.NextClosed(5, 16);
                for (var i = 0; i < itemCount; i++)
                {
                    var depth = rng.NextClosed(1, 3);
                    var comps = new string[depth];
                    for (var d = 0; d < depth; d++)
                    {
                        comps[d] = RandomAdversarialComponent(ref rng);
                        var safe = SyncFileNameResolver.SafeName(comps[d], platform);
                        Assert.False(string.IsNullOrEmpty(safe));
                        Assert.NotEqual(".", safe);
                        Assert.NotEqual("..", safe);
                        Assert.True(Encoding.UTF8.GetByteCount(safe) <= 240);
                        Assert.DoesNotContain(safe, c => c < '\u0020' || c == '\u007F' || c == '/');
                        if (platform == SyncPlatform.Windows)
                        {
                            Assert.NotEqual('.', safe[^1]);
                            Assert.NotEqual(' ', safe[^1]);
                            Assert.False(IsWindowsReservedStem(safe), $"Windows reserved stem leaked: {safe}");
                            Assert.DoesNotContain(safe, c => "<>:\"\\|?*".Contains(c));
                        }
                    }
                    var rel = string.Join('/', comps);
                    var resolved = resolver.Resolve(rel);
                    Assert.NotNull(resolved);
                    var key = SyncBytes.Nfc(resolved!).ToLowerInvariant();
                    if (seenOriginals.Add(rel)) Assert.True(seenResolved.Add(key), $"Case collision for {rel} -> {resolved}");
                }
                foreach (var bad in new[] { "", "/a", "a/", "a//b", ".", "..", "a/../b", "a/./b", string.Join('/', Enumerable.Repeat("d", 65)) })
                {
                    Assert.Null(resolver.Resolve(bad));
                }
            }

            // 结构性符号链接不变量（不照抄生产实现）
            var symDepth = rng.NextClosed(1, 6);
            var dirSegments = Enumerable.Range(0, symDepth).Select(i => $"d{i}").ToArray();
            var linkPath = string.Join('/', ["top", .. dirSegments, "lnk"]);
            var escapingTarget = string.Join('/', Enumerable.Repeat("..", symDepth + 1)) + "/outside";
            var stayingTarget = string.Join('/', Enumerable.Repeat("..", symDepth)) + "/inside.txt";
            Assert.False(SyncFileNameResolver.LinksStayInside(new Dictionary<string, string> { [linkPath] = escapingTarget }));
            Assert.True(SyncFileNameResolver.LinksStayInside(new Dictionary<string, string> { [linkPath] = stayingTarget }));

            var cycleLen = rng.NextClosed(2, 5);
            var cycle = Enumerable.Range(0, cycleLen).ToDictionary(i => $"top/n{i}", i => $"n{(i + 1) % cycleLen}");
            Assert.False(SyncFileNameResolver.LinksStayInside(cycle));

            var upOnly = string.Join('/', Enumerable.Repeat("..", symDepth));
            var chainEscape = new Dictionary<string, string>
            {
                [string.Join('/', ["top", .. dirSegments, "up"])] = upOnly,
                [string.Join('/', ["top", .. dirSegments, "out"])] = "up/../outside",
            };
            Assert.False(SyncFileNameResolver.LinksStayInside(chainEscape));
        }
    }

    // MARK: - 3. SyncFileReceiver 任意切分点多次断点续传（真实磁盘验证）

    [Fact]
    public void ReceiverResumablePropertiesHold()
    {
        var single = EnvUInt64("PASTEPLUS_SYNC_PBT_SEED");
        var trials = EnvInt("PASTEPLUS_SYNC_PBT_TRIALS") ?? 40;
        var seeds = single is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0x51C0_3001UL + (ulong)i).ToArray();
        foreach (var seed in seeds)
        {
            var rng = new PbtSplitMix64(seed);
            RunReceiverResumableTrial(seed, ref rng);
        }
    }

    private static void RunReceiverResumableTrial(ulong seed, ref PbtSplitMix64 rng)
    {
        using var temp = new TestData.TempDirectory();
        var workspace = temp.File("work");
        var dest = temp.File("dest");

        var items = new List<SyncFileItem>();
        var expected = new List<(string Path, byte[] Data)>();
        var stream = new List<byte>();
        var rootName = $"pkg-{seed}";
        items.Add(new SyncFileItem(rootName, ModifiedMillis: 1_766_500_000_000, IsDirectory: true));
        var fileCount = rng.NextClosed(1, 7);
        for (var i = 0; i < fileCount; i++)
        {
            var inSub = rng.NextBool();
            var subName = $"{rootName}/sub{i % 2}";
            if (inSub && !items.Any(item => item.Path == subName))
                items.Add(new SyncFileItem(subName, ModifiedMillis: 1_766_500_000_000, IsDirectory: true));
            var leaf = i == 0 ? "file.bin" : (i == 1 ? "FILE.BIN" : $"f{i}.dat");
            var path = inSub ? $"{subName}/{leaf}" : $"{rootName}/{leaf}";
            var size = rng.NextInt(4) switch { 0 => 0, 1 => rng.NextClosed(1, 17), 2 => rng.NextClosed(100, 4096), _ => rng.NextClosed(4096, 24_000) };
            var payload = rng.NextBytes(size);
            items.Add(new SyncFileItem(path, Size: size, ModifiedMillis: 1_766_500_000_000, IsExecutable: rng.NextBool()));
            expected.Add((path, payload));
            stream.AddRange(payload);
        }
        var fullStream = stream.ToArray();
        var pauseOffsets = new List<int>();
        var pauses = rng.NextClosed(1, 2);
        for (var p = 0; p < pauses; p++) pauseOffsets.Add(fullStream.Length == 0 ? 0 : rng.NextClosed(0, fullStream.Length));
        pauseOffsets.Sort();

        var receiver = new SyncFileReceiver(items, workspace, dest);
        var cursor = 0;
        var nextPauseIdx = 0;
        while (cursor < fullStream.Length)
        {
            int targetEnd;
            var pauseNow = false;
            if (nextPauseIdx < pauseOffsets.Count && pauseOffsets[nextPauseIdx] <= cursor + 4096)
            {
                targetEnd = Math.Max(cursor, pauseOffsets[nextPauseIdx]);
                pauseNow = true;
                nextPauseIdx++;
            }
            else
            {
                targetEnd = Math.Min(fullStream.Length, cursor + rng.NextClosed(1, 4096));
            }
            if (targetEnd > cursor)
            {
                receiver.Write(fullStream.AsSpan(cursor, targetEnd - cursor));
                cursor = targetEnd;
            }
            if (pauseNow)
            {
                var settled = receiver.Settle();
                Assert.Equal(cursor, settled);
                receiver.Suspend();
                receiver = new SyncFileReceiver(items, workspace, dest, written: settled);
            }
        }
        var top = receiver.Finish();
        Assert.Single(top);
        var resolver = new SyncFileNameResolver(SyncPlatform.Windows);
        var resolvedPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items) resolvedPaths[item.Path] = resolver.Resolve(item.Path)!;
        foreach (var (orig, expectedData) in expected)
        {
            var finalPath = Path.Combine(dest, resolvedPaths[orig].Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(expectedData, File.ReadAllBytes(finalPath));
        }

        var extraWork = temp.File("extra-work");
        var extraDest = temp.File("extra-dest");
        var extraRecv = new SyncFileReceiver(items, extraWork, extraDest);
        var error = Assert.Throws<SyncException>(() => extraRecv.Write([.. fullStream, 0x42]));
        Assert.Equal(SyncError.Malformed, error.Error);
        extraRecv.Discard();
    }
}
