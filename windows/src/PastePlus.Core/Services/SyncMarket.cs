using PastePlus.Sync;
using static PastePlus.Core.Localization.AppLocalization;

namespace PastePlus.Core.Services;

/// <summary>
/// 界面上把中继服务器叫做「集市」：两台电脑不在同一个网络时，到那里碰面（mac SyncMarket.swift）。
///
/// 官方的那个叫「早早集市」，用户自己架的叫「自己的集市」。技术上的名字写在说明里，找得到也查得到。
/// </summary>
public static class SyncMarket
{
    private const string Repository = "https://github.com/k7airos/PastePlus";

    public const string EncryptionSource = Repository + "/tree/main/windows/src/PastePlus.Sync";
    public const string MarketSource = Repository + "/tree/main/relay";
    public const string Design = Repository + "/blob/main/docs/superpowers/specs/2026-12-23-cross-device-sync-design.md";
    public const string Hosting = Repository + "/blob/main/relay/README.md";

    /// <summary>官方集市的地址。定下来之前是空的，界面上只有「自己的集市」。</summary>
    public static string? OfficialAddress { get; internal set; }

    public static string OfficialName => L("早早集市", "Zaozao Market");

    public static string OwnName => L("自己的集市", "Your Own Market");

    public static bool IsOfficial(string address) => OfficialAddress is not null && address == OfficialAddress;

    public static string NameOf(SyncRelayStatus relay)
    {
        if (IsOfficial(relay.Address)) return OfficialName;
        // 名字由架它的人起，不能让它冒充官方的。
        var isPretending = relay.Name.Contains("早早集市", StringComparison.Ordinal) || relay.Name.Contains("zaozao", StringComparison.OrdinalIgnoreCase);
        return relay.Name.Length == 0 || isPretending ? OwnName : relay.Name;
    }

    /// <summary>换一个入场码才能解决。</summary>
    public static bool IsRefused(SyncRelayStatus relay) => relay.State is SyncRelayState.AccessDenied or SyncRelayState.TooManyDevices;

    /// <summary>集市现在怎么样。</summary>
    /// <param name="count">有几台设备正在这里碰面。</param>
    public static string Describe(SyncRelayStatus relay, bool isOn, bool hasNetwork, int count)
    {
        if (!isOn) return L("同步关着", "Sync is off");
        if (!hasNetwork) return L("这台电脑没有网络，连上后会自动回来", "This computer is offline. It comes back on its own");
        return relay.State switch
        {
            SyncRelayState.Online => relay.Exhaustion switch
            {
                SyncRelayExhaustion.Day => L("今天的份额用完了。文字照常，图片和文件等明天，或者在同一个网络里传", "Today's share is used up. Text still syncs. Images and files wait for tomorrow or a shared network"),
                SyncRelayExhaustion.Month => L("本月的份额用完了。文字照常，图片和文件等下个月，或者在同一个网络里传", "This month's share is used up. Text still syncs. Images and files wait for next month or a shared network"),
                SyncRelayExhaustion.Server => L("集市这个月的流量快用完了，暂时只传文字", "The market is almost out of traffic this month, so only text gets through for now"),
                _ when count == 0 => L("已经到了。直接连不上的设备会在这里碰面", "You're in. Devices meet here when they can't connect directly"),
                _ => L($"正在和 {count} 台设备碰面", count == 1 ? "Meeting 1 device here" : $"Meeting {count} devices here"),
            },
            SyncRelayState.Unreachable => L("暂时进不去，正在重试。同一个网络里的设备不受影响", "Can't get in right now. Retrying. Devices on the same network aren't affected"),
            SyncRelayState.AccessDenied => L("入场码不对，或者已经停用、到期", "The entry code is wrong, disabled or expired"),
            SyncRelayState.TooManyDevices => L("这个入场码同时在线的设备太多", "Too many devices are online with this entry code"),
            SyncRelayState.Incompatible => L("地址和服务器登记的不一致，或者两边版本不同", "The address doesn't match the server's, or the versions differ"),
            SyncRelayState.Busy => L("集市里人太多，稍后会自动再试", "The market is crowded. Trying again soon"),
            SyncRelayState.Closed => L("集市这个月的流量用完了，下个月自动恢复。同一个网络里照常同步", "The market is out of traffic until next month. Syncing on the same network still works"),
            _ => L("正在进入…", "Entering…"),
        };
    }

    /// <summary>传得慢的时候告诉用户慢在哪里、要不要管。</summary>
    public static string Explain(SyncSlowness slowness) => slowness switch
    {
        SyncSlowness.Here => L("这台电脑的网络较慢，会多花一点时间", "This computer's network is slow, so it takes longer"),
        SyncSlowness.There => L("对方的网络较慢，不影响你的其他设备", "The other computer's network is slow. Your other devices aren't affected"),
        _ => L("集市对每个人都限速，大文件要多等一会儿", "The market limits everyone's speed, so large files take longer"),
    };

    /// <summary>右上角的小卡片里地方小，只说慢在哪里。</summary>
    public static string Brief(SyncSlowness slowness) => slowness switch
    {
        SyncSlowness.Here => L("慢在这台电脑的网络", "Slowed by this computer's network"),
        SyncSlowness.There => L("慢在对方的网络", "Slowed by the other computer's network"),
        _ => L("集市限速中", "Limited by the market"),
    };

    /// <summary>服务器按 1024 进位设上限，照着显示才是整数。</summary>
    public static string Share(long used, long limit)
    {
        return $"{Format(Math.Min(used, limit))} / {Format(limit)}";

        static string Format(long bytes) => bytes switch
        {
            >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
            >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
            _ => $"{(bytes + 1023) >> 10} KB",
        };
    }
}
