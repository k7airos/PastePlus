using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Settings;
using PastePlus.Native.Windowing;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private Grid BuildMarkdownExportRow(AppSettings current)
    {
        var pathLabel = Label("", 11, _palette.TextMuted, FontWeights.Medium);
        pathLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        pathLabel.MaxWidth = 176;
        pathLabel.VerticalAlignment = VerticalAlignment.Center;

        Border resetButton = null!;
        void Refresh(string configured)
        {
            var custom = !string.IsNullOrWhiteSpace(configured);
            pathLabel.Text = custom ? configured : L("默认（下载）", "Default (Downloads)");
            ToolTipService.SetToolTip(pathLabel, custom ? configured : ExportPaths.SystemDownloads());
            resetButton.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        }

        resetButton = IconButton(_palette, Icons.Refresh, L("恢复默认（下载）", "Reset to Default (Downloads)"), () =>
        {
            _settings.Update(s => s with { MarkdownExportDirectoryPath = "" });
            Refresh("");
        });
        AutomationProperties.SetName(resetButton, L("恢复默认（下载）", "Reset to Default (Downloads)"));

        var changeButton = ActionButton(L("更改…", "Change…"), accent: false, () =>
        {
            if (ChooseMarkdownExportDirectory() is { } picked)
            {
                Refresh(picked);
            }
        });

        Refresh(current.MarkdownExportDirectoryPath);
        var control = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        control.Children.Add(pathLabel);
        control.Children.Add(changeButton);
        control.Children.Add(resetButton);

        return Row(
            L("Markdown 导出位置", "Markdown Export Location"),
            null,
            control,
            help: L("用于导出收藏夹的 Markdown 与本地图片目录。", "Used when exporting collections as Markdown with local images."));
    }

    private string? ChooseMarkdownExportDirectory()
    {
        try
        {
            var saved = _settings.Current.MarkdownExportDirectoryPath;
            var start = !string.IsNullOrWhiteSpace(saved) ? saved : ExportPaths.SystemDownloads();
            if (FolderDialog.Choose(
                Hwnd,
                L("选择收藏夹 Markdown 导出默认保存目录", "Choose Markdown Export Folder"),
                start,
                L("保存到这里", "Save Here")) is not { } picked)
            {
                return null;
            }
            _settings.Update(s => s with { MarkdownExportDirectoryPath = picked });
            return picked;
        }
        catch (Exception error)
        {
            Log.Error("选择 Markdown 导出位置失败", error);
            MessageBoxes.Error(Hwnd, "PastePlus", L($"无法打开文件夹选择框：{error.Message}", $"Unable to open folder picker: {error.Message}"));
            return null;
        }
    }
}
