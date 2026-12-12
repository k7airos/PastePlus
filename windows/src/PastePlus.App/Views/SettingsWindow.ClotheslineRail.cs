using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

public sealed partial class SettingsWindow
{
    private const int RailSoftnessCommitDebounceMs = 150;

    private Debouncer? _railSoftnessDebouncer;
    private ClotheslineRailSoftnessMap _railSoftnessDraft = ClotheslineRailSoftnessMap.Empty;
    private ClotheslineRailSoftnessMap _railSoftnessCommitted = ClotheslineRailSoftnessMap.Empty;
    private ThemeStyle _railSoftnessStyle = ThemeStyle.Standard;
    private Action<ClotheslineRailSoftnessMap>? _railSoftnessSave;
    private bool _railSoftnessDirty;
    private bool _updatingRailSoftnessSlider;
    private int _railSoftnessSectionGeneration;

    /// <summary>
    /// 在外观页中构建「晾衣杆软硬度」设置分组（对齐 macOS <c>SettingsPanelView+Appearance.swift</c>）。
    /// 通过参数接收当前映射、当前主题形态与保存回调，不直接依赖未合入的 <c>AppSettings</c> 属性。
    /// </summary>
    private void BuildClotheslineRailSoftnessGroup(
        StackPanel page,
        ClotheslineRailSoftnessMap current,
        ThemeStyle activeStyle,
        Action<ClotheslineRailSoftnessMap> save)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(save);

        DetachClotheslineRailSoftnessSection();
        var sectionGeneration = ++_railSoftnessSectionGeneration;

        _railSoftnessDraft = current ?? ClotheslineRailSoftnessMap.Empty;
        _railSoftnessCommitted = _railSoftnessDraft;
        _railSoftnessStyle = activeStyle;
        _railSoftnessSave = save;
        _railSoftnessDirty = false;
        _railSoftnessDebouncer = new Debouncer(
            DispatcherQueue,
            TimeSpan.FromMilliseconds(RailSoftnessCommitDebounceMs),
            CommitPendingRailSoftness);

        var styleMeta = Palette.StyleMetadata(activeStyle);
        var initialSoftness = _railSoftnessDraft.Get(activeStyle);
        var defaultPercent = (int)Math.Round(ClotheslineRailSoftness.DefaultSoftness(activeStyle) * 100.0);

        var rigidLabel = Label(L("笔直", "Rigid"), 11, _palette.TextMuted, FontWeights.Medium);
        rigidLabel.VerticalAlignment = VerticalAlignment.Center;
        var softLabel = Label(L("柔和", "Soft"), 11, _palette.TextMuted, FontWeights.Medium);
        softLabel.VerticalAlignment = VerticalAlignment.Center;

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 20,
            Width = 136,
            Value = Math.Round(initialSoftness * 100.0),
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(slider, L("晾衣杆软硬度", "Rail Softness"));

        var valueLabel = Label(FormatRailSoftness(initialSoftness), 11, _palette.TextMuted, FontWeights.Medium);
        valueLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        valueLabel.MinWidth = 36;
        valueLabel.VerticalAlignment = VerticalAlignment.Center;
        valueLabel.TextAlignment = TextAlignment.Right;

