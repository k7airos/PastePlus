using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Native.Windowing;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 截图原图交互式 OCR 选字浮层（对齐 macOS Live Text 体验）：
/// 在冻结截图选区正上方挂载透明选字层，支持悬停高亮、I-Beam 光标、跨词/跨行划选、双击选块、
/// Ctrl+A 全选、Ctrl+C 复制，以及紧凑快捷胶囊（复制所选/复制全部/翻译所选/查看全文/退出选字）。
/// </summary>
internal sealed partial class ScreenshotWindow
{
    private const double OcrDragThresholdDip = 3.0;
    private const double OcrHitToleranceDipX = 4.0;
    private const double OcrHitToleranceDipY = 3.0;

    private int _ocrRequestEpoch;
    private CancellationTokenSource? _ocrCts;
    private bool _ocrRecognizing;
    private bool _ocrActive;
    private CaptureRegion _ocrRegion;
    private OcrTextSelection _ocrModel = OcrTextSelection.Empty;
    private OcrSelectionResult _ocrSelection = OcrSelectionResult.Empty;
    private string _ocrRawText = "";
    private IReadOnlyList<StructuredOcrBlock> _ocrBlocks = [];

    private CursorCanvas? _ocrLayer;
    private Canvas? _ocrBlocksLayer;
    private Canvas? _ocrHighlightsLayer;
    private Border[] _ocrBlockVisuals = [];
    private readonly List<Border> _ocrHighlightPool = [];
    private SolidColorBrush? _ocrIdleFillBrush;
    private SolidColorBrush? _ocrIdleStrokeBrush;
    private SolidColorBrush? _ocrHoverFillBrush;
    private SolidColorBrush? _ocrHoverStrokeBrush;
    private SolidColorBrush? _ocrSelectionFillBrush;
    private SolidColorBrush? _ocrSelectionStrokeBrush;

    private int _ocrHoveredBlock = -1;
    private bool _ocrDragging;
    private bool _ocrDraggedBeyondThreshold;
    private OcrNormalizedPoint _ocrDragAnchor;
    private Point _ocrDragStartDip;
    private OcrNormalizedPoint? _ocrLastAnchor;

    private Grid? _ocrWorkingBadge;
    private Grid? _ocrCapsule;
    private CaptureButton? _ocrCopySelectedButton;
    private CaptureButton? _ocrCopyAllButton;
    private CaptureButton? _ocrTranslateActionButton;
    private TextBlock? _ocrTranslateActionLabel;

    private string OcrButtonTooltip()
    {
        if (_ocrRecognizing)
            return L("正在识别文字…（再次点击或按 Esc 取消）", "Recognizing text... (Click again or press Esc to cancel)");
        if (_ocrActive)
            return L("退出原图选字（Esc）", "Exit Text Selection (Esc)");
        return OcrTooltip(_settings.Current.ScreenshotOcrHotKey);
    }

    private async Task StartInteractiveOcrAsync()
    {
        if (_closing || _saving || _modalDialogOpen || !_locked || _frame.Pixels.Length == 0 || !CommitText())
            return;

        if (_ocrRecognizing)
        {
            ExitOcrMode(showCancelledHint: true);
            return;
        }

        if (_ocrActive && _ocrRegion == _region)
        {
            ExitOcrMode();
            return;
        }

        CloseRecordSettings();
        HideAgentBubble();
        CloseAgentDock();
        if (_picking) ExitColorPicker();
        ExitOcrMode();

        var epoch = ++_ocrRequestEpoch;
        var cts = new CancellationTokenSource();
        _ocrCts = cts;
        var token = cts.Token;

        _ocrRecognizing = true;
        RefreshToolButtons();
        UpdateSelectionChrome();
        ShowOcrWorkingBadge();
        _hint.Text = L("正在识别文字…", "Recognizing text...");

        var frame = _frame;
        var region = _region;
        try
        {
            var png = await Task.Run(() => frame.PngAsync(region), token);
            token.ThrowIfCancellationRequested();
            if (_closing || epoch != _ocrRequestEpoch) return;

            var detailed = await OcrService.RecognizeDetailedAsync(png, token);
            token.ThrowIfCancellationRequested();
            if (_closing || epoch != _ocrRequestEpoch) return;

            Log.Info($"原图选字 OCR：裁剪 {region.Width}×{region.Height}，得到 {detailed.Text.Length} 字符 / {detailed.Blocks.Count} 词块");

            var effectiveBlocks = detailed.Blocks;
            var model = new OcrTextSelection(effectiveBlocks);
            if (model.IsEmpty && !string.IsNullOrWhiteSpace(detailed.Text))
            {
                // 极少数场景下引擎返回了文本但坐标退化：构造回退文本块，不丢文字。
                effectiveBlocks = [new StructuredOcrBlock(detailed.Text.Trim(), 0.02, 0.02, 0.96, 0.96)];
                model = new OcrTextSelection(effectiveBlocks);
            }

            if (model.IsEmpty)
            {
                FinishOcrRecognitionState(epoch);
                _hint.Text = L("未识别到文字", "No text recognized");
                return;
            }

            EnterOcrMode(epoch, region, detailed.Text, effectiveBlocks, model);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || _closing || epoch != _ocrRequestEpoch)
        {
            if (!_closing && epoch == _ocrRequestEpoch)
                FinishOcrRecognitionState(epoch);
        }
        catch (Exception error)
        {
            Log.Error("原图选字 OCR 失败", error);
            if (!_closing && epoch == _ocrRequestEpoch)
            {
                FinishOcrRecognitionState(epoch);
                _hint.Text = L("识别失败：", "Recognition failed: ") + error.Message;
            }
        }
    }

