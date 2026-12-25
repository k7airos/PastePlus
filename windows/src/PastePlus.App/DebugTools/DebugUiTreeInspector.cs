#if PASTEPLUS_DEBUG_TOOLS
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.DebugTools;
using PastePlus.Native.Windowing;
using Windows.Foundation;

namespace PastePlus.App.DebugTools;

/// <summary>
/// 调试版 WinUI 3 控件树检查器：在 UI 线程遍历 PastePlus 所有窗口（含打开的 Popup / Flyout / Dialog），
/// 生成带 ref 句柄、DIP 与物理屏幕坐标、语义属性及可执行动作列表的快照，供通用交互器精确寻址。
/// </summary>
internal sealed class DebugUiTreeInspector
{
    internal sealed record LiveWindowEntry(string Key, Window Window, bool IsVisible);

    internal sealed record ResolvedNode(
        string Ref,
        string WindowKey,
        Window Window,
        DependencyObject Element,
        UiNodeSnapshot Snapshot);

    private sealed record CachedEntry(
        string WindowKey,
        WeakReference<Window> WindowRef,
        WeakReference<DependencyObject> ElementRef,
        bool IsPopup,
        string? CachedText);

    private readonly Dictionary<string, CachedEntry> _refCache = new(StringComparer.OrdinalIgnoreCase);
    private long _snapshotGeneration;

    public IReadOnlyList<(LiveWindowEntry Entry, nint Hwnd, double Scale, int PopupCount, UiScreenBounds Bounds)> InspectWindows(
        IReadOnlyList<LiveWindowEntry> windows)
    {
        var result = new List<(LiveWindowEntry, nint, double, int, UiScreenBounds)>(windows.Count);
        foreach (var entry in windows)
        {
            var hwnd = TryGetHwnd(entry.Window);
            var scale = ResolveScale(entry.Window, hwnd);
            var popups = CountOpenPopups(entry.Window);
            var bounds = TryGetWindowBounds(entry.Window);
            result.Add((entry, hwnd, scale, popups, bounds));
        }
        return result;
    }

    public (IReadOnlyList<UiNodeSnapshot> Roots, int TotalNodes, bool Truncated) CaptureTree(
        IReadOnlyList<LiveWindowEntry> windows,
        UiTreeOptions options,
        bool refreshRefCache = true) =>
        CaptureTreeInternal(windows, options, refreshRefCache, transientCache: null);

    public ResolvedNode? Resolve(IReadOnlyList<LiveWindowEntry> windows, UiSelector selector, bool refreshRefCache = false)
    {
        if (selector.Ref is not null && _refCache.TryGetValue(selector.Ref, out var cached)
            && cached.WindowRef.TryGetTarget(out var cachedWindow)
            && cached.ElementRef.TryGetTarget(out var cachedElement))
        {
            var liveEntry = windows.FirstOrDefault(w => ReferenceEquals(w.Window, cachedWindow));
            if (liveEntry is not null
                && (!selector.VisibleOnly || liveEntry.IsVisible)
                && IsAttachedToLiveTree(cachedElement)
                && (!selector.VisibleOnly || IsVisibleWithAncestors(cachedElement)))
            {
                var hwnd = TryGetHwnd(cachedWindow);
                var scale = ResolveScale(cachedWindow, hwnd);
                var origin = hwnd != 0 ? WindowHelper.ClientOriginOnScreen(hwnd) : (0, 0);
                var snap = BuildNodeSnapshot(
                    cachedElement,
                    selector.Ref,
                    cached.WindowKey,
                    cachedWindow,
                    origin,
                    scale,
                    isPopup: cached.IsPopup,
                    children: Array.Empty<UiNodeSnapshot>(),
                    fallbackText: cached.CachedText);
                if (snap is not null && selector.Matches(snap))
                {
                    return new ResolvedNode(selector.Ref, cached.WindowKey, cachedWindow, cachedElement, snap);
                }
            }
            return null;
        }

        if (selector.Ref is not null) return null;

        var options = new UiTreeOptions
        {
            Window = selector.Window,
            MaxDepth = 32,
            MaxNodes = 4000,
            IncludeInvisible = !selector.VisibleOnly,
            InteractiveOnly = false,
            Compact = false,
            IncludePopups = true,
        };

        var tempMap = new Dictionary<string, CachedEntry>(StringComparer.OrdinalIgnoreCase);
        var (roots, _, _) = CaptureTreeInternal(windows, options, refreshRefCache, tempMap);
        var matched = selector.Resolve(roots);
        if (matched is null) return null;

        var sourceMap = refreshRefCache ? _refCache : tempMap;
        if (sourceMap.TryGetValue(matched.Ref, out var entry)
            && entry.WindowRef.TryGetTarget(out var win)
            && entry.ElementRef.TryGetTarget(out var element))
        {
            if (!refreshRefCache) _refCache[matched.Ref] = entry;
            return new ResolvedNode(matched.Ref, entry.WindowKey, win, element, matched);
        }
        return null;
    }

