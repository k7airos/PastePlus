using System.Text;
using System.Text.Json.Nodes;
using PastePlus.Core.Settings;
using Xunit;

namespace PastePlus.Tests;

public sealed class TwoLayerThemeTests
{
    [Fact]
    public void ThemeStyleCatalogMatchesMacSpec()
    {
        Assert.Equal(
            [ThemeStyle.Standard, ThemeStyle.Glass, ThemeStyle.Cyberpunk, ThemeStyle.Pixel, ThemeStyle.Brutalism],
            ThemeStyles.All);

        Assert.Equal([ThemePaletteId.Ink, ThemePaletteId.Paper, ThemePaletteId.Sakura], ThemeStyle.Standard.AvailablePalettes());
        Assert.Equal([ThemePaletteId.GlassLight, ThemePaletteId.GlassDark], ThemeStyle.Glass.AvailablePalettes());
        Assert.Equal([ThemePaletteId.CyberNight], ThemeStyle.Cyberpunk.AvailablePalettes());
        Assert.Equal([ThemePaletteId.PixelNight], ThemeStyle.Pixel.AvailablePalettes());
        Assert.Equal([ThemePaletteId.BrutalDark, ThemePaletteId.BrutalLight], ThemeStyle.Brutalism.AvailablePalettes());

        Assert.True(ThemeStyle.Standard.SupportsSystemAppearance());
        Assert.True(ThemeStyle.Glass.SupportsSystemAppearance());
        Assert.True(ThemeStyle.Brutalism.SupportsSystemAppearance());
        Assert.False(ThemeStyle.Cyberpunk.SupportsSystemAppearance());
        Assert.False(ThemeStyle.Pixel.SupportsSystemAppearance());

        foreach (var style in ThemeStyles.All)
        {
            Assert.True(style.SupportsTranslucency());
        }
    }

    [Theory]
    [InlineData(ThemeStyle.Standard, false, ThemePaletteId.Paper)]
    [InlineData(ThemeStyle.Standard, true, ThemePaletteId.Ink)]
    [InlineData(ThemeStyle.Glass, false, ThemePaletteId.GlassLight)]
    [InlineData(ThemeStyle.Glass, true, ThemePaletteId.GlassDark)]
    [InlineData(ThemeStyle.Brutalism, false, ThemePaletteId.BrutalLight)]
    [InlineData(ThemeStyle.Brutalism, true, ThemePaletteId.BrutalDark)]
    [InlineData(ThemeStyle.Cyberpunk, false, ThemePaletteId.CyberNight)]
    [InlineData(ThemeStyle.Cyberpunk, true, ThemePaletteId.CyberNight)]
    [InlineData(ThemeStyle.Pixel, false, ThemePaletteId.PixelNight)]
    [InlineData(ThemeStyle.Pixel, true, ThemePaletteId.PixelNight)]
    public void SystemSelectionResolvesPerStyleAndSystemAppearance(
        ThemeStyle style,
        bool systemPrefersDark,
        ThemePaletteId expected)
    {
        var resolved = style.ResolvePalette(ThemeColorSelection.System, systemPrefersDark);
        Assert.Equal(expected, resolved);
    }

    [Fact]
    public void NormalizationRejectsForeignPaletteAndSystemOnUnsupportedStyles()
    {
        Assert.Equal(
            ThemeColorSelection.Of(ThemePaletteId.Ink),
            ThemeStyle.Standard.NormalizeSelection(ThemeColorSelection.Of(ThemePaletteId.GlassDark)));
        Assert.Equal(
            ThemeColorSelection.Of(ThemePaletteId.CyberNight),
            ThemeStyle.Cyberpunk.NormalizeSelection(ThemeColorSelection.System));
        Assert.Equal(
            ThemeColorSelection.Of(ThemePaletteId.PixelNight),
            ThemeStyle.Pixel.NormalizeSelection(ThemeColorSelection.System));
        Assert.Equal(
            ThemeColorSelection.System,
            ThemeStyle.Brutalism.NormalizeSelection(ThemeColorSelection.System));
    }

