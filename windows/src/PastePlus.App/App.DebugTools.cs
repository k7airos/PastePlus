#if PASTEPLUS_DEBUG_TOOLS
using System.Text.Json.Nodes;
using PastePlus.App.DebugTools;
using PastePlus.App.Views;
using PastePlus.Core.DebugTools;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;
using Windows.Graphics;

namespace PastePlus.App;

/// <summary>
/// 调试版 App 扩展（完全隔离在 PASTEPLUS_DEBUG_TOOLS 宏下）：
/// 向 DebugControlRouter 暴露所有活动窗口、面板拉起/隐藏、数据重置与退出入口。
/// </summary>
public sealed partial class App
{
    private DebugToolsSession? _debugSession;
    private DebugControlRouter? _debugRouter;

    internal SettingsService DebugSettingsService => _settings;
    internal HistoryService DebugHistory => _history;
    internal HistoryStore DebugStore => _store;
    internal SyncController DebugSync => _sync;
    internal RecordPreviewController DebugPreview => _recordPreview;
    internal int DebugPinCount => _pinBoard?.OpenPins.Count ?? 0;

    internal bool DebugIsRealCaptureSessionActive =>
        _captureWindows.Count > 0 || Volatile.Read(ref _activeRecordingCount) > 0;

    internal bool DebugDisableHotKeys => _debugSession?.Options.DisableHotKeys ?? false;
    internal bool DebugDisableClipboardMonitor => _debugSession?.Options.DisableClipboardMonitor ?? false;
    internal bool DebugDisableUpdates => _debugSession?.Options.DisableUpdates ?? false;

    internal void AttachDebugSession(DebugToolsSession session) => _debugSession = session;

    private void StartDebugControlPlane()
    {
        if (_debugSession is null) return;

        if (_debugSession.Options.DemoSeedProfile is { Length: > 0 } seedProfile
            && _debugSession.IsIsolatedDataDirectory
            && (_debugSession.Options.ResetSeed || _history.Usage().RecordCount == 0))
        {
            try
            {
                DebugDemoSeedBuilder.Seed(seedProfile, _store, _history);
            }
            catch (Exception error)
            {
                Log.Error("调试演示数据初始化失败", error);
            }
        }

        _debugRouter = new DebugControlRouter(this, _dispatcher, _debugSession);
        _debugSession.StartControlPlaneIfEnabled(_debugRouter);
    }

    private void StopDebugControlPlane()
    {
        _debugSession?.Dispose();
        _debugSession = null;
        _debugRouter = null;
    }

    internal IReadOnlyList<DebugUiTreeInspector.LiveWindowEntry> DebugCollectWindows()
    {
        var list = new List<DebugUiTreeInspector.LiveWindowEntry>();
        if (_historyWindow is not null)
        {
            list.Add(new("history", _historyWindow, _historyWindow.IsPanelVisible));
            if (_historyWindow.DebugFolderGridWindow is { } folderGrid)
            {
                list.Add(new("folderGrid", folderGrid, folderGrid.AppWindow.IsVisible));
            }
        }
        if (_trayWindow is not null)
        {
            list.Add(new("tray", _trayWindow, _trayWindow.IsPanelVisible));
            if (_trayWindow.DebugFolderGridWindow is { } trayFolderGrid)
            {
                list.Add(new("trayFolderGrid", trayFolderGrid, trayFolderGrid.AppWindow.IsVisible));
            }
        }
        if (_settingsWindow is not null)
        {
            list.Add(new("settings", _settingsWindow, _settingsWindow.AppWindow.IsVisible));
        }
        if (_collageWindow is not null)
        {
            list.Add(new("collage", _collageWindow, _collageWindow.AppWindow.IsVisible));
        }
        if (_utilitiesWindow is not null)
        {
            list.Add(new("utilities-0", _utilitiesWindow, _utilitiesWindow.IsPanelVisible));
        }
        if (_syncHud is not null)
        {
            list.Add(new("syncHUD", _syncHud, _syncHud.AppWindow.IsVisible));
        }
        if (_deviceBar?.DebugWindow is { } deviceBarWindow)
        {
            list.Add(new("deviceBar", deviceBarWindow, deviceBarWindow.AppWindow.IsVisible));
        }
        if (_recordPreview?.DebugWindow is { } previewWindow)
        {
            list.Add(new("recordPreview", previewWindow, previewWindow.AppWindow.IsVisible));
        }
        if (_pinBoard is not null)
        {
            var pins = _pinBoard.OpenPins;
            for (var i = 0; i < pins.Count; i++)
            {
                list.Add(new($"pin-{i}", pins[i], pins[i].AppWindow.IsVisible));
            }
        }
        for (var i = 0; i < _mediaWindows.Count; i++)
        {
            var win = _mediaWindows[i];
            list.Add(new($"media-{i}", win, win.AppWindow.IsVisible));
        }
        return list;
    }

    internal ControlRpcResponse DebugShowPanel(JsonNode? id, JsonObject parameters)
    {
        var panel = (UiTreeOptions.ReadString(parameters, "panel") ?? "").ToLowerInvariant();
        if (panel.Length == 0)
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, "Missing 'panel'.");

        var x = UiTreeOptions.ReadInt(parameters, "x");
        var y = UiTreeOptions.ReadInt(parameters, "y");
        var width = UiTreeOptions.ReadInt(parameters, "width");
        var height = UiTreeOptions.ReadInt(parameters, "height");

