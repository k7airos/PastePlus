using System.Text;
using PastePlus.Core.Presentation;
using Xunit.Abstractions;

namespace PastePlus.Tests;

/// <summary>
/// 长截图状态机属性测试（Stateful Property-Based Tests），与 macOS 端
/// `Sources/PastePlusCoreBehaviorTests/ScrollingCapturePropertyTests.swift`
/// 共享相同的 SplitMix64 随机生成器、页面构造器、动作序列与不变量，便于双端同输入差分比对。
///
/// 环境变量：
/// - `PASTEPLUS_PBT_SEED=<uint64>`：只复现指定种子；
/// - `PASTEPLUS_PBT_TRIALS=<int>`：覆盖随机试验轮数（压力压测可用 400；超过 400 次会命中 2,000 组审计记录的已知错拼缺陷，详见专项跟踪）。
/// </summary>
public sealed class ScrollingCapturePropertyTests(ITestOutputHelper output)
{
    private const int DefaultStitcherTrials = 40;
    private const int DefaultSessionTrials = 100;
    /// <summary>默认随机次数（40 次拼接 + 100 次联动）的跨端锁定摘要，由 macOS 与 Windows 共同断言。</summary>
    private const ulong ExpectedDefaultStitchDigest = 0xfdf0_d81f_626d_2eeaUL;
    private const ulong ExpectedDefaultSessionDigest = 0x6818_291c_4369_9112UL;

    /// <summary>
    /// 400 次压力范围内已知的保守缺口种子（均在后续步骤自愈，零错拼、零丢进度、终态无缺口）。
    /// 任何新增误报会立即失败；若后续算法优化消除其中任意种子，也会提示从名单移除。
    /// </summary>
    private static readonly HashSet<ulong> KnownConservativeGapSeeds =
    [
        // 非动画页面（大片空白 1px 微滚 / 近似表格叠加吸顶栏变化）：7 例
        3_228_565_689UL, 3_228_565_721UL, 3_228_565_733UL, 3_228_565_743UL,
        3_228_565_791UL, 3_228_565_847UL, 3_228_565_853UL,
        // 局部条纹动图页面（均自愈、零丢进度）：9 例
        3_228_565_547UL, 3_228_565_567UL, 3_228_565_575UL, 3_228_565_587UL,
        3_228_565_605UL, 3_228_565_647UL, 3_228_565_767UL, 3_228_565_801UL,
        3_228_565_875UL,
    ];
    /// <summary>400 次压力范围内已知的局部动画停滞种子（零错拼，但不要求终态无缺口或无丢进度）。</summary>
    private static readonly HashSet<ulong> KnownAnimatedStallSeeds =
    [
        3_228_565_885UL,
    ];

    private static ulong? CustomSeed =>
        ulong.TryParse(Environment.GetEnvironmentVariable("PASTEPLUS_PBT_SEED"), out var value) ? value : null;

    private static int? CustomTrials =>
        int.TryParse(Environment.GetEnvironmentVariable("PASTEPLUS_PBT_TRIALS"), out var value) ? Math.Max(1, value) : null;

    private static bool AuditAll =>
        Environment.GetEnvironmentVariable("PASTEPLUS_PBT_AUDIT") == "1";

    private static bool StrictKnown =>
        Environment.GetEnvironmentVariable("PASTEPLUS_PBT_STRICT") == "1";

    // MARK: - 1. Auto-Scroll Policy Pure Properties

    [Fact]
    public void AutoScrollPolicyProperties_HoldAcrossRandomInputs()
    {
        var trials = CustomTrials ?? 200;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xA070_0001UL + (ulong)i).ToArray();

