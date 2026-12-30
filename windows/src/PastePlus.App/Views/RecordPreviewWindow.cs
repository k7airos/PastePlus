using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Native.Clipboard;
using PastePlus.Native.Shell;
using PastePlus.Native.Windowing;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 全历史面板共用的沉浸式记录预览窗（对齐 macOS RecordPreviewWindow + RecordPreviewView + ImageView + TextView）：
/// 无标题栏、无外框底板；图片铺满整窗并随缩放自适应窗口尺寸；文本沿用面板主题表面并按字数收缩；
/// 元信息、缩放/看原文按钮与关闭按钮收纳进鼠标移动时浮现的小浮条。永不抢焦点，按键仍归面板。
/// </summary>
internal sealed class RecordPreviewWindow : Window
{
    private const double ControlStripZone = 56;
    private static readonly TimeSpan ControlsAutoHideDelay = TimeSpan.FromSeconds(1.6);
    private static readonly TimeSpan KeyboardZoomFlashDelay = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan DetailSettleDelay = TimeSpan.FromSeconds(RecordPreviewImagePolicy.SettleDelaySeconds);

    private readonly Grid _root = new();
    private readonly Border _frameBorder;
    private readonly Grid _bodyHost = new();
    private readonly Border _controlsHost;
    private readonly UiTimer _controlsTimer;
    private readonly UiTimer _detailTimer;
    private readonly WindowSlide _slide;
    private readonly nint _hwnd;
    private readonly PastePlus.App.Services.LiveObjects.Token _live = PastePlus.App.Services.LiveObjects.Track("预览");

    private Palette _palette = Palette.Paper;
    private RecordPreviewStageContext? _stage;
    private RecordPreviewContent? _content;
    private RecordPreviewItem? _item;
    private PreviewRect _currentDipFrame;
    private volatile bool _isPresented;
    private volatile bool _isVisible;
    private volatile bool _isYielding;
    private bool _controlsVisible;
    private bool _destroying;

    // ─── 图片状态 ───
    private ScrollViewer? _imageScroller;
    private Grid? _imageCanvas;
    private Image? _imageView;
    private SoftwareBitmapSource? _ownedDetailSource;
    private Image? _fileThumbView;
    private SoftwareBitmapSource? _ownedFileThumbSource;
    private int _contentGeneration;
    private RecordPreviewContent.ImageContent? _currentImage;
    private double _zoom = 1;
    private double _decodedScale;
    private double _requestedScale;
    private CancellationTokenSource? _decodeCts;
    private bool _isPanning;
    private Point _panStart;
    private double _panStartH;
    private double _panStartV;

    // ─── 文本 / Markdown 状态 ───
    private ScrollViewer? _textScroller;
    private readonly List<RichTextBlock> _selectableTexts = [];
    private TextBlock? _zoomPercentText;

    // ─── 回调 ───
    public Action? CloseRequested { get; set; }
    public Action<bool>? ShowSourceToggled { get; set; }
    public Action<string>? CopyTextRequested { get; set; }
    public Action<string>? OpenFileRequested { get; set; }
    public Action<string>? RevealFileRequested { get; set; }

    public RecordPreviewWindow()
    {
        Title = L("PastePlus 预览", "PastePlus Preview");

        _controlsHost = new Border
        {
            Opacity = 0,
            IsHitTestVisible = false,
            Margin = new Thickness(8),
        };
        _frameBorder = new Border
        {
            BorderThickness = new Thickness(1),
            Child = new Grid { Children = { _bodyHost, _controlsHost } },
        };
        _root.Children.Add(_frameBorder);
        AutomationProperties.SetName(_root, L("预览", "Preview"));
        Content = _root;

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        _hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        WindowChrome.HideFromSwitchers(this);
        WindowHelper.PreventActivation(Hwnd);
        WindowHelper.SetCornerPreference(Hwnd, _palette.PanelCorner > 0);
        WindowHelper.UseDarkTitleBar(Hwnd, _palette.IsDark);

        _slide = new WindowSlide(AppWindow, DispatcherQueue);
        _controlsTimer = new UiTimer(DispatcherQueue, ControlsAutoHideDelay, HideControls);
        _detailTimer = new UiTimer(DispatcherQueue, DetailSettleDelay, () => _ = DecodeDetailAsync());

        _root.PointerMoved += OnRootPointerMoved;
        _root.PointerExited += OnRootPointerExited;
        AppWindow.Closing += (_, args) =>
        {
            if (_destroying) return;
            args.Cancel = true;
            CloseRequested?.Invoke();
        };
    }

    internal nint Hwnd => _hwnd;

    /// <summary>线程安全，供非激活低级鼠标钩子判断点击是否落在预览窗内。</summary>
    public bool IsPresented => _isPresented && _isVisible && !_isYielding;

    public bool HasSelectedText =>
        _selectableTexts.Any(rtb => !string.IsNullOrEmpty(rtb.SelectedText));

    public bool ContainsScreenPoint(int x, int y)
    {
        if (!IsPresented) return false;
        return WindowHelper.WindowBounds(_hwnd) is { } r
            && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
    }

    // ───────────── 展示 / 隐藏 / 主题 ─────────────

