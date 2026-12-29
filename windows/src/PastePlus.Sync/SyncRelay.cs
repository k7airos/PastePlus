using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto.Parameters;

namespace PastePlus.Sync;

/// <summary>中继服务器的地址。只接受加密的连接，自己家里的地址除外：内容本来就是端到端加密的，但准入码不能明文走公网。</summary>
public sealed record SyncRelayAddress
{
    public string Host { get; }
    public ushort Port { get; }
    public bool IsSecure { get; }

    private SyncRelayAddress(string host, ushort port, bool isSecure) => (Host, Port, IsSecure) = (host, port, isSecure);

    /// <summary>接受 <c>relay.example.com</c>、<c>https://relay.example.com:8443</c>、<c>ws://192.168.1.5:8080</c>。</summary>
    public static SyncRelayAddress? Parse(string input)
    {
        var text = input.Trim();
        var isSecure = true;
        if (text.IndexOf("://", StringComparison.Ordinal) is >= 0 and var end)
        {
            switch (text[..end].ToLowerInvariant())
            {
                case "https" or "wss": break;
                case "http" or "ws": isSecure = false; break;
                default: return null;
            }
            text = text[(end + 3)..];
        }
        text = text.TrimEnd('/');
        // 单独一个 IPv6 地址要写成 [地址]，否则分不清哪一段是端口。
        if (text.Contains('/') || (!text.StartsWith('[') && text.Count(character => character == ':') > 1)) return null;
        var hasPort = text.StartsWith('[') ? !text.EndsWith(']') : text.Contains(':');
        if (SyncEndpoint.Parse(text) is not { } endpoint || endpoint.Host.Contains('%')) return null;
        var host = endpoint.Host.ToLowerInvariant();
        if (!isSecure && SyncAddress.Kind(host) is not (SyncNetworkKind.Loopback or SyncNetworkKind.Lan or SyncNetworkKind.Overlay or SyncNetworkKind.LinkLocal)) return null;
        return new SyncRelayAddress(host, hasPort ? endpoint.Port : isSecure ? (ushort)443 : (ushort)80, isSecure);
    }

    private string Authority
    {
        get
        {
            var name = Host.Contains(':') ? $"[{Host}]" : Host;
            return Port == (IsSecure ? 443 : 80) ? name : $"{name}:{Port}";
        }
    }

    /// <summary>给用户看，也用来保存。</summary>
    public string Text => (IsSecure ? "https://" : "http://") + Authority;

    public override string ToString() => Text;

