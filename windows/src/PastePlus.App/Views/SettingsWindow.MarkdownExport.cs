using Microsoft.UI.Xaml.Controls;
using PastePlus.Core.Settings;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private Grid BuildMarkdownExportRow(AppSettings current)
    {
        var row = FolderRow(
            L("Markdown 导出位置", "Markdown Export Location"),
            current.MarkdownExportDirectoryPath,
            L("选择收藏夹 Markdown 导出默认保存目录", "Choose Markdown Export Folder"),
            () => _settings.Current.MarkdownExportDirectoryPath,
            path => _settings.Update(s => s with { MarkdownExportDirectoryPath = path }),
            help: L("用于导出收藏夹的 Markdown 与本地图片目录。", "Used when exporting collections as Markdown with local images."));
        return row;
    }
}
