using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using PastePlus.Core.Diagnostics;

namespace PastePlus.App.Services;

/// <summary>
/// 系统通知，使用 Windows App SDK 的 App Notification。旧式托盘气泡在勿扰模式下会被系统直接丢弃，
/// 新式通知即使没有弹出横幅，也会留在通知中心。注册失败时退回托盘气泡。
/// </summary>
internal sealed class Notifier : IDisposable
{
    private readonly Action<string, string> _fallback;
    private readonly Action<Uri>? _openUrl;
    private readonly Action<string>? _revealPath;
    private bool _registered;

    public Notifier(Action<string, string> fallback, Action<Uri>? openUrl = null, Action<string>? revealPath = null)
    {
        _fallback = fallback;
        _openUrl = openUrl;
        _revealPath = revealPath;
        try
        {
            // 必须在 Register 之前订阅：程序运行时点击通知会触发这个事件，否则系统会另起一个进程。
            AppNotificationManager.Default.NotificationInvoked += (_, args) =>
            {
                try
                {
                    if (args.Arguments.TryGetValue("url", out var raw)
                        && Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                        && ExternalLinks.IsTrustedChangelogUri(uri))
                    {
                        _openUrl?.Invoke(uri);
                    }
                    else if (args.Arguments.TryGetValue("reveal", out var revealPath)
                        && !string.IsNullOrWhiteSpace(revealPath))
                    {
                        _revealPath?.Invoke(revealPath);
                    }
                }
                catch (Exception error)
                {
                    Log.Error("处理系统通知点击失败", error);
                }
            };
            AppNotificationManager.Default.Register("PastePlus", new Uri(AppInfo.IconPath));
            _registered = true;
        }
        catch (Exception error)
        {
            Log.Error("注册系统通知失败，改用托盘气泡", error);
        }
    }

    public void Show(string title, string text)
    {
        if (_registered)
        {
            try
            {
                AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification());
                return;
            }
            catch (Exception error)
            {
                Log.Error("显示系统通知失败，改用托盘气泡", error);
            }
        }
        _fallback(title, text);
    }

    public void ShowWithLink(string title, string text, string actionLabel, Uri url) =>
        ShowWithArgument(title, text, actionLabel, "url", url.AbsoluteUri, "显示带操作按钮的系统通知失败，改用托盘气泡");

    public void ShowWithReveal(string title, string text, string actionLabel, string revealPath) =>
        ShowWithArgument(title, text, actionLabel, "reveal", revealPath, "显示带定位按钮的系统通知失败，改用托盘气泡");

    private void ShowWithArgument(string title, string text, string actionLabel, string argKey, string argValue, string errorContext)
    {
        if (_registered)
        {
            try
            {
                var notification = new AppNotificationBuilder()
                    .AddText(title)
                    .AddText(text)
                    .AddArgument(argKey, argValue)
                    .AddButton(new AppNotificationButton(actionLabel).AddArgument(argKey, argValue))
                    .BuildNotification();
                AppNotificationManager.Default.Show(notification);
                return;
            }
            catch (Exception error)
            {
                Log.Error(errorContext, error);
            }
        }
        _fallback(title, text);
    }

    /// <summary>卸载时清除通知的注册信息（显示名称、图标）。</summary>
    public static void RemoveRegistration()
    {
        try
        {
            AppNotificationManager.Default.UnregisterAll();
        }
        catch (Exception error)
        {
            Log.Error("清除系统通知注册失败", error);
        }
    }

    public void Dispose()
    {
        if (!_registered) return;
        _registered = false;
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception error)
        {
            Log.Error("注销系统通知失败", error);
        }
    }
}
