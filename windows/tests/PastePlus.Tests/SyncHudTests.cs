using PastePlus.Core.Localization;
using PastePlus.Core.Services;
using PastePlus.Sync;

namespace PastePlus.Tests;

public sealed class SyncHudTests
{
    private readonly List<(TimeSpan Delay, Action Action)> _later = [];
    private readonly SyncHud _hud;
    private int _refreshes;
    /// <summary>多久没有人动过电脑。</summary>
    private double _idle;

    public SyncHudTests()
    {
        _hud = new SyncHud(() => _idle, (delay, action) => _later.Add((delay, action)));
        _hud.Changed += (_, _) => _refreshes++;
    }

    private void RunScheduled()
    {
        var due = _later.ToArray();
        _later.Clear();
        foreach (var (_, action) in due) action();
    }

    private static SyncTimestamp Id(long millis) => new(millis, 0, "a1b2c3d4e5f60718");

    private static SyncTransferStatus Transfer(long id, SyncTransferPhase phase, bool isRequested = false, SyncError? failure = null, long? speed = null) =>
        new(Id(id), new SyncClipOrigin("x", "书房的 Mac", "访达"), new SyncClipSummary(SyncClipKind.Files, 3_000_000, ["报告.pdf"], 1), 1_000_000, speed, phase, failure, isRequested);

    private static SyncIncomingClip Clip(long id, params string[] files) =>
        new(Id(id), "f", new SyncClipContent { Kind = files.Length > 0 ? SyncClipKind.Files : SyncClipKind.Text, Files = files }, new SyncClipOrigin("x", "书房的 Mac", null), false);

    [Fact]
    public void QuickTransfersStayInvisible()
    {
        _hud.Update(Transfer(1, SyncTransferPhase.Running));
        _hud.DidReceive(Clip(1), isOnClipboard: true);
        _hud.Update(Transfer(1, SyncTransferPhase.Finished));
        RunScheduled();
        Assert.True(_hud.IsEmpty);
        Assert.Equal(0, _refreshes);
    }

    [Fact]
    public void SlowTransfersAppearAndReportTheResult()
    {
        _hud.Update(Transfer(1, SyncTransferPhase.Running));
        _hud.Update(Transfer(1, SyncTransferPhase.Running));
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(_later).Delay);
        RunScheduled();
        Assert.Single(_hud.Transfers);

        _hud.DidReceive(Clip(1, @"C:\报告.pdf"), isOnClipboard: true);
        _hud.Update(Transfer(1, SyncTransferPhase.Finished));
        Assert.Empty(_hud.Transfers);
        var message = Assert.Single(_hud.Messages);
        Assert.Equal(SyncHudIcon.Done, message.Icon);
        Assert.Equal(new SyncHudAction.Reveal(@"C:\报告.pdf"), message.Action);

