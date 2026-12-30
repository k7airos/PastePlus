namespace PastePlus.Core.Settings;

/// <summary>钉图窗口左键双击触发的预置动作（与 macOS PinDoubleClickAction 共用同一套序列化 key 与默认行为）。</summary>
public enum PinDoubleClickAction
{
    EditAnnotations,
    ClosePin,
    ActualSize,
    Copy,
    Download,
    SaveAs,
    RecognizeText,
    ToggleClickThrough,
    None,
}

/// <summary>钉图双击事件经交互边界校验后的最终派发结果。</summary>
public enum PinDoubleClickResolution
{
    EditAnnotations,
    ClosePin,
    ActualSize,
    SmartMagnifyFallback,
    Copy,
    Download,
    SaveAs,
    RecognizeText,
    ToggleClickThrough,
    Ignored,
}

/// <summary>钉图双击动作的编解码、文案、右键菜单动态标注与交互边界解析（对齐 macOS PinDoubleClickPolicy）。</summary>
public static class PinDoubleClickPolicy
{
    public const PinDoubleClickAction Default = PinDoubleClickAction.EditAnnotations;

    public static readonly PinDoubleClickAction[] All =
    [
        PinDoubleClickAction.EditAnnotations,
        PinDoubleClickAction.ClosePin,
        PinDoubleClickAction.ActualSize,
        PinDoubleClickAction.Copy,
        PinDoubleClickAction.Download,
        PinDoubleClickAction.SaveAs,
        PinDoubleClickAction.RecognizeText,
        PinDoubleClickAction.ToggleClickThrough,
        PinDoubleClickAction.None,
    ];

    public static string RawValue(this PinDoubleClickAction action) => action switch
    {
        PinDoubleClickAction.EditAnnotations => "editAnnotations",
        PinDoubleClickAction.ClosePin => "closePin",
        PinDoubleClickAction.ActualSize => "actualSize",
        PinDoubleClickAction.Copy => "copy",
        PinDoubleClickAction.Download => "download",
        PinDoubleClickAction.SaveAs => "saveAs",
        PinDoubleClickAction.RecognizeText => "recognizeText",
        PinDoubleClickAction.ToggleClickThrough => "toggleClickThrough",
        PinDoubleClickAction.None => "none",
        _ => "editAnnotations",
    };

    public static string DisplayTitle(this PinDoubleClickAction action) => action switch
    {
        PinDoubleClickAction.EditAnnotations => L("重新编辑", "Edit Annotations"),
        PinDoubleClickAction.ClosePin => L("关闭钉图", "Close Pin"),
        PinDoubleClickAction.ActualSize => L("恢复原始尺寸 (100%)", "Actual Size (100%)"),
        PinDoubleClickAction.Copy => L("复制", "Copy"),
        PinDoubleClickAction.Download => L("下载", "Download"),
        PinDoubleClickAction.SaveAs => L("另存为…", "Save As…"),
        PinDoubleClickAction.RecognizeText => L("识别文字", "Recognize Text"),
        PinDoubleClickAction.ToggleClickThrough => L("鼠标穿透", "Click-Through"),
        PinDoubleClickAction.None => L("无操作", "Do Nothing"),
        _ => L("重新编辑", "Edit Annotations"),
    };

    public static PinDoubleClickAction Parse(string? raw) => TryParse(raw, out var action) ? action : Default;

    public static bool TryParse(string? raw, out PinDoubleClickAction action)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            action = Default;
            return false;
        }
        switch (raw.Trim().ToLowerInvariant())
        {
            case "editannotations":
                action = PinDoubleClickAction.EditAnnotations;
                return true;
            case "closepin":
                action = PinDoubleClickAction.ClosePin;
                return true;
            case "actualsize":
                action = PinDoubleClickAction.ActualSize;
                return true;
            case "copy":
                action = PinDoubleClickAction.Copy;
                return true;
            case "download":
                action = PinDoubleClickAction.Download;
                return true;
            case "saveas":
                action = PinDoubleClickAction.SaveAs;
                return true;
            case "recognizetext":
                action = PinDoubleClickAction.RecognizeText;
                return true;
            case "toggleclickthrough":
                action = PinDoubleClickAction.ToggleClickThrough;
                return true;
            case "none":
                action = PinDoubleClickAction.None;
                return true;
            default:
                action = Default;
                return false;
        }
    }

    /// <summary>
    /// 动态格式化钉图右键菜单标题：
    /// - 仅在 configuredAction != None 且 itemAction == configuredAction 时追加双击标注；
    /// - 若菜单项已有键盘快捷键提示（如 Esc、Ctrl+E），合并至同一对括号中（如 关闭钉图（Esc / 双击）），避免重复括号；
    /// - 若无快捷键提示，直接拼接 （双击） /  (Double-click)。
    /// </summary>
    public static string FormatMenuTitle(
        string baseTitle,
        string? shortcutHint,
        PinDoubleClickAction itemAction,
        PinDoubleClickAction configuredAction)
    {
        var isDoubleClick = configuredAction != PinDoubleClickAction.None && itemAction == configuredAction;
        var trimmedShortcut = shortcutHint?.Trim();
        var hasShortcut = !string.IsNullOrEmpty(trimmedShortcut);
        var doubleClickTag = L("双击", "Double-click");

        if (hasShortcut)
        {
            var combined = isDoubleClick ? $"{trimmedShortcut} / {doubleClickTag}" : trimmedShortcut!;
            return baseTitle + L($"（{combined}）", $" ({combined})");
        }
        if (isDoubleClick)
        {
            return baseTitle + L($"（{doubleClickTag}）", $" ({doubleClickTag})");
        }
        return baseTitle;
    }

    /// <summary>结合交互边界状态解析一次左键双击应当执行的动作。</summary>
    public static PinDoubleClickResolution Resolve(
        PinDoubleClickAction configuredAction,
        bool isClickThrough,
        bool hasModifierKeys,
        bool isModalOrMenuOpen,
        bool isEditableImage,
        bool isImageContent,
        bool isOcrSupported = true,
        bool nonEditableEditFallbackToSmartMagnify = true)
    {
        if (isClickThrough || hasModifierKeys || isModalOrMenuOpen)
        {
            return PinDoubleClickResolution.Ignored;
        }

        return configuredAction switch
        {
            PinDoubleClickAction.None => PinDoubleClickResolution.Ignored,
            PinDoubleClickAction.EditAnnotations => isEditableImage
                ? PinDoubleClickResolution.EditAnnotations
                : (nonEditableEditFallbackToSmartMagnify
                    ? PinDoubleClickResolution.SmartMagnifyFallback
                    : PinDoubleClickResolution.ActualSize),
            PinDoubleClickAction.ClosePin => PinDoubleClickResolution.ClosePin,
            PinDoubleClickAction.ActualSize => PinDoubleClickResolution.ActualSize,
            PinDoubleClickAction.Copy => PinDoubleClickResolution.Copy,
            PinDoubleClickAction.Download => PinDoubleClickResolution.Download,
            PinDoubleClickAction.SaveAs => PinDoubleClickResolution.SaveAs,
            PinDoubleClickAction.RecognizeText => isImageContent && isOcrSupported
                ? PinDoubleClickResolution.RecognizeText
                : PinDoubleClickResolution.Ignored,
            PinDoubleClickAction.ToggleClickThrough => PinDoubleClickResolution.ToggleClickThrough,
            _ => PinDoubleClickResolution.Ignored,
        };
    }
}
