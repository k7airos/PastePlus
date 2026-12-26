using Velopack;
using Velopack.Locators;
using AppLog = PastePlus.Core.Diagnostics.Log;

namespace PastePlus.Updates;

/// <summary>Velopack 的更新管理器，补上两处：小包打完补丁后核对内容；下载失败时不删本机已有的完整包。</summary>
public class PackageUpdateManager(SignedFeedSource source, IVelopackLocator? locator = null) : UpdateManager(source, null, locator)
{
    /// <summary>已下载、等着安装的版本。下载更新的版本时先不删它，这期间用户重启仍能装上。</summary>
    public VelopackAsset? Pending { get; set; }

    /// <summary>抛出异常时 Velopack 会改为下载完整包。</summary>
    protected override async Task DownloadAndApplyDeltaUpdates(UpdateInfo updates, string targetFile, Action<int> progress, CancellationToken cancelToken)
    {
        await base.DownloadAndApplyDeltaUpdates(updates, targetFile, progress, cancelToken).ConfigureAwait(false);
        VerifyPatched(updates.TargetFullRelease, targetFile);
        AppLog.Info($"已用小包更新到 {updates.TargetFullRelease.Version}（{updates.DeltasToTarget.Sum(delta => delta.Size)} 字节，完整包 {updates.TargetFullRelease.Size} 字节）");
    }

    internal void VerifyPatched(VelopackAsset target, string file)
    {
        if (source.Deltas is not { } index || index.Version != target.Version || PackageContents.Digest(file) != index.Contents)
            throw new InvalidDataException($"用小包拼出的 {target.Version} 与发布的不一致");
    }

    /// <summary>
    /// Velopack 在下载失败后也会清理，这时 <paramref name="assetToKeep"/> 还不存在，原来的做法会删光所有包：
    /// 等着安装的版本没了，下次也没有起点可以用小包。
    /// </summary>
    protected override void CleanPackagesExcept(string? assetToKeep)
    {
        if (Locator.PackagesDir is not { } directory || !Directory.Exists(directory)) return;
        var finished = assetToKeep is not null && File.Exists(assetToKeep);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (finished) keep.Add(Path.GetFullPath(assetToKeep!));
        if (Pending is not null) keep.Add(Path.GetFullPath(PackagePath(directory, Pending)));
        foreach (var file in Directory.GetFiles(directory))
        {
            var isDelta = file.EndsWith("-delta.nupkg", StringComparison.OrdinalIgnoreCase);
            var isPackage = file.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase);
            if (!isPackage && !file.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) continue;
            if (isPackage && !isDelta && (!finished || keep.Contains(Path.GetFullPath(file)))) continue;
            Delete(file);
        }
    }

    /// <summary>换成更新的版本以后，删掉不再安装的那个包。</summary>
    public virtual void Discard(VelopackAsset asset)
    {
        if (Locator.PackagesDir is { } directory) Delete(PackagePath(directory, asset));
    }

    private static string PackagePath(string directory, VelopackAsset asset) => Path.Combine(directory, Path.GetFileName(asset.FileName));

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception error) { AppLog.Warn($"删除旧更新包失败：{error.Message}"); }
    }
}
