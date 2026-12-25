using Microsoft.Win32;
using PastePlus.Core.Presentation;
using PastePlus.Native.Windowing;

namespace PastePlus.Native.Capture;

/// <summary>
/// 按下快捷键那一刻的鼠标指针：热点的屏幕坐标和一份自己持有的指针句柄
/// （原窗口之后换了指针或销毁了它，这里仍然能画）。
/// </summary>
public sealed class CursorSnapshot : IDisposable
{
    internal CursorSnapshot(nint cursor, int x, int y) => (Cursor, X, Y) = (cursor, x, y);

    internal nint Cursor { get; private set; }
    public int X { get; }
    public int Y { get; }

    public void Dispose()
    {
        if (Cursor == 0) return;
        ScreenCapture.DestroyCursorCopy(Cursor);
        Cursor = 0;
    }
}

public static partial class ScreenCapture
{
    private const uint ImageCursor = 2;
    private const uint CopyFromResource = 0x4000;

    /// <summary>OCR_NORMAL 到 OCR_HELP：系统自带的指针形状。</summary>
    private static readonly int[] SystemCursorIds =
        [32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651];

    /// <summary>记下当前指针；指针被隐藏（打字、触屏、全屏程序）或读取失败时返回 null。很快，可以在界面线程调用。</summary>
    public static CursorSnapshot? SnapshotCursor()
    {
        var info = new CursorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info) || info.Flags != 1 || info.Cursor == 0) return null;
        var copy = CopyAtScreenSize(info.Cursor, info.X, info.Y);
        return copy == 0 ? null : new CursorSnapshot(copy, info.X, info.Y);
    }

    /// <summary>
    /// 拿到的句柄里的位图是标称大小，和屏幕上看到的不一定一样（高 DPI、系统里调大了指针）。
    /// 系统指针按所在显示器的实际大小从资源里重新取一份；程序自带的指针原样复制。
    /// </summary>
    private static nint CopyAtScreenSize(nint cursor, int x, int y)
    {
        if (SystemCursorIds.Any(id => LoadCursor(0, id) == cursor))
        {
            var size = CursorPatch.SystemCursorSize(CursorBaseSize(), WindowHelper.DpiForRect(x, y, 1, 1));
            var sized = CopyImage(cursor, ImageCursor, size, size, CopyFromResource);
            if (sized != 0) return sized;
        }
        return CopyIcon(cursor);
    }

    private static int CursorBaseSize()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors");
            return key?.GetValue("CursorBaseSize") is int size ? size : 32;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return 32;
        }
    }

    /// <summary>
    /// 把指针画到这张冻结画面的对应小块上，返回那一块；指针热点不在这块屏幕上时返回 null。
    /// <paramref name="frame"/> 本身不改。GDI 和 HDR 两条冻结路径产出的都是 BGRA，走同一段代码。
    /// </summary>
    public static CursorPatch? CursorPatchFor(CursorSnapshot snapshot, ScreenFrame frame)
    {
        if (snapshot.Cursor == 0
            || snapshot.X < frame.X || snapshot.Y < frame.Y
            || snapshot.X >= frame.X + frame.Width || snapshot.Y >= frame.Y + frame.Height
            || !GetIconInfo(snapshot.Cursor, out var icon)) return null;
        nint desktop = 0;
        nint memory = 0;
        nint bitmap = 0;
        nint previous = 0;
        try
        {
            var shape = new BitmapShape();
            var source = icon.Color != 0 ? icon.Color : icon.Mask;
            if (GetObject(source, System.Runtime.InteropServices.Marshal.SizeOf<BitmapShape>(), ref shape) == 0) return null;
            // 单色指针（例如文本光标）只有掩码位图，上下两半分别是 AND 和 XOR。
            var width = shape.Width;
            var height = icon.Color != 0 ? shape.Height : shape.Height / 2;
            var left = snapshot.X - frame.X - (int)icon.HotspotX;
            var top = snapshot.Y - frame.Y - (int)icon.HotspotY;
            if (CursorPatch.Clip(left, top, width, height, frame.Width, frame.Height) is not { } region) return null;

            var under = CursorPatch.Extract(frame.Pixels, frame.Width, region);
            var drawn = (byte[])under.Clone();
            desktop = GetDC(0);
            if (desktop == 0) return null;
            memory = CreateCompatibleDC(desktop);
            if (memory == 0) return null;
            bitmap = CreateCompatibleBitmap(desktop, region.Width, region.Height);
            if (bitmap == 0) return null;
            var info = CreateBgraBitmapInfo(region.Width, region.Height);
            if (SetDIBits(memory, bitmap, 0, (uint)region.Height, drawn, ref info, 0) != region.Height) return null;
            previous = SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1) return null;
            if (!DrawIconEx(memory, left - region.X, top - region.Y, snapshot.Cursor, 0, 0, 0, 0, 3)) return null;
            SelectObject(memory, previous);
            previous = 0;
            if (GetDIBits(memory, bitmap, 0, (uint)region.Height, drawn, ref info, 0) != region.Height) return null;
            // GDI 画指针时不维护透明度通道，沿用底图的，免得个别路径把指针当成透明。
            for (var offset = 3; offset < drawn.Length; offset += 4) drawn[offset] = under[offset];
            return new CursorPatch(region.X, region.Y, region.Width, region.Height, drawn);
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(memory, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            if (desktop != 0) ReleaseDC(0, desktop);
            if (icon.Mask != 0) DeleteObject(icon.Mask);
            if (icon.Color != 0) DeleteObject(icon.Color);
        }
    }

    internal static void DestroyCursorCopy(nint cursor) => DestroyCursor(cursor);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct BitmapShape
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public nint Bits;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "LoadCursorW")] private static partial nint LoadCursor(nint instance, nint name);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")] private static partial nint CopyImage(nint image, uint type, int width, int height, uint flags);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")] private static partial nint CopyIcon(nint icon);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")] [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] private static partial bool DestroyCursor(nint cursor);
    [System.Runtime.InteropServices.LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")] private static partial int GetObject(nint item, int size, ref BitmapShape shape);
}
