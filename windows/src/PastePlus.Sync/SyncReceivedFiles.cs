namespace PastePlus.Sync;

/// <summary>还有人用的文件：历史里的全部，其中收藏了的不受占用上限限制。</summary>
public sealed record SyncReceivedFileUse(IReadOnlyList<string> History, IReadOnlyList<string> Favorites);

/// <summary>从其他设备收到的文件。它们只存在这里，所以跟着历史走：卡片在，文件就在；卡片没了，文件也删掉。</summary>
/// <param name="syncDirectory">同步的状态目录。</param>
public sealed class SyncReceivedFiles(string syncDirectory)
{
    public const long DefaultLimit = 2L << 30;

    private readonly string _marker = $"{Path.DirectorySeparatorChar}{Path.GetFileName(Path.TrimEndingDirectorySeparator(syncDirectory))}{Path.DirectorySeparatorChar}Received{Path.DirectorySeparatorChar}";

    /// <summary>刚收到的可能还没记进历史，或者正要粘贴，先留一小时。</summary>
    internal double Grace { get; init; } = 3600;
    internal long Limit { get; init; } = DefaultLimit;

    public string Directory { get; } = FolderIn(syncDirectory);

    internal static string FolderIn(string syncDirectory) => Path.Combine(syncDirectory, "Received");

    /// <summary>同一个文件夹可能有几种写法，例如经过链接，所以只看最后两层。</summary>
    public bool Contains(string path) => path.Contains(_marker, StringComparison.OrdinalIgnoreCase);

    public bool IsEmpty => !Folders().Any();

    /// <summary>一共占了多少。文件多时要数一会儿，不要在界面线程上调用。</summary>
    public long Size() => Folders().Sum(folder => SyncFolders.Size(folder.FullName));

    /// <summary>删掉历史里已经没有的；还超出上限时，从最早收到的开始删。</summary>
    public void Clean(SyncReceivedFileUse use)
    {
        var (wanted, favorites) = (Names(use.History), Names(use.Favorites));
        var kept = 0L;
        foreach (var folder in Folders().OrderByDescending(folder => folder.CreationTimeUtc))
        {
            if (favorites.Contains(folder.Name)) continue;
            var isRecent = (DateTime.UtcNow - folder.CreationTimeUtc).TotalSeconds < Grace;
            var isWanted = isRecent || wanted.Contains(folder.Name);
            if (isWanted) kept += SyncFolders.Size(folder.FullName);
            if (!isWanted || (kept > Limit && !isRecent)) SyncFolders.TryDelete(folder.FullName);
        }
    }

    /// <summary>每次收到的文件各有一个文件夹，要留就整个留下。</summary>
    private DirectoryInfo[] Folders()
    {
        try
        {
            return new DirectoryInfo(Directory) is { Exists: true } root ? root.GetDirectories() : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>路径里每一层的名字。收到的文件夹名都不一样，认名字就够了；比整段路径的话，换一种写法就会误删。</summary>
    private static HashSet<string> Names(IReadOnlyList<string> files) =>
        files.SelectMany(file => file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