    public IReadOnlyList<UiNodeSnapshot> Query(IReadOnlyList<LiveWindowEntry> windows, UiSelector selector, int limit = 100, bool cacheMatches = true)
    {
        var options = new UiTreeOptions
        {
            Window = selector.Window,
            MaxDepth = 32,
            MaxNodes = 4000,
            IncludeInvisible = !selector.VisibleOnly,
            InteractiveOnly = false,
            Compact = false,
            IncludePopups = true,
        };

        var tempMap = new Dictionary<string, CachedEntry>(StringComparer.OrdinalIgnoreCase);
        var (roots, _, _) = CaptureTreeInternal(windows, options, refreshRefCache: false, tempMap);
        var matches = selector.MatchAll(roots, limit);
        if (cacheMatches)
        {
            foreach (var match in matches)
            {
                if (tempMap.TryGetValue(match.Ref, out var entry))
                {
                    _refCache[match.Ref] = entry;
                }
            }
        }
        return matches;
    }

    private (IReadOnlyList<UiNodeSnapshot> Roots, int TotalNodes, bool Truncated) CaptureTreeInternal(
        IReadOnlyList<LiveWindowEntry> windows,
        UiTreeOptions options,
        bool refreshRefCache,
        Dictionary<string, CachedEntry>? transientCache)
    {
        if (refreshRefCache)
        {
            _refCache.Clear();
        }
        _snapshotGeneration++;
        var generation = _snapshotGeneration;

        var rawRoots = new List<UiNodeSnapshot>();
        var totalNodes = 0;
        var truncated = false;

        foreach (var entry in windows)
        {
            if (options.Window is not null && !entry.Key.Equals(options.Window, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!options.IncludeInvisible && !entry.IsVisible)
                continue;

            var hwnd = TryGetHwnd(entry.Window);
            var scale = ResolveScale(entry.Window, hwnd);
            var clientOrigin = hwnd != 0 ? WindowHelper.ClientOriginOnScreen(hwnd) : (0, 0);
            var rootContent = entry.Window.Content;
            if (rootContent is null) continue;

            var nextId = 1;
            var rootSnapshot = WalkElement(
                rootContent,
                entry.Key,
                entry.Window,
                clientOrigin,
                scale,
                depth: 0,
                isPopup: false,
                generation: generation,
                cacheRefs: refreshRefCache,
                options: options,
                ref nextId,
                ref totalNodes,
                ref truncated,
                transientCache);

            if (rootSnapshot is not null) rawRoots.Add(rootSnapshot);

            if (options.IncludePopups && !truncated && rootContent.XamlRoot is { } xamlRoot)
            {
                IReadOnlyList<Popup> popups;
                try { popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot); }
                catch { popups = Array.Empty<Popup>(); }

                foreach (var popup in popups)
                {
                    if (truncated) break;
                    if (popup.Child is null) continue;
                    var popupNode = WalkElement(
                        popup.Child,
                        entry.Key,
                        entry.Window,
                        clientOrigin,
                        scale,
                        depth: 0,
                        isPopup: true,
                        generation: generation,
                        cacheRefs: refreshRefCache,
                        options: options,
                        ref nextId,
                        ref totalNodes,
                        ref truncated,
                        transientCache);
                    if (popupNode is not null) rawRoots.Add(popupNode);
                }
            }
        }

        var finalRoots = UiNodeSnapshot.PruneTree(rawRoots, options.InteractiveOnly, options.Compact);
        return (finalRoots, totalNodes, truncated);
    }

