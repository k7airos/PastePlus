using System.Diagnostics;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Records;

namespace PastePlus.Native.Shell;

/// <summary>在 Windows 文件资源管理器中定位并选中指定文件或目录。</summary>
public static class FileExplorer
{
    /// <summary>打开资源管理器并选中 <paramref name="path"/>；若目标已不存在则回退打开其父目录。</summary>
    public static bool Reveal(string? path)
    {
        var arguments = ClipboardRecordExport.BuildExplorerRevealArguments(path);
        if (arguments is null) return false;
        try
        {
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var explorer = !string.IsNullOrWhiteSpace(windowsDir)
                ? Path.Combine(windowsDir, "explorer.exe")
                : "explorer.exe";
            if (!File.Exists(explorer)) explorer = "explorer.exe";
            using var process = Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
            return process is not null;
        }
        catch (Exception error)
        {
            Log.Warn($"在资源管理器中显示失败：{error.Message}");
            return false;
        }
    }
}
