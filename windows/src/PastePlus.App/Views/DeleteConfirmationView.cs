using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>通用面板内非模态确认框的语义强调级别。</summary>
internal enum ConfirmationTone
{
    Danger,
    Warning,
    Primary,
}

/// <summary>通用面板内确认框的可选勾选条目。</summary>
internal sealed record PanelConfirmationOption(
    string Title,
    bool IsChecked = false,
    Action<bool>? OnChanged = null);

/// <summary>通用面板内非模态确认框配置（统管清空历史、批量删除、移除同步设备、退出同步、删除 AI 服务）。</summary>
internal sealed record PanelConfirmationConfig(
    string Title,
    string Detail,
    string ConfirmText,
    Action OnConfirm,
    Action OnCancel,
    string? CancelText = null,
    string? IconGlyph = null,
    ConfirmationTone Tone = ConfirmationTone.Danger,
    IReadOnlyList<PanelConfirmationOption>? Options = null,
    bool WithScrim = true,
    bool InterceptHostKeys = true);

/// <summary>
/// 窗口内非模态主题化遮罩确认框（Design System 2.0 §6.3）：
/// 宽 320，外框 PopoverCorner，标题 14/20 SemiBold，说明 12/16 Regular，
/// 按钮 MinWidth 68 × Height 28（危险主按钮采用 DangerFill + DangerForeground #FFFFFF，勾选框对勾绑定 AccentForeground），
/// 底部按键提示 10 Medium TextMuted；默认焦点落在「取消」，支持 ← / → / Tab / Enter / Esc（Esc Layer 2.5 仅关闭遮罩不关宿主窗）。
/// </summary>
internal sealed class PanelConfirmationView
{
    public const double DialogWidth = 320;
    private const double IconSize = 32;
    private const double MinButtonWidth = 68;
    private const double ButtonHeight = 28;

    private readonly Action _onConfirm;
    private readonly Action _onCancel;
    private readonly TextBlock _title;
    private readonly TextBlock _detail;
    private readonly SurfaceButton _cancelButton;
    private readonly SurfaceButton _confirmButton;
    private readonly List<CheckBox> _checkBoxes = [];
    private bool _focusOnConfirm;
    private bool _canConfirm = true;

    public PanelConfirmationView(Palette palette, PanelConfirmationConfig config)
    {
        _onConfirm = config.OnConfirm;
        _onCancel = config.OnCancel;

        _title = Label(config.Title, 14, palette.TextPrimary, FontWeights.SemiBold);
        _title.LineHeight = 20;
        _title.TextWrapping = TextWrapping.Wrap;
        _title.MaxLines = 2;

        _detail = Label(config.Detail, 12, palette.TextSecondary);
        _detail.LineHeight = 16;
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.MaxLines = 10;
        _detail.Margin = new Thickness(0, 4, 0, 0);

        var text = new StackPanel();
        text.Children.Add(_title);
        text.Children.Add(_detail);

        if (config.Options is { Count: > 0 } optionSpecs)
        {
            var optionsPanel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var spec in optionSpecs)
            {
                var box = new CheckBox
                {
                    Content = spec.Title,
                    FontSize = 12,
                    MinHeight = 28,
                    Padding = new Thickness(6, 0, 0, 0),
                    Foreground = Palette.Brush(palette.TextPrimary),
                    IsChecked = spec.IsChecked,
                };
                ApplyFocusVisual(box, palette);
                box.GotFocus += (_, _) => _focusOnConfirm = false;
                box.Click += (_, _) => spec.OnChanged?.Invoke(box.IsChecked == true);
                _checkBoxes.Add(box);
                optionsPanel.Children.Add(box);
            }
            text.Children.Add(optionsPanel);
        }

        var iconTint = config.Tone switch
        {
            ConfirmationTone.Warning => palette.Warning,
            ConfirmationTone.Primary => palette.Accent,
            _ => palette.Danger,
        };
        var glyph = config.IconGlyph ?? (config.Tone == ConfirmationTone.Warning ? Icons.Warning : Icons.Delete);
        var icon = new Border
        {
            Width = IconSize,
            Height = IconSize,
            CornerRadius = new CornerRadius(palette.CardCorner == 0 ? 0 : IconSize / 2),
            Background = Palette.Brush(iconTint, 0.14),
            VerticalAlignment = VerticalAlignment.Top,
            Child = Glyph(glyph, 14, iconTint),
        };

