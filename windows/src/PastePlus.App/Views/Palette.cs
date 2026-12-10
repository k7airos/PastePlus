using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Settings;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace PastePlus.App.Views;

/// <summary>
/// 两层主题的界面配色，与 mac 版 PanelDesign 的 5 套形态 + 9 套配色方案一一对应。
/// 界面全部用代码构建，主题切换时各窗口按新的 Palette 刷新可见部分。
/// </summary>
internal sealed record Palette
{
    public sealed record StyleInfo(ThemeStyle Style, string NameZh, string NameEn, string SubtitleZh, string SubtitleEn)
    {
        public string DisplayName => L(NameZh, NameEn);
        public string DisplaySubtitle => L(SubtitleZh, SubtitleEn);
    }

    public static IReadOnlyList<StyleInfo> Styles { get; } =
    [
        new(ThemeStyle.Standard, "默认现代", "Standard", "柔和圆角", "Soft & Rounded"),
        new(ThemeStyle.Glass, "流光玻璃", "Liquid Glass", "透光镜面", "Translucent"),
        new(ThemeStyle.Cyberpunk, "赛博朋克", "Cyberpunk", "切角网格", "Chamfered HUD"),
        new(ThemeStyle.Pixel, "像素背包", "Pixel Pack", "像素硬边", "Retro Bevel"),
        new(ThemeStyle.Brutalism, "粗野主义", "Brutalism", "极简粗框", "Raw Sharp"),
    ];

    public static StyleInfo StyleMetadata(ThemeStyle style)
    {
        foreach (var info in Styles)
        {
            if (info.Style == style) return info;
        }
        return Styles[0];
    }

    public static Color AnnotationColor(uint rgb) => Hex(rgb);

    public static Color GroupColor(int index) =>
        Hex(Core.Models.ClipboardGroupPalette.ColorRgb[Core.Models.ClipboardGroupPalette.Normalize(index)]);

    public required ThemeStyle Style { get; init; }
    public required ThemePaletteId PaletteId { get; init; }
    public required AppTheme ThemeId { get; init; }
    public required string Code { get; init; }
    public required string NameZh { get; init; }
    public required string NameEn { get; init; }
    public string DisplayName => L(NameZh, NameEn);

    public required bool IsDark { get; init; }
    public required Color BgBase { get; init; }
    public required Color BgElevated { get; init; }
    public required Color BgHighlight { get; init; }
    public required Color BgHover { get; init; }
    public required Color BgSidebar { get; init; }
    public required Color TextPrimary { get; init; }
    public required Color TextSecondary { get; init; }
    public required Color TextMuted { get; init; }
    public required Color TextDim { get; init; }
    public required Color Border { get; init; }
    public required Color BorderSubtle { get; init; }
    public required Color Accent { get; init; }
    public required Color AccentSecondary { get; init; }
    public required Color AccentForeground { get; init; }
    public required Color Danger { get; init; }
    public required Color Success { get; init; }
    public required Color Warning { get; init; }
    public required Color KindText { get; init; }
    public required Color KindLink { get; init; }
    public required Color KindImage { get; init; }
    public required Color QrTint { get; init; }

    public double CardCorner { get; init; } = 12;
    public double HangingCardCorner { get; init; } = 10;
    public double ControlCorner { get; init; } = 9;
    public double PillCorner { get; init; } = 14;
    public double PanelCorner { get; init; } = 18;
    public double SelectionBorderWidth { get; init; } = 1.5;
    public double AccentBarWidth { get; init; } = 3;
    public double ElevatedShadowOpacity { get; init; } = 0.32;
    /// <summary>全部 5 套主题形态均支持 50%–100% 通用表面不透明度与系统毛玻璃。</summary>
    public bool SupportsTranslucency { get; init; } = true;
    /// <summary>当前生效的表面不透明度（0.50–1.00）。</summary>
    public double SurfaceOpacity { get; init; } = ThemeSurfaceOpacity.MaximumOpacity;
    /// <summary>当前是否处于半透明状态（低于 99.5% 时普通窗口自动启用系统毛玻璃）。</summary>
    public bool IsTranslucent => ThemeSurfaceOpacity.IsTranslucent(SurfaceOpacity);
    /// <summary>普通窗口在半透明时启用系统 DesktopAcrylicBackdrop（严禁覆盖晾衣架 TransparentBackdrop）。</summary>
    public bool UsesWindowAcrylic => SupportsTranslucency && IsTranslucent;
    public bool UsesHardShadow { get; init; }
    public bool UsesMonospaceLabels { get; init; }
    public bool UsesFlatSelectionAccent { get; init; }
    public Color ShadowColor { get; init; } = Color.FromArgb(0xFF, 0, 0, 0);
    public double SurfaceSolidity { get; init; }

