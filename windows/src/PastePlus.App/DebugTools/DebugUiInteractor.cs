#if PASTEPLUS_DEBUG_TOOLS
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.DebugTools;
using PastePlus.Native.DebugTools;
using PastePlus.Native.Windowing;
using WinRT;

namespace PastePlus.App.DebugTools;

/// <summary>
/// 调试版通用交互引擎：支持按 ref 或选择器定位任意 WinUI/自绘控件，优先走进程内语义调用（不抢焦点、不移鼠标），
/// 对自绘 Pointer 控件或显式 input 模式无缝回退到 Win32 SendInput 真实坐标交互。
/// </summary>
internal sealed class DebugUiInteractor(DebugUiTreeInspector inspector)
{
    public async Task<ControlRpcResponse> ClickAsync(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        var mode = (UiTreeOptions.ReadString(parameters, "mode") ?? "auto").ToLowerInvariant();
        var button = ParseMouseButton(UiTreeOptions.ReadString(parameters, "button"));
        var doubleClick = UiTreeOptions.ReadBool(parameters, "doubleClick") ?? false;
        var activateWindow = UiTreeOptions.ReadBool(parameters, "activateWindow") ?? true;

        // 支持直接按绝对屏幕坐标点击（无需选择器）。
        if (UiTreeOptions.ReadInt(parameters, "screenX") is { } rawX
            && UiTreeOptions.ReadInt(parameters, "screenY") is { } rawY
            && !UiSelector.Parse(parameters).HasAnyFilter)
        {
            var sent = await DebugInputInjector.ClickAsync(rawX, rawY, button, doubleClick);
            if (!sent) return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.Forbidden, "SendInput was blocked (check UIPI / privilege level).");
            return ControlRpcResponse.Success(id, new JsonObject
            {
                ["ok"] = true,
                ["method"] = "input",
                ["screenX"] = rawX,
                ["screenY"] = rawY,
            });
        }

