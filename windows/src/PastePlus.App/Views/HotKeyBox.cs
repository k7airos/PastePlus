using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Settings;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 主题化快捷键录制框（Design System 2.0 §6.2）：
/// 默认宽 168 × 高 30（规则表紧凑槽可传 152），Cascadia Mono 11 Medium 等宽显示，
/// 常态 BgHighlight + BorderSubtle + ControlCorner，录制态 SelectedFill + SelectionBorderWidth Accent@1.0 实框；
/// 已绑定快捷键时悬停显现右侧 20×20 清空 × 按钮（24×24 点击热区）；
/// 非法单键触发水平轻抖与 <see cref="Rejected"/> 外部横幅通知，绝不将长报错句写入框内导致截断。
/// </summary>
internal sealed class HotKeyBox
{
    public const double StandardWidth = 168;
    public const double CompactRuleWidth = 152;
    public const double StandardHeight = 30;

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    private readonly bool _allowsSingleKey;
    private readonly Grid _host;
    private readonly TranslateTransform _shakeTransform = new();
    private readonly Border _surface;
    private readonly TextBlock _label;
    private readonly SurfaceButton _clearButton;
    private readonly FontIcon _clearIcon;
    private Palette _palette;
    private HotKey _value;
    private bool _recording;
    private bool _hover;
    private bool _rejectedFlash;

    public HotKeyBox(
        HotKey value,
        bool allowsSingleKey = false,
        bool allowsPrintScreen = true,
        Palette? palette = null,
        double width = StandardWidth,
        Action<string>? onRejected = null)
    {
        _value = value;
        _allowsSingleKey = allowsSingleKey;
        _palette = palette ?? Palette.ForPalette(Palette.SystemPrefersDark() ? ThemePaletteId.Ink : ThemePaletteId.Paper);
        if (onRejected is not null)
        {
            Rejected += (_, message) => onRejected(message);
        }

        _label = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            LineHeight = 15,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _surface = new Border
        {
            CornerRadius = new CornerRadius(_palette.ControlCorner),
            Padding = new Thickness(10, 0, 10, 0),
            Child = _label,
        };

        RecordButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(_palette.ControlCorner),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = true,
            Content = _surface,
        };
        ClearNativeButtonChrome(RecordButton);
        ApplyFocusVisual(RecordButton, _palette);

        RecordButton.Click += (_, _) =>
        {
            EnterRecording();
            RecordButton.Focus(FocusState.Programmatic);
        };
        RecordButton.LostFocus += (_, _) =>
        {
            if (!_recording && !_rejectedFlash) return;
            _recording = false;
            _rejectedFlash = false;
            Paint();
        };
        RecordButton.PreviewKeyDown += OnKeyDown;
        if (allowsPrintScreen) RecordButton.PreviewKeyUp += OnKeyUp;

        _clearIcon = Glyph(Icons.Close, 10, _palette.TextMuted);
        var clearPill = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(Math.Min(10, _palette.ControlCorner)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _clearIcon,
        };
        _clearButton = InteractiveSurfaceButton(
            _palette,
            clearPill,
            () =>
            {
                _recording = false;
                _rejectedFlash = false;
                Commit(HotKey.Unset);
            },
            tone: SurfaceButtonTone.Ghost,
            width: 24,
            height: 24,
            cornerRadius: Math.Min(12, _palette.ControlCorner),
            pressScale: Palette.IconPressScale,
            automationName: L("清除快捷键", "Clear shortcut"),
            tooltip: L("清除快捷键（Backspace / Delete）", "Clear shortcut (Backspace / Delete)"));
        _clearButton.IsTabStop = false;
        _clearButton.HorizontalAlignment = HorizontalAlignment.Right;
        _clearButton.VerticalAlignment = VerticalAlignment.Center;
        _clearButton.Margin = new Thickness(0, 0, 3, 0);

        _host = new Grid
        {
            Width = width,
            Height = StandardHeight,
            RenderTransform = _shakeTransform,
        };
        _host.Children.Add(RecordButton);
        _host.Children.Add(_clearButton);

        _host.PointerEntered += (_, _) =>
        {
            _hover = true;
            Paint();
        };
        _host.PointerExited += (_, _) =>
        {
            _hover = false;
            Paint();
        };

