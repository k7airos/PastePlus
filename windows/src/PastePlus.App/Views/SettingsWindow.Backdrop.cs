using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.App.Services;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Native.Windowing;
using Windows.UI;
using Windows.UI.ViewManagement;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private const double BackdropPreviewHeight = 104;
    private const int BackdropCommitDebounceMs = 150;

    private PanelBackdropImageStore? _backdropStore;
    private bool _ownsBackdropStore;
    private EventHandler? _backdropPreviewChanged;
    private EventHandler? _backdropStoreChanged;
    private Debouncer? _backdropCommitDebouncer;
    private PanelBackdropSettings _backdropDraft = PanelBackdropSettings.Default;
    private PanelBackdropSettings _backdropCommitted = PanelBackdropSettings.Default;
    private Action<PanelBackdropSettings>? _backdropSave;
    private bool _backdropDirty;
    private bool _updatingBackdropControls;
    private int _backdropPreviewGeneration;
    private Image? _backdropPreviewImage;

    /// <summary>由 App 注入与历史面板共享的 <see cref="PanelBackdropImageStore"/>；未注入时设置页会按需自建实例。</summary>
    public void SetPanelBackdropStore(PanelBackdropImageStore? store)
    {
        if (ReferenceEquals(_backdropStore, store)) return;
        DetachPanelBackdropSection();
        if (_ownsBackdropStore)
        {
            _backdropStore?.Dispose();
            _ownsBackdropStore = false;
        }
        _backdropStore = store;
    }

    /// <summary>
    /// 在外观页中构建「面板背景图」设置分组（对齐 macOS <c>SettingsPanelView+Appearance.swift</c>）。
    /// 通过参数接收当前值与保存回调，不耦合未合入的 <c>AppSettings</c> 字段。
    /// </summary>
    private void BuildPanelBackdropGroup(
        StackPanel page,
        PanelBackdropSettings current,
        Action<PanelBackdropSettings> save)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(save);

        DetachPanelBackdropSection();

        var store = EnsureBackdropStore();
        _backdropDraft = (current ?? PanelBackdropSettings.Default).Clamped();
        _backdropCommitted = _backdropDraft;
        _backdropSave = save;
        _backdropDirty = false;
        store.UpdateSettings(_backdropDraft);

        _backdropCommitDebouncer = new Debouncer(
            DispatcherQueue,
            TimeSpan.FromMilliseconds(BackdropCommitDebounceMs),
            CommitPendingBackdropDraft);

        var reduceTransparency = IsSystemReduceTransparencyEnabled();

        // 1. 启用开关
        var enableToggle = new ToggleSwitch { IsOn = _backdropDraft.IsEnabled, OnContent = "", OffContent = "", MinWidth = 0 };
        AutomationProperties.SetName(enableToggle, L("启用背景图", "Enable Backdrop"));

        // 2. 背景图片行（文件名/尺寸说明 + 选择/更换 + 清除）
        var chooseButton = ActionButton(
            _backdropDraft.HasImage ? L("更换图片", "Replace") : L("选择图片", "Choose Image"),
            accent: !_backdropDraft.HasImage,
            () => { });
        var clearButton = ActionButton(L("清除", "Clear"), accent: false, () => { });
        clearButton.Visibility = _backdropDraft.HasImage ? Visibility.Visible : Visibility.Collapsed;

        var imageButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        imageButtons.Children.Add(chooseButton);
        imageButtons.Children.Add(clearButton);

        var imageRow = Row(L("背景图片", "Backdrop Image"), FormatBackdropImageDetail(_backdropDraft, store), imageButtons);
        var imageDetailLabel = imageRow.Children[0] is StackPanel imageTextStack && imageTextStack.Children.Count > 1
            ? imageTextStack.Children[1] as TextBlock
            : null;

        // 3. 实时预览条（背景图 + 主题可读性遮罩 + 迷你卡片剪影 + 文件名角标）
        var previewImage = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        _backdropPreviewImage = previewImage;

        var previewScrim = new Border
        {
            IsHitTestVisible = false,
            Background = Palette.Brush(OpaqueColor(_palette.BgBase)),
        };

        var previewCaption = Label("", 10, _palette.TextSecondary, FontWeights.Medium);
        previewCaption.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        var previewCaptionChip = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 8, 0),
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(Math.Min(6, _palette.ControlCorner)),
            Background = Palette.Brush(_palette.BgElevated, 0.85),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = previewCaption,
        };

        var previewOverlay = BuildBackdropPreviewOverlay();
        var previewHost = new Grid
        {
            Height = BackdropPreviewHeight,
            Background = Palette.Brush(_palette.BgHighlight),
        };
        previewHost.Children.Add(previewImage);
        previewHost.Children.Add(previewScrim);
        previewHost.Children.Add(previewOverlay);
        previewHost.Children.Add(previewCaptionChip);

        var previewFrame = new Border
        {
            Margin = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(Math.Min(8, _palette.ControlCorner)),
            BorderBrush = Palette.Brush(_palette.Border),
            BorderThickness = new Thickness(1),
            Child = previewHost,
        };

        // 4. 显影度滑块（0–100%，5% 步进，150ms 防抖避免拖滑块闪烁）
        var intensitySlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 20,
            Width = 160,
            Value = Math.Round(_backdropDraft.ImageIntensity * 100.0),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(intensitySlider, L("显影度", "Intensity"));
        var intensityValueLabel = BuildMonoValueLabel($"{(int)Math.Round(_backdropDraft.ImageIntensity * 100.0)}%");
        Action onResetIntensity = null!;
        var intensityResetButton = IconButton(_palette, Icons.Refresh, L("恢复默认显影度", "Reset intensity"), () => onResetIntensity());
        AutomationProperties.SetName(intensityResetButton, L("恢复默认显影度", "Reset intensity"));
        var intensityControls = HorizontalControls(intensitySlider, intensityValueLabel, intensityResetButton);
        var intensityRow = Row(
            L("显影度", "Intensity"),
            L("控制背景图在卡片上的清晰程度。", "Controls how strongly the backdrop shows through."),
            intensityControls);

        // 5. 垂直位置滑块（0–100%，2% 步进，150ms 防抖）
        var verticalSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 2,
            SmallChange = 2,
            LargeChange = 10,
            Width = 160,
            Value = Math.Round(_backdropDraft.VerticalPosition * 100.0),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(verticalSlider, L("垂直位置", "Vertical Position"));
        var verticalValueLabel = BuildMonoValueLabel($"{(int)Math.Round(_backdropDraft.VerticalPosition * 100.0)}%");
        Action onResetVertical = null!;
        var verticalResetButton = IconButton(_palette, Icons.Refresh, L("恢复垂直居中", "Reset to center"), () => onResetVertical());
        AutomationProperties.SetName(verticalResetButton, L("恢复垂直居中", "Reset to center"));
        var verticalControls = HorizontalControls(verticalSlider, verticalValueLabel, verticalResetButton);
        var verticalRow = Row(
            L("垂直位置", "Vertical Position"),
            L("图片较高时可上下调整截取区域。", "Pan vertically when cropping tall images."),
            verticalControls);

        // 6. 模糊滑块（0–20 pt，1 pt 步进，150ms 防抖）
        var blurSlider = new Slider
        {
            Minimum = PanelBackdropPolicy.MinBlurRadius,
            Maximum = PanelBackdropPolicy.MaxBlurRadius,
            StepFrequency = 1,
            SmallChange = 1,
            LargeChange = 4,
            Width = 160,
            Value = Math.Round(_backdropDraft.BlurRadius),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(blurSlider, L("模糊", "Blur"));
        var blurValueLabel = BuildMonoValueLabel($"{(int)Math.Round(_backdropDraft.BlurRadius)} pt");
        Action onResetBlur = null!;
        var blurResetButton = IconButton(_palette, Icons.Refresh, L("关闭模糊", "Reset blur"), () => onResetBlur());
        AutomationProperties.SetName(blurResetButton, L("关闭模糊", "Reset blur"));
        var blurControls = HorizontalControls(blurSlider, blurValueLabel, blurResetButton);
        var blurRow = Row(
            L("模糊", "Blur"),
            L("轻度模糊背景，让文字更清晰。", "Softens the backdrop for readability."),
            blurControls);

        // 7. 错误提示与减弱透明度提示
        var errorText = Label("", 11, _palette.Danger, FontWeights.Medium);
        errorText.TextWrapping = TextWrapping.Wrap;
        var errorBanner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(14, 10, 14, 10),
        };
        var errorIcon = Glyph(Icons.Warning, 11, _palette.Danger);
        errorIcon.VerticalAlignment = VerticalAlignment.Center;
        errorBanner.Children.Add(errorIcon);
        errorBanner.Children.Add(errorText);

        var reduceTransparencyBanner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(14, 10, 14, 10),
        };
        var rtIcon = Glyph(Icons.Info, 11, _palette.Warning);
        rtIcon.VerticalAlignment = VerticalAlignment.Center;
        var rtText = Label(
            L("已关闭 Windows「透明效果」，背景图已暂停。", "Paused while Windows Transparency Effects are turned off."),
            11,
            _palette.Warning,
            FontWeights.Medium);
        rtText.TextWrapping = TextWrapping.Wrap;
        reduceTransparencyBanner.Children.Add(rtIcon);
        reduceTransparencyBanner.Children.Add(rtText);

        var enableRow = Row(
            L("启用背景图", "Enable Backdrop"),
            L("选图后会自动保存副本，原图移动或删除不影响使用。", "A local copy is kept, so moving or deleting the original file won't break it."),
            enableToggle);

        var group = Group(
            L("面板背景图", "Panel Backdrop"),
            L("晾衣架仅在卡片和工具条内显示，间隙保持透明；标准卡片栏铺在底板；跟随光标不启用。",
              "Clothesline shows slices inside cards and toolbar with transparent gaps; Cards fills the panel; excluded in Cursor mode."),
            enableRow,
            imageRow,
            previewFrame,
            intensityRow,
            verticalRow,
            blurRow,
            errorBanner,
            reduceTransparencyBanner);

        void SyncControls()
        {
            var draft = _backdropDraft;
            var hasImage = draft.HasImage;
            var showBackdrop = draft.IsActive && !reduceTransparency;

            _updatingBackdropControls = true;
            try
            {
                if (enableToggle.IsOn != draft.IsEnabled) enableToggle.IsOn = draft.IsEnabled;
                var targetIntensity = Math.Round(draft.ImageIntensity * 100.0);
                if (Math.Abs(intensitySlider.Value - targetIntensity) > 1e-6) intensitySlider.Value = targetIntensity;
                var targetVertical = Math.Round(draft.VerticalPosition * 100.0);
                if (Math.Abs(verticalSlider.Value - targetVertical) > 1e-6) verticalSlider.Value = targetVertical;
                var targetBlur = Math.Round(draft.BlurRadius);
                if (Math.Abs(blurSlider.Value - targetBlur) > 1e-6) blurSlider.Value = targetBlur;
            }
            finally
            {
                _updatingBackdropControls = false;
            }

            SetButtonText(chooseButton, hasImage ? L("更换图片", "Replace") : L("选择图片", "Choose Image"));
            StyleActionButton(chooseButton, accent: !hasImage);
            clearButton.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;

            if (imageDetailLabel is not null)
                imageDetailLabel.Text = FormatBackdropImageDetail(draft, store);

            previewCaption.Text = FormatBackdropPreviewBadge(draft, store);
            previewCaptionChip.Visibility = string.IsNullOrEmpty(previewCaption.Text) ? Visibility.Collapsed : Visibility.Visible;
            previewImage.Visibility = showBackdrop ? Visibility.Visible : Visibility.Collapsed;
            previewScrim.Opacity = showBackdrop
                ? PanelBackdropPolicy.ScrimOpacity(draft.ImageIntensity, _palette.IsDark, reduceTransparency)
                : 1.0;

            intensityValueLabel.Text = $"{(int)Math.Round(draft.ImageIntensity * 100.0)}%";
            SetResetButtonEnabled(intensityResetButton, Math.Abs(draft.ImageIntensity - PanelBackdropSettings.DefaultImageIntensity) >= 0.005);

            verticalValueLabel.Text = $"{(int)Math.Round(draft.VerticalPosition * 100.0)}%";
            SetResetButtonEnabled(verticalResetButton, Math.Abs(draft.VerticalPosition - PanelBackdropSettings.DefaultVerticalPosition) >= 0.005);

            blurValueLabel.Text = $"{(int)Math.Round(draft.BlurRadius)} pt";
            SetResetButtonEnabled(blurResetButton, draft.BlurRadius >= 0.05);

            SetGroupRowVisibility(group, previewFrame, hasImage);
            SetGroupRowVisibility(group, intensityRow, hasImage);
            SetGroupRowVisibility(group, verticalRow, hasImage);
            SetGroupRowVisibility(group, blurRow, hasImage);

            var error = store.LastErrorMessage;
            errorText.Text = error ?? "";
            SetGroupRowVisibility(group, errorBanner, !string.IsNullOrWhiteSpace(error));
            SetGroupRowVisibility(group, reduceTransparencyBanner, reduceTransparency && draft.IsActive);
            UpdateAppearanceStage(_palette, draft);
        }

        void RequestPreviewRender()
        {
            if (_closed || !_backdropDraft.HasImage) return;
            var scale = Math.Max(1.0, WindowHelper.ScaleFor(Hwnd));
            var widthDip = previewHost.ActualWidth > 8 ? previewHost.ActualWidth : 520;
            var pixelW = Math.Max(16, (int)Math.Round(widthDip * scale));
            var pixelH = Math.Max(16, (int)Math.Round(BackdropPreviewHeight * scale));
            store.PrepareSettingsPreview(pixelW, pixelH, scale);
        }

        async void RefreshPreviewImage()
        {
            var generation = ++_backdropPreviewGeneration;
            var bitmap = store.PreviewBitmap;
            if (_closed || !ReferenceEquals(_backdropPreviewImage, previewImage)) return;

            if (bitmap is null || !_backdropDraft.HasImage)
            {
                previewImage.Source = null;
                SyncControls();
                return;
            }

            try
            {
                var source = await ImageRendering.FromPixelsAsync(
                    bitmap.BgraPixels, bitmap.PixelWidth, bitmap.PixelHeight, premultipliedAlpha: true);
                if (_closed || generation != _backdropPreviewGeneration || !ReferenceEquals(_backdropPreviewImage, previewImage))
                    return;
                previewImage.Source = source;
                UpdateAppearanceStageBackdropImage(source);
                SyncControls();
            }
            catch (Exception error)
            {
                Log.Warn($"渲染设置页背景预览失败：{error.Message}");
            }
        }

        async Task PickAndImportAsync()
        {
            if (_closed) return;
            string? picked;
            try
            {
                picked = OpenFileDialog.ChooseImage(Hwnd, L("选择面板背景图片", "Choose Panel Backdrop Image"));
            }
            catch (Exception error)
            {
                Log.Error("打开背景图片选择框失败", error);
                MessageBoxes.Error(Hwnd, "PastePlus",
                    L($"无法打开文件选择框：{error.Message}", $"Unable to open file picker: {error.Message}"));
                SyncControls();
                return;
            }

            if (string.IsNullOrWhiteSpace(picked))
            {
                SyncControls();
                return;
            }

            FlushPendingBackdropDraft();
            var updated = await store.ImportImageAsync(picked, _backdropDraft);
            if (_closed) return;
            if (updated is not null)
            {
                _backdropDraft = updated;
                _backdropCommitted = updated;
                _backdropDirty = false;
                _backdropSave?.Invoke(updated);
                SyncControls();
                RequestPreviewRender();
            }
            else
            {
                SyncControls();
            }
        }

        void StageSliderChange(Func<PanelBackdropSettings, PanelBackdropSettings> transform)
        {
            var next = transform(_backdropDraft).Clamped();
            if (next == _backdropDraft) return;
            _backdropDraft = next;
            _backdropDirty = true;
            // 原地即时刷新预览与读数，150ms 防抖后再统一落盘与触发后台重渲染，避免拖滑块闪烁。
            SyncControls();
            _backdropCommitDebouncer?.Restart();
        }

        void ApplyImmediateChange(Func<PanelBackdropSettings, PanelBackdropSettings> transform)
        {
            _backdropCommitDebouncer?.Stop();
            var next = transform(_backdropDraft).Clamped();
            _backdropDraft = next;
            _backdropCommitted = next;
            _backdropDirty = false;
            store.UpdateSettings(next);
            _backdropSave?.Invoke(next);
            SyncControls();
            RequestPreviewRender();
        }

        enableToggle.Toggled += async (_, _) =>
        {
            if (_updatingBackdropControls || _closed) return;
            var nextEnabled = enableToggle.IsOn;
            if (nextEnabled && !_backdropDraft.HasImage)
            {
                await PickAndImportAsync();
                return;
            }
            if (nextEnabled == _backdropDraft.IsEnabled) return;
            ApplyImmediateChange(s => s with { IsEnabled = nextEnabled });
        };

        chooseButton.Click += async (_, _) => await PickAndImportAsync();

        clearButton.Click += (_, _) =>
        {
            if (_closed) return;
            _backdropCommitDebouncer?.Stop();
            var cleared = store.RemoveImage(_backdropDraft);
            _backdropDraft = cleared;
            _backdropCommitted = cleared;
            _backdropDirty = false;
            previewImage.Source = null;
            UpdateAppearanceStageBackdropImage(null);
            _backdropSave?.Invoke(cleared);
            SyncControls();
        };

        intensitySlider.ValueChanged += (_, args) =>
        {
            if (_updatingBackdropControls || _closed || !double.IsFinite(args.NewValue)) return;
            var stepped = PanelBackdropPolicy.StepIntensity(args.NewValue / 100.0);
            StageSliderChange(s => s with { ImageIntensity = stepped });
        };
        intensitySlider.PointerCaptureLost += (_, _) => FlushPendingBackdropDraft();
        intensitySlider.KeyUp += (_, _) => FlushPendingBackdropDraft();
        onResetIntensity = () => ApplyImmediateChange(s => s with { ImageIntensity = PanelBackdropSettings.DefaultImageIntensity });

        verticalSlider.ValueChanged += (_, args) =>
        {
            if (_updatingBackdropControls || _closed || !double.IsFinite(args.NewValue)) return;
            var stepped = PanelBackdropPolicy.StepVerticalPosition(args.NewValue / 100.0);
            StageSliderChange(s => s with { VerticalPosition = stepped });
        };
        verticalSlider.PointerCaptureLost += (_, _) => FlushPendingBackdropDraft();
        verticalSlider.KeyUp += (_, _) => FlushPendingBackdropDraft();
        onResetVertical = () => ApplyImmediateChange(s => s with { VerticalPosition = PanelBackdropSettings.DefaultVerticalPosition });

        blurSlider.ValueChanged += (_, args) =>
        {
            if (_updatingBackdropControls || _closed || !double.IsFinite(args.NewValue)) return;
            var stepped = PanelBackdropPolicy.StepBlurRadius(args.NewValue);
            StageSliderChange(s => s with { BlurRadius = stepped });
        };
        blurSlider.PointerCaptureLost += (_, _) => FlushPendingBackdropDraft();
        blurSlider.KeyUp += (_, _) => FlushPendingBackdropDraft();
        onResetBlur = () => ApplyImmediateChange(s => s with { BlurRadius = PanelBackdropSettings.DefaultBlurRadius });

        previewHost.SizeChanged += (_, _) => RequestPreviewRender();

        _backdropPreviewChanged = (_, _) => DispatcherQueue.TryEnqueue(RefreshPreviewImage);
        _backdropStoreChanged = (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            SyncControls();
        });
        store.PreviewChanged += _backdropPreviewChanged;
        store.Changed += _backdropStoreChanged;

        _detachPage += DetachPanelBackdropSection;

        SyncControls();
        if (_backdropDraft.HasImage)
        {
            if (store.PreviewBitmap is not null) RefreshPreviewImage();
            RequestPreviewRender();
        }

        RegisterSearchTarget("panel_backdrop", group);
        page.Children.Add(group);
    }

    private PanelBackdropImageStore EnsureBackdropStore()
    {
        if (_backdropStore is not null) return _backdropStore;
        _backdropStore = new PanelBackdropImageStore(_paths);
        _ownsBackdropStore = true;
        return _backdropStore;
    }

    private void CommitPendingBackdropDraft()
    {
        if (!_backdropDirty) return;
        _backdropDirty = false;
        var next = _backdropDraft.Clamped();
        if (next == _backdropCommitted) return;
        _backdropCommitted = next;
        _backdropStore?.UpdateSettings(next);
        _backdropSave?.Invoke(next);
    }

    private void FlushPendingBackdropDraft()
    {
        _backdropCommitDebouncer?.Stop();
        CommitPendingBackdropDraft();
    }

    private void DetachPanelBackdropSection()
    {
        FlushPendingBackdropDraft();
        _backdropCommitDebouncer?.Dispose();
        _backdropCommitDebouncer = null;
        _backdropPreviewGeneration++;

        if (_backdropStore is { } store)
        {
            if (_backdropPreviewChanged is not null) store.PreviewChanged -= _backdropPreviewChanged;
            if (_backdropStoreChanged is not null) store.Changed -= _backdropStoreChanged;
            store.ClearSettingsPreview();
        }
        _backdropPreviewChanged = null;
        _backdropStoreChanged = null;
        _backdropSave = null;
        if (_backdropPreviewImage is not null)
        {
            _backdropPreviewImage.Source = null;
            _backdropPreviewImage = null;
        }
        if (_closed && _ownsBackdropStore)
        {
            _backdropStore?.Dispose();
            _backdropStore = null;
            _ownsBackdropStore = false;
        }
    }

    private Grid BuildBackdropPreviewOverlay()
    {
        var toolbarPill = new Border
        {
            Width = 148,
            Height = 18,
            CornerRadius = new CornerRadius(Math.Min(9, _palette.PillCorner)),
            Background = Palette.Brush(_palette.BgElevated, 0.78),
            BorderBrush = Palette.Brush(_palette.BorderSubtle),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(10, 0, 10, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Ellipse { Width = 5, Height = 5, Fill = Palette.Brush(_palette.Accent) },
                    new Border { Width = 60, Height = 4, CornerRadius = new CornerRadius(2), Background = Palette.Brush(_palette.TextPrimary, 0.65) },
                    new Border { Width = 22, Height = 4, CornerRadius = new CornerRadius(2), Background = Palette.Brush(_palette.TextMuted, 0.50) },
                },
            },
        };

        var cardsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        for (var i = 0; i < 3; i++)
        {
            var cardContent = new StackPanel { Spacing = 4 };
            cardContent.Children.Add(new Border
            {
                Width = i == 1 ? 72 : 58,
                Height = 5,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Background = Palette.Brush(_palette.TextPrimary, 0.75),
            });
            cardContent.Children.Add(new Border
            {
                Width = i == 0 ? 48 : 66,
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Background = Palette.Brush(_palette.TextMuted, 0.55),
            });
            cardContent.Children.Add(new Border
            {
                Width = 24,
                Height = 3,
                Margin = new Thickness(0, 14, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(1.5),
                Background = Palette.Brush(_palette.Accent, i == 0 ? 0.85 : 0.35),
            });

            cardsRow.Children.Add(new Border
            {
                Width = 108,
                Height = 52,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(Math.Min(6, _palette.CardCorner)),
                Background = Palette.Brush(_palette.BgElevated, 0.68),
                BorderBrush = Palette.Brush(_palette.Border, 0.75),
                BorderThickness = new Thickness(1),
                Child = cardContent,
            });
        }

        var stack = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };
        stack.Children.Add(toolbarPill);
        stack.Children.Add(cardsRow);
        return new Grid { IsHitTestVisible = false, Children = { stack } };
    }

    private TextBlock BuildMonoValueLabel(string text)
    {
        var label = Label(text, 11, _palette.TextMuted, FontWeights.Medium);
        label.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        label.MinWidth = 40;
        label.TextAlignment = TextAlignment.Right;
        label.VerticalAlignment = VerticalAlignment.Center;
        return label;
    }

    private static StackPanel HorizontalControls(params FrameworkElement[] controls)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private static void SetResetButtonEnabled(Border button, bool enabled)
    {
        button.Opacity = enabled ? 1.0 : 0.42;
        button.IsHitTestVisible = enabled;
    }

    private void StyleActionButton(Button button, bool accent)
    {
        var background = accent ? _palette.Accent : _palette.BgHighlight;
        var hover = accent ? Palette.Alpha(_palette.Accent, 0.88) : _palette.BgHover;
        var foreground = Palette.Brush(accent ? _palette.AccentForeground : _palette.TextPrimary);
        var border = Palette.Brush(accent ? Palette.Alpha(_palette.Accent, 0.72) : _palette.Border);
        button.Background = Palette.Brush(background);
        button.Foreground = foreground;
        button.BorderBrush = border;
        button.Resources["ButtonBackground"] = Palette.Brush(background);
        button.Resources["ButtonBackgroundPointerOver"] = Palette.Brush(hover);
        button.Resources["ButtonBackgroundPressed"] = Palette.Brush(hover, 0.82);
        button.Resources["ButtonBackgroundDisabled"] = Palette.Brush(background, 0.42);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            button.Resources["ButtonForeground" + state] = foreground;
            button.Resources["ButtonBorderBrush" + state] = border;
        }
    }

    private static string FormatBackdropImageDetail(PanelBackdropSettings settings, PanelBackdropImageStore store)
    {
        if (!settings.HasImage)
            return L("支持 PNG / JPG / WebP / BMP", "PNG, JPG, WebP, or BMP");
        if (store.SourcePixelSize is { Width: > 0, Height: > 0 } size)
            return $"{settings.ImageFileName} · {size.Width} × {size.Height} px";
        return settings.ImageFileName ?? L("已设置", "Selected");
    }

    private static string FormatBackdropPreviewBadge(PanelBackdropSettings settings, PanelBackdropImageStore store)
    {
        if (!settings.HasImage) return "";
        if (store.SourcePixelSize is { Width: > 0, Height: > 0 } size)
            return $"{size.Width} × {size.Height}";
        return settings.ImageFileName ?? "";
    }

    private static Color OpaqueColor(Color color) => Color.FromArgb(0xFF, color.R, color.G, color.B);

    private static bool IsSystemReduceTransparencyEnabled()
    {
        try
        {
            return !new UISettings().AdvancedEffectsEnabled;
        }
        catch
        {
            return false;
        }
    }
}
