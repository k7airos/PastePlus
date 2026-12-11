using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;

namespace PastePlus.Core.Settings;

/// <summary>支持系统操作音效反馈的 5 类核心事件（与 macOS SoundFeedbackEvent 严格对齐）。</summary>
public enum SoundFeedbackEvent
{
    CopyCaptured,
    PasteCompleted,
    ScreenshotCaptured,
    RecordingStarted,
    RecordingStopped,
}

/// <summary>单个事件的音效来源类型（与 macOS SoundChoice 共享同一套 JSON kind）。</summary>
public enum SoundChoiceKind
{
    None,
    System,
    CoreAudioSystem,
    UserSound,
}

/// <summary>单个事件的音效选择（不可变值对象，支持跨端 JSON 往返）。</summary>
public readonly record struct SoundChoice
{
    public SoundChoiceKind Kind { get; }
    public string? Value { get; }

    private SoundChoice(SoundChoiceKind kind, string? value)
    {
        Kind = kind;
        Value = value;
    }

    public static SoundChoice None { get; } = new(SoundChoiceKind.None, null);

    public bool IsNone => Kind == SoundChoiceKind.None;

    public static SoundChoice System(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) ? None : new(SoundChoiceKind.System, trimmed);
    }

    public static SoundChoice CoreAudioSystem(string? fileName)
    {
        var trimmed = fileName?.Trim();
        return string.IsNullOrEmpty(trimmed) ? None : new(SoundChoiceKind.CoreAudioSystem, trimmed);
    }

    public static SoundChoice UserSound(string? pathOrFileName)
    {
        var trimmed = pathOrFileName?.Trim();
        return string.IsNullOrEmpty(trimmed) ? None : new(SoundChoiceKind.UserSound, trimmed);
    }
}

/// <summary>Windows 内置精选系统提示音条目（位于 %SystemRoot%\Media\*.wav）。</summary>
public sealed record WindowsBuiltInSoundEntry(
    string Name,
    string TitleZh,
    string TitleEn)
{
    public string DisplayName => L(TitleZh, TitleEn);
    public SoundChoice Choice => SoundChoice.System(Name);
}

/// <summary>操作音效元数据、默认音色、精选白名单与跨端键映射。</summary>
public static class SoundFeedbackCatalog
{
    public const long MaxCustomSoundBytes = 10 * 1024 * 1024;

    public static IReadOnlyList<SoundFeedbackEvent> AllEvents { get; } =
    [
        SoundFeedbackEvent.CopyCaptured,
        SoundFeedbackEvent.PasteCompleted,
        SoundFeedbackEvent.ScreenshotCaptured,
        SoundFeedbackEvent.RecordingStarted,
        SoundFeedbackEvent.RecordingStopped,
    ];

    /// <summary>精选一组 Windows 10/11 普遍自带、短促轻柔的系统提示音（类似 macOS CoreAudio 精选白名单）。</summary>
    public static IReadOnlyList<WindowsBuiltInSoundEntry> CuratedWindowsSounds { get; } =
    [
        new("Windows Navigation Start", "轻触", "Subtle Click"),
        new("Windows Balloon", "气泡", "Soft Pop"),
        new("Windows Notify Messaging", "清脆提示", "Crisp Chime"),
        new("Speech On", "开始提示", "Start Tone"),
        new("Speech Off", "结束提示", "Stop Tone"),
        new("Windows Notify System Generic", "系统轻音", "System Notify"),
        new("Windows Notify Calendar", "日历提示", "Calendar Chime"),
        new("Windows Hardware Insert", "接入提示", "Connect Tone"),
        new("Windows Hardware Remove", "断开提示", "Disconnect Tone"),
        new("Windows Ding", "叮咚", "Ding"),
        new("chimes", "风铃", "Chimes"),
        new("ding", "轻叮", "Light Ding"),
    ];

