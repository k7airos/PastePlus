#if PASTEPLUS_DEBUG_TOOLS
using PastePlus.Core.DebugTools;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Storage;

namespace PastePlus.App.DebugTools;

/// <summary>
/// 调试会话管理器：解析调试启动参数、强制校验隔离数据目录、管理命名管道控制服务生命周期。
/// 仅在 PASTEPLUS_DEBUG_TOOLS 构建中编译。
/// </summary>
internal sealed class DebugToolsSession : IDisposable
{
    private DebugControlServer? _server;

    public DebugToolsSession(DebugLaunchOptions options)
    {
        Options = options;
    }

    public DebugLaunchOptions Options { get; }

    public bool IsIsolatedDataDirectory { get; private set; }

    public string? ActiveDataDirectory { get; private set; }

    /// <summary>若启用了隔离数据目录，返回其路径；同时验证不能与正式目录重叠且不得破坏已有陌生目录。</summary>
    public string? ResolveAndValidateDataDirectory(IReadOnlyList<string> productionPaths)
    {
        if (!Options.RequiresIsolatedDataDirectory && Options.DataDirectoryOverride is null)
            return null;

        var candidate = Options.DataDirectoryOverride ?? DebugControlClient.DefaultDataDirectory();
        var fullCandidate = Path.GetFullPath(candidate);
        var fullProductions = productionPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Path.GetFullPath)
            .ToArray();

        var exists = Directory.Exists(fullCandidate) || File.Exists(fullCandidate);
        var isDir = Directory.Exists(fullCandidate);
        IReadOnlyList<string> entries = isDir
            ? [.. Directory.EnumerateFileSystemEntries(fullCandidate).Select(Path.GetFileName).Where(n => n is not null)!]
            : Array.Empty<string>();

        var verdict = DebugDataDirectoryPolicy.Evaluate(fullCandidate, fullProductions, exists, isDir, entries);
        switch (verdict)
        {
            case DebugDataDirectoryPolicy.Verdict.Use:
                IsIsolatedDataDirectory = true;
                ActiveDataDirectory = fullCandidate;
                return fullCandidate;

            case DebugDataDirectoryPolicy.Verdict.Claim:
                Directory.CreateDirectory(fullCandidate);
                File.WriteAllText(
                    Path.Combine(fullCandidate, DebugDataDirectoryPolicy.MarkerFileName),
                    $"PastePlus Windows Debug Data Directory\ncreated={DateTimeOffset.UtcNow:O}\n");
                IsIsolatedDataDirectory = true;
                ActiveDataDirectory = fullCandidate;
                return fullCandidate;

            case DebugDataDirectoryPolicy.Verdict.RefuseOverlapsProduction:
                throw new InvalidOperationException(
                    $"Refusing to start debug tools: data directory '{fullCandidate}' overlaps the production data directory.");

            case DebugDataDirectoryPolicy.Verdict.RefuseNotDirectory:
                throw new InvalidOperationException(
                    $"Refusing to start debug tools: '{fullCandidate}' is not a directory.");

            case DebugDataDirectoryPolicy.Verdict.RefuseForeignContents:
                throw new InvalidOperationException(
                    $"Refusing to start debug tools: '{fullCandidate}' already has files and is missing '{DebugDataDirectoryPolicy.MarkerFileName}'. Pass an empty folder or a folder created by PastePlus Debug.");

            default:
                throw new InvalidOperationException("Invalid debug data directory verdict.");
        }
    }

    public void StartControlPlaneIfEnabled(DebugControlRouter router)
    {
        if (!Options.EnableControlPlane || _server is not null) return;
        if (!IsIsolatedDataDirectory || string.IsNullOrEmpty(ActiveDataDirectory))
        {
            throw new InvalidOperationException("--control-plane requires an isolated debug data directory.");
        }

        _server = new DebugControlServer(ActiveDataDirectory, Options.InstanceId, router.HandleAsync);
        _server.Start();
    }

    /// <summary>清空隔离调试目录里的数据库与附件，保留 run/Logs 与标记文件。</summary>
    public void ResetIsolatedContents()
    {
        if (!IsIsolatedDataDirectory || string.IsNullOrEmpty(ActiveDataDirectory))
            throw new InvalidOperationException("seed.reset requires an isolated debug data directory.");

        var entries = Directory.EnumerateFileSystemEntries(ActiveDataDirectory)
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToArray();

        foreach (var entry in DebugDataDirectoryPolicy.RemovableEntryNames(entries))
        {
            var fullPath = Path.Combine(ActiveDataDirectory, entry);
            try
            {
                if (Directory.Exists(fullPath)) Directory.Delete(fullPath, recursive: true);
                else if (File.Exists(fullPath)) File.Delete(fullPath);
            }
            catch (Exception error)
            {
                Log.Warn($"重置调试目录时跳过 {entry}：{error.Message}");
            }
        }
    }

    public void Dispose()
    {
        _server?.Dispose();
        _server = null;
    }
}
#endif
