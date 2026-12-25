namespace PastePlus.Core.Presentation;

/// <summary>
/// 画上鼠标指针后的那一小块像素（BGRA），坐标是冻结画面内的原始像素。
/// 冻结画面本身永远不带指针；显示指针就把这块补丁盖上去，隐藏就换回原图，
/// 这样文本光标这类与底图反色的指针也是对的（补丁是在底图上实际画出来的结果）。
/// </summary>
public sealed record CursorPatch(int X, int Y, int Width, int Height, byte[] Pixels)
{
    public bool IsValid => X >= 0 && Y >= 0 && Width > 0 && Height > 0
        && Pixels is not null && Pixels.LongLength == (long)Width * Height * 4;

    /// <summary>把指针图像所在矩形裁到画面内；完全在外面时返回 null。贴边时允许只剩 1 像素。</summary>
    public static CaptureRegion? Clip(int left, int top, int width, int height, int frameWidth, int frameHeight)
    {
        var x0 = Math.Max(0L, left);
        var y0 = Math.Max(0L, top);
        var x1 = Math.Min(frameWidth, (long)left + width);
        var y1 = Math.Min(frameHeight, (long)top + height);
        if (x1 <= x0 || y1 <= y0) return null;
        return new CaptureRegion((int)x0, (int)y0, (int)(x1 - x0), (int)(y1 - y0));
    }

    /// <summary>从画面里拷出一块；<paramref name="region"/> 必须已经裁到画面内。</summary>
    public static byte[] Extract(byte[] pixels, int frameWidth, CaptureRegion region)
    {
        var result = new byte[checked(region.Width * region.Height * 4)];
        for (var row = 0; row < region.Height; row++)
            Buffer.BlockCopy(pixels, ((region.Y + row) * frameWidth + region.X) * 4, result, row * region.Width * 4, region.Width * 4);
        return result;
    }

    /// <summary>
    /// 要显示的画面：需要指针且这张画面有指针时返回盖好补丁的副本，否则原样返回 <paramref name="plain"/>。
    /// 从不改动传入的数组，正在后台导出的那份画面不会被中途换掉。
    /// </summary>
    public static byte[] Compose(byte[] plain, int frameWidth, int frameHeight, CursorPatch? patch, bool show)
    {
        if (!show || patch is null || !patch.FitsIn(frameWidth, frameHeight)
            || plain.LongLength != (long)frameWidth * frameHeight * 4) return plain;
        var result = (byte[])plain.Clone();
        for (var row = 0; row < patch.Height; row++)
            Buffer.BlockCopy(patch.Pixels, row * patch.Width * 4, result, ((patch.Y + row) * frameWidth + patch.X) * 4, patch.Width * 4);
        return result;
    }

    public bool FitsIn(int frameWidth, int frameHeight) =>
        IsValid && (long)X + Width <= frameWidth && (long)Y + Height <= frameHeight;

    /// <summary>平移到另一张画面（跨屏合成时从单屏坐标换到合成图坐标），超出部分裁掉。</summary>
    public CursorPatch? Offset(int dx, int dy, int frameWidth, int frameHeight)
    {
        if (!IsValid || Clip(X + dx, Y + dy, Width, Height, frameWidth, frameHeight) is not { } region) return null;
        var source = new CaptureRegion(region.X - X - dx, region.Y - Y - dy, region.Width, region.Height);
        return new CursorPatch(region.X, region.Y, region.Width, region.Height, Extract(Pixels, Width, source));
    }

    /// <summary>
    /// 系统指针在屏幕上的边长（像素）：<paramref name="baseSize"/> 是系统设置里的指针大小（默认 32），
    /// 再按指针所在显示器的 DPI 放大。
    /// </summary>
    public static int SystemCursorSize(int baseSize, uint dpi)
    {
        var size = Math.Clamp(baseSize <= 0 ? 32 : baseSize, 16, 256);
        return (int)Math.Clamp(Math.Round(size * (dpi == 0 ? 96 : dpi) / 96.0), 16, 512);
    }
}
