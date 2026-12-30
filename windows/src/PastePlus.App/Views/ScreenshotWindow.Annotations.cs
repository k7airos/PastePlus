using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Presentation;
using PastePlus.Native.Windowing;
using Windows.Foundation;

namespace PastePlus.App.Views;

internal sealed partial class ScreenshotWindow
{
    private readonly CaptureTextFocusState _textFocus = new();
    private CaptureAnnotation? _editing;
    private int? _textNumber;
    private uint _textColor;
    private bool _composing;
    private bool _updatingTextLayout;
    private TextBlock? _textPrefix;
    private Canvas? _selectedLayer;

    /// <summary>仅打开编辑器时填充文字；组词期间不回写内容、颜色或字号。</summary>
    private void BeginText(CapturePoint point, CaptureAnnotation? annotation = null, bool fromPointer = false)
    {
        // 双击已有文字进入再编辑前，第二次 PointerPressed 可能已建立移动态与指针捕获；
        // 必须先清掉并释放捕获，防止随后到达的 PointerReleased 改动位置或打断聚焦。
        _moving = null;
        _movePreview = null;
        _resizingAnnotation = null;
        _resizingAnnotationEdges = 0;
        _resizeAnnotationPreview = null;
        _strokeStart = null;
        _draft = null;
        _erasingVector = false;
        _erasedIds.Clear();
        _overlay.ReleasePointerCaptures();
        SetToolbarDimmed(false);

        if (annotation is not null && _tool != CaptureTool.Text)
        {
            _tool = CaptureTool.Text;
            _picking = false;
            _loupe.Visibility = Visibility.Collapsed;
            RefreshToolButtons();
            BuildOptions();
        }

        _composing = false;
        _discardArmedText = null;
        _editing = annotation;
        _selectedId = annotation?.Id;
        _textStart = point;
        _textNumber = annotation is null ? (_numbered ? _document.NextNumber : null) : annotation.SequenceNumber;
        _textColor = annotation?.Color ?? _color;
        _text.FontSize = annotation is null ? _textSize : annotation.Size / Scale;
        _text.FontWeight = FontWeights.SemiBold;
        _text.Foreground = Palette.Brush(Palette.AnnotationColor(_textColor));
        _text.Text = annotation?.Text ?? "";
        _text.Visibility = Visibility.Visible;
        UpdateTextLayout();
        UpdateSizeLabelVisibility();
        Redraw();

        var generation = _textFocus.Begin(_text.Text.Length, awaitPointerRelease: fromPointer);
        EnsureTextFocus(generation, fromPostDispatch: false);
    }

    private void EnsureTextFocus(int generation, bool fromPostDispatch)
    {
        var step = _textFocus.Evaluate(
            generation,
            isClosing: _closing,
            isVisible: _text.Visibility == Visibility.Visible,
            isLoaded: _text.IsLoaded,
            isCurrentlyFocused: IsTextFocused(),
            fromPostDispatch: fromPostDispatch);

        switch (step.Action)
        {
            case CaptureTextFocusAction.None:
                return;
            case CaptureTextFocusAction.WaitForLoad:
                if (step.ShouldScheduleFollowUp) ScheduleTextFocusFollowUp(generation, DispatcherQueuePriority.Normal);
                return;
            case CaptureTextFocusAction.AlreadyFocused:
                if (step.ShouldPlaceCaret) PlaceTextCaret(step.CaretPosition);
                // 同步首帧看似仍在焦点内（例如同帧 CommitText→BeginText 发生 Visible→Collapsed→Visible）时，
                // 仍通过 Low 优先级在 XAML 完成本轮布局与延迟失焦清理后再核验一次。
                if (step.ShouldScheduleFollowUp) ScheduleTextFocusFollowUp(generation, DispatcherQueuePriority.Low);
                return;
            case CaptureTextFocusAction.Focus:
                break;
        }

        EnsureForegroundForTextInput();
        // TextBox 刚从 Collapsed 切到 Visible 时，首帧尚未实例化模板或完成布局，
        // 同步强制应用模板与布局后再请求焦点，并按状态机结果决定是否做 post-dispatch 核验/重试。
        _overlay.UpdateLayout();
        _text.ApplyTemplate();
        _text.UpdateLayout();
        var succeeded = _text.Focus(FocusState.Programmatic) || IsTextFocused();
        var (shouldPlaceCaret, caretPosition, shouldScheduleFollowUp) = _textFocus.RecordAttempt(generation, succeeded, fromPostDispatch);
        if (shouldPlaceCaret) PlaceTextCaret(caretPosition);
        if (shouldScheduleFollowUp)
            ScheduleTextFocusFollowUp(generation, succeeded || fromPostDispatch ? DispatcherQueuePriority.Low : DispatcherQueuePriority.Normal);
    }

    private void ScheduleTextFocusFollowUp(int generation, DispatcherQueuePriority priority)
    {
        if (_closing) return;
        DispatcherQueue.TryEnqueue(priority, () => EnsureTextFocus(generation, fromPostDispatch: true));
    }

