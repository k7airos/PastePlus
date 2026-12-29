namespace PastePlus.Tests;

/// <summary>
/// 跨模块属性测试共享的确定性伪随机生成器（SplitMix64，与 macOS <c>PropertyTestSupport.swift</c> 逐位一致）
/// 与 Delta Debugging 最小反例缩减器。
/// </summary>
internal struct PbtSplitMix64(ulong seed)
{
    private ulong _state = seed;

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E37_79B9_7F4A_7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
            return z ^ (z >> 31);
        }
    }

    public int NextInt(int bound) => (int)(NextUInt64() % (ulong)bound);
    public int NextRange(int minInclusive, int maxExclusive) => minInclusive + NextInt(maxExclusive - minInclusive);
    public int NextClosed(int minInclusive, int maxInclusive) => minInclusive + (int)(NextUInt64() % (ulong)(maxInclusive - minInclusive + 1));
    public bool NextBool() => (NextUInt64() & 1UL) == 1UL;
    public byte NextByte(int minInclusive, int maxExclusive) => (byte)NextRange(minInclusive, maxExclusive);

    public byte[] NextBytes(int count)
    {
        var outBytes = new byte[count];
        for (var i = 0; i < count; i++) outBytes[i] = (byte)NextUInt64();
        return outBytes;
    }

    public string NextHex(int byteCount)
    {
        const string digits = "0123456789abcdef";
        var chars = new char[byteCount * 2];
        for (var i = 0; i < byteCount; i++)
        {
            var b = (int)(NextUInt64() & 0xFF);
            chars[i * 2] = digits[b >> 4];
            chars[i * 2 + 1] = digits[b & 0x0F];
        }
        return new string(chars);
    }

    public Guid NextGuid()
    {
        var a = NextUInt64();
        var b = NextUInt64();
        Span<byte> bytes = stackalloc byte[16];
        for (var i = 0; i < 8; i++)
        {
            bytes[i] = (byte)((a >> (56 - i * 8)) & 0xFF);
            bytes[8 + i] = (byte)((b >> (56 - i * 8)) & 0xFF);
        }
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}

internal static class PbtShrink
{
    public static (List<T> Minimal, string Reason) Run<T>(
        List<T> items,
        string initialFailure,
        int minLength,
        Func<List<T>, string?> stillFails,
        int maxAttempts = 120)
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
}
