namespace PastePlus.Core.Presentation;

public enum UtilitiesPanelAction { Show, Hide, SwitchTab }

/// <summary>待办与二维码窗口（全应用只有一个）的开关与自动隐藏。</summary>
public static class UtilitiesPanelPolicy
{
    /// <summary>快捷键、托盘或面板按钮再次打开时做什么。</summary>
    /// <param name="toggle">快捷键是开关：同一页再按一次收起；从记录新建待办等动作只会打开。</param>
    public static UtilitiesPanelAction Resolve(bool visible, bool currentQr, bool requestedQr, bool toggle)
    {
        if (!visible) return UtilitiesPanelAction.Show;
        if (currentQr != requestedQr) return UtilitiesPanelAction.SwitchTab;
        return toggle ? UtilitiesPanelAction.Hide : UtilitiesPanelAction.Show;
    }

    /// <summary>窗口失去焦点时要不要隐藏。钉住、有子弹窗或文件对话框、正在拖拽时保持打开。</summary>
    public static bool ShouldHideOnDeactivate(bool autoHide, bool pinned, bool popupOpen, bool dialogOpen, bool dragging) =>
        autoHide && !pinned && !popupOpen && !dialogOpen && !dragging;
}
