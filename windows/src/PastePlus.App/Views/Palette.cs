using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Settings;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace PastePlus.App.Views;

/// <summary>
/// 两层主题的界面配色（Design System 2.0），与 mac 版 PanelDesign 及 docs/design-tokens.json 的 5 套形态 × 9 套配色一一对应。
/// 界面全部用代码构建，主题切换时各窗口按新的 Palette 刷新可见部分。
/// </summary>
internal sealed record Palette
{
    public const double DisabledOpacity = 0.40;
    public const double HoverOverlayOpacity = 0.08;
    public const double SelectedFillOpacity = 0.14;
    public const double PressedFillOpacity = 0.20;
    public const double SolidPressedOverlayOpacity = 0.14;
    public const double SemanticCapsuleOpacity = 0.10;
    public const double CardSelectedBorderOpacity = 0.80;
    public const double ControlSelectedBorderOpacity = 1.0;
    public const double IconPressScale = 0.94;
    public const double CapsulePressScale = 0.98;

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
    public required Color DangerFill { get; init; }
    public required Color DangerForeground { get; init; }
    public required Color Success { get; init; }
    public required Color SuccessForeground { get; init; }
    public required Color Warning { get; init; }
    public required Color KindText { get; init; }
    public required Color KindLink { get; init; }
    public required Color KindImage { get; init; }
    public required Color QrTint { get; init; }

