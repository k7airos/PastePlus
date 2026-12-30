using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Models;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using PastePlus.Native.Windowing;
using Windows.System;
using Windows.UI;
using Windows.UI.Text;

namespace PastePlus.App.Views;

/// <summary>可聚焦主题按钮的六态着色语义档位（Design System 2.0 §5.1）。</summary>
internal enum SurfaceButtonTone
{
    Neutral,
    Ghost,
    Primary,
    Danger,
    DangerSubtle,
}

/// <summary>
/// 真实 WinUI <see cref="Button"/> 无障碍交互原语（Design System 2.0 §5.1）：
/// 清空系统默认闪烁模板，内部由单层 <see cref="Surface"/> 承载六态（Rest/Hover/Pressed/Selected/Disabled 0.40/Loading）
/// 与按压微缩放（图标 0.94 / 胶囊 0.98；Pixel 与 Brutalism 禁缩放），
/// 完整保留 Tab 键盘焦点链（1px BgBase 隔离缝 + 2px Accent@1.0 外环）、Space/Enter 激活及 UIA Button 角色。
/// </summary>
internal sealed partial class SurfaceButton : Button
{
    private static readonly Dictionary<InputSystemCursorShape, InputSystemCursor> Cursors = [];

    private const double HardShadowOffset = 2;

    private readonly CompositeTransform _transform = new();
    /// <summary>像素主题的 2×2 实色硬影（mac 版 ThemeButtonInteraction）：按下时按钮下沉、影子收起。</summary>
    private readonly Border _hardShadow = new()
    {
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
        RenderTransform = new TranslateTransform { X = HardShadowOffset, Y = HardShadowOffset },
    };
    private Palette _palette;
    private SurfaceButtonTone _tone;
    private double _pressScale;
    private Func<Palette, bool, bool, bool, (Color Fill, Color Border, double BorderWidth)>? _customPainter;
    private Action<Palette, bool, bool, bool>? _stateHook;
    private readonly Action? _onClick;
    private UIElement? _normalBody;
    private FontIcon? _glyphIcon;
    private bool _selected;
    private bool _isSelectionItem;
    private bool _hover;
    private bool _pressed;
    private bool _loading;
    private double _preLoadingMinWidth;
    private bool _dimmed;

    public SurfaceButton(
        Palette palette,
        UIElement content,
        Action? onClick,
        SurfaceButtonTone tone = SurfaceButtonTone.Neutral,
        double? cornerRadius = null,
        Thickness? surfacePadding = null,
        double pressScale = Palette.CapsulePressScale,
        string? automationName = null,
        string? tooltip = null,
        bool selected = false,
        bool enabled = true,
        HorizontalAlignment contentHorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment contentVerticalAlignment = VerticalAlignment.Center,
        Func<Palette, bool, bool, bool, (Color Fill, Color Border, double BorderWidth)>? customPainter = null,
        Action<Palette, bool, bool, bool>? stateHook = null)
    {
        _palette = palette;
        _tone = tone;
        _pressScale = pressScale;
        _selected = selected;
        _onClick = onClick;
        _customPainter = customPainter;
        _stateHook = stateHook;
        _normalBody = content;
        _glyphIcon = content as FontIcon;

        var radius = new CornerRadius(cornerRadius ?? palette.ControlCorner);

        MinWidth = 0;
        MinHeight = 0;
        Padding = new Thickness(0);
        BorderThickness = new Thickness(0);
        CornerRadius = radius;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = true;
        // 鼠标点击不抢走搜索框等当前焦点（与原来的 Border 按钮一致），Tab 键盘焦点照常。
        AllowFocusOnInteraction = false;
        IsEnabled = enabled;

        PanelControls.ClearNativeButtonChrome(this);
        PanelControls.ApplyFocusVisual(this, palette);

        BodyHost = new Grid
        {
            HorizontalAlignment = contentHorizontalAlignment,
            VerticalAlignment = contentVerticalAlignment,
        };
        BodyHost.Children.Add(content);

        Surface = new Border
        {
            Padding = surfacePadding ?? new Thickness(0),
            CornerRadius = radius,
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RenderTransform = _transform,
            Child = BodyHost,
        };
        var layers = new Grid();
        layers.Children.Add(_hardShadow);
        layers.Children.Add(Surface);
        Content = layers;

        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTipService.SetToolTip(this, tooltip);
        }
        var accessible = !string.IsNullOrEmpty(automationName) ? automationName : tooltip;
        if (!string.IsNullOrEmpty(accessible))
        {
            AutomationProperties.SetName(this, accessible);
        }

        // 点按钮不能顺带触发外层卡片 / 行的 Tapped。
        Tapped += (_, e) => e.Handled = true;

        if (onClick is not null)
        {
            Click += (_, _) =>
            {
                if (!IsEnabled || _loading) return;
                onClick();
            };
        }

