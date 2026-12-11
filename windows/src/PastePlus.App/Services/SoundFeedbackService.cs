using System.Diagnostics;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Native.Audio;

namespace PastePlus.App.Services;

/// <summary>
/// 应用层操作音效反馈服务：负责配置读取、冷却防刷屏、录屏自动静音、WAV 字节缓存与后台非阻塞播放。
/// </summary>
internal sealed class SoundFeedbackService : IDisposable
{
    private const int MaxWavCacheEntries = 32;
    private const long MaxWavCacheBytes = 24L * 1024 * 1024;

    private sealed record CachedWavEntry(
        LinkedListNode<string> Node,
        DateTime LastWriteUtc,
        long FileLength,
        byte[] Bytes);

    private readonly SettingsService _settings;
    private readonly Func<bool>? _isRecordingActive;
    private readonly SoundPlayer _player = new();
    private readonly SoundFeedbackCooldownTracker _cooldown = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CachedWavEntry> _wavCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _wavCacheOrder = new();
    private readonly long _startTicks = Stopwatch.GetTimestamp();

    private long _wavCacheTotalBytes;
    private IReadOnlyList<SystemSoundItem>? _catalog;
    private long _playbackGeneration;
    private bool _recordingSuppressed;
    private bool _disposed;

    public SoundFeedbackService(SettingsService settings, Func<bool>? isRecordingActive = null)
    {
        _settings = settings;
        _isRecordingActive = isRecordingActive;
    }

    public IReadOnlyList<SystemSoundItem> GetSystemSounds()
    {
        lock (_gate)
        {
            if (_catalog is not null) return _catalog;
        }

        var scanned = SoundPlayer.EnumerateSystemSounds();
        lock (_gate)
        {
            _catalog ??= scanned;
            return _catalog;
        }
    }

    public void RefreshCatalog()
    {
        var scanned = SoundPlayer.EnumerateSystemSounds();
        lock (_gate)
        {
            _catalog = scanned;
        }
    }

    public void SetRecordingSuppressed(bool suppressed)
    {
        lock (_gate)
        {
            _recordingSuppressed = suppressed;
        }
    }

    public void UpdateSettings(SoundFeedbackSettings settings)
    {
        var raw = settings ?? SoundFeedbackSettings.Default;
        if (!raw.IsEnabled)
        {
            Stop();
            lock (_gate)
            {
                ClearWavCacheLocked();
            }
        }
    }

    /// <summary>按当前设置尝试播放指定事件的提示音；未启用、在冷却中、录屏静音或音频不可用时返回 false。</summary>
    public bool Play(SoundFeedbackEvent ev)
    {
        if (Volatile.Read(ref _disposed)) return false;

        var rawSettings = _settings.Current.SoundFeedback;
        if (!rawSettings.IsEnabled)
        {
            return false;
        }

        var settings = rawSettings.Clamped();
        var isSuppressed = IsRecordingSuppressed();
        if (!SoundFeedbackPolicy.CanPlay(settings, ev, isSuppressed))
        {
            return false;
        }

        var now = Stopwatch.GetElapsedTime(_startTicks);
        lock (_gate)
        {
            if (_disposed) return false;
            if (!_cooldown.ShouldPlay(ev, now, isSuppressed))
            {
                return false;
            }
        }

        var choice = settings.ChoiceFor(ev);
        ScheduleResolveAndPlay(choice, ev, settings.Volume, isPreview: false);
        return true;
    }

    /// <summary>设置页试听指定音效名或文件路径（不受总开关、冷却与录屏静音限制）。</summary>
    public void Preview(string soundName, double volume)
    {
        if (string.IsNullOrWhiteSpace(soundName)) return;
        var choice = Path.IsPathRooted(soundName)
            ? SoundChoice.UserSound(soundName)
            : SoundChoice.System(soundName);
        Preview(choice, volume, fallbackEvent: null);
    }

    /// <summary>设置页试听指定 <see cref="SoundChoice"/>（立即打断上一次试听）。</summary>
    public void Preview(SoundChoice choice, double volume, SoundFeedbackEvent? fallbackEvent = null)
    {
        if (Volatile.Read(ref _disposed) || choice.IsNone) return;

        var clampedVolume = SoundFeedbackSettings.ClampVolume(volume);
        if (clampedVolume <= SoundFeedbackSettings.MinPlayableVolume) return;

        ScheduleResolveAndPlay(choice, fallbackEvent, clampedVolume, isPreview: true);
    }