        var top = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 16, 16, 14) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(IconSize) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        top.Children.Add(icon);
        top.Children.Add(text);

        var cancelText = config.CancelText ?? L("取消", "Cancel");
        _cancelButton = CreateChoiceButton(palette, cancelText, SurfaceButtonTone.Neutral, palette.TextPrimary, () => _onCancel());
        var confirmTone = config.Tone == ConfirmationTone.Danger ? SurfaceButtonTone.Danger : SurfaceButtonTone.Primary;
        var confirmFg = config.Tone == ConfirmationTone.Danger ? palette.DangerForeground : palette.AccentForeground;
        _confirmButton = CreateChoiceButton(palette, config.ConfirmText, confirmTone, confirmFg, TryConfirm);

        _cancelButton.GotFocus += (_, _) => _focusOnConfirm = false;
        _confirmButton.GotFocus += (_, _) => _focusOnConfirm = true;

        var hint = Label(L("← → 切换　Enter 执行", "← → Switch   Enter Confirm"), 10, palette.TextMuted, FontWeights.Medium);
        hint.LineHeight = 14;
        hint.VerticalAlignment = VerticalAlignment.Center;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(_cancelButton);
        buttons.Children.Add(_confirmButton);

        var footer = new Grid { Padding = new Thickness(16, 10, 16, 10), ColumnSpacing = 8 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(hint);
        footer.Children.Add(buttons);

        var layout = new StackPanel();
        layout.Children.Add(top);
        layout.Children.Add(new Border { Height = 1, Background = Palette.Brush(palette.Border) });
        layout.Children.Add(footer);

        Card = new Border
        {
            Width = DialogWidth,
            CornerRadius = new CornerRadius(palette.PopoverCorner),
            Background = Palette.Brush(palette.BgElevated),
            BorderBrush = Palette.Brush(palette.Border),
            BorderThickness = new Thickness(1),
            Child = layout,
        };
        ApplySystemControlTheme(Card, palette);
        AutomationProperties.SetName(Card, string.IsNullOrEmpty(config.Title) ? L("操作确认", "Confirm Action") : config.Title);

        if (config.InterceptHostKeys)
        {
            Card.PreviewKeyDown += OnCardPreviewKeyDown;
        }

        var host = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (config.WithScrim)
        {
            var shadowHost = new Border();
            Palette.ApplyShadow(new RoundedShadow(shadowHost, (float)palette.PopoverCorner), palette, palette.BgElevated, radius: 14, opacity: palette.ElevatedShadowOpacity, offsetY: 6);
            host.Children.Add(shadowHost);
        }
        host.Children.Add(Card);

        if (config.WithScrim)
        {
            var scrim = new Grid { Background = Palette.Brush(Color.FromArgb(82, 0, 0, 0)) };
            scrim.Tapped += (_, e) => e.Handled = true;
            scrim.Children.Add(host);
            Element = scrim;
        }
        else
        {
            Element = host;
        }

        Element.Loaded += (_, _) => FocusDefault();
    }

    public FrameworkElement Element { get; }

    public Border Card { get; }

    public bool FocusedOnConfirm => _focusOnConfirm;

    public void FocusDefault()
    {
        _focusOnConfirm = false;
        _cancelButton.Focus(FocusState.Keyboard);
    }

    public void SetTitle(string title)
    {
        _title.Text = title;
        if (!string.IsNullOrEmpty(title)) AutomationProperties.SetName(Card, title);
    }

    public void SetDetail(string detail) => _detail.Text = detail;

    public void SetCanConfirm(bool canConfirm)
    {
        _canConfirm = canConfirm;
        _confirmButton.IsEnabled = canConfirm;
        if (!canConfirm && _focusOnConfirm)
        {
            FocusDefault();
        }
    }

    public void MoveFocus(bool toConfirm)
    {
        if (toConfirm && !_canConfirm) toConfirm = false;
        _focusOnConfirm = toConfirm;
        var target = toConfirm ? _confirmButton : _cancelButton;
        target.Focus(FocusState.Keyboard);
    }

    /// <summary>供宿主窗口优先拦截按键（Esc Layer 2.5 + Focus Trap）。</summary>
    public bool HandleKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Left:
                MoveFocus(toConfirm: false);
                return true;
            case VirtualKey.Right:
                MoveFocus(toConfirm: _canConfirm);
                return true;
            case VirtualKey.Tab:
                CycleFocus(backwards: InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down));
                return true;
            case VirtualKey.Escape:
                _onCancel();
                return true;
            case VirtualKey.Enter:
                if (_focusOnConfirm) TryConfirm();
                else _onCancel();
                return true;
            default:
                return false;
        }
    }

    private void OnCardPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // 复选框聚焦时保留空格切换，仅拦截 Esc / Enter / 左右键 / Tab 构成模态焦点闭环。
        if (e.Key == VirtualKey.Space) return;
        if (HandleKey(e.Key))
        {
            e.Handled = true;
        }
    }

    private void CycleFocus(bool backwards)
    {
        var focusables = new List<Control>();
        foreach (var box in _checkBoxes)
        {
            if (box.IsEnabled && box.Visibility == Visibility.Visible) focusables.Add(box);
        }
        focusables.Add(_cancelButton);
        if (_canConfirm) focusables.Add(_confirmButton);
        if (focusables.Count == 0) return;

        var currentIndex = focusables.FindIndex(c => c.FocusState != FocusState.Unfocused);
        var step = backwards ? focusables.Count - 1 : 1;
        var nextIndex = currentIndex < 0 ? 0 : (currentIndex + step) % focusables.Count;
        var next = focusables[nextIndex];
        _focusOnConfirm = ReferenceEquals(next, _confirmButton);
        next.Focus(FocusState.Keyboard);
    }

    private void TryConfirm()
    {
        if (_canConfirm) _onConfirm();
    }

    private static SurfaceButton CreateChoiceButton(
        Palette palette,
        string title,
        SurfaceButtonTone tone,
        Color foreground,
        Action action)
    {
        var label = Label(title, 12, foreground, FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        return InteractiveSurfaceButton(
            palette,
            label,
            action,
            tone: tone,
            height: ButtonHeight,
            minWidth: MinButtonWidth,
            cornerRadius: palette.ControlCorner,
            padding: new Thickness(12, 0, 12, 0),
            pressScale: Palette.CapsulePressScale,
            automationName: title);
    }
}

