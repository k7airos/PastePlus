using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public sealed class SettingsAndUtilitiesPolicyTests
{
    [Fact]
    public void CompositeControlsFillTheWideSlot()
    {
        Assert.Equal(SettingsLayout.WideSlot, SettingsLayout.SliderTrackWidth + SettingsLayout.SlotSpacing + SettingsLayout.SliderValueWidth + SettingsLayout.SlotSpacing + SettingsLayout.SliderResetSize);
        Assert.Equal(SettingsLayout.WideSlot, SettingsLayout.PreviewPickerWidth + SettingsLayout.SlotSpacing + SettingsLayout.PreviewButtonSize);
    }

    [Fact]
    public void MinimumSettingsWindowStillFitsTheWidestSlot()
    {
        // 最小窗口下，内容列减去两侧 24 外边距和卡片内边距后，仍放得下宽槽和一列标题。
        var column = SettingsLayout.MinimumWidth - SettingsLayout.SidebarWidth - 1 - 48;
        Assert.True(column - SettingsLayout.RowInset * 2 - SettingsLayout.WideSlot >= 120);
    }

    [Theory]
    [InlineData(0, 3, 1, 1)]
    [InlineData(2, 3, 1, 0)]
    [InlineData(0, 3, -1, 2)]
    [InlineData(5, 0, 1, 0)]
    public void SearchSelectionWrapsAround(int current, int count, int delta, int expected) =>
        Assert.Equal(expected, SettingsSearchNavigation.Move(current, count, delta));

    [Theory]
    [InlineData(false, false, false, true, UtilitiesPanelAction.Show)]
    [InlineData(false, false, true, true, UtilitiesPanelAction.Show)]
    [InlineData(true, false, false, true, UtilitiesPanelAction.Hide)]
    [InlineData(true, true, true, true, UtilitiesPanelAction.Hide)]
    [InlineData(true, false, true, true, UtilitiesPanelAction.SwitchTab)]
    [InlineData(true, false, false, false, UtilitiesPanelAction.Show)]
    public void SecondPressTogglesOrSwitchesTheSingleUtilitiesWindow(bool visible, bool currentQr, bool requestedQr, bool toggle, UtilitiesPanelAction expected) =>
        Assert.Equal(expected, UtilitiesPanelPolicy.Resolve(visible, currentQr, requestedQr, toggle));

    [Fact]
    public void UtilitiesHideOnlyWhenNothingIsInProgress()
    {
        Assert.True(UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide: false, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide: true, pinned: true, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide: true, pinned: false, popupOpen: true, dialogOpen: false, dragging: false));
        Assert.False(UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide: true, pinned: false, popupOpen: false, dialogOpen: true, dragging: false));
        Assert.False(UtilitiesPanelPolicy.ShouldHideOnDeactivate(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: true));
    }

    [Fact]
    public void LongPathsKeepTheDriveAndTheLastFolder()
    {
        var path = @"C:\Users\someone\Documents\Projects\archive\Screenshots";
        var shortened = SettingsLayout.MiddleTruncate(path, 30);
        Assert.Equal(30, shortened.Length);
        Assert.StartsWith(@"C:\Users", shortened);
        Assert.EndsWith(@"Screenshots", shortened);
        Assert.Contains("…", shortened);
        Assert.Equal("short", SettingsLayout.MiddleTruncate("short", 30));
    }
}
