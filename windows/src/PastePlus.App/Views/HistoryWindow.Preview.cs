using Microsoft.UI.Windowing;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Native.Windowing;
using Windows.Graphics;
using Windows.System;

namespace PastePlus.App.Views;

/// <summary>
/// 历史面板（卡片栏 / 晾衣架）的沉浸式预览与键盘发设备集成（对齐 macOS HistoryPanelViewModel+Preview / DeviceMenu）。
/// </summary>
public sealed partial class HistoryWindow : IRecordPreviewHost
{
    private readonly RecordPreviewController? _preview;
    /// <summary>打完搜索词以后已经用方向键挑过卡片了；光标仍在搜索框内，但空格归卡片。</summary>
    private bool _isBrowsingResults;
    private volatile bool _isPreviewOpen;
    private volatile bool _hasPreviewSelection;

    bool IRecordPreviewHost.IsPreviewHostVisible => IsPanelVisible;

    Palette IRecordPreviewHost.PreviewPalette => _palette;

    RecordPreviewStageContext? IRecordPreviewHost.PreviewStage
    {
        get
        {
            if (!IsPanelVisible || _frame.Width <= 0 || _frame.Height <= 0) return null;
            var center = new PointInt32(_frame.X + _frame.Width / 2, _frame.Y + _frame.Height / 2);
            var area = DisplayArea.GetFromPoint(center, DisplayAreaFallback.Nearest).WorkArea;
            var scale = Math.Max(0.5, _scale);
            var screen = new PreviewRect(0, 0, area.Width / scale, area.Height / scale);
            var panel = new PreviewRect(
                (_frame.X - area.X) / scale,
                (_frame.Y - area.Y) / scale,
                _frame.Width / scale,
                _frame.Height / scale);
            var stage = new RecordPreviewStage(panel, _settings.Current.HistoryPanelPlacement, screen);
            return new RecordPreviewStageContext(stage, scale, new PointInt32(area.X, area.Y));
        }
    }

    void IRecordPreviewHost.CloseHostPanel() => HideNow();

    private bool IsPreviewBlocked =>
        _folderGrid?.IsOpen == true || _groupEditor is not null || _deleteDialog is not null;

    private IReadOnlyList<ClipboardRecord> DeviceBarRecords =>
        _isMultiSelecting ? MultiSelectedInOrder : Selected is { } record ? [record] : [];

    private RecordPreviewItem? PreviewItemFor(IPanelCard card)
    {
        var now = DateTimeOffset.Now;
        return card switch
        {
            HistoryCard hc => RecordPreviewItem.FromRecord(hc.Record, _history.ImageFilePath(hc.Record), now),
            TodoCard tc => RecordPreviewItem.FromTodo(tc.Todo, now),
            QrCard qc => RecordPreviewItem.FromQr(qc.Qr, qc.ImageFilePath, now),
            GroupCard gc => new RecordPreviewItem.Group(gc.Summary),
            IncomingCard ic => new RecordPreviewItem.Incoming(ic.Transfer),
            _ => null,
        };
    }

    internal void OpenPreview(IPanelCard card)
    {
        if (_preview is null || IsPreviewBlocked) return;
        var index = _items.IndexOf(card);
        if (index >= 0 && index != _selected) Select(index);
        if (PreviewItemFor(card) is not { } item) return;
        _preview.Open(new RecordPreviewRequest(item, _search.Text), RecordPreviewPlace.Panel);
        RefreshPreviewFlags();
    }

    internal void TogglePreview(IPanelCard? card = null)
    {
        if (_preview is null) return;
        var target = card ?? SelectedItem;
        if (_preview.IsOpenFrom(RecordPreviewPlace.Panel) && (card is null || card.Id == SelectedItem?.Id))
        {
            _preview.Close();
            RefreshPreviewFlags();
            return;
        }
        if (target is not null) OpenPreview(target);
    }

    private void SyncPreview()
    {
        if (_preview is null) return;
        if (!_preview.IsOpenFrom(RecordPreviewPlace.Panel))
        {
            RefreshPreviewFlags();
            return;
        }
        if (IsPreviewBlocked || SelectedItem is not { } selected || PreviewItemFor(selected) is not { } item)
        {
            _preview.Close();
            RefreshPreviewFlags();
            return;
        }
        _preview.Update(new RecordPreviewRequest(item, _search.Text), RecordPreviewPlace.Panel);
        RefreshPreviewFlags();
    }

    private void RefreshPreviewFlags()
    {
        _isPreviewOpen = _preview?.IsOpenFrom(RecordPreviewPlace.Panel) == true;
        _hasPreviewSelection = _isPreviewOpen && _preview?.HasSelectedText == true;
    }

    private void SyncDeviceBar()
    {
        _deviceBar?.SelectionChanged(this, () => DeviceBarRecords);
    }

    /// <summary>↑ 或 Ctrl+↑ 打开设备栏；设备栏开着时方向键/回车/数字键直接发给设备。</summary>
    private bool HandleDeviceBarKey(VirtualKey key, uint modifiers, bool isRepeat, bool isEditingOtherText)
    {
        if (_deviceBar is null) return false;
        var isBusy = isEditingOtherText || _groupEditor is not null || _deleteDialog is not null || _folderGrid?.IsOpen == true;
        if (isBusy && !_deviceBar.IsChoosing(this)) return false;
        return _deviceBar.HandleKey(
            (uint)key,
            modifiers,
            isRepeat,
            this,
            takesPlainUp: true,
            () => DeviceBarRecords,
            () => { if (_isMultiSelecting) ExitMultiSelect(); });
    }

    /// <summary>预览快捷键：空格先处理多选和收藏夹，其余开/关预览；Ctrl+Y / Esc / 缩放 / 翻页 / 复制选区。</summary>
    private bool HandlePreviewKey(VirtualKey key, uint modifiers, bool isRepeat, bool isEditingText, bool isSearchFocused)
    {
        var isOpen = _preview?.IsOpenFrom(RecordPreviewPlace.Panel) == true;
        var context = new RecordPreviewKeyContext(
            IsOpen: isOpen,
            IsEditingText: isEditingText,
            IsSearchFocused: isSearchFocused,
            HasSelectedText: isOpen && _preview?.HasSelectedText == true);

        if (key == VirtualKey.Space)
        {
            if (!RecordPreviewKeys.TakesSpace(modifiers, context, isTypingQuery: _search.Text.Length > 0 && !_isBrowsingResults))
                return false;
            if (SelectedItem is not { } item) return false;
            if (_isMultiSelecting && item is HistoryCard hc)
            {
                if (!isRepeat)
                {
                    ToggleChecked(hc.Record);
                    SyncMultiSelectUI();
                }
                return true;
            }
            if (item is GroupCard)
            {
                if (!isRepeat) ToggleSelectedFolder();
                return true;
            }
            if (_preview is null) return false;
            if (!isRepeat) TogglePreview();
            return true;
        }

        if (_preview is null) return false;
        if (RecordPreviewKeys.Action((uint)key, modifiers, context) is not { } action) return false;
        if (action.Kind == RecordPreviewActionKind.Close && (IsDragging || DragStarter.TakesEscape)) return false;

        if (action.Kind == RecordPreviewActionKind.Toggle)
        {
            if (!isRepeat) TogglePreview();
        }
        else
        {
            _preview.Perform(action);
            RefreshPreviewFlags();
        }
        return true;
    }
}
