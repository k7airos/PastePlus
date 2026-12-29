using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace PastePlus.App.Views;

/// <summary>
/// 上网卡是一张票：上半截写还剩多少，下半截几张撕条，一条是一台电脑的位子。和购买页打出来的是同一张（mac SyncTicket.swift）。
/// 纸是实物，各种主题下都是白纸黑字，不跟着主题换颜色。
/// </summary>
internal static class SyncTicket
{
    public static readonly Color Paper = Color.FromArgb(255, 0xFF, 0xFD, 0xF8);
    public static readonly Color Ink = Color.FromArgb(255, 0x17, 0x13, 0x1F);
    public static readonly Color Faded = Color.FromArgb(255, 0x6D, 0x67, 0x77);
    public static readonly Color Warning = Color.FromArgb(255, 0xB4, 0x53, 0x09);
    public static readonly Color Slot = Color.FromArgb(255, 0x14, 0x09, 0x1F);

    private const double Notch = 5;
    private const double Tooth = 4;

    /// <summary>纸走完要多久。</summary>
    public const double Seconds = 1.7;
    private const double Row = 5;
    /// <summary>一行一行走，中间停两下，和热敏打印机一样。前一个数是时间，后一个是出来了多少。</summary>
    private static readonly (double Time, double Out)[] Stops = [(0, 0), (0.34, 0.38), (0.42, 0.38), (0.72, 0.74), (0.79, 0.74), (1, 1)];

    /// <summary>撕线，和放它的格子一样长。外面套一层画布，线再长也不会把格子撑大。</summary>
    public static Canvas Cut(bool isVertical = false)
    {
        var line = new Line { Stroke = Palette.Brush(Faded, 0.6), StrokeThickness = 1, StrokeDashArray = [3, 3] };
        var host = new Canvas { IsHitTestVisible = false, Children = { line } };
        if (isVertical) (host.Width, host.HorizontalAlignment) = (1, HorizontalAlignment.Left);
        else (host.Height, host.VerticalAlignment) = (1, VerticalAlignment.Top);
        host.SizeChanged += (_, args) =>
        {
            if (isVertical) line.Y2 = args.NewSize.Height; else line.X2 = args.NewSize.Width;
        };
        return host;
    }

    /// <summary>一块纸，垫在 <paramref name="content"/> 下面。撕线两头各缺半个圆，最底下是锯齿。</summary>
    /// <param name="teeth">底边有几个齿，零是平的。</param>
    /// <param name="isTop">最上面的一块，缺口在下面；撕条的缺口在上面。</param>
    /// <param name="hasLeft">左边是票的边。</param>
    /// <param name="hasRight">右边是票的边。</param>
    public static Grid Piece(FrameworkElement content, int teeth, bool isTop, bool hasNotches, bool hasLeft = true, bool hasRight = true)
    {
        var sheet = new Path { Fill = Palette.Brush(Paper) };
        // 白底的主题下，边上要有一圈细线才看得出是一张纸。
        var edge = new Path { Stroke = Palette.Brush(Faded, 0.35), StrokeThickness = 1 };
        // 放在画布里，轮廓不参与排版：内容变矮时，不会被画好的旧轮廓撑住。
        var piece = new Grid { Children = { new Canvas { IsHitTestVisible = false, Children = { sheet, edge } }, content } };
        piece.SizeChanged += (_, args) =>
        {
            var (width, height) = (args.NewSize.Width, args.NewSize.Height);
            var bottom = height - (teeth > 0 ? Tooth : 0);
            var upper = !isTop && hasNotches;
            var lower = isTop && hasNotches;
            // 从左上角顺时针走一圈。
            var left = new PathFigure { StartPoint = new Point(0, upper && hasLeft ? Notch : 0), IsClosed = true };
            if (upper && hasLeft) left.Segments.Add(Bite(new Point(Notch, 0)));
            if (upper && hasRight)
            {
                left.Segments.Add(To(width - Notch, 0));
                left.Segments.Add(Bite(new Point(width, Notch)));
            }
            else left.Segments.Add(To(width, 0));
            if (lower)
            {
                left.Segments.Add(To(width, height - Notch));
                left.Segments.Add(Bite(new Point(width - Notch, height)));
                left.Segments.Add(To(Notch, height));
                left.Segments.Add(Bite(new Point(0, height - Notch)));
            }
            else
            {
                left.Segments.Add(To(width, bottom));
                foreach (var point in Zigzag(width, height, bottom, teeth)) left.Segments.Add(To(point.X, point.Y));
                left.Segments.Add(To(0, bottom));
            }
            sheet.Data = new PathGeometry { Figures = { left } };

            var edges = new PathGeometry();
            var (from, until) = (upper ? Notch : 0, lower ? height - Notch : bottom);
            if (hasLeft) edges.Figures.Add(Open(new Point(0.5, from), [new Point(0.5, until)]));
            if (hasRight) edges.Figures.Add(Open(new Point(width - 0.5, from), [new Point(width - 0.5, until)]));
            if (teeth > 0) edges.Figures.Add(Open(new Point(width, bottom), Zigzag(width, height, bottom, teeth)));
            edge.Data = edges;
        };
        return piece;
    }