        switch (panel)
        {
            case "history":
            {
                HistoryTab? tab = ParseHistoryTab(UiTreeOptions.ReadString(parameters, "tab") ?? UiTreeOptions.ReadString(parameters, "filter"));
                _historyWindow.Show(tab);
                ApplyWindowGeometry(_historyWindow, x, y, width, height);
                break;
            }
            case "tray" or "dropdown":
            {
                HistoryTab? tab = ParseHistoryTab(UiTreeOptions.ReadString(parameters, "tab") ?? UiTreeOptions.ReadString(parameters, "filter"));
                _trayWindow.ShowAtCursor(_lastExternalTarget, tab);
                ApplyWindowGeometry(_trayWindow, x, y, width, height);
                break;
            }
            case "settings":
            {
                OpenSettings();
                if (_settingsWindow is { } settingsWin)
                {
                    if (UiTreeOptions.ReadString(parameters, "section") is { } section)
                    {
                        settingsWin.ShowSection(section);
                    }
                    ApplyWindowGeometry(settingsWin, x, y, width, height);
                }
                break;
            }
            case "collage":
            {
                OpenCollage();
                if (_collageWindow is { } collage)
                {
                    ApplyWindowGeometry(collage, x, y, width, height);
                }
                break;
            }
            case "todo" or "todos":
            {
                var win = OpenUtilities(qr: false);
                ApplyWindowGeometry(win, x, y, width, height);
                break;
            }
            case "qr" or "qrcode" or "qrcodes":
            {
                var win = OpenUtilities(qr: true);
                ApplyWindowGeometry(win, x, y, width, height);
                break;
            }
            default:
                return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.InvalidParams, $"Unknown panel '{panel}'.");
        }

        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true, ["panel"] = panel });
    }

    internal ControlRpcResponse DebugHidePanel(JsonNode? id, JsonObject parameters)
    {
        var panel = (UiTreeOptions.ReadString(parameters, "panel") ?? "all").ToLowerInvariant();
        var hideAll = panel is "all" or "";

        if (hideAll || panel == "history") _historyWindow.Hide();
        if (hideAll || panel is "tray" or "dropdown") _trayWindow.Hide();
        if (hideAll || panel == "settings") _settingsWindow?.Close();
        if (hideAll || panel == "collage") _collageWindow?.Close();
        if (hideAll || panel is "todo" or "todos" or "qr" or "utilities")
        {
            _utilitiesWindow?.HidePanel();
        }

        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true });
    }

    internal ControlRpcResponse DebugClearPins(JsonNode? id)
    {
        foreach (var pin in (_pinBoard?.OpenPins.ToArray() ?? [])) pin.Close();
        return ControlRpcResponse.Success(id, new JsonObject { ["ok"] = true });
    }

    internal ControlRpcResponse DebugResetSeed(JsonNode? id, JsonObject parameters)
    {
        if (_debugSession is null || !_debugSession.IsIsolatedDataDirectory)
        {
            return ControlRpcResponse.Failure(id, ControlRpcErrorCodes.Forbidden, "seed.reset requires an isolated debug data directory.");
        }

        var profile = UiTreeOptions.ReadString(parameters, "profile") ?? _debugSession.Options.DemoSeedProfile ?? "showcase";
        // 清空全部历史记录（含收藏项）、收藏夹表并复位收集状态，再清空待办/二维码并重种演示数据。
        _history.DeleteRecords(new HistoryDeletion(HistoryFilter.All, favoritesOnly: false, includingFavorites: true));
        foreach (var todo in _store.Todos().ToArray()) _store.DeleteUtility(todo.Id, qr: false);
        foreach (var qr in _store.QrCodes().ToArray()) _store.DeleteUtility(qr.Id, qr: true);
        DebugDemoSeedBuilder.Seed(profile, _store, _history);

        return ControlRpcResponse.Success(id, new JsonObject
        {
            ["ok"] = true,
            ["profile"] = profile,
            ["records"] = _history.Usage().RecordCount,
            ["todos"] = _store.Todos().Count,
        });
    }

    internal void DebugQuit()
    {
        Shutdown();
        Exit();
    }

    private static void ApplyWindowGeometry(Microsoft.UI.Xaml.Window window, int? x, int? y, int? width, int? height)
    {
        try
        {
            if (x.HasValue && y.HasValue && width.HasValue && height.HasValue)
            {
                window.AppWindow.MoveAndResize(new RectInt32(x.Value, y.Value, width.Value, height.Value));
            }
            else if (x.HasValue && y.HasValue)
            {
                window.AppWindow.Move(new PointInt32(x.Value, y.Value));
            }
            else if (width.HasValue && height.HasValue)
            {
                window.AppWindow.Resize(new SizeInt32(width.Value, height.Value));
            }
        }
        catch { }
    }

    private static HistoryTab? ParseHistoryTab(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim().ToLowerInvariant() switch
        {
            "all" => HistoryTab.All,
            "favorites" or "favorite" => HistoryTab.Favorites,
            "text" => HistoryTab.Text,
            "link" or "links" => HistoryTab.Link,
            "image" or "images" => HistoryTab.Image,
            "todo" or "todos" => HistoryTab.Todos,
            "qr" or "qrcode" or "qrcodes" => HistoryTab.QrCodes,
            _ => null,
        };
    }
}
#endif
