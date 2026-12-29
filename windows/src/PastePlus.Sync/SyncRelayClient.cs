using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace PastePlus.Sync;

internal enum SyncRelayRefusal
{
    Offline,
    Busy,
    Quota,
    Month,
    Closed,
    Access,
    Unreachable,
}

/// <summary>打开一条已经由中继接通的连接，打开后对面就是另一台设备。</summary>
internal delegate Task<WebSocket> SyncRelayDial(CancellationToken cancellation);

/// <summary>
/// 与中继之间常驻的控制连接：登录、知道谁在线、请中继接通另一台设备。内容不走这里。
/// 只在引擎的队列上使用。
/// </summary>
internal sealed class SyncRelayClient(SyncQueue queue)
{
    /// <summary>只放登录要用的：设置修改的时间变了，不值得断开重来。</summary>
    /// <param name="Keys">现在的空间密钥在前，后面是还没过期的旧钥匙：离线很久的设备拿着旧钥匙回来，也要找得到它。</param>
    public sealed record Setup(string Address, string Code, IReadOnlyList<SyncSpaceKey> Keys, string Device)
    {
        public bool Equals(Setup? other) =>
            other is not null && Address == other.Address && Code == other.Code && Device == other.Device && Keys.SequenceEqual(other.Keys);
        public override int GetHashCode() => HashCode.Combine(Address, Code, Device);
    }

    /// <summary>另一台设备请中继接通本机。</summary>
    public sealed record Caller(SyncSpaceKey Key, string Tag, SyncLinkPurpose Purpose);

    private const double PingInterval = 25;
    internal const double Patience = 12;
    private static readonly double[] Delays = [1, 2, 5, 10, 30];

    private SyncRelayAddress? _address;
    private Connection? _connection;
    private List<HashSet<string>> _present = [];
    private readonly Dictionary<string, Action<SyncRelayDial?, SyncRelayRefusal?>> _requests = [];
    private int _failures;
    private SyncDelayedAction? _retry;
    private double _lastHeard;

    public Setup? Current { get; private set; }
    public SyncRelayLimits Limits { get; private set; } = new();
    public SyncRelayState State { get; private set; }

    public string Name { get; private set; } = "";
    public SyncRelayUsage Usage { get; private set; } = new();
    /// <summary>中继不再传大内容的原因。</summary>
    public SyncRelayExhaustion? Exhaustion { get; private set; }

    /// <summary>用到什么时候。到期进不去以后也记着，好说清楚是哪天到的。</summary>
    public SyncRelayPlan? Plan { get; private set; }

