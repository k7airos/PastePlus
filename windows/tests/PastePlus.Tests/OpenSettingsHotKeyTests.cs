using System.Text.Json.Nodes;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

public class OpenSettingsHotKeyTests
{
    private static readonly HotKey Key = new(0x4F, HotKey.ModControl | HotKey.ModAlt);

    [Fact]
    public void DefaultsToUnsetAndRoundTripsUnderTheMacKey()
    {
        Assert.False(new AppSettings().OpenSettingsHotKey.IsAssigned);
        var old = SettingsCodec.Decode(SettingsCodec.Parse("""{"schemaVersion":1}"""u8.ToArray()));
        Assert.False(old.OpenSettingsHotKey.IsAssigned);
        var bad = SettingsCodec.Decode(SettingsCodec.Parse("""{"openSettingsHotKey":"ctrl+o","isMonitoringPaused":true}"""u8.ToArray()));
        Assert.False(bad.OpenSettingsHotKey.IsAssigned);
        Assert.True(bad.IsMonitoringPaused);

        var json = SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { OpenSettingsHotKey = Key }, new JsonObject()));
        Assert.NotNull(json["openSettingsHotKey"]);
        Assert.Equal(Key, SettingsCodec.Decode(json).OpenSettingsHotKey);
    }

    [Fact]
    public void FollowsTheSharedConflictRules()
    {
        Assert.True(HotKeySlot.OpenSettings.IsGlobal);
        // 后设置的生效：原来占用的位置清空。
        var taken = HotKeyAssignment.Assign(new AppSettings { CollageHotKey = Key }, HotKeySlot.OpenSettings, Key);
        Assert.Equal(Key, taken.Settings.OpenSettingsHotKey);
        Assert.False(taken.Settings.CollageHotKey.IsAssigned);
        // 截图快捷键不能被占用。
        var blocked = HotKeyAssignment.Assign(new AppSettings { ScreenshotHotKey = Key }, HotKeySlot.OpenSettings, Key);
        Assert.Equal(HotKeySlot.Screenshot, blocked.BlockedBy);
        Assert.False(blocked.Settings.OpenSettingsHotKey.IsAssigned);
    }
}