    public static WindowsBuiltInSoundEntry? FindCurated(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        foreach (var entry in CuratedWindowsSounds)
        {
            if (string.Equals(entry.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }
        return null;
    }

    public static string DisplayTitle(this SoundFeedbackEvent ev) => ev switch
    {
        SoundFeedbackEvent.CopyCaptured => L("复制入库", "Clipboard Copy"),
        SoundFeedbackEvent.PasteCompleted => L("粘贴完成", "Paste Completed"),
        SoundFeedbackEvent.ScreenshotCaptured => L("截图完成", "Screenshot Completed"),
        SoundFeedbackEvent.RecordingStarted => L("录屏开始", "Recording Started"),
        SoundFeedbackEvent.RecordingStopped => L("录屏结束", "Recording Stopped"),
        _ => ev.ToString(),
    };

    /// <summary>跨端规范 JSON 键（与 macOS SoundFeedbackEvent.rawValue 严格一致）。</summary>
    public static string JsonKey(this SoundFeedbackEvent ev) => ev switch
    {
        SoundFeedbackEvent.CopyCaptured => "clipboardCopy",
        SoundFeedbackEvent.PasteCompleted => "clipboardPaste",
        SoundFeedbackEvent.ScreenshotCaptured => "screenshotComplete",
        SoundFeedbackEvent.RecordingStarted => "recordingStart",
        SoundFeedbackEvent.RecordingStopped => "recordingStop",
        _ => "clipboardCopy",
    };

    public static bool TryParseEventKey(string? raw, out SoundFeedbackEvent ev)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            ev = default;
            return false;
        }
        switch (raw.Trim())
        {
            case "clipboardCopy":
            case "copyCaptured":
                ev = SoundFeedbackEvent.CopyCaptured;
                return true;
            case "clipboardPaste":
            case "pasteCompleted":
                ev = SoundFeedbackEvent.PasteCompleted;
                return true;
            case "screenshotComplete":
            case "screenshotCaptured":
                ev = SoundFeedbackEvent.ScreenshotCaptured;
                return true;
            case "recordingStart":
            case "recordingStarted":
                ev = SoundFeedbackEvent.RecordingStarted;
                return true;
            case "recordingStop":
            case "recordingStopped":
                ev = SoundFeedbackEvent.RecordingStopped;
                return true;
            default:
                ev = default;
                return false;
        }
    }

    public static string DefaultWindowsSoundName(this SoundFeedbackEvent ev) => ev switch
    {
        SoundFeedbackEvent.CopyCaptured => "Windows Navigation Start",
        SoundFeedbackEvent.PasteCompleted => "Windows Balloon",
        SoundFeedbackEvent.ScreenshotCaptured => "Windows Notify Messaging",
        SoundFeedbackEvent.RecordingStarted => "Speech On",
        SoundFeedbackEvent.RecordingStopped => "Speech Off",
        _ => "Windows Navigation Start",
    };

    public static SoundChoice DefaultChoice(this SoundFeedbackEvent ev) =>
        SoundChoice.System(ev.DefaultWindowsSoundName());

    public static IReadOnlyDictionary<SoundFeedbackEvent, SoundChoice> DefaultEventSounds()
    {
        var map = new Dictionary<SoundFeedbackEvent, SoundChoice>(AllEvents.Count);
        foreach (var ev in AllEvents)
        {
            map[ev] = ev.DefaultChoice();
        }
        return new ReadOnlyDictionary<SoundFeedbackEvent, SoundChoice>(map);
    }

    /// <summary>校验纯系统音效名（禁止路径穿越字符，只允许文件名主体）。</summary>
    public static bool IsSafeSystemSoundName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var trimmed = name.Trim();
        if (trimmed is "." or "..") return false;
        return !trimmed.Contains('/') && !trimmed.Contains('\\') && !trimmed.Contains(':')
            && trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>提取自定义音频的友好展示名（完整路径时仅显示去扩展名或文件名）。</summary>
    public static string FormatUserSoundDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return L("自定义音频", "Custom Audio");
        var trimmed = value.Trim();
        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(fileName)) return trimmed;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return string.IsNullOrEmpty(stem) ? fileName : stem;
    }
}

/// <summary>
/// 操作音效反馈配置（默认关闭，音量 0.5，与 macOS SoundFeedbackSettings 对齐）。
/// </summary>
public sealed record SoundFeedbackSettings : IEquatable<SoundFeedbackSettings>
{
    public const double DefaultVolume = 0.5;
    public const double MinPlayableVolume = 0.001;

