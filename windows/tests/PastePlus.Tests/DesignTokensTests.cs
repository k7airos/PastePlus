using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PastePlus.Tests;

/// <summary>
/// docs/design-tokens.json 与 Windows 界面层的零漂移和对比度检查。
/// 测试项目引用不到 WinUI 层（net10.0 对 net10.0-windows），这里直接解析 Palette.cs / Motion.cs 源码，
/// 解析不到任何一个字段都会让测试失败。
/// </summary>
public sealed partial class DesignTokensTests
{
    private static readonly string[] PaletteIds =
        ["ink", "paper", "sakura", "glassLight", "glassDark", "cyberNight", "pixelNight", "brutalDark", "brutalLight"];

    private static readonly JsonElement Tokens = JsonDocument.Parse(Read("docs/design-tokens.json")).RootElement;
    private static readonly string PaletteSource = Read("windows/src/PastePlus.App/Views/Palette.cs");

    /// <summary>palette id → 属性名 → 源码里的赋值表达式。</summary>
    private static readonly Dictionary<string, Dictionary<string, string>> Palettes = ParsePalettes();

    public static TheoryData<string> AllPalettes => new(PaletteIds);

    [Fact]
    public void PaletteSetMatchesTokens()
    {
        var expected = PaletteIds.Order().ToArray();
        Assert.Equal(expected, Tokens.GetProperty("palettes").EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(expected, Palettes.Keys.Order().ToArray());
    }

    [Theory]
    [MemberData(nameof(AllPalettes))]
    public void ColorsMatchTokens(string id)
    {
        var token = Tokens.GetProperty("palettes").GetProperty(id);
        var source = Palettes[id];
        Assert.Equal($"\"{token.GetProperty("nameZh").GetString()}\"", source["NameZh"]);
        Assert.Equal($"\"{token.GetProperty("nameEn").GetString()}\"", source["NameEn"]);
        Assert.Equal(token.GetProperty("appearance").GetString() == "dark" ? "true" : "false", source["IsDark"]);
        Assert.Equal(token.GetProperty("style").GetString(), source["Style"].Split('.')[1], ignoreCase: true);

        Assert.True(token.TryGetProperty("warning", out _), $"[{id}] json 缺少 warning");

        var checkedCount = 0;
        foreach (var property in token.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not ['#', ..] hex) continue;
            var name = char.ToUpperInvariant(property.Name[0]) + property.Name[1..];
            var actual = Color(id, name);
            var alpha = token.TryGetProperty(property.Name + "Alpha", out var a) ? a.GetDouble() : 1.0;
            Assert.True(Rgb.FromHex(hex) == actual.Rgb, $"[{id}] {name} 应为 {hex}，源码是 {source[name]}");
            Assert.True(Math.Abs(alpha - actual.Alpha) < 0.001, $"[{id}] {name} 不透明度应为 {alpha}，源码是 {actual.Alpha}");
            checkedCount++;
        }
        Assert.True(checkedCount >= 14, $"[{id}] 只比对到 {checkedCount} 个色值");
    }

    [Theory]
    [MemberData(nameof(AllPalettes))]
    public void CornersMatchTokens(string id)
    {
        var style = Tokens.GetProperty("palettes").GetProperty(id).GetProperty("style").GetString()!;
        foreach (var property in Tokens.GetProperty("styles").GetProperty(style).EnumerateObject())
        {
            // json 里叫 windowOuterCornerWin，Windows 源码里不带平台后缀。
            var name = char.ToUpperInvariant(property.Name[0]) + property.Name[1..].Replace("Win", "", StringComparison.Ordinal);
            Assert.True(property.Value.GetDouble() == Number(id, name), $"[{id}] {name} 应为 {property.Value}，源码是 {Palettes[id][name]}");
        }

        // 胶囊圆角不在 json 里，按规范 §4.1：常规与玻璃为胶囊（≥ 28 高控件的一半），赛博 6，像素与粗野 0。
        var pill = Number(id, "PillCorner");
        if (style is "standard" or "glass") Assert.True(pill >= 14, $"[{id}] PillCorner {pill} 不成胶囊");
        else Assert.Equal(style == "cyberpunk" ? 6 : 0, pill);
    }

    [Fact]
    public void StateAndMotionConstantsMatchTokens()
    {
        foreach (var property in Tokens.GetProperty("states").EnumerateObject())
        {
            // 焦点环的缝宽与线宽写在 ApplyFocusVisual 里，下面单独核对。
            if (property.Name.EndsWith("Px", StringComparison.Ordinal)) continue;
            var name = char.ToUpperInvariant(property.Name[0]) + property.Name[1..];
            Assert.Equal(property.Value.GetDouble(), Constant(PaletteSource, name));
        }

        var motion = Read("windows/src/PastePlus.App/Views/Motion.cs");
        foreach (var property in Tokens.GetProperty("motionMs").EnumerateObject())
        {
            var name = char.ToUpperInvariant(property.Name[0]) + property.Name[1..] + "Ms";
            Assert.Equal(property.Value.GetDouble(), Constant(motion, name));
        }

        var controls = Read("windows/src/PastePlus.App/Views/PanelControls.cs");
        var states = Tokens.GetProperty("states");
        // 对比度测试按“前景反色”算实底按钮，这里钉住控件确实走的是那一个方法。
        Assert.Contains("Palette.SolidButtonFill(palette.Accent, palette.AccentForeground, pressed)", controls);
        Assert.Contains("Palette.SolidButtonFill(palette.DangerFill, palette.DangerForeground, pressed)", controls);
        Assert.Contains($"control.FocusVisualPrimaryThickness = new Thickness({states.GetProperty("focusRingPx")});", controls);
        Assert.Contains($"control.FocusVisualSecondaryThickness = new Thickness({states.GetProperty("focusGapPx")});", controls);
    }

