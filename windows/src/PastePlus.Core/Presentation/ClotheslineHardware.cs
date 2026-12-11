using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using PastePlus.Core.Settings;

namespace PastePlus.Core.Presentation;

/// <summary>晾衣架横杆的 5 套主题物理材质（与 macOS <c>ThemeClotheslineRailStyle</c> 一一对应）。</summary>
public enum ClotheslineRailStyle
{
    /// <summary>默认现代：拉丝金属杆。</summary>
    BrushedMetal,
    /// <summary>流光玻璃：发光玻璃灯管。</summary>
    GlassTube,
    /// <summary>赛博朋克：战术导轨。</summary>
    CyberTrack,
    /// <summary>像素背包：像素铁链。</summary>
    PixelChain,
    /// <summary>粗野主义：工业工字钢。</summary>
    BrutalBeam,
}

/// <summary>晾衣架悬挂件的 5 套主题物理形态（与 macOS <c>ThemeClotheslineFastenerStyle</c> 一一对应）。</summary>
public enum ClotheslineFastenerStyle
{
    /// <summary>默认现代：编织绳结 + 金属鸡眼孔。</summary>
    KnottedCord,
    /// <summary>流光玻璃：顶角双细微光吊线。</summary>
    DualCables,
    /// <summary>赛博朋克：战术织带 + 倒角快拆卡扣。</summary>
    TacticalLanyard,
    /// <summary>像素背包：8-bit 铁环挂钩。</summary>
    PixelHook,
    /// <summary>粗野主义：工业大帽图钉。</summary>
    BrutalTack,
}

/// <summary>晾衣架硬件几何常量与主题形态映射（与 macOS <c>PanelDesign.Clothesline</c> 对齐）。</summary>
public static class ClotheslineHardware
{
    /// <summary>悬链模式下为横杆下垂、卡片阴影与悬停放大预留的底部余量（DIP，对齐 macOS 0.25.0 48pt）。</summary>
    public const double CatenaryShadowAllowance = 48.0;

    /// <summary>悬链模式下晾衣架滚动区总高度（DIP）。保留 <see cref="ClotheslineLayout.RailHeight"/> 不变以兼容旧几何断言。</summary>
    public const double CatenaryRailHeight = ClotheslineLayout.CardTop + ClotheslineLayout.CardHeight + CatenaryShadowAllowance;

    /// <summary>横杆中心线距横杆区顶部的距离（DIP，固定为 13）。</summary>
    public const double RodCenterY = ClotheslineLayout.RodInset + ClotheslineLayout.RodThickness * 0.5;

    /// <summary>悬挂件画布顶端高出横杆中线的距离（DIP，canvasY = 10 对应横杆中线 y = 0）。</summary>
    public const double FastenerOverhang = 10.0;

    /// <summary>悬挂件内容画布宽度（DIP，与卡片等宽）。</summary>
    public const double FastenerCanvasWidth = ClotheslineLayout.CardWidth;

    /// <summary>悬挂件内容画布高度（DIP，覆盖横杆上沿到卡片顶部穿孔/卡扣区）。</summary>
    public const double FastenerCanvasHeight = 42.0;

    /// <summary>悬挂件位图四边阴影出血余量（DIP，对齐 macOS <c>ClotheslineFastenerImageCache.shadowBleed</c>）。</summary>
    public const double FastenerShadowBleed = 4.0;

    /// <summary>含阴影出血后的悬挂件位图逻辑宽度（DIP）。</summary>
    public const double FastenerBitmapWidthDip = FastenerCanvasWidth + FastenerShadowBleed * 2.0;

    /// <summary>含阴影出血后的悬挂件位图逻辑高度（DIP）。</summary>
    public const double FastenerBitmapHeightDip = FastenerCanvasHeight + FastenerShadowBleed * 2.0;

    public static ClotheslineRailStyle RailStyleFor(ThemeStyle style) => style switch
    {
        ThemeStyle.Glass => ClotheslineRailStyle.GlassTube,
        ThemeStyle.Cyberpunk => ClotheslineRailStyle.CyberTrack,
        ThemeStyle.Pixel => ClotheslineRailStyle.PixelChain,
        ThemeStyle.Brutalism => ClotheslineRailStyle.BrutalBeam,
        _ => ClotheslineRailStyle.BrushedMetal,
    };

    public static ClotheslineFastenerStyle FastenerStyleFor(ThemeStyle style) => style switch
    {
        ThemeStyle.Glass => ClotheslineFastenerStyle.DualCables,
        ThemeStyle.Cyberpunk => ClotheslineFastenerStyle.TacticalLanyard,
        ThemeStyle.Pixel => ClotheslineFastenerStyle.PixelHook,
        ThemeStyle.Brutalism => ClotheslineFastenerStyle.BrutalTack,
        _ => ClotheslineFastenerStyle.KnottedCord,
    };

    /// <summary>相对基准 <see cref="ClotheslineLayout.HangGap"/> 的额外悬垂偏移（DIP）。</summary>
    public static double HangDropOffset(ThemeStyle style) => FastenerStyleFor(style) switch
    {
        ClotheslineFastenerStyle.KnottedCord => 8.0,
        ClotheslineFastenerStyle.DualCables => 9.0,
        ClotheslineFastenerStyle.TacticalLanyard => 8.0,
        ClotheslineFastenerStyle.PixelHook => 7.0,
        ClotheslineFastenerStyle.BrutalTack => -2.0,
        _ => 8.0,
    };

    /// <summary>横杆视觉厚度（DIP），中心线统一对齐 <see cref="RodCenterY"/>。</summary>
    public static double RodVisualThickness(ThemeStyle style) =>
        RailStyleFor(style) == ClotheslineRailStyle.BrushedMetal ? ClotheslineLayout.RodThickness : 8.0;

    /// <summary>横杆上沿距横杆区顶部的偏移（DIP）。</summary>
    public static double RodTopOffset(ThemeStyle style) =>
        RodCenterY - RodVisualThickness(style) * 0.5;

    /// <summary>横杆下方投射阴影高度（DIP）。</summary>
    public static double RodShadowHeight(ThemeStyle style) => RailStyleFor(style) switch
    {
        ClotheslineRailStyle.BrutalBeam => 0.0,
        ClotheslineRailStyle.PixelChain => 2.0,
        ClotheslineRailStyle.CyberTrack => 7.0,
        ClotheslineRailStyle.GlassTube => 9.0,
        _ => 8.0,
    };

    /// <summary>横杆端帽逻辑尺寸（DIP）。</summary>
    public static (double Width, double Height) FinialSize(ThemeStyle style) => RailStyleFor(style) switch
    {
        ClotheslineRailStyle.GlassTube => (16.0, 16.0),
        ClotheslineRailStyle.CyberTrack => (20.0, 14.0),
        ClotheslineRailStyle.PixelChain => (16.0, 16.0),
        ClotheslineRailStyle.BrutalBeam => (12.0, 18.0),
        _ => (14.0, 14.0),
    };
}

/// <summary>
/// 晾衣杆软硬度与视口级悬链物理模型（与 macOS <c>ClotheslineRailSoftness</c> 严格对齐）。
/// 全部计算为纯函数、跨平台可测、零平台依赖。
/// </summary>
public static class ClotheslineRailSoftness
{
    /// <summary>视口中心在最软（1.0）时的最大垂度（DIP）。</summary>
    public const double MaxSag = 24.0;

    /// <summary>左右端帽挂点距视口边缘的水平内边距（DIP）。</summary>
    public const double AnchorInset = 14.0;

    /// <summary>卡片与悬挂件整体跟随绳索切线斜率的比例（0.90 保证顶边顺贴绳索且不过度夸张）。</summary>
    public const double CatenaryCardTiltFactor = 0.90;

    /// <summary>拖起卡片时横杆卸力回弹比例（减载 18%，保留 82% 下垂深度）。</summary>
    public const double DragLiftReboundFactor = 0.82;

