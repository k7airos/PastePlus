namespace PastePlus.Sync;

/// <summary>想加入同步、正等着用户同意的设备。</summary>
/// <param name="Digits">两边屏幕上显示同样的 6 位数字，对得上才是同一台。</param>
public sealed record SyncJoinRequest(string Id, string Name, SyncPlatform Platform, string Digits);

/// <summary>本机正等着其他设备同意。</summary>
/// <param name="Name">要去哪台设备上点同意。</param>
public sealed record SyncJoinWait(string Name, string Digits);

internal sealed record SyncApproval(SyncLink Link, SyncHello Hello, SyncJoinRequest Request);

/// <summary>
/// 经过中继连接。
///
/// 中继只负责把两台设备的连接接在一起，之后仍是两台设备自己握手、加密，和直连是同一套做法。
/// 所以中继看不到内容，也冒充不了任何一台设备；有直连时始终优先直连。
/// </summary>
public sealed partial class SyncEngine
{
    private readonly SyncRelayClient _relay;
    /// <summary>别的设备带来的试用。本机用的是买来的上网卡，正等服务器说它还能不能用。</summary>
    private SyncRelaySettings? _heldTrial;
    private readonly Dictionary<string, double> _lastRelayedDial = [];
    /// <summary>想加入、正等着用户同意的设备。</summary>
    private readonly Dictionary<string, SyncApproval> _approvals = [];
    /// <summary>用户同意过、对方的名单还没到的。</summary>
    private readonly HashSet<string> _approved = [];
    private double _declinedUntil = double.NegativeInfinity;
    /// <summary>本机正等着别的设备同意，按连接编号记。</summary>
    private readonly SortedDictionary<int, SyncJoinWait> _joinWaits = [];

    // MARK: 设置

    /// <summary>换上一个中继之前先问过它：填错一个字就存下来的话，所有电脑会一起断开。</summary>
    /// <param name="isRenewal">给现在用的这张上网卡续费，天数接在后面，一起用它的人也接着用。不是的话，原来那张不受影响。</param>
    /// <returns>不能用的原因。能用时是 null，已经换好，其他设备会自动跟上。</returns>
    public Task<SyncRelayState?> UseRelayAsync(string address, string code, bool isRenewal = false) =>
        SignAsync(new SyncRelayMessage("redeem", Access: code, Renews: isRenewal ? true : null), address);

    /// <summary>开始免费试用。准入码由中继发，用户不用填。</summary>
    public Task<SyncRelayState?> StartTrialAsync(string address) => SignAsync(new SyncRelayMessage("trial"), address);

    private async Task<SyncRelayState?> SignAsync(SyncRelayMessage question, string address)
    {
        if (SyncRelayAddress.Parse(address) is not { } server) return SyncRelayState.Unreachable;
        var old = await Queue.InvokeAsync(() => Vault.Relay).ConfigureAwait(false);
        if (old is not null && SyncRelayAddress.Parse(old.Address) == server) question = question with { Previous = old.Code };
        var (answer, problem) = await SyncRelayErrand.RunAsync(question, server).ConfigureAwait(false);
        if (answer is null) Log($"relay turned down {question.Type}: {problem}");
        else await Queue.InvokeAsync(() => Use(new SyncRelaySettings(address, answer.Access ?? question.Access ?? "", SyncClock.WallMillis)
        {
            IsTrial = question.Type == "trial" || answer.Plan is { IsTrial: true },
        })).ConfigureAwait(false);
        return problem;
    }

    private bool Use(SyncRelaySettings settings)
    {
        if (!Vault.IsConfigured) return false;
        Adopt(settings);
        BroadcastInfo();
        return true;
    }

    /// <summary>快到期和到期各提醒一次。每台电脑各提醒各的：不知道用户在哪一台前面。</summary>
    private void RemindOfPlan()
    {
        if (_relay.Plan is not { } plan) return;
        if (plan.IsTrial && Vault.State.HasTried != true)
        {
            Vault.State.HasTried = true;
            SaveSoon();
            EmitStatus();
        }
        var reminder = new SyncPlanReminder(plan.Until, plan.IsOver);
        if (plan.End - DateTimeOffset.UtcNow >= TimeSpan.FromDays(3) || Vault.State.RemindedPlan == reminder) return;
        Vault.State.RemindedPlan = reminder;
        SaveSoon();
        Emit(new SyncEvent.Notice(SyncNoticeKind.RelayPlan, Plan: plan));
    }