    private static readonly IReadOnlyDictionary<SoundFeedbackEvent, SoundChoice> DefaultSounds =
        SoundFeedbackCatalog.DefaultEventSounds();

    public static SoundFeedbackSettings Default { get; } = new();

    public bool IsEnabled { get; init; }
    public double Volume { get; init; } = DefaultVolume;
    public IReadOnlyDictionary<SoundFeedbackEvent, SoundChoice> EventSounds { get; init; } = DefaultSounds;

    public SoundChoice ChoiceFor(SoundFeedbackEvent ev) =>
        EventSounds is not null && EventSounds.TryGetValue(ev, out var choice)
            ? choice
            : ev.DefaultChoice();

    public bool IsEventEnabled(SoundFeedbackEvent ev) => !ChoiceFor(ev).IsNone;

    public bool HasCustomEventSounds
    {
        get
        {
            foreach (var ev in SoundFeedbackCatalog.AllEvents)
            {
                if (ChoiceFor(ev) != ev.DefaultChoice()) return true;
            }
            return false;
        }
    }

    public SoundFeedbackSettings WithChoice(SoundFeedbackEvent ev, SoundChoice choice)
    {
        var next = new Dictionary<SoundFeedbackEvent, SoundChoice>(SoundFeedbackCatalog.AllEvents.Count);
        foreach (var item in SoundFeedbackCatalog.AllEvents)
        {
            next[item] = item == ev ? choice : ChoiceFor(item);
        }
        return this with { EventSounds = new ReadOnlyDictionary<SoundFeedbackEvent, SoundChoice>(next) };
    }

    public SoundFeedbackSettings WithDefaultEventSounds() =>
        this with { EventSounds = DefaultSounds };

    public SoundFeedbackSettings Clamped()
    {
        var clampedVolume = ClampVolume(Volume);
        var normalized = new Dictionary<SoundFeedbackEvent, SoundChoice>(SoundFeedbackCatalog.AllEvents.Count);
        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            normalized[ev] = ChoiceFor(ev);
        }
        return new SoundFeedbackSettings
        {
            IsEnabled = IsEnabled,
            Volume = clampedVolume,
            EventSounds = new ReadOnlyDictionary<SoundFeedbackEvent, SoundChoice>(normalized),
        };
    }

    public static double ClampVolume(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : DefaultVolume;

    public bool Equals(SoundFeedbackSettings? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (IsEnabled != other.IsEnabled) return false;
        if (!ClampVolume(Volume).Equals(ClampVolume(other.Volume))) return false;
        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            if (ChoiceFor(ev) != other.ChoiceFor(ev)) return false;
        }
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsEnabled);
        hash.Add(ClampVolume(Volume));
        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            hash.Add(ChoiceFor(ev));
        }
        return hash.ToHashCode();
    }
}

/// <summary>操作音效纯策略：每事件冷却间隔、录屏期静音规则与跨平台回退音色。</summary>
public static class SoundFeedbackPolicy
{
    public static TimeSpan CooldownFor(SoundFeedbackEvent ev) => ev switch
    {
        SoundFeedbackEvent.CopyCaptured => TimeSpan.FromMilliseconds(250),
        SoundFeedbackEvent.PasteCompleted => TimeSpan.FromMilliseconds(150),
        SoundFeedbackEvent.ScreenshotCaptured => TimeSpan.FromMilliseconds(150),
        SoundFeedbackEvent.RecordingStarted => TimeSpan.FromMilliseconds(150),
        SoundFeedbackEvent.RecordingStopped => TimeSpan.FromMilliseconds(150),
        _ => TimeSpan.FromMilliseconds(150),
    };

    /// <summary>录屏进行中抑制复制/粘贴/截图提示音，防止录进成片；录屏开始与结束提示音不受抑制。</summary>
    public static bool IsSuppressedDuringRecording(SoundFeedbackEvent ev) => ev switch
    {
        SoundFeedbackEvent.CopyCaptured
            or SoundFeedbackEvent.PasteCompleted
            or SoundFeedbackEvent.ScreenshotCaptured => true,
        SoundFeedbackEvent.RecordingStarted
            or SoundFeedbackEvent.RecordingStopped => false,
        _ => true,
    };