/// <summary>
/// 历史记录批量删除二次确认框（基于通用 <see cref="PanelConfirmationView"/> 封装，保持全部既有构造与按键签名兼容）。
/// </summary>
internal sealed class DeleteConfirmationView
{
    private readonly HistoryDeleteConfirmation _state;
    private readonly Func<HistoryDeletion, int> _count;
    private readonly Action<HistoryDeletion> _confirm;
    private readonly Action _cancel;
    private readonly PanelConfirmationView _dialog;
    private bool _countFailed;

    /// <param name="withScrim">卡片栏、托盘和设置页用半透明遮罩挡住下层；晾衣架背景透明，只显示确认框本身。</param>
    public DeleteConfirmationView(
        Palette palette,
        HistoryDeleteConfirmation state,
        Func<HistoryDeletion, int> count,
        Action<HistoryDeletion> confirm,
        Action cancel,
        bool withScrim)
    {
        _state = state;
        _count = count;
        _confirm = confirm;
        _cancel = cancel;

        var options = new List<PanelConfirmationOption>();
        if (state.ShowsDeleteAllOption)
        {
            options.Add(new PanelConfirmationOption(
                L("删除全部历史记录", "Delete all history"),
                state.DeleteAll,
                value =>
                {
                    _state.SetDeleteAll(value);
                    Render();
                    RefreshCount();
                }));
        }
        if (!state.IncludeFavoritesLocked)
        {
            options.Add(new PanelConfirmationOption(
                L("同时删除收藏和收藏夹", "Also delete starred items and folders"),
                state.IncludeFavorites,
                value =>
                {
                    _state.SetIncludeFavorites(value);
                    Render();
                    RefreshCount();
                }));
        }

        _dialog = new PanelConfirmationView(
            palette,
            new PanelConfirmationConfig(
                Title: state.Title,
                Detail: state.Detail,
                ConfirmText: L("删除", "Delete"),
                OnConfirm: Confirm,
                OnCancel: cancel,
                CancelText: L("取消", "Cancel"),
                IconGlyph: Icons.Delete,
                Tone: ConfirmationTone.Danger,
                Options: options,
                WithScrim: withScrim,
                // 历史/托盘宿主已在窗口级主动调用 HandleKey，关闭内部重复拦截避免按键双触发。
                InterceptHostKeys: false));

        Render();
        RefreshCount();
    }

    public FrameworkElement Element => _dialog.Element;

    public Border Card => _dialog.Card;

    /// <summary>确认框打开期间由窗口先调用；焦点在哪个按钮上，Enter 就执行哪个，不另记一份状态。</summary>
    public bool HandleKey(VirtualKey key) => _dialog.HandleKey(key);

    private void Confirm()
    {
        if (_state.CanConfirm) _confirm(_state.Deletion);
    }

    private void Render()
    {
        _dialog.SetTitle(_state.Title);
        _dialog.SetDetail(_countFailed && _state.MatchingCount is null
            ? L("删除后无法恢复。", "Deleted items cannot be recovered.")
            : _state.Detail);
        _dialog.SetCanConfirm(_state.CanConfirm);
    }

    private async void RefreshCount()
    {
        var deletion = _state.Deletion;
        try
        {
            try
            {
                var count = await Task.Run(() => _count(deletion));
                if (_state.Deletion != deletion) return;
                _countFailed = false;
                _state.SetMatchingCount(count, deletion);
            }
            catch (Exception error)
            {
                Log.Error("统计待删除记录失败", error);
                _countFailed = true;
            }
            Render();
        }
        catch (Exception error)
        {
            Log.Error("刷新删除确认界面失败", error);
        }
    }
}
