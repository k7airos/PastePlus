using System.Text.Json.Nodes;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

public class CursorPatchTests
{
    /// <summary>4×3 的画面，每个像素四个字节都等于它的序号。</summary>
    private static byte[] Frame() => Enumerable.Range(0, 4 * 3).SelectMany(i => Enumerable.Repeat((byte)i, 4)).ToArray();

    private static byte[] Solid(int pixels, byte value) => Enumerable.Repeat(value, pixels * 4).ToArray();

    [Fact]
    public void ShowingSwapsOnlyThePatchAndNeverTouchesThePlainFrame()
    {
        var plain = Frame();
        var patch = new CursorPatch(1, 1, 2, 2, Solid(4, 200));

        var shown = CursorPatch.Compose(plain, 4, 3, patch, show: true);

        var pixels = Enumerable.Range(0, 12).Select(i => (int)shown[i * 4]).ToArray();
        Assert.Equal([0, 1, 2, 3, 4, 200, 200, 7, 8, 200, 200, 11], pixels);
        Assert.Equal(Frame(), plain);
        Assert.Same(plain, CursorPatch.Compose(plain, 4, 3, patch, show: false));
        Assert.Same(plain, CursorPatch.Compose(plain, 4, 3, null, show: true));
    }

    [Theory]
    [InlineData(3, 0, 2, 2, 16)] // 超出右边
    [InlineData(-1, 0, 2, 2, 16)] // 负坐标
    [InlineData(0, 0, 2, 2, 12)] // 像素长度对不上（旧记录损坏）
    public void PatchThatDoesNotFitIsIgnored(int x, int y, int width, int height, int bytes)
    {
        var plain = Frame();
        Assert.Same(plain, CursorPatch.Compose(plain, 4, 3, new CursorPatch(x, y, width, height, new byte[bytes]), show: true));
    }

    [Fact]
    public void CursorAcrossTheScreenEdgeKeepsTheVisiblePart()
    {
        Assert.Equal(new CaptureRegion(0, 0, 2, 3), CursorPatch.Clip(-30, -29, 32, 32, 100, 100));
        Assert.Equal(new CaptureRegion(99, 90, 1, 10), CursorPatch.Clip(99, 90, 32, 32, 100, 100));
        Assert.Null(CursorPatch.Clip(100, 0, 32, 32, 100, 100));
        Assert.Null(CursorPatch.Clip(-32, 0, 32, 32, 100, 100));
    }

    [Fact]
    public void OffsetMovesThePatchIntoACrossMonitorImage()
    {
        var patch = new CursorPatch(0, 0, 2, 1, [1, 1, 1, 1, 2, 2, 2, 2]);

        var moved = patch.Offset(3, 1, 10, 10);
        Assert.Equal((3, 1, 2, 1), (moved!.X, moved.Y, moved.Width, moved.Height));
        // 选区从指针中间切开时只留选区里的那半。
        var clipped = patch.Offset(-1, 0, 10, 10);
        Assert.Equal((0, 0, 1, 1), (clipped!.X, clipped.Y, clipped.Width, clipped.Height));
        Assert.Equal([2, 2, 2, 2], clipped.Pixels);
        Assert.Null(patch.Offset(-2, 0, 10, 10));
    }

    [Theory]
    [InlineData(32, 96, 32)]
    [InlineData(32, 144, 48)]
    [InlineData(48, 192, 96)]
    [InlineData(0, 0, 32)]
    [InlineData(1000, 960, 512)]
    public void SystemCursorSizeFollowsTheMonitorScale(int baseSize, int dpi, int expected) =>
        Assert.Equal(expected, CursorPatch.SystemCursorSize(baseSize, (uint)dpi));

    [Fact]
    public void ShowPointerSettingIsOffByDefaultAndRoundTripsUnderScreenshotStyle()
    {
        Assert.False(new AppSettings().ScreenshotShowsCursor);
        Assert.False(SettingsCodec.Decode(SettingsCodec.Parse("""{"screenshotStyle":{}}"""u8.ToArray())).ScreenshotShowsCursor);
        var bad = SettingsCodec.Decode(SettingsCodec.Parse("""{"screenshotStyle":{"showsCursor":"yes","cornerRadius":12}}"""u8.ToArray()));
        Assert.False(bad.ScreenshotShowsCursor);
        Assert.Equal(12, bad.ScreenshotOutputRadius);

        var json = SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { ScreenshotShowsCursor = true }, new JsonObject()));
        Assert.True(json["screenshotStyle"]!["showsCursor"]!.GetValue<bool>());
        Assert.True(SettingsCodec.Decode(json).ScreenshotShowsCursor);
    }
}
