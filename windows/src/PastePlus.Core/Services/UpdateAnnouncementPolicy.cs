namespace PastePlus.Core.Services;

/// <summary>
/// 判断本次启动是否应该弹出“已更新到 vX.Y.Z”通知。
/// 覆盖空闲自动更新（带 --updated）、手动重启更新、退出后静默安装以及覆盖安装。
/// </summary>
public static class UpdateAnnouncementPolicy
{
    public static bool ShouldAnnounceUpdate(string? previousVersion, string currentVersion, bool launchedWithUpdatedFlag)
    {
        if (launchedWithUpdatedFlag) return true;
        if (string.IsNullOrWhiteSpace(previousVersion) || string.IsNullOrWhiteSpace(currentVersion)) return false;
        return CompareVersions(currentVersion, previousVersion) > 0;
    }

    public static int CompareVersions(string left, string right)
    {
        var (lMaj, lMin, lPat, lPre) = ParseSemver(left);
        var (rMaj, rMin, rPat, rPre) = ParseSemver(right);
        if (lMaj != rMaj) return lMaj.CompareTo(rMaj);
        if (lMin != rMin) return lMin.CompareTo(rMin);
        if (lPat != rPat) return lPat.CompareTo(rPat);

        var lHasPre = !string.IsNullOrEmpty(lPre);
        var rHasPre = !string.IsNullOrEmpty(rPre);
        if (!lHasPre && !rHasPre) return 0;
        if (!lHasPre) return 1;
        if (!rHasPre) return -1;

        var lParts = lPre!.Split('.');
        var rParts = rPre!.Split('.');
        var count = Math.Min(lParts.Length, rParts.Length);
        for (var index = 0; index < count; index++)
        {
            var lIsNum = int.TryParse(lParts[index], out var lNum);
            var rIsNum = int.TryParse(rParts[index], out var rNum);
            if (lIsNum && rIsNum)
            {
                var numCmp = lNum.CompareTo(rNum);
                if (numCmp != 0) return numCmp;
            }
            else if (lIsNum != rIsNum)
            {
                // SemVer 2.0: numeric identifiers always have lower precedence than non-numeric.
                return lIsNum ? -1 : 1;
            }
            else
            {
                var strCmp = StringComparer.OrdinalIgnoreCase.Compare(lParts[index], rParts[index]);
                if (strCmp != 0) return strCmp;
            }
        }
        return lParts.Length.CompareTo(rParts.Length);
    }

    public static bool IsBetaVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        var clean = version.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash < 0 || dash + 1 >= clean.Length) return false;
        return clean[(dash + 1)..].StartsWith("beta", StringComparison.OrdinalIgnoreCase);
    }

    private static (int Major, int Minor, int Patch, string? Prerelease) ParseSemver(string text)
    {
        var clean = text.Trim().TrimStart('v', 'V');
        var plus = clean.IndexOf('+');
        if (plus >= 0) clean = clean[..plus];
        string? prerelease = null;
        var dash = clean.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = dash + 1 < clean.Length ? clean[(dash + 1)..] : null;
            clean = clean[..dash];
        }
        var parts = clean.Split('.');
        var major = parts.Length > 0 && int.TryParse(parts[0], out var a) ? a : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var b) ? b : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var c) ? c : 0;
        return (major, minor, patch, prerelease);
    }
}
