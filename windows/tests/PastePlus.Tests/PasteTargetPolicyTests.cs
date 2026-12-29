using PastePlus.Core.Platform;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

public sealed class PasteTargetPolicyTests
{
    [Fact]
    public void ResolveTargetPrefersLiveForegroundThenLastExternalThenExisting()
    {
        var live = new WindowHandle(101);
        var lastExternal = new WindowHandle(202);
        var existing = new WindowHandle(303);

        Assert.Equal(live, PasteTargetPolicy.ResolveTarget(live, lastExternal, existing, preserveExisting: true));
        Assert.Equal(lastExternal, PasteTargetPolicy.ResolveTarget(default, lastExternal, existing, preserveExisting: true));
        Assert.Equal(existing, PasteTargetPolicy.ResolveTarget(default, default, existing, preserveExisting: true));
        Assert.Equal(default, PasteTargetPolicy.ResolveTarget(default, default, existing, preserveExisting: false));
    }

    [Fact]
    public void DesktopInlineRenameEditIsRecognizedAsValidPasteTarget()
    {
        Assert.True(PasteTargetPolicy.ShouldIgnoreShellWindow("Progman", hasFocusedEditControl: false));
        Assert.True(PasteTargetPolicy.ShouldIgnoreShellWindow("WorkerW", hasFocusedEditControl: false));
        Assert.False(PasteTargetPolicy.ShouldIgnoreShellWindow("Progman", hasFocusedEditControl: true));
        Assert.False(PasteTargetPolicy.ShouldIgnoreShellWindow("WorkerW", hasFocusedEditControl: true));
        // 任务栏等依然忽略
        Assert.True(PasteTargetPolicy.ShouldIgnoreShellWindow("Shell_TrayWnd", hasFocusedEditControl: true));
        Assert.False(PasteTargetPolicy.ShouldIgnoreShellWindow("CabinetWClass", hasFocusedEditControl: false));
    }