    /// <summary>取消在途播放并异步停止当前声音（不在 UI/剪贴板线程阻塞等待音频驱动锁）。</summary>
    public void Stop()
    {
        var stopGeneration = Interlocked.Increment(ref _playbackGeneration);
        _ = Task.Run(() =>
        {
            try
            {
                if (!Volatile.Read(ref _disposed) && Volatile.Read(ref _playbackGeneration) == stopGeneration)
                {
                    _player.Stop();
                }
            }
            catch (Exception error)
            {
                Log.Warn($"后台停止操作音效失败：{error.Message}");
            }
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ClearWavCacheLocked();
        }
        Interlocked.Increment(ref _playbackGeneration);
        _player.Dispose();
    }

    private bool IsRecordingSuppressed()
    {
        bool explicitFlag;
        lock (_gate)
        {
            explicitFlag = _recordingSuppressed;
        }
        if (explicitFlag) return true;
        try
        {
            return _isRecordingActive?.Invoke() == true;
        }
        catch
        {
            return false;
        }
    }

    private string? ResolvePlayablePath(SoundChoice choice, SoundFeedbackEvent? fallbackEvent)
    {
        if (TryResolveDirectPath(choice) is { } direct)
        {
            return direct;
        }
        if (fallbackEvent is { } ev
            && SoundFeedbackPolicy.FallbackChoice(choice, ev) is { } fallback
            && TryResolveDirectPath(fallback) is { } fallbackPath)
        {
            return fallbackPath;
        }
        if (choice.Kind is SoundChoiceKind.System or SoundChoiceKind.CoreAudioSystem)
        {
            var catalog = GetSystemSounds();
            if (catalog.Count > 0 && File.Exists(catalog[0].FilePath))
            {
                return catalog[0].FilePath;
            }
        }
        return null;
    }

    private static string? TryResolveDirectPath(SoundChoice choice) => choice.Kind switch
    {
        SoundChoiceKind.System => SoundPlayer.ResolveSystemSoundPath(choice.Value),
        SoundChoiceKind.UserSound when !string.IsNullOrWhiteSpace(choice.Value) && File.Exists(choice.Value) => choice.Value,
        _ => null,
    };

    private static string FormatChoiceForLog(SoundChoice choice) => choice.Kind switch
    {
        SoundChoiceKind.UserSound => $"UserSound:{(string.IsNullOrWhiteSpace(choice.Value) ? "" : Path.GetFileName(choice.Value))}",
        _ => $"{choice.Kind}:{choice.Value ?? ""}",
    };

    private void ScheduleResolveAndPlay(SoundChoice choice, SoundFeedbackEvent? fallbackEvent, double volume, bool isPreview)
    {
        var generation = Interlocked.Increment(ref _playbackGeneration);
        bool IsCurrentGeneration() =>
            !Volatile.Read(ref _disposed) && Volatile.Read(ref _playbackGeneration) == generation;

        _ = Task.Run(() =>
        {
            try
            {
                if (!IsCurrentGeneration()) return;

                var filePath = ResolvePlayablePath(choice, fallbackEvent);
                if (filePath is null)
                {
                    if (isPreview)
                    {
                        Log.Info($"音效试听跳过（选择={FormatChoiceForLog(choice)}，原因=未找到可用音频）");
                        if (IsCurrentGeneration()) _player.Stop();
                    }
                    else
                    {
                        Log.Info($"操作音效跳过（事件={fallbackEvent}，原因=未找到可用音频）");
                    }
                    return;
                }

                if (!IsCurrentGeneration()) return;
                if (!TryGetCachedWavBytes(filePath, out var rawBytes))
                {
                    if (isPreview && IsCurrentGeneration()) _player.Stop();
                    return;
                }

                if (!IsCurrentGeneration()) return;
                _player.PlayWavBytes(rawBytes, volume, IsCurrentGeneration);
            }
            catch (Exception error)
            {
                Log.Warn($"后台播放操作音效失败：{error.Message}");
            }
        });
    }

    private bool TryGetCachedWavBytes(string filePath, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length <= 0 || info.Length > SoundFeedbackCatalog.MaxCustomSoundBytes)
            {
                return false;
            }

            var lastWriteUtc = info.LastWriteTimeUtc;
            var length = info.Length;
            lock (_gate)
            {
                if (_wavCache.TryGetValue(filePath, out var cached)
                    && cached.LastWriteUtc == lastWriteUtc
                    && cached.FileLength == length)
                {
                    _wavCacheOrder.Remove(cached.Node);
                    _wavCacheOrder.AddLast(cached.Node);
                    bytes = cached.Bytes;
                    return true;
                }
            }

            if (!SoundPlayer.TryLoadWavBytes(filePath, out var loaded))
            {
                return false;
            }

            // 入缓存前完成 RIFF/WAVE 结构校验与裁剪，防止损坏的超大文件占满缓存预算。
            if (!WavVolumeScaler.TryPrepareScaledWav(loaded, 1.0, out var validated, out _))
            {
                return false;
            }

            lock (_gate)
            {
                if (!_disposed)
                {
                    if (_wavCache.TryGetValue(filePath, out var existing))
                    {
                        _wavCacheOrder.Remove(existing.Node);
                        _wavCacheTotalBytes -= existing.Bytes.Length;
                        _wavCache.Remove(filePath);
                    }

                    if (validated.Length <= MaxWavCacheBytes)
                    {
                        while ((_wavCache.Count >= MaxWavCacheEntries || _wavCacheTotalBytes + validated.Length > MaxWavCacheBytes)
                            && _wavCacheOrder.First is { } oldestNode)
                        {
                            var oldestKey = oldestNode.Value;
                            _wavCacheOrder.RemoveFirst();
                            if (_wavCache.Remove(oldestKey, out var evicted))
                            {
                                _wavCacheTotalBytes -= evicted.Bytes.Length;
                            }
                        }

                        var node = _wavCacheOrder.AddLast(filePath);
                        _wavCache[filePath] = new CachedWavEntry(node, lastWriteUtc, length, validated);
                        _wavCacheTotalBytes += validated.Length;
                    }
                }
            }
            bytes = validated;
            return true;
        }
        catch (Exception error)
        {
            Log.Warn($"读取缓存音效失败：{error.Message}");
            return false;
        }
    }

    private void ClearWavCacheLocked()
    {
        _wavCache.Clear();
        _wavCacheOrder.Clear();
        _wavCacheTotalBytes = 0;
    }
}
