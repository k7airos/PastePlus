#if PASTEPLUS_DEBUG_TOOLS
namespace PastePlus.Core.DebugTools;

/// <summary>
/// 调试数据目录安全规则（纯逻辑，对齐 macOS DebugDataDirectoryPolicy）：
/// 调试版只在与正式数据目录不重叠的隔离目录里开放控制通道与数据重置，且必须是空目录或带自身标记文件。
/// </summary>
public static class DebugDataDirectoryPolicy
{
    public const string MarkerFileName = ".pasteplus-debug-data";

    private static readonly HashSet<string> PreservedEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "run",
        "Logs",
        MarkerFileName,
    };

    private static readonly HashSet<string> IgnorableEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini",
        "Thumbs.db",
        ".DS_Store",
    };

    public enum Verdict
    {
        /// <summary>已有标记文件的调试目录，直接使用。</summary>
        Use,
        /// <summary>新建或空目录，写入标记后使用。</summary>
        Claim,
        RefuseOverlapsProduction,
        RefuseNotDirectory,
        RefuseForeignContents,
    }

    public static Verdict Evaluate(
        string candidatePath,
        IReadOnlyList<string> productionPaths,
        bool exists,
        bool isDirectory,
        IReadOnlyList<string> entryNames)
    {
        foreach (var production in productionPaths)
        {
            if (string.IsNullOrWhiteSpace(production)) continue;
            if (Overlaps(candidatePath, production)) return Verdict.RefuseOverlapsProduction;
        }
        if (!exists) return Verdict.Claim;
        if (!isDirectory) return Verdict.RefuseNotDirectory;
        if (entryNames.Any(name => name.Equals(MarkerFileName, StringComparison.OrdinalIgnoreCase)))
            return Verdict.Use;

        var meaningful = entryNames.Where(name => !IgnorableEntries.Contains(name)).ToArray();
        return meaningful.Length == 0 ? Verdict.Claim : Verdict.RefuseForeignContents;
    }

    /// <summary>两个路径相同或一方为另一方的上级目录（按路径分段大小写不敏感比较）。</summary>
    public static bool Overlaps(string lhs, string rhs)
    {
        var left = SplitSegments(lhs);
        var right = SplitSegments(rhs);
        if (left.Length == 0 || right.Length == 0) return false;
        var shorter = Math.Min(left.Length, right.Length);
        for (var i = 0; i < shorter; i++)
        {
            if (!left[i].Equals(right[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary><paramref name="path"/> 是否严格位于 <paramref name="rootPath"/> 内部。</summary>
    public static bool Contains(string path, string rootPath)
    {
        var candidate = SplitSegments(path);
        var root = SplitSegments(rootPath);
        if (root.Length == 0 || candidate.Length <= root.Length) return false;
        for (var i = 0; i < root.Length; i++)
        {
            if (!candidate[i].Equals(root[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>重置调试数据时允许删除的顶层条目（保留 run、Logs 和标记文件）。</summary>
    public static IReadOnlyList<string> RemovableEntryNames(IEnumerable<string> entryNames) =>
        [.. entryNames.Where(name => !PreservedEntries.Contains(name))];

    private static string[] SplitSegments(string path)
    {
        var normalized = path.Trim().Replace('/', '\\');
        if (normalized.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[8..];
        }
        else if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal)
                 || normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            normalized = normalized[4..];
        }

        var rawSegments = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var resolved = new List<string>(rawSegments.Length);
        foreach (var segment in rawSegments)
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                // 保留盘符段（如 C:），避免越过根目录弹出盘符。
                if (resolved.Count > 1 || (resolved.Count == 1 && !resolved[0].EndsWith(':')))
                {
                    resolved.RemoveAt(resolved.Count - 1);
                }
                continue;
            }
            resolved.Add(segment);
        }
        return [.. resolved];
    }
}
#endif
