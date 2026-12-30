#if PASTEPLUS_DEBUG_TOOLS
using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using PastePlus.Core.DebugTools;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Localization;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;
using PastePlus.Native.Capture;
using PastePlus.Native.Clipboard;
using PastePlus.Native.Windowing;
using PastePlus.Sync;

namespace PastePlus.App.DebugTools;

/// <summary>
/// 调试控制通道 JSON-RPC 2.0 路由器（对应 macOS ControlPlaneRouter，并重点强化控件树检查与通用 UI 交互）。
/// 所有 WinUI 读取与交互统一派发到 UI 线程执行。
/// </summary>
internal sealed class DebugControlRouter
{
    private readonly App _app;
    private readonly DispatcherQueue _dispatcher;
    private readonly DebugToolsSession _session;
    private readonly DebugUiTreeInspector _inspector = new();
    private readonly DebugUiInteractor _interactor;

    public DebugControlRouter(App app, DispatcherQueue dispatcher, DebugToolsSession session)
    {
        _app = app;
        _dispatcher = dispatcher;
        _session = session;
        _interactor = new DebugUiInteractor(_inspector);
    }

    public async Task<ControlRpcResponse> HandleAsync(ControlRpcRequest request, CancellationToken cancel = default)
    {
        var p = request.Params;
        switch (request.Method)
        {
            // ---- 控件树检查与通用交互 ----
            case "ui.windows":
                return await OnUiThreadAsync(() => HandleUiWindows(request.Id), cancel).ConfigureAwait(false);

            case "ui.tree":
                return await OnUiThreadAsync(() => HandleUiTree(request.Id, p), cancel).ConfigureAwait(false);

            case "ui.query":
                return await OnUiThreadAsync(() => HandleUiQuery(request.Id, p), cancel).ConfigureAwait(false);

            case "ui.inspect":
                return await OnUiThreadAsync(() => HandleUiInspect(request.Id, p), cancel).ConfigureAwait(false);

            case "ui.wait":
                return await HandleUiWaitAsync(request.Id, p, cancel).ConfigureAwait(false);

            case "ui.click":
                return await OnUiThreadAsync(() => _interactor.ClickAsync(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.hover":
                return await OnUiThreadAsync(() => _interactor.Hover(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.drag":
                return await OnUiThreadAsync(() => _interactor.DragAsync(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.setText":
                return await OnUiThreadAsync(() => _interactor.SetTextAsync(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.setValue":
                return await OnUiThreadAsync(() => _interactor.SetValue(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.toggle":
                return await OnUiThreadAsync(() => _interactor.Toggle(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.select":
                return await OnUiThreadAsync(() => _interactor.Select(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.focus":
                return await OnUiThreadAsync(() => _interactor.Focus(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.scroll":
                return await OnUiThreadAsync(() => _interactor.Scroll(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            case "ui.key":
                return await OnUiThreadAsync(() => _interactor.KeyAsync(request.Id, _app.DebugCollectWindows(), p), cancel).ConfigureAwait(false);

            // ---- 状态、面板、设置、自截图与数据 ----
            case "state.dump":
                return await OnUiThreadAsync(() => HandleStateDump(request.Id), cancel).ConfigureAwait(false);

            case "panel.show":
                return await OnUiThreadAsync(() => _app.DebugShowPanel(request.Id, p), cancel).ConfigureAwait(false);

            case "panel.hide":
                return await OnUiThreadAsync(() => _app.DebugHidePanel(request.Id, p), cancel).ConfigureAwait(false);

            case "settings.patch":
                return await OnUiThreadAsync(() => HandleSettingsPatch(request.Id, p), cancel).ConfigureAwait(false);

            case "capture.self":
                return await HandleCaptureSelfAsync(request.Id, p, cancel).ConfigureAwait(false);

            case "clipboard.search":
                return await OnUiThreadAsync(() => HandleClipboardSearch(request.Id, p), cancel).ConfigureAwait(false);

            case "todo.list":
                return await OnUiThreadAsync(() => HandleTodoList(request.Id), cancel).ConfigureAwait(false);

            case "todo.create":
                return await OnUiThreadAsync(() => HandleTodoCreate(request.Id, p), cancel).ConfigureAwait(false);

            case "pin.clear":
                return await OnUiThreadAsync(() => _app.DebugClearPins(request.Id), cancel).ConfigureAwait(false);

            case "seed.reset":
                return await OnUiThreadAsync(() => _app.DebugResetSeed(request.Id, p), cancel).ConfigureAwait(false);

            case "debug.syncDevices":
                return await OnUiThreadAsync(() => HandleDebugSyncDevices(request.Id, p), cancel).ConfigureAwait(false);

            case "debug.previewControls":
                return await OnUiThreadAsync(() => HandleDebugPreviewControls(request.Id, p), cancel).ConfigureAwait(false);

            case "diag.tail":
                return HandleDiagTail(request.Id, p);

            case "app.quit":
                _ = _dispatcher.TryEnqueue(async () =>
                {
                    await Task.Delay(120);
                    _app.DebugQuit();
                });
                return ControlRpcResponse.Success(request.Id, new JsonObject { ["ok"] = true });

            default:
                return ControlRpcResponse.Failure(request.Id, ControlRpcErrorCodes.MethodNotFound, $"Unknown method '{request.Method}'.");
        }
    }

    private ControlRpcResponse HandleUiWindows(JsonNode? id)
    {
        var inspected = _inspector.InspectWindows(_app.DebugCollectWindows());
        var list = new JsonArray();
        foreach (var (entry, hwnd, scale, popupCount, bounds) in inspected)
        {
            list.Add((JsonNode)new JsonObject
            {
                ["key"] = entry.Key,
                ["hwnd"] = hwnd.ToInt64(),
                ["title"] = entry.Window.Title ?? "",
                ["visible"] = entry.IsVisible,
                ["scale"] = Math.Round(scale, 3),
                ["popupCount"] = popupCount,
                ["bounds"] = bounds.ToJson(),
            });
        }
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["count"] = list.Count,
            ["windows"] = list,
        });
    }

    private ControlRpcResponse HandleUiTree(JsonNode? id, JsonObject parameters)
    {
        var options = UiTreeOptions.Parse(parameters);
        var (roots, totalNodes, truncated) = _inspector.CaptureTree(_app.DebugCollectWindows(), options, refreshRefCache: true);
        var tree = new JsonArray();
        foreach (var root in roots)
        {
            tree.Add((JsonNode)root.ToJson(includeChildren: true, compact: options.Compact));
        }
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["windowCount"] = roots.Count,
            ["nodeCount"] = totalNodes,
            ["truncated"] = truncated,
            ["roots"] = tree,
        });
    }

    private ControlRpcResponse HandleUiQuery(JsonNode? id, JsonObject parameters)
    {
        var selector = UiSelector.Parse(parameters);
        var limit = Math.Clamp(UiTreeOptions.ReadInt(parameters, "limit") ?? 50, 1, 500);
        var matches = _inspector.Query(_app.DebugCollectWindows(), selector, limit);
        var items = new JsonArray();
        foreach (var node in matches)
        {
            items.Add((JsonNode)node.ToJson(includeChildren: false, compact: false));
        }
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["count"] = items.Count,
            ["items"] = items,
        });
    }

    private ControlRpcResponse HandleUiInspect(JsonNode? id, JsonObject parameters)
    {
        var selector = UiSelector.Parse(parameters);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector (ref/automationId/name/text/type).");

        var resolved = _inspector.Resolve(_app.DebugCollectWindows(), selector);
        if (resolved is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching UI element found.");

        return ControlRpcResponse.Success(id, resolved.Snapshot.ToJson(includeChildren: false, compact: false));
    }

    private async Task<ControlRpcResponse> HandleUiWaitAsync(JsonNode? id, JsonObject parameters, CancellationToken cancel)
    {
        var selector = UiSelector.Parse(parameters);
        if (!selector.HasAnyFilter)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Provide a selector for ui.wait.");

        var waitGone = UiTreeOptions.ReadBool(parameters, "gone") ?? false;
        var timeoutMs = Math.Clamp(UiTreeOptions.ReadInt(parameters, "timeoutMs") ?? UiTreeOptions.ReadInt(parameters, "timeout") ?? 5000, 100, 60000);
        var intervalMs = Math.Clamp(UiTreeOptions.ReadInt(parameters, "intervalMs") ?? 100, 30, 1000);

        var expectedText = UiTreeOptions.ReadString(parameters, "expectedText");
        var expectedValue = UiTreeOptions.ReadString(parameters, "expectedValue");
        var expectedChecked = UiTreeOptions.ReadBool(parameters, "expectedChecked");

        var sw = Stopwatch.StartNew();
        while (!cancel.IsCancellationRequested)
        {
            var probe = await OnUiThreadAsync(() =>
            {
                var matches = _inspector.Query(_app.DebugCollectWindows(), selector, limit: 1, cacheMatches: false);
                return matches.Count > 0 ? matches[0] : null;
            }, cancel).ConfigureAwait(false);

            if (waitGone)
            {
                if (probe is null)
                {
                    return ControlRpcResponse.Success(id, new JsonObject
                    {
                        ["ok"] = true,
                        ["gone"] = true,
                        ["elapsedMs"] = (long)sw.ElapsedMilliseconds,
                    });
                }
            }
            else if (probe is not null)
            {
                var textOk = expectedText is null
                    || string.Equals(probe.Text, expectedText, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(probe.Name, expectedText, StringComparison.OrdinalIgnoreCase);
                var valueOk = expectedValue is null || string.Equals(probe.Value, expectedValue, StringComparison.OrdinalIgnoreCase);
                var checkedOk = !expectedChecked.HasValue || probe.Checked == expectedChecked.Value;

                if (textOk && valueOk && checkedOk)
                {
                    return ControlRpcResponse.Success(id, new JsonObject
                    {
                        ["ok"] = true,
                        ["elapsedMs"] = (long)sw.ElapsedMilliseconds,
                        ["node"] = probe.ToJson(includeChildren: false, compact: false),
                    });
                }
            }

            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                return ControlRpcResponse.Failure(
                    id,
                    ControlRpcErrorCodes.Timeout,
                    waitGone
                        ? $"Timed out after {timeoutMs}ms waiting for element to disappear."
                        : $"Timed out after {timeoutMs}ms waiting for matching element.");
            }

            await Task.Delay(intervalMs, cancel).ConfigureAwait(false);
        }
        cancel.ThrowIfCancellationRequested();
        return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.Timeout, "Wait canceled.");
    }

    private ControlRpcResponse HandleStateDump(JsonNode? id)
    {
        var settings = _app.DebugSettingsService.Current;
        var usage = _app.DebugHistory.Usage();
        var inspectedWindows = _inspector.InspectWindows(_app.DebugCollectWindows());
        var windows = new JsonArray();
        foreach (var (entry, hwnd, scale, popupCount, bounds) in inspectedWindows)
        {
            windows.Add((JsonNode)new JsonObject
            {
                ["key"] = entry.Key,
                ["hwnd"] = hwnd.ToInt64(),
                ["visible"] = entry.IsVisible,
                ["scale"] = Math.Round(scale, 3),
                ["popupCount"] = popupCount,
                ["bounds"] = bounds.ToJson(),
            });
        }

        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["platform"] = "windows",
            ["version"] = AppInfo.Version,
            ["versionLabel"] = AppInfo.VersionLabel,
            ["dataDir"] = AppPaths.Default.Root,
            ["isolated"] = _session.IsIsolatedDataDirectory,
            ["instanceId"] = _session.Options.InstanceId,
            ["themeStyle"] = settings.ThemeStyle.RawValue(),
            ["themeColorSelection"] = settings.ThemeColorSelection.RawValue,
            ["surfaceOpacity"] = Math.Round(settings.CurrentSurfaceOpacity, 3),
            ["language"] = settings.Language.ToString(),
            ["historyPanelStyle"] = settings.HistoryPanelStyle.ToString(),
            ["openTodoInHistoryPanel"] = settings.OpenTodoInHistoryPanel,
            ["autoHidePanels"] = settings.AutoHidePanels,
            ["pinDoubleClickAction"] = settings.PinDoubleClickAction.RawValue(),
            ["counts"] = new JsonObject
            {
                ["records"] = usage.RecordCount,
                ["groups"] = _app.DebugHistory.Groups().Count,
                ["todos"] = _app.DebugStore.Todos().Count,
                ["qrCodes"] = _app.DebugStore.QrCodes().Count,
                ["pins"] = _app.DebugPinCount,
            },
            ["windows"] = windows,
        });
    }

    private ControlRpcResponse HandleSettingsPatch(JsonNode? id, JsonObject parameters)
    {
        _app.DebugSettingsService.Update(settings =>
        {
            var next = settings;
            if (UiTreeOptions.ReadString(parameters, "themeStyle") is { } styleRaw
                && ThemeStyles.TryParseStyle(styleRaw, out var style))
            {
                next = next with { ThemeStyle = style };
            }
            if ((UiTreeOptions.ReadString(parameters, "themeColor") ?? UiTreeOptions.ReadString(parameters, "themePalette")) is { } colorRaw
                && ThemeColorSelection.TryParse(colorRaw, out var selection))
            {
                next = next.WithThemeColorSelection(selection);
            }
            if (UiTreeOptions.ReadString(parameters, "language") is { } langRaw
                && TryParseLanguage(langRaw, out var lang))
            {
                next = next with { Language = lang };
            }
            if (UiTreeOptions.ReadString(parameters, "historyPanelStyle") is { } panelStyleRaw
                && Enum.TryParse<HistoryPanelStyle>(panelStyleRaw, ignoreCase: true, out var panelStyle))
            {
                next = next with { HistoryPanelStyle = panelStyle };
            }
            if (UiTreeOptions.ReadString(parameters, "historyPanelPlacement") is { } placementRaw
                && Enum.TryParse<HistoryPanelPlacement>(placementRaw, ignoreCase: true, out var placement))
            {
                next = next with { HistoryPanelPlacement = placement };
            }
            if (UiTreeOptions.ReadBool(parameters, "openTodoInHistoryPanel") is { } openTodo)
            {
                next = next with { OpenTodoInHistoryPanel = openTodo };
            }
            if (UiTreeOptions.ReadBool(parameters, "autoHideEnabled") is { } autoHide)
            {
                next = next with { AutoHidePanels = autoHide };
            }
            if (UiTreeOptions.ReadString(parameters, "pinDoubleClickAction") is { } pinDoubleClickRaw
                && PinDoubleClickPolicy.TryParse(pinDoubleClickRaw, out var pinDoubleClickAction))
            {
                next = next with { PinDoubleClickAction = pinDoubleClickAction };
            }
            if (parameters.ContainsKey("surfaceOpacity"))
            {
                if (parameters["surfaceOpacity"] is null)
                {
                    next = next.ResetSurfaceOpacity(next.ThemeStyle);
                }
                else if (UiTreeOptions.ReadDouble(parameters, "surfaceOpacity") is { } opacity)
                {
                    next = next.WithSurfaceOpacity(next.ThemeStyle, opacity);
                }
            }
            return next.NormalizeHistoryTabs();
        });

        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true });
    }

    private async Task<ControlRpcResponse> HandleCaptureSelfAsync(JsonNode? id, JsonObject parameters, CancellationToken cancel)
    {
        var outPath = UiTreeOptions.ReadString(parameters, "out") ?? UiTreeOptions.ReadString(parameters, "outputPath");
        if (string.IsNullOrEmpty(outPath))
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Missing 'out' path.");

        var isRealCapture = await OnUiThreadAsync(() => _app.DebugIsRealCaptureSessionActive, cancel).ConfigureAwait(false);
        if (isRealCapture)
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.Forbidden, "A real screenshot or recording session is active.");
        }

        var windowKey = UiTreeOptions.ReadString(parameters, "window");
        var target = await OnUiThreadAsync(() =>
        {
            var inspected = _inspector.InspectWindows(_app.DebugCollectWindows());
            var match = windowKey is not null
                ? inspected.FirstOrDefault(item => item.Entry.Key.Equals(windowKey, StringComparison.OrdinalIgnoreCase))
                : inspected.FirstOrDefault(item => item.Entry.IsVisible && item.Hwnd != 0);
            return match;
        }, cancel).ConfigureAwait(false);

        if (target.Entry is null || target.Hwnd == 0)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.NotFound, "No matching visible PastePlus window to capture.");

        var bounds = new CaptureRegion(target.Bounds.X, target.Bounds.Y, Math.Max(1, target.Bounds.Width), Math.Max(1, target.Bounds.Height));
        var frame = await WindowCapture.CaptureAsync(target.Hwnd, bounds).ConfigureAwait(false);
        if (frame is null)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InternalError, $"Failed to capture PastePlus window '{target.Entry.Key}'.");

        var pixels = frame.Pixels;
        CaptureExportLayout.SetOpaqueAlphaInPlace(pixels);
        var png = await ImageCodec.EncodePixelsAsync(pixels, frame.Bounds.Width, frame.Bounds.Height, premultipliedAlpha: false, ImageExportFormat.Png).ConfigureAwait(false);
        var fullOut = Path.GetFullPath(outPath);
        if (Path.GetDirectoryName(fullOut) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(fullOut, png).ConfigureAwait(false);

        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["path"] = fullOut,
            ["window"] = target.Entry.Key,
            ["hwnd"] = target.Hwnd.ToInt64(),
            ["width"] = frame.Bounds.Width,
            ["height"] = frame.Bounds.Height,
            ["scale"] = Math.Round(target.Scale, 3),
        });
    }

    private ControlRpcResponse HandleClipboardSearch(JsonNode? id, JsonObject parameters)
    {
        var query = UiTreeOptions.ReadString(parameters, "query") ?? "";
        var limit = Math.Clamp(UiTreeOptions.ReadInt(parameters, "limit") ?? 10, 1, 50);
        var favoritesOnly = UiTreeOptions.ReadBool(parameters, "favoritesOnly") ?? false;

        var items = new JsonArray();
        var offset = 0;
        var pagesFetched = 0;
        const int maxPages = 10;
        while (items.Count < limit && pagesFetched < maxPages)
        {
            var page = _app.DebugHistory.Query(new HistoryQuery(
                Text: query,
                FavoritesOnly: favoritesOnly,
                Offset: offset,
                Limit: limit));
            pagesFetched++;
            foreach (var record in page.Records)
            {
                var raw = record.Text ?? record.UrlString ?? record.Preview;
                if (DebugSecretRedactor.SearchResultPreview(raw, query, record.SourceName) is not { } preview)
                {
                    continue;
                }
                items.Add((JsonNode)new JsonObject
                {
                    ["id"] = record.Id.ToString(),
                    ["kind"] = record.Kind.ToStorage(),
                    ["preview"] = preview.Text,
                    ["redacted"] = preview.DidRedact,
                    ["sourceApp"] = record.SourceName ?? "",
                    ["isFavorite"] = record.IsFavorite,
                });
                if (items.Count >= limit) break;
            }
            if (!page.HasMore || page.Records.Count == 0) break;
            offset += page.Records.Count;
        }

        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["count"] = items.Count,
            ["items"] = items,
        });
    }

    private ControlRpcResponse HandleTodoList(JsonNode? id)
    {
        var todos = _app.DebugStore.Todos();
        var items = new JsonArray();
        foreach (var todo in todos)
        {
            items.Add((JsonNode)new JsonObject
            {
                ["id"] = todo.Id.ToString(),
                ["title"] = DebugSecretRedactor.Redact(todo.Title).Text,
                ["detail"] = DebugSecretRedactor.Redact(todo.Detail).Text,
                ["category"] = todo.Category,
                ["isCompleted"] = todo.Completed,
                ["priority"] = todo.Priority,
            });
        }
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["count"] = items.Count,
            ["items"] = items,
        });
    }

    private ControlRpcResponse HandleTodoCreate(JsonNode? id, JsonObject parameters)
    {
        var title = UiTreeOptions.ReadString(parameters, "title");
        if (string.IsNullOrEmpty(title))
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Missing 'title'.");

        var detail = UiTreeOptions.ReadString(parameters, "detail") ?? "";
        var category = UiTreeOptions.ReadString(parameters, "category") ?? TodoRecord.DefaultCategory;
        var priority = (UiTreeOptions.ReadString(parameters, "priority") ?? "normal").ToLowerInvariant();
        if (priority is not ("low" or "normal" or "high")) priority = "normal";

        var todo = new TodoRecord
        {
            Title = title,
            Detail = detail,
            Category = category,
            Priority = priority,
        };
        _app.DebugStore.SaveTodo(todo);
        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["id"] = todo.Id.ToString(),
            ["title"] = todo.Title,
            ["category"] = todo.Category,
        });
    }

    private ControlRpcResponse HandleDebugSyncDevices(JsonNode? id, JsonObject parameters)
    {
        var devices = new List<SyncDeviceStatus>();
        if (parameters["devices"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not JsonObject obj) continue;
                var devId = UiTreeOptions.ReadString(obj, "id") ?? Guid.NewGuid().ToString("N");
                var name = UiTreeOptions.ReadString(obj, "name") ?? "Device";
                var platform = (UiTreeOptions.ReadString(obj, "platform") ?? "mac").Equals("windows", StringComparison.OrdinalIgnoreCase)
                    ? SyncPlatform.Windows : SyncPlatform.Mac;
                var color = UiTreeOptions.ReadInt(obj, "color") ?? 0;
                var connected = UiTreeOptions.ReadBool(obj, "connected") ?? true;
                var receives = UiTreeOptions.ReadBool(obj, "receives") ?? true;
                devices.Add(new SyncDeviceStatus(
                    Id: devId,
                    Name: name,
                    Color: color,
                    Platform: platform,
                    Connection: connected ? SyncConnection.Lan : SyncConnection.Offline,
                    LastSeen: DateTimeOffset.UtcNow,
                    Direct: connected ? (receives ? SyncDirectSupport.Ready : SyncDirectSupport.Off) : SyncDirectSupport.Unknown));
            }
        }
        _app.DebugSync.DebugSetDevices(devices);
        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["count"] = devices.Count });
    }

    private ControlRpcResponse HandleDebugPreviewControls(JsonNode? id, JsonObject parameters)
    {
        var show = UiTreeOptions.ReadBool(parameters, "show") ?? true;
        if (_app.DebugPreview.DebugWindow is { } win && win.IsPresented)
        {
            if (show) win.ShowControls(autoHideAfter: null);
            return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["open"] = true });
        }
        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["open"] = false });
    }

    private static ControlRpcResponse HandleDiagTail(JsonNode? id, JsonObject parameters)
    {
        var maxLines = Math.Clamp(UiTreeOptions.ReadInt(parameters, "lines") ?? 80, 1, 500);
        var lines = new JsonArray();
        if (Log.Directory is { Length: > 0 } dir && Directory.Exists(dir))
        {
            var latest = new DirectoryInfo(dir)
                .EnumerateFiles("pasteplus-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (latest is not null)
            {
                try
                {
                    using var stream = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    var all = reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in all.TakeLast(maxLines)) lines.Add((JsonNode?)JsonValue.Create(line));
                }
                catch { }
            }
        }
        return ControlRpcResponse.Success(id, new JsonObject { ["lines"] = lines });
    }

    private static bool TryParseLanguage(string raw, out AppLanguage language)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "system": language = AppLanguage.System; return true;
            case "zh" or "zh-hans" or "zh_hans" or "zh-cn" or "simplifiedchinese": language = AppLanguage.ZhHans; return true;
            case "zh-hant" or "zh_hant" or "zh-tw" or "zh-hk" or "traditionalchinese": language = AppLanguage.ZhHant; return true;
            case "en" or "en-us" or "english": language = AppLanguage.En; return true;
            default:
                return Enum.TryParse(raw, ignoreCase: true, out language);
        }
    }

    private async Task<T> OnUiThreadAsync<T>(Func<T> action, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (_dispatcher.HasThreadAccess) return action();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancel.Register(() => tcs.TrySetCanceled(cancel));
        if (!_dispatcher.TryEnqueue(() =>
        {
            if (cancel.IsCancellationRequested) { tcs.TrySetCanceled(cancel); return; }
            try { tcs.TrySetResult(action()); }
            catch (Exception error) { tcs.TrySetException(error); }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("UI dispatcher is no longer accepting work."));
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task<T> OnUiThreadAsync<T>(Func<Task<T>> action, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (_dispatcher.HasThreadAccess) return await action().ConfigureAwait(false);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancel.Register(() => tcs.TrySetCanceled(cancel));
        if (!_dispatcher.TryEnqueue(async () =>
        {
            if (cancel.IsCancellationRequested) { tcs.TrySetCanceled(cancel); return; }
            try { tcs.TrySetResult(await action()); }
            catch (Exception error) { tcs.TrySetException(error); }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("UI dispatcher is no longer accepting work."));
        }
        return await tcs.Task.ConfigureAwait(false);
    }
}
#endif
