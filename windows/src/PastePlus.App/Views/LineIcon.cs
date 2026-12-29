using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using WinRT;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace PastePlus.App.Views;

/// <summary>
/// 与 mac 同一套 Lucide 线性图标。系统图标字体的字形会撑满字号、粗细也不一致，
/// 和 mac 用同样的尺寸时看着大一圈；要和 mac 对齐的地方（设置侧栏、截图工具栏）用它。
/// </summary>
internal sealed partial class LineIcon : Grid
{
    private const double Canvas = 24;
    private readonly Path _path;

    public LineIcon(string data, double size, Brush brush)
    {
        (Width, Height) = (size, size);
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        IsHitTestVisible = false;
        _path = XamlReader.Load($"<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Data=\"{data}\"/>").As<Path>();
        _path.Data.Transform = new ScaleTransform { ScaleX = size / Canvas, ScaleY = size / Canvas };
        _path.StrokeThickness = 2 * size / Canvas;
        _path.StrokeStartLineCap = _path.StrokeEndLineCap = PenLineCap.Round;
        _path.StrokeLineJoin = PenLineJoin.Round;
        _path.Stroke = brush;
        Children.Add(_path);
    }

    public Brush Foreground
    {
        get => _path.Stroke;
        set => _path.Stroke = value;
    }
}