    private void FinishOcrRecognitionState(int epoch)
    {
        if (epoch != _ocrRequestEpoch) return;
        _ocrRecognizing = false;
        DisposeOcrCts();
        HideOcrWorkingBadge();
        RefreshToolButtons();
        UpdateSelectionChrome();
    }

    private void EnterOcrMode(
        int epoch,
        CaptureRegion region,
        string rawText,
        IReadOnlyList<StructuredOcrBlock> blocks,
        OcrTextSelection model)
    {
        if (_closing || epoch != _ocrRequestEpoch) return;

        _ocrRecognizing = false;
        DisposeOcrCts();
        HideOcrWorkingBadge();

        _ocrActive = true;
        _ocrRegion = region;
        _ocrRawText = rawText;
        _ocrBlocks = blocks;
        _ocrModel = model;
        _ocrSelection = OcrSelectionResult.Empty;
        _ocrHoveredBlock = -1;
        _ocrDragging = false;
        _ocrDraggedBeyondThreshold = false;
        _ocrLastAnchor = null;

        _hoverResizeEdges = 0;
        UpdateHandleHoverVisuals();

        MountOcrOverlay();
        MountOcrCapsule();
        RefreshToolButtons();
        UpdateSelectionChrome();
        PlaceOcrChrome();
        _overlay.Focus(FocusState.Programmatic);
        _hint.Text = L(
            "拖动划选文字 · 双击选块 · Ctrl+C 复制 · Esc 退出",
            "Drag to select · Double-click block · Ctrl+C copy · Esc exit");
    }

    private void ExitOcrMode(bool showCancelledHint = false)
    {
        var wasRecognizing = _ocrRecognizing;
        var wasActive = _ocrActive;
        _ocrRequestEpoch++;
        _ocrRecognizing = false;
        _ocrActive = false;
        _ocrDragging = false;
        _ocrDraggedBeyondThreshold = false;
        _ocrHoveredBlock = -1;
        _ocrLastAnchor = null;
        _ocrSelection = OcrSelectionResult.Empty;
        _ocrModel = OcrTextSelection.Empty;
        _ocrRawText = "";
        _ocrBlocks = [];

        DisposeOcrCts();
        HideOcrWorkingBadge();
        UnmountOcrOverlay();
        UnmountOcrCapsule();
        SetToolbarDimmed(false);

        if (!_closing && (wasRecognizing || wasActive))
        {
            RefreshToolButtons();
            UpdateSelectionChrome();
            _overlay.Focus(FocusState.Programmatic);
            if (showCancelledHint && wasRecognizing)
                _hint.Text = L("已取消文字识别", "Text recognition canceled");
        }
    }

    private void DisposeOcr()
    {
        _ocrRequestEpoch++;
        _ocrRecognizing = false;
        _ocrActive = false;
        _ocrDragging = false;
        _ocrHoveredBlock = -1;
        _ocrSelection = OcrSelectionResult.Empty;
        _ocrModel = OcrTextSelection.Empty;
        _ocrRawText = "";
        _ocrBlocks = [];
        DisposeOcrCts();
        HideOcrWorkingBadge();
        UnmountOcrOverlay();
        UnmountOcrCapsule();
    }