    public void Present(RecordPreviewItem item, RecordPreviewContent content, RecordPreviewStageContext stage, Palette palette)
    {
        if (_destroying) return;
        CancelDecode();
        ClearContent();
        _item = item;
        _stage = stage;
        _palette = palette;
        _isPanning = false;

        var region = stage.Stage.Region;
        double dipWidth, dipHeight;

        if (content is RecordPreviewContent.ImageContent img)
        {
            var zoom = RecordPreviewImagePolicy.Zoom(img.Width, img.Height, region.Width, region.Height, stage.Scale);
            img = img with { Zoom = zoom };
            content = img;
            _currentImage = img;
            _zoom = zoom.Initial;
            (dipWidth, dipHeight) = RecordPreviewImagePolicy.WindowSize(img.Width, img.Height, zoom.Initial, region.Width, region.Height);
        }
        else if (content is RecordPreviewContent.TextContent txt)
        {
            var maxW = Math.Min(region.Width, RecordPreviewLayout.TextWidth);
            (dipWidth, dipHeight) = MeasureTextContent(txt, maxW, region.Height);
        }
        else if (content is RecordPreviewContent.FilesContent)
        {
            dipWidth = Math.Min(region.Width, 448);
            dipHeight = Math.Min(region.Height, 396);
        }
        else
        {
            dipWidth = Math.Min(region.Width, 320);
            dipHeight = Math.Min(region.Height, 160);
        }

        _content = content;
        var targetDip = stage.Stage.Frame(dipWidth, dipHeight);
        _currentDipFrame = targetDip;
        var targetPhysical = stage.ToPhysical(targetDip);

        ApplySurface(palette, content.IsImage);
        BuildBody(content, targetDip.Width, targetDip.Height, stage.Scale);
        RebuildControls(targetDip.Width, targetDip.Height);

        if (!_isPresented || !_isVisible)
        {
            _slide.Stop();
            _isPresented = true;
            _isVisible = true;
            _isYielding = false;
            TransparentWindow.SetMouseTransparent(Hwnd, false);
            var startDip = Motion.AnimationsEnabled ? stage.Stage.Hidden(targetDip) : targetDip;
            var startPhysical = stage.ToPhysical(startDip);
            AppWindow.MoveAndResize(new RectInt32(startPhysical.X, startPhysical.Y, targetPhysical.Width, targetPhysical.Height));
            _root.Opacity = Motion.AnimationsEnabled ? 0 : 1;
            AppWindow.Show(activateWindow: false);
            WindowHelper.RaiseTopmost(Hwnd);
            if (Motion.AnimationsEnabled)
            {
                _slide.Run(new PointInt32(startPhysical.X, startPhysical.Y), new PointInt32(targetPhysical.X, targetPhysical.Y), TimeSpan.FromMilliseconds(Motion.PanelInMs));
                Motion.To(_root, "Opacity", 1, Motion.PanelInMs / 1000.0);
            }
            else
            {
                _root.Opacity = 1;
            }
        }
        else
        {
            _slide.Stop();
            AppWindow.MoveAndResize(targetPhysical);
            if (!_isYielding)
            {
                _root.Opacity = 1;
                WindowHelper.RaiseTopmost(Hwnd);
            }
        }
    }

    public void HideAnimated(Action? onHidden = null)
    {
        CancelDecode();
        HideControls();
        _slide.Stop();
        _selectableTexts.Clear();
        if (!_isPresented || !_isVisible)
        {
            _isPresented = false;
            _isVisible = false;
            ClearContent();
            onHidden?.Invoke();
            return;
        }
        _isPresented = false;
        _isYielding = false;
        TransparentWindow.SetMouseTransparent(Hwnd, true);
        if (_stage is { } stage && Motion.AnimationsEnabled)
        {
            var start = AppWindow.Position;
            var endRect = stage.ToPhysical(stage.Stage.Hidden(_currentDipFrame));
            Motion.To(_root, "Opacity", 0, Motion.PanelOutMs / 1000.0, Motion.In);
            _slide.Run(start, new PointInt32(endRect.X, endRect.Y), TimeSpan.FromMilliseconds(Motion.PanelOutMs), () =>
            {
                if (_isPresented || _destroying) return;
                _isVisible = false;
                AppWindow.Hide();
                TransparentWindow.SetMouseTransparent(Hwnd, false);
                ClearContent();
                onHidden?.Invoke();
            });
        }
        else
        {
            _isVisible = false;
            AppWindow.Hide();
            TransparentWindow.SetMouseTransparent(Hwnd, false);
            ClearContent();
            onHidden?.Invoke();
        }
    }

    public void SetYielding(bool yielding)
    {
        if (!_isPresented || _isYielding == yielding) return;
        _isYielding = yielding;
        TransparentWindow.SetMouseTransparent(Hwnd, yielding);
        Motion.To(_root, "Opacity", yielding ? 0 : 1, 0.1);
    }

    public void ApplyTheme(Palette palette)
    {
        _palette = palette;
        if (_content is not null)
        {
            ApplySurface(palette, _content.IsImage);
            RebuildControls(_currentDipFrame.Width, _currentDipFrame.Height);
        }
    }

    public void Destroy()
    {
        if (_destroying) return;
        _destroying = true;
        _isPresented = false;
        _isVisible = false;
        CancelDecode();
        _controlsTimer.Dispose();
        _detailTimer.Dispose();
        _slide.Dispose();
        _root.PointerMoved -= OnRootPointerMoved;
        _root.PointerExited -= OnRootPointerExited;
        ClearContent();
        CloseRequested = null;
        ShowSourceToggled = null;
        CopyTextRequested = null;
        OpenFileRequested = null;
        RevealFileRequested = null;
        _stage = null;
        Content = null;
        Close();
    }

    private void ReleaseOwnedImageSources()
    {
        // 先从 Image.Source 解绑再显式释放 SoftwareBitmapSource，防止 WinUI 渲染线程访问已释放的原生表面。
        if (_imageView is not null) _imageView.Source = null;
        if (_fileThumbView is not null) _fileThumbView.Source = null;
        var detail = _ownedDetailSource;
        _ownedDetailSource = null;
        detail?.Dispose();
        var thumb = _ownedFileThumbSource;
        _ownedFileThumbSource = null;
        thumb?.Dispose();
    }

    private void ClearContent()
    {
        _contentGeneration++;
        ReleaseOwnedImageSources();
        _content = null;
        _item = null;
        _currentImage = null;
        _imageScroller = null;
        _imageCanvas = null;
        _imageView = null;
        _fileThumbView = null;
        _textScroller = null;
        _zoomPercentText = null;
        _selectableTexts.Clear();
        _bodyHost.Children.Clear();
        _controlsHost.Child = null;
    }

    private void ApplySurface(Palette palette, bool isImage)
    {
        _root.RequestedTheme = palette.ElementTheme;
        ApplySystemControlTheme(_root, palette);
        WindowHelper.SetCornerPreference(Hwnd, palette.PanelCorner > 0);
        WindowHelper.UseDarkTitleBar(Hwnd, palette.IsDark);

        // 图片铺满整窗不垫亚克力（透明图后面垫 BgElevated 纯色，免得四周露出一圈）；
        // 文本/文件类复用面板同款主题底板（含 5 套形态与不透明度）。
        if (isImage)
        {
            if (SystemBackdrop is not null) SystemBackdrop = null;
            var solid = Palette.OpaqueComposite(palette.BgElevated, palette.BgBase);
            _root.Background = Palette.Brush(solid);
            _frameBorder.Background = Palette.Brush(solid);
        }
        else
        {
            ApplyWindowBackdrop(this, _root, palette, useElevatedRoot: true, manageWindowCorners: true);
            _frameBorder.Background = palette.UsesWindowAcrylic
                ? Palette.Brush(Color.FromArgb(0, 0, 0, 0))
                : Palette.Brush(palette.BgElevated);
        }

        // 圆角形态由 Windows 11 DWM 提供 1px 细框与阴影，不再叠加内框；直角像素/粗野主题保留外框线。
        _frameBorder.CornerRadius = new CornerRadius(palette.PanelCorner > 0 ? 0 : palette.WindowOuterCorner);
        _frameBorder.BorderThickness = new Thickness(palette.PanelCorner > 0 ? 0 : (isImage ? 1 : 2));
        _frameBorder.BorderBrush = Palette.Brush(palette.Border);
    }

