using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public sealed class PanelKeyPolicyTests
{
    private const int Tab = 0x09, Enter = 0x0D, Escape = 0x1B, Space = 0x20, Left = 0x25, Down = 0x28, F6 = 0x75;

    [Theory]
    [InlineData(Escape)]
    [InlineData(Enter)]
    [InlineData(Down)]
    [InlineData(Left)]
    [InlineData(Tab)]
    public void ImeCompositionKeepsEveryKey(int key)
    {
        foreach (var focus in Enum.GetValues<PanelFocusArea>())
        {
            Assert.Equal(PanelKeyRoute.Yield, PanelKeyPolicy.Route(key, focus, composing: true));
        }
    }

    [Fact]
    public void ImeProcessKeyIsNeverIntercepted() =>
        Assert.Equal(PanelKeyRoute.Yield, PanelKeyPolicy.Route(PanelKeyPolicy.ImeProcessKey, PanelFocusArea.Search, composing: false));

    [Theory]
    [InlineData(Enter)]
    [InlineData(Space)]
    [InlineData(Tab)]
    public void FocusedButtonKeepsItsKeys(int key) =>
        Assert.Equal(PanelKeyRoute.Yield, PanelKeyPolicy.Route(key, PanelFocusArea.Control, composing: false));

    [Fact]
    public void SearchAndContentKeepPanelShortcuts()
    {
        foreach (var key in new[] { Enter, Space, Tab, Escape, Down, Left })
        {
            Assert.Equal(PanelKeyRoute.Panel, PanelKeyPolicy.Route(key, PanelFocusArea.Search, composing: false));
            Assert.Equal(PanelKeyRoute.Panel, PanelKeyPolicy.Route(key, PanelFocusArea.Content, composing: false));
        }
    }

    [Fact]
    public void F6MovesIntoAndOutOfButtons()
    {
        Assert.Equal(PanelKeyRoute.EnterControls, PanelKeyPolicy.Route(F6, PanelFocusArea.Search, composing: false));
        Assert.Equal(PanelKeyRoute.EnterControls, PanelKeyPolicy.Route(F6, PanelFocusArea.Content, composing: false));
        Assert.Equal(PanelKeyRoute.LeaveControls, PanelKeyPolicy.Route(F6, PanelFocusArea.Control, composing: false));
        Assert.Equal(PanelKeyRoute.LeaveControls, PanelKeyPolicy.Route(Escape, PanelFocusArea.Control, composing: false));
    }

    [Fact]
    public void ArrowsFromAButtonReturnToContentFirst() =>
        Assert.Equal(PanelKeyRoute.LeaveThenPanel, PanelKeyPolicy.Route(Down, PanelFocusArea.Control, composing: false));

    [Fact]
    public void TodoInputKeepsEnterButStillSwitchesTabs()
    {
        Assert.Equal(PanelKeyRoute.Yield, PanelKeyPolicy.Route(Enter, PanelFocusArea.TextInput, composing: false));
        Assert.Equal(PanelKeyRoute.Panel, PanelKeyPolicy.Route(Tab, PanelFocusArea.TextInput, composing: false));
    }

    [Fact]
    public void LayoutMatchesSpec()
    {
        Assert.Equal(168, TrayPanelLayout.TileSide);
        Assert.InRange(TrayPanelLayout.FavoriteCardHeight, 64, 72);
        Assert.Equal(200, PanelToolbarLayout.SearchWidth(1280));
        Assert.Equal(240, PanelToolbarLayout.SearchWidth(1920));
    }
}