    private void DisposeOcrCts()
    {
        var cts = _ocrCts;
        _ocrCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    // ───────────── 选字交互层挂载与渲染 ─────────────

    private void EnsureOcrBrushes()
    {
        _ocrIdleFillBrush ??= Palette.Brush(Palette.Alpha(_palette.Accent, 0.06));
        _ocrIdleStrokeBrush ??= Palette.Brush(Palette.Alpha(_palette.Accent, 0.22));
        _ocrHoverFillBrush ??= Palette.Brush(Palette.Alpha(_palette.Accent, 0.14));
        _ocrHoverStrokeBrush ??= Palette.Brush(Palette.Alpha(_palette.Accent, 0.58));
        _ocrSelectionFillBrush ??= Palette.Brush(Palette.Alpha(_palette.Accent, 0.34));
        _ocrSelectionStrokeBrush ??= Palette.Brush(Palette.Alpha(_palette.Accent, 0.68));
    }

    private void MountOcrOverlay()
    {
        UnmountOcrOverlay();
        EnsureOcrBrushes();

        var layer = new CursorCanvas
        {
            Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)),
            UseLayoutRounding = false,
        };
        AutomationProperties.SetName(layer, L("原图文字选区", "OCR Text Selection Layer"));

        var blocksLayer = new Canvas { IsHitTestVisible = false, UseLayoutRounding = false };
        var highlightsLayer = new Canvas { IsHitTestVisible = false, UseLayoutRounding = false };
        layer.Children.Add(blocksLayer);
        layer.Children.Add(highlightsLayer);

        layer.PointerPressed += OnOcrPointerPressed;
        layer.PointerMoved += OnOcrPointerMoved;
        layer.PointerReleased += OnOcrPointerReleased;
        layer.PointerExited += OnOcrPointerExited;
        layer.PointerCaptureLost += OnOcrPointerCaptureLost;
        layer.DoubleTapped += OnOcrDoubleTapped;

        _ocrLayer = layer;
        _ocrBlocksLayer = blocksLayer;
        _ocrHighlightsLayer = highlightsLayer;
        _ocrHighlightPool.Clear();

        // 挂载在选区边框之上、工具栏与提示气泡之下，避免遮挡内嵌底部的工具栏。
        var insertIndex = _overlay.Children.IndexOf(_toolbar);
        if (insertIndex < 0 && _instructions is not null)
            insertIndex = _overlay.Children.IndexOf(_instructions);
        if (insertIndex >= 0) _overlay.Children.Insert(insertIndex, layer);
        else _overlay.Children.Add(layer);