    /// <summary>与 mac 版 DesignTokensTests 相同的组合，外加选中胶囊文字和 Windows 独有的侧栏底色。</summary>
    [Theory]
    [MemberData(nameof(AllPalettes))]
    public void ContrastMeetsWcag(string id)
    {
        var failures = new List<string>();
        var bgBase = Color(id, "BgBase").Rgb;
        Rgb Surface(string name) => Color(id, name).Rgb.Over(bgBase, Color(id, name).Alpha);
        Rgb Solid(string name) => Color(id, name).Rgb;
        void Check(Rgb foreground, Rgb background, double minimum, string label)
        {
            var ratio = Rgb.Contrast(foreground, background);
            if (ratio < minimum) failures.Add($"{label} {ratio.ToString("F2", CultureInfo.InvariantCulture)} < {minimum}");
        }

        var elevated = Surface("BgElevated");
        foreach (var surface in new[] { "BgElevated", "BgHighlight", "BgHover", "BgSidebar" })
        {
            foreach (var text in new[] { "TextPrimary", "TextSecondary", "TextMuted" })
                Check(Solid(text), Surface(surface), 4.5, $"{text}/{surface}");
        }
        Check(Solid("Accent"), elevated, 4.5, "Accent/BgElevated");
        Check(Solid("Danger"), elevated, 4.5, "Danger/BgElevated");
        Check(Solid("Success"), elevated, 4.5, "Success/BgElevated");
        Check(Solid("TextPrimary"), Solid("Accent").Over(elevated, Constant(PaletteSource, "SelectedFillOpacity")), 4.5, "选中胶囊文字");

        // 选中描边（WCAG 1.4.11）：小控件 1.0、内容大卡 0.80，都要 ≥ 3。
        foreach (var (name, surface) in new[] { ("BgBase", bgBase), ("BgElevated", elevated) })
        {
            Check(Solid("Accent"), surface, 3.0, $"Accent/{name}");
            var border = Solid("Accent").Over(surface, Constant(PaletteSource, "CardSelectedBorderOpacity"));
            Check(border, surface, 3.0, $"Accent@0.80/{name}");
        }

        // 语义色胶囊（规范 §3.1）：文字对自身 @0.10 叠 bgElevated。
        var capsule = Constant(PaletteSource, "SemanticCapsuleOpacity");
        foreach (var name in new[] { "Danger", "Success", "Warning" })
            Check(Solid(name), Solid(name).Over(elevated, capsule), 4.5, $"{name} 胶囊");

        // 实底按钮常态 / 悬停 / 按下（§5.1）：叠前景反色，判断方式同 Palette.SolidButtonFill。
        double[] overlays = [0, Constant(PaletteSource, "HoverOverlayOpacity"), Constant(PaletteSource, "SolidPressedOverlayOpacity")];
        foreach (var (fill, foreground) in new[] { ("Accent", "AccentForeground"), ("DangerFill", "DangerForeground"), ("Success", "SuccessForeground") })
        {
            var text = Solid(foreground);
            var inverse = 0.2126 * text.R + 0.7152 * text.G + 0.0722 * text.B > 127.5 ? new Rgb(0, 0, 0) : new Rgb(255, 255, 255);
            foreach (var amount in overlays)
                Check(text, inverse.Over(Solid(fill), amount), 4.5, $"{foreground}/{fill} 叠 {amount}");
        }

        // json 给了的扩展语义色逐个按正文要求检查（warning 九套都有，其余目前只有绯樱和纸）。
        foreach (var name in new[] { "accentSecondary", "warning", "kindText", "kindLink", "kindImage", "qrTint" })
        {
            if (!Tokens.GetProperty("palettes").GetProperty(id).TryGetProperty(name, out _)) continue;
            var property = char.ToUpperInvariant(name[0]) + name[1..];
            Check(Solid(property), elevated, 4.5, $"{property}/BgElevated");
        }

        Assert.True(failures.Count == 0, $"[{id}] " + string.Join("; ", failures));
    }

