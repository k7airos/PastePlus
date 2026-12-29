using System.Globalization;
using System.Text.RegularExpressions;
using PastePlus.Sync;
using static PastePlus.Core.Localization.AppLocalization;

namespace PastePlus.Core.Services;

/// <summary>
/// 中继服务器在界面上怎么说（mac SyncMarket.swift）。官方的叫「早早集市」，用户自己架的叫「自己的服务器」。
///
/// 都用大白话。打的比方只有一个：早早集市是个真的集市，在这里同步就像去网吧上网，所以有上网卡和几号机。代码里的 market 就是中继服务器。
/// </summary>
public static partial class SyncMarket
{
    private const string Files = "https://github.com/k7airos/PastePlus/blob/main";

    /// <summary>安全说明太长，不放在设置页里。</summary>
    public static string SecurityPage => Files + L("/docs/sync-security.md", "/docs/sync-security.en.md");
    public static string HostingPage => Files + L("/relay/README.md", "/relay/README.md#english");

    /// <summary>官方集市的地址。换服务器时把域名指过去就行，不用改这里。空着的话，界面上只有「自己的服务器」。</summary>
    public static string? OfficialAddress { get; internal set; } = "https://relay.akang.store";

    /// <summary>买上网卡的网页。空着的话，界面上不出现「购买」。</summary>
    public static string? ShopPage => "https://akang.store" + L("/sync/", "/en/sync/");

    public static string OfficialName => L("早早集市", "Z-Market");

    public static string OwnName => L("自己的服务器", "Your Own Server");

    public static bool IsOfficial(string address) => OfficialAddress is not null && address == OfficialAddress;

    public static string NameOf(SyncRelayStatus relay)
    {
        if (IsOfficial(relay.Address)) return OfficialName;
        // 名字由架它的人起，不能让它冒充官方的。
        var isPretending = new[] { "早早集市", "zaozao", "z-market" }.Any(name => relay.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return relay.Name.Length == 0 || isPretending ? OwnName : relay.Name;
    }

    /// <summary>剪贴板上刚好是一张上网卡，例如刚从订单里复制的。</summary>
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

    /// <summary>官方的一张上网卡能让几台电脑同时用，买之前就要说清楚。真正算数的是服务器说的。</summary>
    public const int OfficialSeats = 4;

    /// <summary>上网卡上的位置：几台是自己的，几台是朋友的，还空着几个。</summary>
    /// <param name="Mine">自己的设备的编号，这一台在最前面。</param>
    public sealed record Seating(IReadOnlyList<string> Mine, int Others, int Limit)
    {
        public int Used => Mine.Count + Others;
        public bool IsFull => Used >= Limit;
        /// <summary>太多了就只写数字，不画出来。</summary>
        public bool FitsInRow => Limit <= 6;
        public string Text => L($"{Used} / {Limit} 台在用", $"{Used} of {Limit} in use");
    }

    /// <summary>服务器没有说上限时是 null。</summary>
    public static Seating? Seats(SyncRelayStatus relay)
    {
        if (relay.Usage is not { DeviceLimit: > 0 } usage) return null;
        // 断线以后，之前听到的数目就不算数了。
        var used = relay.State is SyncRelayState.Online or SyncRelayState.TooManyDevices ? Math.Min(usage.Devices, usage.DeviceLimit) : 0;
        var mine = relay.OnlineDevices ?? [];
        return new Seating(mine, Math.Max(0, used - mine.Count), usage.DeviceLimit);
    }

    /// <summary>今天、本月、期限，各还剩多少。</summary>
    /// <param name="Left">还剩几成，0 到 1。</param>
    /// <param name="Text">还剩多少，写成字。</param>
    public sealed record Gauge(GaugeKind Kind, double Left, string Text)
    {
        public bool IsLow => Left <= 0.1;

        public string Title => Kind switch
        {
            GaugeKind.Day => L("今天还剩", "Left today"),
            GaugeKind.Month => L("本月还剩", "This month"),
            _ => L("还能用", "Time left"),
        };
    }

    public enum GaugeKind { Day, Month, Time }

    /// <summary>没有上限的不列。</summary>
    public static IReadOnlyList<Gauge> Gauges(SyncRelayStatus relay)
    {
        List<Gauge> gauges = [];
        void Add(GaugeKind kind, long used, long limit)
        {
            if (limit <= 0) return;
            var left = Math.Max(0, limit - used);
            gauges.Add(new Gauge(kind, left / (double)limit, Bytes(left)));
        }
        if (relay.Usage is { } usage)
        {
            Add(GaugeKind.Day, usage.Day, usage.DayLimit);
            Add(GaugeKind.Month, usage.Month, usage.MonthLimit);
        }
        if (relay.Plan is { } plan) gauges.Add(new Gauge(GaugeKind.Time, TimeLeft(plan, DateTimeOffset.UtcNow), Remaining(plan)));
        else if (IsOfficial(relay.Address) && relay.State == SyncRelayState.Online) gauges.Add(new Gauge(GaugeKind.Time, 1, L("一直有效", "No end date")));
        return gauges;
    }

    /// <summary>买来的平时是满的，最后 30 天才开始变短；试用从 14 天算起。</summary>
    public static double TimeLeft(SyncRelayPlan plan, DateTimeOffset now) => Math.Clamp((plan.End - now).TotalDays / (plan.IsTrial ? 14 : 30), 0, 1);

    private static string Remaining(SyncRelayPlan plan)
    {
        if (plan.IsOver) return L("已到期", "Expired");
        var days = (int)Math.Ceiling((plan.End - DateTimeOffset.UtcNow).TotalDays);
        return days > 1 ? L($"{days} 天", $"{days} days") : L("不到 1 天", "Under a day");
    }

    /// <summary>服务器按 1024 进位设上限，照着显示才是整数。</summary>
    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        _ => $"{(bytes + 1023) >> 10} KB",
    };