    /// <summary>软硬度滑块步进（5%）。</summary>
    public const double StepSize = 0.05;

    /// <summary>单张卡片允许的最大横向滚动停稳余摆冲量（度），防止极速滚轮导致过度甩动。</summary>
    public const double MaxScrollSwingKickDegrees = 7.5;

    public static double Clamped(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;

    /// <summary>按 5% 步进吸附软硬度取值（0.00..1.00）。</summary>
    public static double Step(double value) =>
        Math.Round(Clamped(value) * 20.0, MidpointRounding.AwayFromZero) / 20.0;

    /// <summary>5 套主题形态各自的默认软硬度，与 macOS <c>dfaec04</c> 严格一致。</summary>
    public static double DefaultSoftness(ThemeStyle style) => style switch
    {
        ThemeStyle.Standard => 0.25,
        ThemeStyle.Glass => 0.15,
        ThemeStyle.Pixel => 0.35,
        ThemeStyle.Cyberpunk => 0.0,
        ThemeStyle.Brutalism => 0.0,
        _ => 0.25,
    };

    /// <summary>计算当前视口下悬链中心垂度；拖起卡片时卸力回弹 18%（保留 0.82）。</summary>
    public static double ViewportSag(double softness, bool isAnyCardLifted = false)
    {
        var s = Clamped(softness);
        if (s <= 0.001) return 0.0;
        var baseSag = MaxSag * s;
        return isAnyCardLifted ? baseSag * DragLiftReboundFactor : baseSag;
    }

    /// <summary>把视口横坐标 <paramref name="x"/> 归一化到两端帽之间的 <c>[0, 1]</c> 区间。</summary>
    public static double NormalizedPosition(double x, double viewportWidth)
    {
        if (!double.IsFinite(x) || !double.IsFinite(viewportWidth) || viewportWidth <= AnchorInset * 2.0 + 1.0)
        {
            return 0.5;
        }
        var span = viewportWidth - AnchorInset * 2.0;
        return Math.Clamp((x - AnchorInset) / span, 0.0, 1.0);
    }

    /// <summary>
    /// 视口级二次悬链曲线垂度：<c>4 * sag * u * (1 - u)</c>。
    /// <paramref name="u"/> 在 <c>[0, 1]</c> 内对称分布，中点 <c>u = 0.5</c> 处达到最大垂度 <paramref name="maxSag"/>。
    /// </summary>
    public static double RailSagY(double u, double maxSag)
    {
        if (!double.IsFinite(u) || !double.IsFinite(maxSag) || maxSag <= 0.001) return 0.0;
        var clampedU = Math.Clamp(u, 0.0, 1.0);
        return 4.0 * maxSag * clampedU * (1.0 - clampedU);
    }

    /// <summary>给定视口横坐标 <paramref name="x"/> 的悬链垂度（DIP）。</summary>
    public static double CatenaryOffsetY(double x, double viewportWidth, double sag)
    {
        if (!double.IsFinite(sag) || sag <= 0.001
            || !double.IsFinite(viewportWidth) || viewportWidth <= AnchorInset * 2.0 + 1.0)
        {
            return 0.0;
        }
        return RailSagY(NormalizedPosition(x, viewportWidth), sag);
    }

    /// <summary>
    /// 给定归一化位置 <paramref name="u"/> 处悬链切线角度（度）；
    /// 卡片倾角在此基础上乘以 <see cref="CatenaryCardTiltFactor"/>（0.90）。
    /// </summary>
    public static double RailSlopeAngleDeg(double u, double maxSag, double viewportWidth)
    {
        if (!double.IsFinite(u) || !double.IsFinite(maxSag) || !double.IsFinite(viewportWidth)
            || maxSag <= 0.001 || viewportWidth <= AnchorInset * 2.0 + 1.0)
        {
            return 0.0;
        }
        var clampedU = Math.Clamp(u, 0.0, 1.0);
        var span = viewportWidth - AnchorInset * 2.0;
        var slope = 4.0 * maxSag * (1.0 - 2.0 * clampedU) / span;
        return Math.Atan(slope) * (180.0 / Math.PI);
    }

    /// <summary>给定视口横坐标 <paramref name="x"/> 处绳索的切线倾角（度）。</summary>
    public static double CatenarySlopeDegrees(double x, double viewportWidth, double sag)
    {
        if (!double.IsFinite(sag) || sag <= 0.001
            || !double.IsFinite(viewportWidth) || viewportWidth <= AnchorInset * 2.0 + 1.0)
        {
            return 0.0;
        }
        return RailSlopeAngleDeg(NormalizedPosition(x, viewportWidth), sag, viewportWidth);
    }

    /// <summary>给定归一化位置 <paramref name="u"/> 处卡片应叠加的悬链倾角（切线倾角 × 0.90）。</summary>
    public static double CardTiltAngleDeg(double u, double maxSag, double viewportWidth) =>
        RailSlopeAngleDeg(u, maxSag, viewportWidth) * CatenaryCardTiltFactor;

    /// <summary>给定视口横坐标 <paramref name="x"/> 处卡片应叠加的悬链倾角（切线倾角 × 0.90）。</summary>
    public static double CardTiltAngleAtX(double x, double viewportWidth, double sag) =>
        CatenarySlopeDegrees(x, viewportWidth, sag) * CatenaryCardTiltFactor;

    /// <summary>静止随机微偏转角：保持轻度随手感，但不压过整条悬链的大趋势。</summary>
    public static double RestingAngle(uint seed, double softness)
    {
        var s = Clamped(softness);
        return ClotheslineLayout.RestingAngle(seed) * (0.35 + 0.55 * s);
    }

    /// <summary>入场时的额外偏转角（度），左右交替，软绳幅度略大。</summary>
    public static double IntroKick(uint seed, double softness)
    {
        var magnitude = 4.5 + 6.5 * Clamped(softness);
        return seed % 2 == 0 ? magnitude : -magnitude;
    }

    /// <summary>按卡片种子派生的惯性余摆倍率（0.88–1.12），让整排卡片余摆富有层次感而非机械同步。</summary>
    public static double SeedKickVariance(uint seed) => 0.88 + (seed % 7) * 0.04;

    /// <summary>卡片悬停/选中摆正弹簧参数（对齐 macOS <c>swingAnimation</c>）。</summary>
    public static (double Response, double Damping) SwingSpring(double softness)
    {
        var s = Clamped(softness);
        return (0.22 + 0.14 * s, 0.86 - 0.30 * s);
    }

    /// <summary>卡片入场落定弹簧参数（对齐 macOS <c>introAnimation</c>）。</summary>
    public static (double Response, double Damping) IntroSpring(double softness)
    {
        var s = Clamped(softness);
        return (0.38 + 0.24 * s, 0.72 - 0.30 * s);
    }

    /// <summary>横向滚动停稳后的余摆回稳弹簧参数（对齐 macOS <c>settleSpring</c>）。</summary>
    public static (double Response, double Damping) ScrollSettleSpring(double softness)
    {
        var s = Clamped(softness);
        return (0.36 + 0.12 * s, 0.50 - 0.10 * s);
    }

    /// <summary>
    /// 根据横向滚动峰值速度（px/s）与位移距离计算停下时的基础惯性摆动角（度，对齐 macOS <c>scrollStopKickDegrees</c>）。
    /// 正速度（内容左移、向右滚）产生正角度（顺时针，卡片底部向左甩出）；负速度相反。
    /// </summary>
    public static double ScrollStopKickDegrees(double peakVelocity, double totalTravel, double softness)
    {
        if (!double.IsFinite(peakVelocity) || !double.IsFinite(totalTravel)) return 0.0;
        var absTravel = Math.Abs(totalTravel);
        var absSpeed = Math.Abs(peakVelocity);
        if (absTravel < 16.0 || absSpeed < 120.0) return 0.0;

        var direction = peakVelocity >= 0 ? 1.0 : -1.0;
        var speedFactor = Math.Min(1.0, Math.Pow((absSpeed - 120.0) / 2600.0, 0.72));
        var travelFactor = Math.Min(1.0, absTravel / 110.0);
        var s = Clamped(softness);
        var maxKick = 3.2 + 3.3 * s;
        var magnitude = Math.Max(0.9, maxKick * speedFactor) * travelFactor;
        return direction * Math.Min(maxKick, magnitude);
    }

    /// <summary>
    /// 计算单张卡片在横向滚动停稳时获得的惯性余摆冲量（度）：
    /// 结合滚动速度、卡片 <paramref name="seed"/> 差异与限幅防过度甩动；<paramref name="reduceMotion"/> 为 true 时恒返回 0。
    /// </summary>
    public static double ScrollSwingKick(
        double velocityPxPerSec,
        uint seed,
        bool reduceMotion,
        double softness = 0.25,
        double totalTravelPx = 120.0)
    {
        if (reduceMotion) return 0.0;
        var baseKick = ScrollStopKickDegrees(velocityPxPerSec, totalTravelPx, softness);
        if (Math.Abs(baseKick) < 1e-9) return 0.0;
        var varied = baseKick * SeedKickVariance(seed);
        return Math.Clamp(varied, -MaxScrollSwingKickDegrees, MaxScrollSwingKickDegrees);
    }
}

/// <summary>
/// 按主题形态保存的晾衣杆软硬度映射（0.00–1.00），不可变且按值比较。
/// 与形态默认软硬度相差小于 0.001 的项自动移除，保持规范化与值相等性稳定。
/// </summary>
public sealed class ClotheslineRailSoftnessMap : IEquatable<ClotheslineRailSoftnessMap>
{
    private const double DefaultTolerance = 0.001;