    [Fact]
    public void EachStyleRemembersItsOwnPaletteSelectionIndependently()
    {
        var settings = new AppSettings()
            .WithThemeColorSelection(ThemeColorSelection.Of(ThemePaletteId.Sakura));
        Assert.Equal(ThemeStyle.Standard, settings.ThemeStyle);
        Assert.Equal(ThemePaletteId.Sakura, settings.ResolveThemePalette(systemPrefersDark: true));

        settings = (settings with { ThemeStyle = ThemeStyle.Glass })
            .WithThemeColorSelection(ThemeColorSelection.Of(ThemePaletteId.GlassDark));
        Assert.Equal(ThemePaletteId.GlassDark, settings.ResolveThemePalette(systemPrefersDark: false));

        settings = (settings with { ThemeStyle = ThemeStyle.Brutalism })
            .WithThemeColorSelection(ThemeColorSelection.Of(ThemePaletteId.BrutalLight));
        Assert.Equal(ThemePaletteId.BrutalLight, settings.ResolveThemePalette(systemPrefersDark: true));

        // Switch back across styles and verify each remembered palette survives.
        Assert.Equal(ThemeColorSelection.Of(ThemePaletteId.Sakura), settings.ColorSelectionFor(ThemeStyle.Standard));
        Assert.Equal(ThemeColorSelection.Of(ThemePaletteId.GlassDark), settings.ColorSelectionFor(ThemeStyle.Glass));
        Assert.Equal(ThemeColorSelection.Of(ThemePaletteId.BrutalLight), settings.ColorSelectionFor(ThemeStyle.Brutalism));

        var encoded = SettingsCodec.Parse(SettingsCodec.Encode(settings));
        Assert.Equal("brutalism", encoded["themeStyle"]!.GetValue<string>());
        Assert.Equal("brutalism", encoded["theme"]!.GetValue<string>());
        var palettes = Assert.IsType<JsonObject>(encoded["themePalettes"]);
        Assert.Equal("sakura", palettes["standard"]!.GetValue<string>());
        Assert.Equal("glassDark", palettes["glass"]!.GetValue<string>());
        Assert.Equal("brutalLight", palettes["brutalism"]!.GetValue<string>());

        var decoded = SettingsCodec.Decode(encoded);
        Assert.Equal(settings, decoded);
    }

    [Fact]
    public void BlueprintStyleAliasDecodesToCyberpunk()
    {
        var json = SettingsCodec.Parse("""
            {
              "themeStyle": "blueprint",
              "themePalettes": {
                "blueprint": "cyberNight",
                "glass": "system",
                "brutalism": "brutalLight"
              },
              "themeStyleSurfaceOpacity": {
                "blueprint": 0.75
              }
            }
            """u8.ToArray());
        var decoded = SettingsCodec.Decode(json);
        Assert.Equal(ThemeStyle.Cyberpunk, decoded.ThemeStyle);
        Assert.Equal(ThemeColorSelection.Of(ThemePaletteId.CyberNight), decoded.ThemeColorSelection);
        Assert.Equal(ThemeColorSelection.System, decoded.ColorSelectionFor(ThemeStyle.Glass));
        Assert.Equal(ThemeColorSelection.Of(ThemePaletteId.BrutalLight), decoded.ColorSelectionFor(ThemeStyle.Brutalism));
        Assert.Equal(0.75, decoded.CurrentSurfaceOpacity, precision: 6);
        Assert.Equal(AppTheme.Blueprint, decoded.Theme);

        var reencoded = SettingsCodec.Parse(SettingsCodec.Encode(decoded));
        Assert.Equal("cyberpunk", reencoded["themeStyle"]!.GetValue<string>());
        Assert.Equal("blueprint", reencoded["theme"]!.GetValue<string>());
        Assert.Equal(0.75, reencoded["themeStyleSurfaceOpacity"]!["cyberpunk"]!.GetValue<double>(), precision: 6);
    }