        BuildOcrBlockVisuals();
        SyncOcrOverlayBounds();
    }

    private void UnmountOcrOverlay()
    {
        if (_ocrLayer is null) return;
        _ocrLayer.PointerPressed -= OnOcrPointerPressed;
        _ocrLayer.PointerMoved -= OnOcrPointerMoved;
        _ocrLayer.PointerReleased -= OnOcrPointerReleased;
        _ocrLayer.PointerExited -= OnOcrPointerExited;
        _ocrLayer.PointerCaptureLost -= OnOcrPointerCaptureLost;
        _ocrLayer.DoubleTapped -= OnOcrDoubleTapped;
        _overlay.Children.Remove(_ocrLayer);
        _ocrBlocksLayer?.Children.Clear();
        _ocrHighlightsLayer?.Children.Clear();
        _ocrLayer.Children.Clear();
        _ocrLayer = null;
        _ocrBlocksLayer = null;
        _ocrHighlightsLayer = null;
        _ocrBlockVisuals = [];
        _ocrHighlightPool.Clear();
    }

    private void BuildOcrBlockVisuals()
    {
        if (_ocrBlocksLayer is null) return;
        _ocrBlocksLayer.Children.Clear();
        var blocks = _ocrModel.Blocks;
        var visuals = new Border[blocks.Count];
        for (var i = 0; i < blocks.Count; i++)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(2),
                Background = _ocrIdleFillBrush,
                BorderBrush = _ocrIdleStrokeBrush,
                BorderThickness = new Thickness(0.75),
                IsHitTestVisible = false,
                UseLayoutRounding = false,
            };
            _ocrBlocksLayer.Children.Add(border);
            visuals[i] = border;
        }
        _ocrBlockVisuals = visuals;
    }

    private void SyncOcrOverlayBounds()
    {
        if (_ocrLayer is null || !_ocrActive || !_region.IsValid) return;
        var scale = Scale;
        if (!double.IsFinite(scale) || scale <= 0) return;

        var left = _region.X / scale;
        var top = _region.Y / scale;
        var width = Math.Max(1.0, _region.Width / scale);
        var height = Math.Max(1.0, _region.Height / scale);

        Canvas.SetLeft(_ocrLayer, left);
        Canvas.SetTop(_ocrLayer, top);
        _ocrLayer.Width = width;
        _ocrLayer.Height = height;
        _ocrLayer.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };

        if (_ocrBlocksLayer is not null)
        {
            _ocrBlocksLayer.Width = width;
            _ocrBlocksLayer.Height = height;
            var blocks = _ocrModel.Blocks;
            var count = Math.Min(blocks.Count, _ocrBlockVisuals.Length);
            for (var i = 0; i < count; i++)
            {
                var b = blocks[i].Bounds;
                var visual = _ocrBlockVisuals[i];
                Canvas.SetLeft(visual, b.X * width);
                Canvas.SetTop(visual, b.Y * height);
                visual.Width = Math.Max(2.0, b.Width * width);
                visual.Height = Math.Max(2.0, b.Height * height);
            }
        }

        if (_ocrHighlightsLayer is not null)
        {
            _ocrHighlightsLayer.Width = width;
            _ocrHighlightsLayer.Height = height;
        }

        RenderOcrHighlights();
        PlaceOcrChrome();
    }

    private void RenderOcrHighlights()
    {
        if (_ocrHighlightsLayer is null || _ocrLayer is null) return;
        var width = _ocrLayer.Width;
        var height = _ocrLayer.Height;
        var highlights = _ocrSelection.Highlights;

        for (var i = 0; i < highlights.Count; i++)
        {
            Border rect;
            if (i < _ocrHighlightPool.Count)
            {
                rect = _ocrHighlightPool[i];
            }
            else
            {
                rect = new Border
                {
                    CornerRadius = new CornerRadius(2),
                    Background = _ocrSelectionFillBrush,
                    BorderBrush = _ocrSelectionStrokeBrush,
                    BorderThickness = new Thickness(0.5),
                    IsHitTestVisible = false,
                    UseLayoutRounding = false,
                };
                _ocrHighlightPool.Add(rect);
                _ocrHighlightsLayer.Children.Add(rect);
            }

            var h = highlights[i];
            Canvas.SetLeft(rect, h.X * width);
            Canvas.SetTop(rect, h.Y * height);
            rect.Width = Math.Max(2.0, h.Width * width);
            rect.Height = Math.Max(2.0, h.Height * height);
            rect.Visibility = Visibility.Visible;
        }

        for (var i = highlights.Count; i < _ocrHighlightPool.Count; i++)
            _ocrHighlightPool[i].Visibility = Visibility.Collapsed;
    }

    private void SetOcrHoveredBlock(int nextIndex)
    {
        if (_ocrHoveredBlock == nextIndex) return;
        var previous = _ocrHoveredBlock;
        _ocrHoveredBlock = nextIndex;
        if (previous >= 0 && previous < _ocrBlockVisuals.Length)
        {
            var prev = _ocrBlockVisuals[previous];
            prev.Background = _ocrIdleFillBrush;
            prev.BorderBrush = _ocrIdleStrokeBrush;
            prev.BorderThickness = new Thickness(0.75);
        }
        if (nextIndex >= 0 && nextIndex < _ocrBlockVisuals.Length)
        {
            var next = _ocrBlockVisuals[nextIndex];
            next.Background = _ocrHoverFillBrush;
            next.BorderBrush = _ocrHoverStrokeBrush;
            next.BorderThickness = new Thickness(1.0);
        }
    }

    private (OcrNormalizedPoint Point, double TolX, double TolY) ToOcrNormalized(Point layerPoint)
    {
        var width = Math.Max(1.0, _ocrLayer?.Width ?? (_region.Width / Scale));
        var height = Math.Max(1.0, _ocrLayer?.Height ?? (_region.Height / Scale));
        var nx = Math.Clamp(layerPoint.X / width, 0.0, 1.0);
        var ny = Math.Clamp(layerPoint.Y / height, 0.0, 1.0);
        return (new OcrNormalizedPoint(nx, ny), OcrHitToleranceDipX / width, OcrHitToleranceDipY / height);
    }

    private void OnOcrPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_closing || _saving || _modalDialogOpen || !_ocrActive || _ocrLayer is null) return;
        var current = args.GetCurrentPoint(_ocrLayer);
        args.Handled = true;

        if (current.Properties.IsRightButtonPressed)
        {
            ExitOcrMode();
            return;
        }
        if (!current.Properties.IsLeftButtonPressed) return;

        _agentFocusPending = false;
        Activate();
        _overlay.Focus(FocusState.Pointer);

        var pos = current.Position;
        var (norm, _, _) = ToOcrNormalized(pos);
        var shiftHeld = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (shiftHeld && _ocrLastAnchor is { } existingAnchor)
        {
            _ocrDragAnchor = existingAnchor;
            _ocrDraggedBeyondThreshold = true;
            _ocrSelection = _ocrModel.SelectRange(_ocrDragAnchor, norm);
            RenderOcrHighlights();
            RefreshOcrCapsule();
        }
        else
        {
            _ocrDragAnchor = norm;
            _ocrLastAnchor = norm;
            _ocrDraggedBeyondThreshold = false;
        }

        _ocrDragStartDip = pos;
        _ocrDragging = true;
        SetOcrHoveredBlock(-1);
        _ocrLayer.SetCursor(InputSystemCursorShape.IBeam);
        _ocrLayer.CapturePointer(args.Pointer);
    }

    private void OnOcrPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_closing || _saving || _modalDialogOpen || !_ocrActive || _ocrLayer is null) return;
        args.Handled = true;
        var pos = args.GetCurrentPoint(_ocrLayer).Position;
        var (norm, tolX, tolY) = ToOcrNormalized(pos);

        if (_ocrDragging)
        {
            if (!_ocrDraggedBeyondThreshold)
            {
                if (Math.Abs(pos.X - _ocrDragStartDip.X) < OcrDragThresholdDip
                    && Math.Abs(pos.Y - _ocrDragStartDip.Y) < OcrDragThresholdDip)
                {
                    return;
                }
                _ocrDraggedBeyondThreshold = true;
            }
            SetToolbarDimmed(true);
            _ocrSelection = _ocrModel.SelectRange(_ocrDragAnchor, norm);
            RenderOcrHighlights();
            RefreshOcrCapsule();
            _ocrLayer.SetCursor(InputSystemCursorShape.IBeam);
            return;
        }

        var hit = _ocrModel.HitTest(norm.X, norm.Y, tolX, tolY);
        if (hit is { } matched)
        {
            SetOcrHoveredBlock(matched.BlockIndex);
            _ocrLayer.SetCursor(InputSystemCursorShape.IBeam);
        }
        else
        {
            SetOcrHoveredBlock(-1);
            _ocrLayer.SetCursor(InputSystemCursorShape.Arrow);
        }
    }

    private void OnOcrPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_closing || !_ocrActive || _ocrLayer is null) return;
        args.Handled = true;
        if (!_ocrDragging) return;

        var pos = args.GetCurrentPoint(_ocrLayer).Position;
        var (norm, tolX, tolY) = ToOcrNormalized(pos);
        _ocrDragging = false;
        _ocrLayer.ReleasePointerCapture(args.Pointer);
        SetToolbarDimmed(false);

        if (_ocrDraggedBeyondThreshold)
        {
            _ocrSelection = _ocrModel.SelectRange(_ocrDragAnchor, norm);
        }
        else
        {
            _ocrSelection = OcrSelectionResult.Empty;
        }

        RenderOcrHighlights();
        RefreshOcrCapsule();

        var hit = _ocrModel.HitTest(norm.X, norm.Y, tolX, tolY);
        SetOcrHoveredBlock(hit?.BlockIndex ?? -1);
        _ocrLayer.SetCursor(hit is not null ? InputSystemCursorShape.IBeam : InputSystemCursorShape.Arrow);
    }

    private void OnOcrPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (_ocrDragging) return;
        SetOcrHoveredBlock(-1);
        _ocrLayer?.SetCursor(InputSystemCursorShape.Arrow);
    }

    private void OnOcrPointerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (!_ocrDragging) return;
        _ocrDragging = false;
        SetToolbarDimmed(false);
    }

    private void OnOcrDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (_closing || _saving || _modalDialogOpen || !_ocrActive || _ocrLayer is null) return;
        args.Handled = true;
        _ocrDragging = false;
        _ocrDraggedBeyondThreshold = false;
        SetToolbarDimmed(false);

        var pos = args.GetPosition(_ocrLayer);
        var (norm, tolX, tolY) = ToOcrNormalized(pos);
        _ocrSelection = _ocrModel.SelectBlockAt(norm.X, norm.Y, tolX, tolY);
        _ocrLastAnchor = norm;
        RenderOcrHighlights();
        RefreshOcrCapsule();
    }

    // ───────────── 加载徽章与快捷胶囊 ─────────────

    private void ShowOcrWorkingBadge()
    {
        HideOcrWorkingBadge();
        var ring = new ProgressRing
        {
            IsActive = true,
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Palette.Brush(_palette.Accent),
        };
        var label = _chrome.Text(L("正在识别文字…", "Recognizing text..."), 12, _chrome.LabelColor);
        var cancel = _chrome.TextButton(
            L("取消", "Cancel"),
            L("取消文字识别（Esc）", "Cancel text recognition (Esc)"),
            () => ExitOcrMode(showCancelledHint: true));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(ring);
        row.Children.Add(label);
        row.Children.Add(cancel.Element);

        var badge = _chrome.Panel(row, new Thickness(10, 5, 8, 5), radius: 14, fill: _chrome.SettingsFill);
        AutomationProperties.SetName(badge, L("正在识别文字", "Recognizing text"));
        BlockCanvasInput(badge);

        _ocrWorkingBadge = badge;
        if (_imageMode && _imageHostGrid is not null)
        {
            badge.HorizontalAlignment = HorizontalAlignment.Center;
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.Margin = new Thickness(12, 12, 12, 12);
            Grid.SetRow(badge, 1);
            _imageHostGrid.Children.Add(badge);
        }
        else
        {
            badge.SizeChanged += (_, _) => PlaceOcrWorkingBadge();
            _overlay.Children.Add(badge);
            PlaceOcrWorkingBadge();
        }
    }

    private void HideOcrWorkingBadge()
    {
        if (_ocrWorkingBadge is null) return;
        if (_imageMode && _imageHostGrid is not null)
            _imageHostGrid.Children.Remove(_ocrWorkingBadge);
        else
            _overlay.Children.Remove(_ocrWorkingBadge);
        _ocrWorkingBadge = null;
    }

    private void PlaceOcrWorkingBadge()
    {
        if (_ocrWorkingBadge is null || _imageMode || _overlay.ActualWidth == 0) return;
        var width = _ocrWorkingBadge.ActualWidth > 0 ? _ocrWorkingBadge.ActualWidth : 186;
        var height = _ocrWorkingBadge.ActualHeight > 0 ? _ocrWorkingBadge.ActualHeight : 38;
        var obstacles = new List<CaptureToolbarRect>(2);
        if (_toolbarBounds is { } tb) obstacles.Add(tb);
        if (_sizeLabel is { Visibility: Visibility.Visible, ActualWidth: > 0 } sl && !_sizeLabelHidden)
            obstacles.Add(new CaptureToolbarRect(Canvas.GetLeft(sl), Canvas.GetTop(sl), sl.ActualWidth, sl.ActualHeight));

        var selection = new CaptureToolbarRect(_region.X / Scale, _region.Y / Scale, _region.Width / Scale, _region.Height / Scale);
        var frame = CaptureAgentPlacement.WorkingBadge(selection, PreviewPadding, width, height, obstacles, _overlay.ActualWidth, _overlay.ActualHeight);
        Canvas.SetLeft(_ocrWorkingBadge, frame.Left);
        Canvas.SetTop(_ocrWorkingBadge, frame.Top);
    }

    private void MountOcrCapsule()
    {
        UnmountOcrCapsule();

        _ocrCopySelectedButton = _chrome.TextButton(
            L("复制所选", "Copy Selected"),
            L("复制当前划选的文字（Ctrl+C）", "Copy selected text (Ctrl+C)"),
            SafeAsync("复制选中文字失败", CopyOcrSelectionAsync),
            LineIcons.Copy);
        _ocrCopySelectedButton.Selected = true;

        _ocrCopyAllButton = _chrome.TextButton(
            L("复制全部", "Copy All"),
            L("复制全部识别文字", "Copy all recognized text"),
            SafeAsync("复制全部文字失败", CopyAllOcrTextAsync),
            LineIcons.Copy);

        var translateContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        translateContent.Children.Add(new LineIcon(LineIcons.Translate, 12, Palette.Brush(_chrome.LabelColor)));
        _ocrTranslateActionLabel = _chrome.Text(L("翻译全文", "Translate All"), 12, _chrome.LabelColor);
        translateContent.Children.Add(_ocrTranslateActionLabel);
        _ocrTranslateActionButton = new CaptureButton(
            _chrome,
            translateContent,
            L("翻译识别文字（Ctrl+T）", "Translate recognized text (Ctrl+T)"),
            SafeAsync("翻译文字失败", TranslateOcrSelectionAsync),
            square: false);

        var fullTextButton = _chrome.TextButton(
            L("查看全文", "Full Text"),
            L("打开全文编辑与 Markdown 表格 / TSV / 去行号代码视图", "Open full text editor with Markdown table, TSV, and clean code copy"),
            SafeAsync("查看全文失败", OpenOcrFullTextDialogAsync),
            LineIcons.Document);

        var exitButton = _chrome.TextButton(
            L("退出选字", "Exit"),
            L("退出原图选字模式（Esc）", "Exit text selection mode (Esc)"),
            () => ExitOcrMode(),
            LineIcons.Close);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_ocrCopySelectedButton.Element);
        row.Children.Add(_ocrCopyAllButton.Element);
        row.Children.Add(_ocrTranslateActionButton.Element);
        row.Children.Add(fullTextButton.Element);
        row.Children.Add(_chrome.Divider());
        row.Children.Add(exitButton.Element);

        var capsule = _chrome.Panel(row, new Thickness(8, 6, 8, 6), radius: 12, fill: _chrome.SettingsFill);
        AutomationProperties.SetName(capsule, L("文字识别快捷操作", "OCR Quick Actions"));
        BlockCanvasInput(capsule);

        _ocrCapsule = capsule;
        RefreshOcrCapsule();

        if (_imageMode && _imageHostGrid is not null)
        {
            capsule.HorizontalAlignment = HorizontalAlignment.Center;
            capsule.VerticalAlignment = VerticalAlignment.Bottom;
            capsule.Margin = new Thickness(12, 12, 12, 16);
            Grid.SetRow(capsule, 1);
            _imageHostGrid.Children.Add(capsule);
        }
        else
        {
            capsule.SizeChanged += (_, _) => PlaceOcrCapsule();
            _overlay.Children.Add(capsule);
            PlaceOcrCapsule();
        }
    }

    private void UnmountOcrCapsule()
    {
        if (_ocrCapsule is null) return;
        if (_imageMode && _imageHostGrid is not null)
            _imageHostGrid.Children.Remove(_ocrCapsule);
        else
            _overlay.Children.Remove(_ocrCapsule);
        _ocrCapsule = null;
        _ocrCopySelectedButton = null;
        _ocrCopyAllButton = null;
        _ocrTranslateActionButton = null;
        _ocrTranslateActionLabel = null;
    }

    private void RefreshOcrCapsule()
    {
        var hasSelection = !_ocrSelection.IsEmpty;
        if (_ocrCopySelectedButton is not null)
        {
            _ocrCopySelectedButton.Element.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            _ocrCopySelectedButton.Selected = hasSelection;
        }
        if (_ocrCopyAllButton is not null)
        {
            _ocrCopyAllButton.Selected = !hasSelection;
        }
        if (_ocrTranslateActionLabel is not null)
        {
            _ocrTranslateActionLabel.Text = hasSelection
                ? L("翻译所选", "Translate Selected")
                : L("翻译全文", "Translate All");
        }
        _ocrTranslateActionButton?.SetTooltip(hasSelection
            ? L("翻译当前划选文字", "Translate selected text")
            : L("翻译全部识别文字", "Translate all recognized text"));
        PlaceOcrCapsule();
    }

    private void PlaceOcrChrome()
    {
        PlaceOcrWorkingBadge();
        PlaceOcrCapsule();
    }

    private void PlaceOcrCapsule()
    {
        if (_ocrCapsule is null || _imageMode || _overlay.ActualWidth == 0) return;
        var width = _ocrCapsule.ActualWidth > 0 ? _ocrCapsule.ActualWidth : 380;
        var height = _ocrCapsule.ActualHeight > 0 ? _ocrCapsule.ActualHeight : 42;
        var selection = new CaptureToolbarRect(
            _region.X / Scale,
            _region.Y / Scale,
            _region.Width / Scale,
            _region.Height / Scale);
        var frame = OcrTextSelection.PlaceQuickCapsule(
            selection,
            PreviewPadding,
            _toolbarBounds,
            width,
            height,
            _overlay.ActualWidth,
            _overlay.ActualHeight);
        Canvas.SetLeft(_ocrCapsule, frame.Left);
        Canvas.SetTop(_ocrCapsule, frame.Top);
    }

    // ───────────── 快捷键与动作 ─────────────

    private bool HandleOcrKey(KeyRoutedEventArgs args, bool ctrl, bool alt, bool shift, bool windows)
    {
        if (!_ocrRecognizing && !_ocrActive) return false;

        var code = (uint)args.Key;
        var modifiers = (ctrl ? Core.Settings.HotKey.ModControl : 0)
            | (alt ? Core.Settings.HotKey.ModAlt : 0)
            | (shift ? Core.Settings.HotKey.ModShift : 0)
            | (windows ? Core.Settings.HotKey.ModWin : 0);
        var hotKeys = _settings.Current;

        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown)
                ExitOcrMode(showCancelledHint: _ocrRecognizing);
            return true;
        }

        if (hotKeys.ScreenshotOcrHotKey.Matches(code, modifiers))
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown)
                ExitOcrMode(showCancelledHint: _ocrRecognizing);
            return true;
        }

        if (!_ocrActive) return false;

        if (ctrl && !alt && !shift && !windows && args.Key == VirtualKey.A)
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown) SelectAllOcrText();
            return true;
        }

        if (ctrl && !alt && !shift && !windows && args.Key == VirtualKey.C)
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown) _ = CopyOcrSelectionAsync();
            return true;
        }

        if (hotKeys.ScreenshotTranslateHotKey.Matches(code, modifiers))
        {
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown) _ = TranslateOcrSelectionAsync();
            return true;
        }

        return false;
    }

    private void SelectAllOcrText()
    {
        if (!_ocrActive) return;
        _ocrSelection = _ocrModel.SelectAll();
        RenderOcrHighlights();
        RefreshOcrCapsule();
        if (!_ocrSelection.IsEmpty)
            _hint.Text = L("已全选识别文字（Ctrl+C 复制）", "All recognized text selected (Ctrl+C to copy)");
    }

    private string EffectiveOcrFullText() =>
        !string.IsNullOrWhiteSpace(_ocrModel.FullText) ? _ocrModel.FullText : _ocrRawText;

    private async Task CopyOcrSelectionAsync()
    {
        if (_closing || !_ocrActive) return;
        var hasSelection = !_ocrSelection.IsEmpty;
        var text = hasSelection ? _ocrSelection.Text : EffectiveOcrFullText();
        if (string.IsNullOrWhiteSpace(text))
        {
            _hint.Text = L("没有可复制的文字", "No text to copy");
            return;
        }
        try
        {
            await _copyText(text);
            if (!_closing)
            {
                _hint.Text = hasSelection
                    ? L("已复制选中文字", "Selected text copied")
                    : L("已复制全部文字", "All text copied");
            }
        }
        catch (Exception error)
        {
            Log.Error("复制识别文字失败", error);
            if (!_closing) _hint.Text = L("复制文字失败，请重试", "Failed to copy text. Please try again.");
        }
    }

    private async Task CopyAllOcrTextAsync()
    {
        if (_closing || !_ocrActive) return;
        var text = EffectiveOcrFullText();
        if (string.IsNullOrWhiteSpace(text))
        {
            _hint.Text = L("没有可复制的文字", "No text to copy");
            return;
        }
        try
        {
            await _copyText(text);
            if (!_closing) _hint.Text = L("已复制全部文字", "All text copied");
        }
        catch (Exception error)
        {
            Log.Error("复制全部识别文字失败", error);
            if (!_closing) _hint.Text = L("复制文字失败，请重试", "Failed to copy text. Please try again.");
        }
    }

    private Task TranslateOcrSelectionAsync()
    {
        if (!_ocrActive) return OpenTextResultAsync(autoTranslate: true);
        var hasSelection = !_ocrSelection.IsEmpty;
        var text = hasSelection ? _ocrSelection.Text : EffectiveOcrFullText();
        IReadOnlyList<StructuredOcrBlock> blocks = hasSelection ? [] : _ocrBlocks;
        var title = hasSelection
            ? L("翻译所选文字", "Translate Selected Text")
            : L("翻译识别文字", "Translate Recognized Text");
        return OpenPreparedTextResultAsync(text, blocks, autoTranslate: true, title);
    }

    private Task OpenOcrFullTextDialogAsync()
    {
        if (!_ocrActive) return OpenTextResultAsync(autoTranslate: false);
        var text = !string.IsNullOrWhiteSpace(_ocrRawText) ? _ocrRawText : _ocrModel.FullText;
        return OpenPreparedTextResultAsync(text, _ocrBlocks, autoTranslate: false, L("识别文字", "Recognized Text"));
    }

    private async Task OpenPreparedTextResultAsync(
        string text,
        IReadOnlyList<StructuredOcrBlock> blocks,
        bool autoTranslate,
        string title)
    {
        if (_closing || _saving || _modalDialogOpen || !_locked) return;
        if (_root.XamlRoot is not { } xamlRoot) return;
        _modalDialogOpen = true;
        try
        {
            var hwnd = Win32Interop.GetWindowFromWindowId(Host.AppWindow.Id);
            Activate();
            WindowHelper.BringToForeground(hwnd);
            await TextResultDialog.ShowPreparedAsync(
                xamlRoot,
                hwnd,
                Activate,
                text,
                blocks,
                _settings,
                _copyText,
                autoTranslate: autoTranslate,
                title: title);
        }
        catch (Exception error)
        {
            Log.Error(autoTranslate ? "打开翻译文字窗口失败" : "打开识别文字窗口失败", error);
            if (!_closing) _hint.Text = error.Message;
        }
        finally
        {
            _modalDialogOpen = false;
            if (!_closing) _overlay.Focus(FocusState.Programmatic);
        }
    }
}
