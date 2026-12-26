using System.Net;
using System.Net.Sockets;

namespace PastePlus.Sync;

/// <summary>一次拨号：同时试几个地址，先通先用。</summary>
internal sealed class SyncDialAttempt(int remaining)
{
    public bool IsOver { get; private set; }

    /// <summary>现有的连接还好好的，只是想换一条更近的路。</summary>
    public bool IsUpgrade { get; set; }

    public List<SyncDelayedAction> Pending { get; } = [];
    public List<SyncLink> Links { get; } = [];
    public int Remaining { get; set; } = remaining;

    public void Cancel() => Finish(winner: null);

    public void Finish(SyncLink? winner)
    {
        if (IsOver) return;
        IsOver = true;
        foreach (var action in Pending) action.Cancel();
        foreach (var link in Links.Where(link => link != winner).ToList()) link.Close();
        Pending.Clear();
        Links.Clear();
    }
}

public sealed partial class SyncEngine
{
    // MARK: 拨号

    private void DialEveryone()
    {
        if (!_isRunning) return;
        foreach (var device in Vault.State.Devices) Dial(device.Id);
        DialManualEndpoints();
    }

    /// <summary>唤醒或网络变化后：检查现有连接，同时立刻拨号，不等检查结果。</summary>
    private void Reconnect()
    {
        if (!_isRunning) return;
        _transport.RestartDiscovery();
        foreach (var device in Vault.State.Devices)
        {
            var peer = Peer(device.Id);
            peer.SaidGoodbye = false;
            peer.LostAt = SyncClock.Now;
            // 正在拨的还是换网络之前的路，等它失败太慢，重新拨。
            peer.Attempt?.Cancel();
            peer.Attempt = null;
            if (peer.Main is { } main) Probe(main, peer);
            Dial(device.Id, evenIfConnected: true);
        }
        DialManualEndpoints();
        _relay.Reconnect();
        EmitStatus();
    }

    private void ScheduleDial(string id, double delay, bool evenIfConnected = false)
    {
        if (!_isRunning) return;
        var peer = Peer(id);
        peer.Retry?.Cancel();
        peer.Retry = Queue.PostDelayed(delay, () => Dial(id, evenIfConnected));
    }

    /// <summary>
    /// 没有连接，或者现有的连接问了好一会儿还没有回音。
    ///
    /// 刚问出去的不算：隔着大洋，一个来回就要小半秒。把这小半秒当成断线，会拨一条新的把好好的连接换掉，正在传的也跟着断。
    /// </summary>
    private bool IsLost(SyncPeer peer) => peer.Main is not { } main || main.HasBeenSilent(Configuration.Timing.Doubt);

    private double RetryDelay(SyncPeer peer)
    {
        var schedule = Configuration.Timing.Retry;
        if (peer.SaidGoodbye) return schedule[^1].Delay;
        var elapsed = SyncClock.Now - peer.LostAt;
        return schedule.First(step => elapsed < step.Within).Delay;
    }