        var selector = UiSelector.Parse(parameters);
        if (!selector.HasAnyFilter)
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/text/type) or screenX/screenY.");
        }

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching UI element found.");
        }

        var canUseInProcess = mode is "auto" or "invoke" && button == DebugMouseButton.Left && !doubleClick;
        if (canUseInProcess && TryInvokeInProcess(resolved.Element, out var invokeKind))
        {
            return ControlRpcResponse.Success(id, new JsonObject
            {
                ["ok"] = true,
                ["method"] = invokeKind,
                ["ref"] = resolved.Ref,
                ["window"] = resolved.WindowKey,
                ["type"] = resolved.Snapshot.Type,
            });
        }

        if (mode == "invoke")
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InternalError,
                $"Element '{resolved.Ref}' ({resolved.Snapshot.Type}) does not support in-process invoke; use mode='auto' or mode='input'.");
        }

        if (!resolved.Snapshot.ScreenBounds.IsNonEmpty)
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InternalError,
                $"Element '{resolved.Ref}' has empty screen bounds and cannot be clicked via input.");
        }

        if (activateWindow)
        {
            var hwnd = DebugUiTreeInspector.TryGetHwnd(resolved.Window);
            if (hwnd != 0) WindowHelper.BringToForeground(hwnd);
            await Task.Delay(30);
        }

        var offsetX = UiTreeOptions.ReadInt(parameters, "offsetX") ?? 0;
        var offsetY = UiTreeOptions.ReadInt(parameters, "offsetY") ?? 0;
        var cx = resolved.Snapshot.ScreenBounds.CenterX + offsetX;
        var cy = resolved.Snapshot.ScreenBounds.CenterY + offsetY;
        var clicked = await DebugInputInjector.ClickAsync(cx, cy, button, doubleClick);
        if (!clicked)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.Forbidden, "SendInput was blocked (check UIPI / privilege level).");

        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["ok"] = true,
            ["method"] = "input",
            ["ref"] = resolved.Ref,
            ["window"] = resolved.WindowKey,
            ["screenX"] = cx,
            ["screenY"] = cy,
        });
    }

    public ControlRpcResponse Hover(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        if (UiTreeOptions.ReadInt(parameters, "screenX") is { } rawX
            && UiTreeOptions.ReadInt(parameters, "screenY") is { } rawY
            && !UiSelector.Parse(parameters).HasAnyFilter)
        {
            DebugInputInjector.MoveCursor(rawX, rawY);
            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["screenX"] = rawX, ["screenY"] = rawY });
        }

        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching UI element found.");
        if (!resolved.Snapshot.ScreenBounds.IsNonEmpty)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InternalError, "Element has empty screen bounds.");

        var cx = resolved.Snapshot.ScreenBounds.CenterX;
        var cy = resolved.Snapshot.ScreenBounds.CenterY;
        DebugInputInjector.MoveCursor(cx, cy);
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["ok"] = true,
            ["ref"] = resolved.Ref,
            ["screenX"] = cx,
            ["screenY"] = cy,
        });
    }

    public async Task<ControlRpcResponse> DragAsync(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        var fromX = UiTreeOptions.ReadInt(parameters, "fromX");
        var fromY = UiTreeOptions.ReadInt(parameters, "fromY");
        var toX = UiTreeOptions.ReadInt(parameters, "toX");
        var toY = UiTreeOptions.ReadInt(parameters, "toY");

        var fromSelObj = parameters["from"] as JsonObject;
        var toSelObj = parameters["to"] as JsonObject;
        var fromSel = fromSelObj is not null ? UiSelector.Parse(fromSelObj) : null;
        var toSel = toSelObj is not null ? UiSelector.Parse(toSelObj) : null;

        // Resolve(..., refreshRefCache: false) 不会中途清空已有 refCache，因此混合 ref 与选择器时双方均可正常解析。
        if (fromSel is not null)
        {
            var resolved = inspector.Resolve(windows, fromSel, refreshRefCache: false);
            if (resolved is null || !resolved.Snapshot.ScreenBounds.IsNonEmpty)
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "Drag source element not found.");
            fromX = resolved.Snapshot.ScreenBounds.CenterX;
            fromY = resolved.Snapshot.ScreenBounds.CenterY;
        }
        if (toSel is not null)
        {
            var resolved = inspector.Resolve(windows, toSel, refreshRefCache: false);
            if (resolved is null || !resolved.Snapshot.ScreenBounds.IsNonEmpty)
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "Drag target element not found.");
            toX = resolved.Snapshot.ScreenBounds.CenterX;
            toY = resolved.Snapshot.ScreenBounds.CenterY;
        }

        if (!fromX.HasValue || !fromY.HasValue || !toX.HasValue || !toY.HasValue)
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide from/to selectors or fromX/fromY/toX/toY.");
        }

        var steps = UiTreeOptions.ReadInt(parameters, "steps") ?? 12;
        var durationMs = UiTreeOptions.ReadInt(parameters, "durationMs") ?? 180;
        var button = ParseMouseButton(UiTreeOptions.ReadString(parameters, "button"));
        await DebugInputInjector.DragAsync(fromX.Value, fromY.Value, toX.Value, toY.Value, button, steps, durationMs);

        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["ok"] = true,
            ["fromX"] = fromX.Value,
            ["fromY"] = fromY.Value,
            ["toX"] = toX.Value,
            ["toY"] = toY.Value,
        });
    }

    public async Task<ControlRpcResponse> SetTextAsync(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        if (parameters["text"] is not JsonValue tv || !tv.TryGetValue<string>(out var text))
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Missing 'text'.");

        var clear = UiTreeOptions.ReadBool(parameters, "clear") ?? true;
        var submit = UiTreeOptions.ReadBool(parameters, "submit") ?? false;
        var mode = (UiTreeOptions.ReadString(parameters, "mode") ?? "auto").ToLowerInvariant();

        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching input element found.");

        if (mode != "input")
        {
            switch (resolved.Element)
            {
                case TextBox textBox:
                    textBox.Focus(FocusState.Programmatic);
                    textBox.Text = clear ? text : (textBox.Text ?? "") + text;
                    textBox.SelectionStart = textBox.Text.Length;
                    if (submit) await SendEnterAsync(resolved.Window);
                    return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = "direct" });

                case PasswordBox passwordBox:
                    passwordBox.Focus(FocusState.Programmatic);
                    passwordBox.Password = clear ? text : (passwordBox.Password ?? "") + text;
                    if (submit) await SendEnterAsync(resolved.Window);
                    return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = "direct" });

                case AutoSuggestBox suggestBox:
                    suggestBox.Focus(FocusState.Programmatic);
                    suggestBox.Text = clear ? text : (suggestBox.Text ?? "") + text;
                    if (submit) await SendEnterAsync(resolved.Window);
                    return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = "direct" });
            }
        }

        var hwnd = DebugUiTreeInspector.TryGetHwnd(resolved.Window);
        if (hwnd != 0) WindowHelper.BringToForeground(hwnd);
        if (resolved.Element is Control control) control.Focus(FocusState.Programmatic);
        await Task.Delay(30);
        if (clear)
        {
            DebugInputInjector.SendKeyChord([UiKeySpec.VkControl], 'A');
            DebugInputInjector.SendKeyChord([], UiKeySpec.VkBack);
        }
        DebugInputInjector.SendUnicodeText(text);
        if (submit) DebugInputInjector.SendKeyChord([], UiKeySpec.VkReturn);

        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = "input" });
    }

    public ControlRpcResponse SetValue(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        var value = UiTreeOptions.ReadDouble(parameters, "value");
        if (!value.HasValue)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Missing numeric 'value'.");

        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching value control found.");

        switch (resolved.Element)
        {
            case Slider slider:
                slider.Value = Math.Clamp(value.Value, slider.Minimum, slider.Maximum);
                return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["value"] = slider.Value });

            case NumberBox numberBox:
                numberBox.Value = Math.Clamp(value.Value, numberBox.Minimum, numberBox.Maximum);
                return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["value"] = numberBox.Value });

            default:
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams,
                    $"Element '{resolved.Ref}' ({resolved.Snapshot.Type}) does not support setValue.");
        }
    }

    public ControlRpcResponse Toggle(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        var desired = UiTreeOptions.ReadBool(parameters, "value") ?? UiTreeOptions.ReadBool(parameters, "on");
        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching toggle control found.");

        switch (resolved.Element)
        {
            case ToggleSwitch toggle:
                toggle.IsOn = desired ?? !toggle.IsOn;
                return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["checked"] = toggle.IsOn });

            case ToggleButton button:
                button.IsChecked = desired ?? !(button.IsChecked ?? false);
                return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["checked"] = button.IsChecked ?? false });

            case ToggleMenuFlyoutItem menuItem:
                if (desired.HasValue && menuItem.IsChecked == desired.Value)
                {
                    return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["checked"] = menuItem.IsChecked });
                }
                if (!TryInvokeInProcess(menuItem, out _))
                {
                    menuItem.IsChecked = desired ?? !menuItem.IsChecked;
                }
                return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["checked"] = menuItem.IsChecked });

            default:
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams,
                    $"Element '{resolved.Ref}' ({resolved.Snapshot.Type}) is not toggleable.");
        }
    }

    public ControlRpcResponse Select(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching selectable control found.");

        switch (resolved.Element)
        {
            case Selector selectorControl:
            {
                var itemIndex = UiTreeOptions.ReadInt(parameters, "itemIndex");
                var itemText = UiTreeOptions.ReadString(parameters, "itemText") ?? UiTreeOptions.ReadString(parameters, "value");
                if (itemIndex.HasValue)
                {
                    if (itemIndex.Value < 0 || itemIndex.Value >= selectorControl.Items.Count)
                        return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, $"itemIndex {itemIndex.Value} out of range (0..{selectorControl.Items.Count - 1}).");
                    selectorControl.SelectedIndex = itemIndex.Value;
                    return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["selectedIndex"] = selectorControl.SelectedIndex });
                }
                if (itemText is not null)
                {
                    for (var i = 0; i < selectorControl.Items.Count; i++)
                    {
                        var text = selectorControl.Items[i]?.ToString() ?? "";
                        if (text.Equals(itemText, StringComparison.OrdinalIgnoreCase)
                            || text.Contains(itemText, StringComparison.OrdinalIgnoreCase))
                        {
                            selectorControl.SelectedIndex = i;
                            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["selectedIndex"] = i });
                        }
                    }
                    return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, $"No option matching '{itemText}'.");
                }
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide 'itemIndex' or 'itemText'.");
            }

            case SelectorItem selectorItem:
                selectorItem.IsSelected = true;
                return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["selected"] = true });

            default:
                if (TryInvokeInProcess(resolved.Element, out var method))
                {
                    return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = method });
                }
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams,
                    $"Element '{resolved.Ref}' ({resolved.Snapshot.Type}) does not support selection.");
        }
    }

    public ControlRpcResponse Focus(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        var activateWindow = UiTreeOptions.ReadBool(parameters, "activateWindow") ?? true;
        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching element found.");

        if (activateWindow)
        {
            var hwnd = DebugUiTreeInspector.TryGetHwnd(resolved.Window);
            if (hwnd != 0) WindowHelper.BringToForeground(hwnd);
        }

        var focused = resolved.Element is Control control && control.Focus(FocusState.Programmatic);
        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["focused"] = focused });
    }

    public ControlRpcResponse Scroll(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        // 避免顶层待输入文本 "text" 污染扁平选择器条件（仅保留显式 selector.text）。
        var selector = UiSelector.Parse(parameters, ignoreTopLevelText: true);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/type) for ui.setText.");

        var resolved = inspector.Resolve(windows, selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching element found for scroll.");

        var intoView = UiTreeOptions.ReadBool(parameters, "intoView") ?? false;
        if (intoView && resolved.Element is UIElement uiElement)
        {
            uiElement.StartBringIntoView();
            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = "bringIntoView" });
        }

        var mode = (UiTreeOptions.ReadString(parameters, "mode") ?? "auto").ToLowerInvariant();
        if (mode == "wheel")
        {
            var delta = UiTreeOptions.ReadInt(parameters, "delta") ?? -120;
            var horizontal = UiTreeOptions.ReadBool(parameters, "horizontal") ?? false;
            if (!resolved.Snapshot.ScreenBounds.IsNonEmpty)
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InternalError, "Element has empty screen bounds.");
            DebugInputInjector.Wheel(resolved.Snapshot.ScreenBounds.CenterX, resolved.Snapshot.ScreenBounds.CenterY, delta, horizontal);
            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["ref"] = resolved.Ref, ["method"] = "wheel" });
        }

        var scroller = FindScrollViewer(resolved.Element);
        if (scroller is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No ScrollViewer found on element or ancestors.");

        var toTop = UiTreeOptions.ReadBool(parameters, "toTop") ?? false;
        var toBottom = UiTreeOptions.ReadBool(parameters, "toBottom") ?? false;
        var offsetX = UiTreeOptions.ReadDouble(parameters, "offsetX");
        var offsetY = UiTreeOptions.ReadDouble(parameters, "offsetY");
        var deltaX = UiTreeOptions.ReadDouble(parameters, "deltaX");
        var deltaY = UiTreeOptions.ReadDouble(parameters, "deltaY");

        double? targetX = offsetX ?? (deltaX.HasValue ? Math.Max(0, scroller.HorizontalOffset + deltaX.Value) : null);
        double? targetY = toTop ? 0.0
            : toBottom ? scroller.ScrollableHeight
            : offsetY ?? (deltaY.HasValue ? Math.Max(0, scroller.VerticalOffset + deltaY.Value) : null);

        var ok = scroller.ChangeView(targetX, targetY, null, disableAnimation: true);
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["ok"] = ok,
            ["ref"] = resolved.Ref,
            ["horizontalOffset"] = targetX ?? scroller.HorizontalOffset,
            ["verticalOffset"] = targetY ?? scroller.VerticalOffset,
        });
    }

    public async Task<ControlRpcResponse> KeyAsync(
        JsonNode? id,
        IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> windows,
        JsonObject parameters)
    {
        var windowKey = UiTreeOptions.ReadString(parameters, "window");
        if (windowKey is not null)
        {
            var target = windows.FirstOrDefault(w => w.Key.Equals(windowKey, StringComparison.OrdinalIgnoreCase));
            if (target is not null)
            {
                var hwnd = DebugUiTreeInspector.TryGetHwnd(target.Window);
                if (hwnd != 0) WindowHelper.BringToForeground(hwnd);
                await Task.Delay(30);
            }
        }

        var chord = UiTreeOptions.ReadString(parameters, "key") ?? UiTreeOptions.ReadString(parameters, "chord");
        var text = parameters["text"] is JsonValue tv && tv.TryGetValue<string>(out var rawText) ? rawText : null;

        if (chord is not null)
        {
            if (!UiKeySpec.TryParse(chord, out var spec, out var error) || spec is null)
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, error ?? "Invalid key chord.");
            DebugInputInjector.SendKeyChord(spec.Modifiers, spec.VirtualKey);
            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["key"] = chord });
        }

        if (text is not null)
        {
            DebugInputInjector.SendUnicodeText(text);
            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["length"] = text.Length });
        }

        return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide 'key' (e.g. 'Ctrl+F', 'Enter') or 'text'.");
    }

    private static bool TryInvokeInProcess(DependencyObject element, out string method)
    {
        if (DebugInteraction.Get(element)?.Invoke is { } customAction)
        {
            customAction();
            method = "debugBinding";
            return true;
        }

        if (element is ToggleSwitch toggle)
        {
            toggle.IsOn = !toggle.IsOn;
            method = "toggleSwitch";
            return true;
        }

        if (element is UIElement ui)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(ui);
            if (TryGetPattern<IInvokeProvider>(peer, PatternInterface.Invoke) is { } invokeProvider)
            {
                invokeProvider.Invoke();
                method = "uiaInvoke";
                return true;
            }
            if (TryGetPattern<IToggleProvider>(peer, PatternInterface.Toggle) is { } toggleProvider)
            {
                toggleProvider.Toggle();
                method = "uiaToggle";
                return true;
            }
            if (TryGetPattern<ISelectionItemProvider>(peer, PatternInterface.SelectionItem) is { } selectionProvider)
            {
                selectionProvider.Select();
                method = "uiaSelect";
                return true;
            }
        }

        method = "";
        return false;
    }

    /// <summary>Native AOT / CsWinRT 安全模式查询：优先用 .As&lt;T&gt;() 走 COM QueryInterface，避免未引用的 *AutomationPeer 被裁剪后 `is` 恒为 false。</summary>
    private static T? TryGetPattern<T>(AutomationPeer? peer, PatternInterface patternInterface) where T : class
    {
        if (peer is null) return null;
        var raw = peer.GetPattern(patternInterface);
        if (raw is null) return null;
        if (raw is T direct) return direct;
        if (raw is IWinRTObject)
        {
            try { return raw.As<T>(); }
            catch { return null; }
        }
        return null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject element)
    {
        if (element is ScrollViewer direct) return direct;
        // 先向下找一层直接子 ScrollViewer（如 ListView 内部），再向上找祖先。
        var childCount = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < childCount; i++)
        {
            if (VisualTreeHelper.GetChild(element, i) is ScrollViewer childScroller) return childScroller;
        }
        var current = VisualTreeHelper.GetParent(element);
        while (current is not null)
        {
            if (current is ScrollViewer parentScroller) return parentScroller;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static async Task SendEnterAsync(Window window)
    {
        var hwnd = DebugUiTreeInspector.TryGetHwnd(window);
        if (hwnd != 0) WindowHelper.BringToForeground(hwnd);
        await Task.Delay(25);
        DebugInputInjector.SendKeyChord([], UiKeySpec.VkReturn);
    }

    private static DebugMouseButton ParseMouseButton(string? raw) => (raw ?? "left").ToLowerInvariant() switch
    {
        "right" or "secondary" => DebugMouseButton.Right,
        "middle" => DebugMouseButton.Middle,
        _ => DebugMouseButton.Left,
    };
}
#endif