    public static ClotheslineRailSoftnessMap Empty { get; } = new(new Dictionary<ThemeStyle, double>());

    private readonly Dictionary<ThemeStyle, double> _entries;
    private readonly ReadOnlyDictionary<ThemeStyle, double> _readOnly;

    private ClotheslineRailSoftnessMap(Dictionary<ThemeStyle, double> entries)
    {
        _entries = entries;
        _readOnly = new ReadOnlyDictionary<ThemeStyle, double>(_entries);
    }

    public IReadOnlyDictionary<ThemeStyle, double> Entries => _readOnly;

    public double Get(ThemeStyle style) =>
        _entries.TryGetValue(style, out var value)
            ? ClotheslineRailSoftness.Clamped(value)
            : ClotheslineRailSoftness.DefaultSoftness(style);

    public bool HasCustom(ThemeStyle style) => _entries.ContainsKey(style);

    public ClotheslineRailSoftnessMap With(ThemeStyle style, double softness)
    {
        var clamped = ClotheslineRailSoftness.Clamped(softness);
        if (Math.Abs(clamped - ClotheslineRailSoftness.DefaultSoftness(style)) < DefaultTolerance)
        {
            return Without(style);
        }
        if (_entries.TryGetValue(style, out var existing) && Math.Abs(existing - clamped) < 1e-9)
        {
            return this;
        }
        var next = new Dictionary<ThemeStyle, double>(_entries) { [style] = clamped };
        return new ClotheslineRailSoftnessMap(next);
    }

    public ClotheslineRailSoftnessMap Without(ThemeStyle style)
    {
        if (!_entries.ContainsKey(style)) return this;
        var reduced = new Dictionary<ThemeStyle, double>(_entries);
        reduced.Remove(style);
        return reduced.Count == 0 ? Empty : new ClotheslineRailSoftnessMap(reduced);
    }

    public bool Equals(ClotheslineRailSoftnessMap? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _entries.Count != other._entries.Count) return false;
        foreach (var (style, value) in _entries)
        {
            if (!other._entries.TryGetValue(style, out var otherValue) || Math.Abs(value - otherValue) > 1e-9)
            {
                return false;
            }
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ClotheslineRailSoftnessMap other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var style in ThemeStyles.All)
        {
            if (_entries.TryGetValue(style, out var value))
            {
                hash.Add(style);
                hash.Add(Math.Round(value, 6));
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// <see cref="ClotheslineRailSoftnessMap"/> 的无反射 AOT 安全 JSON 编解码器。
/// <para>
/// 跨端兼容约定：macOS 根键 <c>clotheslineRailSoftness</c> 为标量 <c>Double?</c>，
/// Windows 按主题形态映射独立存放在 <c>windowsClotheslineRailSoftnessByStyle</c>，避免写回时覆写破坏 macOS 配置；
/// 读取时优先读 <c>windowsClotheslineRailSoftnessByStyle</c>，缺省时回退导入 macOS 标量或早期 Windows 预览版的对象格式。
/// </para>
/// </summary>
public static class ClotheslineRailSoftnessCodec
{
    /// <summary>macOS 标量软硬度键名（只读兼容，Windows 写回时不覆写为对象）。</summary>
    public const string JsonKey = "clotheslineRailSoftness";

    /// <summary>Windows 按主题形态独立存储的软硬度映射键名。</summary>
    public const string WindowsByStyleJsonKey = "windowsClotheslineRailSoftnessByStyle";

    public static JsonObject Encode(ClotheslineRailSoftnessMap? map) => Encode(map, existing: null);

    public static JsonObject Encode(ClotheslineRailSoftnessMap? map, JsonObject? existing)
    {
        var obj = existing?.DeepClone() as JsonObject ?? new JsonObject();
        foreach (var style in ThemeStyles.All)
        {
            var key = style.RawValue();
            if (map is not null && map.Entries.TryGetValue(style, out var value))
            {
                obj[key] = ClotheslineRailSoftness.Clamped(value);
            }
            else
            {
                obj.Remove(key);
            }
        }
        return obj;
    }

    /// <summary>
    /// 向设置根对象写入或清理 <see cref="WindowsByStyleJsonKey"/>。
    /// 若原 JSON 含 macOS 标量 <see cref="JsonKey"/> 则原样保留，重置为空时写入空对象避免下次启动重复导入标量；
    /// 若原 JSON 含早期 Windows 写入的非标量 <see cref="JsonKey"/> 对象则顺带迁移清理。
    /// </summary>
    public static void WriteTo(JsonObject root, ClotheslineRailSoftnessMap? map)
    {
        ArgumentNullException.ThrowIfNull(root);

        var hasMacScalar = root[JsonKey] is JsonValue;
        if (!hasMacScalar && root[JsonKey] is JsonObject)
        {
            root.Remove(JsonKey);
        }

        var existingByStyle = root[WindowsByStyleJsonKey] as JsonObject;
        var encoded = Encode(map, existingByStyle);
        if (encoded.Count == 0 && !hasMacScalar)
        {
            root.Remove(WindowsByStyleJsonKey);
            return;
        }
        root[WindowsByStyleJsonKey] = encoded;
    }

    public static ClotheslineRailSoftnessMap Decode(JsonNode? node)
    {
        if (node is null) return ClotheslineRailSoftnessMap.Empty;

        // 兼容 macOS dfaec04 标量格式（如 {"clotheslineRailSoftness": 0.85}）：展开到全部 5 套形态并裁剪至 0..1。
        if (node is JsonValue scalar)
        {
            if (!TryReadFiniteDouble(scalar, out var scalarValue)) return ClotheslineRailSoftnessMap.Empty;
            var clamped = ClotheslineRailSoftness.Clamped(scalarValue);
            var fromScalar = ClotheslineRailSoftnessMap.Empty;
            foreach (var style in ThemeStyles.All)
            {
                fromScalar = fromScalar.With(style, clamped);
            }
            return fromScalar;
        }

        if (node is not JsonObject obj || obj.Count == 0) return ClotheslineRailSoftnessMap.Empty;

        var map = ClotheslineRailSoftnessMap.Empty;
        foreach (var (rawKey, rawValue) in obj)
        {
            if (!ThemeStyles.TryParseStyle(rawKey, out var style)) continue;
            if (!TryReadFiniteDouble(rawValue, out var value)) continue;
            map = map.With(style, value);
        }
        return map;
    }

    public static ClotheslineRailSoftnessMap DecodeFrom(JsonObject? root)
    {
        if (root is null) return ClotheslineRailSoftnessMap.Empty;
        if (root.TryGetPropertyValue(WindowsByStyleJsonKey, out var byStyleNode) && byStyleNode is JsonObject)
        {
            return Decode(byStyleNode);
        }
        return Decode(root[JsonKey]);
    }

    private static bool TryReadFiniteDouble(JsonNode? node, out double result)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue(out double d) && double.IsFinite(d))
            {
                result = d;
                return true;
            }
            if (value.TryGetValue(out long l))
            {
                result = l;
                return true;
            }
            if (value.TryGetValue(out int i))
            {
                result = i;
                return true;
            }
        }
        result = 0.0;
        return false;
    }
}

/// <summary>纯 Core RGBA8 颜色值（无 WinUI 依赖），供 CPU BGRA8 挂具栅格化使用。</summary>
public readonly record struct Rgba32(byte R, byte G, byte B, byte A)
{
    public static Rgba32 Transparent => new(0, 0, 0, 0);

    public Rgba32 WithAlpha(double opacity) =>
        new(R, G, B, (byte)Math.Clamp((int)Math.Round(A * Math.Clamp(opacity, 0.0, 1.0)), 0, 255));
}

/// <summary>悬挂件渲染颜色与阴影令牌（与 macOS <c>PanelDesign.Clothesline.FastenerTokens</c> 1:1 对应）。</summary>
public readonly record struct FastenerRenderTokens(
    ClotheslineFastenerStyle Style,
    double HangDropOffset,
    bool IsSelected,
    Rgba32 PrimaryColor,
    Rgba32 SecondaryColor,
    Rgba32 HighlightColor,
    Rgba32 HardwareColor,
    Rgba32 HardwareAccentColor,
    Rgba32 BorderColor,
    Rgba32 CavityColor,
    Rgba32 ShadowColor,
    double ShadowRadius,
    double ShadowOffsetX,
    double ShadowOffsetY);

/// <summary>预烘焙的悬挂件预乘 BGRA8 位图数据，可直接写入 WinUI <c>WriteableBitmap</c> 供全部卡片共享。</summary>
public readonly record struct FastenerBitmapData(byte[] BgraPixels, int Width, int Height, int DpiBucket);

/// <summary>
/// 纯 Core、零外部图形库依赖、AOT 安全的 5 套主题悬挂件 CPU BGRA8 栅格化器（对齐 macOS <c>d85b1ed</c>）。
/// 输出严格预乘的 BGRA8 像素（B/G/R ≤ A），可在 macOS/Windows 全平台通过 xUnit 直接验证。
/// </summary>
public static class ClotheslineFastenerRasterizer
{
    /// <summary>把显示器缩放倍率量化到 25% 步进桶（100..300），兼顾 Windows 125%/150%/175% 缩放与缓存命中率。</summary>
    public static int DpiBucket(double scale)
    {
        var clamped = double.IsFinite(scale) ? Math.Clamp(scale, 1.0, 3.0) : 1.0;
        return Math.Clamp((int)Math.Round(clamped * 4.0, MidpointRounding.AwayFromZero) * 25, 100, 300);
    }