    /// <summary>正等着拿连接码的新电脑来，这是连接码的代号。断线重连以后要重新登记。</summary>
    public string? Invite
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (State == SyncRelayState.Online) Register();
        }
    }

    public Action? OnChange { get; set; }
    /// <summary>传给一台设备的大内容快不起来，或者又快了。</summary>
    public Action<SyncSpaceKey, string, SyncSlowness?>? OnPace { get; set; }
    /// <summary>有设备上线了。</summary>
    public Action<SyncSpaceKey, string>? OnPresent { get; set; }
    public Action<Caller, SyncRelayDial>? OnCall { get; set; }
    /// <summary>拿着连接码的新电脑来了。</summary>
    public Action<SyncRelayDial>? OnGuest { get; set; }
    public Action<string>? Log { get; set; }

    /// <summary>一条控制连接。收到的消息都投递到队列上。</summary>
    private sealed class Connection
    {
        public Channel<byte[]> Outgoing { get; } = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        public CancellationTokenSource Closed { get; } = new();

        public void Close()
        {
            Outgoing.Writer.TryComplete();
            Closed.Cancel();
        }
    }

    // MARK: 启停

    /// <summary>设置、钥匙或身份变了就重新登录，没变则什么也不做。null 表示不用中继。</summary>
    public void Update(Setup? next)
    {
        if (Equals(next, Current)) return;
        Current = next;
        _address = next is null ? null : SyncRelayAddress.Parse(next.Address);
        _failures = 0;
        Drop();
        (Name, Usage, Exhaustion, Plan) = ("", new SyncRelayUsage(), null, null);
        // 上一份设置连不连得上，和这一份没有关系。
        Set(_address is null ? SyncRelayState.Off : SyncRelayState.Connecting);
        Connect();
    }

    /// <summary>网络变了或刚唤醒：原来的连接多半已经不通，直接换一条。</summary>
    public void Reconnect()
    {
        if (_address is null) return;
        _failures = 0;
        Drop();
        Connect();
    }

    private void Set(SyncRelayState state)
    {
        if (State == state) return;
        State = state;
        OnChange?.Invoke();
    }

    private void Drop()
    {
        _retry?.Cancel();
        _retry = null;
        _connection?.Close();
        _connection = null;
        _present = [];
        var waiting = _requests.Values.ToList();
        _requests.Clear();
        foreach (var reply in waiting) reply(null, SyncRelayRefusal.Unreachable);
    }

    private void Connect()
    {
        if (_address is not { } address) return;
        if (State is SyncRelayState.Off or SyncRelayState.Online) Set(SyncRelayState.Connecting);
        var connection = new Connection();
        _connection = connection;
        _ = Task.Run(() => RunAsync(address, connection));
        queue.PostDelayed(Patience, () =>
        {
            if (_connection == connection && State != SyncRelayState.Online) Lose(SyncRelayState.Unreachable);
        });
    }

    private async Task RunAsync(SyncRelayAddress address, Connection connection)
    {
        try
        {
            using var socket = await address.OpenAsync("/v1/control", token: null, connection.Closed.Token).ConfigureAwait(false);
            var sending = SendAsync(socket, connection);
            var buffer = new byte[64 << 10];
            while (await ReceiveAsync(socket, buffer, connection.Closed.Token).ConfigureAwait(false) is { } message)
            {
                queue.Post(() =>
                {
                    if (_connection != connection) return;
                    _lastHeard = SyncClock.Now;
                    Handle(message);
                });
            }
        }
        catch (Exception error) when (error is SyncException || IsConnectionError(error))
        {
        }
        queue.Post(() =>
        {
            if (_connection == connection) Lose(SyncRelayState.Unreachable);
        });
    }

    /// <summary>收一条消息。对方断开时返回 null。</summary>
    internal static async Task<SyncRelayMessage?> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken cancellation)
    {
        for (var count = 0; count < buffer.Length;)
        {
            var got = await socket.ReceiveAsync(buffer.AsMemory(count), cancellation).ConfigureAwait(false);
            if (got.MessageType == WebSocketMessageType.Close) return null;
            count += got.Count;
            if (got.EndOfMessage) return SyncJson.Decode(buffer.AsSpan(0, count), SyncJson.Wire.SyncRelayMessage);
        }
        throw new SyncException(SyncError.TooLarge);
    }

    private static async Task SendAsync(WebSocket socket, Connection connection)
    {
        try
        {
            await foreach (var message in connection.Outgoing.Reader.ReadAllAsync(connection.Closed.Token).ConfigureAwait(false))
            {
                await socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, connection.Closed.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            // 收的那一边会同时发现，由它处理。
        }
    }

    internal static bool IsConnectionError(Exception error) =>
        error is WebSocketException or HttpRequestException or SocketException or OperationCanceledException or ObjectDisposedException or IOException or InvalidOperationException;

    /// <summary>断开了，过一会儿再连。准入码不对之类的问题重试也没用，隔久一点。</summary>
    private void Lose(SyncRelayState? problem)
    {
        if (_connection is null) return;
        Drop();
        _failures++;
        var delay = problem switch
        {
            SyncRelayState.AccessDenied or SyncRelayState.Incompatible => 120,
            // 说好了有电脑下线就自动连上，不能让人等太久。
            SyncRelayState.TooManyDevices => 45,
            // 多半正在另一台电脑上续费，刚到期时问得勤一些。
            SyncRelayState.Expired => new[] { 60, 120, 300, 600 }[Math.Min(_failures, 4) - 1],
            // 流量已经用完，来问的次数也要省着。
            SyncRelayState.Closed => 1800,
            _ => Delays[Math.Min(_failures, Delays.Length) - 1],
        };
        // 服务器重启后，不要让所有设备在同一刻涌回来。
        _retry = queue.PostDelayed(delay * (0.7 + Random.Shared.NextDouble() * 0.6), Connect);
        // 偶尔断一下不用说，连着几次都不行才算有问题。放在最后：听到的人可能马上换一个中继，那时就不用再重试了。
        if (problem is { } reason && (reason != SyncRelayState.Unreachable || _failures >= 3)) Set(reason);
        else if (State == SyncRelayState.Online) Set(SyncRelayState.Connecting);
    }

    // MARK: 收发

    private void Send(SyncRelayMessage message) => _connection?.Outgoing.Writer.TryWrite(SyncJson.Encode(message, SyncJson.Wire.SyncRelayMessage));

    private void Handle(SyncRelayMessage message)
    {
        if (Current is not { } setup || _address is not { } address) return;
        switch (message.Type)
        {
            case "challenge":
                if (Nonce(message.Nonce) is not { } nonce)
                {
                    Lose(SyncRelayState.Incompatible);
                    return;
                }
                Send(new SyncRelayMessage("auth", V: 1, Access: setup.Code,
                    Spaces: [.. setup.Keys.Select(key => SyncRelayIdentity.Claim(key, setup.Device, address.Host, nonce))]));
                break;
            case "ready":
                _failures = 0;
                Limits = message.Limits ?? new SyncRelayLimits();
                Name = SyncEngine.CleanName(message.Name ?? "");
                (Exhaustion, Plan) = (null, message.Plan);
                Learn(message.Quota);
                _present = [.. setup.Keys.Select(_ => new HashSet<string>(StringComparer.Ordinal))];
                foreach (var item in message.Present ?? [])
                {
                    if (item.Space >= 0 && item.Space < _present.Count) _present[item.Space].Add(item.Device);
                }
                Log?.Invoke($"relay ready, {_present.Sum(tags => tags.Count)} others online");
                KeepAlive(_connection!);
                Set(SyncRelayState.Online);
                if (Invite is not null) Register();
                foreach (var (index, tags) in _present.Index().ToList())
                {
                    foreach (var tag in tags.ToList()) OnPresent?.Invoke(setup.Keys[index], tag);
                }
                break;
            case "join" when Place(message) is { } place:
                _present[place.Space].Add(place.Tag);
                AskUsage();
                OnPresent?.Invoke(setup.Keys[place.Space], place.Tag);
                break;
            case "leave" when Place(message) is { } place:
                _present[place.Space].Remove(place.Tag);
                AskUsage();
                break;
            case "pong":
                Learn(message.Quota);
                // 另一台电脑续了费。
                Learn(message.Plan);
                break;
            case "pace" when Place(message) is { } place:
                OnPace?.Invoke(setup.Keys[place.Space], place.Tag, message.Slow switch
                {
                    "self" => SyncSlowness.Here,
                    "peer" => SyncSlowness.There,
                    "limit" => SyncSlowness.Limit,
                    _ => null,
                });
                break;
            case "session" when message.Id is { } id && _requests.Remove(id, out var reply):
                if (message.Token is { } token) reply(Session(address, token), null); else reply(null, SyncRelayRefusal.Unreachable);
                break;
            case "refused" when message.Id is { } id && _requests.Remove(id, out var reply):
                Exhaust(message.Reason switch
                {
                    "quota" => SyncRelayExhaustion.Day,
                    "month" => SyncRelayExhaustion.Month,
                    "closed" => SyncRelayExhaustion.Server,
                    _ => Exhaustion,
                });
                reply(null, message.Reason switch
                {
                    "offline" => SyncRelayRefusal.Offline,
                    "quota" => SyncRelayRefusal.Quota,
                    "month" => SyncRelayRefusal.Month,
                    "closed" => SyncRelayRefusal.Closed,
                    "access" => SyncRelayRefusal.Access,
                    _ => SyncRelayRefusal.Busy,
                });
                break;
            case "incoming" when message.Kind == "pair":
                if (message.Id == Invite && message.Token is { } pass) OnGuest?.Invoke(Session(address, pass));
                break;
            case "incoming" when Place(message) is { } place && message.Token is { } ticket:
                OnCall?.Invoke(new Caller(setup.Keys[place.Space], place.Tag, message.Kind == "bulk" ? SyncLinkPurpose.Bulk : SyncLinkPurpose.Main), Session(address, ticket));
                break;
            case "denied":
                Log?.Invoke($"relay denied: {message.Reason}");
                Learn(message.Plan);
                Learn(message.Quota);
                Lose(message.Problem);
                // 不认这个卡号了，剩多少、用到什么时候都不作数。
                if (message.Problem == SyncRelayState.AccessDenied)
                {
                    (Plan, Usage) = (null, new());
                    OnChange?.Invoke();
                }
                break;
        }
    }

    private void Register() => Send(new SyncRelayMessage("invite", Id: Invite ?? ""));

    private void Learn(SyncRelayPlan? plan)
    {
        if (plan is null || plan == Plan) return;
        Plan = plan;
        OnChange?.Invoke();
    }

    private void Learn(SyncRelayUsage? usage)
    {
        if (usage is null) return;
        var isNew = usage != Usage;
        Usage = usage;
        // 服务器那一份看不出来，等下一次能传大内容时才算恢复。
        if (Exhaustion != SyncRelayExhaustion.Server || usage.Exhaustion is not null) Exhaustion = usage.Exhaustion;
        if (isNew) OnChange?.Invoke();
    }

    private void Exhaust(SyncRelayExhaustion? exhaustion)
    {
        if (Exhaustion == exhaustion) return;
        Exhaustion = exhaustion;
        OnChange?.Invoke();
    }

    public void DidOpenBulk() => Exhaust(null);

    private static byte[]? Nonce(string? text)
    {
        try
        {
            return text is { Length: >= 32 } ? Convert.FromHexString(text) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static SyncRelayDial Session(SyncRelayAddress address, string token) => cancellation => address.OpenAsync("/v1/session", token, cancellation);

    private (int Space, string Tag)? Place(SyncRelayMessage message) =>
        message is { Space: { } space, Device: { } tag } && space >= 0 && space < _present.Count ? (space, tag) : null;

    /// <summary>心跳的回答里带着最新的用量和在线台数。</summary>
    private void AskUsage() => Send(new SyncRelayMessage("ping"));

    private void KeepAlive(Connection connection) => queue.PostDelayed(PingInterval, () =>
    {
        if (_connection != connection) return;
        // 上一次问的还没有回音。
        if (SyncClock.Now - _lastHeard > PingInterval * 1.8)
        {
            Lose(SyncRelayState.Unreachable);
            return;
        }
        AskUsage();
        KeepAlive(connection);
    });

    // MARK: 接通

    /// <summary>同一空间里在线的其他设备。</summary>
    public IReadOnlyList<string> Others(SyncSpaceKey key) =>
        Current?.Keys.Index().FirstOrDefault(item => item.Item.Equals(key)) is { Item: not null } found && found.Index < _present.Count ? [.. _present[found.Index]] : [];

    /// <summary>这台设备现在在哪个空间里。拿着新钥匙的优先。</summary>
    public SyncSpaceKey? KeyFor(string device)
    {
        if (State != SyncRelayState.Online || Current is not { } setup) return null;
        for (var index = 0; index < _present.Count; index++)
        {
            if (_present[index].Contains(setup.Keys[index].RelayTag(device))) return setup.Keys[index];
        }
        return null;
    }

    /// <summary>请中继接通一台设备。</summary>
    public void Call(string tag, SyncSpaceKey key, SyncLinkPurpose purpose, Action<SyncRelayDial?, SyncRelayRefusal?> reply)
    {
        var space = Current?.Keys.ToList().FindIndex(item => item.Equals(key)) ?? -1;
        if (State != SyncRelayState.Online || space < 0)
        {
            reply(null, SyncRelayRefusal.Unreachable);
            return;
        }
        var id = SyncBytes.RandomId();
        _requests[id] = reply;
        Send(new SyncRelayMessage("open", Id: id, Space: space, Device: tag, Kind: purpose == SyncLinkPurpose.Bulk ? "bulk" : "main"));
        queue.PostDelayed(Patience, () =>
        {
            if (_requests.Remove(id, out var waiting)) waiting(null, SyncRelayRefusal.Unreachable);
        });
    }
}