    public static readonly Palette Ink = new()
    {
        Style = ThemeStyle.Standard,
        PaletteId = ThemePaletteId.Ink,
        ThemeId = AppTheme.Ink,
        Code = "ink",
        NameZh = "暗夜墨色",
        NameEn = "Midnight Ink",
        IsDark = true,
        BgBase = Hex(0x0B0E14),
        BgElevated = Hex(0x121722),
        BgHighlight = Hex(0x1A2230),
        BgHover = Hex(0x253044),
        BgSidebar = Hex(0x0F131C),
        TextPrimary = Hex(0xEEF2F8),
        TextSecondary = Hex(0xC7D0DF),
        TextMuted = Hex(0x8390A3),
        TextDim = Hex(0x5F6B7C),
        Border = Hex(0x2D394D),
        BorderSubtle = Color.FromArgb(19, 255, 255, 255), // 白 @0.075
        Accent = Hex(0xBB9AF7),
        AccentSecondary = Hex(0x7AA2F7),
        AccentForeground = Hex(0x101624),
        Danger = Hex(0xFF7A90),
        Success = Hex(0x73D5A2),
        Warning = Hex(0xF5C76A),
        KindText = Hex(0x78A9FF),
        KindLink = Hex(0xA995FF),
        KindImage = Hex(0x63C8BE),
        QrTint = Hex(0xB08CFF),
        CardCorner = 12,
        HangingCardCorner = 10,
        ControlCorner = 9,
        PillCorner = 14,
        PanelCorner = 18,
        SelectionBorderWidth = 1.5,
        AccentBarWidth = 3,
        ElevatedShadowOpacity = 0.32,
        UsesHardShadow = false,
        ShadowColor = Color.FromArgb(0xFF, 0, 0, 0),
    };