    public static FastenerBitmapData Render(FastenerRenderTokens tokens, double scale) =>
        RenderForBucket(tokens, DpiBucket(scale));

    public static FastenerBitmapData RenderForBucket(FastenerRenderTokens tokens, int dpiBucket)
    {
        var normalizedBucket = Math.Clamp(dpiBucket, 100, 300);
        var scale = normalizedBucket / 100.0;
        var widthPx = Math.Max(1, (int)Math.Round(ClotheslineHardware.FastenerBitmapWidthDip * scale));
        var heightPx = Math.Max(1, (int)Math.Round(ClotheslineHardware.FastenerBitmapHeightDip * scale));

        var foreground = new BgraCanvas(widthPx, heightPx, scale, ClotheslineHardware.FastenerShadowBleed);
        switch (tokens.Style)
        {
            case ClotheslineFastenerStyle.KnottedCord:
                DrawKnottedCord(foreground, tokens);
                break;
            case ClotheslineFastenerStyle.DualCables:
                DrawDualCables(foreground, tokens);
                break;
            case ClotheslineFastenerStyle.TacticalLanyard:
                DrawTacticalLanyard(foreground, tokens);
                break;
            case ClotheslineFastenerStyle.PixelHook:
                DrawPixelHook(foreground, tokens);
                break;
            case ClotheslineFastenerStyle.BrutalTack:
                DrawBrutalTack(foreground, tokens);
                break;
        }

        if (tokens.ShadowColor.A > 0)
        {
            var composed = new BgraCanvas(widthPx, heightPx, scale, ClotheslineHardware.FastenerShadowBleed);
            composed.CompositeShadowOf(foreground, tokens.ShadowColor, tokens.ShadowRadius, tokens.ShadowOffsetX, tokens.ShadowOffsetY);
            composed.CompositeOver(foreground);
            return new FastenerBitmapData(composed.ToPremultipliedBgra(), widthPx, heightPx, normalizedBucket);
        }

        return new FastenerBitmapData(foreground.ToPremultipliedBgra(), widthPx, heightPx, normalizedBucket);
    }

    /// <summary>标准形态：编织挂绳绕杆打结 + 卡片顶部居中金属鸡眼孔。</summary>
    private static void DrawKnottedCord(BgraCanvas c, FastenerRenderTokens t)
    {
        var cx = ClotheslineHardware.FastenerCanvasWidth * 0.5;
        var rodY = ClotheslineHardware.FastenerOverhang;
        var cardTopY = rodY + ClotheslineLayout.RodThickness * 0.5 + ClotheslineLayout.HangGap + t.HangDropOffset;
        var eyeletY = cardTopY + 7.5;

        // 1. 卡片顶部金属鸡眼孔
        c.FillCircle(cx, eyeletY, 5.0, t.HardwareColor);
        c.StrokeCircle(cx, eyeletY, 5.0, 0.7, t.BorderColor);
        c.FillCircle(cx, eyeletY, 2.6, t.CavityColor);
        c.StrokeCircle(cx, eyeletY, 4.2, 0.6, t.HardwareAccentColor.WithAlpha(0.65));

        // 2. 绕到横杆背后上方的双股绳圈阴影
        c.StrokeQuadBezier(cx - 4.2, rodY - 1.0, cx - 4.2, rodY - 5.2, cx, rodY - 5.2, 2.8, t.SecondaryColor);
        c.StrokeQuadBezier(cx, rodY - 5.2, cx + 4.2, rodY - 5.2, cx + 4.2, rodY - 1.0, 2.8, t.SecondaryColor);

        // 3. 垂向卡片的编织主绳段
        c.StrokeLine(cx, rodY + 5.0, cx, eyeletY + 1.5, 3.6, t.BorderColor);
        c.StrokeLine(cx, rodY + 5.0, cx, eyeletY + 1.5, 2.5, t.PrimaryColor);
        for (var dy = rodY + 7.5; dy <= eyeletY - 1.5 + 0.01; dy += 3.2)
        {
            c.StrokeLine(cx - 0.9, dy, cx + 0.9, dy + 1.4, 0.9, t.HighlightColor);
        }

        // 穿过鸡眼孔的底部绳环扣
        c.StrokeQuadBezier(cx - 1.2, eyeletY + 0.5, cx, eyeletY + 4.6, cx + 1.2, eyeletY + 0.5, 2.2, t.PrimaryColor);

        // 4. 绕杆正面的双道交叉打扣（双套结质感）
        void DrawWrap(double sign)
        {
            var x0 = cx - 4.4 * sign;
            var y0 = rodY - 4.0;
            var c1x = cx - 4.2 * sign;
            var c1y = rodY + 0.5;
            var c2x = cx - 1.0 * sign;
            var c2y = rodY + 3.2;
            var x1 = cx + 2.4 * sign;
            var y1 = rodY + 4.6;
            c.StrokeCubicBezier(x0, y0, c1x, c1y, c2x, c2y, x1, y1, 3.8, t.BorderColor);
            c.StrokeCubicBezier(x0, y0, c1x, c1y, c2x, c2y, x1, y1, 2.6, t.PrimaryColor);
            c.StrokeCubicBezier(x0, y0, c1x, c1y, c2x, c2y, x1, y1, 0.8, t.HighlightColor.WithAlpha(0.7));
        }
        DrawWrap(1.0);
        DrawWrap(-1.0);

        // 5. 杆下收紧的横向绳结箍 + 右侧俏皮短绳尾
        c.StrokeQuadBezier(cx + 2.5, rodY + 6.4, cx + 6.0, rodY + 7.4, cx + 7.2, rodY + 10.2, 2.8, t.BorderColor);
        c.StrokeQuadBezier(cx + 2.5, rodY + 6.4, cx + 6.0, rodY + 7.4, cx + 7.2, rodY + 10.2, 1.8, t.SecondaryColor);

        var knotX = cx - 5.2;
        var knotY = rodY + 3.6;
        c.FillRoundedRectGradient(knotX, knotY, 10.4, 4.8, 2.4, t.PrimaryColor, t.SecondaryColor);
        c.StrokeRoundedRect(knotX, knotY, 10.4, 4.8, 2.4, 0.8, t.BorderColor);
        c.StrokeLine(cx - 3.0, knotY + 1.2, cx + 3.0, knotY + 1.2, 0.9, t.HighlightColor);
    }

