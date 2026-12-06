using System.Runtime.InteropServices;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace PastePlus.Native.Capture;

/// <summary>显示器的 HDR / 高级色彩状态与 SDR 白电平（nits），用于决定静态截图是否启用 HDR 色调映射。</summary>
public readonly record struct DisplayColorInfo(
    bool IsAdvancedColorSupported,
    bool IsHdrEnabled,
    double SdrWhiteLevelNits,
    string DeviceName,
    int Left,
    int Top,
    int Width,
    int Height)
{
    public double SdrWhiteScale => Math.Max(SdrWhiteLevelNits / HdrToneMapper.DefaultSdrWhiteLevelNits, 1.0);

    public static DisplayColorInfo SdrDefault { get; } = new(false, false, HdrToneMapper.DefaultSdrWhiteLevelNits, string.Empty, 0, 0, 0, 0);

    /// <summary>查询与指定虚拟桌面矩形相交面积最大的显示器的 HDR 与 SDR 白电平状态；失败时回落 SDR 默认值。</summary>
    public static unsafe DisplayColorInfo QueryForRect(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0) return SdrDefault;
        var rect = new RECT
        {
            left = x,
            top = y,
            right = x + width,
            bottom = y + height,
        };
        var monitor = PInvoke.MonitorFromRect(&rect, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONULL);
        return monitor.IsNull ? SdrDefault : QueryForMonitor((nint)monitor.Value);
    }

    /// <summary>查询指定 <c>HMONITOR</c> 的高级色彩状态与 SDR 白电平；失败时回落 SDR 默认值。</summary>
    public static unsafe DisplayColorInfo QueryForMonitor(nint monitorHandle)
    {
        if (monitorHandle == 0) return SdrDefault;
        try
        {
            var monitor = new HMONITOR((void*)monitorHandle);
            var monitorInfo = new MONITORINFOEXW
            {
                monitorInfo = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFOEXW) },
            };
            if (!PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&monitorInfo))
                return SdrDefault;

            var bounds = monitorInfo.monitorInfo.rcMonitor;
            var deviceName = ReadFixedString(monitorInfo.szDevice.AsReadOnlySpan());
            if (string.IsNullOrEmpty(deviceName))
                return SdrDefault;

            if (!TryGetActivePaths(out var paths))
                return SdrDefault;

            foreach (var path in paths)
            {
                var sourceName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME),
                        adapterId = path.sourceInfo.adapterId,
                        id = path.sourceInfo.id,
                    },
                };
                if (PInvoke.DisplayConfigGetDeviceInfo(&sourceName.header) != 0)
                    continue;

                var pathDeviceName = ReadFixedString(sourceName.viewGdiDeviceName.AsReadOnlySpan());
                if (!string.Equals(pathDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var (supported, hdrEnabled) = QueryAdvancedColorState(path.targetInfo.adapterId, path.targetInfo.id);
                var sdrWhiteNits = QuerySdrWhiteLevelNits(path.targetInfo.adapterId, path.targetInfo.id);

                return new DisplayColorInfo(
                    supported,
                    hdrEnabled,
                    sdrWhiteNits,
                    deviceName,
                    bounds.left,
                    bounds.top,
                    bounds.right - bounds.left,
                    bounds.bottom - bounds.top);
            }

            return SdrDefault;
        }
        catch (Exception error)
        {
            Log.Warn($"查询显示器色彩信息失败，按 SDR 处理：{error.Message}");
            return SdrDefault;
        }
    }

    private static unsafe bool TryGetActivePaths(out DISPLAYCONFIG_PATH_INFO[] paths)
    {
        paths = [];

        for (var attempt = 0; attempt < 3; attempt++)
        {
            uint pathCount = 0;
            uint modeCount = 0;
            var sizeStatus = PInvoke.GetDisplayConfigBufferSizes(
                QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS,
                &pathCount,
                &modeCount);
            if (sizeStatus != WIN32_ERROR.ERROR_SUCCESS || pathCount == 0)
                return false;

            var candidatePaths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var candidateModes = new DISPLAYCONFIG_MODE_INFO[Math.Max(modeCount, 1)];
            fixed (DISPLAYCONFIG_PATH_INFO* pPaths = candidatePaths)
            fixed (DISPLAYCONFIG_MODE_INFO* pModes = candidateModes)
            {
                var queryStatus = PInvoke.QueryDisplayConfig(
                    QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS,
                    &pathCount,
                    pPaths,
                    &modeCount,
                    pModes,
                    null);
                if (queryStatus == WIN32_ERROR.ERROR_SUCCESS)
                {
                    paths = pathCount == candidatePaths.Length
                        ? candidatePaths
                        : candidatePaths[..(int)pathCount];
                    return true;
                }
                if (queryStatus != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
                    return false;
            }
        }

        return false;
    }

    private static unsafe (bool Supported, bool HdrEnabled) QueryAdvancedColorState(LUID adapterId, uint targetId)
    {
        // Windows 11 24H2+ 提供 GET_ADVANCED_COLOR_INFO_2 (type = 15)，可区分 WCG/ACM 与真正 HDR；
        // 旧系统返回非 0，回落到 GET_ADVANCED_COLOR_INFO (type = 9)。
        const uint DisplayConfigAdvancedColorModeHdr = 2;
        var info2 = new DisplayConfigGetAdvancedColorInfo2
        {
            Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = (DISPLAYCONFIG_DEVICE_INFO_TYPE)15,
                size = (uint)sizeof(DisplayConfigGetAdvancedColorInfo2),
                adapterId = adapterId,
                id = targetId,
            },
        };
        if (PInvoke.DisplayConfigGetDeviceInfo(&info2.Header) == 0)
        {
            var supported2 = (info2.Value & 0x1u) != 0 || (info2.Value & 0x10u) != 0;
            var hdrActive = info2.ActiveColorMode == DisplayConfigAdvancedColorModeHdr;
            return (supported2, hdrActive);
        }

        var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO,
                size = (uint)sizeof(DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO),
                adapterId = adapterId,
                id = targetId,
            },
        };
        if (PInvoke.DisplayConfigGetDeviceInfo(&info.header) != 0)
            return (false, false);

        var flags = info.Anonymous.value;
        var supported = (flags & 0x1u) != 0;
        var advancedColorEnabled = (flags & 0x2u) != 0;
        var wideColorEnforced = (flags & 0x4u) != 0;
        var forceDisabled = (flags & 0x8u) != 0;
        return (supported, advancedColorEnabled && !wideColorEnforced && !forceDisabled);
    }

    private static unsafe double QuerySdrWhiteLevelNits(LUID adapterId, uint targetId)
    {
        var whiteLevel = new DISPLAYCONFIG_SDR_WHITE_LEVEL
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL,
                size = (uint)sizeof(DISPLAYCONFIG_SDR_WHITE_LEVEL),
                adapterId = adapterId,
                id = targetId,
            },
        };
        if (PInvoke.DisplayConfigGetDeviceInfo(&whiteLevel.header) != 0 || whiteLevel.SDRWhiteLevel == 0)
            return HdrToneMapper.DefaultSdrWhiteLevelNits;

        // SDRWhiteLevel 为 80 nits 的千分比：1000 => 80 nits，2500 => 200 nits。
        return whiteLevel.SDRWhiteLevel * HdrToneMapper.DefaultSdrWhiteLevelNits / 1000.0;
    }

    private static string ReadFixedString(ReadOnlySpan<char> buffer)
    {
        var nullIndex = buffer.IndexOf('\0');
        return (nullIndex >= 0 ? buffer[..nullIndex] : buffer).ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigGetAdvancedColorInfo2
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        public uint Value;
        public int ColorEncoding;
        public uint BitsPerColorChannel;
        public uint ActiveColorMode;
    }
}
