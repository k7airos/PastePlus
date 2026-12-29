using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 设置窗口内的确认框和提示条，代替系统 MessageBox：
/// 不可逆操作用窗口内确认框（默认焦点在「取消」，Esc 只关它）；可撤销的删除直接执行，给 5 秒撤销条；
/// 出错和不能用的选择显示在底部提示条，8 秒后消失。
/// </summary>
public sealed partial class SettingsWindow
{
    private PanelConfirmationView? _confirmDialog;
    private Border? _notice;
    private UiTimer? _noticeTimer;
    private Action? _noticeUndo;

    private void ConfirmIrreversible(string title, string detail, string confirmText, Action confirm, ConfirmationTone tone = ConfirmationTone.Danger)
    {
        if (_closed || _confirmDialog is not null || _clearDialog is not null) return;
        var previous = _root.XamlRoot is null ? null : FocusManager.GetFocusedElement(_root.XamlRoot) as Control;
        void Close()
        {
            if (_confirmDialog is null) return;
            _root.Children.Remove(_confirmDialog.Element);
            _confirmDialog = null;
            previous?.Focus(FocusState.Programmatic);
        }
        _confirmDialog = new PanelConfirmationView(_palette, new PanelConfirmationConfig(
            title, detail, confirmText,
            OnConfirm: () => { Close(); confirm(); },
            OnCancel: Close,
            Tone: tone));
        Grid.SetColumnSpan(_confirmDialog.Element, 3);
        _root.Children.Add(_confirmDialog.Element);
    }

    private void ShowError(string message) => ShowNotice(message, Icons.Warning, _palette.Danger);

    private void ShowWarning(string message) => ShowNotice(message, Icons.Warning, _palette.Warning);

    private void ShowUndo(string message, Action undo) => ShowNotice(message, Icons.Delete, _palette.Danger, undo);

    private void ShowNotice(string message, string glyph, Color tint, Action? undo = null)
    {
        if (_closed) return;
        HideNotice();
        _noticeUndo = undo;

        var icon = Glyph(glyph, 12, tint);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var text = Label(message, 12, _palette.TextPrimary, FontWeights.SemiBold);
        text.TextWrapping = TextWrapping.Wrap;
        text.MaxWidth = 340;
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(icon);
        content.Children.Add(text);
        if (undo is not null)
        {
            var button = ActionButton(L("撤销 Ctrl+Z", "Undo Ctrl+Z"), accent: false, RunUndo);
            content.Children.Add(button);
        }
        content.Children.Add(IconButton(_palette, Icons.Close, L("关闭", "Close"), HideNotice, size: 24, iconSize: 10));

        _notice = new Border
        {
            Child = content,
            Padding = new Thickness(12, 6, 8, 6),
            Margin = new Thickness(16, 0, 16, 16),
            CornerRadius = new CornerRadius(_palette.CardCorner),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Palette.Brush(Palette.OpaqueComposite(_palette.BgElevated, _palette.BgBase)),
            BorderBrush = Palette.Brush(tint, 0.4),
            BorderThickness = new Thickness(1),
        };
        Grid.SetColumn(_notice, 2);
        _root.Children.Add(_notice);
        _noticeTimer ??= new UiTimer(DispatcherQueue, TimeSpan.FromSeconds(8), HideNotice);
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(undo is null ? 8 : 5);
        _noticeTimer.Start();
    }

    private void RunUndo()
    {
        var undo = _noticeUndo;
        HideNotice();
        undo?.Invoke();
    }

    private void HideNotice()
    {
        _noticeTimer?.Stop();
        _noticeUndo = null;
        if (_notice is not null) _root.Children.Remove(_notice);
        _notice = null;
    }

    /// <summary>确认框打开时键盘只归它；撤销条在时 Ctrl+Z 撤销（输入框里仍是撤销输入）。</summary>
    /// <returns>true 表示这个键到此为止，window 级快捷键不再处理。</returns>
    private bool HandleOverlayKey(KeyRoutedEventArgs args, bool ctrl)
    {
        if (_confirmDialog is not null || _clearDialog is not null)
        {
            args.Handled = _confirmDialog?.HandleKey(args.Key) == true || _clearDialog?.HandleKey(args.Key) == true;
            return true;
        }
        if (ctrl && args.Key == VirtualKey.Z && _noticeUndo is not null
            && _root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is not (TextBox or PasswordBox))
        {
            args.Handled = true;
            RunUndo();
            return true;
        }
        return false;
    }
}
