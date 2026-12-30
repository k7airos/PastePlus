using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Native.Windowing;
using Windows.Graphics;
using Windows.System;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 跟随光标与托盘紧凑面板的沉浸式预览、悬停小眼睛按钮与键盘发设备（对齐 macOS MenuBarDropdownView）。
/// </summary>
internal sealed partial class TrayWindow : IRecordPreviewHost
{
    private readonly RecordPreviewController? _preview;
    private readonly List<RecordPreviewItem?> _itemPreviews = [];
    private readonly List<Action?> _folderToggles = [];
    /// <summary>打完搜索词以后用方向键挑过，空格归当前条目，不再输入。</summary>
    private bool _isBrowsingResults;
    private volatile bool _isPreviewOpen;
    private volatile bool _hasPreviewSelection;

    bool IRecordPreviewHost.IsPreviewHostVisible => AppWindow.IsVisible;

    Palette IRecordPreviewHost.PreviewPalette => _palette;

    RecordPreviewStageContext? IRecordPreviewHost.PreviewStage
    {
        get
        {
            if (!AppWindow.IsVisible) return null;
            var pos = AppWindow.Position;
            var size = AppWindow.Size;
            if (size.Width <= 0 || size.Height <= 0) return null;
            var center = new PointInt32(pos.X + size.Width / 2, pos.Y + size.Height / 2);
            var area = DisplayArea.GetFromPoint(center, DisplayAreaFallback.Nearest).WorkArea;
            var scale = Math.Max(0.5, WindowHelper.ScaleFor(Hwnd));
            var screen = new PreviewRect(0, 0, area.Width / scale, area.Height / scale);
            var panel = new PreviewRect((pos.X - area.X) / scale, (pos.Y - area.Y) / scale, size.Width / scale, size.Height / scale);
            var stage = new RecordPreviewStage(panel, edge: null, screen);
            return new RecordPreviewStageContext(stage, scale, new PointInt32(area.X, area.Y));
        }
    }

    void IRecordPreviewHost.CloseHostPanel() => Hide();

    private bool IsPreviewBlocked =>
        _folderGrid?.IsOpen == true || _groupEditor is not null || _deleteDialog is not null;

    private RecordPreviewItem? SelectedPreviewItem =>
        _selected >= 0 && _selected < _itemPreviews.Count ? _itemPreviews[_selected] : null;

    private void OpenPreviewAt(int index)
    {
        if (_preview is null || IsPreviewBlocked || index < 0 || index >= _itemPreviews.Count) return;
        _showSelection = true;
        _isBrowsingResults = true;
        _selected = index;
        UpdateSelection(scroll: false);
        if (_itemPreviews[index] is not { } item) return;
        _preview.Open(new RecordPreviewRequest(item, _appliedSearch), RecordPreviewPlace.Dropdown);
        RefreshPreviewFlags();
    }

    private void TogglePreviewAt(int index)
    {
        if (_preview is null) return;
        if (index < 0 || index >= _itemPreviews.Count || _itemPreviews[index] is not { } item) return;
        if (_preview.IsOpenFrom(RecordPreviewPlace.Dropdown) && _selected == index)
        {
            _preview.Close();
            RefreshPreviewFlags();
            return;
        }
        OpenPreviewAt(index);
    }

    private void SyncPreview()
    {
        if (_preview is null) return;
        if (!_preview.IsOpenFrom(RecordPreviewPlace.Dropdown))
        {
            RefreshPreviewFlags();
            return;
        }
        if (IsPreviewBlocked || SelectedPreviewItem is not { } item)
        {
            _preview.Close();
            RefreshPreviewFlags();
            return;
        }
        _preview.Update(new RecordPreviewRequest(item, _appliedSearch), RecordPreviewPlace.Dropdown);
        RefreshPreviewFlags();
    }

    private void RefreshPreviewFlags()
    {
        _isPreviewOpen = _preview?.IsOpenFrom(RecordPreviewPlace.Dropdown) == true;
        _hasPreviewSelection = _isPreviewOpen && _preview?.HasSelectedText == true;
    }

    private void SyncDeviceBar()
    {
        _deviceBar?.SelectionChanged(this, () => SelectedRecord is { } r ? [r] : []);
    }

    /// <summary>Ctrl+↑ 打开设备栏（上键在这里用来选上一条）。</summary>
    private bool HandleDeviceBarKey(VirtualKey key, uint modifiers, bool isRepeat, TextBox? editing)
    {
        if (_deviceBar is null) return false;
        var isEditingOther = editing is not null && !ReferenceEquals(editing, _search);
        if (!_deviceBar.IsChoosing(this) && (IsPreviewBlocked || isEditingOther)) return false;
        return _deviceBar.HandleKey(
            (uint)key,
            modifiers,
            isRepeat,
            this,
            takesPlainUp: false,
            () =>
            {
                if (!_showSelection && _items.Count > 0)
                {
                    _showSelection = true;
                    UpdateSelection(scroll: false);
                }
                return SelectedRecord is { } r ? [r] : [];
            });
    }