    internal void Dial(string id, bool evenIfConnected = false)
    {
        if (!_isRunning || Record(id) is not { } record) return;
        var peer = Peer(id);
        // 刚唤醒、刚换网络时，原来的连接多半已经不通，不等它的回音。
        var isLost = IsLost(peer) || (evenIfConnected && peer.Main is { IsAwaitingPong: true });
        if (isLost && peer.Attempt is { IsUpgrade: true })
        {
            // 想换路的时候原来的断了，要把所有的路都试一遍。
            peer.Attempt.Cancel();
            peer.Attempt = null;
        }
        SyncDistance? distance = peer.Main is { } open ? Distance(open) : null;
        if (peer.Attempt is not null || (!isLost && distance == SyncDistance.Direct && !evenIfConnected)) return;
        // 走着组网工具，而且还通着：只看看能不能换成局域网。
        var staysNearby = distance == SyncDistance.Overlay && !isLost && !evenIfConnected;
        var candidates = staysNearby ? NearbyCandidates(record, peer) : Candidates(record, peer);
        if (staysNearby && candidates.Count == 0) return;
        // 已经有能用的连接时，再拨只是为了换成更近的。
        var relayKey = isLost ? _relay.KeyFor(id) : null;
        if (candidates.Count == 0 && relayKey is null)
        {
            ScheduleDial(id, RetryDelay(peer));
            return;
        }
        var attempt = Open(candidates, record.PublicKey, SyncLinkPurpose.Main, link =>
        {
            var current = _peers.GetValueOrDefault(id);
            if (current is not null) current.Attempt = null;
            if (link is null)
            {
                // 没有连上，或者走着中继，就接着找。走组网工具的，附近能看到它才再试。
                if (current is not null && (IsLost(current) || current.Main is { IsRelayed: true } || (IsOverlay(current) && current.Services.Count > 0)))
                {
                    ScheduleDial(id, RetryDelay(current));
                }
            }
            // 拨通的还是组网工具的路，换了也没有意义，还会没完没了地换。
            else if (staysNearby && current?.Main is { IsClosed: false } main && Distance(link) <= Distance(main)) link.Close();
            else Begin(link);
        }, relayKey is null ? null : (id, relayKey));
        attempt.IsUpgrade = !isLost;
        peer.Attempt = attempt;
    }

    private SyncDistance Distance(SyncLink link) => link.IsRelayed ? SyncDistance.Relay
        : Configuration.Kind(link.RemoteHost ?? "") == SyncNetworkKind.Overlay ? SyncDistance.Overlay : SyncDistance.Direct;

    private bool IsOverlay(SyncPeer peer) => peer.Main is { } main && Distance(main) == SyncDistance.Overlay;

    /// <summary>对方就在同一个网络里，不经过组网工具也连得到。</summary>
    private bool IsNearby(string host) =>
        Configuration.IsLoopbackOnly ? Configuration.Kind(host) == SyncNetworkKind.Lan : SyncAddress.Route(host) == SyncConnection.Lan;

    /// <summary>不经过组网工具就能到的地址。</summary>
    private List<SyncEndpoint> NearbyCandidates(SyncDeviceRecord record, SyncPeer peer) =>
    [
        .. peer.Services.Values.SelectMany(endpoints => endpoints).Where(endpoint => Configuration.Kind(endpoint.Host) != SyncNetworkKind.Overlay)
            .Concat(record.Addresses.Where(endpoint => IsNearby(endpoint.Host)))
            .Where(endpoint => !_ownEndpoints.Contains(endpoint)).Distinct().Take(8),
    ];

    /// <summary>顺序：自动发现的位置、上次连通的地址、局域网地址、组网工具地址。刚发现的一定在同一个网络里，所以排在最前。</summary>
    private List<SyncEndpoint> Candidates(SyncDeviceRecord record, SyncPeer peer)
    {
        List<SyncEndpoint> found = [];
        foreach (var endpoints in peer.Services.Values) found.AddRange(endpoints);
        if (Vault.State.Reachable.TryGetValue(record.Id, out var known)) found.Add(known);
        foreach (var host in SyncAddress.Sorted(record.Addresses.Select(endpoint => endpoint.Host).Distinct()))
        {
            found.AddRange(record.Addresses.Where(endpoint => endpoint.Host == host));
        }
        // 对方登记过的地址现在可能已经分给了本机。
        return [.. found.Where(endpoint => !_ownEndpoints.Contains(endpoint)).Distinct().Take(12)];
    }

    private void DialManualEndpoints()
    {
        if (!_isRunning || !Vault.IsConfigured) return;
        foreach (var endpoint in _manualEndpoints.ToList()) DialManual(endpoint);
    }

    private void DialManual(SyncEndpoint endpoint) => Open([endpoint], publicKey: null, SyncLinkPurpose.Main, link =>
    {
        if (link is not null)
        {
            Begin(link);
            return;
        }
        // 对方可能还没开机或没打开同步，过一会儿再试，直到连上或用户改了地址。
        Queue.PostDelayed(15, () =>
        {
            if (_isRunning && _manualEndpoints.Contains(endpoint)) DialManual(endpoint);
        });
    });