    private void EnsureForegroundForTextInput()
    {
        if (_closing) return;
        Activate();
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        if (hwnd != 0 && !WindowHelper.IsForeground(hwnd)) WindowHelper.BringToForeground(hwnd);
    }

    private void PlaceTextCaret(int position)
    {
        if (_closing || _text.Visibility != Visibility.Visible || _composing) return;
        _text.Select(Math.Clamp(position, 0, _text.Text.Length), 0);
    }

    private void OnTextGotFocus()
    {
        var (shouldPlaceCaret, caretPosition) = _textFocus.NotifyGotFocus();
        if (shouldPlaceCaret) PlaceTextCaret(caretPosition);
    }

    private void OnTextLostFocus()
    {
        if (_closing || _text.Visibility != Visibility.Visible || !_textFocus.IsStabilizing) return;
        var generation = _textFocus.Generation;
        // LostFocus 触发时 FocusManager 可能正处于过渡态，延后到 Low 优先级检查是否意外落回画布/置空。
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_closing || _text.Visibility != Visibility.Visible || generation != _textFocus.Generation) return;
            var focusLostToCanvas = !IsTextFocused() && IsFocusOnOverlayOrNone();
            if (_textFocus.NotifyUnexpectedFocusLoss(focusLostToCanvas))
                EnsureTextFocus(generation, fromPostDispatch: true);
        });
    }

    private void OnTextPointerReleased()
    {
        if (_closing || _text.Visibility != Visibility.Visible) return;
        var generation = _textFocus.Generation;
        // 指针抬起后的 XAML 焦点变更可能晚一拍生效，延后到 Low 优先级再判断是否被画布抢走焦点。
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_closing || _text.Visibility != Visibility.Visible || generation != _textFocus.Generation) return;
            var focusLostToCanvas = !IsTextFocused() && IsFocusOnOverlayOrNone();
            if (_textFocus.NotifyPointerReleased(focusLostToCanvas))
                EnsureTextFocus(generation, fromPostDispatch: true);
        });
    }

    private bool IsTextFocused()
    {
        if (_root.XamlRoot is not { } xamlRoot) return false;
        return FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused && IsElementOrDescendant(focused, _text);
    }

    private bool IsFocusOnOverlayOrNone()
    {
        if (_root.XamlRoot is not { } xamlRoot) return true;
        var focused = FocusManager.GetFocusedElement(xamlRoot);
        if (focused is null || ReferenceEquals(focused, _overlay)) return true;
        // WinUI 3 在 Window.Content 外层自动包裹内部 RootScrollViewer（UIA 表现为 ControlType.Pane）；
        // 失焦或指针抬起链路把焦点落回 _root 或其任意祖先（含 RootScrollViewer / _imageScroller）时均视为落回画布。
        return focused is DependencyObject element && IsElementOrDescendant(_root, element);
    }

    private static bool IsElementOrDescendant(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private void UpdateTextLayout()
    {
        if (_closing || _text.Visibility != Visibility.Visible || _composing || _updatingTextLayout) return;
        _updatingTextLayout = true;
        try
        {
            var width = _region.Width / Scale;
            var height = _region.Height / Scale;
            var bounds = CaptureTextLayout.Bounds(_text.Text, _textNumber, _text.FontSize,
                new CapturePoint(_textStart.X * width, _textStart.Y * height), width, height, editing: true);
            var prefixWidth = 0.0;
            if (_textNumber is { } number)
            {
                _textPrefix ??= new TextBlock { IsHitTestVisible = false };
                if (!_overlay.Children.Contains(_textPrefix)) _overlay.Children.Add(_textPrefix);
                _textPrefix.Text = CaptureAnnotation.SequenceLabel(number) + " ";
                _textPrefix.FontSize = _text.FontSize;
                _textPrefix.FontWeight = FontWeights.SemiBold;
                _textPrefix.Foreground = _text.Foreground;
                _textPrefix.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                prefixWidth = _textPrefix.DesiredSize.Width;
                _textPrefix.Visibility = Visibility.Visible;
                Canvas.SetLeft(_textPrefix, _region.X / Scale + bounds.X);
                Canvas.SetTop(_textPrefix, _region.Y / Scale + bounds.Y);
            }
            else if (_textPrefix is not null) _textPrefix.Visibility = Visibility.Collapsed;
            _text.Width = Math.Min(width, bounds.Width + CaptureTextBounds.HorizontalPadding * 2);
            _text.Height = Math.Min(height, bounds.Height + CaptureTextBounds.VerticalPadding * 2);
            _text.Padding = new Thickness(CaptureTextBounds.HorizontalPadding + prefixWidth, CaptureTextBounds.VerticalPadding,
                CaptureTextBounds.HorizontalPadding, CaptureTextBounds.VerticalPadding);
            Canvas.SetLeft(_text, _region.X / Scale + bounds.X - CaptureTextBounds.HorizontalPadding);
            Canvas.SetTop(_text, _region.Y / Scale + bounds.Y - CaptureTextBounds.VerticalPadding);
        }
        finally { _updatingTextLayout = false; }
    }

    /// <summary>超出高度时保留输入；整个编辑只写入一次撤销记录。</summary>
    private bool CommitText(bool focus = false)
    {
        if (_text.Visibility != Visibility.Visible) return true;
        if (_composing) return false;
        var content = _text.Text.Trim();
        if (content.Length == 0) { CancelText(focus: focus); return true; }
        var width = _region.Width / Scale;
        var height = _region.Height / Scale;
        var bounds = CaptureTextLayout.Bounds(content, _textNumber, _text.FontSize,
            new CapturePoint(_textStart.X * width, _textStart.Y * height), width, height, editing: false);
        if (!bounds.Fits(width, height))
        {
            _hint.Text = L("文字超出截图范围，请缩小字号或减少内容。", "Text exceeds the screenshot bounds. Reduce font size or shorten the text.");
            return false;
        }
        var annotation = new CaptureAnnotation(CaptureTool.Text, new(bounds.X / width, bounds.Y / height),
            new((bounds.X + bounds.Width) / width, (bounds.Y + bounds.Height) / height), _textColor, _text.FontSize * Scale, content, _textNumber);
        var editing = _editing;
        _textFocus.Cancel();
        _discardArmedText = null;
        _editing = null;
        _text.Visibility = Visibility.Collapsed;
        if (_textPrefix is not null) _textPrefix.Visibility = Visibility.Collapsed;
        if (editing is null) _document.Add(annotation);
        else { annotation = annotation with { Id = editing.Id }; _document.Replace(annotation); }
        _selectedId = annotation.Id;
        _text.Text = "";
        ShowSelection();
        UpdateSizeLabelVisibility();
        Redraw();
        if (focus) _overlay.Focus(FocusState.Programmatic);
        return true;
    }

    private void CancelText(bool focus = true)
    {
        _textFocus.Cancel();
        _composing = false;
        _discardArmedText = null;
        _editing = null;
        _text.Visibility = Visibility.Collapsed;
        if (_textPrefix is not null) _textPrefix.Visibility = Visibility.Collapsed;
        _text.Text = "";
        UpdateSizeLabelVisibility();
        Redraw();
        if (focus) _overlay.Focus(FocusState.Programmatic);
    }

    private Border BuildSequenceBadgeElement(CaptureAnnotation annotation, CaptureSequenceBadge badge, double scale)
    {
        var radius = badge.Radius / scale;
        var color = Palette.AnnotationColor(annotation.Color);
        var darkLabel = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255 > 0.7;
        return new Border
        {
            Width = radius * 2,
            Height = radius * 2,
            CornerRadius = new CornerRadius(radius),
            Background = Palette.Brush(color),
            UseLayoutRounding = false,
            Child = new TextBlock
            {
                Text = annotation.SequenceNumber!.Value.ToString(),
                FontSize = badge.FontSize / scale,
                FontWeight = FontWeights.Bold,
                Foreground = Palette.Brush(Palette.AnnotationColor(darkLabel ? 0x000000u : 0xFFFFFFu)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private Border BuildStepStampElement(CaptureAnnotation annotation, double scale)
    {
        var radius = annotation.StepStampRadius() / scale;
        var color = Palette.AnnotationColor(annotation.Color);
        var darkLabel = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255 > 0.7;
        return new Border
        {
            Width = radius * 2,
            Height = radius * 2,
            CornerRadius = new CornerRadius(radius),
            Background = Palette.Brush(color),
            BorderBrush = Palette.Brush(darkLabel ? Windows.UI.Color.FromArgb(200, 0, 0, 0) : Windows.UI.Color.FromArgb(230, 255, 255, 255)),
            BorderThickness = new Thickness(1.5),
            UseLayoutRounding = false,
            Child = new TextBlock
            {
                Text = (annotation.SequenceNumber ?? 1).ToString(),
                FontSize = Math.Max(10, radius * 1.15),
                FontWeight = FontWeights.Bold,
                Foreground = Palette.Brush(Palette.AnnotationColor(darkLabel ? 0x000000u : 0xFFFFFFu)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private void DrawBadge(CaptureAnnotation annotation, Canvas layer)
    {
        var badge = CaptureSequenceBadge.For(annotation, _region.Width, _region.Height);
        var radius = badge.Radius / Scale;
        var circle = BuildSequenceBadgeElement(annotation, badge, Scale);
        Canvas.SetLeft(circle, badge.CenterX / Scale - radius);
        Canvas.SetTop(circle, badge.CenterY / Scale - radius);
        layer.Children.Add(circle);
    }

    /// <summary>仅单击已有标注时呼吸一次，新建、文字提交和导出不显示额外选框。</summary>
    private void PulseSelected()
    {
        if (_closing) return;
        Redraw();
        if (_selectedLayer is null || !Motion.AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(_selectedLayer);
        var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0, 1);
        pulse.InsertKeyFrame(0.5f, 0.7f);
        pulse.InsertKeyFrame(1, 1);
        pulse.Duration = TimeSpan.FromMilliseconds(240);
        visual.StartAnimation("Opacity", pulse);
    }
}
