using PastePlus.Core.Settings;

namespace PastePlus.Core.Presentation;

/// <summary>触发截图时附带的选区后直出意图（对齐 macOS 截图直接模式）。</summary>
public enum ScreenshotCapturePostSelectionAction
{
    None,
    Ocr,
    Translate,
    Record,
}

/// <summary>
/// 记录一次截图触发的用户最新意图（选区后直出模式、是否绑定快速截图预设），
/// 对齐 macOS <c>ScreenshotCaptureIntent</c>。
/// </summary>
public sealed record ScreenshotCaptureIntent(
    ScreenshotCapturePostSelectionAction PostSelectionAction = ScreenshotCapturePostSelectionAction.None,
    ScreenshotQuickPreset? Preset = null)
{
    /// <summary>兼容仅传 <paramref name="AutoOpenOcr"/> 的旧调用方与单元测试。</summary>
    public ScreenshotCaptureIntent(bool AutoOpenOcr, ScreenshotQuickPreset? Preset = null)
        : this(AutoOpenOcr ? ScreenshotCapturePostSelectionAction.Ocr : ScreenshotCapturePostSelectionAction.None, Preset)
    {
    }

    public bool AutoOpenOcr => PostSelectionAction == ScreenshotCapturePostSelectionAction.Ocr;
}

/// <summary>请求启动截图时由单飞状态机返回的决策类型。</summary>
public enum ScreenshotCaptureStartKind
{
    /// <summary>当前无在途抓屏，启动新一轮抓屏。</summary>
    Begin,

    /// <summary>当前已有在途抓屏，合并本次请求并覆盖最新意图。</summary>
    Coalesced,
}

/// <summary>
/// 请求启动截图的决策结果：携带本次生效（或复用中的在途）会话令牌。
/// </summary>
public readonly record struct ScreenshotCaptureStartDecision(
    ScreenshotCaptureStartKind Kind,
    Guid Token)
{
    public bool ShouldBegin => Kind == ScreenshotCaptureStartKind.Begin;
    public bool IsCoalesced => Kind == ScreenshotCaptureStartKind.Coalesced;

    public static ScreenshotCaptureStartDecision Begin(Guid token) =>
        new(ScreenshotCaptureStartKind.Begin, token);

    public static ScreenshotCaptureStartDecision Coalesced(Guid activeToken) =>
        new(ScreenshotCaptureStartKind.Coalesced, activeToken);
}

/// <summary>
/// 纯单飞状态机（无 UI 依赖），在抓屏在途期间合并重复热键触发并保留最新意图，
/// 避免并发二次抓屏并在当前抓帧完成后按最新意图落地，对齐 macOS <c>ScreenshotCaptureFlightState</c>。
/// </summary>
public sealed class ScreenshotCaptureFlightState
{
    public Guid? ActiveToken { get; private set; }
    public ScreenshotCaptureIntent? LatestIntent { get; private set; }
    public bool IsInFlight => ActiveToken.HasValue;

    /// <summary>
    /// 请求启动一次抓屏：若空闲则进入在途并返回 <see cref="ScreenshotCaptureStartKind.Begin"/>；
    /// 若已在途则不启动并发抓屏，而是用最新 <paramref name="intent"/> 覆盖并返回 <see cref="ScreenshotCaptureStartKind.Coalesced"/>。
    /// </summary>
    public ScreenshotCaptureStartDecision RequestStart(ScreenshotCaptureIntent intent, Guid? token = null)
    {
        ArgumentNullException.ThrowIfNull(intent);

        if (ActiveToken is { } active)
        {
            LatestIntent = intent;
            return ScreenshotCaptureStartDecision.Coalesced(active);
        }

        var startToken = token ?? Guid.NewGuid();
        ActiveToken = startToken;
        LatestIntent = intent;
        return ScreenshotCaptureStartDecision.Begin(startToken);
    }

    /// <summary>
    /// 仅当 <paramref name="token"/> 仍与当前在途令牌一致时完成本轮抓屏，返回合并后的最新意图并清空状态；
    /// 过期或已取消令牌返回 <c>null</c>。
    /// </summary>
    public ScreenshotCaptureIntent? Complete(Guid token)
    {
        if (ActiveToken != token)
            return null;

        var intent = LatestIntent;
        ActiveToken = null;
        LatestIntent = null;
        return intent;
    }

    /// <summary>
    /// 异常/提前退出兜底：仅当 <paramref name="token"/> 仍为当前在途令牌时重置状态，避免误清后续新会话。
    /// </summary>
    public void FinishIfMatching(Guid token)
    {
        if (ActiveToken != token)
            return;

        ActiveToken = null;
        LatestIntent = null;
    }

    /// <summary>取消当前在途抓屏，使旧令牌后续 <see cref="Complete"/> 失效并允许立即开始新会话。</summary>
    public void Cancel()
    {
        ActiveToken = null;
        LatestIntent = null;
    }
}