        PointerEntered += (_, _) =>
        {
            if (!IsEnabled || _loading)
            {
                UpdateCursor(false);
                return;
            }
            _hover = true;
            UpdateCursor(true);
            Paint(animateScale: true);
        };
        PointerExited += (_, _) =>
        {
            if (!_hover) return;
            _hover = false;
            Paint(animateScale: true);
        };
        // IsPressed 同时覆盖鼠标、触摸和键盘 Space / Enter。
        RegisterPropertyChangedCallback(IsPressedProperty, (_, _) =>
        {
            var pressed = IsPressed && IsEnabled && !_loading;
            if (_pressed == pressed) return;
            _pressed = pressed;
            Paint(animateScale: true);
        });

        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled)
            {
                _hover = false;
                _pressed = false;
            }
            UpdateCursor(IsEnabled && !_loading);
            Paint(animateScale: false);
        };

        Paint(animateScale: false);
    }

    public Border Surface { get; }

    public Grid BodyHost { get; }

    /// <summary>外层包装容器已设置禁用半透明时，可将此标志设为 false 防止双重透明度叠加。</summary>
    public bool DimWhenDisabled { get; set; } = true;

    public bool Selected
    {
        get => _selected;
        set => SetSelected(value);
    }

    public bool IsLoading
    {
        get => _loading;
        set => SetLoading(value);
    }

    public void SetSelected(bool selected)
    {
        if (_selected == selected)
        {
            if (_isSelectionItem) SyncSelectionAutomation(raiseEvent: false, selected, selected);
            return;
        }
        var previous = _selected;
        _selected = selected;
        if (_isSelectionItem) SyncSelectionAutomation(raiseEvent: true, previous, selected);
        Paint(animateScale: false);
    }

    /// <summary>将按钮标记为单选分组成员，向读屏器暴露 UIA SelectionItem 选中态、ItemStatus 与序号，不污染 AutomationProperties.Name。</summary>
    public void ConfigureSelectionItem(bool selected, int positionInSet = 0, int sizeOfSet = 0)
    {
        _isSelectionItem = true;
        var previous = _selected;
        var changed = previous != selected;
        _selected = selected;
        if (positionInSet > 0 && sizeOfSet > 0)
        {
            AutomationProperties.SetPositionInSet(this, positionInSet);
            AutomationProperties.SetSizeOfSet(this, sizeOfSet);
        }
        SyncSelectionAutomation(raiseEvent: changed, previous, selected);
        if (changed) Paint(animateScale: false);
    }

    private void SyncSelectionAutomation(bool raiseEvent, bool oldValue, bool newValue)
    {
        AutomationProperties.SetItemStatus(this, newValue ? L("已选中", "Selected") : "");
        if (raiseEvent && FrameworkElementAutomationPeer.FromElement(this) is { } peer)
        {
            peer.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, oldValue, newValue);
            if (newValue)
            {
                peer.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
            }
        }
    }

    private void InvokeFromAutomation()
    {
        if (!IsEnabled || _loading) return;
        _onClick?.Invoke();
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        _isSelectionItem ? new SelectableSurfaceButtonAutomationPeer(this) : base.OnCreateAutomationPeer();

    private sealed partial class SelectableSurfaceButtonAutomationPeer(SurfaceButton owner)
        : ButtonAutomationPeer(owner), ISelectionItemProvider
    {
        public bool IsSelected => owner.Selected;

        public IRawElementProviderSimple? SelectionContainer => null;

        public void AddToSelection() => Select();

        public void RemoveFromSelection() { }

        public void Select() => owner.InvokeFromAutomation();

        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.SelectionItem
                ? this
                : base.GetPatternCore(patternInterface);
    }

    public void SetPalette(Palette palette, double? cornerRadius = null)
    {
        _palette = palette;
        var radius = new CornerRadius(cornerRadius ?? palette.ControlCorner);
        CornerRadius = radius;
        Surface.CornerRadius = radius;
        PanelControls.ApplyFocusVisual(this, palette);
        Paint(animateScale: false);
    }

    public void SetGlyph(string glyph)
    {
        if (_glyphIcon is not null) _glyphIcon.Glyph = glyph;
    }

    public void SetTooltip(string tooltip, bool syncAutomationName = true)
    {
        ToolTipService.SetToolTip(this, tooltip);
        if (syncAutomationName) AutomationProperties.SetName(this, tooltip);
    }

    public void SetBody(UIElement content)
    {
        _normalBody = content;
        _glyphIcon = content as FontIcon;
        if (!_loading)
        {
            BodyHost.Children.Clear();
            BodyHost.Children.Add(content);
            Paint(animateScale: false);
        }
    }

    public void SetLoading(bool loading)
    {
        if (_loading == loading) return;
        _loading = loading;
        BodyHost.Children.Clear();
        if (loading)
        {
            _pressed = false;
            _preLoadingMinWidth = MinWidth;
            if (ActualWidth > MinWidth) MinWidth = ActualWidth;
            var ringColor = _tone switch
            {
                SurfaceButtonTone.Primary => _palette.AccentForeground,
                SurfaceButtonTone.Danger => _palette.DangerForeground,
                SurfaceButtonTone.DangerSubtle => _palette.Danger,
                _ => _palette.TextPrimary,
            };
            BodyHost.Children.Add(new ProgressRing
            {
                Width = 12,
                Height = 12,
                IsActive = true,
                Foreground = Palette.Brush(ringColor),
            });
        }
        else
        {
            MinWidth = _preLoadingMinWidth;
            if (_normalBody is not null) BodyHost.Children.Add(_normalBody);
        }
        IsTabStop = !loading && IsEnabled;
        UpdateCursor(IsEnabled && !loading);
        Paint(animateScale: false);
    }

    public void RefreshVisuals() => Paint(animateScale: false);

    private void UpdateCursor(bool interactive)
    {
        var shape = interactive ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow;
        try
        {
            if (!Cursors.TryGetValue(shape, out var cursor))
            {
                cursor = InputSystemCursor.Create(shape);
                Cursors[shape] = cursor;
            }
            ProtectedCursor = cursor;
        }
        catch
        {
            // 窗口尚未附着输入线程时安全忽略，下次指针移入时自动应用。
        }
    }

    private void Paint(bool animateScale)
    {
        var activeEnabled = IsEnabled;
        var hover = activeEnabled && !_loading && _hover;
        var pressed = activeEnabled && !_loading && _pressed;

        // 只在禁用半透明状态变化时写 Opacity：拖拽时外部把整行调淡，悬停重绘不能把它改回去。
        var dimmed = !activeEnabled && DimWhenDisabled;
        if (dimmed != _dimmed)
        {
            _dimmed = dimmed;
            Opacity = dimmed ? Palette.DisabledOpacity : 1.0;
        }

        var (fill, border, borderWidth) = ResolveSurface(hover, pressed);
        // 透明底要用悬停色的透明版：从透明黑过渡到浅色，中途会先闪一层灰。
        if (fill.A == 0) fill = Palette.Alpha(ResolveSurface(hover: true, pressed: false).Fill, 0);

        // 只有底色能过渡：WinUI 的 Border 没有描边画刷过渡。
        Surface.BackgroundTransition = Motion.ColorTransition(pressed ? Motion.PressMs : Motion.HoverMs);
        Surface.Background = Palette.Brush(fill);
        Surface.BorderBrush = Palette.Brush(border);
        Surface.BorderThickness = new Thickness(borderWidth);

        // 透明底（常态 Ghost）不画影子，否则影子会变成一整块色块。
        var usesHardShadow = _palette.UsesHardShadow;
        _hardShadow.Visibility = usesHardShadow && activeEnabled && !pressed && fill.A > 0 ? Visibility.Visible : Visibility.Collapsed;
        _hardShadow.CornerRadius = Surface.CornerRadius;
        _hardShadow.Background = Palette.Brush(_palette.Border);
        _transform.TranslateY = usesHardShadow && pressed ? HardShadowOffset : 0;

        if (_glyphIcon is not null && _stateHook is null)
        {
            var iconColor = _tone switch
            {
                SurfaceButtonTone.Primary => _palette.AccentForeground,
                SurfaceButtonTone.Danger => _palette.DangerForeground,
                SurfaceButtonTone.DangerSubtle => _palette.Danger,
                SurfaceButtonTone.Ghost => _selected
                    ? _palette.Accent
                    : (hover || pressed) ? _palette.TextPrimary : _palette.TextSecondary,
                _ => _selected
                    ? _palette.Accent
                    : (hover || pressed) ? _palette.TextPrimary : _palette.TextSecondary,
            };
            _glyphIcon.Foreground = Palette.Brush(iconColor);
        }

        _stateHook?.Invoke(_palette, hover, pressed, _selected);

        var canScale = _pressScale < 0.999
            && !_palette.UsesHardShadow
            && !_palette.UsesFlatSelectionAccent
            && Motion.AnimationsEnabled;
        var targetScale = pressed && canScale ? _pressScale : 1.0;

        if (animateScale && canScale)
        {
            var duration = Motion.PressMs / 1000.0;
            Motion.To(_transform, "ScaleX", targetScale, duration);
            Motion.To(_transform, "ScaleY", targetScale, duration);
        }
        else
        {
            _transform.ScaleX = targetScale;
            _transform.ScaleY = targetScale;
        }
    }

    private (Color Fill, Color Border, double BorderWidth) ResolveSurface(bool hover, bool pressed) => _customPainter is not null
        ? _customPainter(_palette, hover, pressed, _selected)
        : ResolveToneColors(_palette, _tone, hover, pressed, _selected);

    /// <summary>中性控件悬停：常态底色叠 TextPrimary@0.08（Spec §5.1）。</summary>
    internal static Color NeutralHoverFill(Palette palette) =>
        Palette.BlendTint(palette.BgHighlight, palette.TextPrimary, Palette.HoverOverlayOpacity);

    /// <summary>中性控件按下：常态底色叠 Accent@0.20；硬阴影（像素）主题用实色 bgHover。</summary>
    internal static Color NeutralPressedFill(Palette palette) =>
        palette.UsesHardShadow ? palette.BgHover : Palette.BlendTint(palette.BgHighlight, palette.Accent, Palette.PressedFillOpacity);

    private static (Color Fill, Color Border, double BorderWidth) ResolveToneColors(
        Palette palette,
        SurfaceButtonTone tone,
        bool hover,
        bool pressed,
        bool selected)
    {
        var transparent = Color.FromArgb(0, 0, 0, 0);
        switch (tone)
        {
            case SurfaceButtonTone.Primary:
            {
                var fill = hover || pressed
                    ? Palette.SolidButtonFill(palette.Accent, palette.AccentForeground, pressed)
                    : palette.Accent;
                var border = hover || pressed ? palette.Accent : Palette.Alpha(palette.Accent, 0.72);
                return (fill, border, 1.0);
            }
            case SurfaceButtonTone.Danger:
            {
                var fill = hover || pressed
                    ? Palette.SolidButtonFill(palette.DangerFill, palette.DangerForeground, pressed)
                    : palette.DangerFill;
                var border = palette.IsDark
                    ? Palette.Alpha(palette.Danger, pressed ? 0.90 : hover ? 0.78 : 0.65)
                    : palette.DangerFill;
                return (fill, border, 1.0);
            }
            case SurfaceButtonTone.DangerSubtle:
            {
                // 底色固定为规范的 danger@0.10，悬停 / 按下只加深描边：底色再加深会让危险色文字跌破 4.5:1。
                var fill = Palette.BlendTint(palette.BgElevated, palette.Danger, Palette.SemanticCapsuleOpacity);
                var border = pressed
                    ? palette.Danger
                    : Palette.Alpha(palette.Danger, hover ? 0.64 : 0.42);
                return (fill, border, 1.0);
            }
            case SurfaceButtonTone.Ghost:
            {
                if (selected)
                {
                    var selectedFill = pressed
                        ? (palette.UsesHardShadow ? palette.BgHover : Palette.Alpha(palette.Accent, 0.28))
                        : hover
                            ? (palette.UsesHardShadow ? palette.BgHover : Palette.Alpha(palette.Accent, 0.22))
                            : palette.SelectedFill;
                    return (selectedFill, palette.Accent, palette.SelectionBorderWidth);
                }
                var ghostFill = pressed ? palette.PressedFill : hover ? palette.BgHover : transparent;
                // 保持与选中态等厚透明边框，彻底避免胶囊/按钮切换选中时产生 0.5–1px 宽度跳动。
                return (ghostFill, transparent, palette.SelectionBorderWidth);
            }
            default:
            {
                if (selected)
                {
                    var selectedFill = pressed
                        ? (palette.UsesHardShadow ? palette.BgHover : Palette.Alpha(palette.Accent, 0.28))
                        : hover
                            ? (palette.UsesHardShadow ? palette.BgHover : Palette.Alpha(palette.Accent, 0.22))
                            : palette.SelectedFill;
                    return (selectedFill, palette.Accent, palette.SelectionBorderWidth);
                }
                var neutralFill = pressed ? NeutralPressedFill(palette) : hover ? NeutralHoverFill(palette) : palette.BgHighlight;
                var neutralBorder = pressed
                    ? Palette.Alpha(palette.Accent, 0.64)
                    : hover
                        ? Palette.Alpha(palette.Accent, 0.48)
                        : palette.Border;
                return (neutralFill, neutralBorder, 1.0);
            }
        }
    }
}

