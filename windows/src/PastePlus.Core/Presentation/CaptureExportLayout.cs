namespace PastePlus.Core.Presentation;

public readonly record struct CaptureExportPadding(int Left, int Top, int Right, int Bottom)
{
    public bool HasAny => Left > 0 || Top > 0 || Right > 0 || Bottom > 0;
}

/// <summary>
/// 导出带标注截图时按标注几何估算可能超出选区边界的像素余量，并负责将渲染结果精确裁回选区尺寸。
/// 避免 WinUI RenderTargetBitmap 因视觉子树超出容器而被缩小或裁切。
/// </summary>
public static class CaptureExportLayout
{
    public const int MaxSidePadding = 400;

    public static CaptureExportPadding ComputePadding(IReadOnlyList<CaptureAnnotation> annotations, int regionWidth, int regionHeight)
    {
        if (regionWidth <= 0 || regionHeight <= 0 || annotations.Count == 0)
            return default;

        var minX = 0.0;
        var minY = 0.0;
        var maxX = (double)regionWidth;
        var maxY = (double)regionHeight;

        void Include(double x, double y, double margin = 0)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(margin))
                return;
            var pad = Math.Max(0, margin);
            if (x - pad < minX) minX = x - pad;
            if (y - pad < minY) minY = y - pad;
            if (x + pad > maxX) maxX = x + pad;
            if (y + pad > maxY) maxY = y + pad;
        }

        void IncludeEndpoints(CaptureAnnotation annotation, double margin)
        {
            Include(annotation.Start.X * regionWidth, annotation.Start.Y * regionHeight, margin);
            Include(annotation.End.X * regionWidth, annotation.End.Y * regionHeight, margin);
        }

        foreach (var annotation in annotations)
        {
            switch (annotation.Tool)
            {
                case CaptureTool.StepStamp:
                    Include(annotation.Start.X * regionWidth, annotation.Start.Y * regionHeight, annotation.StepStampRadius() + 2);
                    break;

                case CaptureTool.Mosaic:
                case CaptureTool.Eraser:
                    break;

                case CaptureTool.Text:
                    IncludeEndpoints(annotation, 2);
                    break;

                case CaptureTool.Rectangle:
                case CaptureTool.Ellipse:
                    IncludeEndpoints(annotation, Math.Max(2, annotation.Size * 0.5 + 1));
                    break;

                case CaptureTool.Highlighter:
                    if (annotation.HighlighterStyle == HighlighterStyle.Rectangle)
                    {
                        IncludeEndpoints(annotation, 1);
                    }
                    else
                    {
                        var highlighterMargin = annotation.Size * 0.5 + 2;
                        foreach (var point in annotation.Points)
                            Include(point.X * regionWidth, point.Y * regionHeight, highlighterMargin);
                    }
                    break;

                case CaptureTool.Pen:
                {
                    var penMargin = annotation.Size * 0.5 + (annotation.LineStyle == "wavy" ? annotation.Size * 1.2 : 0) + 2;
                    foreach (var point in annotation.Points)
                        Include(point.X * regionWidth, point.Y * regionHeight, penMargin);
                    break;
                }

                case CaptureTool.Line:
                {
                    var lineMargin = annotation.Size * 0.5 + (annotation.LineStyle == "wavy" ? annotation.Size * 1.2 : 0) + 2;
                    IncludeEndpoints(annotation, lineMargin);
                    break;
                }

                case CaptureTool.Arrow:
                {
                    var arrowMargin = annotation.Size * 0.5 + 2;
                    IncludeEndpoints(annotation, arrowMargin);
                    CaptureAnnotation arrowForHead;
                    if (annotation.Curvature != 0)
                    {
                        var curve = annotation.CurvePoints();
                        foreach (var point in curve)
                            Include(point.X * regionWidth, point.Y * regionHeight, arrowMargin);
                        var tangent = curve[^2];
                        var deltaX = (annotation.End.X - tangent.X) * regionWidth;
                        var deltaY = (annotation.End.Y - tangent.Y) * regionHeight;
                        var tangentLength = Math.Max(0.001, Math.Sqrt(deltaX * deltaX + deltaY * deltaY));
                        var chordX = (annotation.End.X - annotation.Start.X) * regionWidth;
                        var chordY = (annotation.End.Y - annotation.Start.Y) * regionHeight;
                        var chord = Math.Sqrt(chordX * chordX + chordY * chordY);
                        arrowForHead = annotation with
                        {
                            Start = new CapturePoint(
                                annotation.End.X - deltaX / tangentLength * chord / regionWidth,
                                annotation.End.Y - deltaY / tangentLength * chord / regionHeight),
                        };
                    }
                    else
                    {
                        arrowForHead = annotation;
                    }

                    if (arrowForHead.ArrowHead(regionWidth, regionHeight) is { } head)
                    {
                        Include(head.Left.X, head.Left.Y, 2);
                        Include(head.Right.X, head.Right.Y, 2);
                        Include(head.Shaft.X, head.Shaft.Y, 2);
                    }
                    break;
                }
            }

            if (annotation.Tool is not (CaptureTool.Text or CaptureTool.StepStamp) && annotation.SequenceNumber is not null)
            {
                var badge = CaptureSequenceBadge.For(annotation, regionWidth, regionHeight);
                Include(badge.CenterX, badge.CenterY, badge.Radius + 2);
            }
        }

        return new CaptureExportPadding(
            Left: ClampPadding(-minX),
            Top: ClampPadding(-minY),
            Right: ClampPadding(maxX - regionWidth),
            Bottom: ClampPadding(maxY - regionHeight));
    }

    private static int ClampPadding(double overhang) =>
        Math.Clamp((int)Math.Ceiling(Math.Max(0, overhang)), 0, MaxSidePadding);

    public static byte[] CropBgraPixels(byte[] source, int sourceWidth, int sourceHeight, int cropX, int cropY, int cropWidth, int cropHeight)
    {
        if (sourceWidth < 1 || sourceHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (cropWidth < 1 || cropHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(cropWidth));
        if (source.Length != checked(sourceWidth * sourceHeight * 4))
            throw new ArgumentException("像素缓冲区尺寸不匹配", nameof(source));

        var result = new byte[checked(cropWidth * cropHeight * 4)];
        if (cropX >= 0 && cropY >= 0
            && (long)cropX + cropWidth <= sourceWidth
            && (long)cropY + cropHeight <= sourceHeight)
        {
            var rowBytes = cropWidth * 4;
            for (var row = 0; row < cropHeight; row++)
            {
                var srcOffset = ((cropY + row) * sourceWidth + cropX) * 4;
                Buffer.BlockCopy(source, srcOffset, result, row * rowBytes, rowBytes);
            }
            return result;
        }

        for (var row = 0; row < cropHeight; row++)
        {
            var srcY = Math.Clamp(cropY + row, 0, sourceHeight - 1);
            var srcRowBase = srcY * sourceWidth;
            var dstRowBase = row * cropWidth;
            for (var column = 0; column < cropWidth; column++)
            {
                var srcX = Math.Clamp(cropX + column, 0, sourceWidth - 1);
                var srcOffset = (srcRowBase + srcX) * 4;
                var dstOffset = (dstRowBase + column) * 4;
                result[dstOffset] = source[srcOffset];
                result[dstOffset + 1] = source[srcOffset + 1];
                result[dstOffset + 2] = source[srcOffset + 2];
                result[dstOffset + 3] = source[srcOffset + 3];
            }
        }
        return result;
    }
}
