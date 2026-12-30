using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using Windows.Foundation;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 截图工具条与选区外观，对应 mac 版 ScreenshotOverlayView 的 toolbar / dimOverlay / selectionChrome：
/// 选区外压暗 50%，选区描强调色边、四角四边有拖拽圆点，上方显示尺寸；
/// 工具条居中在选区下方，第一行按 6 组排工具和操作，第二行只放当前工具或标注的属性；
/// 圆角、留白、阴影收在“外观与边框”弹窗里。
/// </summary>
internal sealed partial class ScreenshotWindow
{
    private const double ToolbarMinimumWidth = 760;
    private const double ScreenMargin = 12;

    private CaptureChrome _chrome = null!;
    private readonly Dictionary<CaptureTool, CaptureButton> _toolButtons = [];
    private CaptureButton _undoButton = null!;
    private CaptureButton _redoButton = null!;
    private CaptureButton _pickButton = null!;
    private CaptureButton? _cursorButton;
    private CaptureButton _ocrButton = null!;
    private CaptureButton _translateButton = null!;
    private CaptureButton _recordButton = null!;
    private CaptureButton _appearanceButton = null!;
    private Flyout? _appearance;
    private StackPanel _options = null!;
    private Grid _toolbarHost = null!;
    private Canvas? _xrayHost;
    private RectangleGeometry? _xrayClip;
    private Image? _xrayImage;
    private Microsoft.UI.Xaml.Shapes.Path _mask = null!;
    private Microsoft.UI.Xaml.Shapes.Path _paddingRing = null!;
    private readonly MutableRingGeometry _maskGeometry = new();
    private readonly MutableRingGeometry _paddingGeometry = new();
    private Rectangle _paddingOutline = null!;
    private readonly List<Ellipse> _handles = [];
    private readonly Point[] _handleCenters = new Point[8];
    private int _activeHoverHandleIndex = -1;
    private bool _handlesShown;
    private bool _midHandlesShown;
    private Border _sizeLabel = null!;
    private TextBlock _sizeText = null!;
    private (int Width, int Height, int Level, int Count, CaptureSnapTargetKind Kind, bool Hint) _sizeTextKey = (-1, -1, -1, -1, default, false);
    private Rect _sizeLabelAnchor;
    private double _sizeLabelPadding;
    private CaptureSizeBadgeResult? _sizeLabelPlacement;
    private bool _sizeLabelHidden;
    private Point? _lastOverlayPointer;
    private double _mosaicBlock = 12;

    private CursorGrid BuildToolbar()
    {
        _chrome = new CaptureChrome(_palette);
        // 6 组之间一条分隔线（8 + 1 + 8），组内间距 2。
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        StackPanel Group()
        {
            if (tools.Children.Count > 0) tools.Children.Add(_chrome.Divider());
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            tools.Children.Add(group);
            return group;
        }
        var annotate = Group();
        foreach (var (tool, glyph, title) in new[]
        {
            (CaptureTool.Line, LineIcons.Line, L("直线：绘制直线标注（L）", "Line: draw straight line annotations (L)")),
            (CaptureTool.Pen, LineIcons.Pen, L("画笔：自由手绘标注（B）", "Pen: freehand draw annotations (B)")),
            (CaptureTool.Rectangle, LineIcons.Rectangle, L("矩形：框选高亮重点区域（R）", "Rectangle: highlight areas with a box (R)")),
            (CaptureTool.Ellipse, LineIcons.Ellipse, L("椭圆：绘制椭圆或圆圈标注（O）", "Ellipse: draw oval or circle annotations (O)")),
            (CaptureTool.Arrow, LineIcons.Arrow, L("箭头：用箭头指向重点（A）", "Arrow: point to details with an arrow (A)")),
            (CaptureTool.Highlighter, LineIcons.Highlighter, L("荧光笔：半透明高亮重点内容，按住 Shift 画直线（H）", "Highlighter: translucent highlight; hold Shift for straight line (H)")),
            (CaptureTool.Mosaic, LineIcons.Mosaic, L("遮挡：马赛克或高斯模糊遮挡敏感信息（M）", "Redact: mosaic or gaussian blur sensitive content (M)")),
            (CaptureTool.Spotlight, LineIcons.Spotlight, L("聚光灯：框选一个或多个高亮焦点，统一压暗其余背景（F）", "Spotlight: highlight one or more focus areas and dim the rest (F)")),
            (CaptureTool.Text, LineIcons.Text, L("文字：在截图上添加文字说明（T）", "Text: add text labels to the capture (T)")),
            (CaptureTool.StepStamp, LineIcons.StepStamp, L("步数图章：单击放置编号圆标（N）", "Step Stamp: click to place numbered badges (N)")),
            (CaptureTool.Eraser, LineIcons.Eraser, L("橡皮擦：擦除已有标注或局部还原原图（E）", "Eraser: remove annotations or restore original pixels (E)")),
        })
        {
            var button = _chrome.ToolButton(glyph, title, () => SetTool(tool, fromUser: true));
            _toolButtons.Add(tool, button);
            annotate.Children.Add(button.Element);
        }
        var hotKeys = _settings.Current;
        _pickButton = _chrome.ToolButton(LineIcons.Eyedropper, PickerTooltip(active: false), TogglePicker);
        annotate.Children.Add(_pickButton.Element);
        // 长截图和钉图标注是另外拿到的图，没有指针可显示；跨屏合成图带着指针补丁时才给开关。
        if (_pinEdit is null && (!_imageMode || _cursorPatch is not null))
        {
            _cursorButton = _chrome.ToolButton(LineIcons.Pointer, CursorTooltip(_settings.Current.ScreenshotShowsCursor), ToggleCursor);
            RefreshCursorButton();
            annotate.Children.Add(_cursorButton.Element);
        }

        var history = Group();
        _undoButton = _chrome.ToolButton(LineIcons.Undo, L("撤销：撤回上一步标注（Ctrl+Z）", "Undo: revert last annotation (Ctrl+Z)"), () => { if (CommitText(focus: true)) { _document.Undo(); Redraw(); } });
        _redoButton = _chrome.ToolButton(LineIcons.Redo, L("重做：恢复已撤销的标注（Ctrl+Y / Ctrl+Shift+Z）", "Redo: restore undone annotation (Ctrl+Y / Ctrl+Shift+Z)"), () => { if (CommitText(focus: true)) { _document.Redo(); Redraw(); } });
        history.Children.Add(_undoButton.Element);
        history.Children.Add(_redoButton.Element);

        var recognition = Group();
        _ocrButton = _chrome.ToolButton(LineIcons.Ocr, OcrTooltip(hotKeys.ScreenshotOcrHotKey), SafeAsync("识别文字失败", RecognizeAsync));
        recognition.Children.Add(_ocrButton.Element);
        _translateButton = _chrome.ToolButton(LineIcons.Translate, TranslateTooltip(hotKeys.ScreenshotTranslateHotKey), SafeAsync("翻译文字失败", TranslateAsync));
        recognition.Children.Add(_translateButton.Element);
        recognition.Children.Add(BuildAgentButton());

        var capture = Group();
        var longButton = _chrome.ToolButton(LineIcons.LongScreenshot, LongCaptureTooltip(hotKeys.ScreenshotLongCaptureHotKey), SafeAsync("启动长截图失败", BeginScrollingCaptureAsync));
        longButton.Enabled = !_imageMode;
        capture.Children.Add(longButton.Element);
        _recordButton = _chrome.ToolButton(LineIcons.Video, RecordTooltip(hotKeys.ScreenshotRecordHotKey), () => { ExitOcrMode(); ShowRecordSettings(); });
        _recordButton.Enabled = !_imageMode;
        capture.Children.Add(_recordButton.Element);

        var output = Group();
        _appearanceButton = _chrome.ToolButton(LineIcons.Palette, L("外观与边框：圆角、留白、阴影", "Appearance & frame: radius, padding, shadow"), ToggleAppearance);
        output.Children.Add(_appearanceButton.Element);
        output.Children.Add(_chrome.ToolButton(LineIcons.Download, SaveTooltip(hotKeys.ScreenshotSaveHotKey), SafeAsync("保存截图失败", () => CompleteAsync("save"))).Element);
        var pinKey = hotKeys.PinHotKey;
        var copyKey = hotKeys.CopyHotKey;
        var pinButton = _chrome.ToolButton(LineIcons.Pin, _pinEdit is not null
            ? L("完成并更新钉图（Enter）", "Done & Update Pin (Enter)")
            : pinKey.IsAssigned
                ? L($"钉到屏幕：将截图置顶悬浮在桌面（{pinKey}）", $"Pin: float capture above other windows ({pinKey})")
                : L("钉到屏幕：将截图置顶悬浮在桌面", "Pin: float capture above other windows"), SafeAsync("贴图失败", () => CompleteAsync("pin")));
        // 一排只有一颗实底主按钮：平时是复制，编辑钉图时是“更新钉图”。
        if (_pinEdit is not null) pinButton.Primary = true;
        output.Children.Add(pinButton.Element);
        var copy = _chrome.ToolButton(LineIcons.Copy, L(
            $"复制：复制到剪贴板（{(copyKey.IsAssigned ? copyKey + " / " : "")}Enter / 双击选区）",
            $"Copy: copy capture to clipboard ({(copyKey.IsAssigned ? copyKey + " / " : "")}Enter / Double-click)"), SafeAsync("复制截图失败", () => CompleteAsync("copy")));
        if (_pinEdit is null) copy.Primary = true;
        output.Children.Add(copy.Element);

        Group().Children.Add(_chrome.ToolButton(LineIcons.Close, L("取消：退出截图（Esc / 右键）", "Cancel: exit capture (Esc / Right-click)"), ExitByEscape).Element);

        _options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Height = 28, HorizontalAlignment = HorizontalAlignment.Center };
        var rows = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        rows.Children.Add(tools);
        rows.Children.Add(_options);

