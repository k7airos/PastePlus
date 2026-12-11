using System.Runtime.InteropServices;
using PastePlus.Core.Diagnostics;
using PastePlus.Core.Settings;

namespace PastePlus.Native.Audio;

/// <summary>枚举到的 Windows 内置系统提示音条目。</summary>
public sealed record SystemSoundItem(
    string Name,
    string DisplayName,
    string FilePath,
    bool IsCurated);

/// <summary>
/// 轻量 Native AOT 安全 WAV 音频播放器（基于 <c>winmm.dll!PlaySoundW</c> 内存异步播放 + 纯托管 PCM 软件音量缩放）。
/// </summary>
/// <remarks>
/// 内存安全模型：
/// 1. 每次播放都将缩放后的 WAV 字节拷贝到非托管堆（<see cref="NativeMemory.Alloc(nuint)"/>），GC 永不移动；
/// 2. 所有播放、重叠打断、停止与释放都在同一把锁内串行执行；
/// 3. 释放上一份缓冲区前先同步调用 <c>PlaySoundW(0, 0, 0)</c> 终止正在播放的异步音频，杜绝释放后读（use-after-free）；
/// 4. 始终带 <c>SND_NODEFAULT</c>，避免损坏文件或无声卡时发出刺耳的 Windows 默认蜂鸣；任何异常静默记日志，不崩溃主程序。
/// </remarks>
public sealed partial class SoundPlayer : IDisposable
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    private readonly Lock _gate = new();
    private unsafe void* _activeBuffer;
    private bool _disposed;

    /// <summary>Windows 系统内置音频目录（通常为 <c>C:\Windows\Media</c>）。</summary>
    public static string WindowsMediaDirectory
    {
        get
        {
            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return string.IsNullOrWhiteSpace(windowsDir)
                ? ""
                : Path.Combine(windowsDir, "Media");
        }
    }

    /// <summary>
    /// 扫描 <c>%SystemRoot%\Media\*.wav</c>：精选柔和白名单排在前面，其余内置 <c>.wav</c> 按名称排序附后。
    /// </summary>
    public static IReadOnlyList<SystemSoundItem> EnumerateSystemSounds(string? mediaDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(mediaDirectory) ? WindowsMediaDirectory : mediaDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return Array.Empty<SystemSoundItem>();
        }

        var discovered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(dir, "*.wav", SearchOption.TopDirectoryOnly))
            {
                var stem = Path.GetFileNameWithoutExtension(filePath);
                if (string.IsNullOrWhiteSpace(stem) || !SoundFeedbackCatalog.IsSafeSystemSoundName(stem))
                {
                    continue;
                }
                if (!discovered.ContainsKey(stem))
                {
                    discovered[stem] = filePath;
                }
            }
        }
        catch (Exception error)
        {
            Log.Warn($"扫描系统提示音目录失败：{error.Message}");
            return Array.Empty<SystemSoundItem>();
        }

        var result = new List<SystemSoundItem>(discovered.Count);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var curated in SoundFeedbackCatalog.CuratedWindowsSounds)
        {
            if (discovered.TryGetValue(curated.Name, out var path) && added.Add(curated.Name))
            {
                result.Add(new SystemSoundItem(curated.Name, curated.DisplayName, path, IsCurated: true));
            }
        }

        var remaining = new List<(string Name, string Path)>();
        foreach (var (name, path) in discovered)
        {
            if (added.Add(name))
            {
                remaining.Add((name, path));
            }
        }
        remaining.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));

        foreach (var (name, path) in remaining)
        {
            result.Add(new SystemSoundItem(name, name, path, IsCurated: false));
        }

        return result;
    }

    /// <summary>将系统音效名安全解析为 <c>%SystemRoot%\Media\{name}.wav</c>；含路径穿越字符或文件不存在时返回 null。</summary>
    public static string? ResolveSystemSoundPath(string? soundName, string? mediaDirectory = null)
    {
        if (!SoundFeedbackCatalog.IsSafeSystemSoundName(soundName)) return null;
        var dir = string.IsNullOrWhiteSpace(mediaDirectory) ? WindowsMediaDirectory : mediaDirectory;
        if (string.IsNullOrWhiteSpace(dir)) return null;

        var trimmed = soundName!.Trim();
        var fileName = trimmed.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + ".wav";
        var fullPath = Path.Combine(dir, fileName);
        return File.Exists(fullPath) ? fullPath : null;
    }

    /// <summary>校验并读取磁盘 WAV 文件字节（共享只读 + 限长读取，避免 TOCTOU 与外部占用冲突）。</summary>
    public static bool TryLoadWavBytes(string? filePath, out byte[] bytes, long maxBytes = SoundFeedbackCatalog.MaxCustomSoundBytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(filePath) || maxBytes <= 0) return false;

        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.CanSeek)
            {
                var len = stream.Length;
                if (len <= 0 || len > maxBytes)
                {
                    return false;
                }
            }

            var maxAllowed = (int)Math.Min(maxBytes, int.MaxValue - 1);
            var initialCapacity = stream.CanSeek ? (int)Math.Min(stream.Length, maxAllowed) : 4096;
            using var memory = new MemoryStream(Math.Max(initialCapacity, 64));
            var buffer = new byte[Math.Min(81920, maxAllowed + 1)];
            var totalRead = 0;

            while (true)
            {
                var toRead = Math.Min(buffer.Length, (maxAllowed + 1) - totalRead);
                var read = stream.Read(buffer, 0, toRead);
                if (read <= 0) break;
                totalRead += read;
                if (totalRead > maxAllowed)
                {
                    return false;
                }
                memory.Write(buffer, 0, read);
            }

            if (totalRead <= 0) return false;
            bytes = memory.ToArray();
            return true;
        }
        catch (Exception error)
        {
            Log.Warn($"读取音效文件失败：{error.Message}");
            return false;
        }
    }

    /// <summary>读取指定路径 WAV 并按 0.0–1.0 软件音量异步播放；任何错误静默降级返回 false。</summary>
    public bool PlayFile(string? filePath, double volume, long maxBytes = SoundFeedbackCatalog.MaxCustomSoundBytes, Func<bool>? shouldProceed = null)
    {
        if (shouldProceed is not null && !shouldProceed()) return false;
        if (!TryLoadWavBytes(filePath, out var rawBytes, maxBytes))
        {
            return false;
        }
        return PlayWavBytes(rawBytes, volume, shouldProceed);
    }

    /// <summary>校验并按 0.0–1.0 缩放原始 WAV 字节后异步播放；音量接近 0 或头部损坏时直接返回 false。</summary>
    public bool PlayWavBytes(ReadOnlySpan<byte> rawWavBytes, double volume, Func<bool>? shouldProceed = null)
    {
        if (shouldProceed is not null && !shouldProceed()) return false;

        var clampedVolume = SoundFeedbackSettings.ClampVolume(volume);
        if (clampedVolume <= SoundFeedbackSettings.MinPlayableVolume)
        {
            return false;
        }

        if (!WavVolumeScaler.TryPrepareScaledWav(rawWavBytes, clampedVolume, out var scaledWav, out _))
        {
            Log.Warn("跳过无效或损坏的 WAV 音效数据");
            return false;
        }

        return PlayPreparedBuffer(scaledWav, shouldProceed);
    }

    /// <summary>立即停止当前正在播放的异步提示音并释放非托管内存。</summary>
    public void Stop()
    {
        lock (_gate)
        {
            StopAndFreeLocked(skipNativeStop: false);
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    ~SoundPlayer()
    {
        Dispose(disposing: false);
    }

    private void Dispose(bool disposing)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            // 进程退出阶段由终结器触发时不可调用 winmm/Log，避免 loader lock 死锁。
            var skipNativeStop = !disposing && Environment.HasShutdownStarted;
            StopAndFreeLocked(skipNativeStop);
        }
    }

    private unsafe bool PlayPreparedBuffer(byte[] scaledWav, Func<bool>? shouldProceed)
    {
        if (scaledWav.Length == 0) return false;

        lock (_gate)
        {
            if (_disposed) return false;
            if (shouldProceed is not null && !shouldProceed()) return false;

            // 先同步终止上一次异步播放再释放旧缓冲，确保 winmm 后台线程不再访问已释放内存。
            StopAndFreeLocked(skipNativeStop: false);

            void* nativeBuffer = null;
            try
            {
                nativeBuffer = NativeMemory.Alloc((nuint)scaledWav.Length);
                scaledWav.AsSpan().CopyTo(new Span<byte>(nativeBuffer, scaledWav.Length));

                var started = PlaySoundMemory((nint)nativeBuffer, 0, SndMemory | SndAsync | SndNoDefault);
                if (!started)
                {
                    NativeMemory.Free(nativeBuffer);
                    return false;
                }

                _activeBuffer = nativeBuffer;
                return true;
            }
            catch (Exception error)
            {
                if (nativeBuffer is not null)
                {
                    NativeMemory.Free(nativeBuffer);
                }
                Log.Warn($"播放系统音效失败：{error.Message}");
                return false;
            }
        }
    }

    private unsafe void StopAndFreeLocked(bool skipNativeStop)
    {
        if (_activeBuffer is null) return;

        try
        {
            if (!skipNativeStop)
            {
                PlaySoundMemory(0, 0, 0);
            }
        }
        catch (Exception error)
        {
            if (!skipNativeStop)
            {
                Log.Warn($"停止系统音效失败：{error.Message}");
            }
        }
        finally
        {
            if (!skipNativeStop)
            {
                NativeMemory.Free(_activeBuffer);
            }
            _activeBuffer = null;
        }
    }

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySoundMemory(nint pszSound, nint hmod, uint fdwSound);
}