    internal async Task<WebSocket> OpenAsync(string path, string? token, CancellationToken cancellation)
    {
        var socket = new ClientWebSocket();
        try
        {
            // 两端自己会定时问对方还在不在。
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            if (token is not null) socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
            await socket.ConnectAsync(new Uri((IsSecure ? "wss://" : "ws://") + Authority + path), cancellation).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>中继的地址和准入码。整个空间共用一份：在一台设备上填好，其他设备自动跟上。</summary>
/// <param name="Address">空的表示不用中继。</param>
/// <param name="ChangedAt">修改的时间，两边不一致时以较新的为准。</param>
public sealed record SyncRelaySettings(
    [property: JsonPropertyName("url")] string Address, string Code, [property: JsonPropertyName("at")] long ChangedAt)
{
    /// <summary>免费试用领来的。</summary>
    [JsonPropertyName("trial"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsTrial { get; init; }

    /// <summary>买来的上网卡，或者自己的服务器：别的电脑带来的试用不能把它换掉。</summary>
    [JsonIgnore]
    internal bool OutranksTrials => Address.Length > 0 && !IsTrial;

    [JsonIgnore]
    internal bool IsValid => Encoding.UTF8.GetByteCount(Code) <= 128 && Encoding.UTF8.GetByteCount(Address) <= 300
        && (Address.Length == 0 || SyncRelayAddress.Parse(Address) is not null);
}

public enum SyncRelayState
{
    Off,
    Connecting,
    Online,
    /// <summary>连不上服务器，会一直重试。</summary>
    Unreachable,
    /// <summary>准入码不对、已停用或已到期。</summary>
    AccessDenied,
    /// <summary>这个准入码下同时在线的设备太多。</summary>
    TooManyDevices,
    /// <summary>服务器登记的域名和填的地址不一样，或两边的版本对不上。</summary>
    Incompatible,
    /// <summary>服务器正忙。</summary>
    Busy,
    /// <summary>整台服务器这个月的流量用完了。</summary>
    Closed,
    /// <summary>试用结束了，或者上网卡到期了。</summary>
    Expired,
    /// <summary>试用已经用过，或者这台服务器不提供。只在要试用时有。</summary>
    TrialUnavailable,
    /// <summary>免费试用的名额满了，过几天会空出来。只在要试用时有。</summary>
    TrialsFull,
    /// <summary>没有这个连接码。只在用连接码加入时有。</summary>
    UnknownInvite,
    /// <summary>已经在用的上网卡，不能拿来给另一张续费。只在续费时有。</summary>
    AlreadyUsed,
}

/// <summary>哪一份流量用完了。文字照常，大内容要等它恢复或直连。</summary>
public enum SyncRelayExhaustion
{
    Day,
    Month,
    /// <summary>整台服务器快到上限了，对谁都只传文字。</summary>
    Server,
}

/// <summary>这个准入码用了多少字节，有几台设备在线。上限为 0 表示不限，或者服务器没有说。</summary>
/// <param name="Devices">用这个准入码的都算，包括分给别人的。</param>
public sealed record SyncRelayUsage(long Day = 0, long DayLimit = 0, long Month = 0, long MonthLimit = 0, int Devices = 0, int DeviceLimit = 0)
{
    [JsonIgnore]
    internal SyncRelayExhaustion? Exhaustion =>
        MonthLimit > 0 && Month >= MonthLimit ? SyncRelayExhaustion.Month : DayLimit > 0 && Day >= DayLimit ? SyncRelayExhaustion.Day : null;
}

/// <param name="Name">架它的人给它起的名字，可能没有。</param>
/// <param name="Plan">用到什么时候。没有期限时是 null。</param>
/// <param name="HasTried">这台电脑用过免费试用。</param>
/// <param name="IsPaused">停用了，但准入码还留着，可以直接重新开启。</param>
/// <param name="OnlineDevices">自己的设备里，正连着服务器的那几台，包括这一台。</param>
public sealed record SyncRelayStatus(
    SyncRelayState State = SyncRelayState.Off, string Address = "", string Name = "", SyncRelayUsage? Usage = null, SyncRelayExhaustion? Exhaustion = null,
    SyncRelayPlan? Plan = null, bool HasTried = false, bool IsPaused = false, IReadOnlyList<string>? OnlineDevices = null)
{
    // 列表默认按引用比较，内容一样也会当成变了。
    public bool Equals(SyncRelayStatus? other) =>
        other is not null && (State, Address, Name, Usage, Exhaustion, Plan, HasTried, IsPaused)
            .Equals((other.State, other.Address, other.Name, other.Usage, other.Exhaustion, other.Plan, other.HasTried, other.IsPaused))
        && (OnlineDevices ?? []).SequenceEqual(other.OnlineDevices ?? []);

    public override int GetHashCode() => HashCode.Combine(State, Address, Name, Usage, Exhaustion, Plan);
}

/// <summary>准入码用到什么时候。</summary>
/// <param name="Until">1970 年以来的秒数。</param>
public sealed record SyncRelayPlan(long Until, [property: JsonPropertyName("trial")] bool IsTrial = false)
{
    [JsonIgnore]
    public DateTimeOffset End => DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(Until, 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds()));

    [JsonIgnore]
    public bool IsOver => End <= DateTimeOffset.UtcNow;
}

/// <summary>中继说的「多大以内」。中继看不懂内容，所以由两端自己遵守；不守规矩的，还有限速和每日流量兜底。</summary>
/// <param name="Automatic">多大以内自动传。</param>
/// <param name="Transfer">一次复制最大多少。</param>
internal sealed record SyncRelayLimits([property: JsonPropertyName("auto")] long Automatic = 10 << 20, long Transfer = 100 << 20);

internal sealed record SyncRelayClaim(string Key, string Device, string Sig);

internal sealed record SyncRelayPresence(int Space, string Device);

/// <summary>控制连接上的消息，都是一行 JSON。字段名和 <c>relay/server.go</c> 一致。</summary>
internal sealed record SyncRelayMessage(
    string Type,
    int? V = null,
    string? Nonce = null,
    string? Access = null,
    string? Id = null,
    int? Space = null,
    string? Device = null,
    string? Kind = null,
    string? Token = null,
    string? Reason = null,
    IReadOnlyList<SyncRelayClaim>? Spaces = null,
    IReadOnlyList<SyncRelayPresence>? Present = null,
    SyncRelayLimits? Limits = null,
    string? Name = null,
    SyncRelayUsage? Quota = null,
    string? Slow = null,
    // 原来用的准入码。是试用的话，没用完的天数会接上。
    string? Previous = null,
    SyncRelayPlan? Plan = null,
    // 用户说了要给原来那个续费。买来的只有这样才会接上：它可能是朋友的，两张并成一张就分不开了。
    bool? Renews = null)
{
    /// <summary>中继说的原因。被本机的另一条连接顶替，或者以后新增的原因，是 null。</summary>
    [JsonIgnore]
    public SyncRelayState? Problem => Reason switch
    {
        "access" => SyncRelayState.AccessDenied,
        "devices" => SyncRelayState.TooManyDevices,
        "version" or "signature" => SyncRelayState.Incompatible,
        "busy" => SyncRelayState.Busy,
        "closed" => SyncRelayState.Closed,
        "expired" => SyncRelayState.Expired,
        "trial" => SyncRelayState.TrialUnavailable,
        "full" => SyncRelayState.TrialsFull,
        "invite" => SyncRelayState.UnknownInvite,
        "used" => SyncRelayState.AlreadyUsed,
        _ => null,
    };
}

/// <summary>登录中继用的签名钥匙。中继只见到公钥，从它推不出空间密钥，也认不出换钥匙前后是同一组设备。</summary>
internal static class SyncRelayIdentity
{
    /// <param name="host">带着服务器的名字：别的中继骗到签名，也不能拿去冒充。</param>
    public static SyncRelayClaim Claim(SyncSpaceKey key, string device, string host, byte[] nonce)
    {
        var signer = new Ed25519PrivateKeyParameters(key.RelayKey);
        var tag = key.RelayTag(device);
        byte[] text = [.. Encoding.UTF8.GetBytes($"pasteplus-relay-v1\n{host}\n"), .. nonce, .. Encoding.ASCII.GetBytes(tag)];
        var signature = new byte[Ed25519PrivateKeyParameters.SignatureSize];
        signer.Sign(Org.BouncyCastle.Math.EC.Rfc8032.Ed25519.Algorithm.Ed25519, null, text, 0, text.Length, signature, 0);
        return new SyncRelayClaim(Convert.ToHexStringLower(signer.GeneratePublicKey().GetEncoded()), tag, Convert.ToHexStringLower(signature));
    }

    /// <summary>6 位数字由握手摘要算出，每条连接都不同，中继和其他人算不出来。</summary>
    public static string ApprovalDigits(byte[] transcript)
    {
        var digest = SyncBytes.Sha256("pasteplus-approve-v1"u8.ToArray(), transcript);
        return (System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(digest) % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}