    /// <summary>自动发现了一台属于本空间、但名单里还没有的设备。</summary>
    internal void DialUnknown(IReadOnlyList<SyncEndpoint> endpoints)
    {
        if (!_isRunning || !Vault.IsConfigured || endpoints.Count == 0) return;
        Open(endpoints, publicKey: null, SyncLinkPurpose.Main, link =>
        {
            if (link is not null) Begin(link);
        });
    }

    /// <summary>依次错开开拨，第一条握手成功、身份也对得上的胜出，其余取消。</summary>
    /// <param name="publicKey">应当接电话的设备；null 表示谁都可以。</param>
    /// <param name="route">直连一时不通的话，同时请中继接通这台设备。</param>
    private SyncDialAttempt Open(
        IReadOnlyList<SyncEndpoint> endpoints, byte[]? publicKey, SyncLinkPurpose purpose, Action<SyncLink?> settle,
        (string Device, SyncSpaceKey Key)? route = null)
    {
        var attempt = new SyncDialAttempt(endpoints.Count + (route is null ? 0 : 1));
        if (route is { } relayed)
        {
            attempt.Pending.Add(Queue.PostDelayed(endpoints.Count == 0 ? 0 : Configuration.Timing.RelayDelay, () => Call(relayed.Device, relayed.Key, purpose, (link, _) =>
            {
                if (attempt.IsOver) link?.Close();
                else if (link is null) GiveUp(attempt, settle);
                else Start(link, publicKey, attempt, settle, retry: null);
            })));
        }
        foreach (var (index, endpoint) in endpoints.Index())
        {
            attempt.Pending.Add(Queue.PostDelayed(
                index * Configuration.Timing.DialStagger, () => Open(endpoint, Vault.UsableKeys.ToArray(), publicKey, purpose, attempt, settle)));
        }
        return attempt;
    }

    private void Open(
        SyncEndpoint endpoint, ReadOnlyMemory<SyncSpaceKey> keys, byte[]? publicKey, SyncLinkPurpose purpose,
        SyncDialAttempt attempt, Action<SyncLink?> settle)
    {
        if (attempt.IsOver || keys.Length == 0) return;
        var link = new SyncLink(MakeLinkNumber(), endpoint, new SyncLinkMode(keys.Span[0]), Vault.Identity, Queue) { Purpose = purpose };
        // 连上了却马上被断开，多半是对方不认这把钥匙。用旧钥匙再试，好把换钥匙的消息送到。
        Start(link, publicKey, attempt, settle, keys.Length < 2 ? null : () => Open(endpoint, keys[1..], publicKey, purpose, attempt, settle));
    }

    private static void GiveUp(SyncDialAttempt attempt, Action<SyncLink?> settle)
    {
        if (--attempt.Remaining > 0 || attempt.IsOver) return;
        attempt.Finish(winner: null);
        settle(null);
    }

    private void Start(SyncLink link, byte[]? publicKey, SyncDialAttempt attempt, Action<SyncLink?> settle, Action? retry)
    {
        attempt.Links.Add(link);
        link.OnOpen = _ =>
        {
            if (attempt.IsOver)
            {
                link.Close();
            }
            else if (publicKey is null || publicKey.AsSpan().SequenceEqual(link.RemotePublicKey))
            {
                attempt.Finish(winner: link);
                settle(link);
            }
            else
            {
                // 这个地址现在属于另一台自己的设备：照样可以用，但不算这次拨号成功。
                attempt.Links.Remove(link);
                Begin(link);
                GiveUp(attempt, settle);
            }
        };
        link.OnClose = (_, reason) =>
        {
            attempt.Links.Remove(link);
            if (attempt.IsOver) return;
            // 拨不通很平常（对方关机、地址过期），只记连上了却被拒绝的。
            if (link.DidConnect) Log($"dial #{link.Number} refused: {reason}");
            if (link.DidConnect && reason != SyncError.TimedOut && retry is not null) retry(); else GiveUp(attempt, settle);
        };
        link.Start(Configuration.Timing.Handshake);
    }

    // MARK: 接听