    /// <summary>刚才填的为什么不行。</summary>
    public static string Refuse(SyncRelayState problem, bool isOfficial) => problem switch
    {
        SyncRelayState.Unreachable => L("连不上服务器，请检查网络，再试一次", "Can't reach the server. Check your network and try again"),
        SyncRelayState.Busy => L("服务器繁忙，请稍后再试", "The server is busy. Try again later"),
        SyncRelayState.Expired => L("这张卡已经到期了", "This pass has expired"),
        SyncRelayState.TrialUnavailable => L("现在不能试用，请过几天再试，或者用上网卡", "Trials aren't available right now. Try again in a few days, or use a pass"),
        SyncRelayState.TrialsFull => L("免费试用的名额满了，请过几天再来，或者用上网卡", "All free trial spots are taken. Try again in a few days, or use a pass"),
        _ => Explain(problem, isOfficial),
    };

    /// <summary>现在有什么不对，一句话说完。一切正常时是 null。</summary>
    public static string? Trouble(SyncRelayStatus relay)
    {
        var isTrial = relay.Plan is { IsTrial: true };
        if (HasFailed(relay)) return Explain(relay.State, IsOfficial(relay.Address), isTrial);
        return relay is { State: SyncRelayState.Online, Exhaustion: { } exhaustion } ? Explain(exhaustion, isTrial) : null;
    }

