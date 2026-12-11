using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using PastePlus.Core.Models;
using PastePlus.Core.Platform;
using PastePlus.Core.Records;
using PastePlus.Core.Services;
using PastePlus.Core.Settings;
using PastePlus.Core.Storage;

namespace PastePlus.Tests;

public sealed class SoundFeedbackTests
{
    [Fact]
    public void DefaultsAreOptInOffWithHalfVolumeAndFiveWindowsChoices()
    {
        var defaults = SoundFeedbackSettings.Default;

        Assert.False(defaults.IsEnabled);
        Assert.Equal(0.5, defaults.Volume);
        Assert.False(defaults.HasCustomEventSounds);
        Assert.Equal(5, SoundFeedbackCatalog.AllEvents.Count);
        foreach (var ev in SoundFeedbackCatalog.AllEvents)
        {
            var choice = defaults.ChoiceFor(ev);
            Assert.Equal(SoundChoiceKind.System, choice.Kind);
            Assert.False(string.IsNullOrWhiteSpace(choice.Value));
            Assert.True(defaults.IsEventEnabled(ev));
        }

        Assert.Equal(0.0, (defaults with { Volume = -0.3 }).Clamped().Volume);
        Assert.Equal(1.0, (defaults with { Volume = 1.8 }).Clamped().Volume);
        Assert.Equal(0.5, (defaults with { Volume = double.NaN }).Clamped().Volume);
        Assert.Equal(0.5, (defaults with { Volume = double.PositiveInfinity }).Clamped().Volume);
    }

    [Fact]
    public void ChoiceCodecRoundTripsAndFallsBackUnknownKindsToNone()
    {
        SoundChoice[] choices =
        [
            SoundChoice.None,
            SoundChoice.System("Windows Balloon"),
            SoundChoice.CoreAudioSystem("Screen Capture.aif"),
            SoundChoice.UserSound(@"C:\Sounds\custom.wav"),
        ];

        foreach (var choice in choices)
        {
            var encoded = SoundFeedbackCodec.EncodeChoice(choice);
            var decoded = SoundFeedbackCodec.DecodeChoice(encoded);
            Assert.Equal(choice, decoded);
        }

        var unknownKind = JsonNode.Parse("""{"kind":"futureSynth","value":"laser"}""");
        Assert.Equal(SoundChoice.None, SoundFeedbackCodec.DecodeChoice(unknownKind));

        var emptyValue = JsonNode.Parse("""{"kind":"system","value":"   "}""");
        Assert.Equal(SoundChoice.None, SoundFeedbackCodec.DecodeChoice(emptyValue));
    }

    [Fact]
    public void CodecRoundTripsCanonicalMacKeysAndPreservesUnknownKeys()
    {
        var rawJson = """
        {
          "schemaVersion": 1,
          "soundFeedback": {
            "isEnabled": true,
            "volume": 2.5,
            "futureMacSoundKey": "keep-me",
            "eventSounds": {
              "clipboardCopy": { "kind": "system", "value": "Tink" },
              "clipboardPaste": { "kind": "none" },
              "screenshotComplete": { "kind": "coreAudioSystem", "value": "Screen Capture.aif" },
              "recordingStart": { "kind": "userSound", "value": "C:\\Audio\\start.wav" },
              "futureEvent": { "kind": "system", "value": "Ping" }
            }
          }
        }
        """;

        var original = SettingsCodec.Parse(Encoding.UTF8.GetBytes(rawJson));
        var decoded = SettingsCodec.Decode(original);

        Assert.True(decoded.SoundFeedback.IsEnabled);
        Assert.Equal(1.0, decoded.SoundFeedback.Volume);
        Assert.Equal(SoundChoice.System("Tink"), decoded.SoundFeedback.ChoiceFor(SoundFeedbackEvent.CopyCaptured));
        Assert.Equal(SoundChoice.None, decoded.SoundFeedback.ChoiceFor(SoundFeedbackEvent.PasteCompleted));
        Assert.Equal(SoundChoice.CoreAudioSystem("Screen Capture.aif"), decoded.SoundFeedback.ChoiceFor(SoundFeedbackEvent.ScreenshotCaptured));
        Assert.Equal(SoundChoice.UserSound(@"C:\Audio\start.wav"), decoded.SoundFeedback.ChoiceFor(SoundFeedbackEvent.RecordingStarted));
        // Missing recordingStop backfills default
        Assert.Equal(SoundFeedbackEvent.RecordingStopped.DefaultChoice(), decoded.SoundFeedback.ChoiceFor(SoundFeedbackEvent.RecordingStopped));

        var updated = decoded with
        {
            SoundFeedback = decoded.SoundFeedback.WithChoice(SoundFeedbackEvent.RecordingStopped, SoundChoice.System("Windows Ding")) with
            {
                Volume = 0.75,
            },
        };
        var saved = SettingsCodec.Parse(SettingsCodec.Encode(updated, original));
        var soundNode = Assert.IsType<JsonObject>(saved[SoundFeedbackCodec.JsonKey]);
        Assert.True(soundNode["isEnabled"]!.GetValue<bool>());
        Assert.Equal(0.75, soundNode["volume"]!.GetValue<double>());
        Assert.Equal("keep-me", soundNode["futureMacSoundKey"]!.GetValue<string>());

        var eventsNode = Assert.IsType<JsonObject>(soundNode["eventSounds"]);
        Assert.NotNull(eventsNode["clipboardCopy"]);
        Assert.NotNull(eventsNode["clipboardPaste"]);
        Assert.NotNull(eventsNode["screenshotComplete"]);
        Assert.NotNull(eventsNode["recordingStart"]);
        Assert.NotNull(eventsNode["recordingStop"]);
        Assert.Equal("Ping", eventsNode["futureEvent"]!["value"]!.GetValue<string>());

        var roundTripped = SettingsCodec.Decode(saved);
        Assert.Equal(updated.SoundFeedback, roundTripped.SoundFeedback);
    }

