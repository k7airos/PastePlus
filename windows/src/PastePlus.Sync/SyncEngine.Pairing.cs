namespace PastePlus.Sync;

/// <summary>一次正在进行的配对。只在引擎的队列上使用。</summary>
internal sealed class SyncPairingSession(SyncLink link, bool isHost)
{
    public SyncLink Link { get; } = link;
    public bool IsHost { get; } = isHost;
    public byte[] Nonce { get; } = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    public byte[]? Commitment { get; set; }
    public string PeerName { get; set; } = "";
    public SyncPlatform PeerPlatform { get; set; } = SyncPlatform.Mac;
    public string? Digits { get; set; }
    public bool IsConfirmed { get; set; }
    public SyncDeviceRecord? PeerRecord { get; set; }
    public bool DidSendWelcome { get; set; }
}

public sealed partial class SyncEngine
{
    private const int MaximumFailures = 5;
    private const double FailureWindow = 600;
    private const double VerificationTimeout = 120;

    private readonly List<double> _pairingFailures = [];
    private DateTimeOffset? _pairingUntil;
    private SyncPairingSession? _pairing;
    private SyncLink? _pairingAttempt;
    /// <summary>正在用连接码加入，每次的编号都不同。取消以后，那一次的结果就不理了。</summary>
    private int? _visit;

    /// <summary>只在窗口打开、且没有别的设备正在配对时才接受。</summary>
    internal bool AcceptsPairing => (_pairing is null || IsReachingOut) && _pairingUntil > DateTimeOffset.UtcNow;

    /// <summary>本机刚去连别人，数字还没出来。</summary>
    private bool IsReachingOut => _pairingAttempt is not null || _pairing is { IsHost: false, Digits: null };

    // MARK: 公开方法

    /// <summary>打开「添加设备」窗口，等另一台设备来连。</summary>
    public void OpenPairingWindow() => Queue.Post(() =>
    {
        if (!_isRunning || !Vault.IsConfigured || _pairing is not null) return;
        var now = SyncClock.Now;
        _pairingFailures.RemoveAll(time => now - time > FailureWindow);
        if (_pairingFailures.Count >= MaximumFailures)
        {
            Fail(SyncPairingFailure.TooManyAttempts);
            return;
        }
        var until = DateTimeOffset.UtcNow.AddSeconds(Configuration.Timing.PairingWindow);
        _pairingUntil = until;
        _transport.RefreshAdvertisement();
        Show(new SyncPairingState.Hosting(until));
        Queue.PostDelayed(Configuration.Timing.PairingWindow, () =>
        {
            if (_pairingUntil != until || _pairing is not null) return;
            ClosePairing();
            Fail(SyncPairingFailure.Expired);
        });
    });

    /// <summary>关闭配对窗口，或取消正在进行的配对。</summary>
    public void CancelPairing() => Queue.Post(() =>
    {
        ClosePairing();
        Show(new SyncPairingState.Idle());
    });

    /// <summary>在局域网里寻找正在等待配对的设备，结果通过 <see cref="SyncEvent.NearbyChanged"/> 给出。</summary>
    public void BrowseForNearbyDevices(bool isEnabled) => Queue.Post(() => _transport.BrowseForPairing(isEnabled));

    /// <summary>加入附近那台设备所在的同步空间。自己先建了一个、还没有别的设备时也可以，原来的不要了。</summary>
    public void PairWithNearby(string id) => Queue.Post(() => BeginJoining(_transport.EndpointsOfNearby(id)));

    /// <summary>按地址加入，用于 Tailscale 等发现不了对方的网络。</summary>
    public void PairAt(SyncEndpoint endpoint) => Queue.Post(() => BeginJoining([endpoint]));

    /// <summary>用户核对 6 位数字的结果。</summary>
    public void ConfirmPairing(bool matches) => Queue.Post(() =>
    {
        if (_pairing is not { Digits: { } digits, IsConfirmed: false } session) return;
        if (!matches)
        {
            Send(new SyncPairingMessage(SyncPairingStep.Cancel), session);
            session.Link.CloseAfterSending();
            EndPairing(countsAsFailure: true);
            Show(new SyncPairingState.Idle());
            return;
        }
        session.IsConfirmed = true;
        Show(new SyncPairingState.Verifying(digits, session.PeerName, session.PeerPlatform, IsConfirmed: true));
        if (session.IsHost) WelcomeIfReady(session);
        else Send(new SyncPairingMessage(SyncPairingStep.Confirm, Device: SelfRecord with { AddedAt = SyncClock.WallMillis }), session);
    });