/// <summary>Lucide 1.48.0 的路径，24×24 画布、线宽 2（ISC 许可，见 Resources/Lucide-LICENSE）。注释写对应的 mac 图标。</summary>
internal static class LineIcons
{
    /// <summary>mac gearshape（通用）</summary>
    public const string Settings = "M9.671 4.136 a2.34 2.34 0 0 1 4.659 0 a2.34 2.34 0 0 0 3.319 1.915 a2.34 2.34 0 0 1 2.33 4.033 a2.34 2.34 0 0 0 0 3.831 a2.34 2.34 0 0 1 -2.33 4.033 a2.34 2.34 0 0 0 -3.319 1.915 a2.34 2.34 0 0 1 -4.659 0 a2.34 2.34 0 0 0 -3.32 -1.915 a2.34 2.34 0 0 1 -2.33 -4.033 a2.34 2.34 0 0 0 0 -3.831 A2.34 2.34 0 0 1 6.35 6.051 a2.34 2.34 0 0 0 3.319 -1.915 M9 12 a3 3 0 1 1 6 0 a3 3 0 1 1 -6 0 z";
    /// <summary>mac paintpalette（外观）</summary>
    public const string Palette = "M12 22 a1 1 0 0 1 0 -20 a10 9 0 0 1 10 9 a5 5 0 0 1 -5 5 h-2.25 a1.75 1.75 0 0 0 -1.4 2.8 l0.3 0.4 a1.75 1.75 0 0 1 -1.4 2.8 z M13 6.5 a0.5 0.5 0 1 1 1 0 a0.5 0.5 0 1 1 -1 0 z M17 10.5 a0.5 0.5 0 1 1 1 0 a0.5 0.5 0 1 1 -1 0 z M6 12.5 a0.5 0.5 0 1 1 1 0 a0.5 0.5 0 1 1 -1 0 z M8 7.5 a0.5 0.5 0 1 1 1 0 a0.5 0.5 0 1 1 -1 0 z";
    /// <summary>mac keyboard（快捷键）</summary>
    public const string Keyboard = "M10 8 h0.01 M12 12 h0.01 M14 8 h0.01 M16 12 h0.01 M18 8 h0.01 M6 8 h0.01 M7 16 h10 M8 12 h0.01 M4 4 h16 a2 2 0 0 1 2 2 v12 a2 2 0 0 1 -2 2 h-16 a2 2 0 0 1 -2 -2 v-12 a2 2 0 0 1 2 -2 z";
    /// <summary>mac rectangle.grid.2x2（面板）</summary>
    public const string Panels = "M5 3 h14 a2 2 0 0 1 2 2 v14 a2 2 0 0 1 -2 2 h-14 a2 2 0 0 1 -2 -2 v-14 a2 2 0 0 1 2 -2 z M3 9 h18 M9 21 V9";
    /// <summary>mac externaldrive（历史与存储）</summary>
    public const string Storage = "M10 16 h0.01 M2.212 11.577 a2 2 0 0 0 -0.212 0.896 V18 a2 2 0 0 0 2 2 h16 a2 2 0 0 0 2 -2 v-5.527 a2 2 0 0 0 -0.212 -0.896 L18.55 5.11 A2 2 0 0 0 16.76 4 H7.24 a2 2 0 0 0 -1.79 1.11 z M21.946 12.013 H2.054 M6 16 h0.01";
    /// <summary>mac arrow.triangle.2.circlepath（同步）</summary>
    public const string Sync = "M3 12 a9 9 0 0 1 9 -9 a9.75 9.75 0 0 1 6.74 2.74 L21 8 M21 3 v5 h-5 M21 12 a9 9 0 0 1 -9 9 a9.75 9.75 0 0 1 -6.74 -2.74 L3 16 M8 16 H3 v5";
    /// <summary>mac camera.viewfinder（截图）</summary>
    public const string Capture = "M3 7 V5 a2 2 0 0 1 2 -2 h2 M17 3 h2 a2 2 0 0 1 2 2 v2 M21 17 v2 a2 2 0 0 1 -2 2 h-2 M7 21 H5 a2 2 0 0 1 -2 -2 v-2 M7 12 h10";
    /// <summary>mac record.circle（录屏）</summary>
    public const string Video = "M16 13 l5.223 3.482 a0.5 0.5 0 0 0 0.777 -0.416 V7.87 a0.5 0.5 0 0 0 -0.752 -0.432 L16 10.5 M4 6 h10 a2 2 0 0 1 2 2 v8 a2 2 0 0 1 -2 2 h-10 a2 2 0 0 1 -2 -2 v-8 a2 2 0 0 1 2 -2 z";
    /// <summary>mac sparkles（AI）</summary>
    public const string Sparkles = "M11.017 2.814 a1 1 0 0 1 1.966 0 l1.051 5.558 a2 2 0 0 0 1.594 1.594 l5.558 1.051 a1 1 0 0 1 0 1.966 l-5.558 1.051 a2 2 0 0 0 -1.594 1.594 l-1.051 5.558 a1 1 0 0 1 -1.966 0 l-1.051 -5.558 a2 2 0 0 0 -1.594 -1.594 l-5.558 -1.051 a1 1 0 0 1 0 -1.966 l5.558 -1.051 a2 2 0 0 0 1.594 -1.594 z M20 2 v4 M22 4 h-4 M2 20 a2 2 0 1 1 4 0 a2 2 0 1 1 -4 0 z";
    /// <summary>mac questionmark.circle（关于与支持）</summary>
    public const string Help = "M2 12 a10 10 0 1 1 20 0 a10 10 0 1 1 -20 0 z M9.09 9 a3 3 0 0 1 5.83 1 c0 2 -3 3 -3 3 M12 17 h0.01";
    /// <summary>mac minus（直线、粗细）</summary>
    public const string Line = "M5 12 h14";
    /// <summary>mac pencil</summary>
    public const string Pen = "M21.174 6.812 a1 1 0 0 0 -3.986 -3.987 L3.842 16.174 a2 2 0 0 0 -0.5 0.83 l-1.321 4.352 a0.5 0.5 0 0 0 0.623 0.622 l4.353 -1.32 a2 2 0 0 0 0.83 -0.497 z M15 5 l4 4";
    /// <summary>mac rectangle</summary>
    public const string Rectangle = "M5 3 h14 a2 2 0 0 1 2 2 v14 a2 2 0 0 1 -2 2 h-14 a2 2 0 0 1 -2 -2 v-14 a2 2 0 0 1 2 -2 z";
    /// <summary>mac circle</summary>
    public const string Ellipse = "M2 12 a10 10 0 1 1 20 0 a10 10 0 1 1 -20 0 z";
    /// <summary>mac arrow.up.right</summary>
    public const string Arrow = "M7 7 h10 v10 M7 17 L17 7";
    /// <summary>mac highlighter</summary>
    public const string Highlighter = "M9 11 l-6 6 v3 h9 l3 -3 M22 12 l-4.6 4.6 a2 2 0 0 1 -2.8 0 l-5.2 -5.2 a2 2 0 0 1 0 -2.8 L14 4";
    /// <summary>mac square.grid.3x3.fill（遮挡）</summary>
    public const string Mosaic = "M5 3 h14 a2 2 0 0 1 2 2 v14 a2 2 0 0 1 -2 2 h-14 a2 2 0 0 1 -2 -2 v-14 a2 2 0 0 1 2 -2 z M3 9 h18 M3 15 h18 M9 3 v18 M15 3 v18";
    /// <summary>mac viewfinder.circle（聚光灯）</summary>
    public const string Spotlight = "M2 12 a10 10 0 1 1 20 0 a10 10 0 1 1 -20 0 z M22 12 L18 12 M6 12 L2 12 M12 6 L12 2 M12 22 L12 18";
    /// <summary>mac textformat</summary>
    public const string Text = "M12 4 v16 M4 7 V5 a1 1 0 0 1 1 -1 h14 a1 1 0 0 1 1 1 v2 M9 20 h6";
    /// <summary>mac eraser</summary>
    public const string Eraser = "M21 21 H8 a2 2 0 0 1 -1.42 -0.587 l-3.994 -3.999 a2 2 0 0 1 0 -2.828 l10 -10 a2 2 0 0 1 2.829 0 l5.999 6 a2 2 0 0 1 0 2.828 L12.834 21 M5.082 11.09 l8.828 8.828";
    /// <summary>mac eyedropper</summary>
    public const string Eyedropper = "M12 9 l-8.414 8.414 A2 2 0 0 0 3 18.828 v1.344 a2 2 0 0 1 -0.586 1.414 A2 2 0 0 1 3.828 21 h1.344 a2 2 0 0 0 1.414 -0.586 L15 12 M18 9 l0.4 0.4 a1 1 0 1 1 -3 3 l-3.8 -3.8 a1 1 0 1 1 3 -3 l0.4 0.4 l3.4 -3.4 a1 1 0 1 1 3 3 z M2 22 l0.414 -0.414";
    /// <summary>mac cursorarrow</summary>
    public const string Pointer = "M4.037 4.688 a0.495 0.495 0 0 1 0.651 -0.651 l16 6.5 a0.5 0.5 0 0 1 -0.063 0.947 l-6.124 1.58 a2 2 0 0 0 -1.438 1.435 l-1.579 6.126 a0.5 0.5 0 0 1 -0.947 0.063 z";
    /// <summary>mac arrow.uturn.backward</summary>
    public const string Undo = "M9 14 L4 9 l5 -5 M4 9 h10.5 a5.5 5.5 0 0 1 5.5 5.5 a5.5 5.5 0 0 1 -5.5 5.5 H11";
    /// <summary>mac arrow.uturn.forward</summary>
    public const string Redo = "M15 14 l5 -5 l-5 -5 M20 9 H9.5 A5.5 5.5 0 0 0 4 14.5 A5.5 5.5 0 0 0 9.5 20 H13";
    /// <summary>mac arrow.up.and.down</summary>
    public const string LongScreenshot = "M3 16 l4 4 l4 -4 M7 20 V4 M21 8 l-4 -4 l-4 4 M17 4 v16";
    /// <summary>mac text.viewfinder</summary>
    public const string Ocr = "M3 7 V5 a2 2 0 0 1 2 -2 h2 M17 3 h2 a2 2 0 0 1 2 2 v2 M21 17 v2 a2 2 0 0 1 -2 2 h-2 M7 21 H5 a2 2 0 0 1 -2 -2 v-2 M7 8 h8 M7 12 h10 M7 16 h6";
    /// <summary>mac translate</summary>
    public const string Translate = "M5 8 l6 6 M4 14 l6 -6 l2 -3 M2 5 h12 M7 2 h1 M22 22 l-5 -10 l-5 10 M14 18 h6";
    /// <summary>mac square.and.arrow.down</summary>
    public const string Download = "M12 15 V3 M21 15 v4 a2 2 0 0 1 -2 2 H5 a2 2 0 0 1 -2 -2 v-4 M7 10 l5 5 l5 -5";
    /// <summary>mac pin.fill</summary>
    public const string Pin = "M12 17 v5 M9 10.76 a2 2 0 0 1 -1.11 1.79 l-1.78 0.9 A2 2 0 0 0 5 15.24 V16 a1 1 0 0 0 1 1 h12 a1 1 0 0 0 1 -1 v-0.76 a2 2 0 0 0 -1.11 -1.79 l-1.78 -0.9 A2 2 0 0 1 15 10.76 V7 a1 1 0 0 1 1 -1 a2 2 0 0 0 0 -4 H8 a2 2 0 0 0 0 4 a1 1 0 0 1 1 1 z";
    /// <summary>mac doc.on.clipboard</summary>
    public const string Copy = "M9 2 h6 a1 1 0 0 1 1 1 v2 a1 1 0 0 1 -1 1 h-6 a1 1 0 0 1 -1 -1 v-2 a1 1 0 0 1 1 -1 z M8 4 H6 a2 2 0 0 0 -2 2 v14 a2 2 0 0 0 2 2 h12 a2 2 0 0 0 2 -2 v-2 M16 4 h2 a2 2 0 0 1 2 2 v4 M21 14 H11 M15 10 l-4 4 l4 4";
    /// <summary>mac xmark</summary>
    public const string Close = "M18 6 L6 18 M6 6 l12 12";
    /// <summary>mac trash</summary>
    public const string Trash = "M10 11 v6 M14 11 v6 M19 6 v14 a2 2 0 0 1 -2 2 H7 a2 2 0 0 1 -2 -2 V6 M3 6 h18 M8 6 V4 a2 2 0 0 1 2 -2 h4 a2 2 0 0 1 2 2 v2";
    /// <summary>mac doc</summary>
    public const string Document = "M6 22 a2 2 0 0 1 -2 -2 V4 a2 2 0 0 1 2 -2 h8 a2.4 2.4 0 0 1 1.704 0.706 l3.588 3.588 A2.4 2.4 0 0 1 20 8 v12 a2 2 0 0 1 -2 2 z M14 2 v5 a1 1 0 0 0 1 1 h5";
    /// <summary>mac square.roundedcorner</summary>
    public const string Corner = "M21 11 a8 8 0 0 0 -8 -8 M21 15 v4 a2 2 0 0 1 -2 2 H5 a2 2 0 0 1 -2 -2 V5 a2 2 0 0 1 2 -2 h4";
    /// <summary>mac circle.lefthalf.filled</summary>
    public const string Opacity = "M2 12 a10 10 0 1 1 20 0 a10 10 0 1 1 -20 0 z M12 18 a6 6 0 0 0 0 -12 v12 z";
    /// <summary>mac 1.circle（步数图章）。Lucide 没有带数字的圆，按同样的画法补一个。</summary>
    public const string StepStamp = "M2 12 a10 10 0 1 1 20 0 a10 10 0 1 1 -20 0 z M10.5 9 L12.5 7.5 V16.5";
    /// <summary>mac point.3.connected.trianglepath.dotted（Tailscale 等组网工具）：三台设备两两相连。</summary>
    public const string Mesh = "M9 5 a3 3 0 1 1 6 0 a3 3 0 1 1 -6 0 z M2 19 a3 3 0 1 1 6 0 a3 3 0 1 1 -6 0 z M16 19 a3 3 0 1 1 6 0 a3 3 0 1 1 -6 0 z M10.66 7.68 L6.34 16.32 M13.34 7.68 L17.66 16.32 M8 19 H16";
}
