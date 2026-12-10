using System.Text.Json.Nodes;
using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class PanelBackdropPolicyTests
{
    [Fact]
    public void DefaultsAndClampingMatchMacModels()
    {
        var defaults = PanelBackdropSettings.Default;
        Assert.False(defaults.IsEnabled);
        Assert.Null(defaults.ImageFileName);
        Assert.False(defaults.HasImage);
        Assert.False(defaults.IsActive);
        Assert.Equal(0, defaults.ImageRevision);
        Assert.Equal(0.45, defaults.ImageIntensity);
        Assert.Equal(0.5, defaults.VerticalPosition);
        Assert.Equal(0.0, defaults.BlurRadius);

        var clamped = PanelBackdropSettings.Create(
            isEnabled: true,
            imageFileName: "  source.png  ",
            imageRevision: -4,
            imageIntensity: 3.5,
            verticalPosition: -0.2,
            blurRadius: 99);
        Assert.Equal("source.png", clamped.ImageFileName);
        Assert.True(clamped.HasImage);
        Assert.True(clamped.IsActive);
        Assert.Equal(0, clamped.ImageRevision);
        Assert.Equal(1.0, clamped.ImageIntensity);
        Assert.Equal(0.0, clamped.VerticalPosition);
        Assert.Equal(20.0, clamped.BlurRadius);

        var nonFinite = PanelBackdropSettings.Create(
            isEnabled: true,
            imageFileName: "   ",
            imageIntensity: double.NaN,
            verticalPosition: double.PositiveInfinity,
            blurRadius: double.NegativeInfinity);
        Assert.Null(nonFinite.ImageFileName);
        Assert.False(nonFinite.HasImage);
        Assert.False(nonFinite.IsActive);
        Assert.Equal(0.45, nonFinite.ImageIntensity);
        Assert.Equal(0.5, nonFinite.VerticalPosition);
        Assert.Equal(0.0, nonFinite.BlurRadius);
    }

    [Fact]
    public void CodecRoundTripsWithMacJsonKeys()
    {
        var configured = PanelBackdropSettings.Create(
            isEnabled: true,
            imageFileName: "source.webp",
            imageRevision: 3,
            imageIntensity: 0.65,
            verticalPosition: 0.25,
            blurRadius: 6.0);

        var encoded = PanelBackdropCodec.Encode(configured);
        Assert.True(encoded["enabled"]!.GetValue<bool>());
        Assert.Equal("source.webp", encoded["imageFileName"]!.GetValue<string>());
        Assert.Equal(3, encoded["imageRevision"]!.GetValue<int>());
        Assert.Equal(0.65, encoded["imageIntensity"]!.GetValue<double>(), 6);
        Assert.Equal(0.25, encoded["verticalPosition"]!.GetValue<double>(), 6);
        Assert.Equal(6.0, encoded["blurRadius"]!.GetValue<double>(), 6);

        var decoded = PanelBackdropCodec.Decode(encoded);
        Assert.Equal(configured, decoded);

        var reparsed = PanelBackdropCodec.Decode(JsonNode.Parse(encoded.ToJsonString()));
        Assert.Equal(configured, reparsed);

        var defaultEncoded = PanelBackdropCodec.Encode(PanelBackdropSettings.Default);
        Assert.False(defaultEncoded.ContainsKey("imageFileName"));
        Assert.Equal(PanelBackdropSettings.Default, PanelBackdropCodec.Decode(defaultEncoded));
    }

    [Fact]
    public void CodecFallsBackCleanlyOnMissingNullOrInvalidFields()
    {
        Assert.Equal(PanelBackdropSettings.Default, PanelBackdropCodec.Decode(null));
        Assert.Equal(PanelBackdropSettings.Default, PanelBackdropCodec.Decode(JsonNode.Parse("[]")));
        Assert.Equal(PanelBackdropSettings.Default, PanelBackdropCodec.Decode(JsonNode.Parse("\"invalid\"")));
        Assert.Equal(PanelBackdropSettings.Default, PanelBackdropCodec.Decode(JsonNode.Parse("{}")));

        var partial = JsonNode.Parse("""
            {
                "enabled": "yes",
                "imageFileName": "  ",
                "imageRevision": -7,
                "imageIntensity": 1,
                "verticalPosition": "middle",
                "blurRadius": 45
            }
            """);
        var decoded = PanelBackdropCodec.Decode(partial);
        Assert.False(decoded.IsEnabled);
        Assert.Null(decoded.ImageFileName);
        Assert.Equal(0, decoded.ImageRevision);
        Assert.Equal(1.0, decoded.ImageIntensity);
        Assert.Equal(0.5, decoded.VerticalPosition);
        Assert.Equal(20.0, decoded.BlurRadius);

        // Integer values in JSON (e.g. 0 / 1 / 8) must decode cleanly into double fields.
        var integerNumbers = JsonNode.Parse("""
            {
                "enabled": true,
                "imageFileName": "source.jpg",
                "imageRevision": 2,
                "imageIntensity": 0,
                "verticalPosition": 1,
                "blurRadius": 8
            }
            """);
        var decodedIntegers = PanelBackdropCodec.Decode(integerNumbers);
        Assert.True(decodedIntegers.IsActive);
        Assert.Equal("source.jpg", decodedIntegers.ImageFileName);
        Assert.Equal(2, decodedIntegers.ImageRevision);
        Assert.Equal(0.0, decodedIntegers.ImageIntensity);
        Assert.Equal(1.0, decodedIntegers.VerticalPosition);
        Assert.Equal(8.0, decodedIntegers.BlurRadius);
    }

    [Fact]
    public void AspectFillCropRectPansTallImagesVerticallyAndCentersWideImages()
    {
        // 16:9 source into wide 4.5:1 panel strip -> full width, vertical pan by verticalPosition.
        var topCrop = PanelBackdropPolicy.AspectFillCropRect(1920, 1080, 1440, 320, verticalPosition: 0.0);
        var midCrop = PanelBackdropPolicy.AspectFillCropRect(1920, 1080, 1440, 320, verticalPosition: 0.5);
        var bottomCrop = PanelBackdropPolicy.AspectFillCropRect(1920, 1080, 1440, 320, verticalPosition: 1.0);
        var expectedHeight = 1920.0 / (1440.0 / 320.0);

        Assert.Equal(0.0, topCrop.X, 6);
        Assert.Equal(0.0, topCrop.Y, 6);
        Assert.Equal(1920.0, topCrop.Width, 6);
        Assert.Equal(expectedHeight, topCrop.Height, 3);
        Assert.Equal((1080.0 - expectedHeight) * 0.5, midCrop.Y, 3);
        Assert.Equal(1080.0 - expectedHeight, bottomCrop.Y, 3);

        // Ultra-wide panorama into narrower panel -> full height, horizontally centered regardless of verticalPosition.
        var panoCrop = PanelBackdropPolicy.AspectFillCropRect(4000, 400, 1000, 200, verticalPosition: 0.9);
        Assert.Equal(1000.0, panoCrop.X, 6);
        Assert.Equal(0.0, panoCrop.Y, 6);
        Assert.Equal(2000.0, panoCrop.Width, 6);
        Assert.Equal(400.0, panoCrop.Height, 6);

        // Identical aspect ratio -> full source image with zero offset.
        var exact = PanelBackdropPolicy.AspectFillCropRect(800, 200, 1600, 400, verticalPosition: 0.2);
        Assert.Equal(new PanelBackdropCropRect(0, 0, 800, 200), exact);

        // Invalid or degenerate dimensions -> Zero.
        Assert.Equal(PanelBackdropCropRect.Zero, PanelBackdropPolicy.AspectFillCropRect(0, 100, 100, 100, 0.5));
        Assert.Equal(PanelBackdropCropRect.Zero, PanelBackdropPolicy.AspectFillCropRect(100, -1, 100, 100, 0.5));
        Assert.Equal(PanelBackdropCropRect.Zero, PanelBackdropPolicy.AspectFillCropRect(100, 100, 0, 100, 0.5));
        Assert.Equal(PanelBackdropCropRect.Zero, PanelBackdropPolicy.AspectFillCropRect(double.NaN, 100, 100, 100, 0.5));
        Assert.Equal(PanelBackdropCropRect.Zero, PanelBackdropPolicy.AspectFillCropRect(100, 100, double.PositiveInfinity, 100, 0.5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScrimOpacitiesDecreaseMonotonicallyAndRespectReadabilityFloors(bool isDark)
    {
        var intensities = new[] { 0.0, 0.25, 0.5, 0.75, 1.0 };

        double prevScrim = double.PositiveInfinity;
        double prevPanel = double.PositiveInfinity;
        double prevCard = double.PositiveInfinity;
        double prevClothesline = double.PositiveInfinity;

        foreach (var intensity in intensities)
        {
            var scrim = PanelBackdropPolicy.ScrimOpacity(intensity, isDark);
            var panel = PanelBackdropPolicy.CardBarPanelScrimOpacity(intensity, isDark);
            var card = PanelBackdropPolicy.CardBarCardScrimOpacity(intensity, isDark);
            var clothesline = PanelBackdropPolicy.ClotheslineCardScrimOpacity(intensity, isDark);

            Assert.True(scrim < prevScrim);
            Assert.True(panel < prevPanel);
            Assert.True(card < prevCard);
            Assert.True(clothesline < prevClothesline);

            Assert.Equal(scrim, clothesline, 6);
            Assert.InRange(scrim, 0.40, 0.95);
            Assert.InRange(panel, 0.35, 0.90);
            Assert.InRange(card, 0.60, 0.95);
            Assert.True(card > panel);

            prevScrim = scrim;
            prevPanel = panel;
            prevCard = card;
            prevClothesline = clothesline;
        }

        // Reduce Transparency locks all scrims to opaque 1.0.
        Assert.Equal(1.0, PanelBackdropPolicy.ScrimOpacity(1.0, isDark, reduceTransparency: true));
        Assert.Equal(1.0, PanelBackdropPolicy.CardBarPanelScrimOpacity(1.0, isDark, reduceTransparency: true));
        Assert.Equal(1.0, PanelBackdropPolicy.CardBarCardScrimOpacity(1.0, isDark, reduceTransparency: true));
        Assert.Equal(1.0, PanelBackdropPolicy.ClotheslineCardScrimOpacity(1.0, isDark, reduceTransparency: true));

        // Exact formula parity with macOS PanelBackdropModels.swift.
        Assert.Equal(isDark ? 0.88 : 0.90, PanelBackdropPolicy.ScrimOpacity(0.0, isDark), 6);
        Assert.Equal(isDark ? 0.44 : 0.48, PanelBackdropPolicy.ScrimOpacity(1.0, isDark), 6);
        Assert.Equal(isDark ? 0.82 : 0.84, PanelBackdropPolicy.CardBarPanelScrimOpacity(0.0, isDark), 6);
        Assert.Equal(isDark ? 0.36 : 0.40, PanelBackdropPolicy.CardBarPanelScrimOpacity(1.0, isDark), 6);
        Assert.Equal(isDark ? 0.90 : 0.92, PanelBackdropPolicy.CardBarCardScrimOpacity(0.0, isDark), 6);
        Assert.Equal(isDark ? 0.64 : 0.68, PanelBackdropPolicy.CardBarCardScrimOpacity(1.0, isDark), 6);
    }

    [Fact]
    public void CacheKeyIgnoresIntensityAndInvalidatesOnVisualInputs()
    {
        var baseSettings = PanelBackdropSettings.Create(
            isEnabled: true,
            imageFileName: "source.png",
            imageRevision: 1,
            imageIntensity: 0.3,
            verticalPosition: 0.5,
            blurRadius: 0);

        var intensityChanged = baseSettings with { ImageIntensity = 0.9 };
        Assert.Equal(
            PanelBackdropCacheKey.From(baseSettings, 2880, 640),
            PanelBackdropCacheKey.From(intensityChanged, 2880, 640));

        var revisionChanged = baseSettings with { ImageRevision = 2 };
        Assert.NotEqual(
            PanelBackdropCacheKey.From(baseSettings, 2880, 640),
            PanelBackdropCacheKey.From(revisionChanged, 2880, 640));

        var blurChanged = baseSettings with { BlurRadius = 4.0 };
        Assert.NotEqual(
            PanelBackdropCacheKey.From(baseSettings, 2880, 640),
            PanelBackdropCacheKey.From(blurChanged, 2880, 640));

        var verticalChanged = baseSettings with { VerticalPosition = 0.75 };
        Assert.NotEqual(
            PanelBackdropCacheKey.From(baseSettings, 2880, 640),
            PanelBackdropCacheKey.From(verticalChanged, 2880, 640));

        Assert.NotEqual(
            PanelBackdropCacheKey.From(baseSettings, 2880, 640),
            PanelBackdropCacheKey.From(baseSettings, 1920, 640));
    }

    [Fact]
    public void FileNameSanitizationAndValidationWorkAsExpected()
    {
        Assert.Equal("source.jpg", PanelBackdropPolicy.SanitizedSourceFileName("JPG"));
        Assert.Equal("source.heic", PanelBackdropPolicy.SanitizedSourceFileName("../heic?"));
        Assert.Equal("source.png", PanelBackdropPolicy.SanitizedSourceFileName(""));
        Assert.Equal("source.png", PanelBackdropPolicy.SanitizedSourceFileName(null));
        Assert.Equal("source.abcdefgh", PanelBackdropPolicy.SanitizedSourceFileName(".ABCDEFGHIJ"));

        Assert.True(PanelBackdropPolicy.IsSupportedImageExtension("wallpaper.png"));
        Assert.True(PanelBackdropPolicy.IsSupportedImageExtension(@"C:\Photos\hero.JPG"));
        Assert.True(PanelBackdropPolicy.IsSupportedImageExtension("jpeg"));
        Assert.True(PanelBackdropPolicy.IsSupportedImageExtension(".webp"));
        Assert.True(PanelBackdropPolicy.IsSupportedImageExtension("BMP"));
        Assert.False(PanelBackdropPolicy.IsSupportedImageExtension("notes.txt"));
        Assert.False(PanelBackdropPolicy.IsSupportedImageExtension("photo.exe"));
        Assert.False(PanelBackdropPolicy.IsSupportedImageExtension(""));
        Assert.False(PanelBackdropPolicy.IsSupportedImageExtension(null));

        Assert.True(PanelBackdropPolicy.IsValidArchiveFileName("source.png"));
        Assert.True(PanelBackdropPolicy.IsValidArchiveFileName("source.webp"));
        Assert.False(PanelBackdropPolicy.IsValidArchiveFileName(null));
        Assert.False(PanelBackdropPolicy.IsValidArchiveFileName(""));
        Assert.False(PanelBackdropPolicy.IsValidArchiveFileName(" source.png "));
        Assert.False(PanelBackdropPolicy.IsValidArchiveFileName("../source.png"));
        Assert.False(PanelBackdropPolicy.IsValidArchiveFileName(@"sub\source.png"));
        Assert.False(PanelBackdropPolicy.IsValidArchiveFileName("sub/source.png"));
    }

    [Fact]
    public void StepQuantizationMatchesMacSliders()
    {
        Assert.Equal(0.45, PanelBackdropPolicy.StepIntensity(0.44), 6);
        Assert.Equal(0.50, PanelBackdropPolicy.StepIntensity(0.48), 6);
        Assert.Equal(0.50, PanelBackdropPolicy.StepVerticalPosition(0.505), 6);
        Assert.Equal(0.52, PanelBackdropPolicy.StepVerticalPosition(0.515), 6);
        Assert.Equal(6.0, PanelBackdropPolicy.StepBlurRadius(5.6), 6);
        Assert.Equal(20.0, PanelBackdropPolicy.StepBlurRadius(25.0), 6);
    }

    [Fact]
    public void SettingsCodec_RoundTripsPanelBackdrop()
    {
        var original = new PastePlus.Core.Settings.AppSettings
        {
            PanelBackdrop = PanelBackdropSettings.Create(
                isEnabled: true,
                imageFileName: "source.png",
                imageRevision: 7,
                imageIntensity: 0.65,
                verticalPosition: 0.30,
                blurRadius: 8.0),
        };
        var bytes = PastePlus.Core.Settings.SettingsCodec.Encode(original);
        var decoded = PastePlus.Core.Settings.SettingsCodec.Decode(JsonNode.Parse(bytes)!.AsObject());
        Assert.Equal(original.PanelBackdrop, decoded.PanelBackdrop);
        Assert.True(decoded.PanelBackdrop.IsActive);
    }
}