    /// <summary>要用户自己处理的问题，一句话说完。</summary>
    public static string Explain(SyncRelayState problem, bool isOfficial, bool isTrial = false) => problem switch
    {
        SyncRelayState.Unreachable => L("连不上服务器，正在重试", "Can't reach the server. Retrying"),
        SyncRelayState.AccessDenied or SyncRelayState.UnknownInvite or SyncRelayState.TrialUnavailable or SyncRelayState.TrialsFull => isOfficial
            ? L("卡号不对，或者已经停用", "The pass is wrong or no longer valid") : L("邀请码不对，或者已经失效", "The invite code is wrong or no longer valid"),
        SyncRelayState.TooManyDevices => isOfficial
            ? L("这张卡的位置满了，有电脑下线就会自动连上", "This pass is full. It connects once another computer goes offline")
            : L("服务器上的位置满了，有电脑下线就会自动连上", "The server is full. It connects once another computer goes offline"),
        SyncRelayState.Incompatible => L("服务器地址不对，或者版本不一致", "The server address is wrong, or the versions differ"),
        SyncRelayState.Busy => L("服务器繁忙，稍后自动重试", "The server is busy. Trying again soon"),
        SyncRelayState.Closed => isTrial
            ? L("免费试用的流量这个月用完了，用上网卡马上就能恢复", "Free trials are out of data this month. A pass gets you back right away")
            : L("服务器本月流量已用完，下个月恢复", "The server is out of data until next month"),
        SyncRelayState.Expired => L("已到期，续上就能接着用", "Expired. Renew to keep using it"),
        SyncRelayState.AlreadyUsed => L("这张卡已经在用了，不能拿来续费", "This pass is already in use, so it can't renew another one"),
        _ => L("正在连接…", "Connecting…"),
    };

    /// <summary>流量用完时说清楚哪些还能用。</summary>
    public static string Explain(SyncRelayExhaustion exhaustion, bool isTrial = false) => exhaustion switch
    {
        SyncRelayExhaustion.Day => L("今天的流量用完了，文字照常，图片和文件明天恢复", "Today's data is used up. Text still syncs; images and files resume tomorrow"),
        SyncRelayExhaustion.Month => L("本月的流量用完了，文字照常，图片和文件下个月恢复", "This month's data is used up. Text still syncs; images and files resume next month"),
        _ => isTrial
            ? L("免费试用的流量快用完了，暂时只传文字", "Free trials are almost out of data. Only text syncs for now")
            : L("服务器流量快用完了，暂时只传文字", "The server is almost out of data. Only text syncs for now"),
    };

    /// <summary>出了问题，正常用不了。</summary>
    public static bool HasFailed(SyncRelayStatus relay) => relay.State is not (SyncRelayState.Off or SyncRelayState.Connecting or SyncRelayState.Online);

    /// <summary>要换一张卡或者续费才能接着用。</summary>
    public static bool NeedsPass(SyncRelayStatus relay) =>
        relay.State is SyncRelayState.AccessDenied or SyncRelayState.TooManyDevices or SyncRelayState.Expired || relay is { State: SyncRelayState.Closed, Plan.IsTrial: true };

    /// <summary>
    /// 新填的这一张先当作续费，还是当作另买一张。不用问时是 null：用的是试用，或者还没有开通。
    /// 位置满了的，多半是要另买一张自己用。
    /// </summary>
    public static bool? SuggestsRenewal(SyncRelayStatus relay) =>
        relay.Plan is { IsTrial: false } && relay.State != SyncRelayState.AccessDenied ? relay.State != SyncRelayState.TooManyDevices : null;

    /// <summary>开通以后会怎么样。</summary>
    /// <param name="isRenewal">续费，或者换掉现在这张。不用问时是 null。</param>
    public static string Promise(bool? isRenewal, SyncRelayPlan? plan) => isRenewal switch
    {
        true => L("天数加到现在这张，一起用的人也能接着用", "Adds its days to the pass you all use"),
        false => L("自己的电脑都换成新卡，原来那张不变", "Moves your computers. The old pass stays"),
        null when plan is { IsTrial: true } => L("试用没用完的天数会接在后面", "Unused trial days are added on top"),
        null => L($"一张卡 {OfficialSeats} 台电脑同时用，可以分给朋友", $"One pass covers {OfficialSeats} computers. Share it with friends"),
    };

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
}
