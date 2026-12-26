using PastePlus.Sync;
using static PastePlus.Core.Localization.AppLocalization;

namespace PastePlus.Core.Services;

/// <summary>
/// 中继服务器在界面上怎么说（mac SyncMarket.swift）。官方的叫「早早集市」，用户自己架的叫「自己的服务器」。
///
/// 除了品牌名，都用大白话，不打比方。代码里的 market 就是中继服务器。
/// </summary>
public static class SyncMarket
{
    private const string Repository = "https://github.com/k7airos/PastePlus";

    public const string EncryptionSource = Repository + "/tree/main/windows/src/PastePlus.Sync";
    public const string MarketSource = Repository + "/tree/main/relay";
    public const string Design = Repository + "/blob/main/docs/superpowers/specs/2026-12-23-cross-device-sync-design.md";
    public const string Hosting = Repository + "/blob/main/relay/README.md";

    /// <summary>官方集市的地址。定下来之前是空的，界面上只有「自己的服务器」。</summary>
    public static string? OfficialAddress { get; internal set; }

    public static string OfficialName => L("早早集市", "Zaozao Market");

    public static string OwnName => L("自己的服务器", "Your Own Server");

    /// <summary>现在能选的服务器。</summary>
    public static string Choices => OfficialAddress is null ? OwnName : L("早早集市或自己的服务器", "Zaozao Market or Your Own Server");

    public static bool IsOfficial(string address) => OfficialAddress is not null && address == OfficialAddress;

    public static string NameOf(SyncRelayStatus relay)
    {
        if (IsOfficial(relay.Address)) return OfficialName;
        // 名字由架它的人起，不能让它冒充官方的。
        var isPretending = relay.Name.Contains("早早集市", StringComparison.Ordinal) || relay.Name.Contains("zaozao", StringComparison.OrdinalIgnoreCase);
        return relay.Name.Length == 0 || isPretending ? OwnName : relay.Name;
    }

    /// <summary>换一个邀请码才能解决。</summary>
    public static bool IsRefused(SyncRelayStatus relay) => relay.State is SyncRelayState.AccessDenied or SyncRelayState.TooManyDevices;

    /// <summary>集市现在怎么样。</summary>
    /// <param name="count">有几台设备正经过它连接。</param>
    public static string Describe(SyncRelayStatus relay, bool isOn, bool hasNetwork, int count)
    {
        if (!isOn) return L("同步已关闭", "Sync is off");
        if (!hasNetwork) return L("这台电脑没有网络", "This computer is offline");
        return relay.State switch
        {
            SyncRelayState.Online => relay.Exhaustion switch
            {
                SyncRelayExhaustion.Day => L("今日流量已用完，图片和文件明天恢复，文字不受影响", "Today's data is used up. Images and files resume tomorrow. Text still syncs"),
                SyncRelayExhaustion.Month => L("本月流量已用完，图片和文件下个月恢复，文字不受影响", "This month's data is used up. Images and files resume next month. Text still syncs"),
                SyncRelayExhaustion.Server => L("服务器本月流量快用完了，暂时只传文字", "The server is almost out of data this month. Only text syncs for now"),
                _ when count == 0 => L("已加入，需要时会自动使用", "Joined. Used automatically when needed"),
                _ => L($"{count} 台设备正在使用", count == 1 ? "1 device is using it" : $"{count} devices are using it"),
            },
            SyncRelayState.Unreachable => L("连不上服务器，正在重试。同一 Wi-Fi 下不受影响", "Can't reach the server. Retrying. Devices on the same network aren't affected"),
            SyncRelayState.AccessDenied => L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid"),
            SyncRelayState.TooManyDevices => L("这个邀请码在线的设备太多", "Too many devices are online with this invite code"),
            SyncRelayState.Incompatible => L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ"),
            SyncRelayState.Busy => L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon"),
            SyncRelayState.Closed => L("服务器本月流量已用完，下个月恢复。同一 Wi-Fi 下不受影响", "The server is out of data until next month. Devices on the same network aren't affected"),
            _ => L("正在连接…", "Connecting…"),
        };
    }

    /// <summary>传得慢的时候告诉用户慢在哪里、要不要管。</summary>
    public static string Explain(SyncSlowness slowness) => slowness switch
    {
        SyncSlowness.Here => L("这台电脑网速较慢", "This computer's network is slow"),
        SyncSlowness.There => L("对方网速较慢", "The other computer's network is slow"),
        _ => L("服务器限速，大文件会慢一些", "The server limits speed, so large files take longer"),
    };

    /// <summary>右上角的小卡片里地方小，只说慢在哪里。</summary>
    public static string Brief(SyncSlowness slowness) => slowness switch
    {
        SyncSlowness.Here => L("这台电脑网速较慢", "This computer's network is slow"),
        SyncSlowness.There => L("对方网速较慢", "The other computer's network is slow"),
        _ => L("服务器限速中", "Limited by the server"),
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
