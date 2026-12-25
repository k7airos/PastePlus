using System.Text.Json.Nodes;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.Tests;

/// <summary>隐藏托盘图标的规则（mac normalizeMenuBarIcon）。</summary>
public class TrayIconSettingTests
{
    private static readonly HotKey Key = new(0x4F, HotKey.ModControl | HotKey.ModAlt);

    private static AppSettings Decode(string json) =>
        SettingsCodec.Decode(SettingsCodec.Parse(System.Text.Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void ShownByDefaultAndForOldOrBadValues()
    {
        Assert.True(new AppSettings().ShowTrayIcon);
        Assert.True(Decode("""{"schemaVersion":1}""").ShowTrayIcon);
        var bad = Decode("""{"showMenuBarIcon":"no","isMonitoringPaused":true}""");
        Assert.True(bad.ShowTrayIcon);
        Assert.True(bad.IsMonitoringPaused);
        // 没有快捷键的配置里写着隐藏，读进来也要显示。
        Assert.True(Decode("""{"showMenuBarIcon":false}""").ShowTrayIcon);
    }

    [Fact]
    public void HiddenOnlyWithAnOpenSettingsShortcutAndRoundTripsUnderTheMacKey()
    {
        var json = SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { ShowTrayIcon = false, OpenSettingsHotKey = Key }, new JsonObject()));
        Assert.False(json["showMenuBarIcon"]!.GetValue<bool>());
        Assert.False(SettingsCodec.Decode(json).ShowTrayIcon);

        var orphan = SettingsCodec.Parse(SettingsCodec.Encode(new AppSettings { ShowTrayIcon = false }, new JsonObject()));
        Assert.True(orphan["showMenuBarIcon"]!.GetValue<bool>());
    }

    [Fact]
    public void ClearingOrTakingTheShortcutBringsTheIconBackForGood()
    {
        using var dir = new TestData.TempDirectory();
        using var store = HistoryStore.Open(dir.File("database.sqlite3"), new ImageFileStore(dir.File("Images")), TimeProvider.System);
        var settings = new SettingsService(store);

        settings.Update(s => s with { ShowTrayIcon = false });
        Assert.True(settings.Current.ShowTrayIcon);

        settings.Update(s => s with { OpenSettingsHotKey = Key });
        settings.Update(s => s with { ShowTrayIcon = false });
        Assert.False(settings.Current.ShowTrayIcon);

        // 别的功能占用同一个快捷键，打开设置被清空。
        settings.Update(s => HotKeyAssignment.Assign(s, HotKeySlot.Collage, Key).Settings);
        Assert.True(settings.Current.ShowTrayIcon);

        // 重新设快捷键不会自动再隐藏。
        settings.Update(s => HotKeyAssignment.Assign(s, HotKeySlot.OpenSettings, Key).Settings);
        Assert.True(settings.Current.ShowTrayIcon);
        Assert.True(new SettingsService(store).Current.ShowTrayIcon);
    }
}
