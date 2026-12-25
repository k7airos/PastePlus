using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Recording;
using PastePlus.Native.Capture;
using PastePlus.Native.Recording;
using PastePlus.Native.Windowing;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;
using Path = System.IO.Path;

namespace PastePlus.App.Views;

/// <summary>
/// 录屏浮条（mac RecordSessionHUDView）：截图遮罩关掉后，屏幕顶部居中显示进度、时间、停止和取消；
/// 录制区域外侧有一圈强调色细框（RegionFrame），倒计时时选区中间显示数字。三者都不会被录进视频。
/// 抓帧、编码、声音都在录屏引擎（<see cref="ScreenRecorder"/>）的专用线程上，这里只管界面：
/// MP4 边录边编码，停止后几乎立刻保存；导出失败保留录好的内容，可以重试。
/// </summary>
internal sealed class RecordingWindow : Window
{
    private static readonly Color HudFill = Color.FromArgb(245, 31, 33, 41); // mac 固定深色 rgb(0.12, 0.13, 0.16) @0.96
    private static readonly Color Recording = Color.FromArgb(255, 255, 69, 58);
    private static readonly Color Preparing = Color.FromArgb(255, 255, 159, 10);

    private readonly CaptureRegion _region;
    private readonly Palette _palette;
    private readonly SettingsService _settings;
    private readonly Action<string> _notice;
    private readonly RecordingPreferences _preferences;
    private readonly UiTimer _timer;
    private readonly PastePlus.App.Services.LiveObjects.Token _live = PastePlus.App.Services.LiveObjects.Track("录屏");
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TextBlock _label;
    private readonly Ellipse _dot;
    private readonly Microsoft.UI.Xaml.Shapes.Path _ring;
    private readonly Grid _ringHost;
    private readonly SurfaceButton _stop;
    private readonly SurfaceButton _cancel;
    private readonly TextBlock _stopText;
    private readonly TextBlock _shortcutText;
    private readonly Border _capsule;
    private readonly Grid _root;
    private readonly RectInt32 _workArea;
    private SizeInt32 _size;
    private Border? _confirm;
    private TextBlock? _confirmDetail;
    private SurfaceButton[] _confirmButtons = [];
    private nint _focusBeforeConfirm;
    private RegionFrame? _frame;
    private CountdownWindow? _countdown;
    private ScreenRecorder? _recorder;
    private ScreenRecording? _recording;
    private string _temporary = "";
    private double? _maximumDuration;
    private bool _starting;
    private bool _stopping;
    private bool _exportFailed;
    private bool _closed;
    private bool _allowClose;
    private int _isRecordingActive;

    /// <summary>当前全局生效、按下即停止并保存的快捷键；没有就不在浮条上标注。</summary>
    public string? StopShortcut { get; set; }

    /// <summary>正在准备、录制、导出，或录好了还没保存：退出和更新前要先处理。</summary>
    public bool HasUnsavedWork => _starting || _recorder is not null || _stopping || _recording is not null;

    /// <summary>当前是否处于实际录屏采集阶段（供操作音效服务自动静音其他杂音）。</summary>
    public bool IsRecordingActive => Volatile.Read(ref _isRecordingActive) != 0;

    /// <summary>倒计时结束、即将开始录制瞬间触发；返回 true 表示已播放开始提示音，稍作 120ms 过渡再启动采集。</summary>
    public event Func<bool>? RecordingStarting;

    /// <summary>录制正常停止（非取消/异常中断）后触发。</summary>
    public event Action? RecordingStopped;

    /// <summary>录制活跃态发生真实切换（false↔true）时触发，严格成对调用，供跨线程原子计数。</summary>
    public event Action<bool>? RecordingActiveChanged;

    private void SetRecordingActive(bool active)
    {
        var next = active ? 1 : 0;
        if (Interlocked.Exchange(ref _isRecordingActive, next) != next)
        {
            RecordingActiveChanged?.Invoke(active);
        }
    }

