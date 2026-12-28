using PastePlus.Core.Localization;
using PastePlus.Core.Services;
using PastePlus.Sync;
using static PastePlus.Core.Localization.AppLocalization;

namespace PastePlus.Tests;

public sealed class SyncMarketTests
{
    private static SyncRelayStatus Relay(SyncRelayState state, SyncRelayExhaustion? exhaustion = null, string name = "") =>
        new(state, "https://relay.example.com", name, new SyncRelayUsage(), exhaustion);

    [Fact]
    public void OwnMarketsCannotPretendToBeTheOfficialOne()
    {
        Assert.Equal("小明家", SyncMarket.NameOf(Relay(SyncRelayState.Online, name: "小明家")));
        Assert.Equal(SyncMarket.OwnName, SyncMarket.NameOf(Relay(SyncRelayState.Online)));
        Assert.Equal(SyncMarket.OwnName, SyncMarket.NameOf(Relay(SyncRelayState.Online, name: "早早集市 官方")));
        Assert.Equal(SyncMarket.OwnName, SyncMarket.NameOf(Relay(SyncRelayState.Online, name: "ZaoZao Market")));
        Assert.Equal(SyncMarket.OwnName, SyncMarket.NameOf(Relay(SyncRelayState.Online, name: "Z-Market")));
        Assert.False(SyncMarket.IsOfficial("https://relay.example.com"));
        Assert.False(SyncMarket.IsOfficial(""));
    }

    /// <summary>写法和引擎存下来的不一样的话，用着官方的也会显示成「自己的服务器」。</summary>
    [Fact]
    public void TheOfficialAddressIsWrittenTheWayTheEngineKeepsIt()
    {
        Assert.Equal(SyncMarket.OfficialAddress, SyncRelayAddress.Parse(SyncMarket.OfficialAddress!)?.Text);
        Assert.Equal(SyncMarket.OfficialName, SyncMarket.NameOf(new(SyncRelayState.Online, SyncMarket.OfficialAddress!, "内测集市", new SyncRelayUsage(), null)));
    }

    /// <summary>只在问服务器行不行时才会听到的回答，不会一直是这个状态。</summary>
    private static readonly SyncRelayState[] Answers = [SyncRelayState.TrialUnavailable, SyncRelayState.TrialsFull, SyncRelayState.UnknownInvite, SyncRelayState.AlreadyUsed];

    [Fact]
    public void EveryStateIsExplainedDifferently()
    {
        string[] texts =
        [
            .. Enum.GetValues<SyncRelayState>().Except([SyncRelayState.Off, SyncRelayState.Online, .. Answers]).Select(state => SyncMarket.Explain(state, isOfficial: true)),
            .. Enum.GetValues<SyncRelayExhaustion>().Select(exhaustion => SyncMarket.Explain(exhaustion)),
            SyncMarket.Explain(SyncRelayState.Closed, isOfficial: true, isTrial: true), SyncMarket.Explain(SyncRelayExhaustion.Server, isTrial: true),
        ];
        Assert.Equal(texts.Length, texts.Distinct().Count());
        Assert.DoesNotContain(texts, string.IsNullOrWhiteSpace);
    }

    /// <summary>刚填完就被拒绝，要说清楚是哪一种，也不能说「正在重试」：没有保存，不会自己再试。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryRefusalIsExplainedDifferently(bool isOfficial)
    {
        using var _ = WithResolvedLanguage(ResolvedAppLanguage.ZhHans);
        var refusals = Enum.GetValues<SyncRelayState>().Except([SyncRelayState.Off, SyncRelayState.Connecting, SyncRelayState.Online, SyncRelayState.UnknownInvite])
            .Select(state => SyncMarket.Refuse(state, isOfficial)).ToArray();
        Assert.Equal(refusals.Length, refusals.Distinct().Count());
        Assert.DoesNotContain(refusals, text => text.Contains("重试", StringComparison.Ordinal));
        Assert.Contains(isOfficial ? "卡号" : "邀请码", SyncMarket.Refuse(SyncRelayState.AccessDenied, isOfficial));
    }