        foreach (var seed in seeds)
        {
            var rng = new PbtSplitMix64(seed);
            var viewport = (double)rng.NextRange(1, 2401);
            var macStep = ScrollingAutoScrollPolicy.MacOSPixelStep(viewport);
            Assert.True(
                macStep >= ScrollingAutoScrollPolicy.MinMacOSPixelStep && macStep <= ScrollingAutoScrollPolicy.MaxMacOSPixelStep,
                $"[AutoScrollPolicy] seed={seed} viewport={viewport} macStep={macStep} 越界");

            if (viewport >= 40.0)
            {
                var maxShift = ScrollingCapturePolicy.MaximumShift((int)viewport);
                Assert.True(
                    macStep < maxShift,
                    $"[AutoScrollPolicy] seed={seed} viewport={viewport} macStep={macStep} >= maxShift={maxShift}");
            }

            var wheel = ScrollingAutoScrollPolicy.WindowsWheelDelta(viewport);
            Assert.True(
                wheel % ScrollingAutoScrollPolicy.WindowsWheelDeltaUnit == 0 && wheel is >= 120 and <= 360,
                $"[AutoScrollPolicy] seed={seed} viewport={viewport} wheel={wheel} 非法");

            var largerViewport = viewport + rng.NextRange(1, 600);
            var largerWheel = ScrollingAutoScrollPolicy.WindowsWheelDelta(largerViewport);
            Assert.True(
                largerWheel >= wheel,
                $"[AutoScrollPolicy] seed={seed} windowsWheelDelta 不单调: {viewport}->{wheel}, {largerViewport}->{largerWheel}");

            var dx = (double)rng.NextRange(-40, 41);
            var dy = (double)rng.NextRange(-40, 41);
            var scale = rng.NextRange(1, 41) / 10.0;
            var baseHit = ScrollingAutoScrollPolicy.ExceedsMoveThreshold(dx, dy, scale);
            Assert.Equal(baseHit, ScrollingAutoScrollPolicy.ExceedsMoveThreshold(-dx, -dy, scale));
            Assert.Equal(baseHit, ScrollingAutoScrollPolicy.ExceedsMoveThreshold(dy, dx, scale));
            Assert.False(ScrollingAutoScrollPolicy.ExceedsMoveThreshold(0, 0, scale));

            var selX = rng.NextRange(0, 500);
            var selY = rng.NextRange(0, 500);
            var selW = rng.NextRange(40, 1200);
            var selH = rng.NextRange(40, 1200);
            var hudX = selX + rng.NextRange(-50, selW + 50);
            var hudY = selY + rng.NextRange(-50, selH + 50);
            var hudW = rng.NextRange(20, 420);
            var hudH = rng.NextRange(20, 120);
            var target = ScrollingAutoScrollPolicy.SafeTargetPoint(
                selX, selY, selW, selH,
                (hudX, hudY, hudX + hudW, hudY + hudH));
            Assert.True(
                target.X >= selX && target.X <= selX + selW && target.Y >= selY && target.Y <= selY + selH,
                $"[AutoScrollPolicy] seed={seed} target={target} 落在选区外");
        }
    }

    // MARK: - 2. Auto-Scroll State Machine Properties (with Shrinking)

    private enum AutoScrollCommandKind
    {
        Start,
        PauseByUser,
        Toggle,
        UserInterrupt,
        PulseTick,
        StripProgress,
        CoverageGap,
        LimitReached,
        Reset,
    }

    private readonly record struct AutoScrollCommand(AutoScrollCommandKind Kind, int IntArg = 0, bool BoolArg = false)
    {
        public override string ToString() => Kind switch
        {
            AutoScrollCommandKind.Start => "Start()",
            AutoScrollCommandKind.PauseByUser => "PauseByUser()",
            AutoScrollCommandKind.Toggle => "Toggle()",
            AutoScrollCommandKind.UserInterrupt => "RecordUserInterruption()",
            AutoScrollCommandKind.PulseTick => "RecordPulseTick()",
            AutoScrollCommandKind.StripProgress => $"RecordStripProgress(delta: {IntArg})",
            AutoScrollCommandKind.CoverageGap => $"RecordCoverageGap({BoolArg})",
            AutoScrollCommandKind.LimitReached => "RecordLimitReached()",
            AutoScrollCommandKind.Reset => "Reset()",
            _ => Kind.ToString(),
        };
    }

    private static List<AutoScrollCommand> GenerateAutoScrollCommands(ref PbtSplitMix64 rng, int count)
    {
        var list = new List<AutoScrollCommand>(count);
        for (var i = 0; i < count; i++)
        {
            var cmd = rng.NextInt(25) switch
            {
                <= 2 => new AutoScrollCommand(AutoScrollCommandKind.Start),
                <= 4 => new AutoScrollCommand(AutoScrollCommandKind.PauseByUser),
                <= 6 => new AutoScrollCommand(AutoScrollCommandKind.Toggle),
                <= 8 => new AutoScrollCommand(AutoScrollCommandKind.UserInterrupt),
                <= 14 => new AutoScrollCommand(AutoScrollCommandKind.PulseTick),
                <= 18 => new AutoScrollCommand(AutoScrollCommandKind.StripProgress, IntArg: rng.NextRange(-1, 4)),
                <= 21 => new AutoScrollCommand(AutoScrollCommandKind.CoverageGap, BoolArg: rng.NextBool()),
                <= 23 => new AutoScrollCommand(AutoScrollCommandKind.LimitReached),
                _ => new AutoScrollCommand(AutoScrollCommandKind.Reset),
            };
            list.Add(cmd);
        }
        return list;
    }

    private static string? EvaluateAutoScrollSequence(int maxStallPulses, List<AutoScrollCommand> commands)
    {
        var machine = new ScrollingAutoScrollStateMachine(maxStallPulses);
        var trace = new List<string>(commands.Count);

        for (var idx = 0; idx < commands.Count; idx++)
        {
            var cmd = commands[idx];
            var beforeState = machine.State;
            var beforeRunning = machine.IsRunning;
            var beforeStrips = machine.StripCount;
            var wasTerminal = beforeState is ScrollingAutoScrollState.FinishedAtBottom or ScrollingAutoScrollState.FinishedAtLimit;

            ScrollingAutoScrollAction action;
            switch (cmd.Kind)
            {
                case AutoScrollCommandKind.Start:
                    action = machine.Start();
                    break;
                case AutoScrollCommandKind.PauseByUser:
                    action = machine.PauseByUser();
                    break;
                case AutoScrollCommandKind.Toggle:
                    action = machine.Toggle();
                    break;
                case AutoScrollCommandKind.UserInterrupt:
                    action = machine.RecordUserInterruption();
                    break;
                case AutoScrollCommandKind.PulseTick:
                    action = machine.RecordPulseTick();
                    break;
                case AutoScrollCommandKind.StripProgress:
                    machine.RecordStripProgress(beforeStrips + cmd.IntArg);
                    action = ScrollingAutoScrollAction.None;
                    break;
                case AutoScrollCommandKind.CoverageGap:
                    action = machine.RecordCoverageGap(cmd.BoolArg);
                    break;
                case AutoScrollCommandKind.LimitReached:
                    action = machine.RecordLimitReached();
                    break;
                case AutoScrollCommandKind.Reset:
                    machine.Reset();
                    action = ScrollingAutoScrollAction.None;
                    break;
                default:
                    action = ScrollingAutoScrollAction.None;
                    break;
            }

            var afterState = machine.State;
            var afterRunning = machine.IsRunning;
            trace.Add(
                $"  #{idx}: {cmd} -> action={action} | state: {beforeState}->{afterState}, strips={machine.StripCount}, gap={machine.HasUnresolvedGap}, stall={machine.StallPulseCount}");

            string Fail(string reason) => $"{reason}\nTrace:\n{string.Join('\n', trace)}";

            if (afterRunning != (afterState == ScrollingAutoScrollState.Running))
                return Fail($"IsRunning({afterRunning}) 与 State({afterState}) 不一致");

            if (afterState == ScrollingAutoScrollState.Running && machine.HasUnresolvedGap)
                return Fail("State == Running 但 HasUnresolvedGap == true");

            if (afterState == ScrollingAutoScrollState.PausedByGap && !machine.HasUnresolvedGap)
                return Fail("State == PausedByGap 但 HasUnresolvedGap == false（缺口已消失但状态卡死在 PausedByGap）");

            if (!afterRunning && machine.StallPulseCount != 0)
                return Fail($"非运行态({afterState}) 的 StallPulseCount={machine.StallPulseCount} 未清零");

            if (machine.StallPulseCount < 0 || machine.StallPulseCount >= machine.MaxStallPulses)
                return Fail($"StallPulseCount={machine.StallPulseCount} 超出 [0, {machine.MaxStallPulses})");

            if (cmd.Kind == AutoScrollCommandKind.Reset)
            {
                if (machine.StripCount != 0 || machine.HasUnresolvedGap || afterState != ScrollingAutoScrollState.Manual)
                    return Fail("Reset() 后未回到干净初始态");
            }
            else
            {
                if (machine.StripCount < beforeStrips)
                    return Fail($"非 Reset 时 StripCount 倒退: {beforeStrips} -> {machine.StripCount}");

                if (wasTerminal)
                {
                    if (action != ScrollingAutoScrollAction.None)
                        return Fail($"处于终态 {beforeState} 时非 Reset 动作返回了 {action}");
                    if (afterState != beforeState)
                        return Fail($"处于终态 {beforeState} 时被非 Reset 动作改写为 {afterState}");
                }
            }

            switch (action)
            {
                case ScrollingAutoScrollAction.StartInjecting:
                    if (beforeRunning || !afterRunning)
                        return Fail($"返回 StartInjecting 但运行态跃迁为 {beforeRunning}->{afterRunning}");
                    break;
                case ScrollingAutoScrollAction.StopInjecting:
                    if (!beforeRunning || afterRunning)
                        return Fail($"返回 StopInjecting 但运行态跃迁为 {beforeRunning}->{afterRunning}");
                    break;
                case ScrollingAutoScrollAction.StopAndFinish:
                    if (!beforeRunning || afterRunning || afterState != ScrollingAutoScrollState.FinishedAtBottom || machine.StripCount <= 1)
                        return Fail($"返回 StopAndFinish 但状态非法: {beforeState}->{afterState}, strips={machine.StripCount}");
                    break;
                case ScrollingAutoScrollAction.InjectPulse:
                    if (!beforeRunning || !afterRunning)
                        return Fail($"返回 InjectPulse 但运行态跃迁为 {beforeRunning}->{afterRunning}");
                    break;
                case ScrollingAutoScrollAction.None:
                    if (cmd.Kind != AutoScrollCommandKind.Reset && beforeRunning != afterRunning)
                        return Fail($"返回 None 但运行态发生静默变化: {beforeState}->{afterState}");
                    break;
            }

            if (cmd.Kind == AutoScrollCommandKind.CoverageGap && !cmd.BoolArg && !beforeRunning && afterRunning)
                return Fail("RecordCoverageGap(false) 偷偷自动重启了自动滚动");
        }
        return null;
    }

    [Fact]
    public void AutoScrollStateMachineProperties_HoldAcrossRandomCommandSequences()
    {
        var trials = CustomTrials ?? 200;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xB070_0001UL + (ulong)i).ToArray();
        var seen = new Dictionary<string, (int Count, string Example)>();

        foreach (var seed in seeds)
        {
            var rng = new PbtSplitMix64(seed);
            var maxStall = rng.NextRange(1, 7);
            var commands = GenerateAutoScrollCommands(ref rng, 80);
            if (EvaluateAutoScrollSequence(maxStall, commands) is { } raw)
            {
                if (!AuditAll)
                {
                    var (minimal, reason) = PbtShrink.Run(commands, raw, 1, c => EvaluateAutoScrollSequence(maxStall, c));
                    Assert.Fail($"[AutoScrollStateMachine PBT] seed={seed} maxStallPulses={maxStall} 失败 (从 {commands.Count} 步缩减到 {minimal.Count} 步):\n{reason}");
                }
                var key = raw.Split('\n')[0];
                if (seen.TryGetValue(key, out var entry))
                {
                    seen[key] = (entry.Count + 1, entry.Example);
                }
                else
                {
                    var (minimal, reason) = PbtShrink.Run(commands, raw, 1, c => EvaluateAutoScrollSequence(maxStall, c));
                    seen[key] = (1, $"seed={seed} maxStall={maxStall} ({commands.Count}->{minimal.Count} 步):\n{reason}");
                }
            }
        }

        if (seen.Count > 0)
        {
            var report = string.Join("\n\n", seen.OrderByDescending(kv => kv.Value.Count).Select(kv => $"[{kv.Value.Count}/{seeds.Length} seeds] {kv.Value.Example}"));
            Assert.Fail($"[AutoScrollStateMachine PBT AUDIT]\n{report}");
        }
    }

    // MARK: - 3. Stitcher State Machine Properties (Random Pages + Random Scroll Traces + Shrinking)

    private readonly record struct Rgb(byte R, byte G, byte B);

    private readonly record struct PixelRect(int X, int Y, int Width, int Height)
    {
        public bool Contains(int x, int y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
    }

    private sealed class PixelCanvas
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Bgra { get; }

        public PixelCanvas(int width, int height, Rgb background)
        {
            Width = width;
            Height = height;
            Bgra = new byte[checked(width * height * 4)];
            FillRect(0, 0, width, height, background);
        }

        public void SetPixel(int x, int y, Rgb color)
        {
            if (x < 0 || x >= Width || y < 0 || y >= Height) return;
            var i = (y * Width + x) * 4;
            Bgra[i] = color.B;
            Bgra[i + 1] = color.G;
            Bgra[i + 2] = color.R;
            Bgra[i + 3] = 255;
        }

        public void FillRect(int x, int y, int w, int h, Rgb color)
        {
            var x0 = Math.Max(0, x);
            var y0 = Math.Max(0, y);
            var x1 = Math.Min(Width, x + w);
            var y1 = Math.Min(Height, y + h);
            for (var py = y0; py < y1; py++)
            {
                var rowBase = py * Width * 4;
                for (var px = x0; px < x1; px++)
                {
                    var i = rowBase + px * 4;
                    Bgra[i] = color.B;
                    Bgra[i + 1] = color.G;
                    Bgra[i + 2] = color.R;
                    Bgra[i + 3] = 255;
                }
            }
        }

        public void DrawTextLine(int x, int y, int width, int height, Rgb ink, int seedPhase)
        {
            var x0 = Math.Max(0, x);
            var y0 = Math.Max(0, y);
            var x1 = Math.Min(Width, x + width);
            var y1 = Math.Min(Height, y + height);
            for (var py = y0; py < y1; py++)
            {
                var localY = py - y;
                for (var px = x0; px < x1; px++)
                {
                    var localX = px - x;
                    var inWordGap = ((localX + seedPhase) % 19) >= 16;
                    var stroke = ((localX * 5 + localY * 3 + seedPhase) % 7) != 0;
                    if (!inWordGap && stroke) SetPixel(px, py, ink);
                }
            }
        }

        public void DrawCircle(int cx, int cy, int radius, Rgb color)
        {
            var r2 = radius * radius;
            for (var dy = -radius; dy <= radius; dy++)
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy <= r2) SetPixel(cx + dx, cy + dy, color);
            }
        }

        public void BlitRowsFrom(PixelCanvas source, int srcY, int dstY, int rowCount)
        {
            var count = Math.Min(rowCount, Math.Min(source.Height - srcY, Height - dstY));
            if (count <= 0) return;
            Buffer.BlockCopy(source.Bgra, srcY * source.Width * 4, Bgra, dstY * Width * 4, count * Width * 4);
        }

        public void BlitRectFrom(PixelCanvas source, int srcX, int srcY, int dstX, int dstY, int w, int h)
        {
            for (var dy = 0; dy < h; dy++)
            {
                var sy = srcY + dy;
                var ty = dstY + dy;
                if (sy < 0 || sy >= source.Height || ty < 0 || ty >= Height) continue;
                for (var dx = 0; dx < w; dx++)
                {
                    var sx = srcX + dx;
                    var tx = dstX + dx;
                    if (sx < 0 || sx >= source.Width || tx < 0 || tx >= Width) continue;
                    var si = (sy * source.Width + sx) * 4;
                    var ti = (ty * Width + tx) * 4;
                    Bgra[ti] = source.Bgra[si];
                    Bgra[ti + 1] = source.Bgra[si + 1];
                    Bgra[ti + 2] = source.Bgra[si + 2];
                    Bgra[ti + 3] = 255;
                }
            }
        }

        public PixelCanvas SliceRows(int startY, int rowCount)
        {
            var outCanvas = new PixelCanvas(Width, rowCount, new Rgb(0, 0, 0));
            outCanvas.BlitRowsFrom(this, startY, 0, rowCount);
            return outCanvas;
        }
    }

    private enum ContentKind
    {
        ArticleLight = 0,
        ArticleDark = 1,
        UniformTable = 2,
        SparseChat = 3,
        CodeDark = 4,
        ArticleWithBlank = 5,
    }

    private enum ChromeKind
    {
        None = 0,
        FixedHeader = 1,
        FixedFooter = 2,
        HeaderAndFooter = 3,
        DelayedStickyHeader = 4,
        ShrinkingHeader = 5,
        FixedSidebar = 6,
        AnimatedRegion = 7,
    }

    private sealed class SyntheticPage
    {
        public ulong Seed { get; init; }
        public int Width { get; init; }
        public int ViewHeight { get; init; }
        public int MaxOffset { get; init; }
        public int MaxOutputHeight { get; set; }
        public ContentKind ContentKind { get; init; }
        public ChromeKind ChromeKind { get; init; }
        public required PixelCanvas Page { get; init; }
        public PixelCanvas? Header { get; init; }
        public PixelCanvas? ShortHeader { get; init; }
        public PixelCanvas? Footer { get; init; }
        public PixelCanvas? Sidebar { get; init; }
        public int ThresholdOffset { get; init; }
        public PixelRect? AnimRect { get; init; }
        public int CompareStartX { get; init; }

        public string Summary =>
            $"w={Width} vh={ViewHeight} pageH={Page.Height} maxOut={MaxOutputHeight} content={ContentKind} chrome={ChromeKind}";

        public byte[] RenderViewport(int offset, int frameIndex)
        {
            var clamped = Math.Clamp(offset, 0, MaxOffset);
            var frame = Page.SliceRows(clamped, ViewHeight);
            switch (ChromeKind)
            {
                case ChromeKind.None:
                    break;
                case ChromeKind.FixedHeader:
                    if (Header is not null) frame.BlitRowsFrom(Header, 0, 0, Header.Height);
                    break;
                case ChromeKind.FixedFooter:
                    if (Footer is not null) frame.BlitRowsFrom(Footer, 0, ViewHeight - Footer.Height, Footer.Height);
                    break;
                case ChromeKind.HeaderAndFooter:
                    if (Header is not null) frame.BlitRowsFrom(Header, 0, 0, Header.Height);
                    if (Footer is not null) frame.BlitRowsFrom(Footer, 0, ViewHeight - Footer.Height, Footer.Height);
                    break;
                case ChromeKind.DelayedStickyHeader:
                    if (clamped >= ThresholdOffset && Header is not null)
                        frame.BlitRowsFrom(Header, 0, 0, Header.Height);
                    break;
                case ChromeKind.ShrinkingHeader:
                    var active = clamped >= ThresholdOffset ? ShortHeader : Header;
                    if (active is not null) frame.BlitRowsFrom(active, 0, 0, active.Height);
                    break;
                case ChromeKind.FixedSidebar:
                    if (Sidebar is not null) frame.BlitRectFrom(Sidebar, 0, 0, 0, 0, Sidebar.Width, ViewHeight);
                    break;
                case ChromeKind.AnimatedRegion:
                    if (AnimRect is { } rect)
                    {
                        var rng = new PbtSplitMix64((ulong)(frameIndex * 1009 + 77) ^ Seed);
                        var boxColor = new Rgb(rng.NextByte(30, 240), rng.NextByte(30, 240), rng.NextByte(30, 240));
                        var stripeColor = new Rgb(rng.NextByte(30, 240), rng.NextByte(30, 240), rng.NextByte(30, 240));
                        for (var py = rect.Y; py < rect.Y + rect.Height; py++)
                        {
                            var vy = py - clamped;
                            if (vy < 0 || vy >= ViewHeight) continue;
                            for (var px = rect.X; px < rect.X + rect.Width; px++)
                            {
                                var stripe = ((px + py + frameIndex * 7) % 12) < 6;
                                frame.SetPixel(px, vy, stripe ? boxColor : stripeColor);
                            }
                        }
                    }
                    break;
            }
            return frame.Bgra;
        }

        public PixelCanvas ExpectedCanvas(int targetHeight)
        {
            var clamped = Math.Min(targetHeight, Page.Height);
            var expected = Page.SliceRows(0, clamped);
            switch (ChromeKind)
            {
                case ChromeKind.FixedHeader:
                case ChromeKind.ShrinkingHeader:
                    if (Header is not null) expected.BlitRowsFrom(Header, 0, 0, Math.Min(Header.Height, clamped));
                    break;
                case ChromeKind.FixedFooter:
                    if (Footer is not null && clamped >= Footer.Height)
                        expected.BlitRowsFrom(Footer, 0, clamped - Footer.Height, Footer.Height);
                    break;
                case ChromeKind.HeaderAndFooter:
                    if (Header is not null) expected.BlitRowsFrom(Header, 0, 0, Math.Min(Header.Height, clamped));
                    if (Footer is not null && clamped >= Footer.Height)
                        expected.BlitRowsFrom(Footer, 0, clamped - Footer.Height, Footer.Height);
                    break;
            }
            return expected;
        }
    }

    private static PixelCanvas BuildArticleCanvas(int width, int height, ulong seed, bool darkTheme, int leftMargin = 8)
    {
        var rng = new PbtSplitMix64(seed);
        var bg = darkTheme ? new Rgb(22, 24, 30) : new Rgb(248, 249, 251);
        var cardBg = darkTheme ? new Rgb(32, 36, 46) : new Rgb(236, 240, 246);
        var divider = darkTheme ? new Rgb(54, 60, 74) : new Rgb(212, 218, 228);
        var canvas = new PixelCanvas(width, height, bg);

        var y = 6;
        var blockIndex = 0;
        var contentWidth = Math.Max(24, width - leftMargin - 8);
        while (y < height - 6)
        {
            var kind = rng.NextInt(10);
            if (kind == 0 && y + 48 < height)
            {
                var h = rng.NextRange(34, 56);
                var cardX = leftMargin + rng.NextRange(0, Math.Max(1, contentWidth / 6));
                var cardW = Math.Max(24, contentWidth - (cardX - leftMargin) - rng.NextRange(0, Math.Min(12, Math.Max(1, contentWidth / 6))));
                var phase = rng.NextInt(500);
                var baseR = darkTheme ? rng.NextRange(40, 130) : rng.NextRange(70, 190);
                var baseG = darkTheme ? rng.NextRange(50, 150) : rng.NextRange(80, 200);
                var baseB = darkTheme ? rng.NextRange(70, 180) : rng.NextRange(90, 215);
                for (var py = 0; py < h && y + py < height; py++)
                for (var px = 0; px < cardW; px++)
                {
                    var r = (byte)((baseR + px * 3 + py * 2 + phase) % 256);
                    var g = (byte)((baseG + py * 5 + (px ^ py) + phase) % 256);
                    var b = (byte)((baseB + px * 2 + py * 4 + phase) % 256);
                    canvas.SetPixel(cardX + px, y + py, new Rgb(r, g, b));
                }
                y += h + rng.NextRange(8, 14);
            }
            else if (kind == 1 && y + 26 < height)
            {
                var accent = darkTheme
                    ? new Rgb(rng.NextByte(110, 230), rng.NextByte(130, 240), rng.NextByte(180, 255))
                    : new Rgb(rng.NextByte(20, 110), rng.NextByte(50, 140), rng.NextByte(130, 220));
                canvas.FillRect(leftMargin, y, 4, 12, accent);
                var minHeading = Math.Min(Math.Max(16, contentWidth / 3), Math.Max(17, contentWidth - 4));
                var maxHeading = Math.Max(minHeading + 1, contentWidth - 4);
                var headingW = rng.NextRange(minHeading, maxHeading);
                var headingInk = darkTheme ? new Rgb(232, 236, 244) : new Rgb(24, 28, 36);
                canvas.DrawTextLine(leftMargin + 8, y + 2, Math.Max(8, headingW - 8), 8, headingInk, blockIndex * 13 + rng.NextInt(97));
                canvas.FillRect(leftMargin, y + 16, contentWidth, 1, divider);
                y += 22;
            }
            else if (kind == 2 && y + 30 < height)
            {
                var h = rng.NextRange(22, 34);
                canvas.FillRect(leftMargin, y, contentWidth, h, cardBg);
                canvas.FillRect(leftMargin, y, 3, h, darkTheme ? new Rgb(120, 170, 255) : new Rgb(48, 108, 210));
                var ink = darkTheme
                    ? new Rgb(rng.NextByte(175, 225), rng.NextByte(180, 230), rng.NextByte(190, 240))
                    : new Rgb(rng.NextByte(40, 85), rng.NextByte(45, 90), rng.NextByte(55, 105));
                var w1 = Math.Max(14, contentWidth - 18 - rng.NextInt(Math.Max(1, Math.Min(20, contentWidth / 3))));
                var p1 = rng.NextInt(300);
                canvas.DrawTextLine(leftMargin + 8, y + 5, w1, 5, ink, p1);
                var w2 = Math.Max(12, contentWidth - 24 - rng.NextInt(Math.Max(1, Math.Min(26, contentWidth / 3))));
                var p2 = rng.NextInt(300);
                canvas.DrawTextLine(leftMargin + 8, y + 14, w2, 5, ink, p2);
                y += h + 7;
            }
            else
            {
                var lineH = rng.NextRange(5, 8);
                var indent = rng.NextInt(5) == 0 ? 10 : 0;
                var maxW = Math.Max(16, contentWidth - indent);
                var lineW = rng.NextRange(Math.Max(12, maxW / 3), maxW + 1);
                var ink = darkTheme
                    ? new Rgb(rng.NextByte(180, 235), rng.NextByte(185, 238), rng.NextByte(195, 245))
                    : new Rgb(rng.NextByte(25, 95), rng.NextByte(28, 98), rng.NextByte(35, 108));
                canvas.DrawTextLine(leftMargin + indent, y, lineW, lineH, ink, blockIndex * 17 + rng.NextInt(251));
                y += lineH + rng.NextRange(5, 10);
            }
            blockIndex++;
        }
        return canvas;
    }

    private static PixelCanvas BuildHeaderCanvas(int width, int height, ulong seed)
    {
        var rng = new PbtSplitMix64(seed);
        var header = new PixelCanvas(width, height, new Rgb(24, 28, 38));
        header.DrawCircle(14, height / 2, Math.Min(6, Math.Max(2, height / 4)), new Rgb(76, 154, 255));
        header.DrawTextLine(26, height / 2 - 3, Math.Min(38, Math.Max(16, width - 86)), 6, new Rgb(236, 240, 248), rng.NextInt(100));
        header.FillRect(width - 54, height / 2 - 5, 28, 10, new Rgb(44, 52, 68));
        header.DrawTextLine(width - 50, height / 2 - 2, 20, 4, new Rgb(170, 182, 200), rng.NextInt(100));
        header.FillRect(width - 20, height / 2 - 5, 12, 10, new Rgb(62, 128, 240));
        header.FillRect(0, height - 2, width, 2, new Rgb(66, 76, 98));
        return header;
    }

    private static PixelCanvas BuildFooterCanvas(int width, int height, bool darkTheme)
    {
        var bg = darkTheme ? new Rgb(28, 32, 42) : new Rgb(238, 241, 246);
        var border = darkTheme ? new Rgb(64, 72, 90) : new Rgb(192, 199, 212);
        var fieldBg = darkTheme ? new Rgb(18, 20, 28) : new Rgb(255, 255, 255);
        var placeholder = darkTheme ? new Rgb(118, 128, 148) : new Rgb(142, 150, 165);
        var bar = new PixelCanvas(width, height, bg);
        bar.FillRect(0, 0, width, 2, border);
        bar.FillRect(8, 7, width - 46, height - 14, border);
        bar.FillRect(9, 8, width - 48, height - 16, fieldBg);
        bar.DrawTextLine(14, height / 2 - 2, Math.Max(20, width - 76), 4, placeholder, 42);
        bar.FillRect(width - 32, 8, 24, height - 16, new Rgb(48, 124, 246));
        bar.DrawTextLine(width - 27, height / 2 - 2, 14, 4, new Rgb(245, 248, 255), 7);
        return bar;
    }

    private static PixelCanvas BuildSidebarCanvas(int width, int height, bool darkTheme, ulong seed)
    {
        var rng = new PbtSplitMix64(seed);
        var bg = darkTheme ? new Rgb(26, 30, 40) : new Rgb(232, 236, 244);
        var border = darkTheme ? new Rgb(56, 64, 80) : new Rgb(196, 204, 218);
        var sidebar = new PixelCanvas(width, height, bg);
        sidebar.FillRect(width - 2, 0, 2, height, border);

        var y = 10;
        var item = 0;
        while (y + 18 < height)
        {
            var iconColor = new Rgb(rng.NextByte(60, 210), rng.NextByte(80, 220), rng.NextByte(100, 240));
            if (width <= 36)
            {
                sidebar.FillRect(6, y, Math.Max(8, width - 14), 12, iconColor);
            }
            else
            {
                if (item == 2)
                    sidebar.FillRect(4, y - 2, width - 10, 16, darkTheme ? new Rgb(45, 58, 86) : new Rgb(208, 222, 246));
                sidebar.DrawCircle(12, y + 6, 4, iconColor);
                var labelInk = darkTheme ? new Rgb(205, 214, 228) : new Rgb(42, 50, 66);
                var labelW = Math.Max(10, width - 38 - rng.NextInt(Math.Max(1, Math.Min(14, width - 40))));
                sidebar.DrawTextLine(20, y + 3, labelW, 5, labelInk, item * 23 + rng.NextInt(40));
                sidebar.FillRect(width - 14, y + 3, 8, 6, darkTheme ? new Rgb(70, 80, 102) : new Rgb(186, 196, 214));
            }
            y += 22;
            item++;
        }
        return sidebar;
    }

    private static PixelCanvas BuildUniformTableCanvas(int width, int height, int rowHeight, ulong seed)
    {
        var rng = new PbtSplitMix64(seed);
        var page = new PixelCanvas(width, height, new Rgb(250, 251, 253));
        var evenBg = new Rgb(250, 251, 253);
        var oddBg = new Rgb(242, 245, 250);
        var grid = new Rgb(216, 222, 232);
        var textInk = new Rgb(42, 48, 62);
        const int col1 = 36;
        var col2 = Math.Min(width - 40, 96);
        var col3 = Math.Min(width - 20, col2 + 28);

        for (var rowIdx = 0; rowIdx * rowHeight < height; rowIdx++)
        {
            var y = rowIdx * rowHeight;
            var h = Math.Min(rowHeight, height - y);
            page.FillRect(0, y, width, h, rowIdx % 2 == 0 ? evenBg : oddBg);
            page.FillRect(0, y + h - 1, width, 1, grid);
            page.FillRect(col1, y, 1, h, grid);
            page.FillRect(col2, y, 1, h, grid);
            page.FillRect(col3, y, 1, h, grid);

            if (h >= 12)
            {
                page.FillRect(6, y + 7, 16, 6, new Rgb(90, 100, 120));
                for (var bit = 0; bit < 6; bit++)
                {
                    if (((rowIdx >> bit) & 1) != 0) page.FillRect(23 + bit * 2, y + 7, 2, 6, new Rgb(42, 68, 128));
                }
                var midW = Math.Max(12, col2 - col1 - 18);
                page.DrawTextLine(col1 + 5, y + 7, midW, 6, textInk, 100);
                var tailW = rng.NextRange(6, 12);
                page.DrawTextLine(col1 + 6 + midW, y + 7, tailW, 6, textInk, rowIdx * 29 + rng.NextInt(113));
                var statusKind = rowIdx % 7 == 0 ? 1 : (rowIdx % 11 == 0 ? 2 : 0);
                var pillColor = statusKind switch
                {
                    0 => new Rgb(62, 152, 104),
                    1 => new Rgb(218, 152, 46),
                    _ => new Rgb(204, 78, 82),
                };
                page.FillRect(col2 + 5, y + 7, 16, 6, pillColor);
                var numW = rng.NextRange(6, 14);
                page.DrawTextLine(col3 + 4, y + 7, numW, 6, new Rgb(55, 65, 85), rowIdx * 37 + rng.NextInt(89));
            }
        }
        return page;
    }

    private static PixelCanvas BuildSparseChatCanvas(int width, int height, ulong seed, bool darkTheme)
    {
        var rng = new PbtSplitMix64(seed);
        var bg = darkTheme ? new Rgb(20, 22, 28) : new Rgb(245, 247, 250);
        var incomingBg = darkTheme ? new Rgb(40, 44, 56) : new Rgb(228, 232, 240);
        var outgoingBg = darkTheme ? new Rgb(36, 92, 180) : new Rgb(56, 132, 246);
        var incomingInk = darkTheme ? new Rgb(224, 230, 240) : new Rgb(34, 40, 52);
        var outgoingInk = new Rgb(244, 248, 255);
        var page = new PixelCanvas(width, height, bg);

        var y = 14;
        var msg = 0;
        while (y + 30 < height)
        {
            var outgoing = (msg % 3 == 1) || (rng.NextInt(2) == 1);
            var lines = rng.NextRange(1, 4);
            var bubbleW = rng.NextRange(40, Math.Max(44, Math.Min(96, width - 34)));
            var bubbleH = 8 + lines * 8;
            var bubbleX = outgoing ? (width - 10 - bubbleW) : 24;
            if (!outgoing)
            {
                var avatar = new Rgb(rng.NextByte(70, 210), rng.NextByte(70, 210), rng.NextByte(90, 220));
                page.DrawCircle(12, y + 8, 6, avatar);
            }
            page.FillRect(bubbleX, y, bubbleW, bubbleH, outgoing ? outgoingBg : incomingBg);
            for (var l = 0; l < lines; l++)
            {
                var lw = Math.Max(14, bubbleW - 12 - rng.NextInt(Math.Max(1, bubbleW / 4)));
                page.DrawTextLine(
                    bubbleX + 6, y + 5 + l * 8, lw, 4,
                    outgoing ? outgoingInk : incomingInk,
                    msg * 31 + l * 17 + rng.NextInt(97));
            }
            y += bubbleH + rng.NextRange(18, 32);
            msg++;
        }
        return page;
    }

    private static PixelCanvas BuildCodeCanvas(int width, int height, ulong seed)
    {
        var rng = new PbtSplitMix64(seed);
        var bg = new Rgb(24, 26, 34);
        var gutterBg = new Rgb(30, 33, 43);
        var gutterBorder = new Rgb(50, 56, 70);
        const int gutterW = 26;
        var page = new PixelCanvas(width, height, bg);
        page.FillRect(0, 0, gutterW, height, gutterBg);
        page.FillRect(gutterW, 0, 1, height, gutterBorder);

        Rgb[] palette =
        [
            new(198, 120, 221),
            new(97, 175, 239),
            new(152, 195, 121),
            new(229, 192, 123),
            new(171, 178, 191),
            new(102, 112, 130),
        ];

        const int lineH = 14;
        for (var line = 0; line * lineH < height - 4; line++)
        {
            var y = line * lineH + 3;
            for (var bit = 0; bit < 7; bit++)
            {
                if ((((line + 1) >> bit) & 1) != 0)
                    page.FillRect(4 + bit * 3, y + 1, 2, 6, new Rgb(118, 128, 150));
            }
            if (line % 9 != 8)
            {
                var indent = rng.NextInt(4) * 8;
                var x = gutterW + 6 + indent;
                var tokens = rng.NextRange(2, 6);
                for (var t = 0; t < tokens; t++)
                {
                    if (x + 10 >= width - 6) break;
                    var tokenW = rng.NextRange(8, Math.Min(34, width - 6 - x + 1));
                    var color = palette[rng.NextInt(palette.Length)];
                    page.DrawTextLine(x, y + 1, tokenW, 6, color, line * 41 + t * 13 + rng.NextInt(61));
                    x += tokenW + 5;
                }
            }
        }
        return page;
    }

    private static SyntheticPage GenerateSyntheticPage(ulong seed, ref PbtSplitMix64 rng)
    {
        int[] widths = [128, 160, 192];
        int[] viewHeights = [200, 240, 280];
        var width = widths[rng.NextInt(widths.Length)];
        var viewHeight = viewHeights[rng.NextInt(viewHeights.Length)];
        var maxOffset = rng.NextRange(viewHeight * 2, viewHeight * 4);
        var pageHeight = maxOffset + viewHeight;

        var chromeKind = (ChromeKind)rng.NextInt(8);
        var contentKind = chromeKind == ChromeKind.FixedSidebar
            ? (rng.NextBool() ? ContentKind.ArticleLight : ContentKind.ArticleDark)
            : (ContentKind)rng.NextInt(6);

        var darkTheme = contentKind is ContentKind.ArticleDark or ContentKind.CodeDark;
        PixelCanvas? header = null;
        PixelCanvas? shortHeader = null;
        PixelCanvas? footer = null;
        PixelCanvas? sidebar = null;
        var thresholdOffset = 0;
        PixelRect? animRect = null;
        var compareStartX = 0;

        int leftMargin;
        if (chromeKind == ChromeKind.FixedSidebar)
        {
            var sw = rng.NextRange(24, width / 2 + 1);
            sidebar = BuildSidebarCanvas(sw, viewHeight, rng.NextBool(), unchecked(seed + 11));
            compareStartX = sw;
            leftMargin = sw + 6;
        }
        else
        {
            leftMargin = 8;
        }

        PixelCanvas page;
        switch (contentKind)
        {
            case ContentKind.ArticleLight:
                page = BuildArticleCanvas(width, pageHeight, unchecked(seed + 101), darkTheme: false, leftMargin);
                break;
            case ContentKind.ArticleDark:
                page = BuildArticleCanvas(width, pageHeight, unchecked(seed + 101), darkTheme: true, leftMargin);
                break;
            case ContentKind.UniformTable:
                page = BuildUniformTableCanvas(width, pageHeight, rng.NextRange(20, 26), unchecked(seed + 101));
                break;
            case ContentKind.SparseChat:
                page = BuildSparseChatCanvas(width, pageHeight, unchecked(seed + 101), rng.NextBool());
                break;
            case ContentKind.CodeDark:
                page = BuildCodeCanvas(width, pageHeight, unchecked(seed + 101));
                break;
            default:
            {
                var p = BuildArticleCanvas(width, pageHeight, unchecked(seed + 101), darkTheme: false, leftMargin);
                var blankH = rng.NextRange(viewHeight / 3, viewHeight / 2);
                var blankStart = rng.NextRange(viewHeight / 2, Math.Max(viewHeight / 2 + 1, maxOffset - blankH));
                p.FillRect(0, blankStart, width, blankH, new Rgb(248, 249, 251));
                page = p;
                break;
            }
        }

        switch (chromeKind)
        {
            case ChromeKind.FixedHeader:
            {
                var hh = rng.NextRange(24, Math.Min(46, viewHeight / 5));
                header = BuildHeaderCanvas(width, hh, unchecked(seed + 202));
                break;
            }
            case ChromeKind.FixedFooter:
            {
                var fh = rng.NextRange(24, Math.Min(42, viewHeight / 5));
                footer = BuildFooterCanvas(width, fh, darkTheme);
                break;
            }
            case ChromeKind.HeaderAndFooter:
            {
                var hh = rng.NextRange(24, 34);
                var fh = rng.NextRange(24, 34);
                header = BuildHeaderCanvas(width, hh, unchecked(seed + 202));
                footer = BuildFooterCanvas(width, fh, darkTheme);
                break;
            }
            case ChromeKind.DelayedStickyHeader:
            {
                var hh = rng.NextRange(24, 32);
                thresholdOffset = rng.NextRange(40, 100);
                var nav = BuildHeaderCanvas(width, hh, unchecked(seed + 202));
                page.BlitRowsFrom(nav, 0, thresholdOffset, hh);
                header = nav;
                break;
            }
            case ChromeKind.ShrinkingHeader:
            {
                var tallH = rng.NextRange(40, 48);
                var shortH = rng.NextRange(20, 26);
                thresholdOffset = rng.NextRange(30, 75);
                header = BuildHeaderCanvas(width, tallH, unchecked(seed + 202));
                shortHeader = BuildHeaderCanvas(width, shortH, unchecked(seed + 303));
                break;
            }
            case ChromeKind.AnimatedRegion:
            {
                var aw = Math.Min(44, width / 3);
                var ah = Math.Min(56, viewHeight / 4);
                var ax = width - aw - 8;
                var ay = rng.NextRange(viewHeight / 2, Math.Max(viewHeight / 2 + 1, maxOffset));
                animRect = new PixelRect(ax, ay, aw, ah);
                break;
            }
        }

        var useTightLimit = rng.NextInt(4) == 0;
        var maxOutputHeight = useTightLimit
            ? viewHeight + rng.NextRange(160, Math.Max(161, maxOffset - 40))
            : ScrollingCapturePolicy.MaxOutputHeight;

        return new SyntheticPage
        {
            Seed = seed,
            Width = width,
            ViewHeight = viewHeight,
            MaxOffset = maxOffset,
            MaxOutputHeight = maxOutputHeight,
            ContentKind = contentKind,
            ChromeKind = chromeKind,
            Page = page,
            Header = header,
            ShortHeader = shortHeader,
            Footer = footer,
            Sidebar = sidebar,
            ThresholdOffset = thresholdOffset,
            AnimRect = animRect,
            CompareStartX = compareStartX,
        };
    }

    private readonly record struct StitchCommand(bool IsPreview, int Offset = 0)
    {
        public static StitchCommand Feed(int offset) => new(false, offset);
        public static StitchCommand Preview => new(true);
        public override string ToString() => IsPreview ? "preview()" : $"feed(offset={Offset})";
    }

    private static List<StitchCommand> GenerateScrollTrace(SyntheticPage page, bool allowJumps, ref PbtSplitMix64 rng)
    {
        var commands = new List<StitchCommand> { StitchCommand.Feed(0) };
        var currentOffset = 0;
        var anchorEstimate = 0;
        var safeMaxStep = Math.Max(16, (page.ViewHeight - (page.Header?.Height ?? 0) - (page.Footer?.Height ?? 0)) * 45 / 100);
        var steps = rng.NextRange(24, 40);

        for (var i = 0; i < steps; i++)
        {
            var roll = rng.NextInt(20);
            if (roll == 0)
            {
                commands.Add(StitchCommand.Preview);
                continue;
            }
            if (roll <= 2)
            {
                commands.Add(StitchCommand.Feed(currentOffset));
            }
            else if (roll <= 5)
            {
                currentOffset = Math.Min(page.MaxOffset, currentOffset + rng.NextRange(1, 6));
                commands.Add(StitchCommand.Feed(currentOffset));
                if (currentOffset <= anchorEstimate + safeMaxStep)
                    anchorEstimate = Math.Max(anchorEstimate, currentOffset);
            }
            else if (roll <= 11)
            {
                var delta = rng.NextRange(8, safeMaxStep + 1);
                currentOffset = Math.Min(page.MaxOffset, currentOffset + delta);
                commands.Add(StitchCommand.Feed(currentOffset));
                if (currentOffset <= anchorEstimate + safeMaxStep)
                    anchorEstimate = Math.Max(anchorEstimate, currentOffset);
            }
            else if (roll <= 14)
            {
                var maxUp = allowJumps ? Math.Max(11, page.ViewHeight * 70 / 100) : safeMaxStep;
                var delta = rng.NextRange(10, Math.Max(11, maxUp + 1));
                currentOffset = Math.Max(0, currentOffset - delta);
                commands.Add(StitchCommand.Feed(currentOffset));
            }
            else if (roll <= 16 && allowJumps)
            {
                var jump = rng.NextRange(page.ViewHeight + 20, page.ViewHeight * 15 / 10 + 30);
                currentOffset = Math.Min(page.MaxOffset, Math.Max(currentOffset, anchorEstimate) + jump);
                commands.Add(StitchCommand.Feed(currentOffset));
            }
            else
            {
                var delta = rng.NextRange(-24, safeMaxStep + 1);
                currentOffset = Math.Clamp(anchorEstimate + delta, 0, page.MaxOffset);
                commands.Add(StitchCommand.Feed(currentOffset));
                if (currentOffset > anchorEstimate)
                    anchorEstimate = currentOffset;
            }
        }
        return commands;
    }

    private enum NoJumpExpectation
    {
        JumpsAllowed,
        Strict,
        KnownConservativeGap,
        KnownAnimatedStall,
    }

    private static (string? Failure, ulong Digest) EvaluateStitchTrace(
        SyntheticPage page,
        List<StitchCommand> commands,
        NoJumpExpectation expectation,
        bool checkKnownStillReproduces = false)
    {
        using var session = new ScrollingCaptureSession(page.Width, page.ViewHeight, page.MaxOutputHeight);
        var trace = new List<string>(commands.Count);
        var frameIndex = 0;
        var atLimit = false;
        var digest = 14695981039346656037UL;
        var sawCoverageGap = false;
        var maxVisitedOffset = 0;

        void Mix(int value)
        {
            unchecked
            {
                digest ^= (ulong)(long)value;
                digest *= 1099511628211UL;
            }
        }

        (string?, ulong) Fail(string reason) =>
            ($"[{page.Summary}]\n{reason}\nTrace:\n{string.Join('\n', trace)}", digest);

        for (var stepIdx = 0; stepIdx < commands.Count; stepIdx++)
        {
            var cmd = commands[stepIdx];
            if (cmd.IsPreview)
            {
                var preview = session.Preview();
                if (preview.Width <= 0 || preview.Height <= 0 || preview.Pixels.Length != preview.Width * preview.Height * 4)
                    return Fail($"步 #{stepIdx}: Preview 尺寸非法 {preview.Width}x{preview.Height}");
                trace.Add($"  #{stepIdx}: preview() ok (h={session.Height})");
                continue;
            }

            var prevHeight = session.Height;
            var prevStrips = session.Strips;
            var prevGap = session.CoverageGap;
            var wasAtLimit = atLimit;
            var anchorBefore = prevStrips > 0 ? prevHeight - page.ViewHeight : -1;

            var frame = page.RenderViewport(cmd.Offset, frameIndex++);
            var step = session.Accept(frame);
            if (step == ScrollingStep.Limit) atLimit = true;
            if (step == ScrollingStep.CoverageGap || session.CoverageGap) sawCoverageGap = true;
            maxVisitedOffset = Math.Max(maxVisitedOffset, cmd.Offset);

            var stepCode = step switch
            {
                ScrollingStep.Waiting => 0,
                ScrollingStep.Kept => 1,
                ScrollingStep.CoverageGap => 2,
                ScrollingStep.GapCleared => 3,
                ScrollingStep.Limit => 4,
                _ => -1,
            };
            Mix(stepCode);
            Mix(session.Height);
            Mix(session.Strips);
            Mix(session.CoverageGap ? 1 : 0);

            trace.Add(
                $"  #{stepIdx}: feed(offset={cmd.Offset}) -> {step} | h:{prevHeight}->{session.Height}, strips:{prevStrips}->{session.Strips}, gap:{prevGap}->{session.CoverageGap}, trunc={session.Truncated}");

            if (session.Height < prevHeight)
                return Fail($"步 #{stepIdx}: Height 倒退 {prevHeight}->{session.Height}");
            if (session.Height > page.MaxOutputHeight)
                return Fail($"步 #{stepIdx}: Height={session.Height} 超过 MaxOutputHeight={page.MaxOutputHeight}");
            if (session.Strips < prevStrips)
                return Fail($"步 #{stepIdx}: Strips 倒退 {prevStrips}->{session.Strips}");

            if (wasAtLimit)
            {
                if (step != ScrollingStep.Waiting || session.Height != prevHeight || session.Strips != prevStrips || session.CoverageGap != prevGap)
                    return Fail($"步 #{stepIdx}: 达到 Limit 后状态继续变动 step={step}");
                continue;
            }

            switch (step)
            {
                case ScrollingStep.Kept:
                    if (session.Height <= prevHeight || session.Strips != prevStrips + 1 || session.CoverageGap)
                        return Fail($"步 #{stepIdx}: 返回 Kept 但高度/段数/缺口状态违背契约");
                    break;
                case ScrollingStep.Limit:
                    var hitHeight = session.Height >= page.MaxOutputHeight;
                    var hitStrips = session.Strips >= ScrollingCapturePolicy.MaxStrips;
                    if ((!hitHeight && !hitStrips) || session.CoverageGap)
                        return Fail($"步 #{stepIdx}: 返回 Limit 但未触及上限或仍带缺口");
                    break;
                case ScrollingStep.CoverageGap:
                    if (prevGap || !session.CoverageGap || session.Height != prevHeight || session.Strips != prevStrips)
                        return Fail($"步 #{stepIdx}: 返回 CoverageGap 但状态转移违背契约");
                    break;
                case ScrollingStep.GapCleared:
                    if (!prevGap || session.CoverageGap || session.Height != prevHeight || session.Strips != prevStrips)
                        return Fail($"步 #{stepIdx}: 返回 GapCleared 但状态转移违背契约");
                    break;
                case ScrollingStep.Waiting:
                    if (session.Height != prevHeight || session.Strips != prevStrips || session.CoverageGap != prevGap)
                        return Fail($"步 #{stepIdx}: 返回 Waiting 但状态发生变动");
                    break;
            }

            if (prevStrips > 0 && cmd.Offset <= anchorBefore && session.Height > prevHeight)
                return Fail($"步 #{stepIdx}: offset={cmd.Offset} <= 当前锚点 {anchorBefore}，回滚不应增加高度 ({prevHeight}->{session.Height})");
        }

        var composed = session.Compose(out var composedHeight);
        Mix(composedHeight);
        Mix(session.Truncated ? 1 : 0);

        if (composedHeight != session.Height)
            return Fail($"Compose() 实际高度({composedHeight}) != session.Height({session.Height})");

        var expected = page.ExpectedCanvas(composedHeight);
        var mismatch = FirstRowMismatch(composed, expected.Bgra, page.Width, composedHeight, page.CompareStartX, page.AnimRect);
        if (mismatch is { } badY)
        {
            var sourceRow = FindMatchingRow(composed, badY, page.Page.Bgra, page.Page.Height, page.Width, page.CompareStartX, page.AnimRect);
            var detail = sourceRow is { } sr
                ? (sr - badY > 0 ? $"跳过/漏了 {sr - badY} 行（对应原页 y={sr}）" : $"重复/多了 {badY - sr} 行（对应原页 y={sr}）")
                : "在原页面中找不到匹配行（可能混入固定顶栏/底栏或错拼）";
            return Fail($"终态像素校验失败（高度={composedHeight}）：首个不匹配行 y={badY}，{detail}");
        }

        if (expectation != NoJumpExpectation.JumpsAllowed && !atLimit)
        {
            var minExpected = Math.Min(
                page.MaxOutputHeight,
                maxVisitedOffset + page.ViewHeight - (ScrollingCapturePolicy.MinimumNovelRows(page.ViewHeight) - 1));
            var hasFinalGap = session.CoverageGap;
            var lostProgress = composedHeight < minExpected;
            switch (expectation)
            {
                case NoJumpExpectation.Strict:
                    if (hasFinalGap)
                        return Fail("纯安全重叠滚动结束时仍残留未消除的 CoverageGap");
                    if (lostProgress)
                        return Fail($"纯安全重叠滚动中静默丢失进度：actual={composedHeight} < expected>={minExpected}");
                    if (sawCoverageGap)
                        return Fail("纯安全重叠滚动中意外触发了 CoverageGap");
                    break;
                case NoJumpExpectation.KnownConservativeGap:
                    if (hasFinalGap)
                        return Fail("已知保守缺口种子结束时未自愈，仍残留 CoverageGap");
                    if (lostProgress)
                        return Fail($"已知保守缺口种子丢失了进度：actual={composedHeight} < expected>={minExpected}");
                    if (checkKnownStillReproduces && !sawCoverageGap)
                        return Fail("已知保守缺口种子已不再触发 CoverageGap，请从 KnownConservativeGapSeeds 中移除");
                    break;
                case NoJumpExpectation.KnownAnimatedStall:
                    if (checkKnownStillReproduces && !sawCoverageGap && !hasFinalGap && !lostProgress)
                        return Fail("已知动画停滞种子已恢复正常，请从 KnownAnimatedStallSeeds 中移除");
                    break;
            }
        }

        return (null, digest);
    }

    private static int? FirstRowMismatch(byte[] actual, byte[] expected, int width, int height, int startX, PixelRect? ignoredMask)
    {
        for (var y = 0; y < height; y++)
        {
            if (!RowsEqual(actual, y, expected, y, width, startX, ignoredMask)) return y;
        }
        return null;
    }

    private static int? FindMatchingRow(byte[] actual, int actualY, byte[] expected, int expectedHeight, int width, int startX, PixelRect? ignoredMask)
    {
        for (var ey = 0; ey < expectedHeight; ey++)
        {
            if (RowsEqual(actual, actualY, expected, ey, width, startX, ignoredMask)) return ey;
        }
        return null;
    }

    private static bool RowsEqual(byte[] actual, int ay, byte[] expected, int ey, int width, int startX, PixelRect? ignoredMask)
    {
        var aBase = ay * width * 4;
        var eBase = ey * width * 4;
        for (var x = startX; x < width; x++)
        {
            if (ignoredMask is { } mask && mask.Contains(x, ay)) continue;
            var ai = aBase + x * 4;
            var ei = eBase + x * 4;
            if (actual[ai] != expected[ei] || actual[ai + 1] != expected[ei + 1] || actual[ai + 2] != expected[ei + 2])
                return false;
        }
        return true;
    }

    [Fact]
    public void StitcherStateMachineProperties_HoldAcrossRandomPagesAndScrollTraces()
    {
        var trials = CustomTrials ?? DefaultStitcherTrials;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xC070_0001UL + (ulong)i).ToArray();
        var combinedDigest = 14695981039346656037UL;
        var auditFailures = new List<string>();

        for (var index = 0; index < seeds.Length; index++)
        {
            var seed = seeds[index];
            var rng = new PbtSplitMix64(seed);
            var page = GenerateSyntheticPage(seed, ref rng);
            var allowJumps = (seed & 1UL) == 0UL;
            var expectation = allowJumps
                ? NoJumpExpectation.JumpsAllowed
                : StrictKnown
                    ? NoJumpExpectation.Strict
                    : KnownAnimatedStallSeeds.Contains(seed)
                        ? NoJumpExpectation.KnownAnimatedStall
                        : KnownConservativeGapSeeds.Contains(seed)
                            ? NoJumpExpectation.KnownConservativeGap
                            : NoJumpExpectation.Strict;
            var commands = GenerateScrollTrace(page, allowJumps, ref rng);
            var (failure, digest) = EvaluateStitchTrace(
                page,
                commands,
                expectation,
                checkKnownStillReproduces: !AuditAll && !StrictKnown);
            unchecked
            {
                combinedDigest ^= digest;
                combinedDigest *= 1099511628211UL;
            }

            if (failure is not null)
            {
                if (AuditAll)
                {
                    var lines = failure.Split('\n');
                    var headline = string.Join(" | ", lines.Take(2));
                    auditFailures.Add($"seed={seed} allowJumps={allowJumps}: {headline}");
                    continue;
                }
                var safeMaxStep = Math.Max(16, (page.ViewHeight - (page.Header?.Height ?? 0) - (page.Footer?.Height ?? 0)) * 45 / 100);
                bool PreservesNoJumpPrecondition(List<StitchCommand> seq)
                {
                    if (allowJumps) return true;
                    var maxAnchor = 0;
                    var prev = 0;
                    foreach (var c in seq)
                    {
                        if (c.IsPreview) continue;
                        if (c.Offset > maxAnchor + safeMaxStep) return false;
                        if (c.Offset < prev && (prev - c.Offset) > safeMaxStep && (maxAnchor - c.Offset) > safeMaxStep) return false;
                        if (c.Offset > maxAnchor) maxAnchor = c.Offset;
                        prev = c.Offset;
                    }
                    return true;
                }

                var tail = commands.GetRange(1, commands.Count - 1);
                var (minimalTail, reason) = PbtShrink.Run(tail, failure, 1, candidateTail =>
                {
                    var full = new List<StitchCommand>(candidateTail.Count + 1) { StitchCommand.Feed(0) };
                    full.AddRange(candidateTail);
                    if (!PreservesNoJumpPrecondition(full)) return null;
                    return EvaluateStitchTrace(page, full, expectation, checkKnownStillReproduces: false).Failure;
                }, maxAttempts: 48);
                Assert.Fail($"[StitcherStateMachine PBT] seed={seed} allowJumps={allowJumps} 失败 (从 {commands.Count} 步缩减到 {minimalTail.Count + 1} 步):\n{reason}");
            }
        }

        output.WriteLine($"SCROLLING_PBT_STITCH_DIGEST {combinedDigest:x16}");
        if (auditFailures.Count > 0)
            Assert.Fail($"[StitcherStateMachine PBT AUDIT] {auditFailures.Count}/{seeds.Length} failed (digest={combinedDigest:x16}):\n{string.Join('\n', auditFailures)}");
        if (CustomSeed is null && CustomTrials is null && !AuditAll && !StrictKnown && ExpectedDefaultStitchDigest != 0UL)
            Assert.Equal(ExpectedDefaultStitchDigest, combinedDigest);
    }

    // MARK: - 4. Integrated Session (Session + AutoScrollStateMachine) Properties

    private enum SessionActionKind
    {
        ToggleAutoScroll,
        PulseTick,
        ManualScroll,
        JumpGap,
        RecoverOverlap,
        UserInterrupt,
    }

    private readonly record struct SessionAction(SessionActionKind Kind, int Delta = 0)
    {
        public override string ToString() => Kind switch
        {
            SessionActionKind.ManualScroll => $"ManualScroll({Delta})",
            SessionActionKind.RecoverOverlap => $"RecoverOverlap({Delta})",
            _ => Kind.ToString(),
        };
    }

    private static (string? Failure, ulong Digest) EvaluateIntegratedSession(
        SyntheticPage page,
        List<SessionAction> actions)
    {
        using var session = new ScrollingCaptureSession(page.Width, page.ViewHeight, page.MaxOutputHeight);
        var auto = new ScrollingAutoScrollStateMachine(maxStallPulses: 3);
        var offset = 0;
        var frameIndex = 0;
        var trace = new List<string>(actions.Count + 2);
        var digest = 14695981039346656037UL;

        void Mix(int value)
        {
            unchecked
            {
                digest ^= (ulong)(long)value;
                digest *= 1099511628211UL;
            }
        }

        void FeedCurrentFrame(string label)
        {
            var step = session.Accept(page.RenderViewport(offset, frameIndex++));
            if (step is ScrollingStep.Kept or ScrollingStep.Limit)
                auto.RecordStripProgress(session.Strips);
            if (step == ScrollingStep.Limit)
                _ = auto.RecordLimitReached();
            else if (session.CoverageGap)
                _ = auto.RecordCoverageGap(true);
            else if (step == ScrollingStep.GapCleared)
                _ = auto.RecordCoverageGap(false);

            Mix(session.Height);
            Mix(session.Strips);
            Mix(session.CoverageGap ? 1 : 0);
            Mix(auto.IsRunning ? 1 : 0);
            trace.Add(
                $"  {label}@offset={offset} -> stitch={step}, strips={session.Strips}, accGap={session.CoverageGap} | auto={auto.State}, autoGap={auto.HasUnresolvedGap}");
        }

        FeedCurrentFrame("init");

        for (var idx = 0; idx < actions.Count; idx++)
        {
            var action = actions[idx];
            switch (action.Kind)
            {
                case SessionActionKind.ToggleAutoScroll:
                    var toggleAct = auto.Toggle();
                    trace.Add($"  #{idx}: ToggleAutoScroll -> {toggleAct} | auto={auto.State}, autoGap={auto.HasUnresolvedGap}");
                    break;
                case SessionActionKind.PulseTick:
                    var pulseAct = auto.RecordPulseTick();
                    trace.Add($"  #{idx}: PulseTick -> {pulseAct} | auto={auto.State}, stall={auto.StallPulseCount}");
                    if (pulseAct == ScrollingAutoScrollAction.InjectPulse)
                    {
                        var step = ScrollingAutoScrollPolicy.MacOSPixelStep(page.ViewHeight);
                        offset = Math.Min(page.MaxOffset, offset + step);
                        FeedCurrentFrame($"#{idx}.pulseFrame");
                    }
                    break;
                case SessionActionKind.ManualScroll:
                    _ = auto.RecordUserInterruption();
                    offset = Math.Clamp(offset + action.Delta, 0, page.MaxOffset);
                    FeedCurrentFrame($"#{idx}.manual({action.Delta})");
                    break;
                case SessionActionKind.JumpGap:
                    var anchorJump = Math.Max(0, session.Height - page.ViewHeight);
                    offset = Math.Min(page.MaxOffset, anchorJump + page.ViewHeight + 60);
                    FeedCurrentFrame($"#{idx}.jumpGap");
                    break;
                case SessionActionKind.RecoverOverlap:
                    var anchorRec = Math.Max(0, session.Height - page.ViewHeight);
                    offset = Math.Clamp(anchorRec + action.Delta, 0, page.MaxOffset);
                    FeedCurrentFrame($"#{idx}.recover({action.Delta})");
                    break;
                case SessionActionKind.UserInterrupt:
                    var intAct = auto.RecordUserInterruption();
                    trace.Add($"  #{idx}: UserInterrupt -> {intAct} | auto={auto.State}");
                    break;
            }

            (string?, ulong) Fail(string reason) => ($"[{page.Summary}]\n{reason}\nTrace:\n{string.Join('\n', trace)}", digest);

            if (session.CoverageGap && auto.IsRunning)
                return Fail($"步 #{idx}: 拼接器存在 CoverageGap 但自动滚动仍在运行");
            if (!session.CoverageGap && auto.State == ScrollingAutoScrollState.PausedByGap)
                return Fail($"步 #{idx}: 拼接器缺口已消除(CoverageGap=false)，但自动滚动仍卡在 PausedByGap");
            if (session.CoverageGap != auto.HasUnresolvedGap)
                return Fail($"步 #{idx}: 缺口状态脱节 session.CoverageGap={session.CoverageGap} != auto.HasUnresolvedGap={auto.HasUnresolvedGap}");
            if (session.Height >= page.MaxOutputHeight && auto.IsRunning)
                return Fail($"步 #{idx}: 拼接器已达上限但自动滚动仍在运行");
        }

        var composed = session.Compose(out var composedHeight);
        var expected = page.ExpectedCanvas(composedHeight);
        if (FirstRowMismatch(composed, expected.Bgra, page.Width, composedHeight, page.CompareStartX, page.AnimRect) is { } badY)
            return ($"[{page.Summary}]\n会话终态像素校验失败（高度={composedHeight}）：首个不匹配行 y={badY}\nTrace:\n{string.Join('\n', trace)}", digest);
        return (null, digest);
    }

    [Fact]
    public void IntegratedSessionProperties_HoldAcrossRandomInteractions()
    {
        var trials = CustomTrials ?? DefaultSessionTrials;
        var seeds = CustomSeed is { } s ? new[] { s } : Enumerable.Range(0, trials).Select(i => 0xD070_0001UL + (ulong)i).ToArray();
        var seen = new Dictionary<string, (int Count, string Example)>();
        var combinedDigest = 14695981039346656037UL;

        foreach (var seed in seeds)
        {
            var rng = new PbtSplitMix64(seed);
            var page = GenerateSyntheticPage(seed, ref rng);
            var count = rng.NextRange(18, 32);
            var actions = new List<SessionAction>(count);
            for (var i = 0; i < count; i++)
            {
                actions.Add(rng.NextInt(12) switch
                {
                    <= 1 => new SessionAction(SessionActionKind.ToggleAutoScroll),
                    <= 5 => new SessionAction(SessionActionKind.PulseTick),
                    <= 7 => new SessionAction(SessionActionKind.ManualScroll, rng.NextRange(-60, 80)),
                    8 => new SessionAction(SessionActionKind.JumpGap),
                    <= 10 => new SessionAction(SessionActionKind.RecoverOverlap, rng.NextRange(-20, 60)),
                    _ => new SessionAction(SessionActionKind.UserInterrupt),
                });
            }

            var (raw, digest) = EvaluateIntegratedSession(page, actions);
            unchecked
            {
                combinedDigest ^= digest;
                combinedDigest *= 1099511628211UL;
            }
            if (raw is not null)
            {
                if (!AuditAll)
                {
                    var (minimal, reason) = PbtShrink.Run(actions, raw, 1, c => EvaluateIntegratedSession(page, c).Failure);
                    Assert.Fail($"[IntegratedSession PBT] seed={seed} 失败 (从 {actions.Count} 步缩减到 {minimal.Count} 步):\n{reason}");
                }
                var lines = raw.Split('\n');
                var key = lines.Length >= 2 ? lines[1] : lines[0];
                if (seen.TryGetValue(key, out var entry))
                {
                    seen[key] = (entry.Count + 1, entry.Example);
                }
                else
                {
                    var (minimal, reason) = PbtShrink.Run(actions, raw, 1, c => EvaluateIntegratedSession(page, c).Failure);
                    seen[key] = (1, $"seed={seed} ({actions.Count}->{minimal.Count} 步):\n{reason}");
                }
            }
        }

        output.WriteLine($"SCROLLING_PBT_SESSION_DIGEST {combinedDigest:x16}");
        if (seen.Count > 0)
        {
            var report = string.Join("\n\n", seen.OrderByDescending(kv => kv.Value.Count).Select(kv => $"[{kv.Value.Count}/{seeds.Length} seeds] {kv.Value.Example}"));
            Assert.Fail($"[IntegratedSession PBT AUDIT]\n{report}");
        }
        if (CustomSeed is null && CustomTrials is null && !AuditAll && ExpectedDefaultSessionDigest != 0UL)
            Assert.Equal(ExpectedDefaultSessionDigest, combinedDigest);
    }

    /// <summary>锁定由压力 PBT 与变异测试发现的高价值真实反例，避免默认轮数下调或后续重构回退。</summary>
    [Fact]
    public void FixedRegressionSeeds_StayGreen()
    {
        foreach (var seed in new[]
        {
            3_228_565_555UL, 3_228_565_993UL, 3_497_001_248UL,
            3_228_565_561UL, 3_228_565_581UL, 3_228_565_759UL,
            3_228_565_609UL,
        })
        {
            var rng = new PbtSplitMix64(seed);
            var page = GenerateSyntheticPage(seed, ref rng);
            var allowJumps = (seed & 1UL) == 0UL;
            var commands = GenerateScrollTrace(page, allowJumps, ref rng);
            var (failure, _) = EvaluateStitchTrace(page, commands, allowJumps ? NoJumpExpectation.JumpsAllowed : NoJumpExpectation.Strict);
            if (failure is not null)
                Assert.Fail($"[FixedRegression Stitcher seed={seed}]\n{failure}");
        }

        foreach (var (seed, limit) in new[] { (3_228_565_506UL, 281), (3_228_565_559UL, 431) })
        {
            var rng = new PbtSplitMix64(seed);
            var page = GenerateSyntheticPage(seed, ref rng);
            page.MaxOutputHeight = limit;
            var commands = GenerateScrollTrace(page, allowJumps: false, ref rng);
            var (failure, _) = EvaluateStitchTrace(page, commands, NoJumpExpectation.Strict);
            if (failure is not null)
                Assert.Fail($"[FixedRegression Truncation seed={seed} maxOutputHeight={limit}]\n{failure}");
        }

        foreach (var seed in new[] { 3_497_000_992UL, 3_497_001_248UL })
        {
            var rng = new PbtSplitMix64(seed);
            var page = GenerateSyntheticPage(seed, ref rng);
            var count = rng.NextRange(18, 32);
            var actions = new List<SessionAction>(count);
            for (var i = 0; i < count; i++)
            {
                actions.Add(rng.NextInt(12) switch
                {
                    <= 1 => new SessionAction(SessionActionKind.ToggleAutoScroll),
                    <= 5 => new SessionAction(SessionActionKind.PulseTick),
                    <= 7 => new SessionAction(SessionActionKind.ManualScroll, rng.NextRange(-60, 80)),
                    8 => new SessionAction(SessionActionKind.JumpGap),
                    <= 10 => new SessionAction(SessionActionKind.RecoverOverlap, rng.NextRange(-20, 60)),
                    _ => new SessionAction(SessionActionKind.UserInterrupt),
                });
            }
            var (failure, _) = EvaluateIntegratedSession(page, actions);
            if (failure is not null)
                Assert.Fail($"[FixedRegression Session seed={seed}]\n{failure}");
        }
    }
}