    /// <summary>换一个中继，不先问它；或者填空地址停用，这时准入码可以留着，以后好重新开启。其他设备会自动跟上。</summary>
    public void SetRelay(string address, string code) => Queue.Post(() => Use(new SyncRelaySettings(address, code, SyncClock.WallMillis)));

    public Task<SyncRelaySettings?> RelaySettingsAsync() => Queue.InvokeAsync(() => Vault.Relay);

    /// <summary>
    /// 别的设备那里有一份更新的设置：跟上，再告诉其他设备。
    ///
    /// 只有一种不跟：它是试用，本机用的是买来的上网卡。两台各自开通过再凑到一起时，留下付过钱的那个。
    /// </summary>
    private void Follow(SyncRelaySettings theirs, string? id)
    {
        if (!theirs.IsValid || theirs.ChangedAt <= (Vault.Relay?.ChangedAt ?? 0)) return;
        // 本机的已经不能用了，例如退了款，就照常跟上。
        if (Vault.Relay is { OutranksTrials: true } own && theirs is { IsTrial: true, Address.Length: > 0 }
            && _relay.State is not (SyncRelayState.Expired or SyncRelayState.AccessDenied))
        {
            // 还不知道本机的能不能用，等服务器回话。
            if (_relay.State != SyncRelayState.Online)
            {
                _heldTrial = theirs;
                return;
            }
            // 当成刚改过的，所有设备就都会跟上它。
            Adopt(own with { ChangedAt = theirs.ChangedAt + 1 });
            BroadcastInfo();
            return;
        }
        Adopt(theirs);
        BroadcastInfo(except: id);
    }

    /// <summary>服务器回话了：记下现在用的是不是试用，再处理刚才没有决定的。</summary>
    private void ReviewRelaySettings()
    {
        var isTrial = _relay.Plan is { IsTrial: true };
        if (_relay.State == SyncRelayState.Online && Vault.Relay is { } settings && settings.IsTrial != isTrial)
        {
            Vault.Relay = settings with { IsTrial = isTrial };
            SaveSoon();
        }
        if (_heldTrial is { } trial)
        {
            _heldTrial = null;
            Follow(trial, null);
        }
        // 退款或到期。换码之前接通的连接记在原来的码上，服务器不会替我们断开。
        if (_relay.State is not (SyncRelayState.Expired or SyncRelayState.AccessDenied)) return;
        foreach (var link in _links.Values.Where(link => link.IsRelayed).ToList()) link.Close();
    }

    private void Adopt(SyncRelaySettings settings)
    {
        if (!settings.IsValid) return;
        _heldTrial = null;
        Vault.Relay = settings;
        SaveNow();
        UpdateRelay();
        ReviewInvite();
        EmitStatus();
    }

    /// <summary>钥匙、身份、设置和开关，任何一样变了都要重新登录。没有变化时什么也不做。</summary>
    private void UpdateRelay() => _relay.Update(_isRunning && Vault is { IsConfigured: true, Relay: { Address.Length: > 0 } settings }
        ? new SyncRelayClient.Setup(settings.Address, settings.Code, Vault.UsableKeys, Vault.Identity.Id) : null);

    private void ListenToRelay()
    {
        _relay.Log = Log;
        _relay.OnChange = () =>
        {
            ReviewRelaySettings();
            RemindOfPlan();
            EmitStatus();
        };
        _relay.OnGuest = AdmitGuest;
        _relay.OnPresent = DidAppear;
        _relay.OnCall = Accept;
        _relay.OnPace = (key, tag, slowness) =>
        {
            if (Vault.State.Devices.Find(device => key.RelayTag(device.Id) == tag) is { } device) SetSlowness(slowness, Peer(device.Id));
        };
    }

    /// <summary>中继隔几秒说一次谁慢。好一阵没有再说，就是已经传完，或者那条连接不在了。</summary>
    private void SetSlowness(SyncSlowness? slowness, SyncPeer peer)
    {
        peer.Slowness = slowness;
        peer.SlownessTimer?.Cancel();
        peer.SlownessTimer = slowness is null ? null : Queue.PostDelayed(8, () => SetSlowness(null, peer));
        EmitStatus();
    }