    /// <summary>两张并成一张以后分不开，所以只有在用买来的卡时才问；位置满了的，先当作要另买一张。</summary>
    [Fact]
    public void AsksWhetherToRenewOnlyWhenAPassIsInUse()
    {
        using var _ = WithResolvedLanguage(ResolvedAppLanguage.ZhHans);
        static SyncRelayStatus With(SyncRelayState state, SyncRelayPlan? plan) => Relay(state) with { Plan = plan };
        var (paid, trial) = (new SyncRelayPlan(DateTimeOffset.UtcNow.AddDays(9).ToUnixTimeSeconds()), new SyncRelayPlan(DateTimeOffset.UtcNow.AddDays(9).ToUnixTimeSeconds(), IsTrial: true));
        Assert.True(SyncMarket.SuggestsRenewal(With(SyncRelayState.Online, paid)));
        Assert.True(SyncMarket.SuggestsRenewal(With(SyncRelayState.Expired, paid)));
        Assert.False(SyncMarket.SuggestsRenewal(With(SyncRelayState.TooManyDevices, paid)));
        Assert.Null(SyncMarket.SuggestsRenewal(With(SyncRelayState.AccessDenied, paid)));
        Assert.Null(SyncMarket.SuggestsRenewal(With(SyncRelayState.Online, trial)));
        Assert.Null(SyncMarket.SuggestsRenewal(With(SyncRelayState.Online, null)));
        string[] promises = [SyncMarket.Promise(true, paid), SyncMarket.Promise(false, paid), SyncMarket.Promise(null, trial), SyncMarket.Promise(null, null)];
        Assert.Equal(4, promises.Distinct().Count());
        // 免费试用的那一份用完了，自己买一张就能恢复；整台服务器用完了就只能等。
        Assert.True(SyncMarket.NeedsPass(With(SyncRelayState.Closed, trial)));
        Assert.False(SyncMarket.NeedsPass(With(SyncRelayState.Closed, paid)));
        Assert.Contains("免费试用", SyncMarket.Trouble(With(SyncRelayState.Closed, trial)), StringComparison.Ordinal);
        Assert.Null(SyncMarket.Trouble(With(SyncRelayState.Online, paid)));
    }

    [Theory]
    [InlineData(14 * 24, true, "试用还剩 14 天", "14 days left in trial")]
    [InlineData(5, true, "试用还剩不到 1 天", "Less than a day left in trial")]
    [InlineData(-1, true, "试用已结束", "Trial ended")]
    [InlineData(3 * 24, false, "还有 3 天到期", "3 days left")]
    [InlineData(5, false, "还有不到 1 天到期", "Less than a day left")]
    [InlineData(-1, false, "已到期", "Expired")]
    public void RemainingTimeIsPlain(int hours, bool isTrial, string chinese, string english)
    {
        var plan = new SyncRelayPlan(DateTimeOffset.UtcNow.AddHours(hours).ToUnixTimeSeconds(), isTrial);
        using (WithResolvedLanguage(ResolvedAppLanguage.ZhHans)) Assert.Equal(chinese, SyncMarket.Describe(plan));
        using (WithResolvedLanguage(ResolvedAppLanguage.En)) Assert.Equal(english, SyncMarket.Describe(plan));
    }

    [Fact]
    public void LongPlansNameTheDay()
    {
        var plan = new SyncRelayPlan(new DateTimeOffset(new DateTime(2099, 3, 5, 12, 0, 0, DateTimeKind.Local)).ToUnixTimeSeconds());
        using (WithResolvedLanguage(ResolvedAppLanguage.ZhHans)) Assert.Equal("用到 2099 年 3 月 5 日", SyncMarket.Describe(plan));
        using (WithResolvedLanguage(ResolvedAppLanguage.En)) Assert.Equal("Good until Mar 5, 2099", SyncMarket.Describe(plan));
    }