    /// <summary>流光玻璃形态：两根极细微光吊线，从玻璃管左右绕环垂下，勾住卡片左上/右上双顶角孔。</summary>
    private static void DrawDualCables(BgraCanvas c, FastenerRenderTokens t)
    {
        var rodY = ClotheslineHardware.FastenerOverhang;
        var cardTopY = rodY + ClotheslineLayout.RodThickness * 0.5 + ClotheslineLayout.HangGap + t.HangDropOffset;
        var eyeletY = cardTopY + 6.0;
        ReadOnlySpan<double> anchors = [28.0, ClotheslineHardware.FastenerCanvasWidth - 28.0];

        foreach (var x in anchors)
        {
            // 1. 卡片顶角透光金属眼
            c.FillCircle(x, eyeletY, 4.0, t.SecondaryColor);
            c.FillCircle(x, eyeletY, 2.0, t.CavityColor);
            c.StrokeCircle(x, eyeletY, 4.0, 1.25, t.HardwareColor);

            // 2. 绕在玻璃管上的极细晶透挂环
            c.StrokeRoundedRect(x - 2.6, rodY - 5.0, 5.2, 10.0, 2.6, 2.2, t.BorderColor);
            c.StrokeRoundedRect(x - 2.6, rodY - 5.0, 5.2, 10.0, 2.6, 1.4, t.HardwareColor);
            c.StrokeLine(x - 1.5, rodY - 4.2, x + 0.8, rodY - 4.2, 0.9, t.HighlightColor);

            // 3. 绷直的极细半透明微光吊线
            c.StrokeLine(x, rodY + 4.8, x, eyeletY - 2.0, 1.4, t.PrimaryColor);
            c.StrokeLine(x - 0.5, rodY + 5.2, x - 0.5, eyeletY - 2.5, 0.6, t.HighlightColor.WithAlpha(0.75));

            // 4. 卡片顶边微型止动晶珠 + 穿孔小环
            c.FillCircle(x, cardTopY - 0.2, 1.8, t.HardwareAccentColor);
            c.StrokeCircle(x, cardTopY - 0.2, 1.8, 0.6, t.HighlightColor);
            c.StrokeLine(x, eyeletY - 2.2, x, eyeletY + 1.0, 1.1, t.HighlightColor);
        }
    }

    /// <summary>赛博朋克形态：战术织带绕轨 + 倒角快拆机械卡扣 + 卡片顶部长条工牌孔。</summary>
    private static void DrawTacticalLanyard(BgraCanvas c, FastenerRenderTokens t)
    {
        var cx = ClotheslineHardware.FastenerCanvasWidth * 0.5;
        var rodY = ClotheslineHardware.FastenerOverhang;
        var cardTopY = rodY + ClotheslineLayout.RodThickness * 0.5 + ClotheslineLayout.HangGap + t.HangDropOffset;
        var slotY = cardTopY + 6.5;

        // 1. 卡片顶部长条工牌冲孔
        c.FillRoundedRectGradient(cx - 10.0, slotY - 2.3, 20.0, 4.6, 2.2, t.CavityColor, t.CavityColor);
        c.StrokeRoundedRect(cx - 10.0, slotY - 2.3, 20.0, 4.6, 2.2, 1.0, t.BorderColor);

        // 2. 绕过战术导轨的尼龙织带
        c.FillRoundedRectGradient(cx - 5.5, rodY - 5.5, 11.0, 11.5, 1.5, t.PrimaryColor, t.SecondaryColor);
        c.StrokeRoundedRect(cx - 5.5, rodY - 5.5, 11.0, 11.5, 1.5, 0.9, t.BorderColor);
        for (var ribY = rodY - 3.0; ribY <= rodY + 3.0 + 0.01; ribY += 2.5)
        {
            c.StrokeLine(cx - 3.6, ribY, cx + 3.6, ribY, 0.8, t.HighlightColor.WithAlpha(0.45));
        }

        // 3. 卡扣下方的金属旋转挂环
        var shackleH = Math.Max(4.0, slotY - (rodY + 12.0));
        c.StrokeRoundedRect(cx - 2.6, rodY + 13.0, 5.2, shackleH, 2.0, 2.4, t.BorderColor);
        c.StrokeRoundedRect(cx - 2.6, rodY + 13.0, 5.2, shackleH, 2.0, 1.2, t.HardwareColor);

        // 4. 左右按压释放耳 + 倒角快拆机械卡扣主体
        var bx0 = cx - 7.5;
        var by0 = rodY + 5.0;
        var bx1 = cx + 7.5;
        var by1 = by0 + 9.5;
        var midY = (by0 + by1) * 0.5;
        c.FillRect(bx0 - 1.8, midY - 2.0, 2.0, 4.0, t.HardwareAccentColor);
        c.FillRect(bx1 - 0.2, midY - 2.0, 2.0, 4.0, t.HardwareAccentColor);

        const double cut = 2.2;
        ReadOnlySpan<(double X, double Y)> buckle =
        [
            (bx0 + cut, by0),
            (bx1 - cut, by0),
            (bx1, by0 + cut),
            (bx1, by1 - cut),
            (bx1 - cut, by1),
            (bx0 + cut, by1),
            (bx0, by1 - cut),
            (bx0, by0 + cut),
        ];
        c.FillPolygonGradient(buckle, by0, by1, t.PrimaryColor, t.SecondaryColor);
        c.StrokePolygon(buckle, 1.0, t.BorderColor);

        // 5. 中央菱形发光锁芯
        ReadOnlySpan<(double X, double Y)> diamond =
        [
            (cx, midY - 2.7),
            (cx + 2.7, midY),
            (cx, midY + 2.7),
            (cx - 2.7, midY),
        ];
        if (t.IsSelected)
        {
            c.FillPolygonGradient(diamond, midY - 2.7, midY + 2.7, t.HardwareColor, t.HardwareColor);
        }
        c.StrokePolygon(diamond, 1.1, t.HardwareColor);
    }