        SyncHudAction? requested = null;
        _hud.ActionRequested += action => requested = action;
        _hud.Perform(message);
        Assert.Equal(message.Action, requested);
        Assert.True(_hud.IsEmpty);
    }

    /// <summary>收起来只是不再占着屏幕，内容照样在收，收完了要说一声。</summary>
    [Fact]
    public void HiddenTransfersStillReportTheResult()
    {
        _hud.Update(Transfer(1, SyncTransferPhase.Running));
        RunScheduled();
        _hud.Hide(Id(1));
        _hud.Update(Transfer(1, SyncTransferPhase.Waiting));
        _hud.Update(Transfer(1, SyncTransferPhase.Running));
        RunScheduled();
        Assert.True(_hud.IsEmpty);

        _hud.DidReceive(Clip(1, @"C:\报告.pdf"), isOnClipboard: false);
        _hud.Update(Transfer(1, SyncTransferPhase.Finished));
        Assert.Equal(new SyncHudAction.Reveal(@"C:\报告.pdf"), Assert.Single(_hud.Messages).Action);
    }

    [Fact]
    public void ProgressIsExplained()
    {
        using (WithResolvedLanguage(ResolvedAppLanguage.ZhHans))
        {
            var known = Transfer(1, SyncTransferPhase.Running, speed: 20_000);
            Assert.Equal("报告.pdf\n1\u00A0MB / 3\u00A0MB · 20\u00A0KB/s\n约还需 2 分钟", SyncHud.Progress(known));
            Assert.Equal(1.0 / 3, SyncHud.Fraction(known), precision: 9);
            // 速度说不准时不猜；线路断了也不能还写着速度。
            Assert.Equal("报告.pdf\n1\u00A0MB / 3\u00A0MB", SyncHud.Progress(Transfer(1, SyncTransferPhase.Running)));
            Assert.Equal("报告.pdf\n1\u00A0MB / 3\u00A0MB\n对方上线后继续", SyncHud.Progress(Transfer(1, SyncTransferPhase.Waiting, speed: 20_000)));
            foreach (var (speed, outlook) in new (long?, string?)[]
            {
                (1_000_000, "还需不到 1 分钟"), (30_000, "约还需 1 分钟"), (1_000, "约还需 33 分钟"), (100, "约还需 6 小时"), (10, "还需一天以上"), (0, null), (null, null),
            }) Assert.Equal((speed, outlook), (speed, SyncHud.Outlook(Transfer(1, SyncTransferPhase.Running, speed: speed))));
            Assert.Equal("对方上线后继续", SyncHud.Outlook(Transfer(1, SyncTransferPhase.Waiting, speed: 20_000)));
        }
    }

    [Fact]
    public void RequestedTransfersAppearAtOnceAndFailuresAreExplained()
    {
        _hud.Update(Transfer(1, SyncTransferPhase.Waiting, isRequested: true));
        Assert.Single(_hud.Transfers);
        _hud.Update(Transfer(1, SyncTransferPhase.Failed, isRequested: true, SyncError.DiskFull));
        Assert.Empty(_hud.Transfers);
        Assert.Equal(SyncHudIcon.Warning, Assert.Single(_hud.Messages).Icon);

        // 用户自己取消的不用再提示。
        _hud.Update(Transfer(2, SyncTransferPhase.Running, isRequested: true));
        _hud.Update(Transfer(2, SyncTransferPhase.Cancelled, isRequested: true));
        Assert.Single(_hud.Messages);
    }

    [Fact]
    public void OffersCanBeAcceptedDismissedOrWithdrawn()
    {
        List<string> calls = [];
        _hud.Accepted += id => calls.Add($"accept {id.Millis}");
        _hud.Dismissed += id => calls.Add($"dismiss {id.Millis}");
        foreach (var id in new long[] { 1, 2, 3 })
        {
            _hud.Add(new SyncEvent.Offered(Id(id), new SyncClipOrigin("x", "书房的 Mac", null), new SyncClipSummary(SyncClipKind.Files, 1, ["a"], 1)));
        }
        _hud.Accept(Id(1));
        _hud.Dismiss(Id(2));
        _hud.RemoveOffer(Id(3));
        Assert.True(_hud.IsEmpty);
        Assert.Equal(["accept 1", "dismiss 2"], calls);
    }

    [Fact]
    public void MessagesDisappearAndDoNotPileUp()
    {
        _hud.Show("一", null, SyncHudIcon.Device);
        _hud.Show("二", "说明", SyncHudIcon.Device);
        Assert.Equal([5, 9], _later.Select(item => item.Delay.TotalSeconds));
        _hud.Show("三", null, SyncHudIcon.Device);
        _hud.Show("四", null, SyncHudIcon.Device);
        Assert.Equal(["二", "三", "四"], _hud.Messages.Select(message => message.Title));
        _hud.Show("三", null, SyncHudIcon.Device);
        Assert.Equal(["二", "四", "三"], _hud.Messages.Select(message => message.Title));
        RunScheduled();
        Assert.True(_hud.IsEmpty);
    }

    /// <summary>没有人在用这台电脑时，提示一直留到有人回来。</summary>
    [Fact]
    public void MessagesWaitForSomeoneToComeBack()
    {
        _hud.Show("收到了", null, SyncHudIcon.Done);
        _idle = 600;
        RunScheduled();
        RunScheduled();
        Assert.Single(_hud.Messages);
        _idle = 1;
        RunScheduled();
        Assert.True(_hud.IsEmpty);
        // 自己关掉的不会再安排下一次。
        _hud.Show("又收到了", null, SyncHudIcon.Done);
        _hud.Dismiss(_hud.Messages[0]);
        _idle = 600;
        RunScheduled();
        Assert.Empty(_later);
    }

    [Fact]
    public void LongNamesKeepTheExtension()
    {
        var name = new string('长', 40) + ".xlsx";
        var one = SyncHud.Label(new SyncClipSummary(SyncClipKind.Files, 1, [name], 1));
        Assert.EndsWith(".xlsx", one, StringComparison.Ordinal);
        Assert.Equal(35, one.Length);
        var several = new SyncClipSummary(SyncClipKind.Files, 1, [name, "b", "c"], 3);
        using (WithResolvedLanguage(ResolvedAppLanguage.ZhHans)) Assert.EndsWith("等 3 个", SyncHud.Label(several), StringComparison.Ordinal);
        using (WithResolvedLanguage(ResolvedAppLanguage.En)) Assert.EndsWith("and 2 more", SyncHud.Label(several), StringComparison.Ordinal);
    }

    [Fact]
    public void JoinRequestsAreAnnouncedOnceAndPutAwayWhenAnswered()
    {
        SyncJoinRequest[] asked = [new("a", "新电脑", SyncPlatform.Windows, "123456")];
        _hud.Update([], asked);
        Assert.IsType<SyncHudAction.OpenSettings>(Assert.Single(_hud.Messages).Action);

        var refreshes = _refreshes;
        _hud.Update(asked, asked);
        Assert.Equal(refreshes, _refreshes);

        _hud.Update(asked, []);
        Assert.True(_hud.IsEmpty);
    }

    /// <summary>补收的一条接一条地来，停下来以后合在一起说一次。</summary>
    [Fact]
    public void CatchingUpIsReportedOnce()
    {
        _hud.DidCatchUp("x", "书房的 Mac");
        _hud.DidCatchUp("x", "书房的 Mac");
        _hud.DidCatchUp("y", "公司的电脑");
        Assert.True(_hud.IsEmpty);
        RunScheduled();
        Assert.Equal(2, _hud.Messages.Count);
        Assert.Contains("2", _hud.Messages[0].Title);
        Assert.Contains("1", _hud.Messages[1].Title);

        // 下一次重新数。
        _hud.DidCatchUp("x", "书房的 Mac");
        RunScheduled();
        Assert.Contains("1", _hud.Messages[^1].Title);
    }

    /// <summary>离开了几天回来，只看到最新的那句。</summary>
    [Fact]
    public void NewerPlanReminderReplacesTheOlderOne()
    {
        _hud.Remind("还有 2 天到期", "照常同步");
        _hud.Remind("已到期", "照常同步");
        var message = Assert.Single(_hud.Messages);
        Assert.Equal("已到期", message.Title);
        Assert.IsType<SyncHudAction.OpenSettings>(message.Action);
    }

    [Theory]
    [InlineData(SyncError.RelayLimit)]
    [InlineData(SyncError.RelayQuota)]
    public void RelayLimitsAreExplained(SyncError error)
    {
        _hud.Update(Transfer(1, SyncTransferPhase.Failed, failure: error));
        Assert.Contains(AppLocalization.L("服务器", "the server's"), Assert.Single(_hud.Messages).Detail);
    }

    [Fact]
    public void SlowTransfersSayWhichSideIsSlow()
    {
        var transfer = Transfer(1, SyncTransferPhase.Running, speed: 500_000);
        Assert.DoesNotContain(SyncMarket.Brief(SyncSlowness.There), SyncHud.Progress(transfer));
        Assert.EndsWith(SyncMarket.Brief(SyncSlowness.There), SyncHud.Progress(transfer, SyncSlowness.There));
        // 小卡片最多四行。
        Assert.Equal(4, SyncHud.Progress(transfer, SyncSlowness.Limit).Split('\n').Length);
        Assert.Equal(3, Enum.GetValues<SyncSlowness>().Select(SyncMarket.Explain).Distinct().Count());
    }

    /// <summary>可能要等到明天，不一直占着屏幕：说一声就收起。恢复后重新显示，收完照样说一声。</summary>
    [Fact]
    public void PausedTransfersStepAsideAndComeBack()
    {
        using (WithResolvedLanguage(ResolvedAppLanguage.ZhHans))
        {
            var running = Transfer(1, SyncTransferPhase.Running, isRequested: true, speed: 20_000) with { ExceedsToday = true };
            _hud.Update(running);
            Assert.EndsWith("\n今天的流量不够，剩下的恢复后自动继续", SyncHud.Progress(running, SyncSlowness.Limit));
            Assert.Equal(4, SyncHud.Progress(running, SyncSlowness.Limit).Split('\n').Length);

            _hud.Update(running with { Phase = SyncTransferPhase.Paused });
            _hud.Update(running with { Phase = SyncTransferPhase.Paused });
            Assert.Empty(_hud.Transfers);
            var message = Assert.Single(_hud.Messages);
            Assert.Equal(("今天的流量用完了", SyncHudIcon.Clock), (message.Title, message.Icon));
            Assert.Equal("报告.pdf · 1\u00A0MB / 3\u00A0MB\n流量恢复后自动继续", message.Detail);

            _hud.Update(running);
            Assert.Single(_hud.Transfers);
            _hud.DidReceive(Clip(1, @"C:\报告.pdf"), isOnClipboard: false);
            _hud.Update(running with { Phase = SyncTransferPhase.Finished });
            Assert.Contains(_hud.Messages, item => item.Icon == SyncHudIcon.Done);

            var offer = new SyncEvent.Offered(Id(2), running.Origin, running.Summary, ExceedsToday: true);
            Assert.Equal("报告.pdf · 3\u00A0MB\n今天的流量不够，剩下的恢复后自动继续", SyncHud.Detail(offer));
        }
    }

    [Fact]
    public void PausedDeliveriesLeaveTheScreenAfterAWhile()
    {
        var record = new PastePlus.Core.Models.ClipboardRecord { Kind = PastePlus.Core.Models.ClipboardKind.File, Preview = "a", Text = "a", ContentHash = "a", CreatedAt = DateTimeOffset.UnixEpoch };
        var deliveries = new OutgoingDeliveries((_, _) => { });
        deliveries.Changed += _hud.Update;
        deliveries.Paused += _hud.DidPause;
        _hud.SteppedAside += deliveries.ShowOnCards;
        var delivery = new OutgoingDelivery([record], "mini", "Mac mini");
        deliveries.Add(delivery);
        _hud.Follow(delivery);
        SyncDeliveryStatus Status(SyncDeliveryPhase phase) => new(delivery.TokenOf(record.Id), "mini", 100, 40, Phase: phase, ExceedsToday: true);

        // 马上又恢复了，不收起。
        deliveries.Handle(Status(SyncDeliveryPhase.Paused));
        deliveries.Handle(Status(SyncDeliveryPhase.Running));
        RunScheduled();
        Assert.Single(_hud.Outgoing);

        deliveries.Handle(Status(SyncDeliveryPhase.Paused));
        deliveries.Handle(Status(SyncDeliveryPhase.Paused));
        Assert.Equal((OutgoingPhase.Paused, SyncHudIcon.Clock), (delivery.Phase, SyncHud.Icon(delivery)));
        Assert.Same(delivery, deliveries.Active(record.Id));
        Assert.Equal(TimeSpan.FromSeconds(9), Assert.Single(_later).Delay);
        RunScheduled();
        Assert.True(_hud.IsEmpty);
        Assert.True(delivery.ShowsOnCards);

        // 面板里拖过去的没有占着角落，也要说一声。
        deliveries.Handle(Status(SyncDeliveryPhase.Running));
        deliveries.Handle(Status(SyncDeliveryPhase.Paused));
        Assert.Equal(SyncHudIcon.Clock, Assert.Single(_hud.Messages).Icon);
    }
}