/// <summary>记录窗口里哪个输入框正在用输入法组词；组词期间根级快捷键一个都不拦。</summary>
internal sealed class ImeCompositionTracker
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, object> _tracked = new();
    private TextBox? _composing;

    /// <summary>挂在窗口根元素的 GotFocus 上：任何输入框拿到焦点时订阅它的组词事件。</summary>
    public void Attach(UIElement root) => root.GotFocus += (_, e) =>
    {
        if (e.OriginalSource is not TextBox box || _tracked.TryGetValue(box, out _)) return;
        _tracked.Add(box, box);
        box.TextCompositionStarted += (_, _) => _composing = box;
        box.TextCompositionEnded += (_, _) => Release(box);
        box.LostFocus += (_, _) => Release(box);
    };

    public bool IsComposing(object? focused) => _composing is not null && ReferenceEquals(focused, _composing);

    private void Release(TextBox box)
    {
        if (ReferenceEquals(_composing, box)) _composing = null;
    }
}

/// <summary>
/// 面板和设置窗口共用的小控件（Design System 2.0），外观对应 mac 版 PanelComponents：
/// 全部交互控件底层均基于真实 WinUI <see cref="Button"/>（<see cref="SurfaceButton"/>），支持 Tab 键盘焦点环、Space/Enter 与无障碍朗读。
/// </summary>
internal static class PanelControls
{
    /// <summary>Segoe Fluent Icons 字形，对应 mac 版用到的 Lucide 图标。</summary>
    public static class Icons
    {
        public const string Person = "\uE77B"; // mac person.fill
        public const string BackToStart = "\uE892"; // mac arrow.left.to.line（回到最新记录）
        public const string Refresh = "";
        public const string Search = "";
        public const string History = "";
        public const string Settings = "";
        public const string Close = "";
        public const string Text = "";
        public const string Link = "";
        public const string Image = "";
        public const string Globe = "";
        public const string Copy = "";
        public const string Paste = "";
        public const string Delete = "";
        public const string Check = "";
        public const string Warning = "";
        public const string Palette = "";
        public const string Storage = "";
        public const string Keyboard = "";
        public const string Diagnostic = "";
        public const string Folder = "";
        public const string Favorite = "";
        public const string Download = "";
        public const string Pin = "\uE718";
        public const string More = "\uE712";        // mac ellipsis（更多操作）
        public const string ChevronDown = "\uE70D"; // mac chevron.down（下拉菜单）
        public const string ChevronRight = "\uE76C"; // mac chevron.right（折叠展开）
        public const string Info = "\uE946";        // mac info.circle（提示与引导）
        public const string Record = "\uE7C8";     // mac record.circle
        public const string Undo = "\uE7A7";
        public const string Redo = "\uE7A6";
        public const string Select = "\uE8B0";
        public const string Line = "\uE738";
        public const string Rectangle = "\uE739";
        public const string Arrow = "\uE8AB";
        public const string FolderAdd = "\uE8F4";
        public const string Grid = "\uF0E2";
        public const string Edit = "\uE70F";
        public const string Stop = "\uE71A";
        public const string MultiSelect = "\uE762";
        public const string RemoveFromFolder = "\uECC9";
        public const string Unfavorite = "\uE8D9";
        public const string Save = "\uE74E";
        public const string Ocr = "\uE7C3";
        public const string Export = "\uE72D";
        public const string Help = "\uE897";        // mac questionmark.circle（帮助与说明）
        public const string Sync = "\uE895";        // mac arrow.triangle.2.circlepath（同步）
        public const string Laptop = "\uE7F8";      // mac laptopcomputer（Mac 设备）
        public const string Desktop = "\uE977";     // mac desktopcomputer（Windows 设备）
        public const string Document = "\uE8A5";    // mac doc（收到的文件）
        public const string Completed = "\uE930";   // mac checkmark.circle
        public const string Pause = "\uE769";       // mac pause.circle
        public const string Send = "\uE724";        // mac paperplane.fill（发送到设备）
        public const string Lock = "\uE72E";        // mac lock.fill（还没传完的内容）
        public const string Market = "\uE719";      // mac storefront（集市）
        public const string Clock = "\uE823";       // mac hourglass（等流量恢复）
        public const string Wifi = "\uE701";        // mac wifi（局域网）
        public const string Eye = "\uE890";         // mac eye（预览）
        public const string Plus = "\uE710";        // mac plus（放大）
        public const string Minus = "\uE738";       // mac minus（缩小）
        public const string FitScreen = "\uE740";   // mac arrow.up.left.and.arrow.down.right（完整显示）
    }

    /// <summary>清空 WinUI Button 控件模板内置的灰底闪烁与默认边框画刷。</summary>
    public static void ClearNativeButtonChrome(Button button)
    {
        var transparent = Palette.Brush(Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            button.Resources["ButtonBackground" + state] = transparent;
            button.Resources["ButtonBorderBrush" + state] = transparent;
        }
    }

    /// <summary>为任意 Control 挂载 Design System 2.0 标准键盘双层焦点外环（1px BgBase 隔离缝 + 2px Accent@1.0 外环，外扩 -3）。</summary>
    public static void ApplyFocusVisual(Control control, Palette palette)
    {
        control.UseSystemFocusVisuals = true;
        control.FocusVisualPrimaryBrush = Palette.Brush(palette.Accent);
        control.FocusVisualPrimaryThickness = new Thickness(2);
        control.FocusVisualSecondaryBrush = Palette.Brush(palette.BgBase);
        control.FocusVisualSecondaryThickness = new Thickness(1);
        control.FocusVisualMargin = new Thickness(-3);
    }