    /// <summary>像素复古形态：严格 2 DIP 栅格的 8-bit 铁环 + S 钩 + 卡片顶部像素铆孔。</summary>
    private static void DrawPixelHook(BgraCanvas c, FastenerRenderTokens t)
    {
        var cx = Math.Round(ClotheslineHardware.FastenerCanvasWidth * 0.5);

        void Px(double dx, double y, double w, double h, Rgba32 color) =>
            c.FillRectCrisp(cx + dx, y, w, h, color);

        // 1. 卡片顶部 8-bit 像素铆孔挂耳
        Px(-6, 26, 12, 10, t.BorderColor);
        Px(-4, 28, 8, 6, t.SecondaryColor);
        Px(-4, 28, 8, 2, t.HighlightColor);
        Px(-2, 30, 4, 4, t.CavityColor);

        // 2. 绕在像素铁链上的 8-bit 上方铁环
        Px(-6, 4, 12, 12, t.BorderColor);
        Px(-4, 6, 8, 8, t.PrimaryColor);
        Px(-4, 6, 8, 2, t.HighlightColor);
        Px(-2, 8, 4, 4, t.CavityColor);

        // 3. 垂下的 8-bit 阶梯 S 钩
        Px(-4, 14, 8, 18, t.BorderColor);
        Px(-2, 16, 4, 14, t.PrimaryColor);
        Px(-2, 16, 2, 10, t.HighlightColor);
        Px(0, 28, 4, 4, t.BorderColor);
        Px(0, 30, 2, 2, t.HardwareAccentColor);
    }

    /// <summary>粗野主义形态：零阴影粗框工业大帽图钉，直接将卡片顶边钉在工字钢横梁上。</summary>
    private static void DrawBrutalTack(BgraCanvas c, FastenerRenderTokens t)
    {
        var cx = ClotheslineHardware.FastenerCanvasWidth * 0.5;
        var rodY = ClotheslineHardware.FastenerOverhang;
        var cardTopY = rodY + ClotheslineLayout.RodThickness * 0.5 + ClotheslineLayout.HangGap + t.HangDropOffset;
        var pinholeY = cardTopY + 7.0;

        // 1. 卡片顶部工业加固方片与钉孔标记
        c.FillRect(cx - 8.5, cardTopY, 17.0, 12.0, t.SecondaryColor);
        c.StrokeRoundedRect(cx - 8.5, cardTopY, 17.0, 12.0, 0.0, 1.5, t.BorderColor);
        c.FillRect(cx - 2.0, pinholeY - 2.0, 4.0, 4.0, t.CavityColor);

        // 2. 粗钢图钉钉针
        c.FillRect(cx - 1.5, rodY + 4.5, 3.0, Math.Max(1.0, pinholeY - (rodY + 4.5)), t.BorderColor);

        // 3. 工业大帽图钉头
        var headCenterY = rodY + 1.5;
        c.FillCircle(cx, headCenterY, 8.0, t.PrimaryColor);
        c.StrokeCircle(cx, headCenterY, 8.0, 2.0, t.BorderColor);
        c.StrokeCircle(cx, headCenterY, 3.6, 1.5, t.HardwareColor);
        c.FillCircle(cx, headCenterY, 1.5, t.IsSelected ? t.HardwareColor : t.HardwareAccentColor);
    }

    /// <summary>轻量级预乘浮点画布，负责抗锯齿 SDF 矢量栅格化与预乘 BGRA8 导出。</summary>
    private sealed class BgraCanvas
    {
        private readonly int _width;
        private readonly int _height;
        private readonly double _scale;
        private readonly double _bleed;
        // 预乘浮点缓冲（R, G, B, A）
        private readonly float[] _r;
        private readonly float[] _g;
        private readonly float[] _b;
        private readonly float[] _a;

        public BgraCanvas(int width, int height, double scale, double bleed)
        {
            _width = width;
            _height = height;
            _scale = scale;
            _bleed = bleed;
            var count = checked(width * height);
            _r = new float[count];
            _g = new float[count];
            _b = new float[count];
            _a = new float[count];
        }

        private double ToDipX(int px) => (px + 0.5) / _scale - _bleed;
        private double ToDipY(int py) => (py + 0.5) / _scale - _bleed;

        private (int X0, int Y0, int X1, int Y1) PixelBounds(double minX, double minY, double maxX, double maxY, double padDip = 1.5)
        {
            var x0 = Math.Clamp((int)Math.Floor((minX + _bleed - padDip) * _scale), 0, _width - 1);
            var y0 = Math.Clamp((int)Math.Floor((minY + _bleed - padDip) * _scale), 0, _height - 1);
            var x1 = Math.Clamp((int)Math.Ceiling((maxX + _bleed + padDip) * _scale), 0, _width - 1);
            var y1 = Math.Clamp((int)Math.Ceiling((maxY + _bleed + padDip) * _scale), 0, _height - 1);
            return (x0, y0, x1, y1);
        }

        private void BlendPixel(int idx, Rgba32 color, double coverage)
        {
            if (coverage <= 0.0 || color.A == 0) return;
            var srcA = (float)((color.A / 255.0) * Math.Clamp(coverage, 0.0, 1.0));
            if (srcA <= 1e-5f) return;
            var invA = 1.0f - srcA;
            var srcR = (color.R / 255.0f) * srcA;
            var srcG = (color.G / 255.0f) * srcA;
            var srcB = (color.B / 255.0f) * srcA;
            _r[idx] = srcR + _r[idx] * invA;
            _g[idx] = srcG + _g[idx] * invA;
            _b[idx] = srcB + _b[idx] * invA;
            _a[idx] = srcA + _a[idx] * invA;
        }

        private double CoverageFromSdf(double signedDistanceDip) =>
            Math.Clamp(0.5 - signedDistanceDip * _scale, 0.0, 1.0);

        public void FillRectCrisp(double x, double y, double w, double h, Rgba32 color)
        {
            if (w <= 0 || h <= 0 || color.A == 0) return;
            var x0 = Math.Clamp((int)Math.Round((x + _bleed) * _scale), 0, _width);
            var y0 = Math.Clamp((int)Math.Round((y + _bleed) * _scale), 0, _height);
            var x1 = Math.Clamp((int)Math.Round((x + w + _bleed) * _scale), 0, _width);
            var y1 = Math.Clamp((int)Math.Round((y + h + _bleed) * _scale), 0, _height);
            for (var py = y0; py < y1; py++)
            {
                var row = py * _width;
                for (var px = x0; px < x1; px++)
                {
                    BlendPixel(row + px, color, 1.0);
                }
            }
        }

        public void FillRect(double x, double y, double w, double h, Rgba32 color) =>
            FillRoundedRectGradient(x, y, w, h, 0.0, color, color);

        public void FillRoundedRectGradient(double x, double y, double w, double h, double radius, Rgba32 topColor, Rgba32 bottomColor)
        {
            if (w <= 0 || h <= 0 || (topColor.A == 0 && bottomColor.A == 0)) return;
            var r = Math.Clamp(radius, 0.0, Math.Min(w, h) * 0.5);
            var (x0, y0, x1, y1) = PixelBounds(x, y, x + w, y + h);
            var cx = x + w * 0.5;
            var cy = y + h * 0.5;
            var hx = w * 0.5;
            var hy = h * 0.5;
            for (var py = y0; py <= y1; py++)
            {
                var dyDip = ToDipY(py);
                var t = Math.Clamp((dyDip - y) / h, 0.0, 1.0);
                var color = LerpColor(topColor, bottomColor, t);
                var row = py * _width;
                for (var px = x0; px <= x1; px++)
                {
                    var d = RoundedBoxSdf(ToDipX(px) - cx, dyDip - cy, hx, hy, r);
                    var cov = CoverageFromSdf(d);
                    if (cov > 0.0) BlendPixel(row + px, color, cov);
                }
            }
        }