        Action onReset = null!;
        var resetButton = IconButton(
            _palette,
            Icons.Refresh,
            L($"恢复「{styleMeta.DisplayName}」默认（{defaultPercent}%）", $"Reset to \"{styleMeta.DisplayName}\" default ({defaultPercent}%)"),
            () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed || _railSoftnessSectionGeneration != sectionGeneration) return;
                try { onReset(); }
                catch (Exception error) { Log.Error("恢复晾衣杆软硬度默认值失败", error); }
            }));
        AutomationProperties.SetName(resetButton, L("恢复默认软硬度", "Reset Rail Softness"));

        void SyncControls()
        {
            var softness = _railSoftnessDraft.Get(_railSoftnessStyle);
            var isCustom = _railSoftnessDraft.HasCustom(_railSoftnessStyle);
            var targetPercent = Math.Round(softness * 100.0);

            _updatingRailSoftnessSlider = true;
            try
            {
                if (Math.Abs(slider.Value - targetPercent) > 1e-6)
                {
                    slider.Value = targetPercent;
                }
            }
            finally
            {
                _updatingRailSoftnessSlider = false;
            }

            valueLabel.Text = FormatRailSoftness(softness);
            resetButton.Opacity = isCustom ? 1.0 : 0.42;
            resetButton.IsHitTestVisible = isCustom;
        }

        slider.ValueChanged += (_, args) =>
        {
            if (_updatingRailSoftnessSlider || _closed || !double.IsFinite(args.NewValue)) return;
            var stepped = ClotheslineRailSoftness.Step(args.NewValue / 100.0);
            var next = _railSoftnessDraft.With(_railSoftnessStyle, stepped);
            if (next.Equals(_railSoftnessDraft))
            {
                valueLabel.Text = FormatRailSoftness(next.Get(_railSoftnessStyle));
                return;
            }
            _railSoftnessDraft = next;
            _railSoftnessDirty = true;
            valueLabel.Text = FormatRailSoftness(next.Get(_railSoftnessStyle));
            var isCustom = next.HasCustom(_railSoftnessStyle);
            resetButton.Opacity = isCustom ? 1.0 : 0.42;
            resetButton.IsHitTestVisible = isCustom;
            _railSoftnessDebouncer?.Restart();
        };
        slider.PointerCaptureLost += (_, _) => FlushPendingRailSoftness();
        slider.KeyUp += (_, _) => FlushPendingRailSoftness();

        onReset = () =>
        {
            if (_closed) return;
            _railSoftnessDebouncer?.Stop();
            var reset = _railSoftnessDraft.Without(_railSoftnessStyle);
            _railSoftnessDraft = reset;
            _railSoftnessDirty = false;
            SyncControls();
            if (!reset.Equals(_railSoftnessCommitted))
            {
                _railSoftnessCommitted = reset;
                _railSoftnessSave?.Invoke(reset);
            }
        };

        var control = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        control.Children.Add(rigidLabel);
        control.Children.Add(slider);
        control.Children.Add(softLabel);
        control.Children.Add(valueLabel);
        control.Children.Add(resetButton);

        SyncControls();
        _detachPage += DetachClotheslineRailSoftnessSection;

        var railGroup = Group(
            L("晾衣杆", "Clothesline Rail"),
            null,
            Row(
                L("晾衣杆软硬度", "Rail Softness"),
                L(
                    "数值越高横杆越自然垂弯、卡片顺弧微倾，不改变横杆原有材质。",
                    "Adds natural catenary sag and card tilt without changing the rail material."),
                control));
        RegisterSearchTarget("clothesline_softness", railGroup);
        page.Children.Add(railGroup);
    }

    private void CommitPendingRailSoftness()
    {
        if (!_railSoftnessDirty) return;
        _railSoftnessDirty = false;
        var next = _railSoftnessDraft;
        if (next.Equals(_railSoftnessCommitted)) return;
        _railSoftnessCommitted = next;
        try
        {
            _railSoftnessSave?.Invoke(next);
        }
        catch (Exception error)
        {
            Log.Error("保存晾衣杆软硬度失败", error);
        }
    }

    private void FlushPendingRailSoftness()
    {
        _railSoftnessDebouncer?.Stop();
        CommitPendingRailSoftness();
    }

    private void DetachClotheslineRailSoftnessSection()
    {
        _railSoftnessSectionGeneration++;
        FlushPendingRailSoftness();
        _railSoftnessDebouncer?.Dispose();
        _railSoftnessDebouncer = null;
        _railSoftnessSave = null;
        _railSoftnessDirty = false;
    }

    private static string FormatRailSoftness(double softness) =>
        $"{(int)Math.Round(ClotheslineRailSoftness.Clamped(softness) * 100.0)}%";
}