    /// <summary>把 <paramref name="paper"/> 从出票口里打出来。</summary>
    /// <param name="elapsed">已经走了几秒：状态变了要重建时，从刚才的地方接着走。</param>
    public static void Feed(FrameworkElement paper, double elapsed)
    {
        var position = new TranslateTransform();
        paper.RenderTransform = position;
        // 量好高度之前先不露面。
        paper.Opacity = 0;
        void Start(object sender, SizeChangedEventArgs args)
        {
            paper.SizeChanged -= Start;
            paper.Opacity = 1;
            var height = args.NewSize.Height;
            var move = new DoubleAnimationUsingKeyFrames();
            double? last = null;
            for (var time = Math.Max(0, elapsed); time <= Seconds; time += 1 / 60.0)
            {
                var y = -Math.Round((1 - OutAt(time / Seconds)) * height / Row) * Row;
                if (y == last) continue;
                last = y;
                move.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(time - elapsed)), Value = y });
            }
            move.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(Math.Max(0, Seconds - elapsed))), Value = 0 });
            Storyboard.SetTarget(move, position);
            Storyboard.SetTargetProperty(move, "Y");
            var story = new Storyboard { Children = { move } };
            story.Begin();
            paper.Unloaded += (_, _) => story.Stop();
        }
        paper.SizeChanged += Start;
    }

    private static double OutAt(double time)
    {
        for (var next = 1; next < Stops.Length; next++)
        {
            if (time > Stops[next].Time) continue;
            var (from, to) = (Stops[next - 1], Stops[next]);
            return from.Out + (to.Out - from.Out) * (time - from.Time) / (to.Time - from.Time);
        }
        return 1;
    }

    /// <summary>图标下面露出来的一小截，点开才看到整张。</summary>
    public static Grid Stub()
    {
        var lines = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        for (var index = 1; index < 4; index++)
        {
            var cut = Cut(isVertical: true);
            cut.Margin = new Thickness(index * 6, 0, 0, 0);
            lines.Children.Add(cut);
        }
        var stub = Piece(lines, teeth: 4, isTop: true, hasNotches: false);
        (stub.Width, stub.Height) = (24, 30);
        return stub;
    }

    /// <summary>从右往左的锯齿。</summary>
    private static List<Point> Zigzag(double width, double height, double bottom, int teeth)
    {
        var points = new List<Point>();
        var step = width / Math.Max(1, teeth);
        for (var index = 0; index < teeth; index++)
        {
            var x = width - index * step;
            points.Add(new Point(x - step / 2, height));
            points.Add(new Point(x - step, bottom));
        }
        return points;
    }

    private static LineSegment To(double x, double y) => new() { Point = new Point(x, y) };

    private static ArcSegment Bite(Point end) => new() { Point = end, Size = new Size(Notch, Notch), SweepDirection = SweepDirection.Counterclockwise };

    private static PathFigure Open(Point start, IEnumerable<Point> points)
    {
        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        foreach (var point in points) figure.Segments.Add(To(point.X, point.Y));
        return figure;
    }
}