    /// <summary>占位文字对输入框底色 ≥ 4.5：系统样式输入框叠在浮层面上，胶囊搜索框叠在窗口底上。</summary>
    [Theory]
    [MemberData(nameof(AllPalettes))]
    public void PlaceholderTextMeetsAaOnInputFill(string id)
    {
        var bgBase = Color(id, "BgBase").Rgb;
        var muted = Color(id, "TextMuted").Rgb;
        var highlight = Color(id, "BgHighlight");
        var elevated = Color(id, "BgElevated").Rgb.Over(bgBase, Color(id, "BgElevated").Alpha);
        foreach (var (name, surface) in new[] { ("输入框", elevated), ("搜索胶囊", bgBase) })
        {
            var ratio = Rgb.Contrast(muted, highlight.Rgb.Over(surface, highlight.Alpha));
            Assert.True(ratio >= 4.5, $"[{id}] 占位文字/{name} {ratio.ToString("F2", CultureInfo.InvariantCulture)} < 4.5");
        }
    }

    [Fact]
    public void PlaceholdersUseTextMuted()
    {
        var controls = Read("windows/src/PastePlus.App/Views/PanelControls.cs");
        Assert.Contains("var placeholder = Palette.Brush(palette.TextMuted);", controls);
        Assert.Contains("resources[\"TextControlPlaceholderForeground\" + state] = placeholder;", controls);
        Assert.Contains("resources[\"TextControlBackground\" + state] = inputFill;", controls);
        // 自带胶囊外框的三个搜索框各自覆盖了资源，也要用同一个颜色。
        foreach (var file in new[] { "HistoryWindow.cs", "TrayWindow.cs", "SettingsWindow.Search.cs" })
            Assert.Contains(".Resources[\"TextControlPlaceholderForeground\" + state] = Palette.Brush(_palette.TextMuted);", Read("windows/src/PastePlus.App/Views/" + file));
    }

    /// <summary>受控界面源码里写死的文字字号一律为不小于 10 的纯整数（Spec §2）。</summary>
    [Fact]
    public void TrackedViewsUseIntegerFontSizesAtLeastTen()
    {
        var minFontSize = Tokens.GetProperty("typography").GetProperty("minFontSize").GetDouble();
        foreach (var file in new[] { "OutgoingBadge.cs", "ScreenshotWindow.Agent.cs" })
        {
            var source = Read("windows/src/PastePlus.App/Views/" + file);
            foreach (Match match in Regex.Matches(source, @"(?:\bLabel\s*\([^;]*?,\s*|FontSize\s*=\s*)([0-9]+(?:\.[0-9]+)?)\b"))
            {
                var size = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                Assert.True(size >= minFontSize && Math.Truncate(size) == size, $"{file} 字号 {match.Groups[1].Value} 必须为不小于 {minFontSize} 的整数");
            }
        }
    }

    private static string Read(string relativePath, [CallerFilePath] string thisFile = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", relativePath));

    private static Dictionary<string, Dictionary<string, string>> ParsePalettes()
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        foreach (Match block in PaletteBlock().Matches(PaletteSource))
        {
            var properties = Assignment().Matches(block.Groups[1].Value)
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
            var id = properties["PaletteId"].Split('.')[1];
            result.Add(char.ToLowerInvariant(id[0]) + id[1..], properties);
        }
        return result;
    }

    private static (Rgb Rgb, double Alpha) Color(string id, string name)
    {
        var expression = Palettes[id][name];
        var match = ColorExpression().Match(expression);
        Assert.True(match.Success, $"[{id}] {name} 的写法解析不了：{expression}");
        var alpha = match.Groups[2].Success ? double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 1.0;
        return (Rgb.FromHex(match.Groups[1].Value), alpha);
    }

    private static double Number(string id, string name) => double.Parse(Palettes[id][name], CultureInfo.InvariantCulture);

    private static double Constant(string source, string name)
    {
        var match = Regex.Match(source, $@"public const (?:int|double) {name} = ([\d.]+);");
        Assert.True(match.Success, $"源码里没有常量 {name}");
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"public static readonly Palette \w+ = new\(\)\s*\{(.*?)\r?\n    \};", RegexOptions.Singleline)]
    private static partial Regex PaletteBlock();

    [GeneratedRegex(@"^\s*(\w+) = (.+?),(?:[ \t]*//[^\r\n]*)?\r?$", RegexOptions.Multiline)]
    private static partial Regex Assignment();

    /// <summary>只认 <c>Hex(0x……)</c> 与 <c>Alpha(Hex(0x……), 0.x)</c> 两种写法。</summary>
    [GeneratedRegex(@"^(?:Alpha\()?Hex\(0x([0-9A-Fa-f]{6})\)(?:, ([\d.]+)\))?$")]
    private static partial Regex ColorExpression();

    private readonly record struct Rgb(double R, double G, double B)
    {
        public static Rgb FromHex(string hex)
        {
            var value = Convert.ToInt32(hex.TrimStart('#'), 16);
            return new((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF);
        }

        public Rgb Over(Rgb background, double alpha) => new(
            R * alpha + background.R * (1 - alpha),
            G * alpha + background.G * (1 - alpha),
            B * alpha + background.B * (1 - alpha));

        public static double Contrast(Rgb a, Rgb b)
        {
            var (x, y) = (a.Luminance, b.Luminance);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private double Luminance => 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);

        private static double Linear(double channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