        public void StrokeRoundedRect(double x, double y, double w, double h, double radius, double lineWidth, Rgba32 color)
        {
            if (w <= 0 || h <= 0 || lineWidth <= 0 || color.A == 0) return;
            var r = Math.Clamp(radius, 0.0, Math.Min(w, h) * 0.5);
            var halfStroke = lineWidth * 0.5;
            var (x0, y0, x1, y1) = PixelBounds(x, y, x + w, y + h, padDip: halfStroke + 1.5);
            var cx = x + w * 0.5;
            var cy = y + h * 0.5;
            var hx = w * 0.5;
            var hy = h * 0.5;
            for (var py = y0; py <= y1; py++)
            {
                var dyDip = ToDipY(py);
                var row = py * _width;
                for (var px = x0; px <= x1; px++)
                {
                    var d = Math.Abs(RoundedBoxSdf(ToDipX(px) - cx, dyDip - cy, hx, hy, r)) - halfStroke;
                    var cov = CoverageFromSdf(d);
                    if (cov > 0.0) BlendPixel(row + px, color, cov);
                }
            }
        }

        public void FillCircle(double cx, double cy, double r, Rgba32 color)
        {
            if (r <= 0 || color.A == 0) return;
            var (x0, y0, x1, y1) = PixelBounds(cx - r, cy - r, cx + r, cy + r);
            for (var py = y0; py <= y1; py++)
            {
                var dy = ToDipY(py) - cy;
                var row = py * _width;
                for (var px = x0; px <= x1; px++)
                {
                    var dx = ToDipX(px) - cx;
                    var d = Math.Sqrt(dx * dx + dy * dy) - r;
                    var cov = CoverageFromSdf(d);
                    if (cov > 0.0) BlendPixel(row + px, color, cov);
                }
            }
        }

        public void StrokeCircle(double cx, double cy, double r, double lineWidth, Rgba32 color)
        {
            if (r <= 0 || lineWidth <= 0 || color.A == 0) return;
            var halfStroke = lineWidth * 0.5;
            var (x0, y0, x1, y1) = PixelBounds(cx - r, cy - r, cx + r, cy + r, padDip: halfStroke + 1.5);
            for (var py = y0; py <= y1; py++)
            {
                var dy = ToDipY(py) - cy;
                var row = py * _width;
                for (var px = x0; px <= x1; px++)
                {
                    var dx = ToDipX(px) - cx;
                    var d = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - r) - halfStroke;
                    var cov = CoverageFromSdf(d);
                    if (cov > 0.0) BlendPixel(row + px, color, cov);
                }
            }
        }

        public void StrokeLine(double x0, double y0, double x1, double y1, double lineWidth, Rgba32 color)
        {
            ReadOnlySpan<(double X, double Y)> pts = [(x0, y0), (x1, y1)];
            StrokePolyline(pts, lineWidth, color);
        }

        public void StrokeQuadBezier(double x0, double y0, double cx, double cy, double x1, double y1, double lineWidth, Rgba32 color)
        {
            const int steps = 14;
            Span<(double X, double Y)> pts = stackalloc (double, double)[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (double)steps;
                var u = 1.0 - t;
                pts[i] = (
                    u * u * x0 + 2.0 * u * t * cx + t * t * x1,
                    u * u * y0 + 2.0 * u * t * cy + t * t * y1);
            }
            StrokePolyline(pts, lineWidth, color);
        }

        public void StrokeCubicBezier(
            double x0, double y0,
            double c1x, double c1y,
            double c2x, double c2y,
            double x1, double y1,
            double lineWidth, Rgba32 color)
        {
            const int steps = 16;
            Span<(double X, double Y)> pts = stackalloc (double, double)[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (double)steps;
                var u = 1.0 - t;
                var uu = u * u;
                var tt = t * t;
                pts[i] = (
                    uu * u * x0 + 3.0 * uu * t * c1x + 3.0 * u * tt * c2x + tt * t * x1,
                    uu * u * y0 + 3.0 * uu * t * c1y + 3.0 * u * tt * c2y + tt * t * y1);
            }
            StrokePolyline(pts, lineWidth, color);
        }

        public void StrokePolygon(ReadOnlySpan<(double X, double Y)> vertices, double lineWidth, Rgba32 color)
        {
            if (vertices.Length < 2 || lineWidth <= 0 || color.A == 0) return;
            Span<(double X, double Y)> closed = stackalloc (double, double)[vertices.Length + 1];
            vertices.CopyTo(closed);
            closed[vertices.Length] = vertices[0];
            StrokePolyline(closed, lineWidth, color);
        }

        private void StrokePolyline(ReadOnlySpan<(double X, double Y)> pts, double lineWidth, Rgba32 color)
        {
            if (pts.Length < 2 || lineWidth <= 0 || color.A == 0) return;
            var halfStroke = lineWidth * 0.5;
            var minX = double.PositiveInfinity;
            var minY = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var maxY = double.NegativeInfinity;
            for (var i = 0; i < pts.Length; i++)
            {
                if (pts[i].X < minX) minX = pts[i].X;
                if (pts[i].Y < minY) minY = pts[i].Y;
                if (pts[i].X > maxX) maxX = pts[i].X;
                if (pts[i].Y > maxY) maxY = pts[i].Y;
            }
            var (px0, py0, px1, py1) = PixelBounds(minX, minY, maxX, maxY, padDip: halfStroke + 1.5);
            for (var py = py0; py <= py1; py++)
            {
                var dyDip = ToDipY(py);
                var row = py * _width;
                for (var px = px0; px <= px1; px++)
                {
                    var dxDip = ToDipX(px);
                    var minDist = double.PositiveInfinity;
                    for (var i = 0; i < pts.Length - 1; i++)
                    {
                        var d = DistanceToSegment(dxDip, dyDip, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y);
                        if (d < minDist) minDist = d;
                    }
                    var cov = CoverageFromSdf(minDist - halfStroke);
                    if (cov > 0.0) BlendPixel(row + px, color, cov);
                }
            }
        }

        public void FillPolygonGradient(ReadOnlySpan<(double X, double Y)> vertices, double topY, double bottomY, Rgba32 topColor, Rgba32 bottomColor)
        {
            if (vertices.Length < 3 || (topColor.A == 0 && bottomColor.A == 0)) return;
            var minX = double.PositiveInfinity;
            var minY = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var maxY = double.NegativeInfinity;
            for (var i = 0; i < vertices.Length; i++)
            {
                if (vertices[i].X < minX) minX = vertices[i].X;
                if (vertices[i].Y < minY) minY = vertices[i].Y;
                if (vertices[i].X > maxX) maxX = vertices[i].X;
                if (vertices[i].Y > maxY) maxY = vertices[i].Y;
            }
            var spanY = Math.Max(0.001, bottomY - topY);
            var (px0, py0, px1, py1) = PixelBounds(minX, minY, maxX, maxY);
            for (var py = py0; py <= py1; py++)
            {
                var dyDip = ToDipY(py);
                var color = LerpColor(topColor, bottomColor, Math.Clamp((dyDip - topY) / spanY, 0.0, 1.0));
                var row = py * _width;
                for (var px = px0; px <= px1; px++)
                {
                    var d = PolygonSdf(ToDipX(px), dyDip, vertices);
                    var cov = CoverageFromSdf(d);
                    if (cov > 0.0) BlendPixel(row + px, color, cov);
                }
            }
        }