    [Theory]
    [InlineData("system", ThemeStyle.Standard, "system", AppTheme.System)]
    [InlineData("ink", ThemeStyle.Standard, "ink", AppTheme.Ink)]
    [InlineData("paper", ThemeStyle.Standard, "paper", AppTheme.Paper)]
    [InlineData("sakura", ThemeStyle.Standard, "sakura", AppTheme.Sakura)]
    [InlineData("blueprint", ThemeStyle.Cyberpunk, "cyberNight", AppTheme.Blueprint)]
    [InlineData("glass", ThemeStyle.Glass, "glassLight", AppTheme.Glass)]
    [InlineData("pixel", ThemeStyle.Pixel, "pixelNight", AppTheme.Pixel)]
    [InlineData("brutalism", ThemeStyle.Brutalism, "brutalDark", AppTheme.Brutalism)]
    public void LegacyOneDimensionalThemeMigratesAndWritesBackCompatibly(
        string legacyJson,
        ThemeStyle expectedStyle,
        string expectedSelectionRaw,
        AppTheme expectedLegacy)
    {
        var json = SettingsCodec.Parse(Encoding.UTF8.GetBytes($$"""{"theme":"{{legacyJson}}"}"""));
        var decoded = SettingsCodec.Decode(json);
        Assert.Equal(expectedStyle, decoded.ThemeStyle);
        Assert.Equal(expectedSelectionRaw, decoded.ThemeColorSelection.RawValue);
        Assert.Equal(expectedLegacy, decoded.Theme);

        var saved = SettingsCodec.Parse(SettingsCodec.Encode(decoded));
        Assert.Equal(legacyJson, saved["theme"]!.GetValue<string>());
        Assert.Equal(expectedStyle.RawValue(), saved["themeStyle"]!.GetValue<string>());
        Assert.Equal(expectedSelectionRaw, saved["themePalettes"]![expectedStyle.RawValue()]!.GetValue<string>());
    }

