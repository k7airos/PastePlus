using System.Buffers;

namespace PastePlus.Core.Presentation;

/// <summary>
/// 纯托管 CPU BGRA8 截图标注光栅化器：
/// 直接在选区像素缓冲上抗锯齿绘制线段、矩形、椭圆、箭头、画笔、荧光笔、马赛克与局部还原，
/// 彻底摆脱 WinUI RenderTargetBitmap 对矢量图形的尺寸限制与边界缩放缺陷。
/// </summary>
public static class CaptureAnnotationRenderer
{
    public static bool HasSequenceBadge(CaptureAnnotation annotation) =>
        annotation.Tool is not (CaptureTool.Text or CaptureTool.StepStamp) && annotation.SequenceNumber is not null;

    public static bool RequiresTextRasterization(CaptureAnnotation annotation) =>
        annotation.Tool is CaptureTool.Text or CaptureTool.StepStamp || HasSequenceBadge(annotation);

    public static byte[] Render(
        byte[] originalPixels,
        int width,
        int height,
        IReadOnlyList<CaptureAnnotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(originalPixels);
        ArgumentNullException.ThrowIfNull(annotations);
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width));
        var expectedBytes = checked(width * height * 4);
        if (originalPixels.Length != expectedBytes)
            throw new ArgumentException("像素缓冲区尺寸不匹配", nameof(originalPixels));

        var working = new byte[expectedBytes];
        Buffer.BlockCopy(originalPixels, 0, working, 0, expectedBytes);
        CaptureExportLayout.SetOpaqueAlphaInPlace(working);

        if (annotations.Count == 0)
            return working;

        var ordered = CaptureExportLayout.OrderAnnotationsForRender(annotations);
        foreach (var annotation in ordered)
            RenderAnnotation(working, originalPixels, width, height, annotation);

        return working;
    }

    public static void RenderAnnotation(
        byte[] workingPixels,
        byte[] originalPixels,
        int width,
        int height,
        CaptureAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(workingPixels);
        ArgumentNullException.ThrowIfNull(originalPixels);
        ArgumentNullException.ThrowIfNull(annotation);
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width));

        switch (annotation.Tool)
        {
            case CaptureTool.Mosaic:
                DrawMosaic(workingPixels, originalPixels, width, height, annotation);
                break;
            case CaptureTool.Eraser when annotation.EraserMode == EraserMode.RestoreMask:
                DrawRestoreMask(workingPixels, originalPixels, width, height, annotation);
                break;
            case CaptureTool.Highlighter:
                DrawHighlighter(workingPixels, width, height, annotation);
                break;
            case CaptureTool.Pen:
                DrawPen(workingPixels, width, height, annotation);
                break;
            case CaptureTool.Line:
                DrawLine(workingPixels, width, height, annotation);
                break;
            case CaptureTool.Rectangle:
                DrawRectangle(workingPixels, width, height, annotation);
                break;
            case CaptureTool.Ellipse:
                DrawEllipse(workingPixels, width, height, annotation);
                break;
            case CaptureTool.Arrow:
                DrawArrow(workingPixels, width, height, annotation);
                break;
        }
    }

    private static void DrawMosaic(byte[] workingPixels, byte[] originalPixels, int width, int height, CaptureAnnotation annotation)
    {
        var block = Math.Max(6.0, annotation.Size * 4.0);
        var left = Math.Min(annotation.Start.X, annotation.End.X) * width;
        var top = Math.Min(annotation.Start.Y, annotation.End.Y) * height;
        var right = Math.Max(annotation.Start.X, annotation.End.X) * width;
        var bottom = Math.Max(annotation.Start.Y, annotation.End.Y) * height;
        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
            return;

        var x0 = Math.Clamp((int)Math.Floor(left), 0, width);
        var y0 = Math.Clamp((int)Math.Floor(top), 0, height);
        var x1 = Math.Clamp((int)Math.Ceiling(right), x0, width);
        var y1 = Math.Clamp((int)Math.Ceiling(bottom), y0, height);
        if (x1 <= x0 || y1 <= y0) return;

        for (var row = top; row < bottom; row += block)
        for (var column = left; column < right; column += block)
        {
            var sampleRow = Math.Clamp((int)(row + block * 0.5), 0, height - 1);
            var sampleColumn = Math.Clamp((int)(column + block * 0.5), 0, width - 1);
            var srcOffset = (sampleRow * width + sampleColumn) * 4;
            var b = originalPixels[srcOffset];
            var g = originalPixels[srcOffset + 1];
            var r = originalPixels[srcOffset + 2];

            var by0 = Math.Clamp((int)Math.Floor(row), y0, y1);
            var by1 = Math.Clamp((int)Math.Ceiling(Math.Min(bottom, row + block)), by0, y1);
            var bx0 = Math.Clamp((int)Math.Floor(column), x0, x1);
            var bx1 = Math.Clamp((int)Math.Ceiling(Math.Min(right, column + block)), bx0, x1);
            for (var py = by0; py < by1; py++)
            {
                var rowBase = py * width;
                for (var px = bx0; px < bx1; px++)
                {
                    var dst = (rowBase + px) * 4;
                    workingPixels[dst] = b;
                    workingPixels[dst + 1] = g;
                    workingPixels[dst + 2] = r;
                    workingPixels[dst + 3] = 255;
                }
            }
        }
    }

    private static void DrawRestoreMask(byte[] workingPixels, byte[] originalPixels, int width, int height, CaptureAnnotation annotation)
    {
        if (annotation.Points.Length == 0) return;
        var stroke = Math.Max(4.0, annotation.Size);
        var radius = stroke * 0.5;
        var expand = radius + 1.5;

        if (!TryComputePointsBounds(annotation.Points, width, height, expand, out var x0, out var y0, out var x1, out var y1))
            return;

        var boxW = x1 - x0;
        var boxH = y1 - y0;
        var mask = ArrayPool<byte>.Shared.Rent(checked(boxW * boxH));
        Array.Clear(mask, 0, boxW * boxH);
        try
        {
            if (annotation.Points.Length == 1)
            {
                var p = annotation.Points[0];
                StampRoundSegment(mask, x0, y0, boxW, boxH, p.X * width, p.Y * height, p.X * width, p.Y * height, radius);
            }
            else
            {
                for (var i = 1; i < annotation.Points.Length; i++)
                {
                    var prev = annotation.Points[i - 1];
                    var next = annotation.Points[i];
                    StampRoundSegment(mask, x0, y0, boxW, boxH, prev.X * width, prev.Y * height, next.X * width, next.Y * height, radius);
                }
            }

            for (var py = 0; py < boxH; py++)
            {
                var rowBase = (y0 + py) * width;
                var maskBase = py * boxW;
                for (var px = 0; px < boxW; px++)
                {
                    var alpha = mask[maskBase + px];
                    if (alpha == 0) continue;
                    var offset = (rowBase + x0 + px) * 4;
                    if (alpha == 255)
                    {
                        workingPixels[offset] = originalPixels[offset];
                        workingPixels[offset + 1] = originalPixels[offset + 1];
                        workingPixels[offset + 2] = originalPixels[offset + 2];
                        workingPixels[offset + 3] = 255;
                    }
                    else
                    {
                        var inv = 255 - alpha;
                        workingPixels[offset] = (byte)((workingPixels[offset] * inv + originalPixels[offset] * alpha + 127) / 255);
                        workingPixels[offset + 1] = (byte)((workingPixels[offset + 1] * inv + originalPixels[offset + 1] * alpha + 127) / 255);
                        workingPixels[offset + 2] = (byte)((workingPixels[offset + 2] * inv + originalPixels[offset + 2] * alpha + 127) / 255);
                        workingPixels[offset + 3] = 255;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(mask);
        }
    }

    private static void DrawHighlighter(byte[] workingPixels, int width, int height, CaptureAnnotation annotation)
    {
        var opacity = CaptureAnnotation.ClampHighlighterOpacity(annotation.Opacity);
        var (b, g, r) = UnpackBgr(annotation.Color);

        if (annotation.HighlighterStyle == HighlighterStyle.Rectangle)
        {
            var left = Math.Min(annotation.Start.X, annotation.End.X) * width;
            var top = Math.Min(annotation.Start.Y, annotation.End.Y) * height;
            var right = Math.Max(annotation.Start.X, annotation.End.X) * width;
            var bottom = Math.Max(annotation.Start.Y, annotation.End.Y) * height;
            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
                return;

            var x0 = Math.Clamp((int)Math.Floor(left), 0, width);
            var y0 = Math.Clamp((int)Math.Floor(top), 0, height);
            var x1 = Math.Clamp((int)Math.Ceiling(right), x0, width);
            var y1 = Math.Clamp((int)Math.Ceiling(bottom), y0, height);
            for (var py = y0; py < y1; py++)
            {
                var covY = Math.Clamp(Math.Min(py + 1.0, bottom) - Math.Max(py, top), 0.0, 1.0);
                if (covY <= 0) continue;
                var rowBase = py * width;
                for (var px = x0; px < x1; px++)
                {
                    var covX = Math.Clamp(Math.Min(px + 1.0, right) - Math.Max(px, left), 0.0, 1.0);
                    var alpha = covX * covY * opacity;
                    if (alpha > 0)
                        BlendPixel(workingPixels, (rowBase + px) * 4, b, g, r, alpha);
                }
            }
            return;
        }

        if (annotation.Points.Length == 0) return;
        var stroke = Math.Max(1.0, annotation.Size);
        var radius = stroke * 0.5;
        if (!TryComputePointsBounds(annotation.Points, width, height, radius + 1.5, out var bx0, out var by0, out var bx1, out var by1))
            return;

        var boxW = bx1 - bx0;
        var boxH = by1 - by0;
        var mask = ArrayPool<byte>.Shared.Rent(checked(boxW * boxH));
        Array.Clear(mask, 0, boxW * boxH);
        try
        {
            if (annotation.Points.Length == 1)
            {
                var p = annotation.Points[0];
                StampRoundSegment(mask, bx0, by0, boxW, boxH, p.X * width, p.Y * height, p.X * width, p.Y * height, radius);
            }
            else
            {
                for (var i = 1; i < annotation.Points.Length; i++)
                {
                    var prev = annotation.Points[i - 1];
                    var next = annotation.Points[i];
                    StampRoundSegment(mask, bx0, by0, boxW, boxH, prev.X * width, prev.Y * height, next.X * width, next.Y * height, radius);
                }
            }
            BlendMask(workingPixels, width, bx0, by0, boxW, boxH, mask, b, g, r, opacity);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(mask);
        }
    }

    private static void DrawPen(byte[] workingPixels, int width, int height, CaptureAnnotation annotation)
    {
        if (annotation.Points.Length == 0) return;
        var stroke = Math.Max(1.0, annotation.Size);
        var points = annotation.LineStyle == "wavy"
            ? BuildWavyPoints(annotation.Points, annotation.Start, annotation.End, width, height, stroke)
            : ToPixelPoints(annotation.Points, width, height);

        DrawPixelPolyline(workingPixels, width, height, points, stroke, annotation.Color, dashed: annotation.LineStyle == "dashed");
    }

    private static void DrawLine(byte[] workingPixels, int width, int height, CaptureAnnotation annotation)
    {
        var stroke = Math.Max(1.0, annotation.Size);
        if (annotation.LineStyle == "wavy")
        {
            var raw = new CapturePoint[65];
            for (var i = 0; i <= 64; i++)
            {
                raw[i] = new CapturePoint(
                    annotation.Start.X + (annotation.End.X - annotation.Start.X) * i / 64.0,
                    annotation.Start.Y + (annotation.End.Y - annotation.Start.Y) * i / 64.0);
            }
            var points = BuildWavyPoints(raw, annotation.Start, annotation.End, width, height, stroke);
            DrawPixelPolyline(workingPixels, width, height, points, stroke, annotation.Color, dashed: false);
            return;
        }

        var ax = annotation.Start.X * width;
        var ay = annotation.Start.Y * height;
        var bx = annotation.End.X * width;
        var by = annotation.End.Y * height;
        if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(bx) || !double.IsFinite(by))
            return;

        var (b, g, r) = UnpackBgr(annotation.Color);
        var halfWidth = stroke * 0.5;
        var pad = halfWidth + 1.5;
        var x0 = Math.Clamp((int)Math.Floor(Math.Min(ax, bx) - pad), 0, width);
        var x1 = Math.Clamp((int)Math.Ceiling(Math.Max(ax, bx) + pad), x0, width);
        var y0 = Math.Clamp((int)Math.Floor(Math.Min(ay, by) - pad), 0, height);
        var y1 = Math.Clamp((int)Math.Ceiling(Math.Max(ay, by) + pad), y0, height);
        if (x1 <= x0 || y1 <= y0) return;

        var dx = bx - ax;
        var dy = by - ay;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6) return;

        var len = Math.Sqrt(lenSq);
        var ux = dx / len;
        var uy = dy / len;
        var dashed = annotation.LineStyle == "dashed";
        var dashLen = 4.0 * stroke;
        var period = 7.0 * stroke;

        for (var py = y0; py < y1; py++)
        {
            var cy = py + 0.5 - ay;
            var rowBase = py * width;
            for (var px = x0; px < x1; px++)
            {
                var cx = px + 0.5 - ax;
                var proj = cx * ux + cy * uy;
                var perp = Math.Abs(-cx * uy + cy * ux);
                var dPerp = perp - halfWidth;
                if (dPerp >= 0.5) continue;

                double dAxis;
                if (!dashed)
                {
                    dAxis = Math.Max(-proj, proj - len);
                }
                else
                {
                    dAxis = ComputeDashAxisDistance(proj, len, dashLen, period);
                }

                if (dAxis >= 0.5) continue;
                var sdf = (dAxis > 0 && dPerp > 0)
                    ? Math.Sqrt(dAxis * dAxis + dPerp * dPerp)
                    : Math.Max(dAxis, dPerp);
                var cov = Math.Clamp(0.5 - sdf, 0.0, 1.0);
                if (cov > 0)
                    BlendPixel(workingPixels, (rowBase + px) * 4, b, g, r, cov);
            }
        }
    }

    private static void DrawRectangle(byte[] workingPixels, int width, int height, CaptureAnnotation annotation)
    {
        var startX = annotation.Start.X * width;
        var startY = annotation.Start.Y * height;
        var endX = annotation.End.X * width;
        var endY = annotation.End.Y * height;
        if (!double.IsFinite(startX) || !double.IsFinite(startY) || !double.IsFinite(endX) || !double.IsFinite(endY))
            return;

        var left = Math.Min(startX, endX);
        var top = Math.Min(startY, endY);
        var rectW = Math.Abs(endX - startX);
        var rectH = Math.Abs(endY - startY);
        if (rectW <= 0 || rectH <= 0) return;

        var t = Math.Max(1.0, annotation.Size);
        var rOuter = annotation.RectangleRadius(width, height);
        var halfW = rectW * 0.5;
        var halfH = rectH * 0.5;
        var cx = left + halfW;
        var cy = top + halfH;
        var innerHalfW = halfW - t;
        var innerHalfH = halfH - t;
        var rInner = Math.Max(0.0, rOuter - t);
        var solidFill = innerHalfW <= 0 || innerHalfH <= 0;

        var x0 = Math.Clamp((int)Math.Floor(left - 1.5), 0, width);
        var x1 = Math.Clamp((int)Math.Ceiling(left + rectW + 1.5), x0, width);
        var y0 = Math.Clamp((int)Math.Floor(top - 1.5), 0, height);
        var y1 = Math.Clamp((int)Math.Ceiling(top + rectH + 1.5), y0, height);
        if (x1 <= x0 || y1 <= y0) return;

        // 跳过绝对安全的中空区域，避免全屏大矩形遍历百万内部像素。
        var holeX0 = solidFill ? x1 : Math.Clamp((int)Math.Ceiling(left + t + rInner + 1.5), x0, x1);
        var holeX1 = solidFill ? x0 : Math.Clamp((int)Math.Floor(left + rectW - t - rInner - 1.5), holeX0, x1);
        var holeY0 = solidFill ? y1 : Math.Clamp((int)Math.Ceiling(top + t + rInner + 1.5), y0, y1);
        var holeY1 = solidFill ? y0 : Math.Clamp((int)Math.Floor(top + rectH - t - rInner - 1.5), holeY0, y1);

        var (b, g, r) = UnpackBgr(annotation.Color);

        for (var py = y0; py < y1; py++)
        {
            var dy = py + 0.5 - cy;
            var rowBase = py * width;
            var skipMiddle = !solidFill && py >= holeY0 && py < holeY1 && holeX0 < holeX1;
            var endLeft = skipMiddle ? holeX0 : x1;

            for (var px = x0; px < endLeft; px++)
            {
                var sdf = RoundedRectStrokeSdf(px + 0.5 - cx, dy, halfW, halfH, rOuter, innerHalfW, innerHalfH, rInner, solidFill);
                var cov = Math.Clamp(0.5 - sdf, 0.0, 1.0);
                if (cov > 0)
                    BlendPixel(workingPixels, (rowBase + px) * 4, b, g, r, cov);
            }

            if (skipMiddle)
            {
                for (var px = holeX1; px < x1; px++)
                {
                    var sdf = RoundedRectStrokeSdf(px + 0.5 - cx, dy, halfW, halfH, rOuter, innerHalfW, innerHalfH, rInner, solidFill);
                    var cov = Math.Clamp(0.5 - sdf, 0.0, 1.0);
                    if (cov > 0)
                        BlendPixel(workingPixels, (rowBase + px) * 4, b, g, r, cov);
                }
            }
        }
    }

    private static double RoundedRectStrokeSdf(
        double px, double py,
        double halfW, double halfH, double rOuter,
        double innerHalfW, double innerHalfH, double rInner,
        bool solidFill)
    {
        var dOuter = RoundedBoxSdf(px, py, halfW, halfH, rOuter);
        if (solidFill || dOuter >= 0.5) return dOuter;
        var dInner = RoundedBoxSdf(px, py, innerHalfW, innerHalfH, rInner);
        return Math.Max(dOuter, -dInner);
    }

    private static double RoundedBoxSdf(double px, double py, double halfW, double halfH, double radius)
    {
        var qx = Math.Abs(px) - halfW + radius;
        var qy = Math.Abs(py) - halfH + radius;
        return Math.Sqrt(Math.Pow(Math.Max(qx, 0.0), 2) + Math.Pow(Math.Max(qy, 0.0), 2))
            + Math.Min(Math.Max(qx, qy), 0.0) - radius;
    }

    private static void DrawEllipse(byte[] workingPixels, int width, int height, CaptureAnnotation annotation)
    {
        var startX = annotation.Start.X * width;
        var startY = annotation.Start.Y * height;
        var endX = annotation.End.X * width;
        var endY = annotation.End.Y * height;
        if (!double.IsFinite(startX) || !double.IsFinite(startY) || !double.IsFinite(endX) || !double.IsFinite(endY))
            return;

        var left = Math.Min(startX, endX);
        var top = Math.Min(startY, endY);
        var ellipseW = Math.Abs(endX - startX);
        var ellipseH = Math.Abs(endY - startY);
        if (ellipseW <= 0 || ellipseH <= 0) return;

        var t = Math.Max(1.0, annotation.Size);
        var rxOuter = ellipseW * 0.5;
        var ryOuter = ellipseH * 0.5;
        var cx = left + rxOuter;
        var cy = top + ryOuter;
        var rxInner = rxOuter - t;
        var ryInner = ryOuter - t;
        var solidFill = rxInner <= 0 || ryInner <= 0;

        var x0 = Math.Clamp((int)Math.Floor(left - 1.5), 0, width);
        var x1 = Math.Clamp((int)Math.Ceiling(left + ellipseW + 1.5), x0, width);
        var y0 = Math.Clamp((int)Math.Floor(top - 1.5), 0, height);
        var y1 = Math.Clamp((int)Math.Ceiling(top + ellipseH + 1.5), y0, height);
        if (x1 <= x0 || y1 <= y0) return;

        var dashed = annotation.LineStyle == "dashed";
        double[]? arcTable = null;
        var totalPerimeter = 0.0;
        var rxMid = Math.Max(0.5, rxOuter - t * 0.5);
        var ryMid = Math.Max(0.5, ryOuter - t * 0.5);
        const int ArcSamples = 256;
        if (dashed)
        {
            arcTable = new double[ArcSamples + 1];
            var prevX = rxMid;
            var prevY = 0.0;
            for (var i = 1; i <= ArcSamples; i++)
            {
                var theta = 2.0 * Math.PI * i / ArcSamples;
                var nx = rxMid * Math.Cos(theta);
                var ny = ryMid * Math.Sin(theta);
                totalPerimeter += Math.Sqrt((nx - prevX) * (nx - prevX) + (ny - prevY) * (ny - prevY));
                arcTable[i] = totalPerimeter;
                prevX = nx;
                prevY = ny;
            }
        }

        var dashLen = 4.0 * t;
        var period = 7.0 * t;
        var (b, g, r) = UnpackBgr(annotation.Color);
        var canSkipInner = !solidFill && 0.5 * Math.Min(rxInner, ryInner) > 2.0;

        for (var py = y0; py < y1; py++)
        {
            var dy = py + 0.5 - cy;
            var rowBase = py * width;
            var invRxInnerSq = canSkipInner ? 1.0 / (rxInner * rxInner) : 0.0;
            var dyNormSq = canSkipInner ? (dy / ryInner) * (dy / ryInner) : 0.0;

            for (var px = x0; px < x1; px++)
            {
                var dx = px + 0.5 - cx;
                if (canSkipInner && dx * dx * invRxInnerSq + dyNormSq < 0.25)
                    continue;
                if ((dx / (rxOuter + 1.5)) * (dx / (rxOuter + 1.5)) + (dy / (ryOuter + 1.5)) * (dy / (ryOuter + 1.5)) > 1.35)
                    continue;

                var dOuter = EllipseSignedDistance(dx, dy, rxOuter, ryOuter);
                if (dOuter >= 0.5) continue;

                double sdf;
                if (solidFill)
                {
                    sdf = dOuter;
                }
                else
                {
                    var dInner = EllipseSignedDistance(dx, dy, rxInner, ryInner);
                    sdf = Math.Max(dOuter, -dInner);
                }

                var cov = Math.Clamp(0.5 - sdf, 0.0, 1.0);
                if (cov <= 0) continue;

                if (dashed && arcTable is not null && totalPerimeter > 1e-3)
                {
                    var theta = Math.Atan2(dy / ryMid, dx / rxMid);
                    if (theta < 0) theta += 2.0 * Math.PI;
                    var f = theta / (2.0 * Math.PI) * ArcSamples;
                    var idx = Math.Clamp((int)Math.Floor(f), 0, ArcSamples - 1);
                    var frac = f - idx;
                    var arc = arcTable[idx] + (arcTable[idx + 1] - arcTable[idx]) * frac;
                    var dArc = ComputeDashAxisDistance(arc, totalPerimeter, dashLen, period);
                    cov *= Math.Clamp(0.5 - dArc, 0.0, 1.0);
                    if (cov <= 0) continue;
                }

                BlendPixel(workingPixels, (rowBase + px) * 4, b, g, r, cov);
            }
        }
    }

    private static double EllipseSignedDistance(double x, double y, double rx, double ry)
    {
        if (rx <= 0 || ry <= 0)
            return double.PositiveInfinity;
        var px = Math.Abs(x);
        var py = Math.Abs(y);
        if (px == 0 && py == 0)
            return -Math.Min(rx, ry);
        var angle = Math.Atan2(Math.Max(py, 1e-6) * rx, Math.Max(px, 1e-6) * ry);
        var tx = Math.Cos(angle);
        var ty = Math.Sin(angle);
        for (var iteration = 0; iteration < 6; iteration++)
        {
            var ex = (rx * rx - ry * ry) * (tx * tx * tx) / rx;
            var ey = (ry * ry - rx * rx) * (ty * ty * ty) / ry;
            var qx = px - ex;
            var qy = py - ey;
            var rx0 = rx * tx - ex;
            var ry0 = ry * ty - ey;
            var rLength = Math.Sqrt(rx0 * rx0 + ry0 * ry0);
            var qLength = Math.Sqrt(qx * qx + qy * qy);
            if (qLength < 1e-9) break;
            tx = Math.Clamp((qx * rLength / qLength + ex) / rx, 0, 1);
            ty = Math.Clamp((qy * rLength / qLength + ey) / ry, 0, 1);
            var norm = Math.Sqrt(tx * tx + ty * ty);
            if (norm > 1e-9) { tx /= norm; ty /= norm; }
        }
        var dx = px - rx * tx;
        var dy = py - ry * ty;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        var inside = (px / rx) * (px / rx) + (py / ry) * (py / ry) < 1.0;
        return inside ? -dist : dist;
    }

    private static void DrawArrow(byte[] workingPixels, int width, int height, CaptureAnnotation annotation)
    {
        var startX = annotation.Start.X * width;
        var startY = annotation.Start.Y * height;
        var endX = annotation.End.X * width;
        var endY = annotation.End.Y * height;
        if (!double.IsFinite(startX) || !double.IsFinite(startY) || !double.IsFinite(endX) || !double.IsFinite(endY))
            return;

        var stroke = Math.Max(1.0, annotation.Size);
        var halfStroke = stroke * 0.5;
        CapturePoint[]? curve = null;
        var arrowForHead = annotation;

        if (annotation.Curvature != 0)
        {
            curve = annotation.CurvePoints();
            if (curve.Length >= 2)
            {
                var tangent = curve[^2];
                var deltaX = (annotation.End.X - tangent.X) * width;
                var deltaY = (annotation.End.Y - tangent.Y) * height;
                var tangentLength = Math.Max(0.001, Math.Sqrt(deltaX * deltaX + deltaY * deltaY));
                var chord = Math.Sqrt((endX - startX) * (endX - startX) + (endY - startY) * (endY - startY));
                arrowForHead = annotation with
                {
                    Start = new CapturePoint(
                        annotation.End.X - deltaX / tangentLength * chord / width,
                        annotation.End.Y - deltaY / tangentLength * chord / height),
                };
            }
        }

        var head = arrowForHead.ArrowHead(width, height);
        var shaftX = head is { } h ? h.Shaft.X : endX;
        var shaftY = head is { } h2 ? h2.Shaft.Y : endY;

        var minX = Math.Min(startX, Math.Min(endX, shaftX));
        var maxX = Math.Max(startX, Math.Max(endX, shaftX));
        var minY = Math.Min(startY, Math.Min(endY, shaftY));
        var maxY = Math.Max(startY, Math.Max(endY, shaftY));

        if (head is { } headBounds)
        {
            minX = Math.Min(minX, Math.Min(headBounds.Left.X, headBounds.Right.X));
            maxX = Math.Max(maxX, Math.Max(headBounds.Left.X, headBounds.Right.X));
            minY = Math.Min(minY, Math.Min(headBounds.Left.Y, headBounds.Right.Y));
            maxY = Math.Max(maxY, Math.Max(headBounds.Left.Y, headBounds.Right.Y));
        }

        (double X, double Y)[]? curvePixels = null;
        if (curve is not null)
        {
            curvePixels = ToPixelPoints(curve, width, height);
            foreach (var p in curvePixels)
            {
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }
        }

        var pad = halfStroke + 2.0;
        var x0 = Math.Clamp((int)Math.Floor(minX - pad), 0, width);
        var x1 = Math.Clamp((int)Math.Ceiling(maxX + pad), x0, width);
        var y0 = Math.Clamp((int)Math.Floor(minY - pad), 0, height);
        var y1 = Math.Clamp((int)Math.Ceiling(maxY + pad), y0, height);
        if (x1 <= x0 || y1 <= y0) return;

        var boxW = x1 - x0;
        var boxH = y1 - y0;
        var mask = ArrayPool<byte>.Shared.Rent(checked(boxW * boxH));
        Array.Clear(mask, 0, boxW * boxH);
        try
        {
            if (curvePixels is not null)
            {
                for (var i = 1; i < curvePixels.Length; i++)
                    StampRoundSegment(mask, x0, y0, boxW, boxH, curvePixels[i - 1].X, curvePixels[i - 1].Y, curvePixels[i].X, curvePixels[i].Y, halfStroke);
            }
            else
            {
                StampFlatSegment(mask, x0, y0, boxW, boxH, startX, startY, shaftX, shaftY, stroke);
            }

            if (head is { } triangle)
                StampFilledTriangle(mask, x0, y0, boxW, boxH, endX, endY, triangle.Left.X, triangle.Left.Y, triangle.Right.X, triangle.Right.Y);

            var (b, g, r) = UnpackBgr(annotation.Color);
            BlendMask(workingPixels, width, x0, y0, boxW, boxH, mask, b, g, r, 1.0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(mask);
        }
    }

    private static void DrawPixelPolyline(
        byte[] workingPixels,
        int width,
        int height,
        (double X, double Y)[] points,
        double stroke,
        uint color,
        bool dashed)
    {
        if (points.Length == 0) return;
        var radius = stroke * 0.5;
        if (!TryComputePixelPointsBounds(points, width, height, radius + 1.5, out var x0, out var y0, out var x1, out var y1))
            return;

        var boxW = x1 - x0;
        var boxH = y1 - y0;
        var mask = ArrayPool<byte>.Shared.Rent(checked(boxW * boxH));
        Array.Clear(mask, 0, boxW * boxH);
        try
        {
            if (points.Length == 1)
            {
                StampRoundSegment(mask, x0, y0, boxW, boxH, points[0].X, points[0].Y, points[0].X, points[0].Y, radius);
            }
            else if (!dashed)
            {
                for (var i = 1; i < points.Length; i++)
                    StampRoundSegment(mask, x0, y0, boxW, boxH, points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y, radius);
            }
            else
            {
                var dashLen = 4.0 * stroke;
                var period = 7.0 * stroke;
                var arc = 0.0;
                for (var i = 1; i < points.Length; i++)
                {
                    var ax = points[i - 1].X;
                    var ay = points[i - 1].Y;
                    var dx = points[i].X - ax;
                    var dy = points[i].Y - ay;
                    var segLen = Math.Sqrt(dx * dx + dy * dy);
                    if (segLen < 1e-6) continue;

                    var k = Math.Max(0, (int)Math.Floor(arc / period));
                    while (k * period < arc + segLen)
                    {
                        var d0 = Math.Max(arc, k * period);
                        var d1 = Math.Min(arc + segLen, k * period + dashLen);
                        if (d1 > d0)
                        {
                            var t0 = (d0 - arc) / segLen;
                            var t1 = (d1 - arc) / segLen;
                            StampFlatSegment(mask, x0, y0, boxW, boxH, ax + dx * t0, ay + dy * t0, ax + dx * t1, ay + dy * t1, stroke);
                        }
                        k++;
                    }
                    arc += segLen;
                }
            }

            var (b, g, r) = UnpackBgr(color);
            BlendMask(workingPixels, width, x0, y0, boxW, boxH, mask, b, g, r, 1.0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(mask);
        }
    }

    private static (double X, double Y)[] ToPixelPoints(CapturePoint[] points, int width, int height)
    {
        var result = new (double X, double Y)[points.Length];
        for (var i = 0; i < points.Length; i++)
            result[i] = (points[i].X * width, points[i].Y * height);
        return result;
    }

    private static (double X, double Y)[] BuildWavyPoints(
        CapturePoint[] points,
        CapturePoint start,
        CapturePoint end,
        int width,
        int height,
        double stroke)
    {
        var deltaX = (end.X - start.X) * width;
        var deltaY = (end.Y - start.Y) * height;
        var length = Math.Max(1.0, Math.Sqrt(deltaX * deltaX + deltaY * deltaY));
        var nx = -deltaY / length;
        var ny = deltaX / length;

        var result = new (double X, double Y)[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var wave = Math.Sin(i * Math.PI / 2.0) * stroke * 1.2;
            result[i] = (points[i].X * width + nx * wave, points[i].Y * height + ny * wave);
        }
        return result;
    }

    private static bool TryComputePointsBounds(
        CapturePoint[] points,
        int width,
        int height,
        double expand,
        out int x0,
        out int y0,
        out int x1,
        out int y1)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var p in points)
        {
            var px = p.X * width;
            var py = p.Y * height;
            if (!double.IsFinite(px) || !double.IsFinite(py)) continue;
            if (px < minX) minX = px;
            if (py < minY) minY = py;
            if (px > maxX) maxX = px;
            if (py > maxY) maxY = py;
        }
        return ClampBounds(minX, minY, maxX, maxY, width, height, expand, out x0, out y0, out x1, out y1);
    }

    private static bool TryComputePixelPointsBounds(
        (double X, double Y)[] points,
        int width,
        int height,
        double expand,
        out int x0,
        out int y0,
        out int x1,
        out int y1)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var p in points)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        return ClampBounds(minX, minY, maxX, maxY, width, height, expand, out x0, out y0, out x1, out y1);
    }

    private static bool ClampBounds(
        double minX, double minY, double maxX, double maxY,
        int width, int height, double expand,
        out int x0, out int y0, out int x1, out int y1)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(maxX) || !double.IsFinite(maxY))
        {
            x0 = y0 = x1 = y1 = 0;
            return false;
        }
        x0 = Math.Clamp((int)Math.Floor(minX - expand), 0, width);
        y0 = Math.Clamp((int)Math.Floor(minY - expand), 0, height);
        x1 = Math.Clamp((int)Math.Ceiling(maxX + expand), x0, width);
        y1 = Math.Clamp((int)Math.Ceiling(maxY + expand), y0, height);
        return x1 > x0 && y1 > y0;
    }

    private static void StampRoundSegment(
        byte[] mask, int boxX, int boxY, int boxW, int boxH,
        double ax, double ay, double bx, double by, double radius)
    {
        if (!double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(bx) || !double.IsFinite(by))
            return;
        var expand = radius + 1.5;
        var sx0 = Math.Clamp((int)Math.Floor(Math.Min(ax, bx) - expand) - boxX, 0, boxW - 1);
        var sx1 = Math.Clamp((int)Math.Ceiling(Math.Max(ax, bx) + expand) - boxX, 0, boxW - 1);
        var sy0 = Math.Clamp((int)Math.Floor(Math.Min(ay, by) - expand) - boxY, 0, boxH - 1);
        var sy1 = Math.Clamp((int)Math.Ceiling(Math.Max(ay, by) + expand) - boxY, 0, boxH - 1);
        if (sx1 < sx0 || sy1 < sy0) return;

        var dx = bx - ax;
        var dy = by - ay;
        var lenSq = dx * dx + dy * dy;
        var limit = radius + 0.5;
        var limitSq = limit * limit;

        for (var py = sy0; py <= sy1; py++)
        {
            var cy = boxY + py + 0.5;
            var rowBase = py * boxW;
            for (var px = sx0; px <= sx1; px++)
            {
                var cx = boxX + px + 0.5;
                var t = lenSq == 0 ? 0.0 : Math.Clamp(((cx - ax) * dx + (cy - ay) * dy) / lenSq, 0.0, 1.0);
                var distX = cx - ax - t * dx;
                var distY = cy - ay - t * dy;
                var distSq = distX * distX + distY * distY;
                if (distSq > limitSq) continue;
                var coverage = (byte)Math.Clamp((int)Math.Round((limit - Math.Sqrt(distSq)) * 255.0), 0, 255);
                if (coverage > mask[rowBase + px]) mask[rowBase + px] = coverage;
            }
        }
    }

    private static void StampFlatSegment(
        byte[] mask, int boxX, int boxY, int boxW, int boxH,
        double ax, double ay, double bx, double by, double stroke)
    {
        var dx = bx - ax;
        var dy = by - ay;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6) return;

        var len = Math.Sqrt(lenSq);
        var ux = dx / len;
        var uy = dy / len;
        var halfWidth = stroke * 0.5;
        var expand = halfWidth + 1.5;

        var sx0 = Math.Clamp((int)Math.Floor(Math.Min(ax, bx) - expand) - boxX, 0, boxW - 1);
        var sx1 = Math.Clamp((int)Math.Ceiling(Math.Max(ax, bx) + expand) - boxX, 0, boxW - 1);
        var sy0 = Math.Clamp((int)Math.Floor(Math.Min(ay, by) - expand) - boxY, 0, boxH - 1);
        var sy1 = Math.Clamp((int)Math.Ceiling(Math.Max(ay, by) + expand) - boxY, 0, boxH - 1);
        if (sx1 < sx0 || sy1 < sy0) return;

        for (var py = sy0; py <= sy1; py++)
        {
            var cy = boxY + py + 0.5 - ay;
            var rowBase = py * boxW;
            for (var px = sx0; px <= sx1; px++)
            {
                var cx = boxX + px + 0.5 - ax;
                var proj = cx * ux + cy * uy;
                var perp = Math.Abs(-cx * uy + cy * ux);
                var dPerp = perp - halfWidth;
                var dAxis = Math.Max(-proj, proj - len);
                if (dPerp >= 0.5 || dAxis >= 0.5) continue;
                var sdf = (dAxis > 0 && dPerp > 0) ? Math.Sqrt(dAxis * dAxis + dPerp * dPerp) : Math.Max(dAxis, dPerp);
                var coverage = (byte)Math.Clamp((int)Math.Round(Math.Clamp(0.5 - sdf, 0.0, 1.0) * 255.0), 0, 255);
                if (coverage > mask[rowBase + px]) mask[rowBase + px] = coverage;
            }
        }
    }

    private static void StampFilledTriangle(
        byte[] mask, int boxX, int boxY, int boxW, int boxH,
        double x0p, double y0p, double x1p, double y1p, double x2p, double y2p)
    {
        var minX = Math.Min(x0p, Math.Min(x1p, x2p));
        var maxX = Math.Max(x0p, Math.Max(x1p, x2p));
        var minY = Math.Min(y0p, Math.Min(y1p, y2p));
        var maxY = Math.Max(y0p, Math.Max(y1p, y2p));

        var sx0 = Math.Clamp((int)Math.Floor(minX - 1.5) - boxX, 0, boxW - 1);
        var sx1 = Math.Clamp((int)Math.Ceiling(maxX + 1.5) - boxX, 0, boxW - 1);
        var sy0 = Math.Clamp((int)Math.Floor(minY - 1.5) - boxY, 0, boxH - 1);
        var sy1 = Math.Clamp((int)Math.Ceiling(maxY + 1.5) - boxY, 0, boxH - 1);
        if (sx1 < sx0 || sy1 < sy0) return;

        var e0x = x1p - x0p; var e0y = y1p - y0p;
        var e1x = x2p - x1p; var e1y = y2p - y1p;
        var e2x = x0p - x2p; var e2y = y0p - y2p;
        var e0LenSq = e0x * e0x + e0y * e0y;
        var e1LenSq = e1x * e1x + e1y * e1y;
        var e2LenSq = e2x * e2x + e2y * e2y;

        for (var py = sy0; py <= sy1; py++)
        {
            var cy = boxY + py + 0.5;
            var rowBase = py * boxW;
            for (var px = sx0; px <= sx1; px++)
            {
                var cx = boxX + px + 0.5;
                var c0 = e0x * (cy - y0p) - e0y * (cx - x0p);
                var c1 = e1x * (cy - y1p) - e1y * (cx - x1p);
                var c2 = e2x * (cy - y2p) - e2y * (cx - x2p);
                var inside = (c0 >= 0 && c1 >= 0 && c2 >= 0) || (c0 <= 0 && c1 <= 0 && c2 <= 0);

                var d0 = PointToSegmentSq(cx, cy, x0p, y0p, e0x, e0y, e0LenSq);
                var d1 = PointToSegmentSq(cx, cy, x1p, y1p, e1x, e1y, e1LenSq);
                var d2 = PointToSegmentSq(cx, cy, x2p, y2p, e2x, e2y, e2LenSq);
                var dist = Math.Sqrt(Math.Min(d0, Math.Min(d1, d2)));
                var sdf = inside ? -dist : dist;
                if (sdf >= 0.5) continue;
                var coverage = (byte)Math.Clamp((int)Math.Round(Math.Clamp(0.5 - sdf, 0.0, 1.0) * 255.0), 0, 255);
                if (coverage > mask[rowBase + px]) mask[rowBase + px] = coverage;
            }
        }
    }

    private static double PointToSegmentSq(double px, double py, double ax, double ay, double dx, double dy, double lenSq)
    {
        var t = lenSq == 0 ? 0.0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
        var vx = px - ax - t * dx;
        var vy = py - ay - t * dy;
        return vx * vx + vy * vy;
    }

    private static double ComputeDashAxisDistance(double proj, double totalLen, double dashLen, double period)
    {
        var k0 = Math.Max(0, (int)Math.Floor(proj / period) - 1);
        var best = double.PositiveInfinity;
        for (var k = k0; k <= k0 + 2; k++)
        {
            var start = k * period;
            if (start >= totalLen) break;
            var end = Math.Min(totalLen, start + dashLen);
            var d = Math.Max(start - proj, proj - end);
            if (d < best) best = d;
        }
        return best;
    }

    private static void BlendMask(
        byte[] workingPixels, int width,
        int boxX, int boxY, int boxW, int boxH,
        byte[] mask, byte b, byte g, byte r, double opacity)
    {
        for (var py = 0; py < boxH; py++)
        {
            var rowBase = (boxY + py) * width;
            var maskBase = py * boxW;
            for (var px = 0; px < boxW; px++)
            {
                var cov = mask[maskBase + px];
                if (cov == 0) continue;
                var alpha = (cov / 255.0) * opacity;
                BlendPixel(workingPixels, (rowBase + boxX + px) * 4, b, g, r, alpha);
            }
        }
    }

    private static void BlendPixel(byte[] pixels, int offset, byte b, byte g, byte r, double alpha)
    {
        if (alpha <= 0) return;
        if (alpha >= 1.0)
        {
            pixels[offset] = b;
            pixels[offset + 1] = g;
            pixels[offset + 2] = r;
            pixels[offset + 3] = 255;
            return;
        }
        var inv = 1.0 - alpha;
        pixels[offset] = (byte)Math.Clamp((int)Math.Round(pixels[offset] * inv + b * alpha), 0, 255);
        pixels[offset + 1] = (byte)Math.Clamp((int)Math.Round(pixels[offset + 1] * inv + g * alpha), 0, 255);
        pixels[offset + 2] = (byte)Math.Clamp((int)Math.Round(pixels[offset + 2] * inv + r * alpha), 0, 255);
        pixels[offset + 3] = 255;
    }

    private static (byte B, byte G, byte R) UnpackBgr(uint color) =>
        ((byte)(color & 0xFF), (byte)((color >> 8) & 0xFF), (byte)((color >> 16) & 0xFF));
}
