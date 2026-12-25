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
    public void UtilitiesDeactivateDefersWhileLeftMouseButtonIsHeldAndHidesWhenReleasedOutside()
    {
        var tracker = new UtilitiesDeactivateTracker();

        // 键盘切窗（左键未按下）：立即隐藏，不进入等待轮询。
        Assert.Equal(
            UtilitiesDeactivateDecision.Hide,
            tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: false));
        Assert.False(tracker.IsWaiting);

        // 外部应用按下左键失焦：先不隐藏，进入短暂松手等待。
        Assert.Equal(
            UtilitiesDeactivateDecision.WaitForMouseRelease,
            tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true));
        Assert.True(tracker.IsWaiting);

        // 按住期间且未进入待办窗口：继续等待。
        Assert.Equal(
            UtilitiesDeactivateDecision.WaitForMouseRelease,
            tracker.OnPoll(leftMouseButtonDown: true, cursorInsideWindow: false, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.True(tracker.IsWaiting);

        // 在外部直接松开左键且从未拖入本窗口：按原规则隐藏，并立即结束等待。
        Assert.Equal(
            UtilitiesDeactivateDecision.Hide,
            tracker.OnPoll(leftMouseButtonDown: false, cursorInsideWindow: false, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(tracker.IsWaiting);
    }

    [Fact]
    public void UtilitiesDeactivateKeepsWindowOpenAfterDragEnterOrHoverInsideWindow()
    {
        var tracker = new UtilitiesDeactivateTracker();

        // 场景 A：OLE DragEnter / Drop 触发，即使松手瞬间 Drop 已先把 dragging 复位为 false，也保持窗口打开。
        Assert.Equal(
            UtilitiesDeactivateDecision.WaitForMouseRelease,
            tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true));
        tracker.NoteDragEntered();
        Assert.True(tracker.EnteredWindow);
        Assert.Equal(
            UtilitiesDeactivateDecision.KeepOpen,
            tracker.OnPoll(leftMouseButtonDown: false, cursorInsideWindow: false, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(tracker.IsWaiting);
        Assert.False(tracker.EnteredWindow);

        // 场景 B：按住左键移入本窗口悬停后松开，保持打开。
        Assert.Equal(
            UtilitiesDeactivateDecision.WaitForMouseRelease,
            tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true));
        Assert.Equal(
            UtilitiesDeactivateDecision.WaitForMouseRelease,
            tracker.OnPoll(leftMouseButtonDown: true, cursorInsideWindow: true, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.True(tracker.EnteredWindow);
        Assert.Equal(
            UtilitiesDeactivateDecision.KeepOpen,
            tracker.OnPoll(leftMouseButtonDown: false, cursorInsideWindow: true, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(tracker.IsWaiting);
    }

    [Fact]
    public void UtilitiesDeactivateCancelsImmediatelyOnReactivatePinOrClose()
    {
        var tracker = new UtilitiesDeactivateTracker();

        // 原本就豁免（如已钉住 / 关闭自动隐藏 / 打开弹窗）时，即便按着左键也不启动轮询。
        Assert.Equal(
            UtilitiesDeactivateDecision.KeepOpen,
            tracker.OnDeactivated(autoHide: true, pinned: true, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true));
        Assert.False(tracker.IsWaiting);

        // 等待期间窗口重新激活：立即取消等待。
        tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true);
        Assert.True(tracker.IsWaiting);
        Assert.Equal(
            UtilitiesDeactivateDecision.KeepOpen,
            tracker.OnPoll(leftMouseButtonDown: true, cursorInsideWindow: false, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, windowVisible: true, windowActive: true));
        Assert.False(tracker.IsWaiting);

        // 等待期间用户钉住窗口：立即取消等待。
        tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true);
        Assert.Equal(
            UtilitiesDeactivateDecision.KeepOpen,
            tracker.OnPoll(leftMouseButtonDown: true, cursorInsideWindow: false, autoHide: true, pinned: true, popupOpen: false, dialogOpen: false, dragging: false));
        Assert.False(tracker.IsWaiting);

        // 等待期间窗口关闭或隐藏：立即取消等待。
        tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true);
        Assert.Equal(
            UtilitiesDeactivateDecision.KeepOpen,
            tracker.OnPoll(leftMouseButtonDown: true, cursorInsideWindow: false, autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, windowVisible: false));
        Assert.False(tracker.IsWaiting);

        // 显式 Cancel（如 Activated 重新获得焦点 / WhenClosed）立即清零状态。
        tracker.OnDeactivated(autoHide: true, pinned: false, popupOpen: false, dialogOpen: false, dragging: false, leftMouseButtonDown: true);
        tracker.NoteDragEntered();
        tracker.Cancel();
        Assert.False(tracker.IsWaiting);
        Assert.False(tracker.EnteredWindow);
    }

    [Theory]
    [InlineData(0, 5, 5, -1, 0, 4)]
    [InlineData(4, 5, 5, 1, 0, 0)]
    [InlineData(0, 5, 5, 0, -1, 4)]
    [InlineData(4, 5, 5, 0, 1, 0)]
    [InlineData(0, 5, 3, 0, 1, 3)]
    [InlineData(1, 5, 3, 0, 1, 4)]
    [InlineData(2, 5, 3, 0, 1, 4)]
    [InlineData(3, 5, 3, 0, 1, 0)]
    [InlineData(4, 5, 3, 0, 1, 1)]
    [InlineData(3, 5, 3, 0, -1, 0)]
    [InlineData(0, 5, 3, 0, -1, 3)]
    [InlineData(2, 5, 3, 0, -1, 4)]
    [InlineData(0, 0, 3, 1, 0, -1)]
    public void SelectionGroupArrowNavigationWrapsAcrossRowsAndColumns(
        int current,
        int count,
        int columns,
        int dx,
        int dy,
        int expected) =>
        Assert.Equal(expected, SelectionGroupNavigation.Move(current, count, columns, dx, dy));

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