    internal void Accept(Socket socket)
    {
        var waiting = _links.Values.Count(link => !link.IsInitiator && !link.IsRegistered && link.Purpose == SyncLinkPurpose.Main);
        if (waiting >= 16 || RemoteHost(socket) is not { } host || !SyncAddress.AcceptsInbound(host, Configuration.IsLoopbackOnly))
        {
            socket.Dispose();
            return;
        }
        var link = new SyncLink(MakeLinkNumber(), socket, Vault.Identity, Queue, IncomingModes);
        _links[link.Number] = link;
        link.OnOpen = _ =>
        {
            if (link.Mode == SyncLinkMode.Pairing)
            {
                _links.Remove(link.Number);
                HostPairing(link);
            }
            else
            {
                Begin(link);
            }
        };
        link.OnClose = (_, reason) =>
        {
            _links.Remove(link.Number);
            Log($"turned away #{link.Number}: {reason}");
        };
        link.Start(Configuration.Timing.Handshake);
    }

    private static string? RemoteHost(Socket socket)
    {
        try
        {
            return socket.RemoteEndPoint is IPEndPoint remote ? SyncAddress.Host(remote.Address) : null;
        }
        catch (SocketException)
        {
            // 对方已经断开。
            return null;
        }
    }

    private List<SyncLinkMode> IncomingModes()
    {
        List<SyncLinkMode> modes = _isRunning ? [.. Vault.UsableKeys.Select(key => new SyncLinkMode(key))] : [];
        if (AcceptsPairing) modes.Add(SyncLinkMode.Pairing);
        return modes;
    }

    // MARK: 互相确认

    private static bool IsLower(string id, string other) => string.CompareOrdinal(id, other) < 0;

    /// <summary>握手已完成。拨号的一方先打招呼。</summary>
    private void Begin(SyncLink link)
    {
        _links[link.Number] = link;
        // 握手已经证明了对方手里的长期密钥，认得的设备马上就知道是谁。
        link.PeerId = Vault.State.Devices.Find(device => device.PublicKey.AsSpan().SequenceEqual(link.RemotePublicKey))?.Id;
        link.OnFrame = Receive;
        link.OnPartial = ReceivePartial;
        link.OnClose = DidClose;
        if (link.IsInitiator) SendHello(link);
        // 已经用同一把钥匙连着这台设备了，专门传大内容的这条不会被拒绝。不等它回话就开始要，省一个来回。
        if (link is { IsInitiator: true, IsRelayed: true, Purpose: SyncLinkPurpose.Bulk, PeerId: { } id, Mode.Key: { } key } && key.Equals(Vault.Space)
            && _peers.GetValueOrDefault(id)?.Main?.RemoteHello?.KeyID == key.KeyId)
        {
            AttachBulk(link, id);
        }
        Queue.PostDelayed(Configuration.Timing.Handshake, () =>
        {
            if (link is { IsRegistered: false, IsWaitingForApproval: false }) link.Close(SyncError.TimedOut);
        });
    }

    private void SendHello(SyncLink link)
    {
        if (Vault.Space is not { } space)
        {
            link.Close();
            return;
        }
        link.DidSendHello = true;
        Send(new SyncHello(Vault.Identity.Id, Vault.State.Epoch, space.KeyId, link.Purpose, _instance,
            link.IsRelayed ? Vault.State.Name : null, link.IsRelayed ? SyncPlatform.Windows : null), link);
    }