    // MARK: 流程

    private void Show(SyncPairingState state) => Emit(new SyncEvent.PairingChanged(state));

    private void Fail(SyncPairingFailure reason) => Show(new SyncPairingState.Failed(reason));

    private void ClosePairing()
    {
        if (_pairingUntil is null && _pairing is null && _pairingAttempt is null && _visit is null) return;
        if (_pairing is { } session)
        {
            Send(new SyncPairingMessage(SyncPairingStep.Cancel), session);
            session.Link.CloseAfterSending();
        }
        if (_pairingAttempt is { } attempt)
        {
            attempt.OnClose = null;
            attempt.Close();
        }
        EndPairing(countsAsFailure: false);
    }

    /// <summary>开始用连接码加入。正在配对时返回 null。</summary>
    private int? BeginVisit()
    {
        if (_pairing is not null || _pairingAttempt is not null || _visit is not null) return null;
        _visit = MakeLinkNumber();
        Show(new SyncPairingState.Connecting());
        return _visit;
    }

    private void EndVisit(SyncPairingFailure failure)
    {
        EndPairing(countsAsFailure: false);
        Fail(failure);
    }

    /// <summary>正等着局域网里的电脑，它却用连接码加入了：不用再等。</summary>
    private void FinishWaiting(SyncDeviceRecord guest)
    {
        if (_pairingUntil is null || _pairing is not null) return;
        EndPairing(countsAsFailure: false);
        Show(new SyncPairingState.Finished(guest.Name));
    }

    private void EndPairing(bool countsAsFailure)
    {
        if (countsAsFailure) _pairingFailures.Add(SyncClock.Now);
        (_pairing, _pairingUntil, _pairingAttempt, _visit) = (null, null, null, null);
        _transport.RefreshAdvertisement();
    }

    private void BeginJoining(IReadOnlyList<SyncEndpoint> endpoints)
    {
        if (Vault.State.Devices.Count > 0 || _pairing is not null || _pairingAttempt is not null || _visit is not null) return;
        if (endpoints.Count == 0)
        {
            Fail(SyncPairingFailure.CannotConnect);
            return;
        }
        Show(new SyncPairingState.Connecting());
        Join(endpoints);
    }

    /// <summary>同一台设备可能有几个地址，挨个试，直到连上。</summary>
    private void Join(IReadOnlyList<SyncEndpoint> endpoints)
    {
        var link = new SyncLink(MakeLinkNumber(), endpoints[0], SyncLinkMode.Pairing, Vault.Identity, Queue);
        _pairingAttempt = link;
        link.OnOpen = _ =>
        {
            _pairingAttempt = null;
            var session = BeginSession(link, isHost: false);
            Send(new SyncPairingMessage(SyncPairingStep.Offer, Vault.State.Name, SyncPlatform.Windows, SyncPairingCode.Commitment(session.Nonce)), session);
        };
        link.OnClose = (_, _) =>
        {
            if (_pairingAttempt != link) return;
            _pairingAttempt = null;
            if (endpoints.Count > 1) Join([.. endpoints.Skip(1)]); else Fail(SyncPairingFailure.CannotConnect);
        };
        link.Start(Configuration.Timing.Handshake);
    }

    private void HostPairing(SyncLink link)
    {
        if (!AcceptsPairing)
        {
            link.Close();
            return;
        }
        // 两台同时点了对方。只留一条，两边算出来的是同一条。
        if (IsReachingOut)
        {
            if (link.RemotePublicKey is not { } theirs || theirs.AsSpan().SequenceCompareTo(Vault.Identity.PublicKey) >= 0)
            {
                // 让它自己收起这一条。真是另一台来连，过一会儿再回绝。
                Queue.PostDelayed(3, () => link.Close());
                return;
            }
            foreach (var own in new[] { _pairingAttempt, _pairing?.Link })
            {
                if (own is null) continue;
                own.OnClose = null;
                own.Close();
            }
            (_pairingAttempt, _pairing) = (null, null);
        }
        BeginSession(link, isHost: true);
        _transport.RefreshAdvertisement();
    }