    public RecordingWindow(CaptureRegion region, Palette palette, SettingsService settings, Action<string> notice)
    {
        _region = region;
        _palette = palette;
        _settings = settings;
        _notice = notice;
        _preferences = settings.Current.Recording;
        Title = L("PastePlus 录屏", "PastePlus Recording");

        _dot = new Ellipse { Width = 16, Height = 16, Fill = Palette.Brush(Preparing), VerticalAlignment = VerticalAlignment.Center };
        _ring = new Microsoft.UI.Xaml.Shapes.Path { Stroke = Palette.Brush(Recording), StrokeThickness = 2.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        _ringHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _ringHost.Children.Add(new Ellipse { Stroke = Palette.Brush(Color.FromArgb(56, 255, 255, 255)), StrokeThickness = 2.5 });
        _ringHost.Children.Add(_ring);
        _ringHost.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = Palette.Brush(Recording) });
        _label = Label(L("准备中…", "Preparing…"), 12, Color.FromArgb(255, 255, 255, 255), Microsoft.UI.Text.FontWeights.SemiBold);
        _label.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _label.VerticalAlignment = VerticalAlignment.Center;
        _label.TextTrimming = TextTrimming.CharacterEllipsis;
        _shortcutText = Label("", 11, Color.FromArgb(166, 255, 255, 255));
        _shortcutText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _shortcutText.VerticalAlignment = VerticalAlignment.Center;
        _shortcutText.Margin = new Thickness(10, 0, 0, 0);
        _shortcutText.Visibility = Visibility.Collapsed;
        _stopText = Label(L("停止", "Stop"), 11, palette.AccentForeground, Microsoft.UI.Text.FontWeights.SemiBold);
        _stop = InteractiveSurfaceButton(palette, _stopText, async () =>
        {
            try { await StopOrRetryAsync(); }
            catch (Exception error) { Log.Error("停止录屏失败", error); }
        }, tone: SurfaceButtonTone.Primary, height: 26, cornerRadius: 13, padding: new Thickness(10, 0, 10, 0), automationName: L("停止并保存", "Stop & Save"));
        _stop.VerticalAlignment = VerticalAlignment.Center;
        _stop.Margin = new Thickness(10, 0, 0, 0);
        _stop.Visibility = Visibility.Collapsed;
        _cancel = HudCloseButton(palette, L("取消录屏", "Cancel Recording"), RequestCancel);
        _cancel.VerticalAlignment = VerticalAlignment.Center;
        _cancel.Margin = new Thickness(10, 0, 0, 0);