    private void Receive(SyncHello hello, SyncLink link)
    {
        if (Vault.Space is not { } space || link.Mode?.Key is not { } usedKey)
        {
            link.Close();
            return;
        }
        if (hello.Device == Vault.Identity.Id)
        {
            // 拨到了自己。启动编号不同则说明另一台电脑带着同一份身份，换一个新的。
            link.Close();
            if (hello.Instance != _instance) RenewIdentity();
            return;
        }
        if (!SyncBytes.IsId(hello.Device) || hello.Epoch is < 0 or > SyncProtocol.MaximumEpoch)
        {
            link.Close(SyncError.Malformed);
            return;
        }
        var known = Record(hello.Device);
        if ((link.PeerId is { } expected && expected != hello.Device) || (known is not null && !known.PublicKey.AsSpan().SequenceEqual(link.RemotePublicKey)))
        {
            link.Close(SyncError.AuthenticationFailed);
            return;
        }
        (link.PeerId, link.RemoteHello) = (hello.Device, hello);
        if (!link.IsInitiator) link.Purpose = hello.Purpose;

        // 名单里没有的设备，必须用当前的钥匙握手，光会说出钥匙编号不算。
        if (known is null && !usedKey.Equals(space))
        {
            Reject(link, Vault.State.Removed.Contains(hello.Device) ? SyncRejection.Removed : SyncRejection.OutdatedCode);
            return;
        }
        if (known is null && link.IsRelayed && (Vault.State.Epoch > 0 || hello.Epoch == 0) && !_approved.Contains(hello.Device))
        {
            // 两台都还没有加入的设备互相帮不上忙。
            if (Vault.State.Epoch > 0) AskToJoin(hello, link); else link.Close();
            return;
        }
        Welcome(hello, link);
    }

    /// <summary>已经确认是自己的设备：对齐钥匙，然后开始用这条连接。</summary>
    private void Welcome(SyncHello hello, SyncLink link)
    {
        if (Vault.Space is not { } space)
        {
            link.Close();
            return;
        }
        if (hello.KeyID != space.KeyId)
        {
            // 两台设备在断开期间各自移除过别的设备，代数相同、钥匙不同：编号较小的一方再换一次。
            if (Vault.State.Epoch == hello.Epoch && IsLower(Vault.Identity.Id, hello.Device)) RotateKey(removing: null);
            if (Vault.State.Epoch > hello.Epoch) SendRekey(link);
            else if (!link.DidSendHello) SendHello(link);
            return;
        }
        if (Vault.State.Epoch == 0 && hello.Epoch > 0)
        {
            Vault.State.Epoch = hello.Epoch;
            SaveSoon();
        }
        if (link.Purpose == SyncLinkPurpose.Main) SettleDuplicates(link, hello.Device); else AttachBulk(link, hello.Device);
    }

    /// <summary>
    /// 两台设备同时拨通了对方，会出现两条连接，只留一条。
    ///
    /// 两边按同样的规则选择，不会各留一条：同一方拨的留新的，因为只有认为旧的断了才会重拨；
    /// 双方各拨一条，留设备编号较小一方拨的。旧连接还在等存活检查结果的，不算数。
    /// </summary>
    private void SettleDuplicates(SyncLink link, string id)
    {
        if (Peer(id).Main is not { IsClosed: false, IsAwaitingPong: false } old || old == link
            // 走的路不一样时，总是留近的。
            || (Distance(old) != Distance(link) ? Distance(old) < Distance(link) : old.IsInitiator == link.IsInitiator || link.IsInitiator == IsLower(Vault.Identity.Id, id)))
        {
            Register(link, id);
            return;
        }
        if (link.IsInitiator)
        {
            link.Close();
            return;
        }
        // 对方愿意重拨，说明旧连接在它那边可能已经断了。问一声再决定。
        var patience = Math.Min(1, Configuration.Timing.Probe);
        old.Probe(patience);
        Queue.PostDelayed(patience + 0.05, () =>
        {
            if (link.IsClosed || link.IsRegistered) return;
            var main = _peers.GetValueOrDefault(id)?.Main;
            // 等的时候已经换了一条，例如刚换到局域网。要和现在这条重新比。
            if (main != old && main is { IsClosed: false }) SettleDuplicates(link, id);
            // 问过之后只要收到任何数据，就不再等回音了。
            else if (main == old && old is { IsClosed: false, IsAwaitingPong: false }) Reject(link, SyncRejection.Duplicate);
            else Register(link, id);
        });
    }