    private SyncRelayStatus RelayStatus => new(
        _relay.State, Vault.Relay?.Address ?? "", _relay.Name, _relay.Usage, _relay.State == SyncRelayState.Online ? _relay.Exhaustion : null,
        _relay.Plan, Vault.State.HasTried == true, Vault.Relay is { Address: "", Code.Length: > 0 },
        _relay.State == SyncRelayState.Online ? [Vault.Identity.Id, .. Vault.State.Devices.Select(device => device.Id).Where(id => _relay.KeyFor(id) is not null)] : []);

    // MARK: 接通

    private void DidAppear(SyncSpaceKey key, string tag)
    {
        if (!_isRunning) return;
        if (Vault.State.Devices.Find(device => key.RelayTag(device.Id) == tag) is not { } device)
        {
            // 刚用恢复码加入、谁也不认识时，由本机去找别人。已经在同步里的等对方来，免得两边互相拨。
            if (key.Equals(Vault.Space) && Vault.State.Epoch == 0) DialUnknown(tag, key);
            return;
        }
        var peer = Peer(device.Id);
        peer.SaidGoodbye = false;
        // 服务器那边刚断过一次的话，正等着开的传输连接也作废了，马上再开。
        if (peer.Main is { IsRelayed: true }) ResumeTransfers(device.Id);
        if (peer.Main is { IsAwaitingPong: false }) return;
        // 正在拨的都是直连地址，不等它们一个个超时。
        peer.Attempt?.Cancel();
        peer.Attempt = null;
        ScheduleDial(device.Id, IsLower(Vault.Identity.Id, device.Id) ? 0 : 0.6, evenIfConnected: true);
    }

    /// <summary>刚用恢复码加入，还没有被哪台设备认下：隔一会儿再问一遍在线的设备。</summary>
    private void DialUnknownThroughRelay()
    {
        if (Vault.State.Epoch != 0 || Vault.Space is not { } space) return;
        foreach (var tag in _relay.Others(space)) DialUnknown(tag, space);
    }

    private void DialUnknown(string tag, SyncSpaceKey key)
    {
        var now = SyncClock.Now;
        if (_lastRelayedDial.TryGetValue(tag, out var last) && now - last <= 15) return;
        if (_links.Values.Any(link => link is { IsRelayed: true, IsClosed: false } && link.RelayTag == tag)) return;
        _lastRelayedDial[tag] = now;
        _relay.Call(tag, key, SyncLinkPurpose.Main, (dial, _) =>
        {
            if (dial is not null) StartRelayed(Relayed(dial, key, SyncLinkPurpose.Main, tag, isInitiator: true));
        });
    }

    private SyncLink Relayed(SyncRelayDial dial, SyncSpaceKey key, SyncLinkPurpose purpose, string tag, bool isInitiator) =>
        new(MakeLinkNumber(), dial, key, isInitiator, Vault.Identity, Queue) { Purpose = purpose, RelayTag = tag };

    private void StartRelayed(SyncLink link)
    {
        _links[link.Number] = link;
        link.OnOpen = Begin;
        link.OnClose = (_, reason) =>
        {
            _links.Remove(link.Number);
            Log($"relayed #{link.Number} did not open: {reason}");
        };
        link.Start(Configuration.Timing.Handshake);
    }

    /// <summary>作为一次拨号里的一条路线。</summary>
    private void Call(string device, SyncSpaceKey key, SyncLinkPurpose purpose, Action<SyncLink?, SyncRelayRefusal?> reply)
    {
        var tag = key.RelayTag(device);
        _relay.Call(tag, key, purpose, (dial, refusal) =>
        {
            if (dial is not null)
            {
                if (purpose == SyncLinkPurpose.Bulk) _relay.DidOpenBulk();
                reply(Relayed(dial, key, purpose, tag, isInitiator: true), null);
                return;
            }
            Log($"relay refused {purpose} to {device}: {refusal}");
            reply(null, refusal);
        });
    }

    private void Accept(SyncRelayClient.Caller caller, SyncRelayDial dial)
    {
        var waiting = _links.Values.Count(link => !link.IsInitiator && !link.IsRegistered && link.Purpose == SyncLinkPurpose.Main);
        if (_isRunning && waiting < 16) StartRelayed(Relayed(dial, caller.Key, caller.Purpose, caller.Tag, isInitiator: false));
    }

