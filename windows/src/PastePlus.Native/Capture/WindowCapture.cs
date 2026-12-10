using System.Runtime.InteropServices;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;

namespace PastePlus.Native.Capture;

public sealed record CapturedWindowFrame(nint Handle, CaptureRegion Bounds, byte[] Pixels);

/// <summary>
/// 独立抓取单个未最小化顶层窗口的 DWM 离屏合成画面（不受上方窗口遮挡，不改变系统窗口 Z 序，也不触发 WGC 黄框）。
/// 调用一律放在后台线程并带探活与超时保护，未响应或启用防截屏保护的窗口返回 null 由整屏冻结图兜底。
/// </summary>
public static partial class WindowCapture
{
    private const uint PwRenderFullContent = 0x00000002;
    private const uint SmtoBlockAndAbortIfHung = 0x0003;
    private const uint ProbeTimeoutMs = 80;
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromMilliseconds(250);
    private const int MaxDimension = 16_384;
    private const long MaxPixelCount = 64_000_000;

    public static async Task<CapturedWindowFrame?> CaptureAsync(nint window, CaptureRegion bounds)
    {
        if (window == 0 || !bounds.IsValid) return null;
        try
        {
            return await Task.Run(() => TryCapture(window, bounds)).WaitAsync(CaptureTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Warn($"独立窗口抓帧超时，回落合成画面：hwnd=0x{window:X}");
            return null;
        }
        catch (Exception error)
        {
            Log.Warn($"独立窗口抓帧失败，回落合成画面：hwnd=0x{window:X}，{error.Message}");
            return null;
        }
    }

    public static unsafe CapturedWindowFrame? TryCapture(nint window, CaptureRegion bounds)
    {
        if (window == 0 || !bounds.IsValid || !IsWindow(window) || IsIconic(window) || IsHungAppWindow(window))
            return null;

        if (SendMessageTimeoutW(window, 0, 0, 0, SmtoBlockAndAbortIfHung, ProbeTimeoutMs, out _) == 0)
            return null;

        if (!GetWindowRect(window, out var rect))
            return null;

        var rawWidth = rect.Right - rect.Left;
        var rawHeight = rect.Bottom - rect.Top;
        if (rawWidth <= 0 || rawHeight <= 0
            || rawWidth > MaxDimension || rawHeight > MaxDimension
            || (long)rawWidth * rawHeight > MaxPixelCount)
        {
            return null;
        }

        nint memoryDc = 0;
        nint dib = 0;
        nint previous = 0;
        try
        {
            memoryDc = CreateCompatibleDC(0);
            if (memoryDc == 0) return null;

            var info = new BitmapInfo
            {
                Size = 40,
                Width = rawWidth,
                Height = -rawHeight,
                Planes = 1,
                BitCount = 32,
            };
            dib = CreateDIBSection(memoryDc, ref info, 0, out var bits, 0, 0);
            if (dib == 0 || bits == 0) return null;

            previous = SelectObject(memoryDc, dib);
            if (previous == 0 || previous == -1) return null;

            if (!PrintWindow(window, memoryDc, PwRenderFullContent)
                && !PrintWindow(window, memoryDc, 0))
            {
                return null;
            }

            GdiFlush();

            var rawSpan = new ReadOnlySpan<byte>((void*)bits, checked(rawWidth * rawHeight * 4));
            var normalized = CaptureElementPolicy.NormalizeCapturedWindowPixels(
                rawSpan,
                rawWidth,
                rawHeight,
                bounds.X - rect.Left,
                bounds.Y - rect.Top,
                bounds.Width,
                bounds.Height);

            return normalized is null ? null : new CapturedWindowFrame(window, bounds, normalized);
        }
        finally
        {
            if (previous != 0 && previous != -1 && memoryDc != 0) SelectObject(memoryDc, previous);
            if (dib != 0) DeleteObject(dib);
            if (memoryDc != 0) DeleteDC(memoryDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsHungAppWindow(nint window);
    [LibraryImport("user32.dll")] private static partial nint SendMessageTimeoutW(nint window, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out WindowRect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint window, nint hdcBlt, uint flags);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint context);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint context, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint context, nint item);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint item);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint context);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GdiFlush();
}