    private void Register(SyncLink link, string id)
    {
        var peer = Peer(id);
        var old = peer.Main;
        peer.Main = link;
        link.IsRegistered = true;
        link.IsWaitingForApproval = false;
        _joinWaits.Remove(link.Number);
        peer.Attempt?.Cancel();
        peer.Attempt = null;
        peer.Retry?.Cancel();
        peer.SaidGoodbye = false;
        if (old is not null && old != link)
        {
            old.IsRegistered = false;
            old.Close();
        }
        if (!link.DidSendHello) SendHello(link);
        if (link.IsInitiator)
        {
            if (link.RemoteEndpoint is { } remote) Vault.State.Reachable[id] = remote;
            _manualEndpoints.RemoveAll(endpoint => endpoint == link.Endpoint || endpoint == link.RemoteEndpoint);
        }
        Log($"connected #{link.Number} {(link.IsInitiator ? "to" : "from")} {id} via {(link.IsRelayed ? "Relay" : Configuration.Kind(link.RemoteHost ?? ""))}");
        Vault.State.LastSeen[id] = SyncClock.WallMillis;
        SendInfo(link, isFirst: true);
        SaveSoon();
        EmitStatus();
        var distance = Distance(link);
        if (distance < SyncDistance.Direct) ScheduleDial(id, Configuration.Timing.DirectRetry);
        // 换成更近的路以后，正在传的大内容也跟着换过来。
        foreach (var bulk in peer.Bulk.Where(bulk => Distance(bulk) < distance).ToList()) bulk.Close();
        ResumeTransfers(id);
        ResumeDeliveries(peer, link);
    }

    private void DidClose(SyncLink link, SyncError reason)
    {
        _links.Remove(link.Number);
        if (link.IsWaitingForApproval)
        {
            ForgetApproval(link);
            EmitStatus();
        }
        Log($"closed #{link.Number} {link.Purpose} {link.PeerId ?? "?"}: {reason}");
        if (link.PeerId is not { } id || !_peers.TryGetValue(id, out var peer)) return;
        peer.Bulk.Remove(link);
        if (peer.Main == link)
        {
            (peer.Main, peer.LostAt) = (null, SyncClock.Now);
            Vault.State.LastSeen[id] = SyncClock.WallMillis;
            SaveSoon();
            EmitStatus();
            PauseDeliveries(id);
            StopCatchingUp(id);
            // 编号较小的一方先拨，另一方稍等，减少同时拨通两条的情况。
            ScheduleDial(id, peer.SaidGoodbye ? RetryDelay(peer) : IsLower(Vault.Identity.Id, id) ? 0.1 : 0.6);
        }
        else if (link is { IsInitiator: true, Purpose: SyncLinkPurpose.Main } && peer is { Main: null, Attempt: null })
        {
            ScheduleDial(id, RetryDelay(peer));
        }
        TransferLinkClosed(link, id);
    }

    private void RenewIdentity()
    {
        foreach (var link in _links.Values.ToList()) link.Close();
        Vault.RenewIdentity();
        _policy = new SyncRelayPolicy(Vault.Identity.Id, _policy.Latest, _policy.Remembered);
        Vault.State.JoinedAt = SyncClock.WallMillis;
        SaveNow();
        _transport.RefreshAdvertisement();
        UpdateRelay();
        EmitStatus();
        Reconnect();
    }

    // MARK: 收发消息

    private void Send(SyncMessage message, SyncLink link)
    {
        if (link.IsClosed || link.Mode?.Key is not { } usedKey) return;
        // 对方已经报过它手里是哪把钥匙，就用那一把。
        var key = (link.RemoteHello is { } hello ? Vault.Key(hello.KeyID) : null) ?? usedKey;
        try
        {
            var (meta, body) = message.Encode();
            link.SendEnvelope(SyncEnvelope.Seal(SyncEnvelopeHeader.Create(key.KeyId, Vault.Identity.Id, link.PeerId ?? "*"), meta, body, key.EnvelopeKey));
        }
        catch (SyncException error)
        {
            link.Close(error.Error);
        }
    }

    private void Reject(SyncLink link, SyncRejection reason)
    {
        Log($"telling {reason} on #{link.Number} to {link.PeerId ?? "?"}");
        Send(new SyncBye(reason), link);
        link.CloseAfterSending();
    }