    private UiNodeSnapshot? WalkElement(
        DependencyObject element,
        string windowKey,
        Window window,
        (int X, int Y) clientOrigin,
        double scale,
        int depth,
        bool isPopup,
        long generation,
        bool cacheRefs,
        UiTreeOptions options,
        ref int nextId,
        ref int totalNodes,
        ref bool truncated,
        Dictionary<string, CachedEntry>? transientCache = null)
    {
        if (totalNodes >= options.MaxNodes)
        {
            truncated = true;
            return null;
        }

        var visible = IsElementVisible(element);
        if (!options.IncludeInvisible && !visible) return null;

        var refId = $"g{generation}:{windowKey}#{nextId++}";
        totalNodes++;

        var children = new List<UiNodeSnapshot>();
        if (depth < options.MaxDepth)
        {
            var childCount = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < childCount; i++)
            {
                if (totalNodes >= options.MaxNodes)
                {
                    truncated = true;
                    break;
                }
                var child = VisualTreeHelper.GetChild(element, i);
                var childSnap = WalkElement(
                    child,
                    windowKey,
                    window,
                    clientOrigin,
                    scale,
                    depth + 1,
                    isPopup,
                    generation,
                    cacheRefs,
                    options,
                    ref nextId,
                    ref totalNodes,
                    ref truncated,
                    transientCache);
                if (childSnap is not null) children.Add(childSnap);
            }
        }

