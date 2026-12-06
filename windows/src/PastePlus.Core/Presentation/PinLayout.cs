namespace PastePlus.Core.Presentation;

public static class PinLayout
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 5.0;
    public const double MinOpacity = 0.2;
    public const double MaxOpacity = 1.0;
    public const double DefaultOpacity = 1.0;
    public const int MinimumVisibleEdgePx = 40;

    public static readonly double[] OpacityPresets = [1.0, 0.8, 0.6, 0.4, 0.2];

    public static double InitialZoom(int width, int height, int workWidth, int workHeight, double displayScale, bool originalSize)
    {
        if (originalSize) return 1;
        return Math.Min(1, Math.Min(Math.Min(520 * displayScale / width, 720 * displayScale / height),
            Math.Min((double)workWidth / width, (double)workHeight / height)));
    }

    public static double ClampZoom(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinZoom, MaxZoom) : 1.0;

    public static double ClampOpacity(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinOpacity, MaxOpacity) : DefaultOpacity;

    public static double StepOpacityByWheel(double current, int wheelDelta, double stepPerNotch = 0.05)
    {
        var baseOpacity = ClampOpacity(current);
        var next = baseOpacity + (wheelDelta / 120.0) * stepPerNotch;
        return ClampOpacity(Math.Round(next * 100.0) / 100.0);
    }

    public static (double CenterX, double CenterY) ClampCenterToWorkArea(
        double centerX,
        double centerY,
        int contentWidthPx,
        int contentHeightPx,
        double zoom,
        int areaX,
        int areaY,
        int areaWidth,
        int areaHeight)
    {
        var safeZoom = ClampZoom(zoom);
        var width = Math.Max(16, (int)Math.Round(Math.Max(1, contentWidthPx) * safeZoom));
        var height = Math.Max(16, (int)Math.Round(Math.Max(1, contentHeightPx) * safeZoom));
        var x = double.IsFinite(centerX) ? (int)Math.Round(centerX - width / 2.0) : areaX + (areaWidth - width) / 2;
        var y = double.IsFinite(centerY) ? (int)Math.Round(centerY - height / 2.0) : areaY + (areaHeight - height) / 2;

        var minX = areaX + MinimumVisibleEdgePx - width;
        var maxX = areaX + areaWidth - MinimumVisibleEdgePx;
        var minY = areaY + MinimumVisibleEdgePx - height;
        var maxY = areaY + areaHeight - MinimumVisibleEdgePx;

        x = minX <= maxX ? Math.Clamp(x, minX, maxX) : areaX + (areaWidth - width) / 2;
        y = minY <= maxY ? Math.Clamp(y, minY, maxY) : areaY + (areaHeight - height) / 2;
        return (x + width / 2.0, y + height / 2.0);
    }
}