    private void Receive(SyncLink link, SyncFrame frame)
    {
        switch (frame)
        {
            case SyncFrame.Envelope(var data):
                try
                {
                    Handle(Open(data.Span, link), link);
                }
                catch (SyncException error) when (error.Version > SyncProtocol.Version && link.PeerId is not null)
                {
                    Emit(new SyncEvent.Notice(SyncNoticeKind.PeerNeedsUpgrade, NameOf(link.PeerId)));
                }
                catch (SyncException error)
                {
                    link.Close(error.Error);
                }
                break;
            case SyncFrame.Chunk chunk:
                ReceiveChunk(chunk, link);
                break;
            default:
                link.Close(SyncError.Malformed);
                break;
        }
    }

    private SyncMessage Open(ReadOnlySpan<byte> data, SyncLink link)
    {
        var header = SyncEnvelope.Header(data);
        var key = link.Mode?.Key?.KeyId == header.K ? link.Mode.Key : Vault.Space?.KeyId == header.K ? Vault.Space : null;
        if (key is null || (link.PeerId is { } id && header.From != id)) throw new SyncException(SyncError.AuthenticationFailed);
        var (_, meta, body) = SyncEnvelope.Open(data, key.EnvelopeKey);
        return SyncMessage.Decode(meta, body);
    }

    private void Handle(SyncMessage message, SyncLink link)
    {
        switch (message)
        {
            case SyncHello hello: Receive(hello, link); return;
            case SyncRekey rekey: Receive(rekey, link); return;
            case SyncBye bye: Receive(bye.Reason, link); return;
            case SyncWait wait: Receive(wait, link); return;
        }
        // 其余消息只接受已经确认过身份的设备。
        if (!link.IsRegistered || link.PeerId is not { } id) return;
        switch (message)
        {
            case SyncInfo info: Receive(info, id, link); break;
            case SyncClipMessage clip: Receive(clip, id, link); break;
            case SyncWant want: Resend(want.Id, link); break;
            case SyncFetch fetch: Serve(fetch, link); break;
            case SyncDial: OpenBulk(id); break;
            case SyncDirectReport report: Receive(report, id); break;
        }
    }

    // MARK: 名单、改名与换钥匙

    private void SendInfo(SyncLink link, bool isFirst = false) => Send(
        new SyncInfo(
            [SelfRecord, .. Vault.State.Devices], Vault.State.Removed, _policy.Latest, _outgoing.LatestInfo(_policy), _preferences.Receives, Vault.Relay,
            isFirst && _preferences.Sends && _outgoing.Missed() is { Count: > 0 } missed ? missed : null), link);

    private void BroadcastInfo(string? except = null)
    {
        foreach (var link in MainLinks().Where(link => link.PeerId != except)) SendInfo(link);
    }

    private void Receive(SyncInfo info, string id, SyncLink link)
    {
        var own = info.Devices.FirstOrDefault(device => device.Id == id);
        if (own is not { IsValid: true } || !own.PublicKey.AsSpan().SequenceEqual(link.RemotePublicKey))
        {
            link.Close(SyncError.AuthenticationFailed);
            return;
        }
        if (info.Clock is { } clock) _policy.Observe(clock);
        Peer(id).Direct = info.Receives switch
        {
            true => SyncDirectSupport.Ready,
            false => SyncDirectSupport.Off,
            null => SyncDirectSupport.Outdated,
        };
        if (_approved.Remove(id) && id == _inviteGuest) CloseInvite();
        var addresses = Record(id)?.Addresses ?? [];
        Merge(info.Devices, info.Removed, id);
        // 对方换了网络，也许已经到了同一个网络里。
        if (Record(id) is { } record && !record.Addresses.SequenceEqual(addresses)) Dial(id);
        if (info.Relay is { IsValid: true } theirs && theirs.ChangedAt > (Vault.Relay?.ChangedAt ?? 0))
        {
            Adopt(theirs);
            BroadcastInfo(except: id);
        }
        if (!Vault.State.Reachable.ContainsKey(id) && link.LastingHost is { } host && own.Addresses.Count > 0)
        {
            Vault.State.Reachable[id] = new SyncEndpoint(host, own.Addresses[0].Port);
        }
        EmitStatus();
        // 断线期间对方有新的复制，而且还不算久，就要过来。本机加入之前复制的不要：只同步新内容，不传以前的。
        SyncTimestamp? newest = null;
        if (info.Latest is { } latest && _preferences.Receives && latest.Id.Device == id && IsRecent(latest.Age, CatchUpWindow) && _policy.IsNews(latest.Id))
        {
            newest = latest.Id;
            Send(new SyncWant(latest.Id), link);
        }
        if (info.Recent is { } recent) CatchUp([.. recent.Where(copy => copy.Id != newest && copy.Id.Device == id && IsRecent(copy.Age, ContentLifetime))], id, link);
    }

