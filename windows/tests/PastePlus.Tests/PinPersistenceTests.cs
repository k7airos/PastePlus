using System.Text;
using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public sealed class PinPersistenceTests
{
    [Fact]
    public void ManifestRoundTripsEditableImageAndTextPinsWithAllM2Annotations()
    {
        var imageId = Guid.NewGuid();
        var textId = Guid.NewGuid();
        var recordId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var maskId = Guid.NewGuid();

        var manifest = new PinManifest(
            PinPersistence.SchemaVersion,
            OpenPins:
            [
                new PersistedPinEntry
                {
                    Id = imageId,
                    Kind = PinContentKind.Image,
                    ImageFile = PinPersistence.BaseImageFileName(imageId),
                    RenderedImageFile = PinPersistence.RenderedImageFileName(imageId),
                    RecordId = recordId,
                    CenterX = 420.5,
                    CenterY = 310.25,
                    Zoom = 1.25,
                    Opacity = 0.65,
                    IsClickThrough = true,
                    Style = new PinStyleMetadata(CornerRadius: 14, Padding: 24, Shadow: true, Background: 0xFFFFFFFF, Scale: 1.5),
                    Annotations =
                    [
                        new CaptureAnnotation(CaptureTool.StepStamp, new(0.2, 0.3), new(0.2, 0.3), 0xFF3B30, 6, SequenceNumber: 1) { Id = stepId },
                        new CaptureAnnotation(CaptureTool.Highlighter, new(0.1, 0.5), new(0.6, 0.5), 0xFFD60A, 18)
                        {
                            Points = [new(0.1, 0.5), new(0.4, 0.5), new(0.6, 0.5)],
                            HighlighterStyle = HighlighterStyle.Freehand,
                            Opacity = 0.45,
                        },
                        new CaptureAnnotation(CaptureTool.Eraser, new(0.1, 0.1), new(0.2, 0.2), 0x000000, 20)
                        {
                            Id = maskId,
                            Points = [new(0.1, 0.1), new(0.2, 0.2)],
                            EraserMode = EraserMode.RestoreMask,
                        },
                    ],
                },
                new PersistedPinEntry
                {
                    Id = textId,
                    Kind = PinContentKind.Text,
                    Text = "Hello PastePlus",
                    CenterX = 800,
                    CenterY = 200,
                    Zoom = 0.9,
                    Opacity = 0.8,
                    IsClickThrough = false,
                },
            ],
            RecentlyClosedPins: Array.Empty<PersistedPinEntry>());

        var bytes = PinPersistence.Encode(manifest);
        var decoded = PinPersistence.Decode(PinPersistence.Parse(bytes));

        Assert.Equal(2, decoded.OpenPins.Count);
        var restoredImage = decoded.OpenPins[0];
        Assert.Equal(imageId, restoredImage.Id);
        Assert.Equal(PinContentKind.Image, restoredImage.Kind);
        Assert.Equal(PinPersistence.BaseImageFileName(imageId), restoredImage.ImageFile);
        Assert.Equal(PinPersistence.RenderedImageFileName(imageId), restoredImage.RenderedImageFile);
        Assert.Equal(recordId, restoredImage.RecordId);
        Assert.Equal(420.5, restoredImage.CenterX, 4);
        Assert.Equal(310.25, restoredImage.CenterY, 4);
        Assert.Equal(1.25, restoredImage.Zoom, 4);
        Assert.Equal(0.65, restoredImage.Opacity, 4);
        Assert.True(restoredImage.IsClickThrough);
        Assert.Equal(14, restoredImage.Style.CornerRadius);
        Assert.Equal(1.5, restoredImage.Style.Scale);
        Assert.Equal(3, restoredImage.Annotations.Count);
        Assert.Equal(CaptureTool.StepStamp, restoredImage.Annotations[0].Tool);
        Assert.Equal(1, restoredImage.Annotations[0].SequenceNumber);
        Assert.Equal(0.45, restoredImage.Annotations[1].Opacity, 4);
        Assert.Equal(EraserMode.RestoreMask, restoredImage.Annotations[2].EraserMode);

        // Startup safety rule MUST reset IsClickThrough = false on all pins.
        var launchNormalized = PinPersistence.NormalizeForLaunch(decoded);
        Assert.All(launchNormalized.OpenPins, entry => Assert.False(entry.IsClickThrough));
    }

    [Fact]
    public void CorruptJsonAndTraversalFilenamesFallbackSafely()
    {
        using var temp = new TestData.TempDirectory();
        var pinsDir = temp.File("Pins");
        Directory.CreateDirectory(pinsDir);
        File.WriteAllText(Path.Combine(pinsDir, PinPersistence.ManifestFileName), "{not-valid-json");

        var corruptLoaded = PinPersistence.Load(pinsDir);
        Assert.Empty(corruptLoaded.OpenPins);
        Assert.Empty(corruptLoaded.RecentlyClosedPins);

        var validId = Guid.NewGuid();
        var payload = $$"""
        {
          "schemaVersion": 1,
          "openPins": [
            {"id": "bad-guid", "kind": "image", "imageFile": "a.png"},
            {"id": "{{Guid.NewGuid():D}}", "kind": "image", "imageFile": "../escape.png"},
            {"id": "{{Guid.NewGuid():D}}", "kind": "text", "text": "   "},
            {"id": "{{validId:D}}", "kind": "image", "imageFile": "ok.png", "opacity": 0.01, "zoom": 99}
          ],
          "recentlyClosedPins": []
        }
        """;
        var parsed = PinPersistence.Decode(PinPersistence.Parse(Encoding.UTF8.GetBytes(payload)));
        var single = Assert.Single(parsed.OpenPins);
        Assert.Equal(validId, single.Id);
        Assert.Equal("ok.png", single.ImageFile);
        Assert.Equal(PinLayout.MinOpacity, single.Opacity, 4);
        Assert.Equal(PinLayout.MaxZoom, single.Zoom, 4);
    }

    [Fact]
    public void ClosedPinHistoryCapsAtFiveAndCleansOrphanedPngsOnSave()
    {
        using var temp = new TestData.TempDirectory();
        var pinsDir = temp.File("Pins");
        var manifest = PinManifest.Empty;
        var ids = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();

        foreach (var id in ids)
        {
            var file = PinPersistence.BaseImageFileName(id);
            PinPersistence.SaveImageAtomic(pinsDir, file, [1, 2, 3, 4]);
            manifest = PinPersistence.RecordClosedPin(manifest, new PersistedPinEntry
            {
                Id = id,
                Kind = PinContentKind.Image,
                ImageFile = file,
                IsClickThrough = true,
            });
        }

        // Also create an orphaned PNG that is not referenced by any pin.
        var orphanFile = Path.Combine(pinsDir, "orphan.png");
        File.WriteAllBytes(orphanFile, [9, 9, 9]);

        PinPersistence.SaveAtomic(pinsDir, manifest);

        var reloaded = PinPersistence.Load(pinsDir);
        Assert.Equal(PinPersistence.MaxRecentlyClosedPins, reloaded.RecentlyClosedPins.Count);
        // Most recently closed is first (ids[6], ids[5], ids[4], ids[3], ids[2]).
        Assert.Equal(ids[6], reloaded.RecentlyClosedPins[0].Id);
        Assert.Equal(ids[2], reloaded.RecentlyClosedPins[4].Id);
        Assert.All(reloaded.RecentlyClosedPins, entry => Assert.False(entry.IsClickThrough));

        Assert.False(File.Exists(orphanFile));
        Assert.False(File.Exists(Path.Combine(pinsDir, PinPersistence.BaseImageFileName(ids[0]))));
        Assert.False(File.Exists(Path.Combine(pinsDir, PinPersistence.BaseImageFileName(ids[1]))));
        Assert.True(File.Exists(Path.Combine(pinsDir, PinPersistence.BaseImageFileName(ids[6]))));

        var (popped, afterPop) = PinPersistence.PopRecentlyClosed(reloaded);
        Assert.NotNull(popped);
        Assert.Equal(ids[6], popped!.Id);
        Assert.Equal(4, afterPop.RecentlyClosedPins.Count);
        Assert.Single(afterPop.OpenPins);
    }

    [Fact]
    public void PinLayoutClampsOpacityAndRestoredCoordinatesToWorkArea()
    {
        Assert.Equal(1.0, PinLayout.ClampOpacity(double.NaN));
        Assert.Equal(0.2, PinLayout.ClampOpacity(0.05));
        Assert.Equal(1.0, PinLayout.ClampOpacity(1.5));

        var up = PinLayout.StepOpacityByWheel(0.5, 120);
        Assert.Equal(0.55, up, 4);
        var down = PinLayout.StepOpacityByWheel(0.2, -120);
        Assert.Equal(0.2, down, 4);

        // Pin completely off-screen to the right gets clamped so >= 40px remains visible
        var (cx, cy) = PinLayout.ClampCenterToWorkArea(5000, -500, 200, 100, 1.0, 0, 0, 1920, 1080);
        Assert.InRange(cx, 40 - 100, 1920 - 40 + 100);
        Assert.InRange(cy, 40 - 50, 1080 - 40 + 50);
    }
}