    [Fact]
    public void UniversalSurfaceOpacityDefaultsStepsAndLegacySolidityMigrationMatchMac()
    {
        Assert.Equal(0.78, ThemeSurfaceOpacity.DefaultOpacity(ThemeStyle.Glass), precision: 12);
        Assert.Equal(1.0, ThemeSurfaceOpacity.DefaultOpacity(ThemeStyle.Standard), precision: 12);
        Assert.Equal(1.0, ThemeSurfaceOpacity.DefaultOpacity(ThemeStyle.Cyberpunk), precision: 12);
        Assert.Equal(1.0, ThemeSurfaceOpacity.DefaultOpacity(ThemeStyle.Pixel), precision: 12);
        Assert.Equal(1.0, ThemeSurfaceOpacity.DefaultOpacity(ThemeStyle.Brutalism), precision: 12);

        // Clamp and 5% step bounds (50%..100%).
        Assert.Equal(0.50, ThemeSurfaceOpacity.ClampedOpacity(0.10), precision: 12);
        Assert.Equal(1.00, ThemeSurfaceOpacity.ClampedOpacity(1.50), precision: 12);
        Assert.Equal(1.00, ThemeSurfaceOpacity.ClampedOpacity(double.NaN), precision: 12);
        Assert.Equal(0.65, ThemeSurfaceOpacity.StepOpacity(0.64), precision: 12);
        Assert.Equal(0.50, ThemeSurfaceOpacity.StepOpacity(0.10), precision: 12);
        Assert.Equal(1.00, ThemeSurfaceOpacity.StepOpacity(1.20), precision: 12);

        // Lossless round-trip between legacy glass solidity [0..1] and opacity [0.78..1.00].
        foreach (var solidity in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
        {
            var opacity = ThemeSurfaceOpacity.OpacityFromLegacySolidity(solidity, ThemeStyle.Glass);
            var back = ThemeSurfaceOpacity.LegacySolidityFromOpacity(opacity, ThemeStyle.Glass);
            Assert.Equal(solidity, back, precision: 10);
        }
        // Going below glass default (0.78) clamps legacy solidity to 0.
        Assert.Equal(0.0, ThemeSurfaceOpacity.LegacySolidityFromOpacity(0.60, ThemeStyle.Glass), precision: 12);

        // Translucent threshold (< 0.995).
        Assert.True(ThemeSurfaceOpacity.IsTranslucent(0.78));
        Assert.True(ThemeSurfaceOpacity.IsTranslucent(0.95));
        Assert.False(ThemeSurfaceOpacity.IsTranslucent(1.00));

        // EffectiveAlpha matches macOS formula for Glass and non-Glass elevated vs base.
        Assert.Equal(0.58, ThemeSurfaceOpacity.EffectiveAlpha(0.58, 0.78, ThemeStyle.Glass), precision: 10);
        Assert.Equal(1.00, ThemeSurfaceOpacity.EffectiveAlpha(0.58, 1.00, ThemeStyle.Glass), precision: 10);
        Assert.Equal(0.70, ThemeSurfaceOpacity.EffectiveAlpha(1.0, 0.70, ThemeStyle.Standard, isElevatedSurface: false), precision: 10);
        Assert.Equal(0.742, ThemeSurfaceOpacity.EffectiveAlpha(1.0, 0.70, ThemeStyle.Standard, isElevatedSurface: true), precision: 10);
        Assert.Equal(1.00, ThemeSurfaceOpacity.EffectiveAlpha(1.0, 1.00, ThemeStyle.Brutalism, isElevatedSurface: false), precision: 10);
    }

    [Fact]
    public void LegacyGlassSurfaceSolidityMigratesToThemeStyleSurfaceOpacity()
    {
        var legacy = SettingsCodec.Parse("""{"theme":"glass","themeSurfaceSolidity":{"glass":0.5}}"""u8.ToArray());
        var decoded = SettingsCodec.Decode(legacy);
        Assert.Equal(ThemeStyle.Glass, decoded.ThemeStyle);
        Assert.Equal(0.89, decoded.CurrentSurfaceOpacity, precision: 6);
        Assert.True(decoded.IsCustomSurfaceOpacity);

        // Reset restores style default (78% for glass) and clears both opacity and legacy solidity for glass.
        var reset = decoded.ResetSurfaceOpacity(ThemeStyle.Glass);
        Assert.Equal(0.78, reset.CurrentSurfaceOpacity, precision: 6);
        Assert.False(reset.IsCustomSurfaceOpacity);
        Assert.Equal(0.0, reset.CurrentSurfaceSolidity, precision: 6);

        var saved = SettingsCodec.Parse(SettingsCodec.Encode(reset));
        Assert.False(saved.ContainsKey("themeStyleSurfaceOpacity"));
        Assert.False(saved.ContainsKey("themeStyleSurfaceSolidity"));
        Assert.False(saved.ContainsKey("themeSurfaceSolidity"));
    }

    [Fact]
    public void PerStyleUniversalOpacityRoundTripsAndNormalizesDefaults()
    {
        var settings = new AppSettings()
            .WithSurfaceOpacity(ThemeStyle.Standard, 0.70)
            .WithSurfaceOpacity(ThemeStyle.Glass, 0.60)
            .WithSurfaceOpacity(ThemeStyle.Pixel, 0.85)
            .WithSurfaceOpacity(ThemeStyle.Brutalism, 1.00); // default -> omitted

        Assert.Equal(0.70, settings.SurfaceOpacityFor(ThemeStyle.Standard), precision: 6);
        Assert.Equal(0.60, settings.SurfaceOpacityFor(ThemeStyle.Glass), precision: 6);
        Assert.Equal(0.85, settings.SurfaceOpacityFor(ThemeStyle.Pixel), precision: 6);
        Assert.Equal(1.00, settings.SurfaceOpacityFor(ThemeStyle.Brutalism), precision: 6);
        Assert.True(settings.IsCustomSurfaceOpacity);

        var saved = SettingsCodec.Parse(SettingsCodec.Encode(settings));
        var opacityNode = Assert.IsType<JsonObject>(saved["themeStyleSurfaceOpacity"]);
        Assert.Equal(0.70, opacityNode["standard"]!.GetValue<double>(), precision: 6);
        Assert.Equal(0.60, opacityNode["glass"]!.GetValue<double>(), precision: 6);
        Assert.Equal(0.85, opacityNode["pixel"]!.GetValue<double>(), precision: 6);
        Assert.False(opacityNode.ContainsKey("brutalism"));

        var decoded = SettingsCodec.Decode(saved);
        Assert.Equal(settings, decoded);
    }

    [Fact]
    public void UnknownFutureKeysInTwoLayerThemeMapsSurviveRoundTrip()
    {
        var original = SettingsCodec.Parse("""
            {
              "themeStyle": "standard",
              "themePalettes": { "standard": "sakura", "futureStyle": "neon" },
              "themeStyleSurfaceOpacity": { "standard": 0.8, "futureStyle": 0.66 }
            }
            """u8.ToArray());
        var settings = SettingsCodec.Decode(original);
        var updated = settings.ResetSurfaceOpacity(ThemeStyle.Standard);
        var saved = SettingsCodec.Parse(SettingsCodec.Encode(updated, original));

        var palettes = Assert.IsType<JsonObject>(saved["themePalettes"]);
        Assert.Equal("sakura", palettes["standard"]!.GetValue<string>());
        Assert.Equal("neon", palettes["futureStyle"]!.GetValue<string>());

        var opacities = Assert.IsType<JsonObject>(saved["themeStyleSurfaceOpacity"]);
        Assert.False(opacities.ContainsKey("standard"));
        Assert.Equal(0.66, opacities["futureStyle"]!.GetValue<double>(), precision: 6);
    }
}