    public static bool CanPlay(SoundFeedbackSettings? settings, SoundFeedbackEvent ev, bool isRecordingSuppressed)
    {
        var resolved = (settings ?? SoundFeedbackSettings.Default).Clamped();
        if (!resolved.IsEnabled) return false;
        if (resolved.Volume <= SoundFeedbackSettings.MinPlayableVolume) return false;
        if (resolved.ChoiceFor(ev).IsNone) return false;
        if (isRecordingSuppressed && IsSuppressedDuringRecording(ev)) return false;
        return true;
    }

    /// <summary>当跨端配置（如 macOS CoreAudio 或不存在的系统音名）在 Windows 上不可解析时，回退到 Windows 默认系统提示音。</summary>
    public static SoundChoice? FallbackChoice(SoundChoice choice, SoundFeedbackEvent ev) => choice.Kind switch
    {
        SoundChoiceKind.CoreAudioSystem => ev.DefaultChoice(),
        SoundChoiceKind.System when !string.Equals(choice.Value, ev.DefaultWindowsSoundName(), StringComparison.OrdinalIgnoreCase) => ev.DefaultChoice(),
        _ => null,
    };
}

/// <summary>每事件独立冷却防刷屏跟踪器（录屏被抑制的事件不消耗冷却槽位，与 macOS 严格一致）。</summary>
public sealed class SoundFeedbackCooldownTracker
{
    private readonly Dictionary<SoundFeedbackEvent, TimeSpan> _lastPlayedAt = new();

    public bool ShouldPlay(SoundFeedbackEvent ev, TimeSpan now, bool isRecordingSuppressed)
    {
        if (isRecordingSuppressed && SoundFeedbackPolicy.IsSuppressedDuringRecording(ev))
        {
            return false;
        }
        if (_lastPlayedAt.TryGetValue(ev, out var previous))
        {
            var elapsed = now - previous;
            if (elapsed >= TimeSpan.Zero && elapsed < SoundFeedbackPolicy.CooldownFor(ev))
            {
                return false;
            }
        }
        _lastPlayedAt[ev] = now;
        return true;
    }

    public void Reset() => _lastPlayedAt.Clear();
}

/// <summary>
/// 无反射手写 JSON 编解码（根键 <c>soundFeedback</c> 与 macOS <c>PersistentSettings.soundFeedback</c> 对齐，写回时保留未知子键）。
/// </summary>
public static class SoundFeedbackCodec
{
    public const string JsonKey = "soundFeedback";

    public static SoundFeedbackSettings Decode(JsonNode? node)
    {
        if (node is not JsonObject obj) return SoundFeedbackSettings.Default;

        var isEnabled = ReadBool(obj, "isEnabled") ?? false;
        var volume = ReadDouble(obj, "volume") ?? SoundFeedbackSettings.DefaultVolume;

        var resolved = new Dictionary<SoundFeedbackEvent, SoundChoice>(SoundFeedbackCatalog.AllEvents.Count);
        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            resolved[ev] = ev.DefaultChoice();
        }

        if (obj["eventSounds"] is JsonObject eventsObj)
        {
            // 先解析别名键，再解析规范键，保证规范 macOS 键优先。
            foreach (var (rawKey, rawChoice) in eventsObj)
            {
                if (!SoundFeedbackCatalog.TryParseEventKey(rawKey, out var ev)) continue;
                if (rawKey == ev.JsonKey()) continue;
                resolved[ev] = DecodeChoice(rawChoice);
            }
            foreach (var (rawKey, rawChoice) in eventsObj)
            {
                if (!SoundFeedbackCatalog.TryParseEventKey(rawKey, out var ev)) continue;
                if (rawKey != ev.JsonKey()) continue;
                resolved[ev] = DecodeChoice(rawChoice);
            }
        }

