using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace PastePlus.Sync;

/// <summary>
/// 连接码：不在同一个网络的新电脑，输入它就能加入。10 个字符，只能用一次，过一天作废。
///
/// 它就是一把临时的钥匙。中继只见到由它算出来的代号，推不回连接码，所以看不懂、也改不了加入时交换的内容。
/// 50 比特不算长，所以故意让每试一个都要先算 60 万遍，在它作废之前试不出来。
/// </summary>
public sealed record SyncInvite
{
    private const int Length = 10;
    private const int Rounds = 600_000;
    private static readonly byte[] Salt = "pasteplus-invite-v1"u8.ToArray();

    [JsonConstructor]
    internal SyncInvite(string code, string relay) => (Code, Relay) = (code, relay);

    /// <summary>例如 <c>K7M2P-9QXRT</c>。</summary>
    public string Code { get; }

    /// <summary>两台电脑在哪台中继上碰头。</summary>
    public string Relay { get; }

    internal static SyncInvite Create(string relay)
    {
        int[] symbols;
        // 至少有一个数字，不会和电脑的名字混淆。
        do symbols = [.. RandomNumberGenerator.GetBytes(Length).Select(value => value & 31)];
        while (!symbols.Any(symbol => symbol < 10));
        return new SyncInvite(Write(symbols), relay);
    }

    /// <summary>
    /// 接受 <c>K7M2P-9QXRT</c>，在 <paramref name="relay"/> 上碰头；自己架的写成 <c>K7M2P-9QXRT@relay.example.com</c>。
    /// 不是连接码时返回 null，例如另一台电脑的地址。
    /// </summary>
    public static SyncInvite? Parse(string input, string? relay)
    {
        var parts = input.Trim().Split('@', 2, StringSplitOptions.RemoveEmptyEntries);
        // 电脑的名字也可能凑巧是 10 个字符，例如 kairos-mac1，所以短横线要在正中间。
        if (parts.Length == 0 || string.Concat(parts[0].Where(character => !char.IsWhiteSpace(character)))
            .Split(['-', '–', '—'], StringSplitOptions.RemoveEmptyEntries) is not ([{ Length: Length }] or [{ Length: Length / 2 }, { Length: Length / 2 }])) return null;
        try
        {
            var symbols = SyncSpaceKey.Symbols(parts[0]);
            return symbols.Any(symbol => symbol < 10) && (parts.Length > 1 ? parts[1] : relay) is { } server && SyncRelayAddress.Parse(server) is { } address
                ? new SyncInvite(Write(symbols), address.Text) : null;
        }
        catch (SyncCodeException)
        {
            return null;
        }
    }

    /// <summary>给新电脑输入的写法。和它默认用的是同一台中继时，不用带地址。</summary>
    public string Text(string? official) =>
        official is not null && SyncRelayAddress.Parse(official) == SyncRelayAddress.Parse(Relay) ? Code : $"{Code}@{Relay.Replace("https://", "", StringComparison.Ordinal)}";

    private static string Write(IEnumerable<int> symbols) => string.Concat(symbols.Select(symbol => SyncSpaceKey.Alphabet[symbol])).Insert(Length / 2, "-");

    /// <summary>要算零点几秒，不能在引擎的队列上调用。</summary>
    internal SyncSpaceKey MakeKey()
    {
        var seed = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.ASCII.GetBytes(Code.Replace("-", "", StringComparison.Ordinal)), Salt, Rounds, HashAlgorithmName.SHA256, SyncSpaceKey.SeedSize);
        seed[^1] &= 0b1111_1100;
        return SyncSpaceKey.FromSeed(seed)!;
    }
}

/// <summary>已经给出去、还没有人用的连接码。</summary>
public sealed record SyncOpenInvite(SyncInvite Invite, DateTimeOffset Until);