    private SyncPairingSession BeginSession(SyncLink link, bool isHost)
    {
        var session = new SyncPairingSession(link, isHost);
        _pairing = session;
        link.OnFrame = (_, frame) =>
        {
            if (_pairing != session) return;
            try
            {
                Receive(PairingMessage(frame) ?? throw new SyncException(SyncError.Malformed), session);
            }
            catch (SyncException error)
            {
                link.Close(error.Error);
            }
        };
        link.OnClose = (_, _) =>
        {
            if (_pairing != session) return;
            if (session.DidSendWelcome)
            {
                // 对方加入成功后会先断开；主人已经交出钥匙，就按成功处理。
                FinishHosting(session);
                return;
            }
            EndPairing(countsAsFailure: session.Digits is not null);
            Fail(SyncPairingFailure.ConnectionLost);
        };
        Queue.PostDelayed(VerificationTimeout, () =>
        {
            if (_pairing != session) return;
            EndPairing(countsAsFailure: true);
            link.Close(SyncError.TimedOut);
            Fail(SyncPairingFailure.Expired);
        });
        return session;
    }

    private static void Send(SyncPairingMessage message, SyncPairingSession session) => Send(message, session.Link);

    private static void Send(SyncPairingMessage message, SyncLink link) => link.SendPairing(SyncJson.Encode(message, SyncJson.Wire.SyncPairingMessage));

    /// <summary>不是配对的消息，或者读不懂时返回 null。</summary>
    private static SyncPairingMessage? PairingMessage(SyncFrame frame)
    {
        try
        {
            return frame is SyncFrame.Pairing(var data) ? SyncJson.Decode(data.Span, SyncJson.Wire.SyncPairingMessage) : null;
        }
        catch (SyncException)
        {
            return null;
        }
    }

    private void Receive(SyncPairingMessage message, SyncPairingSession session)
    {
        switch (message.Step)
        {
            case SyncPairingStep.Offer when session is { IsHost: true, Commitment: null } && message.Value is { Length: 32 }:
                session.Commitment = message.Value;
                Introduce(message, session);
                Send(new SyncPairingMessage(SyncPairingStep.Nonce, Vault.State.Name, SyncPlatform.Windows, session.Nonce), session);
                break;
            case SyncPairingStep.Nonce when session is { IsHost: false, Digits: null } && message.Value is { Length: 32 } theirs:
                Introduce(message, session);
                Send(new SyncPairingMessage(SyncPairingStep.Reveal, Value: session.Nonce), session);
                Verify(session, joiner: session.Nonce, host: theirs);
                break;
            case SyncPairingStep.Reveal when session is { IsHost: true, Digits: null, Commitment: { } commitment } && message.Value is { } theirs:
                // 公开的随机数必须和一开始承诺的一致，否则就是中间人在试探。
                if (!SyncPairingCode.Commitment(theirs).AsSpan().SequenceEqual(commitment)) throw new SyncException(SyncError.AuthenticationFailed);
                Verify(session, joiner: theirs, host: session.Nonce);
                break;
            case SyncPairingStep.Confirm when session is { IsHost: true, Digits: not null }:
                if (message.Device is not { IsValid: true } record || !record.PublicKey.AsSpan().SequenceEqual(session.Link.RemotePublicKey))
                {
                    throw new SyncException(SyncError.AuthenticationFailed);
                }
                session.PeerRecord = record;
                WelcomeIfReady(session);
                break;
            case SyncPairingStep.Welcome when session is { IsHost: false, IsConfirmed: true }:
                Join(session, message.Space);
                break;
            case SyncPairingStep.Done when session.DidSendWelcome:
                session.Link.Close();
                break;
            case SyncPairingStep.Cancel:
                EndPairing(countsAsFailure: session.Digits is not null);
                session.Link.Close();
                Fail(SyncPairingFailure.CancelledByPeer);
                break;
            default:
                throw new SyncException(SyncError.Malformed);
        }
    }