    public double PanelCorner { get; init; } = 20;
    public double PopoverCorner { get; init; } = 16;
    public double CardCorner { get; init; } = 12;
    public double HangingCardCorner { get; init; } = 12;
    public double TileCorner { get; init; } = 8;
    public double ControlCorner { get; init; } = 8;
    public double SegmentedThumbCorner { get; init; } = 6;
    public double ThemePreviewCorner { get; init; } = 4;
    public double MediaCorner { get; init; } = 6;
    public double PillCorner { get; init; } = 16;
    /// <summary>挂载系统亚克力 / DWM 顶层无边框窗口的最外层圆角（Standard/Glass/Cyber 为 8epx，Pixel/Brutal 为 0epx）。</summary>
    public double WindowOuterCorner { get; init; } = 8;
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
        BgElevated = Hex(0x131924),
        BgHighlight = Hex(0x1C2434),
        BgHover = Hex(0x253044),
        BgSidebar = Hex(0x0F131C),
        TextPrimary = Hex(0xEEF2F8),
        TextSecondary = Hex(0xC7D0DF),
        TextMuted = Hex(0x94A3B8),
        TextDim = Hex(0x738096),
        Border = Hex(0x2D394D),
        BorderSubtle = Color.FromArgb(19, 255, 255, 255), // 白 @0.075
        Accent = Hex(0xBB9AF7),
        AccentSecondary = Hex(0x7AA2F7),
        AccentForeground = Hex(0x101624),
        Danger = Hex(0xFF7A90),
        DangerFill = Hex(0xD6304F),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x73D5A2),
        SuccessForeground = Hex(0x0A1C14),
        Warning = Hex(0xF5C76A),
        KindText = Hex(0x78A9FF),
        KindLink = Hex(0xA995FF),
        KindImage = Hex(0x63C8BE),
        QrTint = Hex(0xB08CFF),
        PanelCorner = 20,
        PopoverCorner = 16,
        CardCorner = 12,
        HangingCardCorner = 12,
        TileCorner = 8,
        ControlCorner = 8,
        SegmentedThumbCorner = 6,
        ThemePreviewCorner = 4,
        MediaCorner = 6,
        PillCorner = 16,
        WindowOuterCorner = 8,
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
        BgBase = Hex(0xF0F3F7),
        BgElevated = Hex(0xFFFFFF),
        BgHighlight = Hex(0xE8EDF4),
        BgHover = Hex(0xDCE3EE),
        BgSidebar = Hex(0xEAEFF6),
        TextPrimary = Hex(0x1B2430),
        TextSecondary = Hex(0x3A4656),
        TextMuted = Hex(0x546275),
        TextDim = Hex(0x768396),
        Border = Hex(0xC9D2DE),
        BorderSubtle = Color.FromArgb(18, 0, 0, 0), // 黑 @0.07
        Accent = Hex(0x4C62CC),
        AccentSecondary = Hex(0x2B858A),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xBF3956),
        DangerFill = Hex(0xBF3956),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x1F7A54),
        SuccessForeground = Hex(0xFFFFFF),
        Warning = Hex(0x965E08),
        KindText = Hex(0x386FC5),
        KindLink = Hex(0x7556B8),
        KindImage = Hex(0x267F78),
        QrTint = Hex(0x7659B5),
        PanelCorner = 20,
        PopoverCorner = 16,
        CardCorner = 12,
        HangingCardCorner = 12,
        TileCorner = 8,
        ControlCorner = 8,
        SegmentedThumbCorner = 6,
        ThemePreviewCorner = 4,
        MediaCorner = 6,
        PillCorner = 16,
        WindowOuterCorner = 8,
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
        BgBase = Hex(0xFDF2F6),
        BgElevated = Hex(0xFFFFFF),
        BgHighlight = Hex(0xFBE6EE),
        BgHover = Hex(0xF5D8E4),
        BgSidebar = Hex(0xFAECF2),
        TextPrimary = Hex(0x2E2429),
        TextSecondary = Hex(0x56474F),
        TextMuted = Hex(0x66565F),
        TextDim = Hex(0x8A7882),
        Border = Hex(0xEFC5D5),
        BorderSubtle = Color.FromArgb(28, 0xC7, 0x3A, 0x6D), // 0xC73A6D @0.11
        Accent = Hex(0xC73A6D),
        AccentSecondary = Hex(0xBA3D56),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xC42F47),
        DangerFill = Hex(0xC42F47),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x1C7B58),
        SuccessForeground = Hex(0xFFFFFF),
        Warning = Hex(0x965E08),
        KindText = Hex(0x2F66B0),
        KindLink = Hex(0x6A4CB8),
        KindImage = Hex(0x1B7B6F),
        QrTint = Hex(0xC73A6D),
        PanelCorner = 20,
        PopoverCorner = 16,
        CardCorner = 12,
        HangingCardCorner = 12,
        TileCorner = 8,
        ControlCorner = 8,
        SegmentedThumbCorner = 6,
        ThemePreviewCorner = 4,
        MediaCorner = 6,
        PillCorner = 16,
        WindowOuterCorner = 8,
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
        BgBase = Hex(0xF3F6FA),
        BgElevated = Alpha(Hex(0xFFFFFF), 0.88),
        BgHighlight = Alpha(Hex(0xE8EEF5), 0.76),
        BgHover = Alpha(Hex(0xDCE4F0), 0.88),
        BgSidebar = Alpha(Hex(0xECF1F8), 0.78),
        TextPrimary = Hex(0x111A26),
        TextSecondary = Hex(0x344152),
        TextMuted = Hex(0x515F71),
        TextDim = Hex(0x738092),
        // 与 mac 差异：WinUI 上部分表面无原生模糊，使用冷雾灰蓝描边保证控件边界在白底上清晰可辨。
        Border = Color.FromArgb(204, 0xCD, 0xD8, 0xE6), // 0xCDD8E6 @0.80
        BorderSubtle = Color.FromArgb(28, 0x11, 0x1A, 0x26), // 0x111A26 @0.11
        Accent = Hex(0x006AD6),
        AccentSecondary = Hex(0x6E5CF6),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xC9264B),
        DangerFill = Hex(0xC9264B),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x147A54),
        SuccessForeground = Hex(0xFFFFFF),
        Warning = Hex(0x9A5E00),
        KindText = Hex(0x006AD6),
        KindLink = Hex(0x6750C9),
        KindImage = Hex(0x147A6E),
        QrTint = Hex(0x6750C9),
        PanelCorner = 24,
        PopoverCorner = 20,
        CardCorner = 14,
        HangingCardCorner = 14,
        TileCorner = 10,
        ControlCorner = 10,
        SegmentedThumbCorner = 8,
        ThemePreviewCorner = 6,
        MediaCorner = 6,
        PillCorner = 16,
        WindowOuterCorner = 8,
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
        BgBase = Hex(0x0E1218),
        BgElevated = Alpha(Hex(0x1A202B), 0.78),
        BgHighlight = Alpha(Hex(0x242C3A), 0.72),
        BgHover = Alpha(Hex(0x2E3747), 0.80),
        BgSidebar = Alpha(Hex(0x121720), 0.74),
        TextPrimary = Hex(0xEEF3FA),
        TextSecondary = Hex(0xC3CCD9),
        TextMuted = Hex(0x9AA6B8),
        TextDim = Hex(0x748094),
        Border = Color.FromArgb(46, 0xDC, 0xE8, 0xFF), // 0xDCE8FF @0.18
        BorderSubtle = Color.FromArgb(31, 0xDC, 0xE8, 0xFF), // 0xDCE8FF @0.12
        Accent = Hex(0x3EA6FF),
        AccentSecondary = Hex(0x8F7BFF),
        AccentForeground = Hex(0x081320),
        Danger = Hex(0xFF6B8B),
        DangerFill = Hex(0xD6304F),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x4ADE9B),
        SuccessForeground = Hex(0x081D14),
        Warning = Hex(0xFBBF49),
        KindText = Hex(0x60B2FF),
        KindLink = Hex(0xA896FF),
        KindImage = Hex(0x4FD1C5),
        QrTint = Hex(0xA28BFF),
        PanelCorner = 24,
        PopoverCorner = 20,
        CardCorner = 14,
        HangingCardCorner = 14,
        TileCorner = 10,
        ControlCorner = 10,
        SegmentedThumbCorner = 8,
        ThemePreviewCorner = 6,
        MediaCorner = 6,
        PillCorner = 16,
        WindowOuterCorner = 8,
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
        TextMuted = Hex(0x93A6AE),
        TextDim = Hex(0x6D7E86),
        Border = Hex(0x168D99),
        BorderSubtle = Color.FromArgb(61, 0x00, 0xF0, 0xFF), // 0x00F0FF @0.24
        Accent = Hex(0xFCEE0A),
        AccentSecondary = Hex(0x00F0FF),
        AccentForeground = Hex(0x08090B),
        Danger = Hex(0xFF4769),
        DangerFill = Hex(0xD62848),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x34F5A4),
        SuccessForeground = Hex(0x061912),
        Warning = Hex(0xFCEE0A),
        KindText = Hex(0x00F0FF),
        KindLink = Hex(0xB892FF),
        KindImage = Hex(0x34F5A4),
        QrTint = Hex(0xFF4769),
        PanelCorner = 14,
        PopoverCorner = 12,
        CardCorner = 8,
        HangingCardCorner = 8,
        TileCorner = 6,
        ControlCorner = 6,
        SegmentedThumbCorner = 4,
        ThemePreviewCorner = 2,
        MediaCorner = 4,
        PillCorner = 6,
        WindowOuterCorner = 8,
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
        BgHover = Hex(0x424E70),
        BgSidebar = Hex(0x111322),
        TextPrimary = Hex(0xFFF3C4),
        TextSecondary = Hex(0xD2D8CE),
        TextMuted = Hex(0xB4C2DA),
        TextDim = Hex(0x7C8CA8),
        // 与 mac 差异：mac 使用深色外框 + 内斜角双描边；WinUI Border 为单层描边，用 #596681 兼顾轮廓与对比度。
        Border = Hex(0x596681),
        BorderSubtle = Color.FromArgb(140, 0x59, 0x66, 0x81), // 0x596681 @0.55
        Accent = Hex(0xFFD35A),
        AccentSecondary = Hex(0x55C4D3),
        AccentForeground = Hex(0x17182B),
        Danger = Hex(0xF47A88),
        DangerFill = Hex(0xDA3351),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x64C260),
        SuccessForeground = Hex(0x101F12),
        Warning = Hex(0xF29B42),
        KindText = Hex(0x55C4D3),
        KindLink = Hex(0xA98AD4),
        KindImage = Hex(0x64C260),
        QrTint = Hex(0xFFD35A),
        PanelCorner = 0,
        PopoverCorner = 0,
        CardCorner = 0,
        HangingCardCorner = 0,
        TileCorner = 0,
        ControlCorner = 0,
        SegmentedThumbCorner = 0,
        ThemePreviewCorner = 0,
        MediaCorner = 0,
        PillCorner = 0,
        WindowOuterCorner = 0,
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
        UsesMonospaceLabels = false,
        UsesFlatSelectionAccent = true,
        BgBase = Hex(0x0A0A0A),
        BgElevated = Hex(0x121212),
        BgHighlight = Hex(0x1A1A1A),
        BgHover = Hex(0x262626),
        BgSidebar = Hex(0x0A0A0A),
        TextPrimary = Hex(0xFFFFFF),
        TextSecondary = Hex(0xEDEDED),
        TextMuted = Hex(0xB8B8B8),
        TextDim = Hex(0x8F8F8F),
        Border = Color.FromArgb(107, 255, 255, 255), // 白 @0.42
        BorderSubtle = Color.FromArgb(64, 255, 255, 255), // 白 @0.25
        Accent = Hex(0xF25C2A),
        AccentSecondary = Hex(0x38D9E8),
        AccentForeground = Hex(0x0A0A0A),
        Danger = Hex(0xFF4D6A),
        DangerFill = Hex(0xD6304F),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x2CE59B),
        SuccessForeground = Hex(0x061A12),
        Warning = Hex(0xF5A623),
        KindText = Hex(0x38D9E8),
        KindLink = Hex(0xFF6B8B),
        KindImage = Hex(0xF25C2A),
        QrTint = Hex(0x38D9E8),
        PanelCorner = 0,
        PopoverCorner = 0,
        CardCorner = 0,
        HangingCardCorner = 0,
        TileCorner = 0,
        ControlCorner = 0,
        SegmentedThumbCorner = 0,
        ThemePreviewCorner = 0,
        MediaCorner = 0,
        PillCorner = 0,
        WindowOuterCorner = 0,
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
        UsesMonospaceLabels = false,
        UsesFlatSelectionAccent = true,
        BgBase = Hex(0xF5F3EC),
        BgElevated = Hex(0xFFFFFF),
        BgHighlight = Hex(0xEAE6DC),
        BgHover = Hex(0xDDD7C9),
        BgSidebar = Hex(0xEFECE3),
        TextPrimary = Hex(0x0A0A0A),
        TextSecondary = Hex(0x1F1F1F),
        TextMuted = Hex(0x4F4F4F),
        TextDim = Hex(0x707070),
        Border = Hex(0x0A0A0A),
        BorderSubtle = Color.FromArgb(115, 0x0A, 0x0A, 0x0A), // 0x0A0A0A @0.45
        Accent = Hex(0xC93218),
        AccentSecondary = Hex(0x1D4ED8),
        AccentForeground = Hex(0xFFFFFF),
        Danger = Hex(0xC01C37),
        DangerFill = Hex(0xC01C37),
        DangerForeground = Hex(0xFFFFFF),
        Success = Hex(0x0F7A53),
        SuccessForeground = Hex(0xFFFFFF),
        Warning = Hex(0xA95600),
        KindText = Hex(0x1D4ED8),
        KindLink = Hex(0xB8255F),
        KindImage = Hex(0x0F7A53),
        QrTint = Hex(0x1D4ED8),
        PanelCorner = 0,
        PopoverCorner = 0,
        CardCorner = 0,
        HangingCardCorner = 0,
        TileCorner = 0,
        ControlCorner = 0,
        SegmentedThumbCorner = 0,
        ThemePreviewCorner = 0,
        MediaCorner = 0,
        PillCorner = 0,
        WindowOuterCorner = 0,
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

    /// <summary>小控件选中填充：像素硬阴影主题用实色 bgHighlight，其余用 accent @0.14。</summary>
    public Color SelectedFill => UsesHardShadow ? BgHighlight : Alpha(Accent, SelectedFillOpacity);

    /// <summary>按下态的填充：像素硬阴影主题用实色 bgHover，其余用 accent @0.20。</summary>
    public Color PressedFill => UsesHardShadow ? BgHover : Alpha(Accent, PressedFillOpacity);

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

    /// <summary>保持 baseColor 原有不透明度，仅将其 RGB 向 overlay 色做微幅混合（如选中大卡叠 5% 强调柔光而不下陷变暗）。</summary>
    public static Color BlendTint(Color baseColor, Color overlay, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        var inv = 1.0 - t;
        byte Mix(byte src, byte dst) => (byte)Math.Clamp(Math.Round(src * inv + dst * t), 0, 255);
        return Color.FromArgb(baseColor.A, Mix(baseColor.R, overlay.R), Mix(baseColor.G, overlay.G), Mix(baseColor.B, overlay.B));
    }

    /// <summary>
    /// 实底按钮的悬停 / 按下底色：叠“前景反色”（浅色字叠黑、深色字叠白），交互时文字对比度只升不降。
    /// 判断方式与 mac 版 solidButtonOverlay 相同。
    /// </summary>
    public static Color SolidButtonFill(Color fill, Color foreground, bool pressed)
    {
        var lightForeground = 0.2126 * foreground.R + 0.7152 * foreground.G + 0.0722 * foreground.B > 127.5;
        var overlay = lightForeground ? Color.FromArgb(0xFF, 0, 0, 0) : Color.FromArgb(0xFF, 255, 255, 255);
        return BlendTint(fill, overlay, pressed ? SolidPressedOverlayOpacity : HoverOverlayOpacity);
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
            return (Tint(0x0E, 0x12, 0x18), Tint(0x13, 0x19, 0x23), Tint(0x17, 0x1D, 0x2B));
        }
        return (Tint(0xF5, 0xF8, 0xFC), Tint(0xEF, 0xF4, 0xFA), Tint(0xF2, 0xF1, 0xFA));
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

    /// <summary>
    /// 卡片表面画刷（Spec §4.3）：选中态保持 <see cref="BgElevated"/> 抬升底色（最多叠极轻 5% 强调柔光），
    /// 严禁在浅色模式替换为半透明 SelectedFill 导致卡片变暗下陷。
    /// </summary>
    public static Brush CardSurfaceBrush(Palette palette, bool selected)
    {
        var surface = selected && !palette.UsesHardShadow
            ? BlendTint(palette.BgElevated, palette.Accent, 0.05)
            : palette.BgElevated;

        if (palette.Style != ThemeStyle.Glass)
        {
            return Brush(surface);
        }

        var topAlpha = (byte)Math.Clamp(
            Math.Round(ThemeSurfaceOpacity.EffectiveAlpha(palette.IsDark ? 0.80 : 0.92, palette.SurfaceOpacity, ThemeStyle.Glass) * 255.0),
            0,
            255);
        var baseTop = palette.IsDark
            ? Color.FromArgb(topAlpha, 0x22, 0x2A, 0x38)
            : Color.FromArgb(topAlpha, 255, 255, 255);
        var topColor = selected ? BlendTint(baseTop, palette.Accent, 0.05) : baseTop;
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = topColor, Offset = 0 },
                new GradientStop { Color = surface, Offset = 1 },
            },
        };
    }

    /// <summary>
    /// 卡片描边画刷（Spec §4.3）：内容大卡选中采用 Accent@0.80（配左轨 Accent@1.0），
    /// <paramref name="fullAccent"/> 为 true 时（Tier A 小控件/单选主题卡/无左轨挂卡）采用 Accent@1.0。
    /// </summary>
    public static Brush CardBorderBrush(Palette palette, bool selected, bool hover, bool fullAccent = false)
    {
        if (selected) return Brush(palette.Accent, fullAccent ? ControlSelectedBorderOpacity : CardSelectedBorderOpacity);
        if (hover) return Brush(palette.Accent, 0.48);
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
                        new GradientStop { Color = Color.FromArgb(64, 255, 255, 255), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(51, 0xDC, 0xE8, 0xFF), Offset = 0.52 },
                        new GradientStop { Color = Alpha(palette.AccentSecondary, 0.28), Offset = 1 },
                    },
                };
            }
            return new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(240, 255, 255, 255), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(214, 0xCD, 0xD8, 0xE6), Offset = 0.52 },
                    new GradientStop { Color = Alpha(palette.AccentSecondary, 0.24), Offset = 1 },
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
        Color.FromArgb((byte)Math.Clamp(Math.Round(color.A * opacity), 0, 255), color.R, color.G, color.B);

    /// <summary>系统“应用模式”为深色时，系统前景色是白色。</summary>
    public static bool SystemPrefersDark()
    {
        var foreground = SystemSettings.GetColorValue(UIColorType.Foreground);
        return foreground.R + foreground.G + foreground.B > 3 * 128;
    }

    private static Color Hex(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
