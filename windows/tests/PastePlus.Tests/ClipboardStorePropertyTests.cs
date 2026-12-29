using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using PastePlus.Core.Models;
using PastePlus.Core.Records;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;
using Xunit.Abstractions;

namespace PastePlus.Tests;

/// <summary>
/// 剪贴板存储（HistoryStore）+ 预算清理（CleanupPlanner）+ 备份归档（BackupArchive）
/// 内存参考模型状态机属性测试（Model-Based Stateful PBT）。
///
/// 与 macOS 端 `Sources/PastePlusCoreBehaviorTests/ClipboardStorePropertyTests.swift`
/// 共享相同的 SplitMix64 随机生成器、确定性 UUID、命令序列与 FNV-1a 跨端状态摘要，支持双端差分比对。
/// </summary>
public sealed class ClipboardStorePropertyTests(ITestOutputHelper output)
{
    private static ulong? CustomSeed =>
        ulong.TryParse(Environment.GetEnvironmentVariable("PASTEPLUS_STORE_PBT_SEED"), out var value) ? value : null;

    private static int? CustomTrials =>
        int.TryParse(Environment.GetEnvironmentVariable("PASTEPLUS_STORE_PBT_TRIALS"), out var value) ? Math.Max(1, value) : null;

    private static bool AuditAll =>
        Environment.GetEnvironmentVariable("PASTEPLUS_STORE_PBT_AUDIT") == "1";

    // MARK: - Deterministic PRNG, UUID, PNG & Shrinker (bit-identical with Swift)

    private struct SplitMix64(ulong seed)
    {
        private ulong _state = seed;

        public ulong NextUInt64()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                var z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public int NextInt(int bound) => (int)(NextUInt64() % (ulong)bound);
        public int NextRange(int minInclusive, int maxExclusive) => minInclusive + NextInt(maxExclusive - minInclusive);
        public bool NextBool() => (NextUInt64() & 1UL) == 1UL;

        /// <summary>确定性 RFC 4122 v4 Guid，与 Swift UUID.uuidString 逐字符一致。</summary>
        public Guid NextGuid()
        {
            var hi = NextUInt64();
            var lo = NextUInt64();
            Span<byte> b = stackalloc byte[16];
            for (var i = 0; i < 8; i++) b[i] = (byte)((hi >> (56 - i * 8)) & 0xFF);
            for (var i = 0; i < 8; i++) b[8 + i] = (byte)((lo >> (56 - i * 8)) & 0xFF);
            b[6] = (byte)((b[6] & 0x0F) | 0x40);
            b[8] = (byte)((b[8] & 0x3F) | 0x80);
            return new Guid(b, bigEndian: true);
        }
    }

    private struct Fnv1a64()
    {
        public ulong Value { get; private set; } = 14695981039346656037UL;

        public void Mix(int v) => Mix((long)v);
        public void Mix(long v) => Mix(unchecked((ulong)v));
        public void Mix(ulong v)
        {
            unchecked
            {
                Value ^= v;
                Value *= 1099511628211UL;
            }
        }

        public void Mix(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            Mix(bytes.Length);
            unchecked
            {
                foreach (var b in bytes)
                {
                    Value ^= b;
                    Value *= 1099511628211UL;
                }
            }
        }

        public void MixOptional(string? s)
        {
            if (s is not null)
            {
                Mix(1);
                Mix(s);
            }
            else
            {
                Mix(0);
            }
        }

        public string Hex => $"{Value:x16}";
    }

    private static string Key(Guid id) => id.ToString("D").ToUpperInvariant();

    private static (List<T> Minimal, string Reason) Shrink<T>(
        List<T> items,
        string initialFailure,
        int minLength,
        Func<List<T>, string?> stillFails,
        int maxAttempts = 48)
    {
        var current = new List<T>(items);
        var lastFailure = initialFailure;
        var chunkSize = Math.Max(1, current.Count / 2);
        var attempts = 0;

        while (chunkSize >= 1 && current.Count > minLength && attempts < maxAttempts)
        {
            var improved = false;
            var i = 0;
            while (i < current.Count && current.Count > minLength && attempts < maxAttempts)
            {
                var end = Math.Min(current.Count, i + chunkSize);
                if (current.Count - (end - i) >= minLength)
                {
                    var candidate = new List<T>(current.Count - (end - i));
                    for (var k = 0; k < i; k++) candidate.Add(current[k]);
                    for (var k = end; k < current.Count; k++) candidate.Add(current[k]);
                    attempts++;
                    var failure = stillFails(candidate);
                    if (failure is not null)
                    {
                        current = candidate;
                        lastFailure = failure;
                        improved = true;
                        continue;
                    }
                }
                i += chunkSize;
            }
            if (!improved)
            {
                if (chunkSize == 1) break;
                chunkSize = Math.Max(1, chunkSize / 2);
            }
        }
        return (current, lastFailure);
    }

    /// <summary>与 macOS 端逐字节一致的合法 2x2 RGBA PNG 生成器。</summary>
    private static byte[] MakeValidPng(int seed)
    {
        static uint Crc32(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFF_FFFFu;
            foreach (var b in data)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : crc >> 1;
            }
            return ~crc;
        }

