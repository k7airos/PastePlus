using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace PastePlus.App.Views;

/// <summary>
/// 面板从屏幕边缘滑入、滑出：每帧移动窗口位置。
/// 滑入采用减速曲线 cubic-bezier(0.32, 0.72, 0, 1)，滑出退场采用干脆加速曲线 cubic-bezier(0.3, 0, 1, 1)。
/// 新的动画会取代还没结束的上一个。
/// </summary>
internal sealed class WindowSlide : IDisposable
{
    private readonly AppWindow _window;
    private readonly UiTimer _timer;
    private readonly Stopwatch _clock = new();
    private PointInt32 _from;
    private PointInt32 _to;
    private double _seconds;
    private bool _exiting;
    private Action? _completed;
    private bool _running;

    public WindowSlide(AppWindow window, DispatcherQueue queue)
    {
        _window = window;
        // 约 120 帧每秒的节奏推进；窗口移出屏幕时 XAML 不再渲染，不能依赖 CompositionTarget.Rendering。
        _timer = new UiTimer(queue, TimeSpan.FromMilliseconds(8), Step, repeating: true);
    }

    public void Run(PointInt32 from, PointInt32 to, TimeSpan duration, Action? completed = null, bool? exiting = null)
    {
        Stop();
        _from = from;
        _to = to;
        _seconds = duration.TotalSeconds;
        _exiting = exiting ?? (completed is not null || duration.TotalMilliseconds <= Motion.PanelOutMs);
        _completed = completed;
        if (_seconds <= 0 || !Motion.AnimationsEnabled)
        {
            _window.Move(to);
            _completed = null;
            completed?.Invoke();
            return;
        }
        _window.Move(from);
        _clock.Restart();
        _running = true;
        _timer.Start();
    }

    /// <summary>停在当前位置，不触发完成回调。</summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _timer.Stop();
        _completed = null;
    }

    public void Dispose()
    {
        Stop();
        _timer.Dispose();
    }

    private void Step()
    {
        var t = _seconds <= 0 ? 1 : Math.Min(1, _clock.Elapsed.TotalSeconds / _seconds);
        var eased = _exiting ? Motion.EaseAccelerateOut(t) : Motion.EasePanelIn(t);
        _window.Move(new PointInt32(
            (int)Math.Round(_from.X + (_to.X - _from.X) * eased),
            (int)Math.Round(_from.Y + (_to.Y - _from.Y) * eased)));
        if (t < 1) return;
        var completed = _completed;
        Stop();
        completed?.Invoke();
    }
}