    /// <summary>
    /// 窗口里用到的系统控件（勾选框、开关、切换按钮、强调按钮、普通按钮、输入框、下拉框）换成主题配色：
    /// 强调色永远是 Palette.Accent，开启态开关圆球与复选框勾强制绑定 AccentForeground，
    /// 并统一覆写全局 FocusVisual 双色外环（-3, 2px Accent + 1px BgBase）。
    /// </summary>
    public static void ApplySystemControlTheme(FrameworkElement root, Palette palette)
    {
        var resources = root.Resources;
        var accentFull = Palette.Brush(palette.Accent);
        var bgBase = Palette.Brush(palette.BgBase);
        var onAccent = Palette.Brush(palette.AccentForeground);

        root.FocusVisualPrimaryBrush = accentFull;
        root.FocusVisualPrimaryThickness = new Thickness(2);
        root.FocusVisualSecondaryBrush = bgBase;
        root.FocusVisualSecondaryThickness = new Thickness(1);
        root.FocusVisualMargin = new Thickness(-3);

        resources["SystemControlFocusVisualPrimaryBrush"] = accentFull;
        resources["SystemControlFocusVisualSecondaryBrush"] = bgBase;
        resources["AccentFillColorDefaultBrush"] = accentFull;
        resources["AccentFillColorSecondaryBrush"] = Palette.Brush(palette.Accent, 0.9);
        resources["AccentFillColorTertiaryBrush"] = Palette.Brush(palette.Accent, 0.8);
        resources["TextOnAccentFillColorPrimaryBrush"] = onAccent;
        resources["TextOnAccentFillColorSecondaryBrush"] = onAccent;

        foreach (var (state, opacity) in new[] { ("", 1.0), ("PointerOver", 0.9), ("Pressed", 0.8) })
        {
            var accent = Palette.Brush(palette.Accent, opacity);
            var solidAccent = Palette.Brush(state.Length == 0
                ? palette.Accent
                : Palette.SolidButtonFill(palette.Accent, palette.AccentForeground, pressed: state == "Pressed"));
            foreach (var kind in new[] { "Checked", "Indeterminate" })
            {
                resources["CheckBoxCheckBackgroundFill" + kind + state] = accent;
                resources["CheckBoxCheckBackgroundStroke" + kind + state] = accent;
                resources["CheckBoxCheckGlyphForeground" + kind + state] = onAccent;
            }
            resources["ToggleSwitchFillOn" + state] = accent;
            resources["ToggleSwitchStrokeOn" + state] = accent;
            resources["ToggleSwitchKnobFillOn" + state] = onAccent;
            resources["ToggleButtonBackgroundChecked" + state] = solidAccent;
            resources["ToggleButtonForegroundChecked" + state] = onAccent;
            resources["ToggleButtonBorderBrushChecked" + state] = solidAccent;
            resources["AccentButtonBackground" + state] = solidAccent;
            resources["AccentButtonForeground" + state] = onAccent;
            resources["AccentButtonBorderBrush" + state] = Palette.Brush(palette.Accent, 0.72);
            resources["SliderThumbBackground" + state] = accent;
            resources["SliderTrackValueFill" + state] = accent;
            resources["SliderTrackFill" + state] = Palette.Brush(palette.Border);
            // 普通按钮：与 SurfaceButton 的中性档同一套底色，悬停描边 accent@0.48。
            resources["ButtonBackground" + state] = Palette.Brush(state switch
            {
                "PointerOver" => SurfaceButton.NeutralHoverFill(palette),
                "Pressed" => SurfaceButton.NeutralPressedFill(palette),
                _ => palette.BgHighlight,
            });
            resources["ButtonBorderBrush" + state] = state == "PointerOver" ? Palette.Brush(palette.Accent, 0.48) : Palette.Brush(palette.Border);
            resources["ButtonForeground" + state] = Palette.Brush(palette.TextPrimary);
        }
        resources["ToggleSwitchKnobFillOnDisabled"] = Palette.Brush(palette.AccentForeground, Palette.DisabledOpacity);
        // 输入框：底色固定为 BgHighlight 叠在浮层面上，占位文字用 TextMuted（DesignTokensTests 按这对颜色查对比度）。
        var inputFill = Palette.Brush(Palette.OpaqueComposite(palette.BgHighlight, Palette.OpaqueComposite(palette.BgElevated, palette.BgBase)));
        var placeholder = Palette.Brush(palette.TextMuted);
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            resources["TextControlBackground" + state] = inputFill;
            resources["TextControlPlaceholderForeground" + state] = placeholder;
        }
        resources["TextControlBorderBrushFocused"] = accentFull;
        // 输入框焦点用内聚 1.5 Accent 描边，不画外环（Spec §5.1）。
        resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1.5);
        resources["ComboBoxItemPillFillBrush"] = accentFull;
    }

    /// <summary>
    /// 按主题为普通窗口配置背景材质与根底色：全部 5 套形态在 SurfaceOpacity &lt; 0.995 时尝试启用系统 DesktopAcrylicBackdrop，
    /// 不支持亚克力或完全不透明时安全回退不透明色；严禁覆盖 FloatingWindow（晾衣架 / 钉图）的 TransparentBackdrop。
    /// </summary>
    public static void ApplyWindowBackdrop(
        Window window,
        FrameworkElement root,
        Palette palette,
        bool useElevatedRoot = false,
        bool manageWindowCorners = false)
    {
        if (window.SystemBackdrop is TransparentBackdrop) return;

        var hasNativeAcrylic = false;
        if (palette.UsesWindowAcrylic)
        {
            try
            {
                if (DesktopAcrylicController.IsSupported())
                {
                    if (window.SystemBackdrop is not DesktopAcrylicBackdrop)
                    {
                        window.SystemBackdrop = new DesktopAcrylicBackdrop();
                    }
                    hasNativeAcrylic = true;
                }
            }
            catch
            {
                hasNativeAcrylic = false;
            }
        }
        else if (window.SystemBackdrop is DesktopAcrylicBackdrop)
        {
            try
            {
                window.SystemBackdrop = null;
            }
            catch
            {
                // 窗口关闭或系统不支持时忽略清理异常。
            }
        }

        if (palette.Style == ThemeStyle.Glass)
        {
            var currentBrush = GetBackground(root);
            if (currentBrush is LinearGradientBrush existingGradient && existingGradient.GradientStops.Count == 3)
            {
                var (stop0, stop1, stop2) = Palette.GlassWindowBackdropColors(palette, hasNativeAcrylic, useElevatedRoot);
                existingGradient.GradientStops[0].Color = stop0;
                existingGradient.GradientStops[1].Color = stop1;
                existingGradient.GradientStops[2].Color = stop2;
            }
            else
            {
                SetBackground(root, Palette.GlassWindowBackdropBrush(palette, hasNativeAcrylic, useElevatedRoot));
            }
        }
        else
        {
            var surfaceColor = useElevatedRoot ? palette.BgElevated : palette.BgBase;
            if (palette.UsesWindowAcrylic && !hasNativeAcrylic)
            {
                surfaceColor = Color.FromArgb(0xFF, surfaceColor.R, surfaceColor.G, surfaceColor.B);
            }
            SetSolidBackground(root, surfaceColor);
        }

        if (manageWindowCorners)
        {
            var hwnd = Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);
            WindowHelper.SetCornerPreference(hwnd, palette.PanelCorner > 0);
        }
    }

    /// <summary>原地更新独立 SolidColorBrush 颜色（跳过共享缓存与系统只读默认画刷，避免抛异常或污染共享缓存）。</summary>
    public static void SetSolidBackground(FrameworkElement element, Color color)
    {
        if (GetBackground(element) is SolidColorBrush existing && !Palette.IsCachedBrush(existing))
        {
            try
            {
                if (existing.Color != color) existing.Color = color;
                return;
            }
            catch
            {
                // 系统默认画刷不可原地修改，回退重建独立 SolidColorBrush。
            }
        }
        SetBackground(element, new SolidColorBrush(color));
    }

    private static Brush? GetBackground(FrameworkElement element) => element switch
    {
        Panel panel => panel.Background,
        Border border => border.Background,
        Control control => control.Background,
        _ => null,
    };

    private static void SetBackground(FrameworkElement element, Brush background)
    {
        switch (element)
        {
            case Panel panel:
                panel.Background = background;
                break;
            case Border border:
                border.Background = background;
                break;
            case Control control:
                control.Background = background;
                break;
        }
    }

    public static FontIcon Glyph(string glyph, double size, Color color) => new()
    {
        Glyph = glyph,
        FontSize = size,
        Foreground = Palette.Brush(color),
    };

    public static TextBlock Label(string text, double size, Color color, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight ?? FontWeights.Normal,
        Foreground = Palette.Brush(color),
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>按钮 / 分段选项用的单行文字：不覆盖 Foreground 以继承按钮状态色，且不允许折行。</summary>
    public static TextBlock SingleLineContent(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>更新单行按钮文字，保持 CharacterEllipsis 与 NoWrap。</summary>
    public static void SetButtonText(Button button, string text)
    {
        if (button is SurfaceButton surfaceButton)
        {
            // 图标 + 文字的胶囊只换文字；直接改 Content 会把承载六态的 Surface 换掉。
            var body = surfaceButton.BodyHost.Children.FirstOrDefault();
            var innerLabel = body as TextBlock ?? (body as Panel)?.Children.OfType<TextBlock>().LastOrDefault();
            if (innerLabel is null) return;
            innerLabel.Text = text;
            AutomationProperties.SetName(surfaceButton, text);
            return;
        }
        if (button.Content is TextBlock label) label.Text = text;
        else button.Content = SingleLineContent(text);
    }

    /// <summary>没有底色和边框的按钮：看起来就是内容本身，仍然支持 Tab、空格和屏幕阅读器。</summary>
    public static Button PlainButton(Palette palette, FrameworkElement content)
    {
        var button = new Button
        {
            Content = content,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(palette.ControlCorner),
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        ClearNativeButtonChrome(button);
        ApplyFocusVisual(button, palette);
        return button;
    }

    /// <summary>
    /// 通用无障碍可聚焦按钮原语工厂（供侧栏导航、主题卡、配色芯片、搜索结果行、工具按钮、截图按钮全量复用）。
    /// 返回真实 <see cref="SurfaceButton"/>（继承自 <see cref="Button"/>）。
    /// </summary>
    public static SurfaceButton InteractiveSurfaceButton(
        Palette palette,
        UIElement content,
        Action? action,
        SurfaceButtonTone tone = SurfaceButtonTone.Neutral,
        double? width = null,
        double? height = null,
        double? minWidth = null,
        double? minHeight = null,
        double? cornerRadius = null,
        Thickness? padding = null,
        double pressScale = Palette.CapsulePressScale,
        string? automationName = null,
        string? tooltip = null,
        bool selected = false,
        bool enabled = true,
        HorizontalAlignment contentHorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment contentVerticalAlignment = VerticalAlignment.Center,
        Func<Palette, bool, bool, bool, (Color Fill, Color Border, double BorderWidth)>? customPainter = null,
        Action<Palette, bool, bool, bool>? stateHook = null)
    {
        var button = new SurfaceButton(
            palette,
            content,
            action,
            tone: tone,
            cornerRadius: cornerRadius,
            surfacePadding: padding,
            pressScale: pressScale,
            automationName: automationName,
            tooltip: tooltip,
            selected: selected,
            enabled: enabled,
            contentHorizontalAlignment: contentHorizontalAlignment,
            contentVerticalAlignment: contentVerticalAlignment,
            customPainter: customPainter,
            stateHook: stateHook);
        if (width is { } w) button.Width = w;
        if (height is { } h) button.Height = h;
        if (minWidth is { } mw) button.MinWidth = mw;
        if (minHeight is { } mh) button.MinHeight = mh;
        return button;
    }

    /// <summary>
    /// 28×28 无框 Ghost 顶栏图标按钮（Spec §5.1 / §6.1）：
    /// 常态透明底 + 0 描边 + TextSecondary 图标；Hover BgHover + TextPrimary；
    /// Active (selected) 显现 Accent@0.14 + SelectionBorderWidth Accent@1.0 实框 + Accent 图标；
    /// 按下微缩放 0.94（Pixel/Brutal 禁缩放），完整支持 Tab 双层焦点环与 ToolTip。
    /// </summary>
    public static SurfaceButton ToolbarGhostIconButton(
        Palette palette,
        string glyph,
        string tooltip,
        Action action,
        bool active = false,
        bool enabled = true,
        double size = 28,
        double iconSize = 13)
    {
        var icon = Glyph(glyph, iconSize, active ? palette.Accent : palette.TextSecondary);
        var button = InteractiveSurfaceButton(
            palette,
            icon,
            action,
            tone: SurfaceButtonTone.Ghost,
            width: size,
            height: size,
            cornerRadius: palette.ControlCorner,
            pressScale: Palette.IconPressScale,
            automationName: tooltip,
            tooltip: tooltip,
            selected: active,
            enabled: enabled);
#if PASTEPLUS_DEBUG_TOOLS
        PastePlus.App.DebugTools.DebugInteraction.Register(
            button,
            "button",
            invoke: () => { if (button.IsEnabled && !button.IsLoading) action(); },
            isSelected: () => button.Selected,
            getText: () => tooltip);
#endif
        return button;
    }

    /// <summary>直接返回真实 <see cref="SurfaceButton"/> 的带底框图标按钮（默认 30×30，紧凑顶栏可传 size: 28）。</summary>
    public static SurfaceButton CreateIconButton(
        Palette palette,
        string glyph,
        string tooltip,
        Action action,
        double size = 30,
        double iconSize = 13,
        bool selected = false,
        bool enabled = true)
    {
        var icon = Glyph(glyph, iconSize, selected ? palette.Accent : palette.TextSecondary);
        var button = InteractiveSurfaceButton(
            palette,
            icon,
            action,
            tone: SurfaceButtonTone.Neutral,
            width: size,
            height: size,
            cornerRadius: palette.ControlCorner,
            pressScale: Palette.IconPressScale,
            automationName: tooltip,
            tooltip: tooltip,
            selected: selected,
            enabled: enabled);
#if PASTEPLUS_DEBUG_TOOLS
        PastePlus.App.DebugTools.DebugInteraction.Register(
            button,
            "button",
            invoke: () => { if (button.IsEnabled && !button.IsLoading) action(); },
            isSelected: () => button.Selected,
            getText: () => tooltip);
#endif
        return button;
    }

    /// <summary>截图工具按钮支持 Tab、空格、六态与屏幕阅读器。</summary>
    public static Button ToolButton(Palette palette, string glyph, string title, Action action) =>
        CreateIconButton(palette, glyph, title, action, size: 28, iconSize: 14);

    /// <summary>
    /// 图标按钮（保持返回 <see cref="Border"/> 兼容既有字段签名，内部承载真实可聚焦 <see cref="SurfaceButton"/>）：
    /// 常态 bgHighlight + border，悬停 bgHover + accent@0.48，按下 PressedFill + 0.94 缩放，禁用透明度 0.40。
    /// </summary>
    public static Border IconButton(
        Palette palette,
        string glyph,
        string tooltip,
        Action action,
        double size = 30,
        double iconSize = 13,
        bool enabled = true)
    {
        var inner = CreateIconButton(palette, glyph, tooltip, action, size: size, iconSize: iconSize, enabled: enabled);
        return WrapCompatibleBorder(inner);
    }

    /// <summary>工具栏里分隔两组按钮的 1×16 竖线（Spec §6.1）。</summary>
    public static Border ToolbarDivider(Palette palette) => new()
    {
        Width = 1,
        Height = 16,
        Margin = new Thickness(4, 0, 4, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = Palette.Brush(palette.Border),
    };

    /// <summary>“N 条”状态胶囊：高 28，bgHighlight 底 + border 描边，12pt semibold。</summary>
    public static (Border Chip, TextBlock Text) StatusChip(Palette palette, string glyph)
    {
        var text = Label("", 12, palette.TextSecondary, FontWeights.SemiBold);
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(Glyph(glyph, 10, palette.TextSecondary));
        content.Children.Add(text);
        var chip = new Border
        {
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(palette.PillCorner),
            Background = Palette.Brush(palette.BgHighlight),
            BorderBrush = Palette.Brush(palette.Border),
            BorderThickness = new Thickness(1),
            Child = content,
        };
        return (chip, text);
    }

    /// <summary>
    /// 筛选胶囊（Spec §3.1 / §4.3 / §5.1）：基于真实 <see cref="SurfaceButton"/>，支持 Tab 双层焦点环与 Space/Enter。
    /// 选中态：SelectedFill 底 + SelectionBorderWidth Accent@1.0 实色描边 + TextPrimary SemiBold 文字；
    /// 未选中：透明底，悬停 BgHover + TextSecondary。
    /// </summary>
    public sealed class FilterPill
    {
        private readonly Ellipse _dot;
        private readonly TextBlock _text;

        /// <param name="compact">窄窗口（托盘）用：去掉类型圆点、左右 8，对应 mac PanelFilterButton 的 isCompact。</param>
        public FilterPill(Palette palette, string title, Color tint, Action selected, bool compact = false)
        {
            _dot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = Palette.Brush(tint),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = compact ? Visibility.Collapsed : Visibility.Visible,
            };
            _text = Label(title, 12, palette.TextMuted, FontWeights.SemiBold);
            _text.VerticalAlignment = VerticalAlignment.Center;
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            content.Children.Add(_dot);
            content.Children.Add(_text);
            Button = InteractiveSurfaceButton(
                palette,
                content,
                selected,
                tone: SurfaceButtonTone.Ghost,
                height: 28,
                cornerRadius: palette.PillCorner,
                padding: new Thickness(compact ? 8 : 10, 0, compact ? 8 : 10, 0),
                pressScale: Palette.CapsulePressScale,
                automationName: title,
                stateHook: (p, hover, pressed, isSelected) =>
                {
                    _dot.Opacity = isSelected ? 1.0 : 0.65;
                    _text.Foreground = Palette.Brush(
                        isSelected
                            ? p.TextPrimary
                            : (hover || pressed) ? p.TextSecondary : p.TextMuted);
                });
#if PASTEPLUS_DEBUG_TOOLS
            PastePlus.App.DebugTools.DebugInteraction.Register(
                Button,
                "tab",
                invoke: selected,
                isSelected: () => Button.Selected,
                getText: () => title);
#endif
        }

        public SurfaceButton Button { get; }

        public Button Element => Button;

        public void SetSelected(bool selected) => Button.SetSelected(selected);
    }

    /// <summary>选中项的强调竖条：粗野主义纯色、赛博朋克/像素双段撞色、其余平滑垂直渐变。</summary>
    public static Brush AccentGradient(Palette palette)
    {
        if (palette.UsesFlatSelectionAccent)
        {
            return Palette.Brush(palette.Accent);
        }
        if (palette.Style == ThemeStyle.Cyberpunk)
        {
            return new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = palette.Accent, Offset = 0 },
                    new GradientStop { Color = palette.Accent, Offset = 0.80 },
                    new GradientStop { Color = palette.AccentSecondary, Offset = 0.81 },
                    new GradientStop { Color = palette.AccentSecondary, Offset = 1 },
                },
            };
        }
        if (palette.Style == ThemeStyle.Pixel)
        {
            return new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = palette.Accent, Offset = 0 },
                    new GradientStop { Color = palette.Accent, Offset = 0.58 },
                    new GradientStop { Color = palette.Warning, Offset = 0.59 },
                    new GradientStop { Color = palette.Warning, Offset = 1 },
                },
            };
        }
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = palette.Accent, Offset = 0 },
                new GradientStop { Color = palette.AccentSecondary, Offset = 1 },
            },
        };
    }

    /// <summary>直接返回真实 <see cref="SurfaceButton"/> 的胶囊操作按钮（高默认 28，设置行可传 height: 30，禁用透明度 0.40）。</summary>
    public static SurfaceButton CreateActionPillButton(
        Palette palette,
        string text,
        string? glyph,
        Action action,
        bool prominent = false,
        bool danger = false,
        bool enabled = true,
        double height = 28,
        double minWidth = 0)
    {
        var tone = (prominent, danger) switch
        {
            (true, true) => SurfaceButtonTone.Danger,
            (true, false) => SurfaceButtonTone.Primary,
            (false, true) => SurfaceButtonTone.DangerSubtle,
            _ => SurfaceButtonTone.Neutral,
        };
        var fg = tone switch
        {
            SurfaceButtonTone.Danger => palette.DangerForeground,
            SurfaceButtonTone.Primary => palette.AccentForeground,
            SurfaceButtonTone.DangerSubtle => palette.Danger,
            _ => palette.TextPrimary,
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (glyph is not null)
        {
            var icon = Glyph(glyph, 11, fg);
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
        }
        var label = Label(text, 12, fg, FontWeights.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);

        var button = InteractiveSurfaceButton(
            palette,
            row,
            action,
            tone: tone,
            height: height,
            minWidth: minWidth > 0 ? minWidth : null,
            cornerRadius: palette.ControlCorner,
            padding: new Thickness(12, 0, 12, 0),
            pressScale: Palette.CapsulePressScale,
            automationName: text,
            enabled: enabled);
#if PASTEPLUS_DEBUG_TOOLS
        PastePlus.App.DebugTools.DebugInteraction.Register(
            button,
            "button",
            invoke: () => { if (button.IsEnabled && !button.IsLoading) action(); },
            getText: () => text);
#endif
        return button;
    }

    /// <summary>胶囊操作按钮（保持返回 <see cref="Border"/> 兼容既有调用方，内部承载真实可聚焦 <see cref="SurfaceButton"/>）。</summary>
    public static Border ActionPillButton(
        Palette palette, string text, string? glyph, Action action,
        bool prominent = false, bool danger = false, bool enabled = true)
    {
        var inner = CreateActionPillButton(palette, text, glyph, action, prominent: prominent, danger: danger, enabled: enabled, height: 28);
        return WrapCompatibleBorder(inner);
    }

    /// <summary>取 <see cref="IconButton"/> / <see cref="ActionPillButton"/> 外层里的真实按钮，用来切换选中态、图标或加载态。</summary>
    public static SurfaceButton? SurfaceButtonOf(Border wrapper) => wrapper.Child as SurfaceButton;

    /// <summary>给调用方持有 <see cref="Border"/> 字段的场景包一层（IsHitTestVisible / ToolTip 转给内层按钮）。</summary>
    public static Border WrapCompatibleBorder(SurfaceButton inner)
    {
        var wrapper = new Border
        {
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Palette.Brush(Colors.Transparent),
            Child = inner,
        };
        wrapper.RegisterPropertyChangedCallback(UIElement.IsHitTestVisibleProperty, (_, _) =>
        {
            inner.DimWhenDisabled = wrapper.Opacity >= 0.99;
            inner.IsEnabled = wrapper.IsHitTestVisible;
        });
        // 内层按钮的提示会盖住外层的，调用方给外层换提示时同步进去。
        wrapper.RegisterPropertyChangedCallback(ToolTipService.ToolTipProperty, (_, _) =>
        {
            if (ToolTipService.GetToolTip(wrapper) is string tooltip) inner.SetTooltip(tooltip);
        });
        wrapper.RegisterPropertyChangedCallback(AutomationProperties.NameProperty, (_, _) =>
        {
            var assigned = AutomationProperties.GetName(wrapper);
            if (!string.IsNullOrEmpty(assigned)) AutomationProperties.SetName(inner, assigned);
        });
        return wrapper;
    }

    /// <summary>正在收集的收藏夹胶囊提示（高 28，停止钮升级为 24×24 可聚焦无障碍热区）。</summary>
    public static Border GroupCollectingChip(ClipboardGroup group, Palette palette, Action onStop)
    {
        var tint = Palette.GroupColor(group.ColorIndex);
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(tint), VerticalAlignment = VerticalAlignment.Center };
        var text = Label(L($"正在收集：{group.Name}", $"To: {group.Name}"), 11, palette.TextPrimary, FontWeights.SemiBold);
        text.MaxWidth = 140;
        text.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(text, L($"正在收集到「{group.Name}」", $"Collecting into \"{group.Name}\""));

        var stop = ToolbarGhostIconButton(
            palette,
            Icons.Stop,
            L("停止收集", "Stop Collecting"),
            onStop,
            size: 24,
            iconSize: 10);

        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(dot);
        content.Children.Add(text);
        content.Children.Add(stop);
        return new Border
        {
            Height = 28,
            Padding = new Thickness(10, 0, 4, 0),
            CornerRadius = new CornerRadius(Math.Min(14, palette.PillCorner)),
            Background = Palette.Brush(tint, 0.14),
            BorderBrush = Palette.Brush(tint, 0.45),
            BorderThickness = new Thickness(1),
            Child = content,
        };
    }

    /// <summary>记录卡片顶部的收藏夹色带：属于几个收藏夹就分几段，最多 3 段，再多显示「+N」。</summary>
    public static Grid BuildGroupStripe(IReadOnlyList<int> colorIndexes, Palette palette)
    {
        var grid = new Grid { Height = 10, ColumnSpacing = 2, IsHitTestVisible = false };
        var shownCount = Math.Min(3, colorIndexes.Count);
        for (var i = 0; i < shownCount; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bar = new Border
            {
                Height = 3,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(palette.CardCorner == 0 ? 0 : 1.5),
                Background = Palette.Brush(Palette.GroupColor(colorIndexes[i])),
            };
            Grid.SetColumn(bar, i);
            grid.Children.Add(bar);
        }
        if (colorIndexes.Count > shownCount)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var extra = Label($"+{colorIndexes.Count - shownCount}", 10, palette.TextMuted, FontWeights.SemiBold);
            extra.Margin = new Thickness(2, -3, 0, 0);
            Grid.SetColumn(extra, shownCount);
            grid.Children.Add(extra);
        }
        return grid;
    }

    /// <summary>托盘小卡片 / 列表行右侧的收藏夹彩色小圆点。</summary>
    public static StackPanel BuildFolderDots(IReadOnlyList<int> colorIndexes, Palette palette)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var shownCount = Math.Min(3, colorIndexes.Count);
        for (var i = 0; i < shownCount; i++)
        {
            row.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Palette.Brush(Palette.GroupColor(colorIndexes[i])) });
        }
        if (colorIndexes.Count > shownCount)
        {
            row.Children.Add(Label($"+{colorIndexes.Count - shownCount}", 10, palette.TextMuted, FontWeights.SemiBold));
        }
        return row;
    }

    /// <summary>多选模式下卡片右上角的勾选圆圈（对勾强制使用 AccentForeground）。</summary>
    public static Border BuildMultiSelectBadge(bool isChecked, Palette palette) => new()
    {
        Width = 20,
        Height = 20,
        CornerRadius = new CornerRadius(Math.Min(10, palette.PillCorner)),
        Background = Palette.Brush(isChecked ? palette.Accent : palette.BgElevated, isChecked ? 1 : 0.9),
        BorderBrush = Palette.Brush(isChecked ? palette.Accent : palette.Border),
        BorderThickness = new Thickness(1.5),
        IsHitTestVisible = false,
        Child = isChecked ? Glyph(Icons.Check, 10, palette.AccentForeground) : null,
    };

    /// <summary>「收藏到」菜单项列表：最近 5 个收藏夹（已在其中的打勾，再点移出）、更多收藏夹、新建收藏夹。</summary>
    public static List<MenuFlyoutItemBase> BuildAddToFolderItems(
        IReadOnlyList<ClipboardGroupSummary> groups,
        IReadOnlyDictionary<Guid, List<Guid>> membership,
        IReadOnlyList<Guid> recordIds,
        Action<Guid, bool> setMembership,
        Action onNewFolder)
    {
        var items = new List<MenuFlyoutItemBase>();
        var (recent, others) = FavoriteFolderPresentation.SplitMenuGroups(groups);

        bool ContainsAll(Guid groupId) =>
            recordIds.Count > 0 && recordIds.All(id => membership.TryGetValue(id, out var list) && list.Contains(groupId));

        ToggleMenuFlyoutItem GroupToggle(ClipboardGroup group)
        {
            var isMember = ContainsAll(group.Id);
            var item = new ToggleMenuFlyoutItem { Text = group.Name, IsChecked = isMember };
            item.Click += (_, _) => setMembership(group.Id, !isMember);
            return item;
        }

        foreach (var group in recent) items.Add(GroupToggle(group));
        if (others.Count > 0)
        {
            var more = new MenuFlyoutSubItem { Text = L("更多收藏夹", "More Folders") };
            foreach (var group in others) more.Items.Add(GroupToggle(group));
            items.Add(more);
        }
        if (items.Count > 0) items.Add(new MenuFlyoutSeparator());
        var create = new MenuFlyoutItem { Text = L("新建收藏夹…", "New Folder…"), Icon = new FontIcon { Glyph = Icons.FolderAdd } };
        create.Click += (_, _) => onNewFolder();
        items.Add(create);
        return items;
    }

    /// <summary>「收藏到」子菜单：最近 5 个收藏夹（已在其中的打勾，再点移出）、更多收藏夹、新建收藏夹。</summary>
    public static MenuFlyoutSubItem BuildAddToFolderSubMenu(
        IReadOnlyList<ClipboardGroupSummary> groups,
        IReadOnlyDictionary<Guid, List<Guid>> membership,
        IReadOnlyList<Guid> recordIds,
        Action<Guid, bool> setMembership,
        Action onNewFolder)
    {
        var sub = new MenuFlyoutSubItem { Text = L("收藏到", "Add to Folder"), Icon = new FontIcon { Glyph = Icons.Folder } };
        foreach (var item in BuildAddToFolderItems(groups, membership, recordIds, setMembership, onNewFolder))
        {
            sub.Items.Add(item);
        }
        return sub;
    }

    /// <summary>收藏夹卡片的右键菜单项，历史面板与托盘小面板共用。</summary>
    public static List<MenuFlyoutItemBase> BuildFolderContextMenuItems(
        ClipboardGroup group, bool isCollecting, bool isEmpty, bool isExporting, Palette palette,
        Action onOpen, Action onEdit, Action onToggleCollecting, Action onExport, Action onDelete)
    {
        MenuFlyoutItem Item(string text, string glyph, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        var delete = Item(L("删除收藏夹", "Delete Folder"), Icons.Delete, onDelete);
        delete.Foreground = Palette.Brush(palette.Danger);
        return
        [
            Item(L("打开", "Open"), Icons.Grid, onOpen),
            Item(L("重命名和颜色…", "Rename & Color…"), Icons.Edit, onEdit),
            Item(isCollecting ? L("停止收集", "Stop Collecting") : L("开始收集", "Start Collecting"), isCollecting ? Icons.Stop : Icons.Download, onToggleCollecting),
            Item(
                isExporting ? L("正在导出…", "Exporting…") : L("导出为 Markdown", "Export as Markdown"),
                Icons.Export,
                onExport,
                enabled: !isEmpty && !isExporting),
            new MenuFlyoutSeparator(),
            delete,
        ];
    }

    /// <summary>
    /// 滑块式分段选择器（Spec §1.2 / §4.1 / §5.1）：
    /// 外框高 28（ControlCorner），内部滑块高 24（SegmentedThumbCorner = max(0, ControlCorner - 2)），
    /// 各分段为真实 WinUI <see cref="Button"/>（选中项作为 Roving TabStop 支持 Tab 聚焦，← / → / Home / End 键盘切段），
    /// 并实时读取 <see cref="Motion.AnimationsEnabled"/>。
    /// </summary>
    public static SegmentedControl CreateSegmented(
        Palette palette,
        string[] titles,
        int selected,
        Action<int> changed,
        double minItemWidth = 52,
        bool commitAfterSlide = false) =>
        new(palette, titles, selected, changed, minItemWidth, commitAfterSlide);

    public sealed class SegmentedControl
    {
        private const double SegmentSpacing = 2.0;

        private readonly Palette _palette;
        private readonly Action<int> _changed;
        private readonly bool _commitAfterSlide;
        private readonly StackPanel _row;
        private readonly Border _indicator;
        private readonly TranslateTransform _indicatorTransform = new();
        private readonly List<Button> _items = [];
        private readonly List<TextBlock> _labels = [];
        private int _selected;
        private int _hovered = -1;
        private bool _positioned;
        private double _currentX;
        private double _currentWidth;
        private bool _animating;
        private long _animStartTicks;
        private double _fromX;
        private double _fromWidth;
        private double _toX;
        private double _toWidth;
        private Action? _pendingCommit;

        public SegmentedControl(
            Palette palette,
            string[] titles,
            int selected,
            Action<int> changed,
            double minItemWidth = 52,
            bool commitAfterSlide = false)
        {
            _palette = palette;
            _changed = changed;
            _commitAfterSlide = commitAfterSlide;
            _selected = titles.Length == 0 ? 0 : Math.Clamp(selected, 0, titles.Length - 1);

            var outerCorner = palette.ControlCorner;
            var innerCorner = palette.SegmentedThumbCorner;
            var horizontalPad = minItemWidth < 52 ? 9 : 11;

            _indicator = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 24,
                CornerRadius = new CornerRadius(innerCorner),
                Background = Palette.Brush(palette.BgElevated),
                BorderBrush = Palette.Brush(Palette.Alpha(palette.Accent, 0.48)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransform = _indicatorTransform,
            };

            _row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = SegmentSpacing,
                VerticalAlignment = VerticalAlignment.Center,
            };

            for (var i = 0; i < titles.Length; i++)
            {
                var index = i;
                var label = new TextBlock
                {
                    Text = titles[i],
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var item = new Button
                {
                    MinWidth = minItemWidth,
                    MinHeight = 24,
                    Height = 24,
                    Padding = new Thickness(horizontalPad, 0, horizontalPad, 0),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(innerCorner),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Content = label,
                    AllowFocusOnInteraction = false,
                };
                ClearNativeButtonChrome(item);
                ApplyFocusVisual(item, palette);
                AutomationProperties.SetName(item, titles[i]);

                item.PointerEntered += (_, _) =>
                {
                    if (_hovered == index) return;
                    _hovered = index;
                    PaintLabels();
                };
                item.PointerExited += (_, _) =>
                {
                    if (_hovered != index) return;
                    _hovered = -1;
                    PaintLabels();
                };
                item.Click += (_, _) => SelectFromUser(index);
                item.PreviewKeyDown += (_, e) => OnSegmentKeyDown(e);
#if PASTEPLUS_DEBUG_TOOLS
                var segmentTitle = titles[i];
                PastePlus.App.DebugTools.DebugInteraction.Register(
                    item,
                    "segment",
                    invoke: () => SelectFromUser(index),
                    isSelected: () => _selected == index,
                    getText: () => segmentTitle);
#endif
                _items.Add(item);
                _labels.Add(label);
                _row.Children.Add(item);
            }

            var host = new Grid { VerticalAlignment = VerticalAlignment.Center };
            host.Children.Add(_indicator);
            host.Children.Add(_row);

            Root = new Border
            {
                Height = 28,
                Padding = new Thickness(1), // 描边 1 + 内边距 1，两侧合计 4，正好放下 24 高滑块
                CornerRadius = new CornerRadius(outerCorner),
                Background = Palette.Brush(palette.BgHighlight),
                BorderBrush = Palette.Brush(palette.BorderSubtle),
                BorderThickness = new Thickness(1),
                Child = host,
            };

            _row.Loaded += (_, _) => SnapIndicatorToSelected();
            _row.SizeChanged += (_, _) =>
            {
                if (_animating)
                {
                    if (TryMeasureSegment(_selected, out var targetX, out var targetWidth))
                    {
                        _toX = targetX;
                        _toWidth = targetWidth;
                    }
                    return;
                }
                SnapIndicatorToSelected();
            };
            Root.Unloaded += (_, _) => StopAnimation(runPendingCommit: false);

            SyncTabStops();
            PaintLabels();
        }

        public Border Root { get; }

        public int SelectedIndex => _selected;

        public void SetSelected(int index, bool animate = true)
        {
            if (_items.Count == 0) return;
            var clamped = Math.Clamp(index, 0, _items.Count - 1);
            if (_selected == clamped && _positioned) return;
            _selected = clamped;
            SyncTabStops();
            PaintLabels();
            MoveIndicatorToSelected(animate, onCompleted: null);
        }

        private void OnSegmentKeyDown(KeyRoutedEventArgs e)
        {
            if (_items.Count <= 1) return;
            var next = e.Key switch
            {
                VirtualKey.Left => (_selected - 1 + _items.Count) % _items.Count,
                VirtualKey.Right => (_selected + 1) % _items.Count,
                VirtualKey.Home => 0,
                VirtualKey.End => _items.Count - 1,
                _ => -1,
            };
            if (next < 0) return;
            e.Handled = true;
            SelectFromUser(next);
            _items[next].Focus(FocusState.Keyboard);
        }

        private void SelectFromUser(int index)
        {
            if (index < 0 || index >= _items.Count || index == _selected) return;
            _selected = index;
            SyncTabStops();
            PaintLabels();

            if (_commitAfterSlide)
            {
                MoveIndicatorToSelected(animate: true, onCompleted: () => _changed(index));
            }
            else
            {
                MoveIndicatorToSelected(animate: true, onCompleted: null);
                _changed(index);
            }
        }

        private void SyncTabStops()
        {
            for (var i = 0; i < _items.Count; i++)
            {
                _items[i].IsTabStop = i == _selected;
            }
        }

        private void PaintLabels()
        {
            for (var i = 0; i < _labels.Count; i++)
            {
                var color = i == _selected
                    ? _palette.TextPrimary
                    : i == _hovered
                        ? _palette.TextSecondary
                        : _palette.TextMuted;
                _labels[i].Foreground = Palette.Brush(color);
            }
        }

        private bool TryMeasureSegment(int index, out double x, out double width)
        {
            x = 0;
            width = 0;
            if (index < 0 || index >= _items.Count) return false;
            var targetWidth = _items[index].ActualWidth;
            if (targetWidth <= 0) return false;
            double offset = 0;
            for (var i = 0; i < index; i++)
            {
                var itemWidth = _items[i].ActualWidth;
                if (itemWidth <= 0) return false;
                offset += itemWidth + SegmentSpacing;
            }
            x = offset;
            width = targetWidth;
            return true;
        }

        private void SnapIndicatorToSelected()
        {
            if (!TryMeasureSegment(_selected, out var x, out var width)) return;
            ApplyIndicatorBounds(x, width);
            _positioned = true;
            _indicator.Opacity = 1;
        }

        private void MoveIndicatorToSelected(bool animate, Action? onCompleted)
        {
            if (!TryMeasureSegment(_selected, out var targetX, out var targetWidth))
            {
                StopAnimation(runPendingCommit: false);
                onCompleted?.Invoke();
                return;
            }

            if (!animate || !Motion.AnimationsEnabled || !_positioned || _currentWidth <= 0)
            {
                StopAnimation(runPendingCommit: false);
                ApplyIndicatorBounds(targetX, targetWidth);
                _positioned = true;
                _indicator.Opacity = 1;
                onCompleted?.Invoke();
                return;
            }

            _fromX = _currentX;
            _fromWidth = _currentWidth;
            _toX = targetX;
            _toWidth = targetWidth;
            _animStartTicks = Stopwatch.GetTimestamp();
            _pendingCommit = onCompleted;
            if (!_animating)
            {
                _animating = true;
                CompositionTarget.Rendering += OnSlideRendering;
            }
        }

        private void OnSlideRendering(object? sender, object e)
        {
            if (!_animating) return;
            var elapsedMs = Stopwatch.GetElapsedTime(_animStartTicks).TotalMilliseconds;
            var progress = elapsedMs / Motion.SelectMs;
            if (progress >= 1.0)
            {
                ApplyIndicatorBounds(_toX, _toWidth);
                StopAnimation(runPendingCommit: true);
                return;
            }

            var (x, width) = SegmentedSlideMath.InterpolatePill(_fromX, _fromWidth, _toX, _toWidth, progress);
            ApplyIndicatorBounds(x, width);
        }

        private void ApplyIndicatorBounds(double x, double width)
        {
            _currentX = x;
            _currentWidth = width;
            _indicatorTransform.X = x;
            _indicator.Width = width;
        }

        private void StopAnimation(bool runPendingCommit)
        {
            if (_animating)
            {
                _animating = false;
                CompositionTarget.Rendering -= OnSlideRendering;
            }
            var commit = _pendingCommit;
            _pendingCommit = null;
            if (runPendingCommit) commit?.Invoke();
        }
    }

    /// <summary>界面重建后把键盘焦点（含双层焦点环）恢复到新生成的目标控件上。</summary>
    public static void FocusKeyboardWhenReady(Control control)
    {
        if (control.IsLoaded)
        {
            control.Focus(FocusState.Keyboard);
            return;
        }
        RoutedEventHandler? onLoaded = null;
        onLoaded = (_, _) =>
        {
            control.Loaded -= onLoaded;
            control.Focus(FocusState.Keyboard);
        };
        control.Loaded += onLoaded;
    }

    /// <summary>
    /// 为单选分组（主题形态卡、配色芯片、拼图版式、风格标签、色板）挂载 UIA 选中态与方向键（←/→/↑/↓/Home/End）组内移动选择。
    /// </summary>
    public static void BindSingleSelectGroup(
        IReadOnlyList<SurfaceButton> buttons,
        int selectedIndex,
        Func<int> columnsProvider,
        Action<int> selectFromKeyboard)
    {
        var count = buttons.Count;
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var button = buttons[index];
            button.ConfigureSelectionItem(index == selectedIndex, index + 1, count);
            button.PreviewKeyDown += (_, e) =>
            {
                if (count <= 0) return;
                var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (ctrl || alt) return;
                var next = e.Key switch
                {
                    VirtualKey.Left => SelectionGroupNavigation.Move(index, count, columnsProvider(), -1, 0),
                    VirtualKey.Right => SelectionGroupNavigation.Move(index, count, columnsProvider(), 1, 0),
                    VirtualKey.Up => SelectionGroupNavigation.Move(index, count, columnsProvider(), 0, -1),
                    VirtualKey.Down => SelectionGroupNavigation.Move(index, count, columnsProvider(), 0, 1),
                    VirtualKey.Home => 0,
                    VirtualKey.End => count - 1,
                    _ => -1,
                };
                if (next < 0) return;
                e.Handled = true;
                selectFromKeyboard(next);
            };
        }
    }

    private static class Colors
    {
        public static readonly Color Transparent = Color.FromArgb(0, 0, 0, 0);
    }
}