        UIElement panelBody = rows;
        if (!_imageMode)
        {
            var dots = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            for (var row = 0; row < 3; row++)
            {
                var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
                pair.Children.Add(new Ellipse { Width = 2.5, Height = 2.5, Fill = Palette.Brush(_chrome.LabelMuted) });
                pair.Children.Add(new Ellipse { Width = 2.5, Height = 2.5, Fill = Palette.Brush(_chrome.LabelMuted) });
                dots.Children.Add(pair);
            }
            var grip = new CursorGrid
            {
                Width = 14,
                Height = 28,
                Opacity = 0.75,
                Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)),
                Children = { dots },
                VerticalAlignment = VerticalAlignment.Center,
            };
            grip.SetCursor(InputSystemCursorShape.SizeAll);
            _chrome.Tips.Set(grip, L("拖动移动工具栏 · 双击复位", "Drag to move toolbar · Double-click to reset"));
            var container = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            container.Children.Add(grip);
            container.Children.Add(rows);
            panelBody = container;
        }

        _toolbarHost = _chrome.Panel(panelBody, new Thickness(10, 8, 10, 8));
        var toolbar = new CursorGrid { Children = { _toolbarHost }, Visibility = Visibility.Collapsed };
        if (_imageMode)
        {
            toolbar.PointerPressed += (_, args) => args.Handled = true;
            toolbar.PointerMoved += (_, args) => args.Handled = true;
            toolbar.DoubleTapped += (_, args) => args.Handled = true;
        }
        else
        {
            toolbar.PointerEntered += (_, _) =>
            {
                if (_hoverResizeEdges != 0)
                {
                    _hoverResizeEdges = 0;
                    UpdateHandleHoverVisuals();
                }
                if (_lastOverlayPointer is not null)
                {
                    _lastOverlayPointer = null;
                    UpdateSizeLabelVisibility();
                }
            };
            toolbar.PointerPressed += (_, args) =>
            {
                var current = args.GetCurrentPoint(_overlay);
                if (current.Properties.IsLeftButtonPressed)
                {
                    _toolbarPointerDown = true;
                    _toolbarDragging = false;
                    _toolbarDragStartPointer = current.Position;
                    var width = toolbar.ActualWidth > 0 ? toolbar.ActualWidth : ToolbarMinimumWidth;
                    var height = toolbar.ActualHeight > 0 ? toolbar.ActualHeight : 88;
                    _toolbarDragStartCenter = new Point(Canvas.GetLeft(toolbar) + width / 2, Canvas.GetTop(toolbar) + height / 2);
                    toolbar.CapturePointer(args.Pointer);
                }
                args.Handled = true;
            };
            toolbar.PointerMoved += (_, args) =>
            {
                if (_toolbarPointerDown)
                {
                    var point = args.GetCurrentPoint(_overlay).Position;
                    var dx = point.X - _toolbarDragStartPointer.X;
                    var dy = point.Y - _toolbarDragStartPointer.Y;
                    if (_toolbarDragging || Math.Abs(dx) >= 3 || Math.Abs(dy) >= 3)
                    {
                        _toolbarDragging = true;
                        CloseRecordSettings();
                        CloseAppearance();
                        _chrome.Tips.HideAll();
                        HideAgentBubble();
                        toolbar.SetCursor(InputSystemCursorShape.SizeAll);
                        var width = toolbar.ActualWidth > 0 ? toolbar.ActualWidth : ToolbarMinimumWidth;
                        var height = toolbar.ActualHeight > 0 ? toolbar.ActualHeight : 88;
                        var canvasWidth = _overlay.ActualWidth > 0 ? _overlay.ActualWidth : _frame.Width / Scale;
                        var canvasHeight = _overlay.ActualHeight > 0 ? _overlay.ActualHeight : _frame.Height / Scale;
                        var (cx, cy) = CaptureToolbarPlacement.ClampCenter(
                            _toolbarDragStartCenter.X + dx,
                            _toolbarDragStartCenter.Y + dy,
                            width,
                            height,
                            canvasWidth,
                            canvasHeight);
                        _toolbarManualCenter = new Point(cx, cy);
                        ApplyToolbarPlacement(cx, cy, width, height);
                    }
                }
                args.Handled = true;
            };
            toolbar.PointerReleased += (_, args) =>
            {
                if (_toolbarPointerDown)
                {
                    _toolbarPointerDown = false;
                    _toolbarDragging = false;
                    toolbar.ReleasePointerCapture(args.Pointer);
                    toolbar.SetCursor(InputSystemCursorShape.Arrow);
                }
                args.Handled = true;
            };
            toolbar.PointerCaptureLost += (_, _) =>
            {
                _toolbarPointerDown = false;
                _toolbarDragging = false;
                toolbar.SetCursor(InputSystemCursorShape.Arrow);
            };
            toolbar.DoubleTapped += (_, args) =>
            {
                _toolbarManualCenter = null;
                PlaceToolbar();
                args.Handled = true;
            };
        }
        toolbar.SizeChanged += (_, _) => PlaceToolbar();
        return toolbar;
    }

    /// <summary>第二行：只放当前工具或选中标注的属性。</summary>
    private void BuildOptions()
    {
        _options.Children.Clear();
        switch (_tool)
        {
            case CaptureTool.Text:
                _options.Children.Add(_chrome.SliderChip(LineIcons.Text, L("字号", "Size"), 10, 72, _textSize, 56, value =>
                {
                    if (_composing) return;
                    _textSize = Math.Round(value);
                    if (_text.Visibility == Visibility.Visible) { _text.FontSize = _textSize; UpdateTextLayout(); }
                    _toolSizesDirty = true;
                    _toolSizesDebouncer.Restart();
                }));
                _options.Children.Add(ColorChip());
                _options.Children.Add(NumberChip());
                break;
            case CaptureTool.Mosaic:
                _options.Children.Add(_chrome.Chip(
                    _chrome.Text(L("模式", "Mode"), 10, _chrome.LabelColor),
                    _chrome.Choices([L("马赛克", "Mosaic"), L("模糊", "Blur")], _mosaicStyle == MosaicStyle.GaussianBlur ? 1 : 0, index =>
                    {
                        var nextStyle = index == 1 ? MosaicStyle.GaussianBlur : MosaicStyle.Pixelate;
                        _mosaicStyle = nextStyle;
                        SaveAnnotationPreferences();
                        if (_selectedId is { } selectedId
                            && _document.Annotations.FirstOrDefault(item => item.Id == selectedId) is { Tool: CaptureTool.Mosaic } selectedMosaic
                            && selectedMosaic.MosaicStyle != nextStyle)
                        {
                            _document.Replace(selectedMosaic with { MosaicStyle = nextStyle });
                            Redraw();
                        }
                        BuildOptions();
                    }, horizontalPadding: 7).Element));
                _options.Children.Add(_chrome.SliderChip(
                    LineIcons.Mosaic,
                    _mosaicStyle == MosaicStyle.GaussianBlur ? L("强度", "Blur") : L("颗粒", "Block"),
                    6,
                    36,
                    Math.Clamp(_mosaicBlock, 6, 36),
                    56,
                    value => _mosaicBlock = Math.Round(value),
                    value => $"{Math.Round(value):0}"));
                break;
            case CaptureTool.Spotlight:
                _options.Children.Add(_chrome.SliderChip(
                    LineIcons.Opacity,
                    L("压暗", "Dim"),
                    20,
                    85,
                    _spotlightOpacity * 100,
                    52,
                    value =>
                    {
                        _spotlightOpacity = CaptureAnnotation.ClampSpotlightOpacity(value / 100.0);
                        _annotationPrefsDirty = true;
                        _annotationPrefsDebouncer.Restart();
                        UpdateExistingSpotlightsOpacity(_spotlightOpacity);
                    },
                    value => $"{Math.Round(value):0}%"));
                _options.Children.Add(_chrome.SliderChip(
                    LineIcons.Corner,
                    L("圆角", "Radius"),
                    0,
                    40,
                    _spotlightCornerRadius,
                    48,
                    value =>
                    {
                        _spotlightCornerRadius = CaptureAnnotation.ClampSpotlightCornerRadius(Math.Round(value));
                        _annotationPrefsDirty = true;
                        _annotationPrefsDebouncer.Restart();
                        UpdateSelectedSpotlightCornerRadius(_spotlightCornerRadius);
                    },
                    value => $"{Math.Round(value):0}"));
                break;
            case CaptureTool.StepStamp:
                _options.Children.Add(_chrome.SliderChip(LineIcons.Line, L("大小", "Size"), 1, 20, _size, 56, value =>
                {
                    _size = Math.Round(value);
                    _toolSizesDirty = true;
                    _toolSizesDebouncer.Restart();
                }, value => $"{Math.Round(value):0}"));
                _options.Children.Add(ColorChip());
                break;
            case CaptureTool.Highlighter:
                _options.Children.Add(_chrome.Chip(
                    _chrome.Text(L("形态", "Mode"), 11, _chrome.LabelColor),
                    _chrome.Choices([L("自由", "Free"), L("矩形", "Box")], _highlighterStyle == HighlighterStyle.Rectangle ? 1 : 0, index =>
                    {
                        _highlighterStyle = index == 1 ? HighlighterStyle.Rectangle : HighlighterStyle.Freehand;
                        SaveAnnotationPreferences();
                        BuildOptions();
                    }, horizontalPadding: 7).Element));
                if (_highlighterStyle == HighlighterStyle.Freehand)
                    _options.Children.Add(_chrome.SliderChip(LineIcons.Highlighter, L("宽度", "Width"), 6, 40, _highlighterSize, 48, value => _highlighterSize = Math.Round(value), value => $"{Math.Round(value):0}"));
                _options.Children.Add(_chrome.SliderChip(LineIcons.Opacity, L("浓度", "Opacity"), 20, 70, _highlighterOpacity * 100, 48, value =>
                {
                    _highlighterOpacity = CaptureAnnotation.ClampHighlighterOpacity(value / 100.0);
                    _annotationPrefsDirty = true;
                    _annotationPrefsDebouncer.Restart();
                }, value => $"{Math.Round(value):0}%"));
                _options.Children.Add(ColorChip());
                break;
            case CaptureTool.Eraser:
                _options.Children.Add(_chrome.Chip(
                    _chrome.Text(L("模式", "Mode"), 11, _chrome.LabelColor),
                    _chrome.Choices([L("整条", "Vector"), L("涂抹还原", "Restore")], _eraserMode == EraserMode.RestoreMask ? 1 : 0, index =>
                    {
                        _eraserMode = index == 1 ? EraserMode.RestoreMask : EraserMode.Vector;
                        SaveAnnotationPreferences();
                        BuildOptions();
                    }, horizontalPadding: 7).Element));
                if (_eraserMode == EraserMode.RestoreMask)
                    _options.Children.Add(_chrome.SliderChip(LineIcons.Eraser, L("大小", "Size"), 8, 48, _eraserSize, 56, value => _eraserSize = Math.Round(value), value => $"{Math.Round(value):0}"));
                break;
            default:
                _options.Children.Add(_chrome.SliderChip(LineIcons.Line, L("粗细", "Stroke"), 1, 20, _size, 56, value =>
                {
                    _size = Math.Round(value);
                    _toolSizesDirty = true;
                    _toolSizesDebouncer.Restart();
                }, value => $"{Math.Round(value):0}"));
                if (_tool is CaptureTool.Line or CaptureTool.Pen or CaptureTool.Ellipse)
                    _options.Children.Add(LineStyleChip(includeWavy: _tool is CaptureTool.Line or CaptureTool.Pen));
                if (_tool == CaptureTool.Arrow)
                    _options.Children.Add(_chrome.ToggleChip(_chrome.Text("⤴", 12, _chrome.LabelColor), L("弧度", "Curve"), _curved, value => _curved = value, L("弧形箭头", "Curved arrow")));
                if (_tool is CaptureTool.Line or CaptureTool.Rectangle or CaptureTool.Ellipse or CaptureTool.Arrow) _options.Children.Add(NumberChip());
                if (_tool == CaptureTool.Rectangle)
                    _options.Children.Add(_chrome.SliderChip(LineIcons.Corner, L("圆角", "Radius"), 0, 40, _cornerRadius, 48, value =>
                    {
                        _cornerRadius = Math.Round(value);
                        _annotationPrefsDirty = true;
                        _annotationPrefsDebouncer.Restart();
                    }, value => $"{Math.Round(value):0}"));
                _options.Children.Add(ColorChip());
                break;
        }
        UpdateOptionsVisibility();
    }

    /// <summary>
    /// 没有选中工具和标注、正在取色或录屏设置打开时整行收起。长图编辑窗口里工具条占着固定的一行，
    /// 收起会让图片上下跳，所以只隐身不收起。
    /// </summary>
    private void UpdateOptionsVisibility()
    {
        if (_options is null) return;
        var show = !_picking && _recordPanel is null && (_tool != CaptureTool.Select || _selectedId is not null);
        if (_imageMode)
        {
            _options.Opacity = show ? 1 : 0;
            _options.IsHitTestVisible = show;
            return;
        }
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_options.Visibility != visibility) _options.Visibility = visibility;
    }

    // ───────────── 外观与边框 ─────────────

    private void ToggleAppearance()
    {
        if (_appearance is { } open) { open.Hide(); return; }
        if (_closing || _saving || _modalDialogOpen || !_locked || !CommitText() || _appearanceButton.Element.XamlRoot is null) return;
        CloseRecordSettings();
        HideAgentBubble();
        ExitOcrMode();

        var rows = new StackPanel { Width = 236, Spacing = 8, RequestedTheme = _palette.ElementTheme };
        Grid Row(string title, FrameworkElement control, FrameworkElement? trailing)
        {
            var row = new Grid { ColumnSpacing = 8, Height = 28 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(_chrome.Text(title, 11, _chrome.LabelColor));
            control.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(control, 1);
            row.Children.Add(control);
            if (trailing is not null) { Grid.SetColumn(trailing, 2); row.Children.Add(trailing); }
            return row;
        }
        Grid SliderRow(string title, double value, Action<double> changed)
        {
            var slider = new CompactSlider(_chrome, 0, 120, value, 130, title);
            var number = _chrome.Text($"{value:0}", 11, _chrome.LabelColor);
            number.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            number.MinWidth = 34;
            number.TextAlignment = TextAlignment.Right;
            slider.Changed += next => { number.Text = $"{Math.Round(next):0}"; changed(next); };
            return Row(title, slider.Element, number);
        }
        rows.Children.Add(SliderRow(L("圆角", "Radius"), _outputRadius, value =>
        {
            _outputRadius = Math.Round(value);
            ApplyOutputPreview();
            _outputStyleDirty = true;
            _outputStyleDebouncer.Restart();
        }));
        rows.Children.Add(SliderRow(L("留白", "Padding"), _outputPadding, value =>
        {
            _outputPadding = (int)Math.Round(value);
            ApplyOutputPreview();
            _outputStyleDirty = true;
            _outputStyleDebouncer.Restart();
        }));
        var shadow = new CompactToggle(_chrome, _outputShadow, L("阴影", "Shadow"));
        shadow.Changed += value =>
        {
            _outputShadow = value;
            ApplyOutputPreview();
            SaveOutputStyle();
        };
        rows.Children.Add(Row(L("阴影", "Shadow"), shadow.Element, null));
        ApplySystemControlTheme(rows, _palette);

        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12)));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, Palette.Brush(Palette.Alpha(_chrome.SettingsFill, 1))));
        presenter.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Brush(_chrome.PanelStroke)));
        presenter.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        presenter.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(_palette.CardCorner == 0 ? 0 : 12)));
        presenter.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 260d));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 260d));

        var below = _imageMode || _toolbarBounds is { } bounds && _overlay.ActualHeight > 0
            && CaptureToolbarPlacement.PreferFlyoutBelow(bounds.Top, bounds.Height, _overlay.ActualHeight);
        var flyout = new Flyout
        {
            Content = rows,
            FlyoutPresenterStyle = presenter,
            Placement = below
                ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom
                : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top,
        };
        flyout.Closed += (_, _) =>
        {
            _appearance = null;
            _chrome.Tips.HideAll();
            if (!_closing) RefreshToolButtons();
        };
        _appearance = flyout;
        RefreshToolButtons();
        flyout.ShowAt(_appearanceButton.Element);
    }

    private void CloseAppearance() => _appearance?.Hide();

    /// <summary>
    /// 色板（mac colorPickerChip）：6 个预设色 + 最近一次在色盘里选的颜色，最后是色盘按钮。
    /// 色盘打开时可以一直选，色板原地刷新，不重建整行（否则弹出框会因为按钮被替换而关掉）。
    /// </summary>
    private Border ColorChip()
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        SurfaceButton SwatchButton(FrameworkElement dot, string title, Action action)
        {
            var button = InteractiveSurfaceButton(_palette, dot, action,
                width: 24, height: 24, cornerRadius: 12, pressScale: 1, automationName: title,
                customPainter: (_, hover, pressed, _) => (
                    hover || pressed ? _chrome.ButtonPressed : Color.FromArgb(0, 0, 0, 0),
                    Color.FromArgb(0, 0, 0, 0), 0),
                stateHook: (_, _, _, _) => { });
            button.DoubleTapped += (_, args) => args.Handled = true;
            _chrome.Tips.Set(button, title);
            return button;
        }
        void Refresh()
        {
            swatches.Children.Clear();
            foreach (var rgb in AnnotationColors.Swatches(_customColor))
            {
                var selected = rgb == _color;
                var swatch = new Ellipse
                {
                    Width = 14, Height = 14, Fill = Palette.Brush(Palette.AnnotationColor(rgb)),
                    Stroke = Palette.Brush(selected ? _chrome.SwatchRingSelected : _chrome.SwatchRing), StrokeThickness = selected ? 2 : 1,
                };
                var button = SwatchButton(swatch, AnnotationColors.Title(rgb), () =>
                {
                    SetAnnotationColor(rgb, custom: false);
                    Refresh();
                });
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(button, selected ? L("已选中", "Selected") : "");
                swatches.Children.Add(button);
            }
        }
        Refresh();

        // 色盘按钮：彩虹色小圆点。WinUI 没有圆锥渐变，用横向彩虹渐变表示。
        var rainbow = new Ellipse
        {
            Width = 14, Height = 14,
            Stroke = Palette.Brush(_chrome.SwatchRing), StrokeThickness = 1,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 255, 59, 48), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, 255, 214, 10), Offset = 0.25 },
                    new GradientStop { Color = Color.FromArgb(255, 51, 199, 89), Offset = 0.5 },
                    new GradientStop { Color = Color.FromArgb(255, 51, 122, 255), Offset = 0.75 },
                    new GradientStop { Color = Color.FromArgb(255, 186, 102, 250), Offset = 1 },
                },
            },
        };
        SurfaceButton wheel = null!;
        wheel = SwatchButton(rainbow, L("色盘：自由选择颜色", "Color Wheel: pick any color"), () => ShowColorWheel(wheel, Refresh));

        var chip = _chrome.Chip(_chrome.Text(L("颜色", "Color"), 11, _chrome.LabelColor), swatches, wheel);
        ((StackPanel)chip.Child).Spacing = 4;
        return chip;
    }

    /// <summary>
    /// 色盘弹出框：系统 ColorPicker 的圆环色盘 + 亮度滑块 + 十六进制输入。拖动时停顿 350ms 再生效
    /// （改色会进撤销记录，不能每动一下记一次）；弹出框不关，可以继续选。
    /// </summary>
    private void ShowColorWheel(FrameworkElement anchor, Action refresh)
    {
        if (_closing || anchor.XamlRoot is null || !CommitText()) return;
        var picker = new ColorPicker
        {
            ColorSpectrumShape = ColorSpectrumShape.Ring,
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
            IsColorPreviewVisible = true,
            Color = Palette.AnnotationColor(_color),
            Width = 260,
        };
        var pending = (uint?)null;
        UiTimer? debounce = null;
        void Apply()
        {
            debounce?.Stop();
            if (_closing) { pending = null; return; }
            if (pending is not { } rgb) return;
            pending = null;
            SetAnnotationColor(rgb, custom: true);
            refresh();
        }
        debounce = Timer(TimeSpan.FromMilliseconds(350), Apply);
        picker.ColorChanged += (_, args) =>
        {
            pending = (uint)(args.NewColor.R << 16 | args.NewColor.G << 8 | args.NewColor.B);
            debounce.Restart();
        };
        var panel = new StackPanel { Padding = new Thickness(4), RequestedTheme = _palette.ElementTheme };
        ApplySystemControlTheme(panel, _palette);
        panel.Children.Add(picker);
        var placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top;
        if (_imageMode)
        {
            placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom;
        }
        else if (_toolbarBounds is { } tb && _overlay.ActualHeight > 0
            && CaptureToolbarPlacement.PreferFlyoutBelow(tb.Top, tb.Height, _overlay.ActualHeight))
        {
            placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom;
        }
        var flyout = new Flyout { Content = panel, Placement = placement };
        flyout.Closed += (_, _) =>
        {
            debounce.Dispose(); // 每次打开色盘都新建一个，关掉就退订
            _timers.Remove(debounce);
            if (_closing) return;
            Apply();
        };
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// 换颜色：正在输入的文字只改草稿；否则立即改点选的标注，没有点选时改最新添加的那条（与 mac 一致）。
    /// 颜色和色盘颜色都记进设置，下次截图沿用。
    /// </summary>
    private void SetAnnotationColor(uint rgb, bool custom)
    {
        if (_composing) return;
        rgb &= 0xFFFFFF;
        _color = rgb;
        if (custom && !AnnotationColors.IsPreset(rgb)) _customColor = rgb;
        if (_text.Visibility == Visibility.Visible)
        {
            _textColor = _color;
            _text.Foreground = Palette.Brush(Palette.AnnotationColor(_color));
            UpdateTextLayout();
        }
        else if (_document.Recolor(_selectedId, _color))
        {
            Redraw();
        }
        try { _settings.Update(settings => settings with { ScreenshotAnnotationColor = _color, ScreenshotCustomColor = _customColor }); }
        catch (Exception error) { Log.Error("保存标注颜色失败", error); }
    }

    private Border NumberChip() => _chrome.ToggleChip(_chrome.Text("①", 12, _numbered ? _palette.Accent : _chrome.LabelColor), L("序号", "Number"), _numbered, value =>
    {
        if (!CommitText(focus: true)) return;
        _numbered = value;
        SaveAnnotationPreferences();
        BuildOptions();
    }, L("标注序号：文字、矩形、椭圆、直线、箭头与步数图章共用一串序号", "Sequence numbers: shared across text, rectangle, ellipse, line, arrow, and step stamp"));

    private Border LineStyleChip(bool includeWavy = true)
    {
        var parts = new List<UIElement> { _chrome.Text(L("线型", "Line"), 11, _chrome.LabelColor) };
        var samples = new List<(SurfaceButton Button, string Style)>();
        var defs = includeWavy
            ? new[] { ("solid", L("实线", "Solid")), ("dashed", L("虚线", "Dashed")), ("wavy", L("波浪线", "Wavy")) }
            : new[] { ("solid", L("实线", "Solid")), ("dashed", L("虚线", "Dashed")) };
        var activeStyle = !includeWavy && _lineStyle == "wavy" ? "solid" : _lineStyle;
        foreach (var (style, title) in defs)
        {
            var line = new Polyline { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            if (style == "dashed") line.StrokeDashArray = new DoubleCollection { 1.4, 2 };
            for (var step = 0; step <= 12; step++)
                line.Points.Add(new Point(3 + step, 5 + (style == "wavy" ? Math.Sin(step * Math.PI / 3) * 2 : 0)));
            line.Stroke = Palette.Brush(_chrome.LabelColor);
            var button = InteractiveSurfaceButton(_palette, new Canvas { Width = 18, Height = 10, Children = { line } }, () =>
            {
                _lineStyle = style;
                activeStyle = style;
                Paint();
            }, tone: SurfaceButtonTone.Ghost, width: 28, height: 24, cornerRadius: _palette.CardCorner == 0 ? 0 : 7, automationName: title);
            button.DoubleTapped += (_, args) => args.Handled = true;
            _chrome.Tips.Set(button, title);
            samples.Add((button, style));
            parts.Add(button);
        }
        void Paint()
        {
            foreach (var (button, style) in samples) button.Selected = style == activeStyle;
        }
        Paint();
        var chip = _chrome.Chip([.. parts]);
        ((StackPanel)chip.Child).Spacing = 3;
        return chip;
    }

    private void ApplyOutputPreview()
    {
        UpdateSelectionChrome();
        PlaceToolbar();
    }

    private void TogglePicker()
    {
        if (_closing || _saving || _modalDialogOpen || !_locked || !CommitText(focus: true)) return;
        ExitOcrMode();
        CloseRecordSettings();
        CloseAppearance();
        _picking = !_picking;
        if (!_picking) { _loupe.Visibility = Visibility.Collapsed; ShowSelection(); }
        RefreshToolButtons();
        UpdateSizeLabelVisibility();
    }

    private string PickerTooltip(bool active)
    {
        if (active) return L("退出取色（Esc）", "Exit Color Picker (Esc)");
        var key = _settings.Current.ScreenshotColorPickerHotKey;
        return key.IsAssigned
            ? L($"取色：吸取屏幕像素颜色（{key} · 单击复制，Shift 切换格式）", $"Color Picker: sample screen colors ({key} · Click to copy, Shift to switch format)")
            : L("取色：吸取屏幕像素颜色（单击复制，Shift 切换格式）", "Color Picker: sample screen colors (Click to copy, Shift to switch format)");
    }

    private void RefreshCursorButton()
    {
        if (_cursorButton is null) return;
        var shown = _settings.Current.ScreenshotShowsCursor;
        _cursorButton.Selected = shown;
        _cursorButton.SetTooltip(CursorTooltip(shown));
    }

    private static string CursorTooltip(bool shown) => shown
        ? L("隐藏鼠标指针", "Hide Mouse Pointer")
        : L("显示鼠标指针：把开始截图时的指针画进画面", "Show Mouse Pointer: include the pointer from when the capture started");

    private static string SaveTooltip(HotKey key) => key.IsAssigned
        ? L($"保存：导出图片（{key}）", $"Save: export image ({key})")
        : L("保存：导出图片", "Save: export image");

    private static string RecordTooltip(HotKey key) => key.IsAssigned
        ? L($"录屏：录制选区并导出 MP4 / GIF（{key}）", $"Record: record region to MP4 / GIF ({key})")
        : L("录屏：录制选区并导出 MP4 / GIF", "Record: record region to MP4 / GIF");

    private static string LongCaptureTooltip(HotKey key) => key.IsAssigned
        ? L($"长截图：滚动选区内容并自动拼接（{key}）", $"Scrolling Capture: scroll region and auto-stitch ({key})")
        : L("长截图：滚动选区内容并自动拼接", "Scrolling Capture: scroll region and auto-stitch");

    private static string OcrTooltip(HotKey key) => key.IsAssigned
        ? L($"识别文字：OCR 提取截图中的文字（{key}）", $"OCR: extract text from the capture ({key})")
        : L("识别文字：OCR 提取截图中的文字", "OCR: extract text from the capture");

    private static string TranslateTooltip(HotKey key) => key.IsAssigned
        ? L($"翻译：识别并翻译选区文字（{key}）", $"Translate: recognize and translate selection text ({key})")
        : L("翻译：识别并翻译选区文字", "Translate: recognize and translate selection text");

    private void RefreshToolButtons()
    {
        foreach (var (tool, button) in _toolButtons) button.Selected = tool == _tool && !_picking && !_ocrActive && !_ocrRecognizing;
        _pickButton.Selected = _picking;
        _pickButton.SetTooltip(PickerTooltip(_picking));
        _ocrButton.Selected = _ocrActive || _ocrRecognizing;
        _ocrButton.SetTooltip(OcrButtonTooltip());
        _recordButton.Selected = _recordPanel is not null;
        _agentButton.Selected = _agentDock is not null;
        _appearanceButton.Selected = _appearance is not null;
        UpdateOptionsVisibility();
    }

    // ───────────── 选区外观 ─────────────

    private void BuildSelectionChrome()
    {
        _xrayClip = new RectangleGeometry();
        _xrayImage = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        _xrayHost = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Clip = _xrayClip };
        _xrayHost.Children.Add(_xrayImage);
        _overlay.Children.Add(_xrayHost);
        _mask = new Microsoft.UI.Xaml.Shapes.Path { Fill = Palette.Brush(Color.FromArgb(128, 0, 0, 0)), IsHitTestVisible = false };
        // 边距那一圈只压暗一点（mac 在遮罩上按 0.55 挖开），让人看出导出图会多出这一圈。
        _paddingRing = new Microsoft.UI.Xaml.Shapes.Path { Fill = Palette.Brush(Color.FromArgb(58, 0, 0, 0)), IsHitTestVisible = false };
        _paddingOutline = new Rectangle
        {
            Stroke = Palette.Brush(Color.FromArgb(89, 255, 255, 255)), StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 5, 4 }, IsHitTestVisible = false,
        };
        _overlay.Children.Add(_mask);
        _overlay.Children.Add(_paddingRing);
        _overlay.Children.Add(_paddingOutline);
        for (var index = 0; index < 8; index++)
        {
            var handle = new Ellipse { Width = 7, Height = 7, Fill = Palette.Brush(Color.FromArgb(255, 255, 255, 255)), Stroke = Palette.Brush(_palette.Accent), StrokeThickness = 1.5, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _handles.Add(handle);
        }
        _sizeText = _chrome.Text("", 11, _chrome.LabelColor);
        _sizeText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _sizeText.IsHitTestVisible = false;
        _sizeLabel = new Border
        {
            Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(10),
            Background = Palette.Brush(Palette.Alpha(_chrome.PanelFill, 0.92)), Child = _sizeText, IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            OpacityTransition = _animationsEnabled ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) } : null,
        };
        // 尺寸标签量好大小后只需要重新摆位，不必整套重算遮罩。
        _sizeLabel.SizeChanged += (_, _) => PlaceSizeLabel();
    }

    /// <summary>选区上下的装饰都放在选区边框之后加入，保证盖在标注上面。</summary>
    private void AddSelectionDecorations()
    {
        foreach (var handle in _handles) _overlay.Children.Add(handle);
        _overlay.Children.Add(_sizeLabel);
    }

    private double PreviewPadding => _imageMode || !_locked ? 0 : Math.Max(0, _outputPadding);

    private double PreviewRadius(Rect content) => _imageMode || !_locked ? 0
        : Math.Min(Math.Max(0, _outputRadius), Math.Min(content.Width, content.Height) / 2);

    /// <summary>
    /// 遮罩、边距预览、选区边框、拖拽圆点和尺寸标签，跟着选区和输出样式一起更新。
    /// 悬停形变时每帧都会调用：遮罩几何原地改顶点，隐藏的拖拽圆点不碰，尺寸文字没变就不重写。
    /// </summary>
    private void UpdateSelectionChrome()
    {
        UpdateSelectionChromeBody();
        SyncSelectionGuards();
    }

    /// <summary>强调色选区框外侧依次是 1pt 白、1pt 黑护边，深浅背景上都分得清。</summary>
    private void SyncSelectionGuards()
    {
        if (_selectionGuardLight is null || _selectionGuardDark is null) return;
        Place(_selectionGuardLight, 1);
        Place(_selectionGuardDark, 2);

        void Place(Rectangle guard, double outset)
        {
            if (_selection.Visibility != Visibility.Visible || _selection.Width is not > 0 || _selection.Height is not > 0)
            {
                guard.Visibility = Visibility.Collapsed;
                return;
            }
            Canvas.SetLeft(guard, Canvas.GetLeft(_selection) - outset);
            Canvas.SetTop(guard, Canvas.GetTop(_selection) - outset);
            guard.Width = _selection.Width + 2 * outset;
            guard.Height = _selection.Height + 2 * outset;
            guard.RadiusX = guard.RadiusY = _selection.RadiusX > 0 ? _selection.RadiusX + outset : 0;
            guard.Visibility = Visibility.Visible;
        }
    }

    private void UpdateSelectionChromeBody()
    {
        if (_mask is null) return;
        var full = new Rect(0, 0, Math.Max(1, _overlay.ActualWidth > 0 ? _overlay.ActualWidth : _frame.Width / Scale), Math.Max(1, _overlay.ActualHeight > 0 ? _overlay.ActualHeight : _frame.Height / Scale));
        if (_imageMode)
        {
            if (_xrayHost is not null) _xrayHost.Visibility = Visibility.Collapsed;
            _mask.Visibility = _paddingRing.Visibility = _paddingOutline.Visibility = _sizeLabel.Visibility = Visibility.Collapsed;
            foreach (var handle in _handles) handle.Visibility = Visibility.Collapsed;
            _handlesShown = false;
            return;
        }
        if (!_locked && _sharedSelection is { IsValid: true } shared && _session is not null)
        {
            if (_xrayHost is not null) _xrayHost.Visibility = Visibility.Collapsed;
            var local = MultiMonitorRegion.ToLocalDipRect(shared, _session.MonitorAt(_monitorIndex));
            _paddingRing.Visibility = _paddingOutline.Visibility = Visibility.Collapsed;
            foreach (var handle in _handles) handle.Visibility = Visibility.Collapsed;
            _handlesShown = false;
            if (!local.Intersects)
            {
                if (_maskGeometry.Update(full, 0, new Rect(0, 0, 0, 0), 0)) _mask.Data = _maskGeometry.Current;
                _mask.Visibility = Visibility.Visible;
                _selection.Visibility = Visibility.Collapsed;
                _sizeLabel.Visibility = Visibility.Collapsed;
                return;
            }
            var sharedContent = new Rect(local.DipX, local.DipY, local.DipWidth, local.DipHeight);
            if (_maskGeometry.Update(full, 0, sharedContent, 0)) _mask.Data = _maskGeometry.Current;
            _mask.Visibility = Visibility.Visible;
            var selLeft = local.ClipsLeft ? local.DipX - 4 : local.DipX;
            var selTop = local.ClipsTop ? local.DipY - 4 : local.DipY;
            var selRight = local.ClipsRight ? local.DipX + local.DipWidth + 4 : local.DipX + local.DipWidth;
            var selBottom = local.ClipsBottom ? local.DipY + local.DipHeight + 4 : local.DipY + local.DipHeight;
            Canvas.SetLeft(_selection, selLeft);
            Canvas.SetTop(_selection, selTop);
            _selection.Width = Math.Max(0, selRight - selLeft);
            _selection.Height = Math.Max(0, selBottom - selTop);
            _selection.RadiusX = _selection.RadiusY = 0;
            _selection.StrokeThickness = 2;
            _selection.Visibility = Visibility.Visible;
            if (_sharedSelectionIsSizeOwner)
            {
                _sizeLabel.Visibility = Visibility.Visible;
                _sizeText.Text = $"{shared.Width} × {shared.Height}";
                _sizeLabelAnchor = sharedContent;
                _sizeLabelPadding = 0;
                PlaceSizeLabel();
            }
            else
            {
                _sizeLabel.Visibility = Visibility.Collapsed;
            }
            return;
        }
        var morphing = !_locked && _morphSample is not null;
        var visible = morphing || _region.IsValid;
        var content = morphing
            ? new Rect(_morphSample!.Value.X, _morphSample.Value.Y, _morphSample.Value.Width, _morphSample.Value.Height)
            : (visible ? new Rect(_region.X / Scale, _region.Y / Scale, _region.Width / Scale, _region.Height / Scale) : new Rect(0, 0, 0, 0));
        if (_xrayClip is not null) _xrayClip.Rect = visible ? content : new Rect(0, 0, 0, 0);
        if (!visible && _xrayHost is not null) _xrayHost.Visibility = Visibility.Collapsed;
        var radius = morphing ? _morphSample!.Value.CornerRadius : PreviewRadius(content);
        var padding = visible ? PreviewPadding : 0;
        var outer = new Rect(content.X - padding, content.Y - padding, content.Width + 2 * padding, content.Height + 2 * padding);
        var outerRadius = radius + padding * 0.15;
        if (_maskGeometry.Update(full, 0, visible ? outer : content, outerRadius)) _mask.Data = _maskGeometry.Current;
        _mask.Visibility = Visibility.Visible;
        var showPadding = padding > 0.5;
        var paddingVisibility = showPadding ? Visibility.Visible : Visibility.Collapsed;
        if (_paddingRing.Visibility != paddingVisibility) _paddingRing.Visibility = _paddingOutline.Visibility = paddingVisibility;
        if (showPadding)
        {
            if (_paddingGeometry.Update(outer, outerRadius, content, radius)) _paddingRing.Data = _paddingGeometry.Current;
            Canvas.SetLeft(_paddingOutline, outer.X); Canvas.SetTop(_paddingOutline, outer.Y);
            _paddingOutline.Width = outer.Width; _paddingOutline.Height = outer.Height;
            _paddingOutline.RadiusX = _paddingOutline.RadiusY = outerRadius;
        }
        _selection.RadiusX = _selection.RadiusY = radius;
        _selection.StrokeThickness = _locked ? 1.5 : 2;

        var showHandles = visible && _locked && !_ocrActive && !_ocrRecognizing;
        if (showHandles)
        {
            var centerX = content.Left + content.Width / 2;
            var centerY = content.Top + content.Height / 2;
            PlaceHandle(0, content.Left, content.Top); PlaceHandle(1, centerX, content.Top); PlaceHandle(2, content.Right, content.Top);
            PlaceHandle(3, content.Right, centerY); PlaceHandle(4, content.Right, content.Bottom);
            PlaceHandle(5, centerX, content.Bottom); PlaceHandle(6, content.Left, content.Bottom); PlaceHandle(7, content.Left, centerY);
        }
        // 短边不足 60 时只画四角：中点圆点会和角上的挤在一起，边线仍可拖。
        var showMidHandles = showHandles && Math.Min(content.Width, content.Height) >= 60;
        if (showHandles != _handlesShown || showMidHandles != _midHandlesShown)
        {
            _handlesShown = showHandles;
            _midHandlesShown = showMidHandles;
            for (var index = 0; index < _handles.Count; index++)
                _handles[index].Visibility = (index % 2 == 0 ? showHandles : showMidHandles) ? Visibility.Visible : Visibility.Collapsed;
        }

        var labelVisibility = visible && !_ocrActive ? Visibility.Visible : Visibility.Collapsed;
        if (_sizeLabel.Visibility != labelVisibility) _sizeLabel.Visibility = labelVisibility;
        if (labelVisibility == Visibility.Visible)
        {
            var hint = !_locked && _scrollHintVisible && _hoverHierarchy.Count > 0 && _hoverHierarchy.Current is not null;
            var key = (_region.Width, _region.Height,
                hint ? _hoverHierarchy.SelectedIndex : -1, hint ? _hoverHierarchy.Count : -1,
                hint ? _hoverHierarchy.Current!.Value.Kind : default, hint);
            if (key != _sizeTextKey)
            {
                _sizeTextKey = key;
                _sizeText.Text = hint
                    ? $"{_region.Width} × {_region.Height} · {CaptureElementPolicy.KindDisplayName(key.Item5)} {key.Item3 + 1}/{key.Item4}"
                    : $"{_region.Width} × {_region.Height}";
            }
            _sizeLabelAnchor = content;
            _sizeLabelPadding = padding;
            PlaceSizeLabel();
        }
        else
        {
            _sizeLabelPlacement = null;
            UpdateSizeLabelVisibility();
        }
    }

    private void PlaceHandle(int index, double x, double y)
    {
        _handleCenters[index] = new Point(x, y);
        ApplyHandleStyle(index, active: index == _activeHoverHandleIndex);
    }

    private void UpdateHandleHoverVisuals()
    {
        var nextIndex = _locked && !_imageMode ? CaptureResizeHitTest.HandleIndex(_hoverResizeEdges) : -1;
        if (nextIndex == _activeHoverHandleIndex) return;
        var previousIndex = _activeHoverHandleIndex;
        _activeHoverHandleIndex = nextIndex;
        if (previousIndex >= 0 && previousIndex < _handles.Count) ApplyHandleStyle(previousIndex, active: false);
        if (nextIndex >= 0 && nextIndex < _handles.Count) ApplyHandleStyle(nextIndex, active: true);
    }

    private void ApplyHandleStyle(int index, bool active)
    {
        var handle = _handles[index];
        var size = active ? 9.0 : 7.0;
        var center = _handleCenters[index];
        handle.Width = size;
        handle.Height = size;
        handle.Fill = Palette.Brush(active ? _palette.Accent : Color.FromArgb(255, 255, 255, 255));
        Canvas.SetLeft(handle, center.X - size / 2);
        Canvas.SetTop(handle, center.Y - size / 2);
    }

    private void PlaceSizeLabel()
    {
        if (_sizeLabel is null || _sizeLabel.Visibility != Visibility.Visible)
        {
            _sizeLabelPlacement = null;
            UpdateSizeLabelVisibility();
            return;
        }
        var content = _sizeLabelAnchor;
        var badgeW = _sizeLabel.ActualWidth > 0 ? _sizeLabel.ActualWidth : 84;
        var badgeH = _sizeLabel.ActualHeight > 0 ? _sizeLabel.ActualHeight : 22;
        var canvasW = _overlay.ActualWidth > 0 ? _overlay.ActualWidth : _frame.Width / Scale;
        var canvasH = _overlay.ActualHeight > 0 ? _overlay.ActualHeight : _frame.Height / Scale;
        var placement = CaptureToolbarPlacement.ResolveSizeBadge(
            content.Left,
            content.Top,
            content.Right,
            content.Bottom,
            _sizeLabelPadding,
            badgeW,
            badgeH,
            _locked && !_imageMode ? _toolbarBounds : null,
            canvasW,
            canvasH);
        _sizeLabelPlacement = placement;
        Canvas.SetLeft(_sizeLabel, placement.CenterX - badgeW / 2);
        Canvas.SetTop(_sizeLabel, placement.CenterY - badgeH / 2);
        UpdateSizeLabelVisibility();
    }

    private void UpdateSizeLabelVisibility()
    {
        if (_sizeLabel is null) return;
        var hidden = false;
        if (_sizeLabel.Visibility != Visibility.Visible)
        {
            hidden = true;
        }
        else if (_sizeLabelPlacement is { } placement)
        {
            var isAdjustingSelection = !_locked || _resizeEdges != 0 || _selectionMoveStart is not null;
            var isEditingAnnotation = _strokeStart is not null
                || _erasingVector
                || _moving is not null
                || _resizingAnnotation is not null
                || _text.Visibility == Visibility.Visible;
            var hasActiveAnnotationTool = _locked && _tool != CaptureTool.Select;
            var pointerLocation = _locked && _lastOverlayPointer is { } pt
                ? (pt.X, pt.Y)
                : ((double X, double Y)?)null;
            hidden = CaptureToolbarPlacement.ShouldHideSizeBadge(
                placement,
                isAdjustingSelection,
                isEditingAnnotation,
                hasActiveAnnotationTool,
                isPickingColor: _picking,
                isOcrActive: _ocrActive,
                pointerLocation: pointerLocation);
        }
        if (_sizeLabelHidden == hidden) return;
        _sizeLabelHidden = hidden;
        _sizeLabel.Opacity = hidden ? 0 : 1;
        _sizeLabel.IsHitTestVisible = false;
    }
}