        return new SoundFeedbackSettings
        {
            IsEnabled = isEnabled,
            Volume = SoundFeedbackSettings.ClampVolume(volume),
            EventSounds = new ReadOnlyDictionary<SoundFeedbackEvent, SoundChoice>(resolved),
        };
    }

    public static SoundChoice DecodeChoice(JsonNode? node)
    {
        if (node is not JsonObject obj) return SoundChoice.None;
        var kind = ReadString(obj, "kind")?.Trim();
        var value = ReadString(obj, "value")?.Trim();
        return kind switch
        {
            "none" => SoundChoice.None,
            "system" => SoundChoice.System(value),
            "coreAudioSystem" => SoundChoice.CoreAudioSystem(value),
            "userSound" => SoundChoice.UserSound(value),
            _ => SoundChoice.None,
        };
    }

    /// <summary>写回 <paramref name="existing"/>（若存在）的克隆，保留未知子键与未知事件键。</summary>
    public static JsonObject Encode(SoundFeedbackSettings? settings, JsonObject? existing = null)
    {
        var clamped = (settings ?? SoundFeedbackSettings.Default).Clamped();
        var node = existing?.DeepClone() as JsonObject ?? new JsonObject();
        node["isEnabled"] = clamped.IsEnabled;
        node["volume"] = clamped.Volume;

        var eventsNode = node["eventSounds"] as JsonObject ?? new JsonObject();
        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            eventsNode[ev.JsonKey()] = EncodeChoice(clamped.ChoiceFor(ev));
        }
        node["eventSounds"] = eventsNode;
        return node;
    }

    public static JsonObject EncodeChoice(SoundChoice choice) => choice.Kind switch
    {
        SoundChoiceKind.System when !string.IsNullOrWhiteSpace(choice.Value) => new JsonObject
        {
            ["kind"] = "system",
            ["value"] = choice.Value.Trim(),
        },
        SoundChoiceKind.CoreAudioSystem when !string.IsNullOrWhiteSpace(choice.Value) => new JsonObject
        {
            ["kind"] = "coreAudioSystem",
            ["value"] = choice.Value.Trim(),
        },
        SoundChoiceKind.UserSound when !string.IsNullOrWhiteSpace(choice.Value) => new JsonObject
        {
            ["kind"] = "userSound",
            ["value"] = choice.Value.Trim(),
        },
        _ => new JsonObject
        {
            ["kind"] = "none",
        },
    };

    private static bool? ReadBool(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out bool result) ? result : null;

    private static string? ReadString(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue(out string? result) ? result : null;

    private static double? ReadDouble(JsonObject node, string key)
    {
        if (node[key] is not JsonValue value) return null;
        if (value.TryGetValue(out double d)) return double.IsFinite(d) ? d : null;
        if (value.TryGetValue(out long l)) return l;
        return null;
    }
}

/// <summary>
/// 纯托管 RIFF/WAVE 校验与 PCM/IEEE-Float 软件音量缩放器（无 COM、无反射，100% Native AOT 且跨平台可单测）。
/// </summary>
public static class WavVolumeScaler
{
    private const ushort FormatPcm = 1;
    private const ushort FormatIeeeFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;
    private const int MinimumHeaderBytes = 44;

    private static readonly byte[] ExtensibleGuidTail =
    [
        0x00, 0x00, 0x10, 0x00,
        0x80, 0x00, 0x00, 0xAA,
        0x00, 0x38, 0x9B, 0x71,
    ];

    public static bool TryScale(ReadOnlySpan<byte> source, double volume, out byte[] scaledWav) =>
        TryPrepareScaledWav(source, volume, out scaledWav, out _);

