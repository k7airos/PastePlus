namespace PastePlus.Core.Presentation;

/// <summary>历史面板与晾衣架顶栏的尺寸（Design System 2.0 §6.1）。</summary>
public static class PanelToolbarLayout
{
    public const double ControlHeight = 28;
    public const double CollapsedHeight = 32;
    public const double NarrowSearchWidth = 200;
    public const double WideSearchWidth = 240;
    private const double WideViewport = 1440;

    /// <summary>窄屏用 200，宽屏放宽到 240。</summary>
    public static double SearchWidth(double viewportWidth) => viewportWidth >= WideViewport ? WideSearchWidth : NarrowSearchWidth;
}

/// <summary>托盘紧凑窗的网格：宽 360、边距 8、两列。</summary>
public static class TrayPanelLayout
{
    public const double Width = 360;
    public const double Height = 440;
    public const double Margin = 8;
    public const double Gap = 8;
    public const int Columns = 2;
    /// <summary>图片和二维码方格的边长：(360 - 16 - 8) / 2 = 168。</summary>
    public const double TileSide = (Width - 2 * Margin - (Columns - 1) * Gap) / Columns;
    /// <summary>二维码方格底部内容说明行的高度。</summary>
    public const double CaptionHeight = 20;
    public const double FolderTileHeight = 56;
    /// <summary>「全部收藏」的等高双行卡片。</summary>
    public const double FavoriteCardHeight = 68;
    public const double FavoriteThumbnailSide = 44;
}