        public void CompositeShadowOf(BgraCanvas source, Rgba32 shadowColor, double radiusDip, double offsetXDip, double offsetYDip)
        {
            if (shadowColor.A == 0) return;

            var dxPx = (int)Math.Round(offsetXDip * _scale);
            var dyPx = (int)Math.Round(offsetYDip * _scale);

            // 先扫描前景非透明紧凑包围盒，仅对脏区域 + 高斯半径范围执行卷积并使用 ArrayPool 复用水池，
            // 避免 184×50 DIP 宽画布在 250–300% DPI 下全画布 23-tap 卷积与 MB 级临时数组分配。
            var minX = _width;
            var minY = _height;
            var maxX = -1;
            var maxY = -1;
            for (var sy = 0; sy < _height; sy++)
            {
                var py = sy + dyPx;
                if (py < 0 || py >= _height) continue;
                var srcRow = sy * _width;
                for (var sx = 0; sx < _width; sx++)
                {
                    if (source._a[srcRow + sx] <= 1e-5f) continue;
                    var px = sx + dxPx;
                    if (px < 0 || px >= _width) continue;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                }
            }
            if (maxX < minX || maxY < minY) return;

            var blur = radiusDip > 0.05;
            var sigmaPx = radiusDip * _scale;
            var kernelRadius = blur ? Math.Clamp((int)Math.Ceiling(sigmaPx * 2.2), 1, 12) : 0;

            var roiX0 = Math.Max(0, minX - kernelRadius);
            var roiY0 = Math.Max(0, minY - kernelRadius);
            var roiX1 = Math.Min(_width - 1, maxX + kernelRadius);
            var roiY1 = Math.Min(_height - 1, maxY + kernelRadius);
            var roiW = roiX1 - roiX0 + 1;
            var roiH = roiY1 - roiY0 + 1;
            var roiCount = roiW * roiH;

            var alphaMask = System.Buffers.ArrayPool<float>.Shared.Rent(roiCount);
            float[]? temp = null;
            try
            {
                Array.Clear(alphaMask, 0, roiCount);
                for (var py = minY; py <= maxY; py++)
                {
                    var sy = py - dyPx;
                    var dstRow = (py - roiY0) * roiW;
                    var srcRow = sy * _width;
                    for (var px = minX; px <= maxX; px++)
                    {
                        var sx = px - dxPx;
                        alphaMask[dstRow + (px - roiX0)] = source._a[srcRow + sx];
                    }
                }

                if (blur)
                {
                    var kernel = BuildGaussianKernel(kernelRadius, Math.Max(0.35, sigmaPx));
                    temp = System.Buffers.ArrayPool<float>.Shared.Rent(roiCount);
                    Array.Clear(temp, 0, roiCount);

                    // 水平分离卷积（仅处理非零行范围 [minY..maxY]）
                    for (var py = minY; py <= maxY; py++)
                    {
                        var ry = py - roiY0;
                        var row = ry * roiW;
                        for (var rx = 0; rx < roiW; rx++)
                        {
                            var sum = 0.0f;
                            for (var k = -kernelRadius; k <= kernelRadius; k++)
                            {
                                var sx = Math.Clamp(rx + k, 0, roiW - 1);
                                sum += alphaMask[row + sx] * kernel[k + kernelRadius];
                            }
                            temp[row + rx] = sum;
                        }
                    }

                    // 垂直分离卷积
                    for (var ry = 0; ry < roiH; ry++)
                    {
                        var row = ry * roiW;
                        for (var rx = 0; rx < roiW; rx++)
                        {
                            var sum = 0.0f;
                            for (var k = -kernelRadius; k <= kernelRadius; k++)
                            {
                                var sy = Math.Clamp(ry + k, 0, roiH - 1);
                                sum += temp[sy * roiW + rx] * kernel[k + kernelRadius];
                            }
                            alphaMask[row + rx] = sum;
                        }
                    }
                }

                for (var ry = 0; ry < roiH; ry++)
                {
                    var roiRow = ry * roiW;
                    var dstRow = (roiY0 + ry) * _width + roiX0;
                    for (var rx = 0; rx < roiW; rx++)
                    {
                        var mask = alphaMask[roiRow + rx];
                        if (mask > 1e-4f) BlendPixel(dstRow + rx, shadowColor, mask);
                    }
                }
            }
            finally
            {
                System.Buffers.ArrayPool<float>.Shared.Return(alphaMask);
                if (temp is not null) System.Buffers.ArrayPool<float>.Shared.Return(temp);
            }
        }

        public void CompositeOver(BgraCanvas top)
        {
            var count = _width * _height;
            for (var i = 0; i < count; i++)
            {
                var srcA = top._a[i];
                if (srcA <= 1e-5f) continue;
                var invA = 1.0f - srcA;
                _r[i] = top._r[i] + _r[i] * invA;
                _g[i] = top._g[i] + _g[i] * invA;
                _b[i] = top._b[i] + _b[i] * invA;
                _a[i] = srcA + _a[i] * invA;
            }
        }

        public byte[] ToPremultipliedBgra()
        {
            var count = _width * _height;
            var pixels = new byte[checked(count * 4)];
            for (var i = 0; i < count; i++)
            {
                var aByte = ClampByte(_a[i] * 255.0f);
                if (aByte == 0) continue;
                var offset = i * 4;
                pixels[offset] = Math.Min(aByte, ClampByte(_b[i] * 255.0f));
                pixels[offset + 1] = Math.Min(aByte, ClampByte(_g[i] * 255.0f));
                pixels[offset + 2] = Math.Min(aByte, ClampByte(_r[i] * 255.0f));
                pixels[offset + 3] = aByte;
            }
            return pixels;
        }

        private static byte ClampByte(float value) =>
            (byte)Math.Clamp((int)Math.Round(value), 0, 255);

        private static float[] BuildGaussianKernel(int radius, double sigma)
        {
            var kernel = new float[radius * 2 + 1];
            var twoSigmaSq = 2.0 * sigma * sigma;
            var sum = 0.0;
            for (var i = -radius; i <= radius; i++)
            {
                var w = Math.Exp(-(i * i) / twoSigmaSq);
                kernel[i + radius] = (float)w;
                sum += w;
            }
            var inv = (float)(1.0 / sum);
            for (var i = 0; i < kernel.Length; i++) kernel[i] *= inv;
            return kernel;
        }

        private static Rgba32 LerpColor(Rgba32 a, Rgba32 b, double t) => new(
            (byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.A + (b.A - a.A) * t), 0, 255));

        private static double RoundedBoxSdf(double px, double py, double hx, double hy, double r)
        {
            var qx = Math.Abs(px) - hx + r;
            var qy = Math.Abs(py) - hy + r;
            var dx = Math.Max(0.0, qx);
            var dy = Math.Max(0.0, qy);
            return Math.Sqrt(dx * dx + dy * dy) + Math.Min(0.0, Math.Max(qx, qy)) - r;
        }

        private static double DistanceToSegment(double px, double py, double ax, double ay, double bx, double by)
        {
            var abx = bx - ax;
            var aby = by - ay;
            var lenSq = abx * abx + aby * aby;
            if (lenSq <= 1e-12)
            {
                var dx0 = px - ax;
                var dy0 = py - ay;
                return Math.Sqrt(dx0 * dx0 + dy0 * dy0);
            }
            var t = Math.Clamp(((px - ax) * abx + (py - ay) * aby) / lenSq, 0.0, 1.0);
            var dx = px - (ax + t * abx);
            var dy = py - (ay + t * aby);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double PolygonSdf(double px, double py, ReadOnlySpan<(double X, double Y)> v)
        {
            var minDist = double.PositiveInfinity;
            var inside = false;
            var n = v.Length;
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                var (ax, ay) = v[i];
                var (bx, by) = v[j];
                var d = DistanceToSegment(px, py, ax, ay, bx, by);
                if (d < minDist) minDist = d;
                if (((ay > py) != (by > py)) && (px < (bx - ax) * (py - ay) / (by - ay) + ax))
                {
                    inside = !inside;
                }
            }
            return inside ? -minDist : minDist;
        }
    }
}