    private bool HandlePreviewKey(VirtualKey key, uint modifiers, bool isRepeat, TextBox? editing)
    {
        var isOpen = _preview?.IsOpenFrom(RecordPreviewPlace.Dropdown) == true;
        var isSearchFocused = ReferenceEquals(editing, _search);
        var context = new RecordPreviewKeyContext(
            IsOpen: isOpen,
            IsEditingText: editing is not null,
            IsSearchFocused: isSearchFocused,
            HasSelectedText: isOpen && _preview?.HasSelectedText == true);

        if (key == VirtualKey.Space)
        {
            if (!RecordPreviewKeys.TakesSpace(modifiers, context, isTypingQuery: _search.Text.Length > 0 && !_isBrowsingResults))
                return false;
            if (_items.Count == 0) return false;
            if (!isRepeat)
            {
                var idx = Math.Clamp(_selected, 0, _items.Count - 1);
                if (idx < _folderToggles.Count && _folderToggles[idx] is { } toggleFolder)
                {
                    toggleFolder();
                }
                else if (_preview is not null)
                {
                    if (isOpen)
                    {
                        _preview.Close();
                        RefreshPreviewFlags();
                    }
                    else
                    {
                        OpenPreviewAt(idx);
                    }
                }
            }
            return true;
        }

        if (_preview is null) return false;
        if (RecordPreviewKeys.Action((uint)key, modifiers, context) is not { } action) return false;
        if (action.Kind == RecordPreviewActionKind.Close && (_drag.IsActive || DragStarter.TakesEscape)) return false;

        if (action.Kind == RecordPreviewActionKind.Toggle)
        {
            if (!isRepeat && _items.Count > 0)
            {
                if (isOpen)
                {
                    _preview.Close();
                    RefreshPreviewFlags();
                }
                else
                {
                    OpenPreviewAt(Math.Clamp(_selected, 0, _items.Count - 1));
                }
            }
        }
        else
        {
            _preview.Perform(action);
            RefreshPreviewFlags();
        }
        return true;
    }

    /// <summary>小面板行和格子没有底栏，悬停时在右边（或图片/收藏格右下角）浮出一枚带实色底的小眼睛。</summary>
    private void AttachCompactPreviewEye(SurfaceButton owner, Func<int> indexProvider, bool bottomRight)
    {
        if (_preview is null || owner.BodyHost.Children.Count == 0) return;
        var content = owner.BodyHost.Children[0];
        owner.BodyHost.Children.Clear();
        owner.BodyHost.Children.Add(WithCompactPreviewEye(owner, content, indexProvider, bottomRight));
    }

    private UIElement WithCompactPreviewEye(SurfaceButton owner, UIElement content, Func<int> indexProvider, bool bottomRight)
    {
        if (_preview is null) return content;
        var eye = InteractiveSurfaceButton(
            _palette,
            Glyph(Icons.Eye, 12, _palette.TextPrimary),
            () => TogglePreviewAt(indexProvider()),
            tone: SurfaceButtonTone.Neutral,
            width: 24,
            height: 24,
            cornerRadius: _palette.TileCorner,
            pressScale: Palette.IconPressScale,
            automationName: L("预览", "Preview"),
            tooltip: L("预览（空格）", "Preview (Space)"),
            customPainter: (p, hover, pressed, _) =>
            {
                var bg = pressed ? Palette.BlendTint(p.BgElevated, p.Accent, Palette.PressedFillOpacity)
                    : hover ? p.BgHover
                    : Palette.OpaqueComposite(p.BgElevated, p.BgBase);
                var border = hover ? Palette.Alpha(p.Accent, 0.48) : p.BorderSubtle;
                return (bg, border, 1.0);
            });
        eye.HorizontalAlignment = HorizontalAlignment.Right;
        eye.VerticalAlignment = bottomRight ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        eye.Margin = new Thickness(4);
        eye.Visibility = Visibility.Collapsed;
        eye.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => e.Handled = true), handledEventsToo: false);
        owner.PointerEntered += (_, _) => { if (!_drag.IsActive) eye.Visibility = Visibility.Visible; };
        owner.PointerExited += (_, _) => eye.Visibility = Visibility.Collapsed;
        return new Grid { Children = { content, eye } };
    }
}