        var indicator = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { _dot, _ringHost } };
        _label.Margin = new Thickness(10, 0, 0, 0);
        var row = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (element, width) in new (FrameworkElement, GridLength)[]
        {
            (indicator, GridLength.Auto), (_label, new GridLength(1, GridUnitType.Star)),
            (_shortcutText, GridLength.Auto), (_stop, GridLength.Auto), (_cancel, GridLength.Auto),
        })
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            Grid.SetColumn(element, row.ColumnDefinitions.Count - 1);
            row.Children.Add(element);
        }
        // mac 的浮条是胶囊：窗口透明，胶囊自己画（深色底、白 @0.14 描边）。
        _capsule = new Border
        {
            CornerRadius = new CornerRadius(23), Padding = new Thickness(14, 0, 10, 0), Background = Palette.Brush(HudFill),
            BorderBrush = Palette.Brush(Color.FromArgb(36, 255, 255, 255)), BorderThickness = new Thickness(1), Child = row,
        };
        _capsule.Loaded += (_, _) => FitToContent();
        _root = new Grid { Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)), RequestedTheme = ElementTheme.Dark, Children = { _capsule } };
        _root.KeyDown += async (_, args) =>
        {
            if (_confirm is not null)
            {
                HandleConfirmKey(args);
                return;
            }
            if (args.Key == VirtualKey.Escape) { args.Handled = true; RequestCancel(); return; }
            if (args.Key != VirtualKey.Space) return;
            args.Handled = true;
            try { await StopOrRetryAsync(); }
            catch (Exception error) { Log.Error("停止录屏失败", error); }
        };
        Content = _root;

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        AppWindow.SetPresenter(presenter);
        WindowChrome.HideFromSwitchers(this);
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        FloatingWindow.Prepare(this);
        CaptureExclusion.Exclude(hwnd);
        WindowHelper.PreventActivation(hwnd); // 点浮条也不抢走正在录的应用的焦点
        _workArea = DisplayArea.GetFromPoint(new PointInt32(region.X + region.Width / 2, region.Y + region.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Move(new PointInt32(_workArea.X, _workArea.Y)); // 先挪到目标屏幕再读缩放
        var scale = WindowHelper.ScaleFor(hwnd);
        var size = new SizeInt32((int)(360 * scale), (int)(46 * scale));
        AppWindow.MoveAndResize(new RectInt32(_workArea.X + (_workArea.Width - size.Width) / 2, _workArea.Y + (int)(24 * scale), size.Width, size.Height));

        // 浮条上的时间和进度环 10 次 / 秒刷新就够了；抓帧不在界面线程上，不受它影响。
        _timer = new UiTimer(DispatcherQueue, TimeSpan.FromMilliseconds(100), () => UpdateProgress(), repeating: true);
        Windows.Foundation.TypedEventHandler<Microsoft.UI.Windowing.AppWindow, Microsoft.UI.Windowing.AppWindowClosingEventArgs> closing = (_, args) =>
        {
            if (_allowClose || !HasUnsavedWork) return;
            args.Cancel = true;
            // 不能在 AppWindow.Closing 回调里同步调用 Close()（会触发 WinUI 重入异常），延后到下一轮消息循环处理。
            DispatcherQueue.TryEnqueue(RequestCancel);
        };
        AppWindow.Closing += closing;
        this.WhenClosed(() =>
        {
            _closed = true;
            SetRecordingActive(false);
            _cancellation.Cancel();
            // 原生对象握着的回调都退订，关掉的浮条才能被回收（见 UiTimer、WindowEvents）。
            _timer.Dispose();
            AppWindow.Closing -= closing;
            _recorder?.Cancel();
            _recorder = null;
            _recording = null;
            _frame?.Dispose();
            _frame = null;
            _countdown?.Close();
            _countdown = null;
            DeleteTemporaryDirectory();
            _cancellation.Dispose();
        });
    }

    /// <summary>深色浮条上的 24×24 ✕（录屏、长截图共用）：固定白色，不跟主题取色。</summary>
    internal static SurfaceButton HudCloseButton(Palette palette, string name, Action action) =>
        InteractiveSurfaceButton(palette, Glyph("\uE711", 10, Color.FromArgb(217, 255, 255, 255)), action,
            width: 24, height: 24, cornerRadius: 12, automationName: name, tooltip: name,
            customPainter: (_, hover, pressed, _) => (Color.FromArgb((byte)(pressed ? 56 : hover ? 31 : 0), 255, 255, 255), Color.FromArgb(0, 0, 0, 0), 0),
            stateHook: (_, _, _, _) => { });

    /// <summary>显示浮条和选区框，倒计时后开始录制。</summary>
    public async Task StartAsync()
    {
        if (_closed) return;
        _starting = true;
        try
        {
            var token = _cancellation.Token;
            AppWindow.Show(activateWindow: false); // 不抢焦点：用户要录的是别的应用
            FloatingWindow.ClipToClient(this);
            var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
            try
            {
                var accent = _palette.Accent;
                _frame = new RegionFrame(_region.X, _region.Y, _region.Width, _region.Height, (uint)(accent.R << 16 | accent.G << 8 | accent.B), WindowHelper.ScaleFor(hwnd));
            }
            catch (Exception error) { Log.Error("显示录制区域边框失败", error); }
            _maximumDuration = RecordingQuality.EffectiveMaxDuration(_preferences.Duration, _preferences.Gif);
            _temporary = Path.Combine(Path.GetTempPath(), "PastePlus-recording-" + Guid.NewGuid().ToString("N"));
            if (_preferences.Countdown)
            {
                _countdown = new CountdownWindow(_region);
                for (var count = 3; count > 0; count--)
                {
                    if (_closed || token.IsCancellationRequested) return;
                    _label.Text = L($"准备中 · {count}", $"Preparing · {count}");
                    _countdown.Show(count);
                    await Task.Delay(1000, token);
                }
                _countdown.Close();
                _countdown = null;
            }
            if (_closed || token.IsCancellationRequested) return;
            if (RecordingStarting?.Invoke() == true)
            {
                await Task.Delay(120, token);
                if (_closed || token.IsCancellationRequested) return;
            }
            SetRecordingActive(true);
            var accentColor = _palette.Accent;
            var options = new ScreenRecorderOptions
            {
                Region = _region,
                DisplayScale = WindowHelper.ScaleFor(hwnd),
                Fps = _preferences.Fps,
                Gif = _preferences.Gif,
                HighQuality = _preferences.HighQuality,
                Cursor = _preferences.Cursor,
                Clicks = _preferences.Clicks,
                Keys = _preferences.Keys,
                SystemAudio = !_preferences.Gif && _preferences.SystemAudio,
                Microphone = !_preferences.Gif && _preferences.Microphone,
                AutoZoom = !_preferences.Gif && _preferences.AutoZoom,
                Intensity = (RecordingZoomIntensity)Math.Clamp(_preferences.Intensity, 0, 2),
                Sensitivity = (RecordingZoomSensitivity)Math.Clamp(_preferences.Sensitivity, 0, 2),
                MaxDuration = _maximumDuration,
                OutputDirectory = ExportPaths.ResolveRecordingDirectory(_preferences),
                TemporaryDirectory = _temporary,
                Accent = (uint)(accentColor.R << 16 | accentColor.G << 8 | accentColor.B),
            };
            var recorder = await ScreenRecorder.StartAsync(options);
            if (_closed || token.IsCancellationRequested) { SetRecordingActive(false); recorder.Cancel(); return; }
            _recorder = recorder;
            if (_maximumDuration is not null)
            {
                _dot.Visibility = Visibility.Collapsed;
                _ringHost.Visibility = Visibility.Visible;
            }
            else
            {
                _ringHost.Visibility = Visibility.Collapsed;
                _dot.Width = 10;
                _dot.Height = 10;
                _dot.Fill = Palette.Brush(Recording);
                _dot.Visibility = Visibility.Visible;
            }
            _stop.Visibility = Visibility.Visible;
            if (StopShortcut is { } shortcut)
            {
                _shortcutText.Text = L($"{shortcut} 停止", $"{shortcut} stops");
                _shortcutText.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(_stop, L($"停止并保存（{shortcut}）", $"Stop & Save ({shortcut})"));
            }
            else ToolTipService.SetToolTip(_stop, L("停止并保存", "Stop & Save"));
            _timer.Start();
            UpdateProgress();
            foreach (var warning in recorder.Warnings) _notice(warning);
            // 录到最长时长自动停下：回到界面线程保存。
            _ = recorder.Completion.ContinueWith(_ => DispatcherQueue.TryEnqueue(async () =>
            {
                try { await StopAsync(); }
                catch (Exception error) { Log.Error("自动停止录屏失败", error); }
            }), TaskScheduler.Default);
        }
        catch (OperationCanceledException)
        {
            SetRecordingActive(false);
        }
        catch (Exception error)
        {
            SetRecordingActive(false);
            Log.Error("启动录屏失败", error);
            if (!_closed)
            {
                _notice(L("无法开始录屏：", "Could not start recording: ") + error.Message);
                Discard();
            }
        }
        finally { _starting = false; }
    }

    private async Task StopOrRetryAsync()
    {
        if (_exportFailed) { _exportFailed = false; await ExportAsync(); }
        else await StopAsync();
    }

    private async Task StopAsync()
    {
        if (_closed || _stopping || _recorder is not { } recorder) return;
        _stopping = true;
        DismissConfirm(); // 录到时长上限时，确认框可能还开着
        try
        {
            _timer.Stop();
            _stop.Visibility = Visibility.Collapsed;
            _shortcutText.Visibility = Visibility.Collapsed;
            _cancel.IsEnabled = false; // 收尾和导出期间不能取消
            _label.Text = L("正在收尾…", "Finishing…");
            FitToContent();
            _frame?.Dispose();
            _frame = null;
            _recording = await recorder.StopAsync();
            _recorder = null;
            recorder.Dispose();
            SetRecordingActive(false);
            if (!_closed) RecordingStopped?.Invoke();
        }
        catch (RecordingInterruptedException error)
        {
            SetRecordingActive(false);
            Log.Error("录屏中断，保留临时文件", error);
            _recorder = null;
            recorder.Dispose();
            _stopping = false;
            if (!_closed)
            {
                _temporary = ""; // 关浮条时不删：里面是用户录下的内容
                _notice(L($"录屏中断，视频没能收尾。临时文件保留在 {error.KeptDirectory}",
                    $"Recording interrupted and the video couldn't be finalized. Temporary files are kept in {error.KeptDirectory}"));
                Discard();
            }
            return;
        }
        catch (Exception error)
        {
            SetRecordingActive(false);
            Log.Error("录屏失败", error);
            _recorder = null;
            _stopping = false;
            if (!_closed)
            {
                _notice(L("录屏中断：", "Recording interrupted: ") + error.Message);
                Discard();
            }
            return;
        }
        _stopping = false;
        if (_closed) { _recording = null; return; }
        if (_recording.FrameCount == 0)
        {
            _notice(_recording.StoppedDueToLowDiskSpace
                ? L("可用磁盘空间不足 500 MB，已自动停止录屏。", "Available disk space fell below 500 MB; recording stopped automatically.")
                : L("没有录到画面", "No frames captured"));
            Discard();
            return;
        }
        if (_recording.StoppedDueToLowDiskSpace && _preferences.AskOutputPath)
        {
            _notice(L("可用磁盘空间不足 500 MB，已自动停止录屏，请保存文件。", "Available disk space fell below 500 MB. Recording stopped automatically — please save your file."));
        }
        await ExportAsync();
    }

    private async Task ExportAsync()
    {
        if (_closed || _stopping || _recording is not { } recording) return;
        _stopping = true;
        try
        {
            var token = _cancellation.Token;
            _stop.Visibility = Visibility.Collapsed;
            _cancel.IsEnabled = false;
            _ringHost.Visibility = Visibility.Collapsed;
            _dot.Width = 16;
            _dot.Height = 16;
            _dot.Visibility = Visibility.Visible;
            _dot.Fill = Palette.Brush(_palette.Accent);
            _label.Text = L("正在保存…", "Saving…");
            FitToContent();
            var extension = recording.Options.Gif ? "gif" : "mp4";
            string destination;
            var directory = ExportPaths.ResolveRecordingDirectory(_preferences);
            if (_preferences.AskOutputPath)
            {
                WindowHelper.BringToForeground(Win32Interop.GetWindowFromWindowId(AppWindow.Id)); // 浮条平时不激活，保存框要在最前
                if (SaveFileDialog.Choose(Win32Interop.GetWindowFromWindowId(AppWindow.Id), extension, L("保存录屏", "Save Recording"), directory) is not { } chosen)
                {
                    ShowRetry(L("未保存 · 点“保存”重新选择位置", "Not saved · Click Save to choose a location"));
                    return;
                }
                destination = chosen;
            }
            else
            {
                destination = Path.Combine(Path.GetFullPath(directory), $"PastePlus-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}");
                if (File.Exists(destination)) destination = Path.Combine(Path.GetFullPath(directory), $"PastePlus-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}");
            }
            var progress = new Progress<double>(value => { if (!_closed && !_exportFailed) { _label.Text = L($"正在保存 {value:P0}", $"Saving {value:P0}"); FitToContent(); } });
            await RecordingExporter.ExportAsync(recording, destination, progress, token);
            _recording = null;
            DeleteTemporaryDirectory();
            if (_closed) return;
            _notice((recording.Interruption is not null
                ? L("录屏中途出错，已保存录下的部分：", "Recording hit an error; saved what was captured: ")
                : recording.StoppedDueToLowDiskSpace
                ? L("磁盘空间不足 500 MB，已自动停止录屏并保存：", "Disk space fell below 500 MB; recording stopped and saved: ")
                : L("录屏已保存：", "Recording saved: ")) + destination);
            _allowClose = true;
            Close();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Error("导出录屏失败", error);
            ShowRetry(L("保存失败，可重试", "Save failed. Try again"));
        }
        finally { _stopping = false; }
    }

    private void ShowRetry(string message)
    {
        if (_closed) return;
        _exportFailed = true;
        _label.Text = message;
        _stopText.Text = _preferences.AskOutputPath ? L("保存", "Save") : L("重试", "Retry");
        _stop.Visibility = Visibility.Visible;
        _ringHost.Visibility = Visibility.Collapsed;
        _dot.Width = 16;
        _dot.Height = 16;
        _dot.Visibility = Visibility.Visible;
        _dot.Fill = Palette.Brush(Preparing);
        _cancel.IsEnabled = true;
        ToolTipService.SetToolTip(_stop, null);
        FitToContent();
    }

    /// <summary>录屏快捷键再按一次 = 停止并保存；没在录时返回 false。</summary>
    public bool TryStopFromHotKey()
    {
        if (_closed || _stopping || _recorder is null) return false;
        DispatcherQueue.TryEnqueue(async () =>
        {
            try { await StopAsync(); }
            catch (Exception error) { Log.Error("停止录屏失败", error); }
        });
        return true;
    }

    /// <summary>✕、Esc 和关闭窗口：录了 1 秒以上或还没保存时先问，导出中不响应。</summary>
    private void RequestCancel()
    {
        if (_closed || _allowClose || _confirm is not null) return;
        var phase = _stopping ? RecordingExitPhase.Exporting
            : _recorder is not null ? RecordingExitPhase.Recording
            : _recording is not null ? RecordingExitPhase.AwaitingSave
            : RecordingExitPhase.Countdown;
        switch (RecordingExitPolicy.CancelAction(phase, _recorder?.Elapsed ?? 0))
        {
            case RecordingExitAction.Discard: Discard(); break;
            case RecordingExitAction.Confirm: ShowConfirm(phase == RecordingExitPhase.AwaitingSave); break;
        }
    }

    private void ShowConfirm(bool unsaved)
    {
        var title = Label(unsaved ? L("丢弃还没保存的录像？", "Discard the unsaved recording?") : L("结束这次录屏？", "End this recording?"),
            14, _palette.TextPrimary, Microsoft.UI.Text.FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        _confirmDetail = Label(unsaved ? L("丢弃后无法恢复。", "This can't be undone.") : ConfirmDetail(), 12, _palette.TextSecondary);
        _confirmDetail.TextWrapping = TextWrapping.Wrap;

        var stay = Choice(unsaved ? L("返回", "Back") : L("继续录制", "Continue"), SurfaceButtonTone.Neutral, _palette.TextPrimary,
            DismissConfirm);
        var save = Choice(unsaved ? (_preferences.AskOutputPath ? L("保存…", "Save…") : L("重试", "Retry")) : L("停止并保存", "Stop & Save"),
            SurfaceButtonTone.Primary, _palette.AccentForeground, async () =>
            {
                DismissConfirm();
                try { await StopOrRetryAsync(); }
                catch (Exception error) { Log.Error("停止录屏失败", error); }
            });
        var discard = Choice(L("丢弃录像", "Discard"), SurfaceButtonTone.Danger, _palette.DangerForeground, Discard);
        _confirmButtons = [stay, save, discard];

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var button in _confirmButtons) buttons.Children.Add(button);
        var layout = new StackPanel { Spacing = 4, Children = { title, _confirmDetail, buttons } };
        _confirm = new Border
        {
            Width = 360, Padding = new Thickness(16), CornerRadius = new CornerRadius(_palette.PopoverCorner),
            Background = Palette.Brush(_palette.BgElevated), BorderBrush = Palette.Brush(_palette.Border), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Child = layout,
        };
        ApplySystemControlTheme(_confirm, _palette);
        // 默认焦点在「继续录制」。
        _confirm.Loaded += (_, _) => { FitToContent(); stay.Focus(FocusState.Keyboard); };
        _capsule.Visibility = Visibility.Collapsed;
        _root.Children.Add(_confirm);

        // 只在确认框打开时拿键盘焦点，关掉就还给原来的应用。
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        _focusBeforeConfirm = WindowHelper.ForegroundWindow();
        Activate();
        WindowHelper.BringToForeground(hwnd);
        FitToContent();
    }

    private SurfaceButton Choice(string text, SurfaceButtonTone tone, Color foreground, Action action)
    {
        var label = Label(text, 12, foreground, Microsoft.UI.Text.FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        return InteractiveSurfaceButton(_palette, label, action, tone: tone, height: 28, minWidth: 68,
            cornerRadius: _palette.ControlCorner, padding: new Thickness(12, 0, 12, 0), automationName: text);
    }

    private string ConfirmDetail()
    {
        var clock = RecordingQuality.Clock(_recorder?.Elapsed ?? 0);
        return L($"已录制 {clock}，录制仍在继续。", $"Recorded {clock}. Still recording.");
    }

    private void HandleConfirmKey(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape) { args.Handled = true; DismissConfirm(); return; }
        if (args.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        args.Handled = true;
        var current = Array.FindIndex(_confirmButtons, button => button.FocusState != FocusState.Unfocused);
        var next = Math.Clamp(current + (args.Key == VirtualKey.Right ? 1 : -1), 0, _confirmButtons.Length - 1);
        _confirmButtons[next].Focus(FocusState.Keyboard);
    }

    private void DismissConfirm()
    {
        if (_confirm is null) return;
        _root.Children.Remove(_confirm);
        _confirm = null;
        _confirmDetail = null;
        _confirmButtons = [];
        _capsule.Visibility = Visibility.Visible;
        FitToContent();
        if (_focusBeforeConfirm != 0 && _focusBeforeConfirm != Win32Interop.GetWindowFromWindowId(AppWindow.Id))
        {
            WindowHelper.BringToForeground(_focusBeforeConfirm);
        }
        _focusBeforeConfirm = 0;
    }

    /// <summary>浮条随内容伸缩：最窄 360，最宽是工作区宽减 48。</summary>
    private void FitToContent()
    {
        if (_closed) return;
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = WindowHelper.ScaleFor(hwnd);
        FrameworkElement content = _confirm is null ? _capsule : _confirm;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = content.DesiredSize;
        content.InvalidateMeasure();
        var width = Math.Clamp(Math.Ceiling(desired.Width), 360, Math.Max(360, _workArea.Width / scale - 48));
        var height = _confirm is null ? 46 : Math.Max(46, Math.Ceiling(desired.Height));
        var size = new SizeInt32((int)(width * scale), (int)(height * scale));
        if (size.Width == _size.Width && size.Height == _size.Height) return;
        _size = size;
        var outer = WindowHelper.OuterRectForClient(hwnd, _workArea.X + (_workArea.Width - size.Width) / 2, _workArea.Y + (int)(24 * scale), size.Width, size.Height);
        AppWindow.MoveAndResize(new RectInt32(outer.X, outer.Y, outer.Width, outer.Height));
        FloatingWindow.ClipToClient(this);
    }

    /// <summary>取消（mac cancelRecording(discard: true)）：停掉一切、删除临时文件、关闭浮条和选区框。</summary>
    private void Discard()
    {
        if (_closed || _allowClose) return;
        SetRecordingActive(false);
        _cancellation.Cancel();
        _timer.Stop();
        _recorder?.Cancel();
        _recorder = null;
        _recording = null;
        DeleteTemporaryDirectory();
        _allowClose = true;
        Close();
    }

    private void DeleteTemporaryDirectory()
    {
        if (_temporary.Length == 0) return;
        try
        {
            if (Directory.Exists(_temporary)) Directory.Delete(_temporary, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Error("清理录屏临时文件失败", error);
        }
    }

    /// <summary>进度环和“已录 / 上限”时间（不限时长时仅显示已录时间）。</summary>
    private void UpdateProgress()
    {
        if (_recorder is not { } recorder || _stopping) return;
        var elapsed = recorder.Elapsed;
        if (_maximumDuration is { } maxDuration and > 0)
        {
            _label.Text = $"{RecordingQuality.Clock(elapsed)} / {RecordingQuality.Clock(maxDuration)}";
            var fraction = Math.Clamp(elapsed / maxDuration, 0, 0.9999);
            var angle = fraction * 2 * Math.PI;
            const double radius = 6.75, center = 8;
            var figure = new PathFigure { StartPoint = new Point(center, center - radius), IsClosed = false };
            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle)),
                Size = new Size(radius, radius), SweepDirection = SweepDirection.Clockwise, IsLargeArc = fraction > 0.5,
            });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            _ring.Data = geometry;
        }
        else
        {
            _label.Text = RecordingQuality.Clock(elapsed);
        }
        if (_confirm is null) FitToContent();
        else if (_confirmDetail is not null) _confirmDetail.Text = ConfirmDetail();
    }
}