        var snapshot = BuildNodeSnapshot(element, refId, windowKey, window, clientOrigin, scale, isPopup, children);
        var entry = new CachedEntry(windowKey, new WeakReference<Window>(window), new WeakReference<DependencyObject>(element), isPopup, snapshot?.Text);
        if (cacheRefs) _refCache[refId] = entry;
        if (transientCache is not null) transientCache[refId] = entry;
        return snapshot;
    }

    private static UiNodeSnapshot? BuildNodeSnapshot(
        DependencyObject element,
        string refId,
        string windowKey,
        Window window,
        (int X, int Y) clientOrigin,
        double scale,
        bool isPopup,
        IReadOnlyList<UiNodeSnapshot> children,
        string? fallbackText = null)
    {
        var typeName = element.GetType().Name;
        var binding = DebugInteraction.Get(element);
        var automationId = NonEmpty(AutomationProperties.GetAutomationId(element));
        var name = RedactAndTruncate(AutomationProperties.GetName(element), 200);
        var tooltip = RedactAndTruncate(ExtractTooltip(element), 200);
        var visible = IsElementVisible(element);
        var enabled = element is Control ctrl ? ctrl.IsEnabled : (element is UIElement ui ? ui.IsHitTestVisible : true);
        var focused = element is Control fc && fc.FocusState != FocusState.Unfocused;

        var (role, rawText, rawValue, isChecked, isSelected, interactive, actions) = ExtractSemantics(element, binding, children);
        var text = RedactAndTruncate(rawText ?? fallbackText, 200);
        var value = rawValue is null ? null : RedactAndTruncate(rawValue, 240, allowEmpty: true);

        var (bounds, screenBounds) = ComputeBounds(element, window, clientOrigin, scale);

        return new UiNodeSnapshot
        {
            Ref = refId,
            Window = windowKey,
            Type = typeName,
            Role = role,
            AutomationId = automationId,
            Name = name,
            Tooltip = tooltip,
            Text = text,
            Value = value,
            Checked = isChecked,
            Selected = isSelected,
            Visible = visible,
            Enabled = enabled,
            Focused = focused,
            Interactive = interactive,
            IsPopup = isPopup,
            Actions = actions,
            Bounds = bounds,
            ScreenBounds = screenBounds,
            Children = children,
        };
    }

    private static (
        string? Role,
        string? Text,
        string? Value,
        bool? Checked,
        bool? Selected,
        bool Interactive,
        IReadOnlyList<string> Actions)
        ExtractSemantics(DependencyObject element, DebugInteraction.Binding? binding, IReadOnlyList<UiNodeSnapshot> children)
    {
        if (binding is not null)
        {
            var bindingText = NonEmpty(binding.GetText?.Invoke()) ?? SummarizeChildText(children);
            return (
                binding.Role,
                bindingText,
                null,
                null,
                binding.IsSelected?.Invoke(),
                true,
                ["click", "hover"]);
        }

        switch (element)
        {
            case ToggleSwitch toggle:
                return (
                    "switch",
                    NonEmpty(toggle.Header?.ToString()),
                    toggle.IsOn ? "on" : "off",
                    toggle.IsOn,
                    null,
                    true,
                    ["toggle", "click", "focus"]);

            case CheckBox checkBox:
                return (
                    "checkbox",
                    ExtractContentText(checkBox.Content) ?? SummarizeChildText(children),
                    null,
                    checkBox.IsChecked,
                    null,
                    true,
                    ["toggle", "click", "focus"]);

            case RadioButton radio:
                return (
                    "radio",
                    ExtractContentText(radio.Content) ?? SummarizeChildText(children),
                    null,
                    radio.IsChecked,
                    radio.IsChecked,
                    true,
                    ["select", "click", "focus"]);

            case ToggleButton toggleBtn:
                return (
                    "toggleButton",
                    ExtractContentText(toggleBtn.Content) ?? SummarizeChildText(children),
                    null,
                    toggleBtn.IsChecked,
                    toggleBtn.IsChecked,
                    true,
                    ["toggle", "click", "focus"]);

            case ButtonBase button:
                return (
                    "button",
                    ExtractContentText(button.Content) ?? SummarizeChildText(children),
                    null,
                    null,
                    null,
                    true,
                    ["click", "focus", "hover"]);

            case ToggleMenuFlyoutItem toggleMenu:
                return (
                    "menuItem",
                    NonEmpty(toggleMenu.Text),
                    null,
                    toggleMenu.IsChecked,
                    null,
                    true,
                    ["toggle", "click"]);

            case MenuFlyoutItem menuItem:
                return (
                    "menuItem",
                    NonEmpty(menuItem.Text),
                    null,
                    null,
                    null,
                    true,
                    ["click"]);

            case PasswordBox passwordBox:
                return (
                    "passwordInput",
                    NonEmpty(passwordBox.PlaceholderText),
                    string.IsNullOrEmpty(passwordBox.Password) ? "" : $"[REDACTED:{passwordBox.Password.Length}]",
                    null,
                    null,
                    true,
                    ["setText", "focus", "key"]);

            case TextBox textBox:
                return (
                    "textInput",
                    NonEmpty(textBox.PlaceholderText),
                    textBox.Text ?? "",
                    null,
                    null,
                    true,
                    ["setText", "focus", "key", "click"]);

            case AutoSuggestBox suggestBox:
                return (
                    "searchInput",
                    NonEmpty(suggestBox.PlaceholderText),
                    suggestBox.Text ?? "",
                    null,
                    null,
                    true,
                    ["setText", "focus", "key", "click"]);

            case NumberBox numberBox:
                return (
                    "numberInput",
                    NonEmpty(numberBox.PlaceholderText),
                    double.IsNaN(numberBox.Value) ? "" : numberBox.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    null,
                    null,
                    true,
                    ["setValue", "setText", "focus"]);

            case Slider slider:
                return (
                    "slider",
                    NonEmpty(slider.Header?.ToString()),
                    slider.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    null,
                    null,
                    true,
                    ["setValue", "focus", "click"]);

            case ComboBox comboBox:
                return (
                    "combobox",
                    NonEmpty(comboBox.PlaceholderText),
                    ExtractContentText(comboBox.SelectedItem) ?? comboBox.SelectedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    null,
                    null,
                    true,
                    ["select", "click", "focus"]);

            case SelectorItem selectorItem:
                return (
                    "listItem",
                    ExtractContentText(selectorItem.Content) ?? SummarizeChildText(children),
                    null,
                    null,
                    selectorItem.IsSelected,
                    true,
                    ["select", "click", "focus"]);

            case ScrollViewer:
                return (
                    "scrollViewer",
                    null,
                    null,
                    null,
                    null,
                    true,
                    ["scroll"]);

            case TextBlock textBlock:
                return (
                    "text",
                    Truncate(textBlock.Text, 200),
                    null,
                    null,
                    null,
                    false,
                    Array.Empty<string>());

            default:
                // 带有明确无障碍名称或 Tooltip 的 Border/Panel 往往是自绘可交互卡片或按钮。
                var hasInteractiveHint = element is Border or Grid or StackPanel
                    && (NonEmpty(AutomationProperties.GetName(element)) is not null || ExtractTooltip(element) is not null);
                if (hasInteractiveHint)
                {
                    return (
                        "container",
                        SummarizeChildText(children),
                        null,
                        null,
                        null,
                        true,
                        ["click", "hover"]);
                }
                return (null, null, null, null, null, false, Array.Empty<string>());
        }
    }

    private static (UiBounds Bounds, UiScreenBounds ScreenBounds) ComputeBounds(
        DependencyObject element,
        Window window,
        (int X, int Y) clientOrigin,
        double scale)
    {
        if (element is not FrameworkElement fe) return default;
        var width = fe.ActualWidth;
        var height = fe.ActualHeight;
        if (width <= 0 || height <= 0) return default;

        try
        {
            var transform = fe.TransformToVisual(null);
            var topLeft = transform.TransformPoint(new Point(0, 0));
            var bounds = new UiBounds(topLeft.X, topLeft.Y, width, height);
            var screen = new UiScreenBounds(
                clientOrigin.X + (int)Math.Round(topLeft.X * scale),
                clientOrigin.Y + (int)Math.Round(topLeft.Y * scale),
                Math.Max(1, (int)Math.Round(width * scale)),
                Math.Max(1, (int)Math.Round(height * scale)));
            return (bounds, screen);
        }
        catch
        {
            return default;
        }
    }

    private static bool IsElementVisible(DependencyObject element)
    {
        if (element is not UIElement ui) return true;
        if (ui.Visibility != Visibility.Visible || ui.Opacity <= 0.001) return false;
        return true;
    }

    private static bool IsAttachedToLiveTree(DependencyObject element)
    {
        if (element is FrameworkElement fe) return fe.IsLoaded && fe.XamlRoot is not null;
        if (element is UIElement ui) return ui.XamlRoot is not null;
        return true;
    }

    private static bool IsVisibleWithAncestors(DependencyObject element)
    {
        var current = element;
        while (current is not null)
        {
            if (!IsElementVisible(current)) return false;
            current = VisualTreeHelper.GetParent(current);
        }
        return true;
    }

    private static string? RedactAndTruncate(string? raw, int maxLen, bool allowEmpty = false)
    {
        if (raw is null) return null;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return allowEmpty ? "" : null;
        var (redacted, _) = DebugSecretRedactor.Redact(trimmed);
        return redacted.Length <= maxLen ? redacted : redacted[..maxLen] + "…";
    }

    private static string? ExtractTooltip(DependencyObject element)
    {
        var tip = ToolTipService.GetToolTip(element);
        return tip switch
        {
            string s => NonEmpty(s),
            ToolTip tt => ExtractContentText(tt.Content),
            _ => null,
        };
    }

    private static string? ExtractContentText(object? content) => content switch
    {
        null => null,
        string s => Truncate(s, 200),
        TextBlock tb => Truncate(tb.Text, 200),
        _ => null,
    };

    private static string? SummarizeChildText(IReadOnlyList<UiNodeSnapshot> children)
    {
        if (children.Count == 0) return null;
        var parts = new List<string>(4);
        foreach (var child in children)
        {
            foreach (var node in child.DescendantsAndSelf())
            {
                if (string.IsNullOrWhiteSpace(node.Text)) continue;
                if (parts.Contains(node.Text)) continue;
                parts.Add(node.Text);
                if (parts.Count >= 4) break;
            }
            if (parts.Count >= 4) break;
        }
        return parts.Count == 0 ? null : Truncate(string.Join(" ", parts), 200);
    }

    private static string? NonEmpty(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? Truncate(string? value, int maxLen)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen] + "…";
    }

    internal static nint TryGetHwnd(Window window)
    {
        try { return Win32Interop.GetWindowFromWindowId(window.AppWindow.Id); }
        catch { return 0; }
    }

    internal static double ResolveScale(Window window, nint hwnd)
    {
        try
        {
            if (window.Content?.XamlRoot is { RasterizationScale: > 0 } root) return root.RasterizationScale;
        }
        catch { }
        return hwnd != 0 ? WindowHelper.ScaleFor(hwnd) : 1.0;
    }

    private static int CountOpenPopups(Window window)
    {
        try
        {
            return window.Content?.XamlRoot is { } root
                ? VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static UiScreenBounds TryGetWindowBounds(Window window)
    {
        try
        {
            var pos = window.AppWindow.Position;
            var size = window.AppWindow.Size;
            return new UiScreenBounds(pos.X, pos.Y, size.Width, size.Height);
        }
        catch
        {
            return default;
        }
    }
}
#endif