    /// <summary>专门传大内容的连接。用完额度时，正等着它的内容不用再等了。</summary>
    private void OpenRelayedBulk(string id)
    {
        if (_peers.GetValueOrDefault(id) is not { IsCallingBulk: false } peer || peer.Bulk.Exists(link => !link.IsClosed) || _relay.KeyFor(id) is not { } key) return;
        peer.IsCallingBulk = true;
        Call(id, key, SyncLinkPurpose.Bulk, (link, refusal) =>
        {
            peer.IsCallingBulk = false;
            if (link is null)
            {
                if (refusal is SyncRelayRefusal.Quota or SyncRelayRefusal.Month or SyncRelayRefusal.Closed) FailRelayedTransfers(id, SyncError.RelayQuota);
                return;
            }
            if (peer.Main is null) link.Close(); else StartRelayed(link);
        });
    }

    /// <summary>只能经过中继连上这台设备时，中继允许多大。</summary>
    private SyncRelayLimits? RelayLimits(string id) => _peers.GetValueOrDefault(id)?.Main is { IsRelayed: true } ? _relay.Limits : null;

    private void FailRelayedTransfers(string id, SyncError error)
    {
        foreach (var transfer in _transfers.Values.Where(item => item.PeerId == id && item is { Link: null, Jobs.Count: > 0, IsSmall: false }).ToList()) End(transfer, SyncTransferPhase.Failed, error);
    }

    // MARK: 新设备要先问过用户

    /// <summary>
    /// 恢复码走漏时，有了中继，任何地方的人都连得过来。所以没见过的设备经过中继加入时，要有人在已有的设备上点同意。
    ///
    /// 局域网和组网工具里的不用：能连到这里，已经说明在用户自己的网络里。
    /// </summary>
    private void AskToJoin(SyncHello hello, SyncLink link)
    {
        if (_declinedUntil > SyncClock.Now)
        {
            Reject(link, SyncRejection.Declined);
            return;
        }
        if (_approvals.TryGetValue(hello.Device, out var old)) old.Link.Close();
        if (_approvals.Count >= 3 || link.Transcript is not { } transcript)
        {
            link.Close();
            return;
        }
        link.IsWaitingForApproval = true;
        var name = CleanName(hello.Name ?? "");
        _approvals[hello.Device] = new SyncApproval(link, hello, new SyncJoinRequest(
            hello.Device, name.Length > 0 ? name : UnknownDevice, hello.Platform ?? SyncPlatform.Windows, SyncRelayIdentity.ApprovalDigits(transcript)));
        Log($"asking the user about {hello.Device}");
        Send(new SyncWait(Vault.State.Name), link);
        EmitStatus();
        Queue.PostDelayed(Configuration.Timing.PairingWindow, () =>
        {
            if (link.IsWaitingForApproval) link.Close(SyncError.TimedOut);
        });
    }

    private void Receive(SyncWait wait, SyncLink link)
    {
        if (Vault.State.Epoch != 0 || !link.IsInitiator || link.Transcript is not { } transcript) return;
        link.IsWaitingForApproval = true;
        _joinWaits[link.Number] = new SyncJoinWait(CleanName(wait.Name), SyncRelayIdentity.ApprovalDigits(transcript));
        EmitStatus();
    }

    /// <summary>用户在这台设备上同意或拒绝了一台新设备。</summary>
    public void AnswerJoinRequest(string id, bool approves) => Queue.Post(() =>
    {
        if (!_approvals.TryGetValue(id, out var approval)) return;
        if (approves)
        {
            Approve(id);
            return;
        }
        _approvals.Remove(id);
        // 拿着恢复码的人可以换个身份马上再来，所以拒绝之后安静一会儿。
        _declinedUntil = SyncClock.Now + 60;
        Reject(approval.Link, SyncRejection.Declined);
        EmitStatus();
    });

    private void Approve(string id)
    {
        if (!_approvals.Remove(id, out var approval)) return;
        approval.Link.IsWaitingForApproval = false;
        _approved.Add(id);
        Log($"approved {id}");
        Welcome(approval.Hello, approval.Link);
        EmitStatus();
    }

    private void ForgetApproval(SyncLink link)
    {
        _joinWaits.Remove(link.Number);
        foreach (var id in _approvals.Where(item => item.Value.Link == link).Select(item => item.Key).ToList()) _approvals.Remove(id);
    }
}
