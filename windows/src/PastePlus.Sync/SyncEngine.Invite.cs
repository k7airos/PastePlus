namespace PastePlus.Sync;

/// <summary>
/// 让不在同一个网络的新电脑加入。
///
/// 一台给出连接码，另一台输入，两台经过中继碰头，用连接码当钥匙握手，然后交接空间密钥和中继设置。
/// 给出连接码的那台不用有人守着：只有拿着连接码的才握得上手，而它只能用一次。
/// </summary>
public sealed partial class SyncEngine
{
    private static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(1);

    /// <summary>由连接码推导的临时钥匙，正等着新电脑来时才有。</summary>
    private SyncSpaceKey? _inviteKey;
    /// <summary>用了这个连接码的电脑。</summary>
    private string? _inviteGuest;
    /// <summary>正拿着连接码敲门的，按连接编号记。</summary>
    private readonly HashSet<int> _guests = [];

    // MARK: 给出连接码

    /// <summary>生成一个连接码，通过 <see cref="SyncStatus.Invite"/> 给出。要先登录了中继。原来的那个作废。</summary>
    public void CreateInvite() => Queue.Post(() =>
    {
        if (!Vault.IsConfigured || _relay.State != SyncRelayState.Online || Vault.Relay is not { } settings) return;
        Vault.Invite = new SyncOpenInvite(SyncInvite.Create(settings.Address), DateTimeOffset.UtcNow + InviteLifetime);
        SaveNow();
        RegisterInvite();
    });

    public void WithdrawInvite() => Queue.Post(CloseInvite);

    /// <summary>在中继上登记，拿着连接码的电脑才找得到这里。重启以后没过期的照样有效。</summary>
    private void RegisterInvite()
    {
        if (!_isRunning || Vault.Invite is not { } open) return;
        _ = Task.Run(() =>
        {
            var key = open.Invite.MakeKey();
            Queue.Post(() =>
            {
                if (!_isRunning || Vault.Invite != open) return;
                (_inviteKey, _inviteGuest, _relay.Invite) = (key, null, key.InviteId);
                EmitStatus();
            });
        });
    }

    private void CloseInvite()
    {
        (_inviteKey, _inviteGuest, _relay.Invite) = (null, null, null);
        if (Vault.Invite is null) return;
        Vault.Invite = null;
        SaveSoon();
        EmitStatus();
    }

    /// <summary>换了中继、过了期，连接码就没有用了。</summary>
    private void ReviewInvite()
    {
        if (Vault.Invite is { } open && (open.Until < DateTimeOffset.UtcNow || open.Invite.Relay != Vault.Relay?.Address)) CloseInvite();
    }

    /// <summary>拿着连接码的电脑来了。</summary>
    private void AdmitGuest(SyncRelayDial dial)
    {
        // 拿着连接码的人可以一直来敲门，同时只应付这么几个。
        if (!_isRunning || _inviteKey is not { } inviteKey || _guests.Count >= 3) return;
        var link = new SyncLink(MakeLinkNumber(), dial, inviteKey, isInitiator: false, Vault.Identity, Queue);
        _links[link.Number] = link;
        _guests.Add(link.Number);
        SyncDeviceRecord? guest = null;
        link.OnFrame = (_, frame) =>
        {
            switch (PairingMessage(frame))
            {
                case { Step: SyncPairingStep.Confirm } message when guest is null:
                    // 一个连接码只认第一台。它那句「加入好了」可能丢在路上，所以同一台还可以再来。
                    if (message.Device is not { IsValid: true } record || !record.PublicKey.AsSpan().SequenceEqual(link.RemotePublicKey) || record.Id == Vault.Identity.Id
                        || (_inviteGuest ?? record.Id) != record.Id || Vault.Space is not { } space)
                    {
                        link.Close(SyncError.AuthenticationFailed);
                        return;
                    }
                    (guest, _inviteGuest) = (record, record.Id);
                    // 拿着新钥匙连过来时不用再问。
                    _approved.Add(record.Id);
                    Send(new SyncPairingMessage(SyncPairingStep.Welcome, Space: Handover(space), Relay: Vault.Relay), link);
                    break;
                case { Step: SyncPairingStep.Done } when guest is { } joined:
                    link.Close();
                    CloseInvite();
                    Admit(joined);
                    FinishWaiting(joined);
                    Emit(new SyncEvent.Notice(SyncNoticeKind.DeviceJoined, joined.Name));
                    break;
                default:
                    link.Close(SyncError.Malformed);
                    break;
            }
        };
        link.OnClose = (_, reason) =>
        {
            _links.Remove(link.Number);
            _guests.Remove(link.Number);
            Log($"guest #{link.Number} left: {reason}");
        };
        Start(link);
    }

    /// <summary>交接只有一来一回，超过这么久就不等了。</summary>
    private void Start(SyncLink link)
    {
        var patience = Configuration.Timing.Handshake;
        link.Start(patience);
        Queue.PostDelayed(patience * 2, () => link.Close(SyncError.TimedOut));
    }

    // MARK: 用连接码加入

    /// <summary>
    /// 加入给出连接码的那台电脑所在的同步空间，经过通过 <see cref="SyncEvent.PairingChanged"/> 给出。
    /// 已经和别的电脑在同步的要先退出，免得两组混在一起。
    /// </summary>
    public void JoinWith(SyncInvite invite) => Queue.Post(() =>
    {
        if (Vault.State.Devices.Count > 0 || BeginVisit() is not { } visit) return;
        _ = Task.Run(() => MeetAsync(invite, visit));
    });

    private async Task MeetAsync(SyncInvite invite, int visit)
    {
        var key = invite.MakeKey();
        var address = SyncRelayAddress.Parse(invite.Relay)!;
        var (answer, problem) = await SyncRelayErrand.RunAsync(new SyncRelayMessage("meet", Id: key.InviteId), address).ConfigureAwait(false);
        Queue.Post(() =>
        {
            if (_visit != visit) return;
            if (answer?.Token is { } token)
            {
                IntroduceItself(cancellation => address.OpenAsync("/v1/session", token, cancellation), key);
                return;
            }
            Log($"could not meet: {problem}");
            EndVisit(problem == SyncRelayState.UnknownInvite ? SyncPairingFailure.UnknownInvite : SyncPairingFailure.CannotConnect);
        });
    }

    private void IntroduceItself(SyncRelayDial dial, SyncSpaceKey key)
    {
        var link = new SyncLink(MakeLinkNumber(), dial, key, isInitiator: true, Vault.Identity, Queue);
        _pairingAttempt = link;
        link.OnOpen = _ => Send(new SyncPairingMessage(SyncPairingStep.Confirm, Device: SelfRecord with { AddedAt = SyncClock.WallMillis }), link);
        link.OnFrame = (_, frame) =>
        {
            if (PairingMessage(frame) is not { Step: SyncPairingStep.Welcome } message || Accept(message.Space, link) is not { } space)
            {
                link.Close(SyncError.Malformed);
                return;
            }
            Send(new SyncPairingMessage(SyncPairingStep.Done), link);
            link.OnClose = null;
            link.CloseAfterSending();
            Move(space, message.Relay);
        };
        link.OnClose = (_, _) => EndVisit(SyncPairingFailure.ConnectionLost);
        Start(link);
    }
}
