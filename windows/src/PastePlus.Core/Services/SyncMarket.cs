using System.Globalization;
using System.Text.RegularExpressions;
using PastePlus.Sync;
using static PastePlus.Core.Localization.AppLocalization;

namespace PastePlus.Core.Services;

/// <summary>
/// 中继服务器在界面上怎么说（mac SyncMarket.swift）。官方的叫「早早集市」，用户自己架的叫「自己的服务器」。
///
/// 除了品牌名，都用大白话，不打比方。代码里的 market 就是中继服务器。
/// </summary>
public static partial class SyncMarket
{
    private const string Files = "https://github.com/k7airos/PastePlus/blob/main";

    /// <summary>安全说明太长，不放在设置页里。</summary>
    public static string SecurityPage => Files + L("/docs/sync-security.md", "/docs/sync-security.en.md");
    public static string HostingPage => Files + L("/relay/README.md", "/relay/README.md#english");

    /// <summary>官方集市的地址。换服务器时把域名指过去就行，不用改这里。空着的话，界面上只有「自己的服务器」。</summary>
    public static string? OfficialAddress { get; internal set; } = "https://relay.akang.store";

    /// <summary>买开通码的网页。空着的话，界面上不出现「购买」。</summary>
    public static string? ShopPage => "https://akang.store" + L("/sync/", "/en/sync/");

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

    /// <summary>换一个码才能解决。</summary>
    public static bool IsRefused(SyncRelayStatus relay) => relay.State is SyncRelayState.AccessDenied or SyncRelayState.TooManyDevices or SyncRelayState.Expired;

    /// <summary>还没有用官方的服务器时怎么介绍它。有电脑连不上时，说的就是它。</summary>
    public static string Pitch(SyncStatus status, bool isOn) => isOn && status.Devices.FirstOrDefault(device => device.Connection == SyncConnection.Offline) is { } device
        ? L($"「{device.Name}」不在同一 Wi-Fi？用它就能连上", $"Is “{device.Name}” on another network? This connects it")
        : L("在哪都能连上，不用自己搭服务器", "Connects from anywhere, with no server to set up");

    /// <summary>换码、续费的按钮上写什么。没有什么可换的时候是 null，不用这个按钮。</summary>
    public static string? ChangeTitle(SyncRelayStatus relay)
    {
        if (!IsOfficial(relay.Address)) return L("更改…", "Change…");
        if (relay.Plan is { } plan) return plan.IsTrial ? L("开通…", "Get a Plan…") : L("续费…", "Renew…");
        return IsRefused(relay) ? L("输入开通码", "Enter Code") : null;
    }

    /// <summary>剪贴板上刚好是一个开通码，例如刚从订单里复制的。</summary>
    public static string? CodeIn(string? text) => text?.Trim().ToUpperInvariant() is { } code && Code().IsMatch(code) ? code : null;

    [GeneratedRegex("^[0-9A-Z]{5}(-[0-9A-Z]{5}){3}$")]
    private static partial Regex Code();

    /// <summary>样子像连接码，但是抄错了或者少了几个字，不是电脑的地址。</summary>
    public static bool LooksLikeInvite(string text) =>
        text.Contains('@', StringComparison.Ordinal)
        || text.Contains('-', StringComparison.Ordinal) && !text.AsSpan().ContainsAny('.', ':') && text == text.ToUpperInvariant();

    /// <summary>还能用多久。</summary>
    public static string Describe(SyncRelayPlan plan)
    {
        if (plan.IsOver) return plan.IsTrial ? L("试用已结束", "Trial ended") : L("已到期", "Expired");
        var days = (int)Math.Ceiling((plan.End - DateTimeOffset.UtcNow).TotalDays);
        if (plan.IsTrial) return days > 1 ? L($"试用还剩 {days} 天", $"{days} days left in trial") : L("试用还剩不到 1 天", "Less than a day left in trial");
        if (days <= 30) return days > 1 ? L($"还有 {days} 天到期", $"{days} days left") : L("还有不到 1 天到期", "Less than a day left");
        var end = plan.End.ToLocalTime();
        return L($"用到 {end.Year} 年 {end.Month} 月 {end.Day} 日", $"Good until {end.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}");
    }

    /// <summary>设置页里它的名字下面写什么：现在怎么样、还能用多久，自己的服务器再加上地址。</summary>
    /// <param name="count">有几台设备正经过它连接。</param>
    public static string Summary(SyncRelayStatus relay, bool isOn, bool hasNetwork, int count)
    {
        var text = Describe(relay, isOn, hasNetwork, count);
        if (isOn && relay is { Plan: { } plan, State: not (SyncRelayState.Expired or SyncRelayState.AccessDenied) }) text += $"\n{Describe(plan)}";
        return IsOfficial(relay.Address) ? text : $"{text}\n{relay.Address.Replace("https://", "", StringComparison.Ordinal)}";
    }

    /// <summary>刚才填的为什么不行。</summary>
    public static string Refuse(SyncRelayState problem, bool isOfficial) => problem switch
    {
        SyncRelayState.Unreachable => L("连不上服务器，请检查网络和地址，再试一次", "Can't reach the server. Check your network and the address, then try again"),
        SyncRelayState.Busy => L("服务器繁忙，请稍后再试", "The server is busy. Try again later"),
        SyncRelayState.Expired => L("这个码已经到期了", "This code has expired"),
        SyncRelayState.TrialUnavailable => L("现在不能试用，请明天再试，或者直接输入开通码", "Trials aren't available right now. Try again tomorrow, or enter a code"),
        _ => Explain(problem, isOfficial, null),
    };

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
                _ when count == 0 => L("已连接，需要时会自动使用", "Connected. Used automatically when needed"),
                _ => L($"{count} 台设备正在使用", count == 1 ? "1 device is using it" : $"{count} devices are using it"),
            },
            _ => Explain(relay.State, IsOfficial(relay.Address), relay.Plan),
        };
    }

    private static string Explain(SyncRelayState problem, bool isOfficial, SyncRelayPlan? plan)
    {
        switch (problem)
        {
            case SyncRelayState.Unreachable: return L("连不上服务器，正在重试。同一 Wi-Fi 下不受影响", "Can't reach the server. Retrying. Devices on the same network aren't affected");
            case SyncRelayState.AccessDenied or SyncRelayState.UnknownInvite or SyncRelayState.TrialUnavailable:
                return isOfficial ? L("开通码不对，或者已经停用", "The code is wrong or no longer valid")
                    : L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid");
            case SyncRelayState.TooManyDevices: return L("用这个码在线的设备太多了", "Too many devices are online with this code");
            case SyncRelayState.Incompatible: return L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ");
            case SyncRelayState.Busy: return L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon");
            case SyncRelayState.Closed:
                return L("服务器本月流量已用完，下个月恢复。同一 Wi-Fi 下不受影响", "The server is out of data until next month. Devices on the same network aren't affected");
            case SyncRelayState.Expired:
                var end = plan is null ? L("已到期", "Expired") : Describe(plan);
                return L($"{end}，同一 Wi-Fi 下照常同步", $"{end}. Sync still works on the same network");
            default: return L("正在连接…", "Connecting…");
        }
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