        static void WriteBE32(MemoryStream ms, uint v)
        {
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buf, v);
            ms.Write(buf);
        }

        static void WriteChunk(MemoryStream ms, string type, ReadOnlySpan<byte> payload)
        {
            WriteBE32(ms, (uint)payload.Length);
            var body = new byte[4 + payload.Length];
            Encoding.ASCII.GetBytes(type, body.AsSpan(0, 4));
            payload.CopyTo(body.AsSpan(4));
            ms.Write(body);
            WriteBE32(ms, Crc32(body));
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), 2);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), 2);
        ihdr[8] = 8;
        ihdr[9] = 6;
        WriteChunk(ms, "IHDR", ihdr);

        var r = (byte)((seed * 53 + 17) & 0xFF);
        var g = (byte)((seed * 97 + 41) & 0xFF);
        var b = (byte)((seed * 131 + 73) & 0xFF);
        byte[] raw =
        [
            0, r, g, b, 255, g, b, r, 255,
            0, b, r, g, 255, (byte)(r ^ 0x5A), (byte)(g ^ 0x3C), (byte)(b ^ 0x69), 255,
        ];
        uint s1 = 1, s2 = 0;
        foreach (var by in raw)
        {
            s1 = (s1 + by) % 65521;
            s2 = (s2 + s1) % 65521;
        }
        var adler = (s2 << 16) | s1;
        var len = (ushort)raw.Length;
        var nlen = (ushort)~len;
        using var z = new MemoryStream();
        z.Write([0x78, 0x01, 0x01, (byte)(len & 0xFF), (byte)(len >> 8), (byte)(nlen & 0xFF), (byte)(nlen >> 8)]);
        z.Write(raw);
        WriteBE32(z, adler);
        WriteChunk(ms, "IDAT", z.ToArray());

        var padLen = (seed % 5) * 23;
        if (padLen > 0)
        {
            var textChunk = new byte[8 + padLen];
            Encoding.ASCII.GetBytes("Comment\0", textChunk.AsSpan(0, 8));
            Array.Fill(textChunk, (byte)(0x41 + (seed % 26)), 8, padLen);
            WriteChunk(ms, "tEXt", textChunk);
        }
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    // MARK: - 1. Pure Budget & Cleanup Properties

    [Fact]
    public void BudgetCleanupProperties_HoldAcrossRandomInputs()
    {
        var trials = CustomTrials ?? 200;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xB070_0001UL + (ulong)i).ToArray();
        var combined = new Fnv1a64();
        var auditFailures = new List<string>();
        int[] fileSizes = [60, 120, 180, 240, 300, 360];
        var baseNow = (double)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        foreach (var seed in seeds)
        {
            var rng = new SplitMix64(seed);
            var count = rng.NextRange(1, 24);
            var retentionDays = new[] { 0, 7, 30 }[rng.NextInt(3)];
            var maxCount = rng.NextRange(1, 14);
            var maxTextBytes = (long)rng.NextRange(40, 420);
            var maxImageBytes = (long)rng.NextRange(100, 700);
            var limits = new ClipboardHistoryLimits
            {
                RetentionDays = retentionDays,
                MaximumRecordCount = maxCount,
                MaximumTextItemBytes = 1024,
                MaximumTotalTextBytes = maxTextBytes,
                MaximumImageBytes = 1024,
                MaximumImagePixels = 1_000_000,
                MaximumImageDiskBytes = maxImageBytes,
            };

            var items = new List<CleanupCandidate>(count);
            for (var idx = 0; idx < count; idx++)
            {
                var id = Key(rng.NextGuid());
                var isFav = rng.NextInt(4) == 0;
                double ageDays = rng.NextInt(5) switch
                {
                    0 => rng.NextRange(35, 90),
                    1 => rng.NextRange(10, 25),
                    _ => rng.NextRange(0, 5) + rng.NextInt(600) / 86_400.0,
                };
                var createdAt = baseNow - ageDays * 86_400.0 - idx;
                var isImg = rng.NextInt(3) == 0;
                if (isImg)
                {
                    var fileIdx = rng.NextInt(fileSizes.Length);
                    items.Add(new CleanupCandidate(id, 0, fileSizes[fileIdx], $"img_{fileIdx}.png", createdAt, isFav));
                }
                else
                {
                    var textLen = rng.NextRange(10, 95);
                    items.Add(new CleanupCandidate(id, textLen, 0, null, createdAt, isFav));
                }
            }

            var ordered = items.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
            var plan = CleanupPlanner.Plan(ordered, limits, baseNow);
            var removedSet = plan.Ids.ToHashSet(StringComparer.Ordinal);
            var kept = ordered.Where(c => !removedSet.Contains(c.Id)).ToList();
            var removed = ordered.Where(c => removedSet.Contains(c.Id)).ToList();

            combined.Mix(plan.Ids.Count);
            combined.Mix(plan.Result.TextBytes);
            combined.Mix(plan.Result.ImageBytes);
            foreach (var id in plan.Ids) combined.Mix(id);

            string? err = null;
            void Fail(string msg) => err ??= $"[BudgetCleanup PBT] seed={seed} limits(ret={retentionDays},cnt={maxCount},txt={maxTextBytes},img={maxImageBytes}): {msg}";

            if (plan.Result.RecordCount != plan.Ids.Count)
                Fail($"Result.RecordCount({plan.Result.RecordCount}) != Ids.Count({plan.Ids.Count})");
            if (plan.Result.TextBytes != removed.Sum(c => c.TextBytes))
                Fail($"Result.TextBytes({plan.Result.TextBytes}) != sum({removed.Sum(c => c.TextBytes)})");
            if (removed.Any(c => c.IsFavorite))
                Fail("收藏记录被预算清理误删");

            var keptNonFav = kept.Where(c => !c.IsFavorite).ToList();
            if (keptNonFav.Count > maxCount)
                Fail($"清理后普通记录数({keptNonFav.Count}) > maxCount({maxCount})");
            if (keptNonFav.Sum(c => c.TextBytes) > maxTextBytes)
                Fail($"清理后普通文本总量({keptNonFav.Sum(c => c.TextBytes)}) > maxTextBytes({maxTextBytes})");
            var keptImgBytes = keptNonFav.Where(c => c.ImagePath is not null).GroupBy(c => c.ImagePath!).Sum(g => g.Max(c => c.ImageBytes));
            if (keptImgBytes > maxImageBytes)
                Fail($"清理后普通图片总量({keptImgBytes}) > maxImageBytes({maxImageBytes})");
            if (retentionDays > 0 && keptNonFav.Any(c => c.CreatedAt < baseNow - retentionDays * 86_400.0 - 60.0))
                Fail($"清理后仍残留超过 retentionDays={retentionDays} 的过期记录");

            // 共享图片安全：FreedImagePaths 必须精确等于全部引用（含收藏）均被删的路径
            var totalRefs = ordered.Where(c => c.ImagePath is not null).GroupBy(c => c.ImagePath!).ToDictionary(g => g.Key, g => g.Count());
            var removedRefs = removed.Where(c => c.ImagePath is not null).GroupBy(c => c.ImagePath!).ToDictionary(g => g.Key, g => g.Count());
            var expectedFreed = removedRefs.Where(kv => kv.Value == totalRefs[kv.Key]).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
            if (!plan.FreedImagePaths.ToHashSet(StringComparer.Ordinal).SetEquals(expectedFreed))
                Fail("FreedImagePaths 与共享引用分析不一致");

            // 幂等性
            var second = CleanupPlanner.Plan(kept, limits, baseNow);
            if (second.Ids.Count != 0)
                Fail($"清理不满足幂等性：第二次仍删掉 {second.Ids.Count} 条");

            if (err is not null)
            {
                if (AuditAll) { auditFailures.Add(err); continue; }
                Assert.Fail(err);
            }
        }

        output.WriteLine($"STORE_PBT_BUDGET_DIGEST {combined.Hex}");
        if (auditFailures.Count > 0)
            Assert.Fail($"[BudgetCleanup PBT AUDIT] {auditFailures.Count}/{seeds.Length} failed:\n" + string.Join('\n', auditFailures.Take(10)));
    }

    // MARK: - 2. Reference Model vs Live HistoryStore State Machine

    private enum StoreCommandKind
    {
        UpsertText,
        UpsertLink,
        UpsertImage,
        UpsertToDeletedGroup,
        SetFavorite,
        MarkUsed,
        UpdateImageOcr,
        DeleteSingle,
        DeleteBatch,
        CreateGroup,
        UpdateGroup,
        SetGroupMembership,
        DeleteGroup,
        SaveTodo,
        DeleteTodo,
        SaveQr,
        DeleteQr,
        UpdateLimitsAndEnforce,
        ReopenDatabase,
    }

    private sealed record StoreCommand(
        StoreCommandKind Kind,
        int A = 0,
        int B = 0,
        bool Flag1 = false,
        bool Flag2 = false,
        int? Opt1 = null,
        int? Opt2 = null,
        HistoryFilter Filter = HistoryFilter.All,
        int[]? Picks = null)
    {
        public override string ToString() => $"{Kind}(a={A},b={B},f1={Flag1},f2={Flag2},o1={Opt1},o2={Opt2},filter={Filter})";
    }

    private sealed class ModelRecord
    {
        public required Guid Id { get; init; }
        public required ClipboardKind Kind { get; init; }
        public required string Preview { get; init; }
        public string? Text { get; init; }
        public string? UrlString { get; init; }
        public string? ImagePath { get; init; }
        public long ImageBytes { get; init; }
        public required string ContentHash { get; init; }
        public double CreatedAt { get; set; }
        public double? LastUsedAt { get; set; }
        public double? FavoritedAt { get; set; }
        public string? OcrText { get; set; }
        public double? OcrIndexedAt { get; set; }
        public bool HasRichText { get; init; }
        public bool IsFavorite => FavoritedAt is not null;
        public long TextBytes => Encoding.UTF8.GetByteCount(Text ?? "");
    }

    private sealed class ModelGroup
    {
        public required Guid Id { get; init; }
        public required string Name { get; set; }
        public int ColorIndex { get; set; }
        public double CreatedAt { get; init; }
        public double UpdatedAt { get; set; }
    }

    private sealed class ModelTodo
    {
        public required Guid Id { get; init; }
        public required string Title { get; init; }
        public required string Detail { get; init; }
        public bool Completed { get; init; }
        public required string Category { get; init; }
        public Guid? SourceId { get; init; }
        public double CreatedAt { get; init; }
    }

    private sealed class ModelQr
    {
        public required Guid Id { get; init; }
        public required string Content { get; init; }
        public required string ImagePath { get; init; }
        public Guid? SourceId { get; init; }
        public double CreatedAt { get; init; }
    }

    private sealed class ReferenceModel(ClipboardHistoryLimits limits)
    {
        public Dictionary<Guid, ModelRecord> Records { get; } = new();
        public Dictionary<Guid, ModelGroup> Groups { get; } = new();
        public Dictionary<Guid, Dictionary<Guid, double>> GroupMembers { get; } = new();
        public Dictionary<Guid, ModelTodo> Todos { get; } = new();
        public Dictionary<Guid, ModelQr> QrCodes { get; } = new();
        public List<Guid> DeletedGroupIds { get; } = [];
        public ClipboardHistoryLimits Limits { get; set; } = limits;

        public bool IsGrouped(Guid recordId) => GroupMembers.Values.Any(m => m.ContainsKey(recordId));

        public List<ModelRecord> OrderedRecords(bool favoritesOnly = false)
        {
            var src = favoritesOnly ? Records.Values.Where(r => r.IsFavorite) : Records.Values;
            return src.OrderByDescending(r => favoritesOnly ? (r.FavoritedAt ?? r.CreatedAt) : r.CreatedAt)
                .ThenByDescending(r => Key(r.Id), StringComparer.Ordinal)
                .ToList();
        }

        public List<ModelGroup> OrderedGroups() =>
            Groups.Values
                .OrderByDescending(g => g.UpdatedAt)
                .ThenByDescending(g => Key(g.Id), StringComparer.Ordinal)
                .ToList();

        public ModelRecord? FindByHash(string hash) =>
            Records.Values
                .Where(r => r.ContentHash == hash)
                .OrderByDescending(r => r.CreatedAt)
                .ThenByDescending(r => Key(r.Id), StringComparer.Ordinal)
                .FirstOrDefault();

        public void AddMembership(IReadOnlyList<Guid> recordIds, Guid groupId, double timestamp)
        {
            if (!Groups.TryGetValue(groupId, out var group)) return;
            if (!GroupMembers.TryGetValue(groupId, out var members)) GroupMembers[groupId] = members = new();
            for (var offset = 0; offset < recordIds.Count; offset++)
            {
                var rid = recordIds[offset];
                if (!Records.TryGetValue(rid, out var rec)) continue;
                rec.FavoritedAt ??= timestamp;
                members.TryAdd(rid, timestamp - offset * 0.000_001);
            }
            group.UpdatedAt = Math.Max(group.UpdatedAt, timestamp);
        }

        public CleanupResult ApplyCleanup(ClipboardHistoryLimits limits, double now)
        {
            var all = Records.Values
                .OrderBy(r => r.CreatedAt)
                .ThenBy(r => Key(r.Id), StringComparer.Ordinal)
                .Select(r => new CleanupCandidate(Key(r.Id), r.TextBytes, r.ImageBytes, r.ImagePath, r.CreatedAt, r.IsFavorite || IsGrouped(r.Id)))
                .ToList();
            var plan = CleanupPlanner.Plan(all, limits, now);
            foreach (var idStr in plan.Ids)
            {
                var id = Guid.Parse(idStr);
                Records.Remove(id);
                foreach (var m in GroupMembers.Values) m.Remove(id);
            }
            return plan.Result;
        }

        public HistoryUsage ExpectedUsage()
        {
            var textBytes = Records.Values.Sum(r => r.TextBytes);
            var imgCount = Records.Values.Count(r => r.Kind == ClipboardKind.Image);
            var imgBytes = Records.Values
                .Where(r => r.ImagePath is not null)
                .GroupBy(r => r.ImagePath!)
                .Sum(g => g.Max(r => r.ImageBytes));
            return new HistoryUsage(Records.Count, textBytes, imgBytes, imgCount);
        }

        public ulong Digest(double baseNow)
        {
            var h = new Fnv1a64();
            var recs = OrderedRecords();
            h.Mix(recs.Count);
            foreach (var r in recs)
            {
                h.Mix(Key(r.Id));
                h.Mix(r.Kind.ToStorage());
                h.Mix(r.ContentHash);
                h.MixOptional(r.Text);
                h.MixOptional(r.ImagePath);
                h.Mix((long)Math.Round(r.CreatedAt - baseNow, MidpointRounding.AwayFromZero));
                h.Mix(r.IsFavorite ? 1 : 0);
                h.MixOptional(r.OcrText);
                h.Mix(r.HasRichText ? 1 : 0);
            }
            var grps = OrderedGroups();
            h.Mix(grps.Count);
            foreach (var g in grps)
            {
                h.Mix(Key(g.Id));
                h.Mix(g.Name);
                h.Mix(g.ColorIndex);
                var mems = GroupMembers.GetValueOrDefault(g.Id)?.Keys.Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToList() ?? [];
                h.Mix(mems.Count);
                foreach (var m in mems) h.Mix(m);
            }
            var tds = Todos.Values.OrderBy(t => Key(t.Id), StringComparer.Ordinal).ToList();
            h.Mix(tds.Count);
            foreach (var t in tds)
            {
                h.Mix(Key(t.Id));
                h.Mix(t.Title);
                h.MixOptional(t.SourceId is { } sid ? Key(sid) : null);
            }
            var qrs = QrCodes.Values.OrderBy(q => Key(q.Id), StringComparer.Ordinal).ToList();
            h.Mix(qrs.Count);
            foreach (var q in qrs)
            {
                h.Mix(Key(q.Id));
                h.Mix(q.Content);
                h.Mix(q.ImagePath);
                h.MixOptional(q.SourceId is { } sid ? Key(sid) : null);
            }
            return h.Value;
        }
    }

    private static readonly string[] TextPool =
    [
        "alpha note", "beta snippet", "gamma swift csharp", "delta clipboard",
        "epsilon 中文搜索", "zeta 日本語テスト", "eta emoji 🚀🔥", "theta multi\nline",
        "iota spaces   trim", "kappa duplicate-target",
    ];
    private static readonly string[] LinkPool =
    [
        "https://akang.store/pasteplus", "https://example.com/docs?v=1",
        "https://github.com/akang-store/pasteplus", "https://swift.org/blog",
    ];
    private static readonly string[] GroupNamePool = ["Work", "Design", "  ", "收藏夹A", "Pinned Snippets", "Refs"];
    private static readonly string[] OcrPool = ["invoice 2026", "截图文字识别", "   ", "hello ocr world"];

    private static List<StoreCommand> GenerateStoreCommands(ref SplitMix64 rng, int count)
    {
        var cmds = new List<StoreCommand>(count);
        HistoryFilter[] filters = [HistoryFilter.All, HistoryFilter.Text, HistoryFilter.Link, HistoryFilter.Image, HistoryFilter.TextAndLink];
        for (var i = 0; i < count; i++)
        {
            var roll = rng.NextInt(100);
            if (roll < 22)
            {
                var ageDays = rng.NextInt(6) == 0 ? new[] { 35, 12 }[rng.NextInt(2)] : 0;
                int? toGroup = rng.NextInt(4) == 0 ? rng.NextInt(4) : null;
                cmds.Add(new StoreCommand(StoreCommandKind.UpsertText, A: rng.NextInt(TextPool.Length), B: ageDays, Flag1: rng.NextBool(), Opt1: toGroup));
            }
            else if (roll < 31)
            {
                int? toGroup = rng.NextInt(5) == 0 ? rng.NextInt(4) : null;
                cmds.Add(new StoreCommand(StoreCommandKind.UpsertLink, A: rng.NextInt(LinkPool.Length), Opt1: toGroup));
            }
            else if (roll < 46)
            {
                var slot = rng.NextInt(5);
                int? shared = rng.NextInt(4) == 0 ? rng.NextInt(3) : null;
                int? toGroup = rng.NextInt(5) == 0 ? rng.NextInt(4) : null;
                cmds.Add(new StoreCommand(StoreCommandKind.UpsertImage, A: slot, Flag1: rng.NextBool(), Opt1: shared, Opt2: toGroup));
            }
            else if (roll < 49)
            {
                cmds.Add(new StoreCommand(StoreCommandKind.UpsertToDeletedGroup, A: rng.NextInt(TextPool.Length)));
            }
            else if (roll < 58)
            {
                cmds.Add(new StoreCommand(StoreCommandKind.SetFavorite, A: rng.NextInt(12), Flag1: rng.NextBool()));
            }
            else if (roll < 63)
            {
                cmds.Add(new StoreCommand(StoreCommandKind.MarkUsed, A: rng.NextInt(12), Flag1: rng.NextBool()));
            }
            else if (roll < 67)
            {
                int? ocrSlot = rng.NextInt(4) == 0 ? null : rng.NextInt(OcrPool.Length);
                cmds.Add(new StoreCommand(StoreCommandKind.UpdateImageOcr, A: rng.NextInt(12), Opt1: ocrSlot));
            }
            else if (roll < 73)
            {
                cmds.Add(new StoreCommand(StoreCommandKind.DeleteSingle, A: rng.NextInt(12)));
            }
            else if (roll < 78)
            {
                var filter = filters[rng.NextInt(filters.Length)];
                var favOnly = rng.NextInt(3) == 0;
                var incFav = favOnly || rng.NextInt(3) == 0;
                cmds.Add(new StoreCommand(StoreCommandKind.DeleteBatch, Flag1: favOnly, Flag2: incFav, Filter: filter));
            }
            else if (roll < 84)
            {
                var pickCount = rng.NextRange(0, 4);
                var picks = new int[pickCount];
                for (var k = 0; k < pickCount; k++) picks[k] = rng.NextInt(12);
                cmds.Add(new StoreCommand(StoreCommandKind.CreateGroup, A: rng.NextInt(GroupNamePool.Length), B: rng.NextRange(-2, 10), Picks: picks));
            }
            else if (roll < 87)
            {
                int? nameSlot = rng.NextBool() ? rng.NextInt(GroupNamePool.Length) : null;
                int? color = rng.NextBool() ? rng.NextRange(-1, 9) : null;
                cmds.Add(new StoreCommand(StoreCommandKind.UpdateGroup, A: rng.NextInt(6), Opt1: nameSlot, Opt2: color));
            }
            else if (roll < 92)
            {
                var pickCount = rng.NextRange(1, 4);
                var picks = new int[pickCount];
                for (var k = 0; k < pickCount; k++) picks[k] = rng.NextInt(12);
                cmds.Add(new StoreCommand(StoreCommandKind.SetGroupMembership, A: rng.NextInt(6), Flag1: rng.NextBool(), Picks: picks));
            }
            else if (roll < 94)
            {
                cmds.Add(new StoreCommand(StoreCommandKind.DeleteGroup, A: rng.NextInt(6)));
            }
            else if (roll < 96)
            {
                int? srcPick = rng.NextBool() ? rng.NextInt(12) : null;
                if (rng.NextBool()) cmds.Add(new StoreCommand(StoreCommandKind.SaveTodo, A: rng.NextInt(4), Opt1: srcPick));
                else cmds.Add(new StoreCommand(StoreCommandKind.SaveQr, A: rng.NextInt(4), Opt1: srcPick));
            }
            else if (roll < 97)
            {
                if (rng.NextBool()) cmds.Add(new StoreCommand(StoreCommandKind.DeleteTodo, A: rng.NextInt(6)));
                else cmds.Add(new StoreCommand(StoreCommandKind.DeleteQr, A: rng.NextInt(6)));
            }
            else if (roll < 99)
            {
                var mc = rng.NextRange(2, 10);
                var rd = new[] { 0, 7, 30 }[rng.NextInt(3)];
                cmds.Add(new StoreCommand(StoreCommandKind.UpdateLimitsAndEnforce, A: mc, B: rd));
            }
            else
            {
                cmds.Add(new StoreCommand(StoreCommandKind.ReopenDatabase));
            }
        }
        return cmds;
    }

    private static (string? Failure, ulong Digest) EvaluateStoreCommands(ulong seed, List<StoreCommand> commands)
    {
        var idRng = new SplitMix64(seed ^ 0x5A5A_1234_5678_9ABCUL);
        var baseNow = (double)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var clock = new ManualClock(UnixTime.FromSeconds(baseNow));
        var stepTime = baseNow - 600.0;
        var trace = new List<string>(commands.Count);
        var initialLimits = ClipboardHistoryLimits.Default with { RetentionDays = 30, MaximumRecordCount = 6 };
        var model = new ReferenceModel(initialLimits);

        using var dir = new TestData.TempDirectory();
        var imagesDir = dir.File("Images");
        var qrsDir = dir.File("QRCodes");
        Directory.CreateDirectory(imagesDir);
        Directory.CreateDirectory(qrsDir);
        var dbPath = dir.File("database.sqlite3");
        var images = new ImageFileStore(imagesDir);
        var store = HistoryStore.Open(dbPath, images, clock);

        try
        {
            (string?, ulong) Fail(string reason) => ($"seed={seed}\n{reason}\nTrace:\n{string.Join('\n', trace)}", model.Digest(baseNow));

            HashSet<string> ManagedDiskImageFiles() =>
                Directory.Exists(imagesDir)
                    ? Directory.GetFiles(imagesDir)
                        .Select(Path.GetFileName)
                        .Where(n => n is not null && !n.EndsWith(".pasteboard", StringComparison.OrdinalIgnoreCase) && !n.Contains(".tmp-", StringComparison.Ordinal))
                        .Select(n => n!)
                        .ToHashSet(StringComparer.Ordinal)
                    : [];

            string? VerifyEquivalence(string stepLabel, bool checkBudgets)
            {
                var usage = store.Usage();
                var expUsage = model.ExpectedUsage();
                if (usage != expUsage)
                    return $"{stepLabel}: Usage 不一致 actual={usage} expected={expUsage}";

                (List<ClipboardRecord> Records, int Total) FetchAllPaged(HistoryFilter filter, bool favOnly, bool exclFolder)
                {
                    var collected = new List<ClipboardRecord>();
                    var seen = new HashSet<Guid>();
                    var offset = 0;
                    var total = 0;
                    var pages = 0;
                    while (true)
                    {
                        pages++;
                        if (pages > 200) throw new InvalidOperationException("分页死循环");
                        var page = store.Query(new HistoryQuery("", filter, favOnly, offset, 3, exclFolder));
                        if (pages == 1) total = page.TotalCount;
                        else if (page.TotalCount != total) throw new InvalidOperationException($"分页 totalCount 漂移 {total}->{page.TotalCount}");
                        foreach (var r in page.Records)
                        {
                            if (!seen.Add(r.Id)) throw new InvalidOperationException($"分页出现重复记录 {r.Id}");
                            collected.Add(r);
                        }
                        if (!page.HasMore) break;
                        offset += page.Records.Count;
                    }
                    return (collected, total);
                }

                var (actualAll, totalAll) = FetchAllPaged(HistoryFilter.All, false, false);
                var expectedAll = model.OrderedRecords(false);
                if (totalAll != expectedAll.Count || actualAll.Count != expectedAll.Count)
                    return $"{stepLabel}: 总记录数不一致 actual={actualAll.Count}(total={totalAll}) expected={expectedAll.Count}";
                for (var i = 0; i < actualAll.Count; i++)
                {
                    var a = actualAll[i];
                    var e = expectedAll[i];
                    if (a.Id != e.Id || a.Kind != e.Kind || a.ContentHash != e.ContentHash || a.Text != e.Text
                        || a.UrlString != e.UrlString || a.ImagePath != e.ImagePath
                        || a.IsFavorite != e.IsFavorite || a.OcrText != e.OcrText || a.HasRichText != e.HasRichText)
                    {
                        return $"{stepLabel}: 记录不一致 id={a.Id} vs {e.Id} hash={a.ContentHash} vs {e.ContentHash} fav={a.IsFavorite} vs {e.IsFavorite} img={a.ImagePath} vs {e.ImagePath}";
                    }
                }

                var (actualFavs, totalFavs) = FetchAllPaged(HistoryFilter.All, true, false);
                var expectedFavs = model.OrderedRecords(true);
                if (totalFavs != expectedFavs.Count || !actualFavs.Select(r => r.Id).SequenceEqual(expectedFavs.Select(r => r.Id)))
                    return $"{stepLabel}: 收藏分页不一致";

                var (actualUngrouped, totalUngrouped) = FetchAllPaged(HistoryFilter.All, false, true);
                var expectedUngrouped = expectedAll.Where(r => !model.IsGrouped(r.Id)).ToList();
                if (totalUngrouped != expectedUngrouped.Count || !actualUngrouped.Select(r => r.Id).SequenceEqual(expectedUngrouped.Select(r => r.Id)))
                    return $"{stepLabel}: ExcludingFolderMembers 分页不一致";

                var actualGroups = store.FetchGroups();
                var expectedGroups = model.OrderedGroups();
                if (!actualGroups.Select(g => g.Group.Id).SequenceEqual(expectedGroups.Select(g => g.Id)))
                    return $"{stepLabel}: 分组列表顺序或集合不一致";
                for (var i = 0; i < actualGroups.Count; i++)
                {
                    var ag = actualGroups[i];
                    var eg = expectedGroups[i];
                    var expMembers = model.GroupMembers.GetValueOrDefault(eg.Id) ?? [];
                    if (ag.Group.Name != eg.Name || ag.Group.ColorIndex != eg.ColorIndex || ag.MemberCount != expMembers.Count)
                        return $"{stepLabel}: 分组 {eg.Id} 属性不一致";
                    var members = store.ListGroupRecordsForExport(eg.Id);
                    var expOrdered = expMembers
                        .OrderByDescending(kv => kv.Value)
                        .ThenByDescending(kv => Key(kv.Key), StringComparer.Ordinal)
                        .Select(kv => kv.Key)
                        .ToList();
                    if (!members.Select(m => m.Id).SequenceEqual(expOrdered))
                        return $"{stepLabel}: 分组 {eg.Id} 成员顺序不一致";
                    if (members.Any(m => !m.IsFavorite))
                        return $"{stepLabel}: 违背「收藏夹成员必已收藏」不变量 group={eg.Id}";
                }

                var idx = store.FetchGroupMembershipIndex();
                foreach (var (rid, gids) in idx)
                {
                    if (!model.Records.TryGetValue(rid, out var rec)) return $"{stepLabel}: 孤儿分组成员 {rid}";
                    if (!rec.IsFavorite) return $"{stepLabel}: 成员索引中存在未收藏记录 {rid}";
                    if (gids.Any(gid => !model.Groups.ContainsKey(gid))) return $"{stepLabel}: 成员索引指向已删除分组";
                }

                var expectedFiles = model.Records.Values.Where(r => r.ImagePath is not null).Select(r => r.ImagePath!).ToHashSet(StringComparer.Ordinal);
                var actualFiles = ManagedDiskImageFiles();
                if (!actualFiles.SetEquals(expectedFiles))
                    return $"{stepLabel}: 磁盘图片文件与 SQLite 引用失同步 actual=[{string.Join(',', actualFiles.Order())}] expected=[{string.Join(',', expectedFiles.Order())}]";

                var actualTodos = store.Todos().Select(t => t.Id).OrderBy(Key, StringComparer.Ordinal).ToList();
                var expectedTodos = model.Todos.Keys.OrderBy(Key, StringComparer.Ordinal).ToList();
                if (!actualTodos.SequenceEqual(expectedTodos))
                    return $"{stepLabel}: todos 集合不一致";

                var actualQrs = store.QrCodes().Select(q => q.Id).OrderBy(Key, StringComparer.Ordinal).ToList();
                var expectedQrs = model.QrCodes.Keys.OrderBy(Key, StringComparer.Ordinal).ToList();
                if (!actualQrs.SequenceEqual(expectedQrs))
                    return $"{stepLabel}: qr_codes 集合不一致";

                if (checkBudgets)
                {
                    var nonFavNonGrouped = model.Records.Values.Where(r => !r.IsFavorite && !model.IsGrouped(r.Id)).ToList();
                    if (nonFavNonGrouped.Count > model.Limits.MaximumRecordCount)
                        return $"{stepLabel}: 普通记录数({nonFavNonGrouped.Count})超过上限({model.Limits.MaximumRecordCount})";
                    if (model.Limits.RetentionDays > 0)
                    {
                        var cutoff = baseNow - model.Limits.RetentionDays * 86_400.0 - 60.0;
                        if (nonFavNonGrouped.Any(r => r.CreatedAt < cutoff))
                            return $"{stepLabel}: 仍有超过 retentionDays={model.Limits.RetentionDays} 的普通记录";
                    }
                }
                return null;
            }

            for (var stepIdx = 0; stepIdx < commands.Count; stepIdx++)
            {
                stepTime += 1.0;
                var now = stepTime;
                var cmd = commands[stepIdx];
                trace.Add($"  #{stepIdx}: {cmd}");
                var shouldCheckBudgets = false;

                try
                {
                    switch (cmd.Kind)
                    {
                        case StoreCommandKind.UpsertText:
                        {
                            var text = TextPool[cmd.A];
                            var hash = ContentHasher.Hash(ClipboardKind.Text, Encoding.UTF8.GetBytes(text));
                            var createdAt = cmd.B > 0 ? (baseNow - cmd.B * 86_400.0 - stepIdx) : now;
                            var newId = idRng.NextGuid();
                            var groups = model.OrderedGroups();
                            Guid? targetGroupId = cmd.Opt1 is { } gs && groups.Count > 0 ? groups[gs % groups.Count].Id : null;

                            var rec = new ClipboardRecord
                            {
                                Id = newId,
                                Kind = ClipboardKind.Text,
                                Preview = text.Length <= 240 ? text : text[..240],
                                Text = text,
                                ContentHash = hash,
                                CreatedAt = UnixTime.FromSeconds(createdAt),
                                HasRichText = cmd.Flag1,
                            };
                            store.Upsert(rec, model.Limits, addingToGroup: targetGroupId);

                            var existing = model.FindByHash(hash);
                            var canonicalId = existing?.Id ?? newId;
                            var mergedCreated = existing is not null ? Math.Max(existing.CreatedAt, createdAt) : createdAt;
                            model.Records[canonicalId] = new ModelRecord
                            {
                                Id = canonicalId,
                                Kind = ClipboardKind.Text,
                                Preview = rec.Preview,
                                Text = text,
                                ImagePath = existing?.ImagePath,
                                ImageBytes = existing?.ImageBytes ?? 0,
                                ContentHash = hash,
                                CreatedAt = mergedCreated,
                                LastUsedAt = existing?.LastUsedAt,
                                FavoritedAt = existing?.FavoritedAt,
                                OcrText = existing?.OcrText,
                                OcrIndexedAt = existing?.OcrIndexedAt,
                                HasRichText = cmd.Flag1,
                            };
                            if (targetGroupId is { } gid) model.AddMembership([canonicalId], gid, mergedCreated);
                            model.ApplyCleanup(model.Limits, baseNow);
                            shouldCheckBudgets = true;
                            break;
                        }
                        case StoreCommandKind.UpsertLink:
                        {
                            var url = LinkPool[cmd.A];
                            var hash = ContentHasher.Hash(ClipboardKind.Link, Encoding.UTF8.GetBytes(url));
                            var newId = idRng.NextGuid();
                            var groups = model.OrderedGroups();
                            Guid? targetGroupId = cmd.Opt1 is { } gs && groups.Count > 0 ? groups[gs % groups.Count].Id : null;

                            var rec = new ClipboardRecord
                            {
                                Id = newId,
                                Kind = ClipboardKind.Link,
                                Preview = url,
                                Text = url,
                                UrlString = url,
                                ContentHash = hash,
                                CreatedAt = UnixTime.FromSeconds(now),
                            };
                            store.Upsert(rec, model.Limits, addingToGroup: targetGroupId);

                            var existing = model.FindByHash(hash);
                            var canonicalId = existing?.Id ?? newId;
                            var mergedCreated = existing is not null ? Math.Max(existing.CreatedAt, now) : now;
                            model.Records[canonicalId] = new ModelRecord
                            {
                                Id = canonicalId,
                                Kind = ClipboardKind.Link,
                                Preview = url,
                                Text = url,
                                UrlString = url,
                                ImagePath = existing?.ImagePath,
                                ImageBytes = existing?.ImageBytes ?? 0,
                                ContentHash = hash,
                                CreatedAt = mergedCreated,
                                LastUsedAt = existing?.LastUsedAt,
                                FavoritedAt = existing?.FavoritedAt,
                                OcrText = existing?.OcrText,
                                OcrIndexedAt = existing?.OcrIndexedAt,
                            };
                            if (targetGroupId is { } gid) model.AddMembership([canonicalId], gid, mergedCreated);
                            model.ApplyCleanup(model.Limits, baseNow);
                            shouldCheckBudgets = true;
                            break;
                        }
                        case StoreCommandKind.UpsertImage:
                        {
                            var slot = cmd.A;
                            var withSidecar = cmd.Flag1;
                            var fileSeed = cmd.Opt1 ?? slot;
                            var png = MakeValidPng(fileSeed + 10);
                            var sidecar = withSidecar ? Encoding.UTF8.GetBytes($"pb-{fileSeed}-{slot}") : null;
                            var fileHash = ContentHasher.Hash(ClipboardKind.Image, png);
                            var fileName = $"{fileHash}{(withSidecar ? ".source" : "")}.png";
                            var hash = cmd.Opt1 is not null
                                ? ContentHasher.Hash(ClipboardKind.Image, Encoding.UTF8.GetBytes($"shared-{slot}-file-{fileSeed}-{(withSidecar ? "true" : "false")}")) + ".png"
                                : fileName;
                            var newId = idRng.NextGuid();
                            var groups = model.OrderedGroups();
                            Guid? targetGroupId = cmd.Opt2 is { } gs && groups.Count > 0 ? groups[gs % groups.Count].Id : null;

                            var rec = new ClipboardRecord
                            {
                                Id = newId,
                                Kind = ClipboardKind.Image,
                                Preview = $"Image {slot}",
                                ImagePath = fileName,
                                ContentHash = hash,
                                CreatedAt = UnixTime.FromSeconds(now),
                            };
                            store.Upsert(rec, model.Limits, addingToGroup: targetGroupId, imageBytes: png, rawSnapshot: sidecar);

                            var existing = model.FindByHash(hash);
                            var canonicalId = existing?.Id ?? newId;
                            var mergedCreated = existing is not null ? Math.Max(existing.CreatedAt, now) : now;
                            var storedSize = png.LongLength + (sidecar?.LongLength ?? 0);
                            // 若磁盘已有同名文件（含可能已存在的侧车），取与实际一致的大小
                            var liveSize = images.SizeOf(fileName);
                            model.Records[canonicalId] = new ModelRecord
                            {
                                Id = canonicalId,
                                Kind = ClipboardKind.Image,
                                Preview = $"Image {slot}",
                                ImagePath = fileName,
                                ImageBytes = liveSize > 0 ? liveSize : storedSize,
                                ContentHash = hash,
                                CreatedAt = mergedCreated,
                                LastUsedAt = existing?.LastUsedAt,
                                FavoritedAt = existing?.FavoritedAt,
                                OcrText = existing?.OcrText,
                                OcrIndexedAt = existing?.OcrIndexedAt,
                            };
                            if (targetGroupId is { } gid) model.AddMembership([canonicalId], gid, mergedCreated);
                            model.ApplyCleanup(model.Limits, baseNow);
                            shouldCheckBudgets = true;
                            break;
                        }
                        case StoreCommandKind.UpsertToDeletedGroup:
                        {
                            if (model.DeletedGroupIds.Count == 0) continue;
                            var staleGroupId = model.DeletedGroupIds[^1];
                            var text = TextPool[cmd.A];
                            var hash = ContentHasher.Hash(ClipboardKind.Text, Encoding.UTF8.GetBytes(text));
                            var newId = idRng.NextGuid();
                            var rec = new ClipboardRecord
                            {
                                Id = newId,
                                Kind = ClipboardKind.Text,
                                Preview = text,
                                Text = text,
                                ContentHash = hash,
                                CreatedAt = UnixTime.FromSeconds(now),
                            };
                            store.Upsert(rec, model.Limits, addingToGroup: staleGroupId);
                            var existing = model.FindByHash(hash);
                            var canonicalId = existing?.Id ?? newId;
                            var mergedCreated = existing is not null ? Math.Max(existing.CreatedAt, now) : now;
                            model.Records[canonicalId] = new ModelRecord
                            {
                                Id = canonicalId,
                                Kind = ClipboardKind.Text,
                                Preview = text,
                                Text = text,
                                ImagePath = existing?.ImagePath,
                                ImageBytes = existing?.ImageBytes ?? 0,
                                ContentHash = hash,
                                CreatedAt = mergedCreated,
                                LastUsedAt = existing?.LastUsedAt,
                                FavoritedAt = existing?.FavoritedAt,
                                OcrText = existing?.OcrText,
                                OcrIndexedAt = existing?.OcrIndexedAt,
                            };
                            model.ApplyCleanup(model.Limits, baseNow);
                            shouldCheckBudgets = true;
                            break;
                        }
                        case StoreCommandKind.SetFavorite:
                        {
                            var recs = model.OrderedRecords();
                            if (recs.Count == 0) continue;
                            var rec = recs[cmd.A % recs.Count];
                            store.SetFavorite(rec.Id, cmd.Flag1 ? UnixTime.FromSeconds(now) : null, cmd.Flag1 ? null : model.Limits);
                            rec.FavoritedAt = cmd.Flag1 ? now : null;
                            if (!cmd.Flag1)
                            {
                                foreach (var m in model.GroupMembers.Values) m.Remove(rec.Id);
                                model.ApplyCleanup(model.Limits, baseNow);
                                shouldCheckBudgets = true;
                            }
                            break;
                        }
                        case StoreCommandKind.MarkUsed:
                        {
                            var recs = model.OrderedRecords();
                            if (recs.Count == 0) continue;
                            var rec = recs[cmd.A % recs.Count];
                            store.MarkUsed(rec.Id, UnixTime.FromSeconds(now), cmd.Flag1);
                            rec.LastUsedAt = now;
                            if (!cmd.Flag1) rec.CreatedAt = now;
                            break;
                        }
                        case StoreCommandKind.UpdateImageOcr:
                        {
                            var imgRecs = model.OrderedRecords().Where(r => r.Kind == ClipboardKind.Image).ToList();
                            if (imgRecs.Count == 0) continue;
                            var rec = imgRecs[cmd.A % imgRecs.Count];
                            var rawOcr = cmd.Opt1 is { } oi ? OcrPool[oi] : null;
                            var trimmed = rawOcr?.Trim();
                            var stored = string.IsNullOrEmpty(trimmed) ? "" : trimmed;
                            store.UpdateImageOcrText(rec.Id, rawOcr, UnixTime.FromSeconds(now));
                            rec.OcrText = stored;
                            rec.OcrIndexedAt = now;
                            break;
                        }
                        case StoreCommandKind.DeleteSingle:
                        {
                            var recs = model.OrderedRecords();
                            if (recs.Count == 0) continue;
                            var target = recs[cmd.A % recs.Count];
                            store.Delete(target.Id);
                            model.Records.Remove(target.Id);
                            foreach (var m in model.GroupMembers.Values) m.Remove(target.Id);
                            break;
                        }
                        case StoreCommandKind.DeleteBatch:
                        {
                            var deletion = new HistoryDeletion(cmd.Filter, cmd.Flag1, cmd.Flag2);
                            var predicted = store.CountRecords(deletion);
                            var actual = store.DeleteRecords(deletion);
                            if (predicted != actual) return Fail($"步 #{stepIdx}: CountRecords({predicted}) != DeleteRecords({actual})");

                            var matchingIds = model.Records.Values.Where(r =>
                            {
                                var kindOk = cmd.Filter switch
                                {
                                    HistoryFilter.All => true,
                                    HistoryFilter.Text => r.Kind == ClipboardKind.Text,
                                    HistoryFilter.Link => r.Kind == ClipboardKind.Link,
                                    HistoryFilter.Image => r.Kind == ClipboardKind.Image,
                                    HistoryFilter.File => r.Kind == ClipboardKind.File,
                                    HistoryFilter.TextAndLink => r.Kind is ClipboardKind.Text or ClipboardKind.Link,
                                    _ => true,
                                };
                                if (!kindOk) return false;
                                if (cmd.Flag1) return r.IsFavorite;
                                if (cmd.Flag2) return true;
                                return !r.IsFavorite && !model.IsGrouped(r.Id);
                            }).Select(r => r.Id).ToList();

                            if (actual != matchingIds.Count) return Fail($"步 #{stepIdx}: 批量删除条数({actual}) != 模型预期({matchingIds.Count})");
                            foreach (var id in matchingIds)
                            {
                                model.Records.Remove(id);
                                foreach (var m in model.GroupMembers.Values) m.Remove(id);
                            }
                            if (cmd.Filter == HistoryFilter.All && (cmd.Flag1 || cmd.Flag2))
                            {
                                model.DeletedGroupIds.AddRange(model.Groups.Keys);
                                model.Groups.Clear();
                                model.GroupMembers.Clear();
                            }
                            break;
                        }
                        case StoreCommandKind.CreateGroup:
                        {
                            var rawName = GroupNamePool[cmd.A];
                            var name = string.IsNullOrWhiteSpace(rawName) ? "New Folder" : rawName;
                            var gid = idRng.NextGuid();
                            var recs = model.OrderedRecords();
                            var memberIds = new List<Guid>();
                            foreach (var p in cmd.Picks ?? [])
                            {
                                memberIds.Add(recs.Count > 0 && p % 5 != 4 ? recs[p % recs.Count].Id : idRng.NextGuid());
                            }
                            var group = new ClipboardGroup
                            {
                                Id = gid,
                                Name = name,
                                ColorIndex = cmd.B,
                                CreatedAt = UnixTime.FromSeconds(now),
                                UpdatedAt = UnixTime.FromSeconds(now),
                            };
                            store.CreateGroup(group, memberIds);
                            model.Groups[gid] = new ModelGroup
                            {
                                Id = gid,
                                Name = name,
                                ColorIndex = ClipboardGroupPalette.Normalize(cmd.B),
                                CreatedAt = now,
                                UpdatedAt = now,
                            };
                            model.GroupMembers[gid] = new();
                            model.AddMembership(memberIds, gid, now);
                            break;
                        }
                        case StoreCommandKind.UpdateGroup:
                        {
                            var grps = model.OrderedGroups();
                            if (grps.Count == 0) continue;
                            var g = grps[cmd.A % grps.Count];
                            var newName = cmd.Opt1 is { } ns ? GroupNamePool[ns] : null;
                            store.UpdateGroup(g.Id, newName, cmd.Opt2, UnixTime.FromSeconds(now));
                            if (newName is not null)
                            {
                                var trimmed = newName.Trim();
                                if (trimmed.Length > 0) g.Name = trimmed;
                            }
                            if (cmd.Opt2 is { } c) g.ColorIndex = ClipboardGroupPalette.Normalize(c);
                            g.UpdatedAt = Math.Max(g.UpdatedAt, now);
                            break;
                        }
                        case StoreCommandKind.SetGroupMembership:
                        {
                            var grps = model.OrderedGroups();
                            var recs = model.OrderedRecords();
                            if (grps.Count == 0 || recs.Count == 0) continue;
                            var g = grps[cmd.A % grps.Count];
                            var memberIds = (cmd.Picks ?? []).Select(p => recs[p % recs.Count].Id).ToList();
                            store.SetGroupMembership(memberIds, g.Id, cmd.Flag1, UnixTime.FromSeconds(now));
                            if (cmd.Flag1) model.AddMembership(memberIds, g.Id, now);
                            else foreach (var rid in memberIds) model.GroupMembers[g.Id].Remove(rid);
                            break;
                        }
                        case StoreCommandKind.DeleteGroup:
                        {
                            var grps = model.OrderedGroups();
                            if (grps.Count == 0) continue;
                            var g = grps[cmd.A % grps.Count];
                            store.DeleteGroup(g.Id);
                            model.Groups.Remove(g.Id);
                            model.GroupMembers.Remove(g.Id);
                            model.DeletedGroupIds.Add(g.Id);
                            break;
                        }
                        case StoreCommandKind.SaveTodo:
                        {
                            var recs = model.OrderedRecords();
                            Guid? srcId = cmd.Opt1 is { } sp && recs.Count > 0 ? recs[sp % recs.Count].Id : null;
                            var id = idRng.NextGuid();
                            var todo = new TodoRecord
                            {
                                Id = id,
                                Title = $"Todo {cmd.A}",
                                Detail = $"Detail {cmd.A}",
                                Completed = cmd.A % 2 == 1,
                                Category = "Work",
                                Priority = "normal",
                                SourceId = srcId,
                                Created = UnixTime.FromSeconds(now),
                            };
                            store.SaveTodo(todo);
                            model.Todos[id] = new ModelTodo
                            {
                                Id = id,
                                Title = todo.Title,
                                Detail = todo.Detail,
                                Completed = todo.Completed,
                                Category = todo.Category,
                                SourceId = srcId,
                                CreatedAt = now,
                            };
                            break;
                        }
                        case StoreCommandKind.DeleteTodo:
                        {
                            var tds = model.Todos.Values.OrderBy(t => Key(t.Id), StringComparer.Ordinal).ToList();
                            if (tds.Count == 0) continue;
                            var t = tds[cmd.A % tds.Count];
                            store.DeleteUtility(t.Id, qr: false);
                            model.Todos.Remove(t.Id);
                            break;
                        }
                        case StoreCommandKind.SaveQr:
                        {
                            var recs = model.OrderedRecords();
                            Guid? srcId = cmd.Opt1 is { } sp && recs.Count > 0 ? recs[sp % recs.Count].Id : null;
                            var id = idRng.NextGuid();
                            var fileName = $"qr_{Key(id)}.png";
                            File.WriteAllBytes(Path.Combine(qrsDir, fileName), MakeValidPng(cmd.A + 90));
                            var qr = new QrRecord(id, $"https://akang.store/qr/{cmd.A}", fileName, srcId, UnixTime.FromSeconds(now));
                            store.SaveQr(qr);
                            model.QrCodes[id] = new ModelQr { Id = id, Content = qr.Content, ImagePath = fileName, SourceId = srcId, CreatedAt = now };
                            break;
                        }
                        case StoreCommandKind.DeleteQr:
                        {
                            var qrs = model.QrCodes.Values.OrderBy(q => Key(q.Id), StringComparer.Ordinal).ToList();
                            if (qrs.Count == 0) continue;
                            var q = qrs[cmd.A % qrs.Count];
                            store.DeleteUtility(q.Id, qr: true);
                            model.QrCodes.Remove(q.Id);
                            break;
                        }
                        case StoreCommandKind.UpdateLimitsAndEnforce:
                        {
                            var newLimits = ClipboardHistoryLimits.Default with { RetentionDays = cmd.B, MaximumRecordCount = cmd.A };
                            var preview = store.PreviewCleanup(newLimits);
                            var settings = store.LoadSettings() with { HistoryLimits = newLimits };
                            var actual = store.SaveSettings(settings);
                            if (preview.RecordCount != actual.RecordCount || preview.TextBytes != actual.TextBytes || preview.ImageBytes != actual.ImageBytes)
                                return Fail($"步 #{stepIdx}: PreviewCleanup({preview}) != SaveSettings({actual})");
                            model.Limits = newLimits;
                            var exp = model.ApplyCleanup(newLimits, baseNow);
                            if (actual.RecordCount != exp.RecordCount || actual.TextBytes != exp.TextBytes || actual.ImageBytes != exp.ImageBytes)
                                return Fail($"步 #{stepIdx}: SaveSettings({actual}) != 模型预期({exp})");
                            shouldCheckBudgets = true;
                            break;
                        }
                        case StoreCommandKind.ReopenDatabase:
                        {
                            store.Dispose();
                            store = HistoryStore.Open(dbPath, images, clock);
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    return Fail($"步 #{stepIdx} 抛出异常: {ex.GetType().Name}: {ex.Message}");
                }

                if (VerifyEquivalence($"步 #{stepIdx} ({cmd})", shouldCheckBudgets) is { } err)
                    return Fail(err);
            }

            return (null, model.Digest(baseNow));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void StoreReferenceModelProperties_HoldAcrossRandomCommandSequences()
    {
        var trials = CustomTrials ?? 60;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0x5707_0001UL + (ulong)i).ToArray();
        var combined = new Fnv1a64();
        var auditFailures = new List<string>();

        foreach (var seed in seeds)
        {
            var rng = new SplitMix64(seed);
            var commands = GenerateStoreCommands(ref rng, rng.NextRange(28, 46));
            var (failure, digest) = EvaluateStoreCommands(seed, commands);
            combined.Mix(digest);
            if (failure is not null)
            {
                if (AuditAll)
                {
                    var headline = string.Join(" | ", failure.Split('\n').Take(2));
                    auditFailures.Add($"seed={seed}: {headline}");
                    continue;
                }
                var (minimal, reason) = Shrink(commands, failure, 1, c => EvaluateStoreCommands(seed, c).Failure, maxAttempts: 48);
                Assert.Fail($"[StoreReferenceModel PBT] seed={seed} 失败 (从 {commands.Count} 步缩减到 {minimal.Count} 步):\n{reason}");
            }
        }

        output.WriteLine($"STORE_PBT_MODEL_DIGEST {combined.Hex}");
        if (auditFailures.Count > 0)
            Assert.Fail($"[StoreReferenceModel PBT AUDIT] {auditFailures.Count}/{seeds.Length} failed:\n" + string.Join('\n', auditFailures));
    }

    // MARK: - 3. Backup Archive Round-Trip (Replace + Merge + Idempotence + Settings Isolation)

    private sealed record PopulatedSnapshot(
        IReadOnlyList<ClipboardRecord> Records,
        IReadOnlyList<ClipboardGroupSummary> Groups,
        Dictionary<Guid, List<Guid>> MembersByGroup,
        IReadOnlyList<TodoRecord> Todos,
        IReadOnlyList<QrRecord> QrCodes)
    {
        public ulong CanonicalDigest()
        {
            var h = new Fnv1a64();
            var recs = Records.OrderBy(r => Key(r.Id), StringComparer.Ordinal).ToList();
            h.Mix(recs.Count);
            foreach (var r in recs)
            {
                h.Mix(Key(r.Id));
                h.Mix(r.Kind.ToStorage());
                h.Mix(r.ContentHash);
                h.MixOptional(r.Text);
                h.MixOptional(r.ImagePath);
                h.Mix(r.IsFavorite ? 1 : 0);
                h.MixOptional(r.OcrText);
                h.Mix(r.HasRichText ? 1 : 0);
            }
            var grps = Groups.OrderBy(g => Key(g.Group.Id), StringComparer.Ordinal).ToList();
            h.Mix(grps.Count);
            foreach (var g in grps)
            {
                h.Mix(Key(g.Group.Id));
                h.Mix(g.Group.Name);
                h.Mix(g.Group.ColorIndex);
                var mems = MembersByGroup.GetValueOrDefault(g.Group.Id)?.Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToList() ?? [];
                h.Mix(mems.Count);
                foreach (var m in mems) h.Mix(m);
            }
            var tds = Todos.OrderBy(t => Key(t.Id), StringComparer.Ordinal).ToList();
            h.Mix(tds.Count);
            foreach (var t in tds)
            {
                h.Mix(Key(t.Id));
                h.Mix(t.Title);
                h.MixOptional(t.SourceId is { } sid ? Key(sid) : null);
            }
            var qrs = QrCodes.OrderBy(q => Key(q.Id), StringComparer.Ordinal).ToList();
            h.Mix(qrs.Count);
            foreach (var q in qrs)
            {
                h.Mix(Key(q.Id));
                h.Mix(q.Content);
                h.Mix(q.ImagePath);
                h.MixOptional(q.SourceId is { } sid ? Key(sid) : null);
            }
            return h.Value;
        }
    }

    private static PopulatedSnapshot ReadSnapshot(HistoryStore store)
    {
        var records = store.Query(new HistoryQuery(Limit: 5_000)).Records;
        var groups = store.FetchGroups();
        var membersByGroup = new Dictionary<Guid, List<Guid>>();
        foreach (var g in groups)
            membersByGroup[g.Group.Id] = store.ListGroupRecordsForExport(g.Group.Id).Select(r => r.Id).ToList();
        return new PopulatedSnapshot(records, groups, membersByGroup, store.Todos(), store.QrCodes());
    }

    private static void PopulateRandomStore(
        HistoryStore store,
        string qrsDir,
        ref SplitMix64 rng,
        double baseTime,
        Guid? sharedGroupId,
        IReadOnlyList<ClipboardRecord> sharedSourceRecords)
    {
        var unlimited = ClipboardHistoryLimits.Default with { RetentionDays = 0, MaximumRecordCount = 100 };
        var createdRecordIds = new List<Guid>();
        var itemCount = rng.NextRange(3, 14);

        for (var i = 0; i < itemCount; i++)
        {
            var t = UnixTime.FromSeconds(baseTime + i * 5.0);
            var reuseSameRecord = sharedSourceRecords.Count > 0 && rng.NextInt(5) == 0;
            ClipboardRecord? persisted;
            if (reuseSameRecord)
            {
                var srcRec = sharedSourceRecords[rng.NextInt(sharedSourceRecords.Count)];
                var imgBytes = srcRec.ImagePath is not null ? MakeValidPng(i + 50) : null;
                var lastUsed = rng.NextBool() ? t.AddSeconds(rng.NextRange(1, 200)) : (DateTimeOffset?)null;
                var favAt = rng.NextInt(3) == 0 ? t : (DateTimeOffset?)null;
                var ocrText = srcRec.OcrText;
                var ocrIndexedAt = srcRec.OcrIndexedAt;
                if (srcRec.Kind == ClipboardKind.Image && rng.NextBool())
                {
                    ocrText = OcrPool[rng.NextInt(OcrPool.Length)].Trim();
                    ocrIndexedAt = t;
                }
                var hasRich = srcRec.HasRichText || rng.NextBool();
                var rec = srcRec with
                {
                    CreatedAt = t,
                    LastUsedAt = lastUsed,
                    FavoritedAt = favAt,
                    OcrText = ocrText,
                    OcrIndexedAt = ocrIndexedAt,
                    HasRichText = hasRich,
                };
                persisted = store.Upsert(rec, unlimited, imageBytes: imgBytes);
            }
            else
            {
                var id = rng.NextGuid();
                var kindRoll = rng.NextInt(5);
                if (kindRoll == 0)
                {
                    var imgSlot = rng.NextInt(5);
                    var withSidecar = rng.NextBool();
                    var png = MakeValidPng(imgSlot + 30);
                    var sidecar = withSidecar ? Encoding.UTF8.GetBytes($"sidecar-{imgSlot}") : null;
                    var hash = ContentHasher.Hash(ClipboardKind.Image, png);
                    var fileName = $"{hash}{(withSidecar ? ".source" : "")}.png";
                    var rec = new ClipboardRecord
                    {
                        Id = id,
                        Kind = ClipboardKind.Image,
                        Preview = $"Img {imgSlot}",
                        ImagePath = fileName,
                        ContentHash = fileName,
                        CreatedAt = t,
                        LastUsedAt = rng.NextBool() ? t.AddSeconds(rng.NextRange(1, 200)) : null,
                        FavoritedAt = rng.NextInt(3) == 0 ? t : null,
                        OcrText = rng.NextBool() ? OcrPool[rng.NextInt(OcrPool.Length)].Trim() : null,
                        OcrIndexedAt = rng.NextBool() ? t : null,
                    };
                    persisted = store.Upsert(rec, unlimited, imageBytes: png, rawSnapshot: sidecar);
                }
                else if (kindRoll == 1)
                {
                    var url = LinkPool[rng.NextInt(LinkPool.Length)];
                    var rec = new ClipboardRecord
                    {
                        Id = id,
                        Kind = ClipboardKind.Link,
                        Preview = url,
                        Text = url,
                        UrlString = url,
                        ContentHash = ContentHasher.Hash(ClipboardKind.Link, Encoding.UTF8.GetBytes(url)),
                        CreatedAt = t,
                        LastUsedAt = rng.NextBool() ? t.AddSeconds(rng.NextRange(1, 200)) : null,
                        FavoritedAt = rng.NextInt(3) == 0 ? t : null,
                    };
                    persisted = store.Upsert(rec, unlimited);
                }
                else
                {
                    var text = TextPool[rng.NextInt(TextPool.Length)];
                    var rec = new ClipboardRecord
                    {
                        Id = id,
                        Kind = ClipboardKind.Text,
                        Preview = text,
                        Text = text,
                        ContentHash = ContentHasher.Hash(ClipboardKind.Text, Encoding.UTF8.GetBytes(text)),
                        CreatedAt = t,
                        LastUsedAt = rng.NextBool() ? t.AddSeconds(rng.NextRange(1, 200)) : null,
                        FavoritedAt = rng.NextInt(3) == 0 ? t : null,
                        HasRichText = rng.NextBool(),
                    };
                    persisted = store.Upsert(rec, unlimited);
                }
            }
            if (persisted is not null && !createdRecordIds.Contains(persisted.Id))
                createdRecordIds.Add(persisted.Id);
        }

        var groupCount = rng.NextRange(0, 3);
        for (var g = 0; g < groupCount; g++)
        {
            var gid = g == 0 && sharedGroupId is { } sg && rng.NextBool() ? sg : rng.NextGuid();
            var members = new List<Guid>();
            foreach (var cid in createdRecordIds)
            {
                if (rng.NextBool()) members.Add(cid);
            }
            store.CreateGroup(new ClipboardGroup
            {
                Id = gid,
                Name = $"Group {g}",
                ColorIndex = rng.NextInt(6),
                CreatedAt = UnixTime.FromSeconds(baseTime + g),
                UpdatedAt = UnixTime.FromSeconds(baseTime + g + 10),
            }, members);
        }

        var todoCount = rng.NextRange(0, 3);
        for (var t = 0; t < todoCount; t++)
        {
            Guid? src = createdRecordIds.Count > 0 && rng.NextBool() ? createdRecordIds[rng.NextInt(createdRecordIds.Count)] : null;
            store.SaveTodo(new TodoRecord
            {
                Id = rng.NextGuid(),
                Title = $"BackupTodo {t}",
                Detail = $"d{t}",
                Category = "Work",
                Priority = "normal",
                SourceId = src,
                Created = UnixTime.FromSeconds(baseTime + t * 3),
            });
        }

        var qrCount = rng.NextRange(0, 3);
        for (var q = 0; q < qrCount; q++)
        {
            Guid? src = createdRecordIds.Count > 0 && rng.NextBool() ? createdRecordIds[rng.NextInt(createdRecordIds.Count)] : null;
            var qid = rng.NextGuid();
            var fileName = $"qr_{Key(qid)}.png";
            File.WriteAllBytes(Path.Combine(qrsDir, fileName), MakeValidPng(q + 70));
            store.SaveQr(new QrRecord(qid, $"https://akang.store/q/{q}", fileName, src, UnixTime.FromSeconds(baseTime + q * 4)));
        }
    }

    [Fact]
    public void BackupArchiveRoundTripProperties_HoldForReplaceAndMerge()
    {
        var trials = CustomTrials ?? 30;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xBAC0_0001UL + (ulong)i).ToArray();
        var combined = new Fnv1a64();
        var auditFailures = new List<string>();
        var baseNow = (double)DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3_600;
        var clock = new ManualClock(UnixTime.FromSeconds(baseNow + 2_000));

        foreach (var seed in seeds)
        {
            var rng = new SplitMix64(seed);
            using var root = new TestData.TempDirectory();

            (HistoryStore Store, string ImagesDir, string QrsDir) OpenEnv(string name)
            {
                var dir = root.File(name);
                var imagesDir = Path.Combine(dir, "Images");
                var qrsDir = Path.Combine(dir, "QRCodes");
                Directory.CreateDirectory(imagesDir);
                Directory.CreateDirectory(qrsDir);
                return (HistoryStore.Open(Path.Combine(dir, "database.sqlite3"), new ImageFileStore(imagesDir), clock), imagesDir, qrsDir);
            }

            var src = OpenEnv("src");
            var dstReplace = OpenEnv("dst-replace");
            var dstMerge = OpenEnv("dst-merge");
            using var _1 = src.Store;
            using var _2 = dstReplace.Store;
            using var _3 = dstMerge.Store;

            src.Store.SaveSettings(new AppSettings
            {
                IsMonitoringPaused = true,
                HistoryLimits = ClipboardHistoryLimits.Default with { MaximumRecordCount = 321 },
            });
            var dstSettings = new AppSettings
            {
                IsMonitoringPaused = false,
                KeepHistoryOrderAfterPaste = true,
                HistoryLimits = ClipboardHistoryLimits.Default with { MaximumRecordCount = 888 },
            };
            dstReplace.Store.SaveSettings(dstSettings);
            dstMerge.Store.SaveSettings(dstSettings);

            var sharedGroupId = rng.NextGuid();
            PopulateRandomStore(src.Store, src.QrsDir, ref rng, baseNow, sharedGroupId, []);
            var srcSnap = ReadSnapshot(src.Store);

            var dstRng1 = rng;
            PopulateRandomStore(dstReplace.Store, dstReplace.QrsDir, ref dstRng1, baseNow + 300, sharedGroupId, srcSnap.Records);
            var dstRng2 = rng;
            PopulateRandomStore(dstMerge.Store, dstMerge.QrsDir, ref dstRng2, baseNow + 300, sharedGroupId, srcSnap.Records);
            rng = dstRng1;

            var dstBeforeSnap = ReadSnapshot(dstMerge.Store);

            var archivePath = root.File("src.ppbackup");
            var exported = BackupArchive.Export(src.Store, src.ImagesDir, src.QrsDir, archivePath, "0.30.0", UnixTime.FromSeconds(baseNow + 1000));
            var inspected = BackupArchive.Inspect(archivePath);

            string? err = null;
            void Fail(string msg) => err ??= $"[BackupArchive PBT] seed={seed}: {msg}";

            if (inspected.Manifest != exported.Manifest)
                Fail("Inspect Manifest != Export Manifest");
            if (exported.Manifest.RecordCount != srcSnap.Records.Count
                || exported.Manifest.FavoriteCount != srcSnap.Records.Count(r => r.IsFavorite)
                || exported.Manifest.GroupCount != srcSnap.Groups.Count
                || exported.Manifest.TodoCount != srcSnap.Todos.Count
                || exported.Manifest.QrCodeCount != srcSnap.QrCodes.Count)
                Fail("Manifest 计数与源库不一致");

            // 检查导出库 settings 表为空
            if (err is null)
            {
                using var zip = ZipFile.OpenRead(archivePath);
                var dbEntry = zip.GetEntry("database.sqlite3");
                if (dbEntry is null) Fail("归档缺少 database.sqlite3");
                else
                {
                    var checkDb = root.File("check.sqlite3");
                    dbEntry.ExtractToFile(checkDb, overwrite: true);
                    using var conn = new SqliteConnection($"Data Source={checkDb};Mode=ReadOnly;Pooling=False");
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT COUNT(*) FROM settings";
                    if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) Fail("导出备份泄露了 settings 表");
                }
            }

            // Replace 模式
            if (err is null)
            {
                var rep = BackupArchive.Import(archivePath, dstReplace.Store, dstReplace.ImagesDir, dstReplace.QrsDir, BackupImportMode.Replace, UnixTime.FromSeconds(baseNow + 1200));
                var afterSettings = dstReplace.Store.LoadSettings();
                if (afterSettings.IsMonitoringPaused != dstSettings.IsMonitoringPaused
                    || afterSettings.KeepHistoryOrderAfterPaste != dstSettings.KeepHistoryOrderAfterPaste
                    || afterSettings.HistoryLimits.MaximumRecordCount != dstSettings.HistoryLimits.MaximumRecordCount)
                    Fail("Replace 覆写了本机 settings");

                if (string.IsNullOrEmpty(rep.SafetyBackupPath) || !File.Exists(rep.SafetyBackupPath))
                {
                    Fail("Replace 未生成安全备份文件");
                }
                else
                {
                    using var safetyStore = HistoryStore.Open(rep.SafetyBackupPath, new ImageFileStore(dstReplace.ImagesDir), clock);
                    if (ReadSnapshot(safetyStore).CanonicalDigest() != dstBeforeSnap.CanonicalDigest())
                        Fail("Replace 生成的安全备份快照与恢复前目标库不一致");
                }

                var afterReplace = ReadSnapshot(dstReplace.Store);
                if (afterReplace.CanonicalDigest() != srcSnap.CanonicalDigest())
                    Fail("Replace 恢复后目标库状态与源库不一致");
                foreach (var r in afterReplace.Records.Where(r => r.ImagePath is not null))
                {
                    if (!File.Exists(Path.Combine(dstReplace.ImagesDir, r.ImagePath!)))
                        Fail($"Replace 后缺失图片文件 {r.ImagePath}");
                }
                foreach (var q in afterReplace.QrCodes)
                {
                    if (!File.Exists(Path.Combine(dstReplace.QrsDir, q.ImagePath)))
                        Fail($"Replace 后缺失二维码文件 {q.ImagePath}");
                }
                combined.Mix(afterReplace.CanonicalDigest());
            }

            // Merge 模式 + 幂等性
            if (err is null)
            {
                BackupArchive.Import(archivePath, dstMerge.Store, dstMerge.ImagesDir, dstMerge.QrsDir, BackupImportMode.Merge, UnixTime.FromSeconds(baseNow + 1300));
                var afterSettings = dstMerge.Store.LoadSettings();
                if (afterSettings.HistoryLimits.MaximumRecordCount != dstSettings.HistoryLimits.MaximumRecordCount
                    || afterSettings.KeepHistoryOrderAfterPaste != dstSettings.KeepHistoryOrderAfterPaste)
                    Fail("Merge 覆写了本机 settings");

                var merged1 = ReadSnapshot(dstMerge.Store);
                var expectedHashes = srcSnap.Records.Select(r => r.ContentHash).Concat(dstBeforeSnap.Records.Select(r => r.ContentHash)).ToHashSet(StringComparer.Ordinal);
                var actualHashes = merged1.Records.Select(r => r.ContentHash).ToHashSet(StringComparer.Ordinal);
                if (!actualHashes.SetEquals(expectedHashes))
                    Fail($"Merge 后 contentHash 并集不一致 actual={actualHashes.Count} expected={expectedHashes.Count}");

                var mustFavHashes = srcSnap.Records.Where(r => r.IsFavorite).Select(r => r.ContentHash)
                    .Concat(dstBeforeSnap.Records.Where(r => r.IsFavorite).Select(r => r.ContentHash))
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var h in mustFavHashes)
                {
                    if (!merged1.Records.Any(r => r.ContentHash == h && r.IsFavorite))
                        Fail($"Merge 丢失了收藏态 hash={h}");
                }

                var recMap = merged1.Records.ToDictionary(r => r.Id);
                foreach (var (gid, memIds) in merged1.MembersByGroup)
                {
                    if (memIds.Any(rid => !recMap.TryGetValue(rid, out var r) || !r.IsFavorite))
                        Fail($"Merge 后分组 {gid} 包含缺失或未收藏成员");
                }
                foreach (var r in merged1.Records.Where(r => r.ImagePath is not null))
                {
                    if (!File.Exists(Path.Combine(dstMerge.ImagesDir, r.ImagePath!)))
                        Fail($"Merge 后缺失图片文件 {r.ImagePath}");
                }
                foreach (var q in merged1.QrCodes)
                {
                    if (!File.Exists(Path.Combine(dstMerge.QrsDir, q.ImagePath)))
                        Fail($"Merge 后缺失二维码文件 {q.ImagePath}");
                }

                var digest1 = merged1.CanonicalDigest();
                combined.Mix(digest1);

                var second = BackupArchive.Import(archivePath, dstMerge.Store, dstMerge.ImagesDir, dstMerge.QrsDir, BackupImportMode.Merge, UnixTime.FromSeconds(baseNow + 1400));
                var merged2 = ReadSnapshot(dstMerge.Store);
                if (second.ImportedRecordCount != 0 || second.ImportedGroupCount != 0
                    || second.ImportedTodoCount != 0 || second.ImportedQrCodeCount != 0
                    || merged2.CanonicalDigest() != digest1)
                    Fail($"二次 Merge 不满足幂等性: rec={second.ImportedRecordCount},grp={second.ImportedGroupCount},todo={second.ImportedTodoCount},qr={second.ImportedQrCodeCount}");
            }

            if (err is not null)
            {
                if (AuditAll) { auditFailures.Add(err); continue; }
                Assert.Fail(err);
            }
        }

        output.WriteLine($"STORE_PBT_BACKUP_DIGEST {combined.Hex}");
        if (auditFailures.Count > 0)
            Assert.Fail($"[BackupArchive PBT AUDIT] {auditFailures.Count}/{seeds.Length} failed:\n" + string.Join('\n', auditFailures));
    }

    // MARK: - 4. Adversarial / Malformed Backup Archive Rejection

    [Fact]
    public void BackupArchiveAdversarialProperties_AlwaysRejectSafelyWithoutSideEffects()
    {
        var trials = CustomTrials ?? 50;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xBAD0_0001UL + (ulong)i).ToArray();
        var auditFailures = new List<string>();
        using var root = new TestData.TempDirectory();
        var imagesDir = root.File("Images");
        var qrsDir = root.File("QRCodes");
        Directory.CreateDirectory(imagesDir);
        Directory.CreateDirectory(qrsDir);
        using var store = HistoryStore.Open(root.File("database.sqlite3"), new ImageFileStore(imagesDir));

        var sentinel = ClipboardRecordFactory.Create(new ClipboardPayload.Text("sentinel"), ClipboardHistoryLimits.Default, DateTimeOffset.UtcNow);
        store.Upsert(sentinel, ClipboardHistoryLimits.Default with { RetentionDays = 0 });
        var baselineDigest = ReadSnapshot(store).CanonicalDigest();

        string[] hostileNames =
        [
            "../evil.txt",
            "/etc/passwd",
            "images/../escape.png",
            "images/sub/nested.png",
            "images\\win.png",
            "images/..",
            "qrcodes/a/b.png",
            "unknown/payload.bin",
            "images/bad\u0001name.png",
            "images/drive:name.png",
        ];

        static byte[] ValidManifest(int formatVersion, int schemaVersion) => Encoding.UTF8.GetBytes($$"""
        {
          "appVersion": "0.30.0",
          "createdAt": "2026-12-29T00:00:00Z",
          "favoriteCount": 0,
          "formatVersion": {{formatVersion}},
          "groupCount": 0,
          "imageFileCount": 0,
          "platform": "windows",
          "qrCodeCount": 0,
          "qrCodeFileCount": 0,
          "recordCount": 0,
          "schemaVersion": {{schemaVersion}},
          "todoCount": 0
        }
        """);

        static void AddEntry(ZipArchive zip, string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            using var s = entry.Open();
            s.Write(bytes);
        }

        foreach (var seed in seeds)
        {
            var rng = new SplitMix64(seed);
            var kind = rng.NextInt(7);
            var archivePath = root.File($"bad-{seed}.ppbackup");
            var limits = BackupArchiveLimits.Default;

            switch (kind)
            {
                case 0:
                {
                    var bytes = new byte[rng.NextRange(0, 128)];
                    for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)rng.NextInt(256);
                    File.WriteAllBytes(archivePath, bytes);
                    break;
                }
                case 1:
                {
                    var badName = hostileNames[rng.NextInt(hostileNames.Length)];
                    using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                    AddEntry(zip, "manifest.json", ValidManifest(1, 2));
                    AddEntry(zip, "database.sqlite3", "SQLite format 3\0corrupt"u8.ToArray());
                    AddEntry(zip, badName, "evil"u8.ToArray());
                    break;
                }
                case 2:
                {
                    using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                    if (rng.NextBool()) AddEntry(zip, "database.sqlite3", "SQLite format 3\0"u8.ToArray());
                    else AddEntry(zip, "manifest.json", ValidManifest(1, 2));
                    break;
                }
                case 3:
                {
                    var badFormat = rng.NextBool() ? rng.NextRange(2, 99) : 1;
                    var badSchema = badFormat == 1 ? rng.NextRange(4, 99) : 2;
                    using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                    AddEntry(zip, "manifest.json", ValidManifest(badFormat, badSchema));
                    AddEntry(zip, "database.sqlite3", "SQLite format 3\0"u8.ToArray());
                    break;
                }
                case 4:
                {
                    using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                    AddEntry(zip, "manifest.json", ValidManifest(1, 2));
                    AddEntry(zip, "manifest.json", ValidManifest(1, 2));
                    AddEntry(zip, "database.sqlite3", "SQLite format 3\0"u8.ToArray());
                    break;
                }
                case 5:
                {
                    limits = new BackupArchiveLimits(MaxEntries: 10, MaxEntryBytes: 64, MaxTotalBytes: 128);
                    using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                    AddEntry(zip, "manifest.json", ValidManifest(1, 2));
                    var big = new byte[256];
                    Array.Fill(big, (byte)0x42);
                    AddEntry(zip, "database.sqlite3", big);
                    break;
                }
                default:
                {
                    using var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                    AddEntry(zip, "manifest.json", ValidManifest(1, 2));
                    AddEntry(zip, "database.sqlite3", "SQLite format 3\0not-a-real-db"u8.ToArray());
                    AddEntry(zip, $"images/leaked-{seed}.png", MakeValidPng((int)(seed % 100)));
                    break;
                }
            }

            var rejected = false;
            try
            {
                BackupArchive.Import(archivePath, store, imagesDir, qrsDir, rng.NextBool() ? BackupImportMode.Merge : BackupImportMode.Replace, limits: limits);
            }
            catch (BackupArchiveException)
            {
                rejected = true;
            }
            catch (Exception)
            {
                rejected = true;
            }

            string? err = null;
            if (!rejected)
                err = $"[BackupAdversarial PBT] seed={seed} kind={kind}: 畸形/恶意归档竟然被成功导入";
            else if (ReadSnapshot(store).CanonicalDigest() != baselineDigest)
                err = $"[BackupAdversarial PBT] seed={seed} kind={kind}: 拒绝恶意归档后破坏了目标数据库状态";
            else if (Directory.GetFiles(imagesDir).Length > 0 || Directory.GetFiles(qrsDir).Length > 0)
                err = $"[BackupAdversarial PBT] seed={seed} kind={kind}: 导入失败后磁盘残留未回滚文件";

            if (File.Exists(archivePath)) File.Delete(archivePath);
            if (err is not null)
            {
                if (AuditAll) { auditFailures.Add(err); continue; }
                Assert.Fail(err);
            }
        }

        if (auditFailures.Count > 0)
            Assert.Fail($"[BackupAdversarial PBT AUDIT] {auditFailures.Count}/{seeds.Length} failed:\n" + string.Join('\n', auditFailures));
    }
}