    public static readonly Palette Paper = new()
    {
        Style = ThemeStyle.Standard,
        PaletteId = ThemePaletteId.Paper,
        ThemeId = AppTheme.Paper,
        Code = "paper",
        NameZh = "晨雾微光",
        NameEn = "Morning Paper",
        IsDark = false,
        BgBase = Hex(0xF2F4F8),
        BgElevated = Hex(0xFFFFFF),
        BgHighlight = Hex(0xE9EDF4),
        BgHover = Hex(0xDDE4EE),
        BgSidebar = Hex(0xECEFF5),
        TextPrimary = Hex(0x1B2430),
        TextSecondary = Hex(0x3A4656),
        TextMuted = Hex(0x6F7D90),
        TextDim = Hex(0x9BA6B4),
        Border = Hex(0xC9D2DE),
        BorderSubtle = Color.FromArgb(18, 0, 0, 0), // 黑 @0.07
        Accent = Hex(0x586FD6),
        AccentSecondary = Hex(0x2B858A),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xC94B67),
        Success = Hex(0x27865E),
        Warning = Hex(0xA56B00),
        KindText = Hex(0x386FC5),
        KindLink = Hex(0x7556B8),
        KindImage = Hex(0x267F78),
        QrTint = Hex(0x7659B5),
        CardCorner = 12,
        HangingCardCorner = 10,
        ControlCorner = 9,
        PillCorner = 14,
        PanelCorner = 18,
        SelectionBorderWidth = 1.5,
        AccentBarWidth = 3,
        ElevatedShadowOpacity = 0.11,
        UsesHardShadow = false,
        ShadowColor = Color.FromArgb(0xFF, 0, 0, 0),
    };

    public static readonly Palette Sakura = new()
    {
        Style = ThemeStyle.Standard,
        PaletteId = ThemePaletteId.Sakura,
        ThemeId = AppTheme.Sakura,
        Code = "sakura",
        NameZh = "绯樱和纸",
        NameEn = "Sakura Paper",
        IsDark = false,
        BgBase = Hex(0xFFF7FA),
        BgElevated = Hex(0xFFFFFF),
        BgHighlight = Hex(0xFFEBF2),
        BgHover = Hex(0xFFE0EC),
        BgSidebar = Hex(0xFFF2F7),
        TextPrimary = Hex(0x2E2429),
        TextSecondary = Hex(0x5C4D55),
        TextMuted = Hex(0x877680),
        TextDim = Hex(0xB3A2AC),
        Border = Hex(0xFAD3E1),
        BorderSubtle = Color.FromArgb(31, 0xEE, 0x5E, 0x8F), // 0xEE5E8F @0.12
        Accent = Hex(0xEE5E8F),
        AccentSecondary = Hex(0xE66E85),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xDF465B),
        Success = Hex(0x2FA075),
        Warning = Hex(0xC47E19),
        KindText = Hex(0x4B84CE),
        KindLink = Hex(0x8D6CD8),
        KindImage = Hex(0x2F9E8F),
        QrTint = Hex(0xE35D8D),
        CardCorner = 12,
        HangingCardCorner = 10,
        ControlCorner = 9,
        PillCorner = 14,
        PanelCorner = 18,
        SelectionBorderWidth = 1.5,
        AccentBarWidth = 3,
        ElevatedShadowOpacity = 0.08,
        UsesHardShadow = false,
        ShadowColor = Color.FromArgb(0xFF, 0, 0, 0),
    };

    public static readonly Palette GlassLight = new()
    {
        Style = ThemeStyle.Glass,
        PaletteId = ThemePaletteId.GlassLight,
        ThemeId = AppTheme.Glass,
        Code = "glassLight",
        NameZh = "冰蓝流光",
        NameEn = "Frosted Ice",
        IsDark = false,
        SurfaceOpacity = ThemeSurfaceOpacity.GlassDefaultOpacity,
        BgBase = Hex(0xEAF3FD),
        BgElevated = Color.FromArgb(148, 255, 255, 255), // 白 @0.58
        BgHighlight = Color.FromArgb(107, 255, 255, 255), // 白 @0.42
        BgHover = Color.FromArgb(173, 255, 255, 255), // 白 @0.68
        BgSidebar = Color.FromArgb(158, 0xED, 0xF6, 0xFF), // 0xEDF6FF @0.62
        TextPrimary = Hex(0x102033),
        TextSecondary = Hex(0x34475D),
        TextMuted = Hex(0x64778D),
        TextDim = Hex(0x8A9AAF),
        // 与 mac 差异：mac 在真实毛玻璃上用 white@0.82 描边；WinUI 上部分表面无原生模糊，改用冰蓝描边保证控件边界清晰可读。
        Border = Color.FromArgb(230, 0xC4, 0xD9, 0xF0), // 0xC4D9F0 @0.90
        BorderSubtle = Color.FromArgb(31, 0x10, 0x20, 0x33), // 0x102033 @0.12
        Accent = Hex(0x0A84FF),
        AccentSecondary = Hex(0x6E5CF6),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xD92D55),
        Success = Hex(0x16845B),
        Warning = Hex(0xA96700),
        KindText = Hex(0x0A72D8),
        KindLink = Hex(0x6750C9),
        KindImage = Hex(0x148072),
        QrTint = Hex(0x735ACB),
        CardCorner = 16,
        HangingCardCorner = 14,
        ControlCorner = 12,
        PillCorner = 14,
        PanelCorner = 20,
        SelectionBorderWidth = 1.5,
        AccentBarWidth = 3,
        ElevatedShadowOpacity = 0.13,
    };

    public static readonly Palette GlassDark = new()
    {
        Style = ThemeStyle.Glass,
        PaletteId = ThemePaletteId.GlassDark,
        ThemeId = AppTheme.Glass,
        Code = "glassDark",
        NameZh = "曜石流光",
        NameEn = "Obsidian Glass",
        IsDark = true,
        SurfaceOpacity = ThemeSurfaceOpacity.GlassDefaultOpacity,
        BgBase = Hex(0x0D1420),
        BgElevated = Color.FromArgb(158, 0x18, 0x23, 0x36), // 0x182336 @0.62
        BgHighlight = Color.FromArgb(122, 0x22, 0x30, 0x47), // 0x223047 @0.48
        BgHover = Color.FromArgb(184, 0x2B, 0x3D, 0x59), // 0x2B3D59 @0.72
        BgSidebar = Color.FromArgb(168, 0x10, 0x19, 0x29), // 0x101929 @0.66
        TextPrimary = Hex(0xEEF5FF),
        TextSecondary = Hex(0xC1D1E6),
        TextMuted = Hex(0x8498B3),
        TextDim = Hex(0x5B6F8A),
        Border = Color.FromArgb(61, 255, 255, 255), // 白 @0.24
        BorderSubtle = Color.FromArgb(36, 255, 255, 255), // 白 @0.14
        Accent = Hex(0x38A3FF),
        AccentSecondary = Hex(0x8F7BFF),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xFF6B8B),
        Success = Hex(0x4ADE9B),
        Warning = Hex(0xFBBF49),
        KindText = Hex(0x60B2FF),
        KindLink = Hex(0xA896FF),
        KindImage = Hex(0x4FD1C5),
        QrTint = Hex(0xA28BFF),
        CardCorner = 16,
        HangingCardCorner = 14,
        ControlCorner = 12,
        PillCorner = 14,
        PanelCorner = 20,
        SelectionBorderWidth = 1.5,
        AccentBarWidth = 3,
        ElevatedShadowOpacity = 0.34,
    };

    public static readonly Palette CyberNight = new()
    {
        Style = ThemeStyle.Cyberpunk,
        PaletteId = ThemePaletteId.CyberNight,
        ThemeId = AppTheme.Blueprint,
        Code = "cyberNight",
        NameZh = "夜城霓虹",
        NameEn = "Night City",
        IsDark = true,
        BgBase = Hex(0x08090B),
        BgElevated = Hex(0x12161C),
        BgHighlight = Hex(0x1B222B),
        BgHover = Hex(0x252E38),
        BgSidebar = Hex(0x0D1014),
        TextPrimary = Hex(0xEAFBFF),
        TextSecondary = Hex(0xC3D4D9),
        TextMuted = Hex(0x82949B),
        TextDim = Hex(0x536168),
        Border = Hex(0x168D99),
        BorderSubtle = Color.FromArgb(61, 0x00, 0xF0, 0xFF), // 0x00F0FF @0.24
        Accent = Hex(0xFCEE0A),
        AccentSecondary = Hex(0x00F0FF),
        AccentForeground = Hex(0x08090B),
        Danger = Hex(0xFF2A4F),
        Success = Hex(0x34F5A4),
        Warning = Hex(0xFCEE0A),
        KindText = Hex(0x00F0FF),
        KindLink = Hex(0xB892FF),
        KindImage = Hex(0x34F5A4),
        QrTint = Hex(0xFF2A4F),
        CardCorner = 8,
        HangingCardCorner = 6,
        ControlCorner = 6,
        PillCorner = 6,
        PanelCorner = 14,
        SelectionBorderWidth = 1.5,
        AccentBarWidth = 3,
        ElevatedShadowOpacity = 0.34,
        UsesMonospaceLabels = true,
    };

    public static readonly Palette PixelNight = new()
    {
        Style = ThemeStyle.Pixel,
        PaletteId = ThemePaletteId.PixelNight,
        ThemeId = AppTheme.Pixel,
        Code = "pixelNight",
        NameZh = "暗夜地牢",
        NameEn = "Retro RPG",
        IsDark = true,
        UsesHardShadow = true,
        UsesMonospaceLabels = true,
        BgBase = Hex(0x17182B),
        BgElevated = Hex(0x262A43),
        BgHighlight = Hex(0x343B5A),
        BgHover = Hex(0x465273),
        BgSidebar = Hex(0x111322),
        TextPrimary = Hex(0xFFF3C4),
        TextSecondary = Hex(0xCAD1C5),
        TextMuted = Hex(0x8B9BB4),
        TextDim = Hex(0x596681),
        // 与 mac 差异：mac 使用深色外框 + 内斜角双描边；WinUI Border 为单层描边，用 #596681 兼顾轮廓与对比度。
        Border = Hex(0x596681),
        BorderSubtle = Color.FromArgb(140, 0x59, 0x66, 0x81), // 0x596681 @0.55
        Accent = Hex(0xFFD35A),
        AccentSecondary = Hex(0x55C4D3),
        AccentForeground = Hex(0x17182B),
        Danger = Hex(0xE05263),
        Success = Hex(0x64C260),
        Warning = Hex(0xF29B42),
        KindText = Hex(0x55C4D3),
        KindLink = Hex(0xA98AD4),
        KindImage = Hex(0x64C260),
        QrTint = Hex(0xFFD35A),
        CardCorner = 0,
        HangingCardCorner = 0,
        ControlCorner = 0,
        PillCorner = 0,
        PanelCorner = 0,
        SelectionBorderWidth = 2.0,
        AccentBarWidth = 4,
        ElevatedShadowOpacity = 0.78,
        ShadowColor = Hex(0x0B0D18),
    };

    public static readonly Palette BrutalDark = new()
    {
        Style = ThemeStyle.Brutalism,
        PaletteId = ThemePaletteId.BrutalDark,
        ThemeId = AppTheme.Brutalism,
        Code = "brutalDark",
        NameZh = "暗黑工业",
        NameEn = "Carbon Signal",
        IsDark = true,
        UsesMonospaceLabels = true,
        UsesFlatSelectionAccent = true,
        BgBase = Hex(0x0A0A0A),
        BgElevated = Hex(0x0A0A0A),
        BgHighlight = Hex(0x171717),
        BgHover = Hex(0x242424),
        BgSidebar = Hex(0x0A0A0A),
        TextPrimary = Hex(0xFFFFFF),
        TextSecondary = Hex(0xFFFFFF),
        TextMuted = Color.FromArgb(184, 255, 255, 255), // 白 @0.72
        TextDim = Color.FromArgb(117, 255, 255, 255), // 白 @0.46
        Border = Color.FromArgb(107, 255, 255, 255), // 白 @0.42
        BorderSubtle = Color.FromArgb(64, 255, 255, 255), // 白 @0.25
        Accent = Hex(0xF25C2A),
        AccentSecondary = Hex(0x38D9E8),
        AccentForeground = Hex(0x0A0A0A),
        Danger = Hex(0xFF3B5C),
        Success = Hex(0x2CE59B),
        Warning = Hex(0xF5A623),
        KindText = Hex(0x38D9E8),
        KindLink = Hex(0xFF6B8B),
        KindImage = Hex(0xF25C2A),
        QrTint = Hex(0x38D9E8),
        CardCorner = 0,
        HangingCardCorner = 0,
        ControlCorner = 0,
        PillCorner = 0,
        PanelCorner = 0,
        SelectionBorderWidth = 2.0,
        AccentBarWidth = 6,
        ElevatedShadowOpacity = 0,
    };

    public static readonly Palette BrutalLight = new()
    {
        Style = ThemeStyle.Brutalism,
        PaletteId = ThemePaletteId.BrutalLight,
        ThemeId = AppTheme.Brutalism,
        Code = "brutalLight",
        NameZh = "报刊白纸",
        NameEn = "Newsprint",
        IsDark = false,
        UsesMonospaceLabels = true,
        UsesFlatSelectionAccent = true,
        BgBase = Hex(0xF5F3EC),
        BgElevated = Hex(0xFFFFFF),
        BgHighlight = Hex(0xEAE6DC),
        BgHover = Hex(0xDDD7C9),
        BgSidebar = Hex(0xEFECE3),
        TextPrimary = Hex(0x0A0A0A),
        TextSecondary = Hex(0x1F1F1F),
        TextMuted = Hex(0x525252),
        TextDim = Hex(0x7A7A7A),
        Border = Hex(0x0A0A0A),
        BorderSubtle = Color.FromArgb(115, 0x0A, 0x0A, 0x0A), // 0x0A0A0A @0.45
        Accent = Hex(0xD9381E),
        AccentSecondary = Hex(0x1D4ED8),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xC81E3A),
        Success = Hex(0x0F7A53),
        Warning = Hex(0xB85D00),
        KindText = Hex(0x1D4ED8),
        KindLink = Hex(0xB8255F),
        KindImage = Hex(0x0F7A53),
        QrTint = Hex(0x1D4ED8),
        CardCorner = 0,
        HangingCardCorner = 0,
        ControlCorner = 0,
        PillCorner = 0,
        PanelCorner = 0,
        SelectionBorderWidth = 2.0,
        AccentBarWidth = 6,
        ElevatedShadowOpacity = 0,
    };

    // 兼容旧静态别名，保证外部未修改窗口文件无缝编译。
    public static Palette Glass => GlassLight;
    public static Palette Blueprint => CyberNight;
    public static Palette Pixel => PixelNight;
    public static Palette Brutalism => BrutalDark;

    public static IReadOnlyList<Palette> All { get; } =
    [
        Ink, Paper, Sakura, GlassLight, GlassDark, CyberNight, PixelNight, BrutalDark, BrutalLight,
    ];

    public static Palette ForPalette(ThemePaletteId paletteId) => paletteId switch
    {
        ThemePaletteId.Ink => Ink,
        ThemePaletteId.Paper => Paper,
        ThemePaletteId.Sakura => Sakura,
        ThemePaletteId.GlassLight => GlassLight,
        ThemePaletteId.GlassDark => GlassDark,
        ThemePaletteId.CyberNight => CyberNight,
        ThemePaletteId.PixelNight => PixelNight,
        ThemePaletteId.BrutalDark => BrutalDark,
        ThemePaletteId.BrutalLight => BrutalLight,
        _ => Ink,
    };

    /// <summary>按两层主题形态、形态内配色选择（含跟随系统）与通用表面不透明度（50%–100%）解析调色板。</summary>
    public static Palette For(ThemeStyle style, ThemeColorSelection selection, double surfaceOpacity, bool? systemPrefersDark = null)
    {
        var paletteId = style.ResolvePalette(selection, systemPrefersDark ?? SystemPrefersDark());
        return ForPalette(paletteId).ApplyingSurfaceOpacity(surfaceOpacity);
    }

    public static Palette For(AppSettings settings) =>
        For(settings.ThemeStyle, settings.ThemeColorSelection, settings.CurrentSurfaceOpacity);

    /// <summary>兼容旧接口：按一维 <see cref="AppTheme"/> 与旧版实度解析调色板。</summary>
    public static Palette For(AppTheme theme, double surfaceSolidity = 0)
    {
        var (style, selection) = theme.ToThemeComponents();
        var opacity = ThemeSurfaceOpacity.OpacityFromLegacySolidity(surfaceSolidity, style);
        return For(style, selection, opacity);
    }

    /// <summary>按通用表面不透明度（0.50–1.00）调整全部表面背景色 alpha；文字、图标与边框始终 100% 清晰。</summary>
    public Palette ApplyingSurfaceOpacity(double opacity)
    {
        var target = ThemeSurfaceOpacity.ClampedOpacity(opacity);
        var solidity = ThemeSurfaceOpacity.LegacySolidityFromOpacity(target, Style);
        if (Style != ThemeStyle.Glass && target >= 0.999)
        {
            return this with { SurfaceOpacity = target, SurfaceSolidity = solidity };
        }
        Color Adjust(Color color, bool isElevated)
        {
            var resolved = ThemeSurfaceOpacity.EffectiveAlpha(color.A / 255.0, target, Style, isElevated);
            return Color.FromArgb((byte)Math.Clamp(Math.Round(resolved * 255.0), 0, 255), color.R, color.G, color.B);
        }
        return this with
        {
            BgBase = Adjust(BgBase, isElevated: false),
            BgElevated = Adjust(BgElevated, isElevated: true),
            BgHighlight = Adjust(BgHighlight, isElevated: false),
            BgHover = Adjust(BgHover, isElevated: true),
            BgSidebar = Adjust(BgSidebar, isElevated: false),
            SurfaceOpacity = target,
            SurfaceSolidity = solidity,
        };
    }

    /// <summary>兼容旧接口：按旧版 solidity（0..1）推进表面不透明度。</summary>
    public Palette ApplyingSurfaceSolidity(double solidity) =>
        ApplyingSurfaceOpacity(ThemeSurfaceOpacity.OpacityFromLegacySolidity(solidity, Style));

    public ElementTheme ElementTheme => IsDark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>选中项的填充：硬阴影（像素）主题用实色 bgHighlight，其余用 accent @0.14。</summary>
    public Color SelectedFill => UsesHardShadow ? BgHighlight : Alpha(Accent, 0.14);

    /// <summary>按下态的填充：硬阴影（像素）主题用实色 bgHover，其余用 accent @0.20。</summary>
    public Color PressedFill => UsesHardShadow ? BgHover : Alpha(Accent, 0.20);

    public Color KindTint(Core.Models.ClipboardKind kind) => kind switch
    {
        Core.Models.ClipboardKind.Link => KindLink,
        Core.Models.ClipboardKind.Image => KindImage,
        _ => KindText,
    };

    /// <summary>把半透明前景色合成到不透明背景色上，供不支持半透明底板的阴影宿主等处使用。</summary>
    public static Color OpaqueComposite(Color foreground, Color background)
    {
        if (foreground.A >= 255) return foreground;
        var a = foreground.A / 255.0;
        var inv = 1.0 - a;
        byte Blend(byte fg, byte bg) => (byte)Math.Clamp(Math.Round(fg * a + bg * inv), 0, 255);
        return Color.FromArgb(0xFF, Blend(foreground.R, background.R), Blend(foreground.G, background.G), Blend(foreground.B, background.B));
    }

    /// <summary>计算流光玻璃（冰蓝 / 曜石）的 3 段窗口渐变底色，供创建画刷与原地更新共用。</summary>
    public static (Color Stop0, Color Stop1, Color Stop2) GlassWindowBackdropColors(
        Palette palette,
        bool hasNativeAcrylic,
        bool useElevatedRoot = false)
    {
        var translucent = hasNativeAcrylic && palette.IsTranslucent;
        var alpha = translucent
            ? (byte)Math.Clamp(
                Math.Round(ThemeSurfaceOpacity.EffectiveAlpha(useElevatedRoot ? 0.68 : 0.60, palette.SurfaceOpacity, ThemeStyle.Glass) * 255.0),
                0,
                255)
            : (byte)0xFF;
        Color Tint(byte r, byte g, byte b) => Color.FromArgb(alpha, r, g, b);
        if (palette.IsDark)
        {
            return (Tint(0x0D, 0x16, 0x26), Tint(0x11, 0x1C, 0x30), Tint(0x17, 0x1B, 0x33));
        }
        return (Tint(0xEC, 0xF5, 0xFF), Tint(0xE6, 0xF0, 0xFD), Tint(0xEC, 0xEA, 0xFD));
    }

    /// <summary>流光玻璃主题（亮色冰蓝 / 暗色曜石）的窗口底色渐变：有原生亚克力且半透明时叠加，否则回退不透明渐变。</summary>
    public static LinearGradientBrush GlassWindowBackdropBrush(Palette palette, bool hasNativeAcrylic, bool useElevatedRoot = false)
    {
        var (stop0, stop1, stop2) = GlassWindowBackdropColors(palette, hasNativeAcrylic, useElevatedRoot);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = stop0, Offset = 0 },
                new GradientStop { Color = stop1, Offset = 0.55 },
                new GradientStop { Color = stop2, Offset = 1 },
            },
        };
    }

    /// <summary>卡片表面画刷：流光玻璃未选中时带轻微磨砂高光，其余形态返回带当前表面不透明度的纯色画刷。</summary>
    public static Brush CardSurfaceBrush(Palette palette, bool selected)
    {
        if (selected || palette.Style != ThemeStyle.Glass)
        {
            return Brush(selected ? palette.SelectedFill : palette.BgElevated);
        }
        var topAlpha = (byte)Math.Clamp(
            Math.Round(ThemeSurfaceOpacity.EffectiveAlpha(palette.IsDark ? 0.74 : 0.72, palette.SurfaceOpacity, ThemeStyle.Glass) * 255.0),
            0,
            255);
        var topColor = palette.IsDark
            ? Color.FromArgb(topAlpha, 0x24, 0x34, 0x4D)
            : Color.FromArgb(topAlpha, 255, 255, 255);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = topColor, Offset = 0 },
                new GradientStop { Color = palette.BgElevated, Offset = 1 },
            },
        };
    }

    /// <summary>卡片描边画刷：流光玻璃常态返回对角高光渐变，选中/悬停及其他形态返回纯色画刷。</summary>
    public static Brush CardBorderBrush(Palette palette, bool selected, bool hover)
    {
        if (selected) return Brush(palette.Accent);
        if (hover) return Brush(palette.Accent, 0.40);
        if (palette.Style == ThemeStyle.Glass)
        {
            if (palette.IsDark)
            {
                return new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(72, 255, 255, 255), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(107, 0x4C, 0x6B, 0x94), Offset = 0.52 },
                        new GradientStop { Color = Alpha(palette.AccentSecondary, 0.32), Offset = 1 },
                    },
                };
            }
            return new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(235, 255, 255, 255), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(224, 0xC4, 0xD9, 0xF0), Offset = 0.52 },
                    new GradientStop { Color = Alpha(palette.AccentSecondary, 0.28), Offset = 1 },
                },
            };
        }
        return Brush(palette.Border);
    }

    /// <summary>按主题特征把阴影应用到 <see cref="RoundedShadow"/>：粗野主义关闭、像素主题硬偏移、半透明表面合成不透明底板。</summary>
    public static void ApplyShadow(RoundedShadow shadow, Palette palette, Color fill, double radius, double opacity, double offsetY)
    {
        if (opacity <= 0 || palette.ElevatedShadowOpacity <= 0)
        {
            shadow.Update(fill, radius: 0, opacity: 0, offsetY: 0);
            return;
        }
        if (palette.UsesHardShadow)
        {
            shadow.Update(fill, radius: 0, opacity: opacity, offsetY: 3, shadowColor: palette.ShadowColor, offsetX: 3);
            return;
        }
        var hostFill = fill.A < 255 ? OpaqueComposite(fill, palette.BgBase) : fill;
        shadow.Update(hostFill, radius, opacity, offsetY, shadowColor: palette.ShadowColor);
    }

    private static readonly UISettings SystemSettings = new();
    [ThreadStatic] private static Dictionary<uint, SolidColorBrush>? _brushes;

    public static SolidColorBrush Brush(Color color)
    {
        var key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        var cache = _brushes ??= [];
        if (cache.TryGetValue(key, out var cached)) return cached;
        var brush = new SolidColorBrush(color);
        if (cache.Count < 512) cache[key] = brush;
        return brush;
    }

    public static bool IsCachedBrush(SolidColorBrush brush) =>
        _brushes is not null && _brushes.ContainsValue(brush);

    public static SolidColorBrush Brush(Color color, double opacity) => Brush(Alpha(color, opacity));

    public static Color Alpha(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Round(color.A * opacity), color.R, color.G, color.B);

    /// <summary>系统“应用模式”为深色时，系统前景色是白色。</summary>
    public static bool SystemPrefersDark()
    {
        var foreground = SystemSettings.GetColorValue(UIColorType.Foreground);
        return foreground.R + foreground.G + foreground.B > 3 * 128;
    }

    private static Color Hex(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