    // ───────────── 浮条（元信息 + 缩放/看原文 + 关闭） ─────────────

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPresented || _isYielding) return;
        var pos = e.GetCurrentPoint(_root).Position;
        var side = _stage?.Stage.Side ?? RecordPreviewSide.Above;
        var isOnStrip = side == RecordPreviewSide.Above
            ? pos.Y > _currentDipFrame.Height - ControlStripZone
            : pos.Y < ControlStripZone;
        ShowControls(isOnStrip ? null : ControlsAutoHideDelay);
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e) => HideControls();

    public void ShowControls(TimeSpan? autoHideAfter)
    {
        _controlsTimer.Stop();
        if (!_controlsVisible)
        {
            _controlsVisible = true;
            _controlsHost.IsHitTestVisible = true;
            Motion.To(_controlsHost, "Opacity", 1, 0.12);
        }
        if (autoHideAfter is { } delay)
        {
            _controlsTimer.Interval = delay;
            _controlsTimer.Restart();
        }
    }

    private void HideControls()
    {
        _controlsTimer.Stop();
        if (!_controlsVisible) return;
        _controlsVisible = false;
        _controlsHost.IsHitTestVisible = false;
        Motion.To(_controlsHost, "Opacity", 0, 0.12);
    }

    private void RebuildControls(double width, double height)
    {
        var side = _stage?.Stage.Side ?? RecordPreviewSide.Above;
        var isImage = _content?.IsImage == true;
        // 对齐 macOS RecordPreviewSide.controlsAlignment：放在靠面板不随缩放漂移的一边。
        (_controlsHost.HorizontalAlignment, _controlsHost.VerticalAlignment) = (side, isImage) switch
        {
            (RecordPreviewSide.Above, true) => (HorizontalAlignment.Center, VerticalAlignment.Bottom),
            (RecordPreviewSide.Above, false) => (HorizontalAlignment.Right, VerticalAlignment.Bottom),
            (RecordPreviewSide.Below, true) => (HorizontalAlignment.Center, VerticalAlignment.Top),
            (RecordPreviewSide.Below, false) => (HorizontalAlignment.Right, VerticalAlignment.Top),
            (RecordPreviewSide.Left, _) => (HorizontalAlignment.Right, VerticalAlignment.Top),
            (RecordPreviewSide.Right, true) => (HorizontalAlignment.Left, VerticalAlignment.Top),
            _ => (HorizontalAlignment.Right, VerticalAlignment.Top),
        };

        var isCompact = !isImage && height < RecordPreviewLayout.CompactHeight;
        var infoParts = new[] { _item?.FileName ?? "", _content?.DetailText ?? "", _item?.RelativeAge ?? "" }
            .Where(s => !string.IsNullOrEmpty(s))
            .ToArray();
        var infoText = string.Join(" · ", infoParts);
        var hasActions = _content is RecordPreviewContent.ImageContent or RecordPreviewContent.TextContent { CanFormat: true };

        var available = Math.Max(40, width - 24);
        var showInfo = !isCompact && infoText.Length > 0 && available >= (hasActions ? 360 : 180);
        var showActions = !isCompact && hasActions && available >= (isImage ? 210 : 140);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (showInfo)
        {
            var info = Label(infoText, 11, _palette.TextSecondary, FontWeights.Medium);
            info.VerticalAlignment = VerticalAlignment.Center;
            info.Margin = new Thickness(8, 0, 4, 0);
            info.MaxWidth = Math.Max(80, available - (showActions ? (isImage ? 210 : 140) : 56));
            row.Children.Add(info);
        }

        _zoomPercentText = null;
        if (showActions)
        {
            if (_content is RecordPreviewContent.ImageContent)
            {
                row.Children.Add(ToolbarGhostIconButton(_palette, Icons.Minus, L("缩小（Ctrl+-）", "Zoom Out (Ctrl+-)"), () => ZoomImage(RecordPreviewZoomChange.Smaller)));
                var pct = new TextBlock
                {
                    Text = $"{CurrentZoomPercent()}%",
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    Foreground = Palette.Brush(_palette.TextPrimary),
                    Width = 42,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _zoomPercentText = pct;
                row.Children.Add(pct);
                row.Children.Add(ToolbarGhostIconButton(_palette, Icons.Plus, L("放大（Ctrl++）", "Zoom In (Ctrl++)"), () => ZoomImage(RecordPreviewZoomChange.Larger)));
                row.Children.Add(ToolbarGhostIconButton(_palette, Icons.FitScreen, L("完整显示（Ctrl+0）", "Show Whole Image (Ctrl+0)"), () => ZoomImage(RecordPreviewZoomChange.Fit)));
            }
            else if (_content is RecordPreviewContent.TextContent { CanFormat: true } txt)
            {
                var label = txt.IsFormatted ? L("看原文", "Show Source") : L("看排版", "Show Formatted");
                var toggle = CreateActionPillButton(_palette, label, null, () => ShowSourceToggled?.Invoke(txt.IsFormatted));
                row.Children.Add(toggle);
            }
        }

        row.Children.Add(ToolbarGhostIconButton(_palette, Icons.Close, L("关闭预览（空格）", "Close Preview (Space)"), () => CloseRequested?.Invoke()));

        var capsuleBg = Palette.OpaqueComposite(_palette.BgElevated, _palette.BgBase);
        _controlsHost.Child = new Border
        {
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(_palette.PillCorner),
            Background = Palette.Brush(capsuleBg, 0.94),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    // ───────────── 渲染内容体 ─────────────

    private void BuildBody(RecordPreviewContent content, double dipWidth, double dipHeight, double scale)
    {
        _bodyHost.Children.Clear();
        switch (content)
        {
            case RecordPreviewContent.ImageContent img:
                _bodyHost.Children.Add(BuildImageBody(img, dipWidth, dipHeight, scale));
                break;
            case RecordPreviewContent.TextContent txt:
                _bodyHost.Children.Add(BuildTextBody(txt, dipWidth, dipHeight));
                break;
            case RecordPreviewContent.FilesContent files:
                _bodyHost.Children.Add(BuildFilesBody(files, scale));
                break;
            case RecordPreviewContent.MessageContent msg:
                _bodyHost.Children.Add(BuildMessageBody(msg));
                break;
        }
    }

    // ─── 图片 ───

    private FrameworkElement BuildImageBody(RecordPreviewContent.ImageContent img, double dipWidth, double dipHeight, double scale)
    {
        var displayW = Math.Max(1, img.Width * _zoom);
        var displayH = Math.Max(1, img.Height * _zoom);

        var initialScale = RecordPreviewImagePolicy.DecodeScale(img.Width, img.Height, _zoom, scale);
        var decodeW = Math.Max(32, (int)Math.Ceiling(img.Width * initialScale));
        _decodedScale = initialScale;
        _requestedScale = initialScale;

        _imageView = new Image
        {
            Source = ImageRendering.FromFile(img.Path, decodeW),
            Width = displayW,
            Height = displayH,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_imageView, L("图片预览", "Image Preview"));

        _imageCanvas = new Grid
        {
            MinWidth = dipWidth,
            MinHeight = dipHeight,
            Width = Math.Max(dipWidth, displayW),
            Height = Math.Max(dipHeight, displayH),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _imageView },
        };

        _imageScroller = new ScrollViewer
        {
            Content = _imageCanvas,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ZoomMode = ZoomMode.Disabled,
            Padding = new Thickness(0),
        };

        _imageScroller.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            if (_currentImage is not { } current) return;
            var next = RecordPreviewImagePolicy.DoubleClickZoom(_zoom, current.Zoom);
            ApplyImageZoom(next, flashControls: false);
        };

        _imageScroller.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
        {
            if (!IsControlDown()) return;
            var delta = args.GetCurrentPoint(_imageScroller).Properties.MouseWheelDelta;
            if (delta == 0) return;
            args.Handled = true;
            var factor = Math.Exp((delta / 120.0) * 0.16);
            ApplyImageZoom(_zoom * factor, flashControls: false);
        }), handledEventsToo: true);

        // 拖动平移放大后的图片
        _imageCanvas.PointerPressed += (_, args) =>
        {
            var pt = args.GetCurrentPoint(_imageScroller);
            if (!pt.Properties.IsLeftButtonPressed || _imageScroller is null) return;
            if (_imageScroller.ScrollableWidth <= 1 && _imageScroller.ScrollableHeight <= 1) return;
            _isPanning = true;
            _panStart = pt.Position;
            _panStartH = _imageScroller.HorizontalOffset;
            _panStartV = _imageScroller.VerticalOffset;
            _imageCanvas.CapturePointer(args.Pointer);
        };
        _imageCanvas.PointerMoved += (_, args) =>
        {
            if (!_isPanning || _imageScroller is null) return;
            var pos = args.GetCurrentPoint(_imageScroller).Position;
            var h = Math.Clamp(_panStartH - (pos.X - _panStart.X), 0, _imageScroller.ScrollableWidth);
            var v = Math.Clamp(_panStartV - (pos.Y - _panStart.Y), 0, _imageScroller.ScrollableHeight);
            _imageScroller.ChangeView(h, v, null, disableAnimation: true);
        };
        _imageCanvas.PointerReleased += (_, args) =>
        {
            if (!_isPanning) return;
            _isPanning = false;
            _imageCanvas.ReleasePointerCapture(args.Pointer);
        };
        _imageCanvas.PointerCaptureLost += (_, _) => _isPanning = false;

        if (img.Zoom.IsTall)
        {
            _imageScroller.Loaded += (_, _) => _imageScroller?.ChangeView(null, 0, null, disableAnimation: true);
        }

        return _imageScroller;
    }

    public void ZoomImage(RecordPreviewZoomChange change, bool fromKeyboard = false)
    {
        if (_currentImage is not { } img) return;
        var next = change switch
        {
            RecordPreviewZoomChange.Larger => _zoom * 1.25,
            RecordPreviewZoomChange.Smaller => _zoom / 1.25,
            _ => img.Zoom.Fit,
        };
        ApplyImageZoom(next, flashControls: fromKeyboard);
    }

    private void ApplyImageZoom(double targetZoom, bool flashControls)
    {
        if (_currentImage is not { } img || _stage is not { } stage || _imageView is null || _imageCanvas is null || _imageScroller is null) return;
        var maxZoom = Math.Max(RecordPreviewImagePolicy.MaximumZoom, img.Zoom.Actual * 4);
        var nextZoom = Math.Clamp(targetZoom, img.Zoom.Minimum, maxZoom);
        if (Math.Abs(nextZoom - _zoom) < 0.0001)
        {
            if (flashControls) ShowControls(KeyboardZoomFlashDelay);
            return;
        }

        var prevZoom = _zoom;
        var prevCenterX = (_imageScroller.HorizontalOffset + _currentDipFrame.Width / 2) / Math.Max(0.001, prevZoom);
        var prevCenterY = (_imageScroller.VerticalOffset + _currentDipFrame.Height / 2) / Math.Max(0.001, prevZoom);
        _zoom = nextZoom;

        var region = stage.Stage.Region;
        var (dipW, dipH) = RecordPreviewImagePolicy.WindowSize(img.Width, img.Height, _zoom, region.Width, region.Height);
        var nextDip = stage.Stage.Frame(dipW, dipH);
        _currentDipFrame = nextDip;
        var nextPhysical = stage.ToPhysical(nextDip);

        var displayW = Math.Max(1, img.Width * _zoom);
        var displayH = Math.Max(1, img.Height * _zoom);
        _imageView.Width = displayW;
        _imageView.Height = displayH;
        _imageCanvas.MinWidth = dipW;
        _imageCanvas.MinHeight = dipH;
        _imageCanvas.Width = Math.Max(dipW, displayW);
        _imageCanvas.Height = Math.Max(dipH, displayH);

        _slide.Stop();
        AppWindow.MoveAndResize(nextPhysical);
        RebuildControls(dipW, dipH);
        if (_zoomPercentText is not null) _zoomPercentText.Text = $"{CurrentZoomPercent()}%";
        if (flashControls) ShowControls(KeyboardZoomFlashDelay);

        var targetH = Math.Max(0, prevCenterX * _zoom - dipW / 2);
        var targetV = Math.Max(0, prevCenterY * _zoom - dipH / 2);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_imageScroller is null || _destroying) return;
            _imageScroller.ChangeView(
                Math.Clamp(targetH, 0, _imageScroller.ScrollableWidth),
                Math.Clamp(targetV, 0, _imageScroller.ScrollableHeight),
                null,
                disableAnimation: true);
        });

        ScheduleDetailDecodeIfNeeded();
    }

    private int CurrentZoomPercent()
    {
        var scale = _stage?.Scale ?? 1;
        return (int)Math.Round(_zoom * scale * 100);
    }

    private void ScheduleDetailDecodeIfNeeded()
    {
        if (_currentImage is not { } img || _stage is not { } stage) return;
        var currentDecoded = Math.Max(_decodedScale, _requestedScale);
        if (!RecordPreviewImagePolicy.NeedsMoreDetail(currentDecoded, img.Width, img.Height, _zoom, stage.Scale)) return;
        _detailTimer.Restart();
    }

    private async Task DecodeDetailAsync()
    {
        if (_destroying || _currentImage is not { } img || _stage is not { } stage || _imageView is not { } targetImageView) return;
        var scale = RecordPreviewImagePolicy.DecodeScale(img.Width, img.Height, double.PositiveInfinity, stage.Scale);
        if (scale <= Math.Max(_decodedScale, _requestedScale) * 1.05) return;
        _requestedScale = scale;
        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        var cts = _decodeCts = new CancellationTokenSource();
        var path = img.Path;
        var generation = _contentGeneration;
        var targetW = Math.Max(32, (int)Math.Ceiling(img.Width * scale));
        var targetH = Math.Max(32, (int)Math.Ceiling(img.Height * scale));
        try
        {
            var decoded = await ImageCodec.DecodeScaledBgraAsync(path, targetW, targetH, cts.Token);
            if (_destroying || cts.IsCancellationRequested || decoded is not { } px || _contentGeneration != generation || _currentImage?.Path != path || !ReferenceEquals(_imageView, targetImageView)) return;
            var source = await ImageRendering.FromPixelsAsync(px.Pixels, px.Width, px.Height, premultipliedAlpha: true);
            if (_destroying || cts.IsCancellationRequested || _contentGeneration != generation || _currentImage?.Path != path || !ReferenceEquals(_imageView, targetImageView))
            {
                source.Dispose();
                return;
            }
            _decodedScale = scale;
            var previous = _ownedDetailSource;
            _ownedDetailSource = source;
            targetImageView.Source = source;
            previous?.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn($"预览图高清解码失败：{error.GetType().Name}");
        }
    }

    private void CancelDecode()
    {
        _detailTimer.Stop();
        _decodeCts?.Cancel();
        _decodeCts?.Dispose();
        _decodeCts = null;
        _decodedScale = 0;
        _requestedScale = 0;
    }

    // ─── 文本与 Markdown ───

    private (double Width, double Height) MeasureTextContent(RecordPreviewContent.TextContent txt, double maxWidth, double maxHeight)
    {
        // 超长文本一定撑满可用高度，直接返回最大尺寸避免重排版。
        if (txt.DisplayText.Length > 6000) return (maxWidth, maxHeight);
        var margin = RecordPreviewLayout.TextInset * 2;
        if (txt.IsFormatted && txt.Blocks is { Count: > 0 })
        {
            var probe = BuildMarkdownStack(txt.Blocks, txt.Query, maxWidth - margin, forMeasure: true);
            probe.Measure(new Size(Math.Max(120, maxWidth - margin), double.PositiveInfinity));
            var h = Math.Clamp(Math.Ceiling(probe.DesiredSize.Height + margin + 28), 84, maxHeight);
            return (maxWidth, h);
        }

        var probeBlock = new TextBlock
        {
            Text = txt.DisplayText,
            FontSize = 14,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = Math.Max(120, maxWidth - margin),
        };
        probeBlock.Measure(new Size(Math.Max(120, maxWidth - margin), double.PositiveInfinity));
        var rawHeight = Math.Ceiling(probeBlock.DesiredSize.Height + margin);
        var extraBottom = rawHeight >= RecordPreviewLayout.CompactHeight ? 28 : 0;
        var height = Math.Clamp(rawHeight + extraBottom, 64, maxHeight);
        var extraRight = height < RecordPreviewLayout.CompactHeight ? RecordPreviewLayout.TextInset : 0;
        var width = Math.Clamp(Math.Ceiling(probeBlock.DesiredSize.Width + 16 + margin + extraRight), RecordPreviewLayout.MinimumWidth, maxWidth);
        return (width, height);
    }

    private FrameworkElement BuildTextBody(RecordPreviewContent.TextContent txt, double dipWidth, double dipHeight)
    {
        var columnWidth = Math.Min(RecordPreviewLayout.TextColumnWidth, Math.Max(120, dipWidth - RecordPreviewLayout.TextInset * 2));
        FrameworkElement content;
        FrameworkElement? firstMatchElement = null;

        if (txt.IsFormatted && txt.Blocks is { Count: > 0 } blocks)
        {
            content = BuildMarkdownStack(blocks, txt.Query, columnWidth, forMeasure: false, out firstMatchElement);
        }
        else
        {
            var rtb = BuildPlainRichText(txt.DisplayText, txt.LinkUrl, txt.Matches);
            _selectableTexts.Add(rtb);
            content = rtb;
        }

        var extraBottom = (txt.IsFormatted || dipHeight >= RecordPreviewLayout.CompactHeight) ? 28 : 0;
        var container = new Border
        {
            Padding = new Thickness(
                RecordPreviewLayout.TextInset,
                RecordPreviewLayout.TextInset,
                RecordPreviewLayout.TextInset,
                RecordPreviewLayout.TextInset + extraBottom),
            HorizontalAlignment = HorizontalAlignment.Center,
            Width = dipWidth,
            Child = content,
        };

        _textScroller = new ScrollViewer
        {
            Content = container,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetName(_textScroller, L("文字预览", "Text Preview"));

        if (firstMatchElement is not null)
        {
            var target = firstMatchElement;
            _textScroller.Loaded += (_, _) =>
            {
                if (_textScroller is null || _destroying) return;
                try
                {
                    var pt = target.TransformToVisual(container).TransformPoint(new Point(0, 0));
                    var y = Math.Max(0, pt.Y - dipHeight / 3);
                    _textScroller.ChangeView(null, Math.Min(y, _textScroller.ScrollableHeight), null, disableAnimation: true);
                }
                catch { }
            };
        }
        else if (!txt.IsFormatted && txt.Matches.Count > 0 && txt.DisplayText.Length > 0)
        {
            var matchIndex = txt.Matches[0].Start;
            var totalLen = txt.DisplayText.Length;
            _textScroller.Loaded += (_, _) =>
            {
                if (_textScroller is null || _destroying || _textScroller.ScrollableHeight <= 0) return;
                var ratio = Math.Clamp((double)matchIndex / totalLen, 0, 1);
                var y = Math.Max(0, ratio * (_textScroller.ExtentHeight) - dipHeight / 3);
                _textScroller.ChangeView(null, Math.Min(y, _textScroller.ScrollableHeight), null, disableAnimation: true);
            };
        }

        return _textScroller;
    }

    private RichTextBlock BuildPlainRichText(string text, string? linkUrl, IReadOnlyList<TextMatchRange> matches)
    {
        var rtb = new RichTextBlock
        {
            FontSize = 14,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = Palette.Brush(_palette.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            SelectionHighlightColor = Palette.Brush(_palette.Accent),
        };
        var paragraph = new Paragraph();
        if (!string.IsNullOrEmpty(linkUrl) && Uri.TryCreate(linkUrl, UriKind.Absolute, out var uri) && IsSafeUri(uri))
        {
            var idx = text.IndexOf(linkUrl, StringComparison.Ordinal);
            if (idx >= 0)
            {
                if (idx > 0) paragraph.Inlines.Add(new Run { Text = text[..idx] });
                var link = new Hyperlink { Foreground = Palette.Brush(_palette.Accent) };
                link.Inlines.Add(new Run { Text = linkUrl });
                link.Click += (_, _) => _ = Launcher.LaunchUriAsync(uri);
                paragraph.Inlines.Add(link);
                var after = idx + linkUrl.Length;
                if (after < text.Length) paragraph.Inlines.Add(new Run { Text = text[after..] });
            }
            else
            {
                paragraph.Inlines.Add(new Run { Text = text });
            }
        }
        else
        {
            paragraph.Inlines.Add(new Run { Text = text });
        }
        rtb.Blocks.Add(paragraph);
        ApplySearchHighlight(rtb, matches);
        return rtb;
    }

    private StackPanel BuildMarkdownStack(IReadOnlyList<MarkdownBlock> blocks, string query, double columnWidth, bool forMeasure) =>
        BuildMarkdownStack(blocks, query, columnWidth, forMeasure, out _);

    private StackPanel BuildMarkdownStack(IReadOnlyList<MarkdownBlock> blocks, string query, double columnWidth, bool forMeasure, out FrameworkElement? firstMatchElement)
    {
        firstMatchElement = null;
        var stack = new StackPanel { Spacing = 8, MaxWidth = columnWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
        var codeFill = Palette.Brush(_palette.TextPrimary, 0.06);
        var lineColor = Palette.Brush(_palette.TextPrimary, 0.16);
        var mono = new FontFamily("Cascadia Mono, Consolas");

        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            FrameworkElement element;
            bool blockHasMatch = false;

            switch (block)
            {
                case MarkdownBlock.Heading heading:
                {
                    var size = heading.Level switch { 1 => 22.0, 2 => 18.0, 3 => 16.0, _ => 14.0 };
                    var rtb = BuildInlineRichText(heading.Inlines, size, size + 8, FontWeights.SemiBold, _palette.TextPrimary, query, forMeasure, out blockHasMatch);
                    rtb.Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 2);
                    element = WrapQuote(rtb, heading.QuoteDepth, lineColor);
                    break;
                }
                case MarkdownBlock.CodeBlock code:
                {
                    var folded = RecordPreviewText.FoldLongLines(code.Code);
                    var rtb = new RichTextBlock
                    {
                        FontSize = 13,
                        LineHeight = 20,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        FontFamily = mono,
                        Foreground = Palette.Brush(_palette.TextPrimary),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = !forMeasure,
                        SelectionHighlightColor = Palette.Brush(_palette.Accent),
                    };
                    var p = new Paragraph();
                    p.Inlines.Add(new Run { Text = folded });
                    rtb.Blocks.Add(p);
                    var matches = RecordPreviewText.Matches(query, folded);
                    if (matches.Count > 0)
                    {
                        blockHasMatch = true;
                        ApplySearchHighlight(rtb, matches);
                    }
                    if (!forMeasure) _selectableTexts.Add(rtb);
                    var box = new Border
                    {
                        Background = codeFill,
                        CornerRadius = new CornerRadius(_palette.MediaCorner),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 2, 0, 4),
                        Child = rtb,
                    };
                    element = WrapQuote(box, code.QuoteDepth, lineColor);
                    break;
                }
                case MarkdownBlock.ThematicBreak rule:
                {
                    var line = new Border { Height = 1, Background = lineColor, Margin = new Thickness(0, 6, 0, 6) };
                    element = WrapQuote(line, rule.QuoteDepth, lineColor);
                    break;
                }
                case MarkdownBlock.ListItem item:
                {
                    var row = new Grid { ColumnSpacing = 6, Margin = new Thickness(item.IndentLevel * 18, 0, 0, 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var marker = new TextBlock
                    {
                        Text = item.Marker,
                        FontSize = 14,
                        LineHeight = 22,
                        Foreground = Palette.Brush(_palette.TextMuted),
                        HorizontalAlignment = HorizontalAlignment.Right,
                    };
                    var body = BuildInlineRichText(item.Inlines, 14, 22, FontWeights.Normal, item.QuoteDepth > 0 ? _palette.TextMuted : _palette.TextPrimary, query, forMeasure, out blockHasMatch);
                    Grid.SetColumn(body, 1);
                    row.Children.Add(marker);
                    row.Children.Add(body);
                    element = WrapQuote(row, item.QuoteDepth, lineColor);
                    break;
                }
                case MarkdownBlock.Table table:
                {
                    element = WrapQuote(BuildMarkdownTable(table, columnWidth - table.QuoteDepth * 16, query, codeFill, lineColor, forMeasure, out blockHasMatch), table.QuoteDepth, lineColor);
                    break;
                }
                case MarkdownBlock.Paragraph para:
                {
                    var rtb = BuildInlineRichText(para.Inlines, 14, 22, FontWeights.Normal, para.QuoteDepth > 0 ? _palette.TextMuted : _palette.TextPrimary, query, forMeasure, out blockHasMatch);
                    element = WrapQuote(rtb, para.QuoteDepth, lineColor);
                    break;
                }
                default:
                    continue;
            }

            if (blockHasMatch && firstMatchElement is null) firstMatchElement = element;
            stack.Children.Add(element);
        }

        return stack;
    }

    private FrameworkElement WrapQuote(FrameworkElement child, int quoteDepth, Brush lineColor)
    {
        if (quoteDepth <= 0) return child;
        var current = child;
        for (var d = 0; d < quoteDepth; d++)
        {
            current = new Border
            {
                BorderBrush = lineColor,
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(12, 1, 0, 1),
                Child = current,
            };
        }
        return current;
    }

    private FrameworkElement BuildMarkdownTable(
        MarkdownBlock.Table table,
        double availableWidth,
        string query,
        Brush headerFill,
        Brush lineColor,
        bool forMeasure,
        out bool hasMatch)
    {
        hasMatch = false;
        var cols = Math.Max(table.Headers.Count, table.Rows.Count > 0 ? table.Rows.Max(r => r.Count) : 0);
        if (cols <= 0) return new Grid();

        // 超过 5 列或单列平均不足 96 DIP 时按「列名：内容」展开（对齐 macOS appendList）。
        var useList = cols > 5 || availableWidth / cols < 96;
        if (useList)
        {
            var list = new StackPanel { Spacing = 4, Margin = new Thickness(0, 2, 0, 4) };
            foreach (var row in table.Rows)
            {
                var card = new StackPanel { Spacing = 2, Padding = new Thickness(8, 6, 8, 8) };
                for (var c = 0; c < Math.Min(cols, row.Count); c++)
                {
                    var headerLabel = c < table.Headers.Count ? string.Concat(table.Headers[c].Select(x => x.Text)) : "";
                    var lineInlines = new List<MarkdownInline>();
                    if (headerLabel.Length > 0) lineInlines.Add(new MarkdownInline(MarkdownInlineKind.Text, headerLabel + L("：", ": "), Bold: true));
                    lineInlines.AddRange(row[c]);
                    var rtb = BuildInlineRichText(lineInlines, 13, 20, FontWeights.Normal, _palette.TextPrimary, query, forMeasure, out var matched);
                    hasMatch |= matched;
                    card.Children.Add(rtb);
                }
                list.Children.Add(new Border
                {
                    BorderBrush = lineColor,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = card,
                });
            }
            return list;
        }

        var grid = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        for (var c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var totalRows = 1 + table.Rows.Count;
        for (var r = 0; r < totalRows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 表头底色 + 每行底线
        var headerBg = new Border { Background = headerFill, BorderBrush = lineColor, BorderThickness = new Thickness(0, 0, 0, 1) };
        Grid.SetColumnSpan(headerBg, cols);
        grid.Children.Add(headerBg);

        for (var c = 0; c < cols; c++)
        {
            var inlines = c < table.Headers.Count ? table.Headers[c] : [];
            var cell = BuildInlineRichText(inlines, 13, 20, FontWeights.SemiBold, _palette.TextPrimary, query, forMeasure, out var matched);
            hasMatch |= matched;
            cell.Margin = new Thickness(8, 5, 8, 5);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var rowBg = new Border { BorderBrush = lineColor, BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetRow(rowBg, r + 1);
            Grid.SetColumnSpan(rowBg, cols);
            grid.Children.Add(rowBg);

            var row = table.Rows[r];
            for (var c = 0; c < cols; c++)
            {
                var inlines = c < row.Count ? row[c] : [];
                var cell = BuildInlineRichText(inlines, 13, 20, FontWeights.Normal, _palette.TextPrimary, query, forMeasure, out var matched);
                hasMatch |= matched;
                cell.Margin = new Thickness(8, 5, 8, 5);
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        return grid;
    }

    private RichTextBlock BuildInlineRichText(
        IReadOnlyList<MarkdownInline> inlines,
        double fontSize,
        double lineHeight,
        FontWeight baseWeight,
        Color baseColor,
        string query,
        bool forMeasure,
        out bool hasMatch)
    {
        var rtb = new RichTextBlock
        {
            FontSize = fontSize,
            LineHeight = lineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            FontWeight = baseWeight,
            Foreground = Palette.Brush(baseColor),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = !forMeasure,
            SelectionHighlightColor = Palette.Brush(_palette.Accent),
        };
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var paragraph = new Paragraph();
        var plainBuilder = new System.Text.StringBuilder();

        foreach (var inline in inlines)
        {
            switch (inline.Kind)
            {
                case MarkdownInlineKind.LineBreak:
                    paragraph.Inlines.Add(new LineBreak());
                    plainBuilder.Append('\n');
                    break;

                case MarkdownInlineKind.Code:
                {
                    var text = inline.Text;
                    var run = new Run
                    {
                        Text = text,
                        FontFamily = mono,
                        FontSize = Math.Max(11, fontSize - 1),
                        Foreground = Palette.Brush(_palette.AccentSecondary),
                    };
                    paragraph.Inlines.Add(run);
                    plainBuilder.Append(text);
                    break;
                }

                case MarkdownInlineKind.ImagePlaceholder:
                {
                    var label = string.IsNullOrEmpty(inline.Text)
                        ? L("[图片]", "[Image]")
                        : L($"[图片：{inline.Text}]", $"[Image: {inline.Text}]");
                    paragraph.Inlines.Add(new Run { Text = label, Foreground = Palette.Brush(_palette.TextMuted) });
                    plainBuilder.Append(label);
                    break;
                }

                case MarkdownInlineKind.Link:
                {
                    var text = inline.Text;
                    if (!string.IsNullOrEmpty(inline.Url) && Uri.TryCreate(inline.Url, UriKind.Absolute, out var uri) && IsSafeUri(uri))
                    {
                        var link = new Hyperlink { Foreground = Palette.Brush(_palette.Accent) };
                        var run = new Run { Text = text };
                        if (inline.Bold) run.FontWeight = FontWeights.SemiBold;
                        if (inline.Italic) run.FontStyle = FontStyle.Italic;
                        if (inline.Strikethrough) run.TextDecorations = TextDecorations.Strikethrough;
                        link.Inlines.Add(run);
                        link.Click += (_, _) => _ = Launcher.LaunchUriAsync(uri);
                        paragraph.Inlines.Add(link);
                    }
                    else
                    {
                        paragraph.Inlines.Add(new Run { Text = text, Foreground = Palette.Brush(_palette.Accent) });
                    }
                    plainBuilder.Append(text);
                    break;
                }

                default:
                {
                    var run = new Run { Text = inline.Text };
                    if (inline.Bold) run.FontWeight = FontWeights.SemiBold;
                    if (inline.Italic) run.FontStyle = FontStyle.Italic;
                    if (inline.Strikethrough) run.TextDecorations = TextDecorations.Strikethrough;
                    paragraph.Inlines.Add(run);
                    plainBuilder.Append(inline.Text);
                    break;
                }
            }
        }

        rtb.Blocks.Add(paragraph);
        var matches = RecordPreviewText.Matches(query, plainBuilder.ToString());
        hasMatch = matches.Count > 0;
        if (hasMatch) ApplySearchHighlight(rtb, matches);
        if (!forMeasure) _selectableTexts.Add(rtb);
        return rtb;
    }

    private void ApplySearchHighlight(RichTextBlock rtb, IReadOnlyList<TextMatchRange> matches)
    {
        if (matches.Count == 0) return;
        var highlighter = new TextHighlighter
        {
            Background = Palette.Brush(_palette.Warning, 0.35),
            Foreground = Palette.Brush(_palette.TextPrimary),
        };
        foreach (var m in matches)
        {
            highlighter.Ranges.Add(new TextRange(m.Start, m.Length));
        }
        rtb.TextHighlighters.Add(highlighter);
    }

    // ─── 文件与提示 ───

    private FrameworkElement BuildFilesBody(RecordPreviewContent.FilesContent files, double scale)
    {
        var placeholder = Glyph(Icons.Document, 28, _palette.TextMuted);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        var thumbImage = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        _fileThumbView = thumbImage;
        var thumbBox = new Grid { Width = 240, Height = 180, HorizontalAlignment = HorizontalAlignment.Center, Children = { placeholder, thumbImage } };

        if (files.Paths.Length > 0 && files.Summary.FirstExists)
        {
            var firstPath = files.Paths[0];
            _ = LoadFileThumbAsync(firstPath, (int)Math.Ceiling(240 * scale), thumbImage, placeholder, _contentGeneration);
        }

        var pathList = new StackPanel { Spacing = 4, Width = 380, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var path in files.Paths.Take(12))
        {
            var label = Label(SettingsLayout.MiddleTruncate(path, 52), 12, _palette.TextSecondary);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            pathList.Children.Add(label);
        }
        if (files.Paths.Length > 12)
        {
            var more = Label(L($"还有 {files.Paths.Length - 12} 个", $"{files.Paths.Length - 12} more"), 11, _palette.TextMuted);
            more.HorizontalAlignment = HorizontalAlignment.Center;
            pathList.Children.Add(more);
        }

        var stack = new StackPanel
        {
            Spacing = 16,
            Padding = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { thumbBox, pathList },
        };

        if (files.Summary.FirstExists && files.Paths.Length > 0)
        {
            var firstPath = files.Paths[0];
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            buttons.Children.Add(ActionPillButton(_palette, L("在资源管理器中显示", "Show in Explorer"), null, () => RevealFileRequested?.Invoke(firstPath)));
            if (files.Paths.Length == 1)
            {
                buttons.Children.Add(ActionPillButton(_palette, L("打开", "Open"), null, () => OpenFileRequested?.Invoke(firstPath), prominent: true));
            }
            stack.Children.Add(buttons);
        }
        else
        {
            var missing = Label(files.Summary.TypeTitle, 13, _palette.Warning, FontWeights.Medium);
            missing.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(missing);
        }

        return stack;
    }

    private async Task LoadFileThumbAsync(string path, int pixelSide, Image image, FrameworkElement placeholder, int generation)
    {
        try
        {
            var thumb = await FileThumbnails.GetAsync(path, pixelSide);
            if (_destroying || thumb is null || _contentGeneration != generation || _content is not RecordPreviewContent.FilesContent files || files.Paths.FirstOrDefault() != path || !ReferenceEquals(_fileThumbView, image)) return;
            var source = await ImageRendering.FromPixelsAsync(thumb.Pixels, thumb.Width, thumb.Height, premultipliedAlpha: true);
            if (_destroying || _contentGeneration != generation || _content is not RecordPreviewContent.FilesContent latest || latest.Paths.FirstOrDefault() != path || !ReferenceEquals(_fileThumbView, image))
            {
                source.Dispose();
                return;
            }
            var previous = _ownedFileThumbSource;
            _ownedFileThumbSource = source;
            image.Source = source;
            previous?.Dispose();
            image.Visibility = Visibility.Visible;
            placeholder.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    private FrameworkElement BuildMessageBody(RecordPreviewContent.MessageContent msg)
    {
        var icon = Glyph(msg.Glyph, 24, _palette.TextMuted);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var text = Label(msg.Text, 13, _palette.TextMuted);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.TextWrapping = TextWrapping.Wrap;
        text.TextAlignment = TextAlignment.Center;
        return new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, text },
        };
    }

    // ───────────── 滚动与选区复制 ─────────────

    public void Scroll(RecordPreviewScrollStep step)
    {
        var scroller = _imageScroller ?? _textScroller;
        if (scroller is null) return;
        var page = Math.Max(60, scroller.ViewportHeight);
        const double line = 60;
        var delta = step switch
        {
            RecordPreviewScrollStep.LineUp => -line,
            RecordPreviewScrollStep.LineDown => line,
            RecordPreviewScrollStep.PageUp => -(page - line),
            _ => page - line,
        };
        var next = Math.Clamp(scroller.VerticalOffset + delta, 0, scroller.ScrollableHeight);
        scroller.ChangeView(null, next, null, disableAnimation: !Motion.AnimationsEnabled);
    }

    public void CopySelection()
    {
        var selected = _selectableTexts.Select(rtb => rtb.SelectedText).FirstOrDefault(s => !string.IsNullOrEmpty(s));
        if (string.IsNullOrEmpty(selected)) return;
        CopyTextRequested?.Invoke(RecordPreviewText.UnfoldForCopy(selected));
    }

    private static bool IsSafeUri(Uri uri) =>
        uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
        || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
        || uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase);

    private static bool IsControlDown() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
}