    /// <summary>
    /// 校验 RIFF/WAVE 结构并按 <paramref name="volume"/>（0.0–1.0）缩放音频采样。
    /// 非法/截断/超限文件返回 false；合法但为压缩编码的 WAV 返回原样副本并设 <paramref name="volumeApplied"/> = false。
    /// </summary>
    public static bool TryPrepareScaledWav(
        ReadOnlySpan<byte> source,
        double volume,
        out byte[] scaledWav,
        out bool volumeApplied)
    {
        scaledWav = Array.Empty<byte>();
        volumeApplied = false;

        if (source.Length < MinimumHeaderBytes || source.Length > SoundFeedbackCatalog.MaxCustomSoundBytes)
        {
            return false;
        }
        if (source[0] != (byte)'R' || source[1] != (byte)'I' || source[2] != (byte)'F' || source[3] != (byte)'F')
        {
            return false;
        }
        if (source[8] != (byte)'W' || source[9] != (byte)'A' || source[10] != (byte)'V' || source[11] != (byte)'E')
        {
            return false;
        }

        var riffDeclaredSize = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4, 4));
        var declaredEnd = (long)riffDeclaredSize + 8L;
        if (riffDeclaredSize < 4 || declaredEnd > source.Length || declaredEnd < MinimumHeaderBytes)
        {
            return false;
        }
        var effectiveEnd = (int)declaredEnd;

        var hasFmt = false;
        ushort formatTag = 0;
        ushort channels = 0;
        uint sampleRate = 0;
        uint avgBytesPerSec = 0;
        ushort blockAlign = 0;
        ushort bitsPerSample = 0;

        var dataOffset = -1;
        var dataLength = 0;

        var offset = 12;
        while (offset + 8 <= effectiveEnd)
        {
            var chunkId0 = source[offset];
            var chunkId1 = source[offset + 1];
            var chunkId2 = source[offset + 2];
            var chunkId3 = source[offset + 3];
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(offset + 4, 4));
            var payloadStart = offset + 8;
            var remaining = (uint)(effectiveEnd - payloadStart);
            if (chunkSize > remaining)
            {
                return false;
            }

            var sizeInt = (int)chunkSize;
            if (chunkId0 == (byte)'f' && chunkId1 == (byte)'m' && chunkId2 == (byte)'t' && chunkId3 == (byte)' ')
            {
                if (sizeInt < 16) return false;
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(payloadStart, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(payloadStart + 2, 2));
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(payloadStart + 4, 4));
                avgBytesPerSec = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(payloadStart + 8, 4));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(payloadStart + 12, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(payloadStart + 14, 2));

                if (channels == 0 || channels > 32 || sampleRate == 0 || avgBytesPerSec == 0 || blockAlign == 0)
                {
                    return false;
                }

                if (formatTag == FormatExtensible && sizeInt >= 40)
                {
                    var subFormat = source.Slice(payloadStart + 24, 16);
                    if (subFormat.Slice(4, 12).SequenceEqual(ExtensibleGuidTail))
                    {
                        var subTag = BinaryPrimitives.ReadUInt32LittleEndian(subFormat.Slice(0, 4));
                        if (subTag == FormatPcm) formatTag = FormatPcm;
                        else if (subTag == FormatIeeeFloat) formatTag = FormatIeeeFloat;
                    }
                }
                if (formatTag == FormatPcm && bitsPerSample == 0)
                {
                    return false;
                }
                if (formatTag == FormatIeeeFloat && bitsPerSample != 32)
                {
                    return false;
                }
                hasFmt = true;
            }
            else if (chunkId0 == (byte)'d' && chunkId1 == (byte)'a' && chunkId2 == (byte)'t' && chunkId3 == (byte)'a')
            {
                if (dataOffset < 0)
                {
                    if (sizeInt == 0) return false;
                    dataOffset = payloadStart;
                    dataLength = sizeInt;
                }
            }

            var nextOffset = (long)payloadStart + chunkSize + (chunkSize & 1U);
            if (nextOffset > effectiveEnd)
            {
                offset = effectiveEnd;
                break;
            }
            offset = (int)nextOffset;
        }

        // RIFF 声明长度内存在无法构成 chunk 头的 1..7 字节残余数据时按损坏文件拒绝。
        if (offset < effectiveEnd || !hasFmt || dataOffset < 0 || dataLength <= 0)
        {
            return false;
        }

        // 所有采样字节长度前置校验必须在 volume == 1.0 快速路径之前完成，避免满音量绕过损坏样本校验。
        if (formatTag == FormatPcm)
        {
            var minSampleBytes = bitsPerSample switch
            {
                8 => 1,
                16 => 2,
                24 => 3,
                32 => 4,
                _ => 0,
            };
            if (minSampleBytes > 0 && dataLength < minSampleBytes)
            {
                return false;
            }
        }
        else if (formatTag == FormatIeeeFloat && bitsPerSample == 32 && dataLength < 4)
        {
            return false;
        }

        var clampedVolume = SoundFeedbackSettings.ClampVolume(volume);
        // 严格按已验证的 RIFF 声明范围切片拷贝，确保传给 PlaySoundW(SND_MEMORY) 的缓冲区与 RIFF 头完全一致。
        var output = source.Slice(0, effectiveEnd).ToArray();

        if (clampedVolume >= 0.9999)
        {
            volumeApplied = true;
            scaledWav = output;
            return true;
        }

        var dataSpan = output.AsSpan(dataOffset, dataLength);
        if (formatTag == FormatPcm)
        {
            switch (bitsPerSample)
            {
                case 8:
                    ScalePcm8(dataSpan, clampedVolume);
                    volumeApplied = true;
                    break;
                case 16:
                    ScalePcm16(dataSpan, clampedVolume);
                    volumeApplied = true;
                    break;
                case 24:
                    ScalePcm24(dataSpan, clampedVolume);
                    volumeApplied = true;
                    break;
                case 32:
                    ScalePcm32(dataSpan, clampedVolume);
                    volumeApplied = true;
                    break;
                default:
                    volumeApplied = false;
                    break;
            }
        }
        else if (formatTag == FormatIeeeFloat && bitsPerSample == 32)
        {
            ScaleFloat32(dataSpan, clampedVolume);
            volumeApplied = true;
        }

        scaledWav = output;
        return true;
    }

    private static void ScalePcm8(Span<byte> data, double volume)
    {
        for (var i = 0; i < data.Length; i++)
        {
            var centered = data[i] - 128;
            var scaled = (int)Math.Round(centered * volume, MidpointRounding.AwayFromZero) + 128;
            data[i] = (byte)Math.Clamp(scaled, 0, 255);
        }
    }

    private static void ScalePcm16(Span<byte> data, double volume)
    {
        var count = data.Length - (data.Length % 2);
        for (var i = 0; i < count; i += 2)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(i, 2));
            var scaled = Math.Round(sample * volume, MidpointRounding.AwayFromZero);
            var clamped = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(data.Slice(i, 2), clamped);
        }
    }

    private static void ScalePcm24(Span<byte> data, double volume)
    {
        var count = data.Length - (data.Length % 3);
        for (var i = 0; i < count; i += 3)
        {
            var raw = data[i] | (data[i + 1] << 8) | (data[i + 2] << 16);
            if ((raw & 0x800000) != 0) raw |= unchecked((int)0xFF000000);
            var scaled = (int)Math.Clamp(Math.Round(raw * volume, MidpointRounding.AwayFromZero), -8388608, 8388607);
            data[i] = (byte)(scaled & 0xFF);
            data[i + 1] = (byte)((scaled >> 8) & 0xFF);
            data[i + 2] = (byte)((scaled >> 16) & 0xFF);
        }
    }

    private static void ScalePcm32(Span<byte> data, double volume)
    {
        var count = data.Length - (data.Length % 4);
        for (var i = 0; i < count; i += 4)
        {
            var sample = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(i, 4));
            var scaled = Math.Round(sample * volume, MidpointRounding.AwayFromZero);
            var clamped = (int)Math.Clamp(scaled, int.MinValue, int.MaxValue);
            BinaryPrimitives.WriteInt32LittleEndian(data.Slice(i, 4), clamped);
        }
    }

    private static void ScaleFloat32(Span<byte> data, double volume)
    {
        var gain = (float)volume;
        var count = data.Length - (data.Length % 4);
        for (var i = 0; i < count; i += 4)
        {
            var sample = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(i, 4));
            var scaled = float.IsFinite(sample) ? Math.Clamp(sample * gain, -1f, 1f) : 0f;
            BinaryPrimitives.WriteSingleLittleEndian(data.Slice(i, 4), scaled);
        }
    }
}