    private bool IsRecent(long age, double window) => age >= 0 && age <= window * 1000 && age <= SyncClock.WallMillis - Vault.State.JoinedAt;

    private void SendRekey(SyncLink link)
    {
        if (Vault.Space is { } space) Send(new SyncRekey(Vault.State.Epoch, space.Seed, [SelfRecord, .. Vault.State.Devices], Vault.State.Removed), link);
    }

    private void Receive(SyncRekey rekey, SyncLink link)
    {
        // 只听名单里的设备的；它的身份已经由握手证明。
        if (link.PeerId is not { } id || Record(id) is null)
        {
            link.Close(SyncError.AuthenticationFailed);
            return;
        }
        if (rekey.Epoch <= Vault.State.Epoch) return;
        if (SyncSpaceKey.FromSeed(rekey.Seed) is not { } key || rekey.Epoch > SyncProtocol.MaximumEpoch || rekey.Removed.Contains(Vault.Identity.Id))
        {
            link.Close(SyncError.Malformed);
            return;
        }
        Vault.Adopt(key, rekey.Epoch, SyncClock.WallMillis);
        // 名单以换钥匙的那台为准。它不认识的设备可能是被移除的设备拿着旧恢复码重新加入的，一律请出去。
        var trusted = rekey.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var device in Vault.State.Devices.Where(device => !trusted.Contains(device.Id)).ToList()) Drop(device.Id);
        var knowsRemovedDevice = trusted.Overlaps(Vault.State.Removed);
        Merge(rekey.Devices, rekey.Removed, id);
        _transport.RefreshAdvertisement();
        // 对方还信任着本机已经移除的设备，它也拿到了这把新钥匙，所以要再换一次。
        if (knowsRemovedDevice) RotateKey(removing: null);
        // 顺手转告还连着的其他设备。它们已经换过的话会直接忽略。
        foreach (var other in MainLinks().Where(other => other != link)) SendRekey(other);
        if (knowsRemovedDevice && !link.IsRegistered) SendRekey(link);
        SendHello(link);
        if (!link.IsRegistered && link.RemoteHello is { } hello) Receive(hello, link);
        DialEveryone();
        SaveNow();
        UpdateRelay();
        EmitStatus();
    }

    private void Receive(SyncRejection reason, SyncLink link)
    {
        Log($"told {reason} on #{link.Number} by {link.PeerId ?? "?"}");
        var known = link.PeerId is { } id ? Record(id) : null;
        switch (reason)
        {
            case SyncRejection.OutdatedCode when Vault.State.Epoch == 0:
                Expel(SyncIssue.OutdatedCode);
                return;
            case SyncRejection.Declined when Vault.State.Epoch == 0:
                Expel(SyncIssue.Declined);
                return;
            // 只有名单里的设备说了才算。它不再认识本机，说明本机已经不在同步里了。
            case SyncRejection.Removed or SyncRejection.OutdatedCode when known is not null:
                Expel(SyncIssue.Removed);
                return;
            case SyncRejection.Stopped when known is not null:
                Peer(known.Id).SaidGoodbye = true;
                break;
            case SyncRejection.Left when known is not null && link.IsRegistered:
                Drop(known.Id);
                Emit(new SyncEvent.Notice(SyncNoticeKind.DeviceLeft, known.Name));
                SaveSoon();
                EmitStatus();
                break;
        }
        link.Close();
    }

    private void Expel(SyncIssue issue)
    {
        _issues.Clear();
        _issues.Add(issue);
        ForgetSpace(telling: null);
    }
}