/// <summary>倒计时数字（mac RecordCountdownView）：选区中央一块深色圆角方块，鼠标点击穿透，不会被录进去。</summary>
internal sealed class CountdownWindow : Window
{
    private readonly TextBlock _digit;

    public CountdownWindow(CaptureRegion region)
    {
        _digit = new TextBlock
        {
            FontSize = 64, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Palette.Brush(Color.FromArgb(255, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        // mac 是直接画在桌面上的白色大字；Windows 上给数字垫一块半透明圆角底，任何背景上都看得清。
        Content = new Grid
        {
            Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)),
            Children = { new Border { CornerRadius = new CornerRadius(28), Background = Palette.Brush(Color.FromArgb(150, 0, 0, 0)), Child = _digit } },
        };
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        AppWindow.SetPresenter(presenter);
        WindowChrome.HideFromSwitchers(this);
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        FloatingWindow.Prepare(this);
        CaptureExclusion.Exclude(hwnd);
        TransparentWindow.SetMouseTransparent(hwnd, true);
        AppWindow.Move(new PointInt32(region.X + region.Width / 2, region.Y + region.Height / 2));
        var side = (int)(120 * WindowHelper.ScaleFor(hwnd));
        AppWindow.MoveAndResize(new RectInt32(region.X + (region.Width - side) / 2, region.Y + (region.Height - side) / 2, side, side));
    }

    public void Show(int value)
    {
        _digit.Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!AppWindow.IsVisible)
        {
            AppWindow.Show(activateWindow: false);
            FloatingWindow.ClipToClient(this);
        }
    }
}