    [Theory]
    [InlineData("Edit", true)]
    [InlineData("EDIT", true)]
    [InlineData("RichEdit20W", true)]
    [InlineData("RICHEDIT50W", true)]
    [InlineData("RichEditD2DPT", true)]
    [InlineData("TInplaceEdit", true)]
    [InlineData("DirectUIEdit", true)]
    [InlineData("SysListView32", false)]
    [InlineData("DirectUIHWND", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FocusedEditClassNameDetectionMatchesWin32InlineEditors(string? className, bool expected)
    {
        Assert.Equal(expected, PasteTargetPolicy.IsFocusedEditClassName(className));
    }

    [Fact]
    public void TargetWindowActiveMatchesExactOrSameProcessOwnedWindowGroup()
    {
        // 精确命中
        Assert.True(PasteTargetPolicy.IsTargetWindowActive(100, 100, 100, 100, 10, 10, isTargetMinimized: false));

        // 目标窗口把前台激活转发给同进程的模态/归属子窗（currentRootOwner == targetWindow）
        Assert.True(PasteTargetPolicy.IsTargetWindowActive(200, 100, 100, 100, 10, 10, isTargetMinimized: false));

        // 两个窗口同属同一个 root owner（同进程多浮窗/子对话框）
        Assert.True(PasteTargetPolicy.IsTargetWindowActive(200, 300, 100, 100, 10, 10, isTargetMinimized: false));

        // 不同进程绝不误判为目标已激活
        Assert.False(PasteTargetPolicy.IsTargetWindowActive(200, 100, 100, 100, 11, 10, isTargetMinimized: false));

        // 同进程但无关的两个独立顶层窗口（不同 root owner）不误判
        Assert.False(PasteTargetPolicy.IsTargetWindowActive(200, 100, 200, 100, 10, 10, isTargetMinimized: false));

        // 目标已最小化时不误判
        Assert.False(PasteTargetPolicy.IsTargetWindowActive(200, 100, 100, 100, 10, 10, isTargetMinimized: true));
    }

    [Fact]
    public void NonActivatingKeyPolicyKeepsNavigationAndPasteNonActivating()
    {
        var historyKey = new HotKey(0x56, HotKey.ModControl | HotKey.ModAlt); // Ctrl+Alt+V
        var todoKey = new HotKey(0x54, HotKey.ModControl | HotKey.ModAlt);
        var favKey = new HotKey(0x44, HotKey.ModControl); // Ctrl+D
        var pinKey = new HotKey(0x50, HotKey.ModControl); // Ctrl+P
        var copyKey = new HotKey(0x43, HotKey.ModControl); // Ctrl+C

        // 导航、粘贴、关闭、切标签都不抢焦点
        foreach (var key in new uint[] { 0x1B, 0x0D, 0x25, 0x26, 0x27, 0x28, 0x09 })
        {
            Assert.Equal(
                NonActivatingKeyDecision.HandleInPanel,
                PanelKeyPolicy.ClassifyNonActivatingKey(key, 0, autoActivateOnTyping: true, historyKey, todoKey, favKey, pinKey, copyKey));
        }

        // Shift+Enter 去格式粘贴、Shift+Tab 反向切标签、Ctrl+1..7 跳页、收藏/贴图/复制快捷键均不抢焦点
        Assert.Equal(NonActivatingKeyDecision.HandleInPanel, PanelKeyPolicy.ClassifyNonActivatingKey(0x0D, HotKey.ModShift, true, historyKey, todoKey, favKey, pinKey, copyKey));
        Assert.Equal(NonActivatingKeyDecision.HandleInPanel, PanelKeyPolicy.ClassifyNonActivatingKey(0x09, HotKey.ModShift, true, historyKey, todoKey, favKey, pinKey, copyKey));
        Assert.Equal(NonActivatingKeyDecision.HandleInPanel, PanelKeyPolicy.ClassifyNonActivatingKey(0x32, HotKey.ModControl, true, historyKey, todoKey, favKey, pinKey, copyKey));
        Assert.Equal(NonActivatingKeyDecision.HandleInPanel, PanelKeyPolicy.ClassifyNonActivatingKey(0x44, HotKey.ModControl, true, historyKey, todoKey, favKey, pinKey, copyKey));
        Assert.Equal(NonActivatingKeyDecision.HandleInPanel, PanelKeyPolicy.ClassifyNonActivatingKey(0x50, HotKey.ModControl, true, historyKey, todoKey, favKey, pinKey, copyKey));
        Assert.Equal(NonActivatingKeyDecision.HandleInPanel, PanelKeyPolicy.ClassifyNonActivatingKey(0x43, HotKey.ModControl, true, historyKey, todoKey, favKey, pinKey, copyKey));
    }

    [Fact]
    public void NonActivatingKeyPolicyActivatesOnlyForSearchTypingAndModalEditors()
    {
        var historyKey = new HotKey(0x56, HotKey.ModControl | HotKey.ModAlt);

        // Ctrl+F 激活并聚焦搜索
        Assert.Equal(NonActivatingKeyDecision.ActivateAndFocusSearch, PanelKeyPolicy.ClassifyNonActivatingKey(0x46, HotKey.ModControl, true, historyKey));
        Assert.Equal(NonActivatingKeyDecision.ActivateAndFocusSearch, PanelKeyPolicy.ClassifyNonActivatingKey(0x46, HotKey.ModControl, false, historyKey));

        // F6 和 Ctrl+G 激活后进入对应交互
        Assert.Equal(NonActivatingKeyDecision.ActivateAndHandle, PanelKeyPolicy.ClassifyNonActivatingKey(0x75, 0, true, historyKey));
        Assert.Equal(NonActivatingKeyDecision.ActivateAndHandle, PanelKeyPolicy.ClassifyNonActivatingKey(0x47, HotKey.ModControl, true, historyKey));

        // 卡片栏/托盘直接打字触发搜索并补发按键；晾衣架默认收起搜索不截走字母键
        Assert.Equal(NonActivatingKeyDecision.ActivateAndReplayToSearch, PanelKeyPolicy.ClassifyNonActivatingKey(0x41, 0, autoActivateOnTyping: true, historyKey));
        Assert.Equal(NonActivatingKeyDecision.ActivateAndReplayToSearch, PanelKeyPolicy.ClassifyNonActivatingKey(0x39, 0, autoActivateOnTyping: true, historyKey));
        Assert.Equal(NonActivatingKeyDecision.PassThrough, PanelKeyPolicy.ClassifyNonActivatingKey(0x41, 0, autoActivateOnTyping: false, historyKey));

        // 系统热键 / Win 组合 / 呼出快捷键本身一律放行
        Assert.Equal(NonActivatingKeyDecision.PassThrough, PanelKeyPolicy.ClassifyNonActivatingKey(0x56, HotKey.ModWin, true, historyKey));
        Assert.Equal(NonActivatingKeyDecision.PassThrough, PanelKeyPolicy.ClassifyNonActivatingKey(0x56, HotKey.ModControl | HotKey.ModAlt, true, historyKey));
        Assert.Equal(NonActivatingKeyDecision.PassThrough, PanelKeyPolicy.ClassifyNonActivatingKey(0x09, HotKey.ModAlt, true, historyKey)); // Alt+Tab
        Assert.Equal(NonActivatingKeyDecision.PassThrough, PanelKeyPolicy.ClassifyNonActivatingKey(0x10, 0, true, historyKey)); // Shift
    }
}