    private static void Introduce(SyncPairingMessage message, SyncPairingSession session)
    {
        var name = CleanName(message.Name ?? "");
        session.PeerName = name.Length == 0 ? UnknownDevice : name;
        session.PeerPlatform = message.Platform ?? SyncPlatform.Mac;
    }

    private void Verify(SyncPairingSession session, byte[] joiner, byte[] host)
    {
        session.Digits = SyncPairingCode.Digits(session.Link.Transcript!, joiner, host);
        Show(new SyncPairingState.Verifying(session.Digits, session.PeerName, session.PeerPlatform, IsConfirmed: false));
    }

    /// <summary>两边的用户都确认了，才交出空间密钥。</summary>
    private void WelcomeIfReady(SyncPairingSession session)
    {
        if (session is not { IsConfirmed: true, PeerRecord: not null, DidSendWelcome: false } || Vault.Space is not { } space) return;
        session.DidSendWelcome = true;
        Send(new SyncPairingMessage(SyncPairingStep.Welcome, Space: Handover(space)), session);
    }

    private void FinishHosting(SyncPairingSession session)
    {
        if (session.PeerRecord is { } record && record.Id != Vault.Identity.Id) Admit(record);
        EndPairing(countsAsFailure: false);
        Show(new SyncPairingState.Finished(session.PeerName));
    }

    private void Join(SyncPairingSession session, SyncRekey? space)
    {
        if (Accept(space, session.Link) is not { } accepted) throw new SyncException(SyncError.Malformed);
        Send(new SyncPairingMessage(SyncPairingStep.Done), session);
        session.Link.OnClose = null;
        session.Link.CloseAfterSending();
        if (session.Link.RemoteEndpoint is { } endpoint) Vault.State.Reachable[accepted.Host.Id] = endpoint;
        Move(accepted, relay: null);
    }

    // MARK: 交接

    /// <param name="Host">交出钥匙的那台。</param>
    private sealed record AcceptedSpace(SyncSpaceKey Key, SyncRekey Space, SyncDeviceRecord Host);

    private SyncRekey Handover(SyncSpaceKey key) => new(Vault.State.Epoch, key.Seed, [SelfRecord, .. Vault.State.Devices], Vault.State.Removed);

    /// <summary>对方交来的空间。交出它的那台必须在名单里。</summary>
    private static AcceptedSpace? Accept(SyncRekey? space, SyncLink link) =>
        space is { Epoch: >= 0 and <= SyncProtocol.MaximumEpoch } && SyncSpaceKey.FromSeed(space.Seed) is { } key && space.Devices.All(device => device.IsValid)
        && space.Devices.FirstOrDefault(device => device.PublicKey.AsSpan().SequenceEqual(link.RemotePublicKey)) is { } host
            ? new AcceptedSpace(key, space, host) : null;

    /// <summary>新电脑拿到了钥匙，记进名单。</summary>
    private void Admit(SyncDeviceRecord record)
    {
        if (Record(record.Id) is null)
        {
            Vault.State.Devices.Add(record);
            SaveSoon();
            BroadcastInfo();
        }
        EmitStatus();
    }

    private void Move(AcceptedSpace accepted, SyncRelaySettings? relay)
    {
        EndPairing(countsAsFailure: false);
        if (Vault.IsConfigured)
        {
            // 自己先建了一个，还没有别的电脑。正等着加入它的，拿的是旧恢复码。
            foreach (var approval in _approvals.Values.ToList()) approval.Link.Close();
            CloseInvite();
            ForgetCopies();
            Vault.AbandonSpace();
        }
        // 用那一组正在用的中继。它们没有时，把自己的带过去；它们只是试用、自己的是买来的，也带过去。
        var theirs = relay is { IsValid: true } ? relay : null;
        var own = Vault.Relay is { } used ? used with { ChangedAt = 1 } : null;
        var bringsOwn = theirs is null || (own is { OutranksTrials: true } && theirs.IsTrial);
        Vault.Relay = bringsOwn ? own : theirs;
        _heldTrial = bringsOwn ? theirs : null;
        Join(accepted.Key, accepted.Space.Epoch, accepted.Space.Devices, accepted.Space.Removed);
        Show(new SyncPairingState.Finished(accepted.Host.Name));
    }
}