        Element = _host;
        Paint();
    }

    public HotKeyBox(
        Palette palette,
        HotKey value,
        bool allowsSingleKey = false,
        bool allowsPrintScreen = true,
        double width = StandardWidth,
        Action<string>? onRejected = null)
        : this(value, allowsSingleKey, allowsPrintScreen, palette, width, onRejected)
    {
    }

    public FrameworkElement Element { get; }

    public Button RecordButton { get; }

    public HotKey Value => _value;

    public bool IsRecording => _recording;

    /// <summary>用户录入了新的有效组合键（或清除了绑定）。</summary>
    public event EventHandler<HotKey>? Changed;

    /// <summary>用户按下了不满足修饰键约束的非法按键，外部设置卡片可据此展示顶部提示横幅。</summary>
    public event EventHandler<string>? Rejected;

    public void SetValue(HotKey value)
    {
        _value = value;
        _recording = false;
        _rejectedFlash = false;
        Paint();
    }

    public void ApplyPalette(Palette palette)
    {
        _palette = palette;
        var radius = new CornerRadius(palette.ControlCorner);
        RecordButton.CornerRadius = radius;
        _surface.CornerRadius = radius;
        ApplyFocusVisual(RecordButton, palette);
        _clearButton.SetPalette(palette, Math.Min(12, palette.ControlCorner));
        _clearIcon.Foreground = Palette.Brush(palette.TextMuted);
        Paint();
    }

    public void CancelRecording()
    {
        if (!_recording) return;
        _recording = false;
        _rejectedFlash = false;
        Paint();
    }

    private void EnterRecording()
    {
        _recording = true;
        _rejectedFlash = false;
        Paint();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var key = e.Key;
        var modifiers = CurrentModifiers();

        // 未进入录制态时：保留 Tab 自由切换焦点，按 Enter / Space 进入录制，按 Backspace / Delete 直接清除。
        if (!_recording)
        {
            if (modifiers == 0 && key is VirtualKey.Enter or VirtualKey.Space)
            {
                e.Handled = true;
                EnterRecording();
                return;
            }
            if (modifiers == 0 && key is VirtualKey.Back or VirtualKey.Delete && _value.IsAssigned)
            {
                e.Handled = true;
                Commit(HotKey.Unset);
                return;
            }
            return;
        }

        // 录制态下允许纯 Tab / Shift+Tab 自然退出录制并移交键盘焦点，避免键盘导航陷入死锁。
        if (key == VirtualKey.Tab && (modifiers & ~HotKey.ModShift) == 0)
        {
            CancelRecording();
            return;
        }

        e.Handled = true;
        if (key == VirtualKey.Escape)
        {
            CancelRecording();
            return;
        }
        if (key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return; // 只按了修饰键，继续等待主键
        }

        // Windows 对 Print Screen 只发送“松开”消息，统一在 OnKeyUp 里录入。
        if (key == VirtualKey.Snapshot) return;

        if (modifiers == 0 && key is VirtualKey.Back or VirtualKey.Delete)
        {
            Commit(HotKey.Unset);
            return;
        }
        TryCommit((uint)key, modifiers);
    }

    private void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!_recording || e.Key != VirtualKey.Snapshot) return;
        e.Handled = true;
        TryCommit((uint)e.Key, CurrentModifiers());
    }

    private static uint CurrentModifiers()
    {
        uint modifiers = 0;
        if (IsDown(VirtualKey.Control)) modifiers |= HotKey.ModControl;
        if (IsDown(VirtualKey.Menu)) modifiers |= HotKey.ModAlt;
        if (IsDown(VirtualKey.Shift)) modifiers |= HotKey.ModShift;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) modifiers |= HotKey.ModWin;
        return modifiers;
    }

    private void TryCommit(uint key, uint modifiers)
    {
        if (!HotKey.IsValidForRecording(key, modifiers, _allowsSingleKey))
        {
            var reason = _allowsSingleKey
                ? L("单键仅支持字母、数字、标点或 F1–F24", "Single key supports letters, digits, punctuation, or F1–F24")
                : L("需要同时按住 Ctrl、Alt、Shift 或 Win", "Hold Ctrl, Alt, Shift, or Win with a key");
            _rejectedFlash = true;
            Paint();
            ToolTipService.SetToolTip(_host, reason);
            if (Motion.AnimationsEnabled)
            {
                Motion.Through(_shakeTransform, "X", (0.04, -4), (0.09, 4), (0.13, -2), (0.17, 0));
            }
            Rejected?.Invoke(this, reason);
            return;
        }
        Commit(new HotKey(key, modifiers));
    }

    private void Commit(HotKey value)
    {
        _value = value;
        _recording = false;
        _rejectedFlash = false;
        Paint();
        Changed?.Invoke(this, value);
    }

    private void Paint()
    {
        var showClear = _value.IsAssigned && (_hover || _recording);
        _clearButton.Visibility = showClear ? Visibility.Visible : Visibility.Collapsed;
        _surface.Padding = showClear ? new Thickness(10, 0, 26, 0) : new Thickness(10, 0, 10, 0);

        if (_recording)
        {
            // 框内只放放得下的短语；完整原因走 Rejected 回调和悬停提示。
            _label.Text = (_rejectedFlash, _allowsSingleKey) switch
            {
                (true, true) => L("不支持该按键", "Unsupported key"),
                (true, false) => L("需要修饰键", "Add a modifier"),
                (false, true) => L("按下按键…", "Press key…"),
                _ => L("按下组合键…", "Press keys…"),
            };
            _label.Foreground = Palette.Brush(_palette.TextPrimary);
            _surface.Background = Palette.Brush(_palette.SelectedFill);
            _surface.BorderBrush = Palette.Brush(_rejectedFlash ? _palette.Danger : _palette.Accent);
            _surface.BorderThickness = new Thickness(_palette.SelectionBorderWidth);
        }
        else
        {
            _label.Text = _value.ToString();
            _label.Foreground = Palette.Brush(_value.IsAssigned ? _palette.TextPrimary : _palette.TextMuted);
            _surface.Background = Palette.Brush(_hover ? _palette.BgHover : _palette.BgHighlight);
            _surface.BorderBrush = Palette.Brush(
                _rejectedFlash
                    ? _palette.Danger
                    : _hover
                        ? Palette.Alpha(_palette.Accent, 0.48)
                        : _palette.BorderSubtle);
            _surface.BorderThickness = new Thickness(1);
        }

        var statusText = _recording
            ? _label.Text
            : _value.IsAssigned
                ? _value.ToString()
                : L("未设置快捷键，按回车开始录制", "Shortcut not set, press Enter to record");
        AutomationProperties.SetName(RecordButton, statusText);
        if (!_rejectedFlash)
        {
            ToolTipService.SetToolTip(_host, _value.IsAssigned
                ? L($"{_value}（点击重新录制，悬停点 × 或按 Delete 清除）", $"{_value} (click to re-record, hover × or Delete to clear)")
                : L("点击或按回车录制快捷键", "Click or press Enter to record shortcut"));
        }
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
