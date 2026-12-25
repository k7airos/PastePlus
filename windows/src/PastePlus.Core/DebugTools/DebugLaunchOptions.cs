#if PASTEPLUS_DEBUG_TOOLS
using System.Globalization;
using System.Text;

namespace PastePlus.Core.DebugTools;

/// <summary>
/// 调试版启动参数，对齐 macOS LaunchOptions.swift（命令行优先于 PASTEPLUS_* 环境变量）。
/// 正式版不编译此类型，发行包不接受任何自调试参数。
/// </summary>
public sealed record DebugLaunchOptions
{
    public const string DefaultDebugFolderName = "PastePlusData Debug";

    public string? DataDirectoryOverride { get; init; }
    public string InstanceId { get; init; } = "default";
    public bool DisableHotKeys { get; init; }
    public bool DisableClipboardMonitor { get; init; }
    public bool DisableUpdates { get; init; }
    public bool DisableTrayIcon { get; init; }
    public string? DemoSeedProfile { get; init; }
    public bool ResetSeed { get; init; }
    public bool EnableControlPlane { get; init; }

    /// <summary>是否请求了只能在隔离数据目录里运行的自调试能力。</summary>
    public bool RequiresIsolatedDataDirectory =>
        EnableControlPlane || DemoSeedProfile is not null || ResetSeed;

    public static DebugLaunchOptions Parse(
        IReadOnlyList<string> arguments,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        var dataDir = NonEmpty(getEnvironmentVariable("PASTEPLUS_DATA_DIR"));
        var explicitInstanceId = NonEmpty(getEnvironmentVariable("PASTEPLUS_INSTANCE_ID"));
        var disableHotKeys = IsTruthy(getEnvironmentVariable("PASTEPLUS_NO_HOTKEYS"));
        var disableClipboardMonitor = IsTruthy(getEnvironmentVariable("PASTEPLUS_NO_CLIPBOARD_MONITOR"));
        var disableUpdates = IsTruthy(getEnvironmentVariable("PASTEPLUS_NO_UPDATES"));
        var disableTrayIcon = IsTruthy(getEnvironmentVariable("PASTEPLUS_NO_TRAY"))
            || IsTruthy(getEnvironmentVariable("PASTEPLUS_NO_STATUS_ITEM"));
        var demoSeedProfile = NonEmpty(getEnvironmentVariable("PASTEPLUS_DEMO_SEED"));
        var resetSeed = IsTruthy(getEnvironmentVariable("PASTEPLUS_RESET_SEED"));
        var enableControlPlane = IsTruthy(getEnvironmentVariable("PASTEPLUS_CONTROL_PLANE"));

        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            switch (arg)
            {
                case "--data-dir":
                    if (i + 1 < arguments.Count) dataDir = NonEmpty(arguments[++i]);
                    break;
                case "--instance-id":
                    if (i + 1 < arguments.Count) explicitInstanceId = NonEmpty(arguments[++i]);
                    break;
                case "--demo-seed":
                    if (i + 1 < arguments.Count) demoSeedProfile = NonEmpty(arguments[++i]);
                    break;
                case "--no-hotkeys":
                    disableHotKeys = true;
                    break;
                case "--no-clipboard-monitor":
                    disableClipboardMonitor = true;
                    break;
                case "--no-updates":
                    disableUpdates = true;
                    break;
                case "--no-tray":
                case "--no-status-item":
                    disableTrayIcon = true;
                    break;
                case "--reset-seed":
                    resetSeed = true;
                    break;
                case "--control-plane":
                    enableControlPlane = true;
                    break;
                default:
                    if (SplitOption(arg, "--data-dir=") is { } dirValue) dataDir = NonEmpty(dirValue);
                    else if (SplitOption(arg, "--instance-id=") is { } instanceValue) explicitInstanceId = NonEmpty(instanceValue);
                    else if (SplitOption(arg, "--demo-seed=") is { } seedValue) demoSeedProfile = NonEmpty(seedValue);
                    break;
            }
        }

        var resolvedInstanceId = explicitInstanceId
            ?? (dataDir is not null ? $"dir-{StableHashHex(NormalizeForHash(dataDir))}" : "default");

        return new DebugLaunchOptions
        {
            DataDirectoryOverride = dataDir,
            InstanceId = resolvedInstanceId,
            DisableHotKeys = disableHotKeys,
            DisableClipboardMonitor = disableClipboardMonitor,
            DisableUpdates = disableUpdates,
            DisableTrayIcon = disableTrayIcon,
            DemoSeedProfile = demoSeedProfile,
            ResetSeed = resetSeed,
            EnableControlPlane = enableControlPlane,
        };
    }

    public static string ResolveDemoSeedLanguage(string? profile)
    {
        var normalized = (profile ?? "").Trim().ToLowerInvariant();
        return normalized switch
        {
            "en" or "english" or "en-us" or "en_us" or "showcase-en" or "showcase_en" => "en",
            "zh-hant" or "zh_hant" or "zh-tw" or "zh_tw" or "zh-hk" or "zh_hk" or "traditional" or "showcase-zh-hant" => "zh-Hant",
            _ => "zh-Hans",
        };
    }

    public static string StableHashHex(string input)
    {
        uint hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(input))
        {
            hash ^= b;
            hash *= 16777619u;
        }
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    private static string NormalizeForHash(string path) =>
        path.Trim().Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();

    private static string? NonEmpty(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static bool IsTruthy(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();
        return normalized is "1" or "true" or "yes" or "on";
    }

    private static string? SplitOption(string arg, string prefix) =>
        arg.StartsWith(prefix, StringComparison.Ordinal) ? arg[prefix.Length..] : null;
}
#endif
