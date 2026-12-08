using System.Diagnostics;
using PastePlus.Core.Services;

namespace PastePlus.App;

public static class AppInfo
{
    /// <summary>设置页显示的版本，格式与 mac 版一致：v0.1.0 (1) 或 v0.17.0-beta.1 (31)。</summary>
    public static string VersionLabel
    {
        get
        {
            var info = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
            return $"v{ReadSemver(info)} ({info.FilePrivatePart})";
        }
    }

    /// <summary>通知里用的版本号：0.9.9 或 0.17.0-beta.1。</summary>
    public static string Version
    {
        get
        {
            var info = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
            return ReadSemver(info);
        }
    }

    public static bool IsBeta => UpdateAnnouncementPolicy.IsBetaVersion(Version);

    private static string ReadSemver(FileVersionInfo info)
    {
        var product = info.ProductVersion?.Trim();
        if (!string.IsNullOrEmpty(product))
        {
            var plus = product.IndexOf('+');
            var clean = plus >= 0 ? product[..plus] : product;
            if (!string.IsNullOrWhiteSpace(clean)) return clean;
        }
        return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
    }

    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "PastePlus.ico");
}