    [Fact]
    public void MissingOrMalformedSoundFeedbackFallsBackSafelyToDefaults()
    {
        var missing = SettingsCodec.Decode(SettingsCodec.Parse("{}"u8.ToArray()));
        Assert.Equal(SoundFeedbackSettings.Default, missing.SoundFeedback);

        var malformed = SettingsCodec.Decode(SettingsCodec.Parse(
            """{"soundFeedback":{"isEnabled":"yes","volume":"loud","eventSounds":"broken"}}"""u8.ToArray()));
        Assert.Equal(SoundFeedbackSettings.Default, malformed.SoundFeedback);
    }

    [Fact]
    public void CooldownAndRecordingSuppressionMatchMacSemantics()
    {
        var tracker = new SoundFeedbackCooldownTracker();

        // Copy has 250ms cooldown; paste has 150ms cooldown and does not block/get blocked by copy.
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.CopyCaptured, TimeSpan.FromSeconds(10.00), isRecordingSuppressed: false));
        Assert.False(tracker.ShouldPlay(SoundFeedbackEvent.CopyCaptured, TimeSpan.FromSeconds(10.24), isRecordingSuppressed: false));
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.PasteCompleted, TimeSpan.FromSeconds(10.05), isRecordingSuppressed: false));
        Assert.False(tracker.ShouldPlay(SoundFeedbackEvent.PasteCompleted, TimeSpan.FromSeconds(10.19), isRecordingSuppressed: false));
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.PasteCompleted, TimeSpan.FromSeconds(10.21), isRecordingSuppressed: false));
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.CopyCaptured, TimeSpan.FromSeconds(10.25), isRecordingSuppressed: false));

        // During recording: copy/paste/screenshot are suppressed; recordingStart & recordingStop remain allowed.
        Assert.False(tracker.ShouldPlay(SoundFeedbackEvent.CopyCaptured, TimeSpan.FromSeconds(20.00), isRecordingSuppressed: true));
        Assert.False(tracker.ShouldPlay(SoundFeedbackEvent.PasteCompleted, TimeSpan.FromSeconds(20.00), isRecordingSuppressed: true));
        Assert.False(tracker.ShouldPlay(SoundFeedbackEvent.ScreenshotCaptured, TimeSpan.FromSeconds(20.00), isRecordingSuppressed: true));
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.RecordingStarted, TimeSpan.FromSeconds(20.00), isRecordingSuppressed: true));
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.RecordingStopped, TimeSpan.FromSeconds(20.00), isRecordingSuppressed: true));

        // Suppressed events must NOT consume their cooldown slot.
        Assert.True(tracker.ShouldPlay(SoundFeedbackEvent.ScreenshotCaptured, TimeSpan.FromSeconds(20.01), isRecordingSuppressed: false));
    }

    [Fact]
    public void PolicyCanPlayAndFallbackChoiceBehavePredictably()
    {
        Assert.False(SoundFeedbackPolicy.CanPlay(SoundFeedbackSettings.Default, SoundFeedbackEvent.CopyCaptured, isRecordingSuppressed: false));

        var enabled = SoundFeedbackSettings.Default with { IsEnabled = true, Volume = 0.6 };
        Assert.True(SoundFeedbackPolicy.CanPlay(enabled, SoundFeedbackEvent.CopyCaptured, isRecordingSuppressed: false));
        Assert.False(SoundFeedbackPolicy.CanPlay(enabled, SoundFeedbackEvent.CopyCaptured, isRecordingSuppressed: true));
        Assert.True(SoundFeedbackPolicy.CanPlay(enabled, SoundFeedbackEvent.RecordingStarted, isRecordingSuppressed: true));
        Assert.False(SoundFeedbackPolicy.CanPlay(enabled with { Volume = 0.0 }, SoundFeedbackEvent.CopyCaptured, isRecordingSuppressed: false));
        Assert.False(SoundFeedbackPolicy.CanPlay(enabled.WithChoice(SoundFeedbackEvent.CopyCaptured, SoundChoice.None), SoundFeedbackEvent.CopyCaptured, isRecordingSuppressed: false));

        Assert.Equal(
            SoundFeedbackEvent.ScreenshotCaptured.DefaultChoice(),
            SoundFeedbackPolicy.FallbackChoice(SoundChoice.CoreAudioSystem("Screen Capture.aif"), SoundFeedbackEvent.ScreenshotCaptured));
        Assert.Equal(
            SoundFeedbackEvent.CopyCaptured.DefaultChoice(),
            SoundFeedbackPolicy.FallbackChoice(SoundChoice.System("Tink"), SoundFeedbackEvent.CopyCaptured));
        Assert.Null(SoundFeedbackPolicy.FallbackChoice(SoundChoice.None, SoundFeedbackEvent.CopyCaptured));
        Assert.Null(SoundFeedbackPolicy.FallbackChoice(SoundChoice.UserSound(@"C:\a.wav"), SoundFeedbackEvent.CopyCaptured));
    }

    [Fact]
    public void WavVolumeScalerScalesPcm16Pcm8AndFloat32Accurately()
    {
        var pcm16 = BuildPcm16Wav([1000, -1000, short.MaxValue, short.MinValue], includeOddJunkChunk: true);

        Assert.True(WavVolumeScaler.TryPrepareScaledWav(pcm16, 0.5, out var half, out var appliedHalf));
        Assert.True(appliedHalf);
        Assert.Equal([500, -500, 16384, -16384], ReadPcm16Samples(half, 4));

        Assert.True(WavVolumeScaler.TryPrepareScaledWav(pcm16, 0.0, out var muted, out var appliedZero));
        Assert.True(appliedZero);
        Assert.Equal([0, 0, 0, 0], ReadPcm16Samples(muted, 4));

        Assert.True(WavVolumeScaler.TryPrepareScaledWav(pcm16, 1.0, out var full, out var appliedFull));
        Assert.True(appliedFull);
        Assert.Equal([1000, -1000, short.MaxValue, short.MinValue], ReadPcm16Samples(full, 4));

        // 8-bit unsigned PCM centered at 128
        var pcm8 = BuildRawWav(formatTag: 1, channels: 1, sampleRate: 22050, bitsPerSample: 8, data: [128, 228, 28]);
        Assert.True(WavVolumeScaler.TryScale(pcm8, 0.5, out var scaled8));
        Assert.Equal(128, scaled8[^3]);
        Assert.Equal(178, scaled8[^2]);
        Assert.Equal(78, scaled8[^1]);

        // 32-bit IEEE float
        var floatData = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(floatData.AsSpan(0, 4), 0.8f);
        BinaryPrimitives.WriteSingleLittleEndian(floatData.AsSpan(4, 4), -0.4f);
        var floatWav = BuildRawWav(formatTag: 3, channels: 1, sampleRate: 44100, bitsPerSample: 32, data: floatData);
        Assert.True(WavVolumeScaler.TryScale(floatWav, 0.5, out var scaledFloat));
        Assert.Equal(0.4f, BinaryPrimitives.ReadSingleLittleEndian(scaledFloat.AsSpan(scaledFloat.Length - 8, 4)), precision: 5);
        Assert.Equal(-0.2f, BinaryPrimitives.ReadSingleLittleEndian(scaledFloat.AsSpan(scaledFloat.Length - 4, 4)), precision: 5);
    }

    [Fact]
    public void WavVolumeScalerRejectsMalformedAndTruncatedHeadersAndKeepsCompressedValidWav()
    {
        Assert.False(WavVolumeScaler.TryScale(ReadOnlySpan<byte>.Empty, 0.5, out _));
        Assert.False(WavVolumeScaler.TryScale(new byte[20], 0.5, out _));

        var badMagic = BuildPcm16Wav([100, 200]);
        badMagic[0] = (byte)'X';
        Assert.False(WavVolumeScaler.TryScale(badMagic, 0.5, out _));

        var badWave = BuildPcm16Wav([100, 200]);
        badWave[8] = (byte)'X';
        Assert.False(WavVolumeScaler.TryScale(badWave, 0.5, out _));

        // Overflow chunk size in data header
        var overflowChunk = BuildPcm16Wav([100, 200]);
        BinaryPrimitives.WriteUInt32LittleEndian(overflowChunk.AsSpan(40, 4), uint.MaxValue);
        Assert.False(WavVolumeScaler.TryScale(overflowChunk, 0.5, out _));

        // Zero channels
        var zeroChannels = BuildRawWav(formatTag: 1, channels: 0, sampleRate: 44100, bitsPerSample: 16, data: [1, 0, 2, 0]);
        Assert.False(WavVolumeScaler.TryScale(zeroChannels, 0.5, out _));

        // Valid compressed WAV (ADPCM = 2): returns true with volumeApplied = false
        var adpcm = BuildRawWav(formatTag: 2, channels: 1, sampleRate: 22050, bitsPerSample: 4, data: [0x12, 0x34, 0x56, 0x78]);
        Assert.True(WavVolumeScaler.TryPrepareScaledWav(adpcm, 0.5, out var adpcmCopy, out var applied));
        Assert.False(applied);
        Assert.Equal(adpcm, adpcmCopy);
    }

    [Fact]
    public async Task HistoryServiceFiresRecordCapturedOnlyForExternalCapturesAndPasteCompletedOnlyWhenPasted()
    {
        using var dir = new TestData.TempDirectory();
        var images = new ImageFileStore(dir.File("Images"));
        using var store = HistoryStore.Open(dir.File("database.sqlite3"), images);
        var settings = new SettingsService(store);
        var clipboard = new StubClipboard();
        var pasteTarget = new StubPasteTarget();
        await using var service = new HistoryService(store, images, settings, clipboard, new StubForeground(), pasteTarget);

        var captured = new List<ClipboardRecord>();
        var pasted = new List<ClipboardRecord>();
        service.RecordCaptured += (_, rec) => captured.Add(rec);
        service.PasteCompleted += (_, rec) => pasted.Add(rec);

        // 1. External capture fires RecordCaptured
        clipboard.Next = new ClipboardPayload.Text("external copy");
        await service.IngestCurrentAsync(new SourceApp("Notepad", null));
        Assert.Single(captured);

        // 2. Self-writes (CopyTextAsync / CopyImageAsync / IngestImageAsync) do NOT fire RecordCaptured
        await service.CopyTextAsync("self text");
        await service.CopyImageAsync(TestData.Png(10, 10));
        await service.IngestImageAsync(TestData.Png(12, 12));
        Assert.Single(captured);

        // 3. Paused monitoring does NOT fire RecordCaptured
        settings.Update(s => s with { IsMonitoringPaused = true });
        clipboard.Next = new ClipboardPayload.Text("ignored while paused");
        await service.IngestCurrentAsync(new SourceApp("Notepad", null));
        Assert.Single(captured);

        // 4. PasteAsync fires PasteCompleted only when outcome is Pasted
        var record = captured[0];
        pasteTarget.NextOutcome = PasteOutcome.CopiedOnly;
        Assert.Equal(PasteOutcome.CopiedOnly, await service.PasteAsync(record, new WindowHandle(100)));
        Assert.Empty(pasted);

        Assert.Equal(PasteOutcome.CopiedOnly, await service.PasteAsync(record, new WindowHandle(0)));
        Assert.Empty(pasted);

        pasteTarget.NextOutcome = PasteOutcome.Pasted;
        Assert.Equal(PasteOutcome.Pasted, await service.PasteAsync(record, new WindowHandle(100)));
        Assert.Single(pasted);
        Assert.Equal(record.Id, pasted[0].Id);
    }

    [Fact]
    public void FeatureBadgeCatalogRegistersSoundFeedbackInGeneralBasicSection()
    {
        var badge = Assert.Single(FeatureBadgeCatalog.All, item => item.Id == FeatureBadgeCatalog.SoundFeedbackId);
        Assert.Equal("sound_feedback", badge.Id);
        Assert.Equal("general", badge.SectionKey);
        Assert.False(badge.IsAdvanced);
        Assert.Equal("0.19.0", badge.IntroducedVersion);
    }

    [Fact]
    public void SafeSystemSoundNameRejectsPathTraversal()
    {
        Assert.True(SoundFeedbackCatalog.IsSafeSystemSoundName("Windows Balloon"));
        Assert.False(SoundFeedbackCatalog.IsSafeSystemSoundName(""));
        Assert.False(SoundFeedbackCatalog.IsSafeSystemSoundName("."));
        Assert.False(SoundFeedbackCatalog.IsSafeSystemSoundName(".."));
        Assert.False(SoundFeedbackCatalog.IsSafeSystemSoundName(@"..\System32\cmd"));
        Assert.False(SoundFeedbackCatalog.IsSafeSystemSoundName("../evil"));
        Assert.False(SoundFeedbackCatalog.IsSafeSystemSoundName(@"C:\Windows\Media\ding.wav"));
    }

    [Fact]
    public void WavVolumeScalerRejectsForgedRiffLengthTrailingGarbageAndInvalidFmt()
    {
        // 1. 伪造 RIFF 声明长度大于实际缓冲区：必须拒绝，防止 PlaySoundW(SND_MEMORY) 越界读堆。
        var forged = BuildPcm16Wav([1000, -1000, 2000, -2000]);
        BinaryPrimitives.WriteUInt32LittleEndian(forged.AsSpan(4, 4), 0x7FFF_FFFFu);
        Assert.False(WavVolumeScaler.TryPrepareScaledWav(forged, 1.0, out _, out _));
        Assert.False(WavVolumeScaler.TryPrepareScaledWav(forged, 0.5, out _, out _));

        // 2. RIFF 声明长度内含 1..7 字节残余不完整 chunk 头：必须拒绝。
        var valid = BuildPcm16Wav([1000, -1000]);
        var withStrayHeader = new byte[valid.Length + 4];
        valid.CopyTo(withStrayHeader, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(withStrayHeader.AsSpan(4, 4), (uint)(withStrayHeader.Length - 8));
        Assert.False(WavVolumeScaler.TryPrepareScaledWav(withStrayHeader, 0.5, out _, out _));

        // 3. 缓冲区末尾有 RIFF 声明外的附加字节时严格按声明长度切片输出。
        var withTrailingExtra = new byte[valid.Length + 16];
        valid.CopyTo(withTrailingExtra, 0);
        Assert.True(WavVolumeScaler.TryPrepareScaledWav(withTrailingExtra, 1.0, out var trimmed, out _));
        Assert.Equal(valid.Length, trimmed.Length);

        // 4. volume == 1.0 时同样执行 PCM16 dataLength >= 2 校验，不允许绕过。
        var tooShortPcm16 = BuildRawWav(formatTag: 1, channels: 1, sampleRate: 44100, bitsPerSample: 16, data: [0x7F]);
        Assert.False(WavVolumeScaler.TryPrepareScaledWav(tooShortPcm16, 1.0, out _, out _));

        // 5. nBlockAlign == 0 或 PCM bitsPerSample == 0 拒绝。
        var zeroBlockAlign = BuildPcm16Wav([1000, -1000]);
        BinaryPrimitives.WriteUInt16LittleEndian(zeroBlockAlign.AsSpan(32, 2), 0);
        Assert.False(WavVolumeScaler.TryPrepareScaledWav(zeroBlockAlign, 0.5, out _, out _));

        var zeroBits = BuildPcm16Wav([1000, -1000]);
        BinaryPrimitives.WriteUInt16LittleEndian(zeroBits.AsSpan(34, 2), 0);
        Assert.False(WavVolumeScaler.TryPrepareScaledWav(zeroBits, 0.5, out _, out _));

        // 6. 存在多个 data chunk 时只缩放首个 data chunk（对齐 winmm 播放行为）。
        var first = BuildPcm16Wav([2000, -2000]);
        using var multiData = new MemoryStream();
        multiData.Write(first);
        multiData.Write("data"u8);
        multiData.Write(BitConverter.GetBytes(4u));
        multiData.Write(BitConverter.GetBytes((short)10000));
        multiData.Write(BitConverter.GetBytes((short)-10000));
        var multiBytes = multiData.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(multiBytes.AsSpan(4, 4), (uint)(multiBytes.Length - 8));
        Assert.True(WavVolumeScaler.TryPrepareScaledWav(multiBytes, 0.5, out var scaledMulti, out var applied));
        Assert.True(applied);
        // 首个 data chunk（偏移 44..47）应减半为 1000 / -1000，第二个 data chunk（末尾 4B）保持原样 10000 / -10000。
        Assert.Equal((short)1000, BinaryPrimitives.ReadInt16LittleEndian(scaledMulti.AsSpan(44, 2)));
        Assert.Equal((short)-1000, BinaryPrimitives.ReadInt16LittleEndian(scaledMulti.AsSpan(46, 2)));
        Assert.Equal((short)10000, BinaryPrimitives.ReadInt16LittleEndian(scaledMulti.AsSpan(scaledMulti.Length - 4, 2)));
        Assert.Equal((short)-10000, BinaryPrimitives.ReadInt16LittleEndian(scaledMulti.AsSpan(scaledMulti.Length - 2, 2)));
    }

    private static byte[] BuildPcm16Wav(short[] samples, bool includeOddJunkChunk = false)
    {
        var dataBytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(dataBytes.AsSpan(i * 2, 2), samples[i]);
        }
        return BuildRawWav(formatTag: 1, channels: 1, sampleRate: 44100, bitsPerSample: 16, data: dataBytes, includeOddJunkChunk: includeOddJunkChunk);
    }

    private static byte[] BuildRawWav(
        ushort formatTag,
        ushort channels,
        uint sampleRate,
        ushort bitsPerSample,
        byte[] data,
        bool includeOddJunkChunk = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        writer.Write("RIFF"u8);
        writer.Write(0u); // placeholder
        writer.Write("WAVE"u8);

        if (includeOddJunkChunk)
        {
            writer.Write("JUNK"u8);
            writer.Write(3u);
            writer.Write((byte)1);
            writer.Write((byte)2);
            writer.Write((byte)3);
            writer.Write((byte)0); // RIFF odd-size pad byte
        }

        writer.Write("fmt "u8);
        writer.Write(16u);
        writer.Write(formatTag);
        writer.Write(channels);
        writer.Write(sampleRate);
        var blockAlign = (ushort)Math.Max(1, channels * Math.Max(1, bitsPerSample / 8));
        writer.Write(sampleRate * blockAlign);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);

        writer.Write("data"u8);
        writer.Write((uint)data.Length);
        writer.Write(data);

        writer.Flush();
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), (uint)(bytes.Length - 8));
        return bytes;
    }

    private static short[] ReadPcm16Samples(byte[] wav, int count)
    {
        var start = wav.Length - count * 2;
        var result = new short[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(start + i * 2, 2));
        }
        return result;
    }

    private sealed class StubClipboard : IClipboard
    {
        public ClipboardPayload? Next { get; set; }
        public event EventHandler? Changed { add { } remove { } }
        public Task<ClipboardPayload?> ReadAsync(ClipboardHistoryLimits limits) => Task.FromResult(Next);
        public void WriteText(string text) => Next = null;
        public Task WriteImageAsync(byte[] png) { Next = null; return Task.CompletedTask; }
    }

    private sealed class StubForeground : IForegroundApp
    {
        public SourceApp? Current() => null;
    }

    private sealed class StubPasteTarget : IPasteTarget
    {
        public PasteOutcome NextOutcome { get; set; } = PasteOutcome.Pasted;
        public WindowHandle CaptureForeground() => new(1);
        public Task<PasteOutcome> PasteIntoAsync(WindowHandle target) => Task.FromResult(NextOutcome);
    }
}