    /// <summary>刚从订单里复制的上网卡卡号，打开输入框就已经填好。别的文字不能填进去。</summary>
    [Theory]
    [InlineData(" k7m2p-9qxrt-4hd8w-abcde\r\n", "K7M2P-9QXRT-4HD8W-ABCDE")]
    [InlineData("K7M2P-9QXRT", null)]
    [InlineData("卡号 K7M2P-9QXRT-4HD8W-ABCDE", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void CopiedPassesAreRecognised(string? copied, string? code) => Assert.Equal(code, SyncMarket.CodeIn(copied));

    /// <summary>抄错的连接码要说是连接码不对，而不是地址不对。电脑的名字和地址不算。</summary>
    [Theory]
    [InlineData("K7M2P-9QXR", true)]
    [InlineData("K7M2P-9QXRT@relay", true)]
    [InlineData("kairos-mac", false)]
    [InlineData("100.64.0.3", false)]
    [InlineData("[fd7a::1]:47631", false)]
    public void MistypedConnectionCodesAreNotAddresses(string text, bool looksLikeInvite) => Assert.Equal(looksLikeInvite, SyncMarket.LooksLikeInvite(text));

    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(1, "1 KB")]
    [InlineData(200L << 20, "200 MB")]
    [InlineData(12_900_000, "12.3 MB")]
    [InlineData(1536L << 20, "1.5 GB")]
    public void BytesAreRoundNumbers(long bytes, string text) => Assert.Equal(text, SyncMarket.Bytes(bytes));

    /// <summary>期限还剩几成：试用按 14 天算，买来的到最后 30 天才变短。</summary>
    [Theory]
    [InlineData(14, true, 1)]
    [InlineData(7, true, 0.5)]
    [InlineData(-1, true, 0)]
    [InlineData(365, false, 1)]
    [InlineData(15, false, 0.5)]
    public void TimeLeftShrinks(int days, bool isTrial, double left)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
        Assert.Equal(left, SyncMarket.TimeLeft(new SyncRelayPlan(now.AddDays(days).ToUnixTimeSeconds(), isTrial), now), 3);
    }

    [Fact]
    public void GaugesShowWhatIsLeft()
    {
        using var _ = WithResolvedLanguage(ResolvedAppLanguage.ZhHans);
        var usage = new SyncRelayUsage(Day: 150L << 20, DayLimit: 200L << 20, Month: 4L << 30, MonthLimit: 3L << 30);
        var gauges = SyncMarket.Gauges(new(SyncRelayState.Online, SyncMarket.OfficialAddress!, "", usage, null));
        Assert.Equal(["50 MB", "0 KB", "一直有效"], gauges.Select(gauge => gauge.Text));
        Assert.Equal([0.25, 0, 1], gauges.Select(gauge => gauge.Left));
        Assert.Equal([false, true, false], gauges.Select(gauge => gauge.IsLow));
        // 自己的服务器没有设上限，就不列。
        Assert.Empty(SyncMarket.Gauges(new(SyncRelayState.Online, "https://relay.example.com", "", new SyncRelayUsage(), null)));
    }

    /// <summary>一张卡分给朋友：分得清几台是自己的。断线以后听到的数目不算数，进不来时知道是满了。</summary>
    [Theory]
    [InlineData(SyncRelayState.Online, 2, 3, 1, false, "3 / 4 台在用")]
    [InlineData(SyncRelayState.Online, 1, 4, 3, true, "4 / 4 台在用")]
    [InlineData(SyncRelayState.Connecting, 0, 3, 0, false, "0 / 4 台在用")]
    [InlineData(SyncRelayState.TooManyDevices, 0, 4, 4, true, "4 / 4 台在用")]
    public void SeatsTellOwnComputersFromOthers(SyncRelayState state, int mine, int online, int others, bool isFull, string text)
    {
        using var _ = WithResolvedLanguage(ResolvedAppLanguage.ZhHans);
        var relay = new SyncRelayStatus(state, SyncMarket.OfficialAddress!, Usage: new(Devices: online, DeviceLimit: 4), OnlineDevices: [.. Enumerable.Range(0, mine).Select(id => $"{id}")]);
        var seats = SyncMarket.Seats(relay)!;
        Assert.Equal((mine, others, isFull, text), (seats.Mine.Count, seats.Others, seats.IsFull, seats.Text));
        // 旧的服务器不说上限。
        Assert.Null(SyncMarket.Seats(relay with { Usage = new() }));
        // 内容一样就是没有变，不用重画。
        Assert.Equal(relay, relay with { OnlineDevices = [.. relay.OnlineDevices!] });
    }
}
