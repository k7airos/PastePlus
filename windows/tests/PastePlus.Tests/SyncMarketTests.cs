using PastePlus.Core.Services;
using PastePlus.Sync;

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
        Assert.False(SyncMarket.IsOfficial("https://relay.example.com"));
        Assert.False(SyncMarket.IsOfficial(""));
    }

    [Fact]
    public void EveryStateIsExplainedDifferently()
    {
        string[] texts =
        [
            .. Enum.GetValues<SyncRelayState>().Where(state => state != SyncRelayState.Off).Select(state => SyncMarket.Describe(Relay(state), true, true, 0)),
            .. Enum.GetValues<SyncRelayExhaustion>().Select(exhaustion => SyncMarket.Describe(Relay(SyncRelayState.Online, exhaustion), true, true, 1)),
            SyncMarket.Describe(Relay(SyncRelayState.Online), true, true, 2),
            SyncMarket.Describe(Relay(SyncRelayState.Online), true, false, 0),
            SyncMarket.Describe(Relay(SyncRelayState.Online), false, true, 0),
        ];
        Assert.Equal(texts.Length, texts.Distinct().Count());
        Assert.DoesNotContain(texts, string.IsNullOrWhiteSpace);
    }

    [Theory]
    [InlineData(0, 200L << 20, "0 KB / 200 MB")]
    [InlineData(1, 3L << 30, "1 KB / 3 GB")]
    [InlineData(300L << 20, 200L << 20, "200 MB / 200 MB")]
    [InlineData(12_900_000, 1536L << 20, "12.3 MB / 1.5 GB")]
    public void SharesAreRoundNumbers(long used, long limit, string text) => Assert.Equal(text, SyncMarket.Share(used, limit));
}
