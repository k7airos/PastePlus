using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Presentation;
using PastePlus.Native.Capture;
using PastePlus.Native.Input;
using PastePlus.Native.Recording;
using PastePlus.Native.Windowing;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using static PastePlus.App.Views.PanelControls;

namespace PastePlus.App.Views;

/// <summary>
/// 长截图（mac ScrollingCaptureHUDView + ScrollingCapturePreviewView）：截图遮罩关掉后，用户滚动选区里的内容，
/// 屏幕顶部的浮条显示已捕获的段数和“完成”，选区旁边的小窗显示拼接预览，选区外侧有强调色细框。
/// 完成后长图进入标注（与 mac 一样），在那里复制、保存或钉图。浮条、预览和细框都不会被截进去。
/// 抓帧在后台线程上约 30 帧 / 秒（DXGI 桌面复制，画面没变时不拷贝），拼接规则与 mac 相同（<see cref="ScrollingCaptureSession"/>）：
/// 滚太快对不上时不硬接，提示往回滚一点，重新对上后继续；固定的顶栏、底栏只保留一份。
/// </summary>
internal sealed class ScrollingCaptureWindow : Window
{
    private readonly PastePlus.App.Services.LiveObjects.Token _live = PastePlus.App.Services.LiveObjects.Track("长截图");
    private static readonly Color HudFill = Color.FromArgb(245, 31, 33, 41);
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);

    private readonly CaptureRegion _region;
    private readonly Palette _palette;
    private readonly Func<ScreenFrame, Task> _edit;
    private readonly TextBlock _label;
    private readonly TextBlock _hint;
    private readonly Border _autoScroll;
    private readonly FontIcon _autoScrollGlyph;
    private readonly TextBlock _autoScrollLabel;
    private readonly SurfaceButton _finish;
    private readonly Border _capsule;
    private readonly RectInt32 _workArea;
    private SizeInt32 _size;
    private readonly nint _hwnd;
    private readonly double _scale;
    private readonly ScrollingAutoScrollStateMachine _autoScrollMachine = new();
    private readonly ScrollInjector _scrollInjector = new();
    private UiTimer? _initialPulseTimer;
    private UiTimer? _autoScrollTimer;
    private const double SampleInterval = 1.0 / ScrollingCapturePolicy.TargetFps;
    private static string DefaultHint => L("请向下滚动，或点「自动滚动」自动采集；太快时会提示回滚", "Scroll down or click Auto Scroll; scroll back slightly if prompted");
    private const string PlayGlyph = "\uE768";
    private ScrollPreviewWindow? _preview;
    private RegionFrame? _frame;
    private ScrollingCaptureSession? _session;
    private Thread? _capture;
    private volatile bool _stopCapture;
    private int _previewStrips;
    private long _lastPreview;
    private bool _busy;
    private bool _closed;

    public ScrollingCaptureWindow(CaptureRegion region, Palette palette, Func<byte[], Task> copy, Func<ScreenFrame, Task> edit)
    {
        _region = region; _palette = palette; _edit = edit;
        _ = copy; // 复制、保存在长图标注里完成
        Title = L("PastePlus 长截图", "PastePlus Long Screenshot");
        _label = Label(L("长截图 · 滚动内容", "Long Screenshot · Scroll content"), 12, White, Microsoft.UI.Text.FontWeights.SemiBold);
        _label.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _label.VerticalAlignment = VerticalAlignment.Center;
        _hint = Label(DefaultHint, 10, Color.FromArgb(166, 255, 255, 255));
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        _autoScrollGlyph = Glyph(PlayGlyph, 10, White);
        _autoScrollLabel = Label(L("自动滚动", "Auto Scroll"), 11, White, Microsoft.UI.Text.FontWeights.SemiBold);
        var autoScrollRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        autoScrollRow.Children.Add(_autoScrollGlyph);
        autoScrollRow.Children.Add(_autoScrollLabel);
        _autoScroll = new Border
        {
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(12),
            Background = Palette.Brush(Color.FromArgb(32, 255, 255, 255)),
            BorderBrush = Palette.Brush(Color.FromArgb(46, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = autoScrollRow,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(_autoScroll, L("开启自动向下滚动（任意操作可随时暂停）", "Start auto-scrolling down (any user input pauses immediately)"));
        _autoScroll.Tapped += (_, args) =>
        {
            args.Handled = true;
            ToggleAutoScroll();
        };
        _finish = InteractiveSurfaceButton(palette, Label(L("完成", "Finish"), 11, palette.AccentForeground, Microsoft.UI.Text.FontWeights.SemiBold), async () =>
        {
            try { await FinishAsync(); }
            catch (Exception error) { Log.Error("完成长截图失败", error); }
        }, tone: SurfaceButtonTone.Primary, height: 28, cornerRadius: 14, padding: new Thickness(10, 0, 10, 0), automationName: L("完成拼接", "Finish stitching"));
        _finish.VerticalAlignment = VerticalAlignment.Center;
        // 浮条不抢焦点，回车和 Esc 在滚动中的应用里到不了这里，所以按钮上不标快捷键。
        var cancel = RecordingWindow.HudCloseButton(palette, L("取消长截图", "Cancel long screenshot"), Close);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(Glyph("", 12, palette.Accent));
        row.Children.Add(_label);
        row.Children.Add(_autoScroll);
        row.Children.Add(_finish);
        row.Children.Add(cancel);
        var stack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(row);
        stack.Children.Add(_hint);
        _capsule = new Border
        {
            CornerRadius = new CornerRadius(26), Padding = new Thickness(16, 0, 10, 0), Background = Palette.Brush(HudFill),
            BorderBrush = Palette.Brush(Color.FromArgb(36, 255, 255, 255)), BorderThickness = new Thickness(1), Child = stack,
        };
        _capsule.Loaded += (_, _) => FitToContent();
        var root = new Grid { Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)), RequestedTheme = ElementTheme.Dark, Children = { _capsule } };
        root.KeyDown += async (_, args) =>
        {
            try
            {
                if (args.Key is VirtualKey.Enter or VirtualKey.Space) { args.Handled = true; await FinishAsync(); }
                else if (args.Key == VirtualKey.Escape) { args.Handled = true; Close(); }
            }
            catch (Exception error) { Log.Error("长截图按键处理失败", error); }
        };
        Content = root;

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        AppWindow.SetPresenter(presenter);
        WindowChrome.HideFromSwitchers(this);
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        _hwnd = hwnd;
        FloatingWindow.Prepare(this);
        CaptureExclusion.Exclude(hwnd);
        WindowHelper.PreventActivation(hwnd);
        _workArea = DisplayArea.GetFromPoint(new PointInt32(region.X + region.Width / 2, region.Y + region.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Move(new PointInt32(_workArea.X, _workArea.Y));
        var scale = WindowHelper.ScaleFor(hwnd);
        _scale = Math.Max(scale, 0.5);
        var size = new SizeInt32((int)(468 * scale), (int)(68 * scale));
        AppWindow.MoveAndResize(new RectInt32(_workArea.X + (_workArea.Width - size.Width) / 2, _workArea.Y + (int)(24 * scale), size.Width, size.Height));

        _initialPulseTimer = new UiTimer(DispatcherQueue, ScrollingAutoScrollPolicy.InitialPulseDelay, OnInitialAutoScrollTick, repeating: false);
        _autoScrollTimer = new UiTimer(DispatcherQueue, ScrollingAutoScrollPolicy.PulseInterval, OnAutoScrollPulseTick, repeating: true);

        this.WhenClosed(() =>
        {
            _closed = true;
            StopAutoScroll(resetMachine: true);
            _initialPulseTimer?.Dispose();
            _initialPulseTimer = null;
            _autoScrollTimer?.Dispose();
            _autoScrollTimer = null;
            _scrollInjector.Dispose();
            StopCapture();
            _frame?.Dispose();
            _frame = null;
            _preview?.Close();
            _preview = null;
            if (_session is { } session)
            {
                // 采样线程可能还占着锁，不在界面线程上等。
                _ = Task.Run(() => { lock (session) session.Dispose(); });
            }
            _session = null;
            Content = null;
        });
    }

    /// <summary>浮条随内容伸缩：最窄 360，最宽是工作区宽减 48。</summary>
    private void FitToContent()
    {
        if (_closed) return;
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = WindowHelper.ScaleFor(hwnd);
        _capsule.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = _capsule.DesiredSize.Width;
        _capsule.InvalidateMeasure();
        var width = Math.Clamp(Math.Ceiling(desired), 360, Math.Max(360, _workArea.Width / scale - 48));
        var size = new SizeInt32((int)(width * scale), (int)(68 * scale));
        if (size.Width == _size.Width && size.Height == _size.Height) return;
        _size = size;
        var outer = WindowHelper.OuterRectForClient(hwnd, _workArea.X + (_workArea.Width - size.Width) / 2, _workArea.Y + (int)(24 * scale), size.Width, size.Height);
        AppWindow.MoveAndResize(new RectInt32(outer.X, outer.Y, outer.Width, outer.Height));
        FloatingWindow.ClipToClient(this);
    }

    public Task StartAsync()
    {
        AppWindow.Show(activateWindow: false);
        FloatingWindow.ClipToClient(this);
        try
        {
            var accent = _palette.Accent;
            _frame = new RegionFrame(_region.X, _region.Y, _region.Width, _region.Height, (uint)(accent.R << 16 | accent.G << 8 | accent.B),
                WindowHelper.ScaleFor(Win32Interop.GetWindowFromWindowId(AppWindow.Id)));
        }
        catch (Exception error) { Log.Error("显示长截图边框失败", error); }
        _preview = new ScrollPreviewWindow(_region);
        _preview.AppWindow.Show(activateWindow: false);
        FloatingWindow.ClipToClient(_preview);
        _session = new ScrollingCaptureSession(_region.Width, _region.Height);
        _capture = new Thread(CaptureLoop) { IsBackground = true, Name = "PastePlus 长截图", Priority = ThreadPriority.AboveNormal };
        _capture.SetApartmentState(ApartmentState.MTA);
        _capture.Start();
        return Task.CompletedTask;
    }

    /// <summary>后台抓帧并拼接；界面更新投递回界面线程，预览最多 4 次 / 秒刷新。</summary>
    private void CaptureLoop()
    {
        var session = _session;
        if (session is null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var grabber = new ScreenGrabber(_region.X, _region.Y, _region.Width, _region.Height, _region.Width, _region.Height);
            var frames = 0L;
            var lastReportedStrips = -1;
            var lastReportedGap = false;
            while (!_stopCapture)
            {
                var due = frames * SampleInterval - clock.Elapsed.TotalSeconds;
                if (due > 0) Thread.Sleep(TimeSpan.FromSeconds(due));
                if (_stopCapture) break;
                grabber.Capture(cursor: false);
                ScrollingStep step;
                int strips;
                int height;
                bool gap;
                (byte[] Pixels, int Width, int Height)? preview = null;
                lock (session)
                {
                    step = session.Accept(grabber.Output);
                    strips = session.Strips;
                    height = session.Height;
                    gap = session.CoverageGap;
                    if (strips != _previewStrips && (step == ScrollingStep.Limit || clock.ElapsedMilliseconds - Interlocked.Read(ref _lastPreview) >= 250))
                    {
                        preview = session.Preview();
                        _previewStrips = strips;
                        Interlocked.Exchange(ref _lastPreview, clock.ElapsedMilliseconds);
                    }
                }
                frames = Math.Max(frames + 1, (long)(clock.Elapsed.TotalSeconds / SampleInterval));
                if (step == ScrollingStep.Waiting && strips == lastReportedStrips && gap == lastReportedGap && preview is null)
                    continue;
                lastReportedStrips = strips;
                lastReportedGap = gap;
                DispatcherQueue.TryEnqueue(async () => await ShowProgressAsync(step, strips, height, gap, preview));
                if (step == ScrollingStep.Limit) break;
            }
        }
        catch (Exception error)
        {
            Log.Error("长截图采样失败", error);
            DispatcherQueue.TryEnqueue(() => { if (!_closed) _hint.Text = L("无法采样，请检查屏幕后重试", "Capture failed. Check the screen and try again"); });
        }
    }

    private async Task ShowProgressAsync(ScrollingStep step, int strips, int height, bool gap, (byte[] Pixels, int Width, int Height)? preview)
    {
        try
        {
            if (_closed) return;
            _label.Text = strips <= 1 ? L("长截图 · 滚动内容", "Long Screenshot · Scroll content") : L($"已捕获 {strips} 段 · 约 {height}px", $"{strips} strips · ~{height}px");
            var wasGapPaused = _autoScrollMachine.State == ScrollingAutoScrollState.PausedByGap;
            if (step is ScrollingStep.Kept or ScrollingStep.Limit)
                _autoScrollMachine.RecordStripProgress(strips);

            if (step == ScrollingStep.Limit)
            {
                if (_autoScrollMachine.RecordLimitReached() == ScrollingAutoScrollAction.StopInjecting)
                    StopAutoScroll(resetMachine: false);
                UpdateAutoScrollButton();
                _hint.Text = L("已达到长截图大小上限，请完成保存", "Maximum long screenshot size reached. Finish to save");
            }
            else if (gap)
            {
                var action = _autoScrollMachine.RecordCoverageGap(true);
                if (action == ScrollingAutoScrollAction.StopInjecting)
                {
                    StopAutoScroll(resetMachine: false);
                    UpdateAutoScrollButton();
                    _hint.Text = L("检测到内容缺口，已暂停自动滚动 — 请往回滚一点对齐后再继续", "Content gap detected, auto-scroll paused — scroll back slightly to realign");
                }
                else
                {
                    _hint.Text = L("滚动太快，请往回滚一点，让画面重新对上", "Scrolling too fast — scroll back slightly to realign");
                }
            }
            else if (step == ScrollingStep.GapCleared)
            {
                _autoScrollMachine.RecordCoverageGap(false);
                UpdateAutoScrollButton();
                _hint.Text = L("重叠已恢复，可继续手动滚动或点击自动滚动", "Overlap restored — continue manually or resume auto-scroll");
            }
            else if (!_autoScrollMachine.IsRunning && _autoScrollMachine.State is ScrollingAutoScrollState.Manual)
            {
                if (wasGapPaused)
                    UpdateAutoScrollButton();
                _hint.Text = DefaultHint;
            }
            FitToContent();
            if (preview is { } image && _preview is not null)
            {
                var source = await ImageRendering.FromPixelsAsync(image.Pixels, image.Width, image.Height);
                if (_closed || _preview is null) { (source as IDisposable)?.Dispose(); return; }
                _preview.Update(source, image.Width, image.Height);
            }
        }
        catch (Exception error) { Log.Error("更新长截图进度失败", error); }
    }

    private void ToggleAutoScroll()
    {
        if (_closed || _busy) return;
        if (_autoScrollMachine.IsRunning)
        {
            _autoScrollMachine.PauseByUser();
            StopAutoScroll(resetMachine: false);
            UpdateAutoScrollButton();
            _hint.Text = L("已暂停自动滚动 — 可手动滚动、回滚补缺口，或再次点击继续", "Auto-scroll paused — scroll manually, rewind gaps, or click Auto Scroll to resume");
            FitToContent();
            return;
        }

        bool hasGap = false;
        if (_session is { } session)
        {
            lock (session) hasGap = session.CoverageGap;
        }
        if (hasGap || _autoScrollMachine.HasUnresolvedGap)
        {
            _autoScrollMachine.RecordCoverageGap(true);
            UpdateAutoScrollButton();
            _hint.Text = L("仍有内容缺口 — 请往回滚一点对齐后再开启自动滚动", "Content gap unresolved — scroll back slightly to realign before starting auto-scroll");
            FitToContent();
            return;
        }

        var action = _autoScrollMachine.Start();
        if (action != ScrollingAutoScrollAction.StartInjecting) return;

        try
        {
            _scrollInjector.StartSession(_region, _hwnd, _scale, OnUserInterruptionFromHook);
            _initialPulseTimer?.Restart();
            UpdateAutoScrollButton();
            _hint.Text = L("正在自动向下滚动… 移动鼠标、点击或按键可随时暂停", "Auto-scrolling down… Move mouse, click, or press any key to pause");
            FitToContent();
        }
        catch (Exception error)
        {
            Log.Error("启动自动滚动失败", error);
            _autoScrollMachine.PauseByUser();
            StopAutoScroll(resetMachine: false);
            UpdateAutoScrollButton();
            _hint.Text = L("无法启动自动滚动，请改为手动滚动", "Unable to start auto-scroll — please scroll manually");
            FitToContent();
        }
    }

    private void OnInitialAutoScrollTick()
    {
        if (_closed || !_autoScrollMachine.IsRunning) return;
        OnAutoScrollPulseTick();
        if (!_closed && _autoScrollMachine.IsRunning)
            _autoScrollTimer?.Start();
    }

    private void OnAutoScrollPulseTick()
    {
        if (_closed || _busy) { StopAutoScroll(resetMachine: false); return; }
        var action = _autoScrollMachine.RecordPulseTick();
        switch (action)
        {
            case ScrollingAutoScrollAction.InjectPulse:
                var delta = ScrollingAutoScrollPolicy.WindowsWheelDelta(_region.Height / _scale);
                ScrollInjector.ScrollDown(delta);
                break;

            case ScrollingAutoScrollAction.StopAndFinish:
                StopAutoScroll(resetMachine: false);
                UpdateAutoScrollButton();
                _hint.Text = L("已滚动到底部，正在完成拼接…", "Reached bottom — finishing stitch…");
                FitToContent();
                _ = FinishFromAutoScrollAsync();
                break;

            case ScrollingAutoScrollAction.StopInjecting:
                StopAutoScroll(resetMachine: false);
                UpdateAutoScrollButton();
                _hint.Text = _autoScrollMachine.State == ScrollingAutoScrollState.PausedNotScrollable
                    ? L("未检测到内容滚动 — 请确认选区可滚动，或改为手动滚动", "No scrolling detected — check the scroll area or scroll manually")
                    : L("检测到内容缺口，已暂停自动滚动 — 请往回滚一点对齐后再继续", "Content gap detected, auto-scroll paused — scroll back slightly to realign");
                FitToContent();
                break;
        }
    }

    private async Task FinishFromAutoScrollAsync()
    {
        try { await FinishAsync(); }
        catch (Exception error) { Log.Error("自动滚动触底完成长截图失败", error); }
    }

    private void OnUserInterruptionFromHook()
    {
        if (_closed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            var action = _autoScrollMachine.RecordUserInterruption();
            StopAutoScroll(resetMachine: false);
            UpdateAutoScrollButton();
            if (action == ScrollingAutoScrollAction.StopInjecting)
            {
                _hint.Text = L("已暂停自动滚动 — 可手动滚动、回滚补缺口，或再次点击继续", "Auto-scroll paused — scroll manually, rewind gaps, or click Auto Scroll to resume");
                FitToContent();
            }
        });
    }

    private void StopAutoScroll(bool resetMachine)
    {
        _initialPulseTimer?.Stop();
        _autoScrollTimer?.Stop();
        _scrollInjector.StopMonitoring();
        if (resetMachine) _autoScrollMachine.Reset();
    }

    private void UpdateAutoScrollButton()
    {
        if (_closed) return;
        var running = _autoScrollMachine.IsRunning;
        _autoScrollGlyph.Glyph = running ? Icons.Pause : PlayGlyph;
        _autoScrollGlyph.Foreground = Palette.Brush(running ? _palette.Accent : White);
        _autoScrollLabel.Text = running ? L("暂停", "Pause") : L("自动滚动", "Auto Scroll");
        _autoScrollLabel.Foreground = Palette.Brush(running ? _palette.Accent : White);
        _autoScroll.Background = running
            ? Palette.Brush(_palette.Accent, 0.2)
            : Palette.Brush(Color.FromArgb(32, 255, 255, 255));
        _autoScroll.BorderBrush = running
            ? Palette.Brush(_palette.Accent, 0.55)
            : Palette.Brush(Color.FromArgb(46, 255, 255, 255));
        ToolTipService.SetToolTip(_autoScroll, running
            ? L("暂停自动滚动（移动鼠标、点击或按键也会立即暂停）", "Pause auto-scroll (moving mouse, clicking, or pressing a key also pauses)")
            : L("开启自动向下滚动（任意操作可随时暂停）", "Start auto-scrolling down (any user input pauses immediately)"));
    }

    private void StopCapture()
    {
        _stopCapture = true;
        if (_capture is { IsAlive: true } thread && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(2));
    }

    private async Task FinishAsync()
    {
        try
        {
            var session = _session;
            if (_busy || session is null || _closed) return;
            int strips;
            bool gap;
            bool truncated;
            lock (session) (strips, gap, truncated) = (session.Strips, session.CoverageGap, session.Truncated);
            if (!truncated && strips <= 1)
            {
                if (_autoScrollMachine.PauseByUser() == ScrollingAutoScrollAction.StopInjecting)
                {
                    StopAutoScroll(resetMachine: false);
                    UpdateAutoScrollButton();
                }
                _hint.Text = L("还没有捕获到新增内容，请先向下滚动", "No new content captured yet. Scroll down first");
                FitToContent();
                return;
            }
            if (!truncated && gap)
            {
                _autoScrollMachine.RecordCoverageGap(true);
                StopAutoScroll(resetMachine: false);
                UpdateAutoScrollButton();
                _hint.Text = L("仍有内容缺口 — 请往回滚一点，重新对上后再完成", "Content gap still unresolved — scroll back slightly to realign before finishing");
                FitToContent();
                return;
            }
            StopAutoScroll(resetMachine: false);
            _busy = true;
            _label.Text = L("正在拼接…", "Stitching…");
            _autoScroll.Visibility = Visibility.Collapsed;
            _finish.Visibility = Visibility.Collapsed;
            await Task.Run(StopCapture);
            if (_closed) return;
            var (pixels, height) = await Task.Run(() => { lock (session) { var image = session.Compose(out var rows); return (image, rows); } });
            if (_closed) return;
            var result = new ScreenFrame(0, 0, session.Width, height, pixels);
            Close();
            await _edit(result);
        }
        catch (Exception error)
        {
            Log.Error("长截图导出失败", error);
            if (!_closed)
            {
                _hint.Text = L("无法拼接，请重试", "Could not stitch. Please try again");
                _autoScroll.Visibility = Visibility.Visible;
                _finish.Visibility = Visibility.Visible;
            }
        }
        finally { _busy = false; }
    }
}

/// <summary>选区旁的拼接预览（mac 148×280，优先放右边），点击穿透，不会被截进去。</summary>
internal sealed class ScrollPreviewWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _empty;
    private ImageSource? _source;

    public ScrollPreviewWindow(CaptureRegion region)
    {
        _empty = Label(L("向下滚动以延伸", "Scroll down to extend"), 10, Color.FromArgb(115, 255, 255, 255));
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        var frame = new Grid { Background = Palette.Brush(Color.FromArgb(89, 0, 0, 0)), CornerRadius = new CornerRadius(6) };
        frame.Children.Add(_empty);
        frame.Children.Add(_image);
        var title = Label(L("拼接预览", "Stitch Preview"), 10, Color.FromArgb(191, 255, 255, 255), Microsoft.UI.Text.FontWeights.SemiBold);
        var root = new Grid { Padding = new Thickness(10), RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(title);
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);
        Content = new Grid
        {
            Background = Palette.Brush(Color.FromArgb(0, 0, 0, 0)), RequestedTheme = ElementTheme.Dark,
            Children = { new Border { CornerRadius = new CornerRadius(12), Background = Palette.Brush(Color.FromArgb(245, 31, 33, 41)), BorderBrush = Palette.Brush(Color.FromArgb(36, 255, 255, 255)), BorderThickness = new Thickness(1), Child = root } },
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
        WindowHelper.PreventActivation(hwnd);
        TransparentWindow.SetMouseTransparent(hwnd, true);
        var area = DisplayArea.GetFromPoint(new PointInt32(region.X + region.Width / 2, region.Y + region.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Move(new PointInt32(area.X, area.Y));
        var scale = WindowHelper.ScaleFor(hwnd);
        int width = (int)(148 * scale), height = (int)(280 * scale), gap = (int)(12 * scale), margin = (int)(8 * scale);
        var x = region.X + region.Width + gap;
        if (x + width > area.X + area.Width - margin) x = region.X - gap - width;
        x = Math.Clamp(x, area.X + margin, Math.Max(area.X + margin, area.X + area.Width - width - margin));
        var y = Math.Clamp(region.Y + region.Height / 2 - height / 2, area.Y + margin, Math.Max(area.Y + margin, area.Y + area.Height - height - margin));
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        this.WhenClosed(() =>
        {
            _image.Source = null;
            (_source as IDisposable)?.Dispose();
            _source = null;
            Content = null;
        });
    }

    /// <summary>预览图按宽度铺满、贴底显示，最新拼上的部分始终可见。</summary>
    public void Update(ImageSource bitmap, int width, int height)
    {
        var previous = _source;
        _source = bitmap;
        _image.Source = bitmap;
        if (!ReferenceEquals(previous, bitmap)) (previous as IDisposable)?.Dispose();
        _empty.Visibility = Visibility.Collapsed;
        _image.Stretch = height > width * 2 ? Stretch.UniformToFill : Stretch.Uniform;
    }
}
