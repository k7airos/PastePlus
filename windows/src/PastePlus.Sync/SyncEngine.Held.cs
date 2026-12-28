using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PastePlus.Sync;

/// <summary>
/// 今天的流量用完了，文件停在半路：两边各在磁盘上记一份，重开应用也能接着传。
///
/// 只有文件能这样等。截图和文字在发送方的内存里，不为它们占一天内存。
/// </summary>
/// <param name="Device">另一头的设备。</param>
/// <param name="TouchedAt">上一次有进展的时间。</param>
/// <param name="Folder">接收方：临时文件夹的名字。</param>
/// <param name="Received">接收方：已经写好的字节数。</param>
/// <param name="Paths">发送方：原文件在哪里，与清单一一对应。</param>
internal sealed record SyncHeldTransfer(
    SyncClipEvent Event, byte[] Body, string Device, long TouchedAt, string? Folder = null, long? Received = null,
    IReadOnlyList<SyncTimestamp>? Directs = null, bool? IsRequested = null, IReadOnlyList<string>? Paths = null)
{
    [JsonIgnore]
    public string FileName => $"{(Paths is null ? "in" : "out")}-{Event.Id}-{Device}.json";
}

/// <summary>告诉发送的一方：这份内容停在半路，请留着原文件的位置；或者不用再留了。</summary>
internal sealed record SyncHold(SyncTimestamp Id, bool? Over = null) : SyncMessage;

/// <summary>停在半路的内容记在哪里。里面有文件路径和这份内容的钥匙，和其他数据一样放在用户自己的文件夹里。</summary>
internal sealed class SyncHeldStore(string directory)
{
    /// <summary>最多等三天。</summary>
    public const long Lifetime = 3L * 24 * 3600 * 1000;

    private readonly string _directory = Path.Combine(directory, "Held");

    public void Save(SyncHeldTransfer held)
    {
        Directory.CreateDirectory(_directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(_directory, held.FileName);
        // 先写到旁边再换上去，中途断电也不会留下半个文件。
        using (var file = new FileStream(path + ".new", FileMode.Create, FileAccess.Write))
        {
            file.Write(SyncJson.Encode(held, SyncJson.Wire.SyncHeldTransfer));
            file.Flush(flushToDisk: true);
        }
        File.Move(path + ".new", path, overwrite: true);
    }

    public void Remove(SyncHeldTransfer held) => TryDelete(Path.Combine(_directory, held.FileName));

    public void RemoveAll() => SyncFolders.TryDelete(_directory);

    /// <summary>读出来，顺手清掉太久的和读不懂的。</summary>
    public IReadOnlyList<SyncHeldTransfer> Load(long now)
    {
        if (!Directory.Exists(_directory)) return [];
        List<SyncHeldTransfer> found = [];
        foreach (var path in Directory.GetFiles(_directory))
        {
            try
            {
                var held = SyncJson.Decode(File.ReadAllBytes(path), SyncJson.Wire.SyncHeldTransfer);
                if (held.FileName == Path.GetFileName(path) && Math.Abs(now - held.TouchedAt) < Lifetime)
                {
                    found.Add(held);
                    continue;
                }
            }
            catch (Exception error) when (error is SyncException or IOException or UnauthorizedAccessException)
            {
                // 读不懂，和太久的一样清掉。
            }
            TryDelete(path);
        }
        return [.. found.OrderBy(held => held.Event.Id)];
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 正被别的程序打开。过了三天会再清一次。
        }
    }
}

public sealed partial class SyncEngine
{
    /// <summary>发送方为某一台设备留着的一份。</summary>
    private sealed record Kept(SyncHeldTransfer Held, SyncOutgoingStore.Entry Entry);

    private readonly List<Kept> _kept = [];
    private SyncHeldStore? _heldStore;
    /// <summary>流量用完那一刻的用量。</summary>
    private long? _exhaustedAt;
    /// <summary>流量刚恢复，正等着轮到本机。</summary>
    private bool _isSpreading;

    private SyncHeldStore HeldStore => _heldStore ??= new SyncHeldStore(Configuration.Directory);

    // MARK: 停在半路：发送方

    private void Receive(SyncHold hold, string device)
    {
        if (hold.Over == true)
        {
            ReleaseKept(hold.Id, device);
            return;
        }
        var entry = _outgoing.Find(hold.Id) ?? _deliveries.GetValueOrDefault(hold.Id)?.Entry ?? _kept.Find(item => item.Held.Event.Id == hold.Id)?.Entry;
        if (entry is not { IsResumable: true } || entry.Blobs[0].Manifest is not { } manifest) return;
        var held = new SyncHeldTransfer(entry.Event, entry.Body, device, SyncClock.WallMillis, Paths: manifest.Locations);
        _kept.RemoveAll(item => item.Held.Event.Id == hold.Id && item.Held.Device == device);
        _kept.Add(new Kept(held, entry));
        Save(held);
        PauseDelivery(hold.Id, device);
    }

    private void ReleaseKept(SyncTimestamp id, string device)
    {
        foreach (var item in _kept.Where(item => item.Held.Event.Id == id && item.Held.Device == device).ToList())
        {
            _kept.Remove(item);
            Forget(item.Held);
        }
    }

    private SyncOutgoingBlob? KeptBlob(string id) => _kept.SelectMany(item => item.Entry.Blobs).FirstOrDefault(blob => blob.Reference.Id == id);

    private void Save(SyncHeldTransfer held) => _files.Post(() => TrySave(held));

    private void TrySave(SyncHeldTransfer held)
    {
        try
        {
            HeldStore.Save(held);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log($"cannot keep a paused transfer: {error.Message}");
        }
    }

    private void Forget(SyncHeldTransfer held) => _files.Post(() => HeldStore.Remove(held));

    /// <summary>上次停在半路的。发送方接着留着原文件的位置，接收方等连上以后接着收。</summary>
    private void RestoreHeld()
    {
        foreach (var held in _files.Invoke(() => HeldStore.Load(SyncClock.WallMillis)))
        {
            if (Record(held.Device) is null || !(held.Paths is { } paths ? RestoreKept(held, paths) : Restore(held)))
            {
                Log("a paused transfer could not be picked up again");
                Forget(held);
            }
        }
    }

    private bool RestoreKept(SyncHeldTransfer held, IReadOnlyList<string> paths)
    {
        if (held.Event.Representations.FirstOrDefault(item => item.Blob is not null) is not { Blob: { IsValid: true } blob, Files: { } items }
            || items.Count == 0 || items.Count != paths.Count) return false;
        if (_kept.Exists(item => item.Held.FileName == held.FileName)) return true;
        _kept.Add(new Kept(held, new SyncOutgoingStore.Entry(
            held.Event, held.Body, SyncClock.Now, [new SyncOutgoingBlob(blob, Data: null, new SyncFileManifest(items, paths))], [])));
        return true;
    }

    private void ExpireKept()
    {
        var now = SyncClock.WallMillis;
        foreach (var item in _kept.Where(item => Math.Abs(now - item.Held.TouchedAt) > SyncHeldStore.Lifetime).ToList()) ReleaseKept(item.Held.Event.Id, item.Held.Device);
    }

    // MARK: 停在半路：接收方

    /// <summary>流量用完了。今天的用完，文件停在这里，恢复后接着传；其他情况等也没有用。</summary>
    private void StopRelayedTransfers(string id, bool canResume)
    {
        foreach (var transfer in _transfers.Values.Where(item => item.PeerId == id && item is { Link: null, Jobs.Count: > 0, IsSmall: false }).ToList())
        {
            if (canResume && transfer.CanHold) Hold(transfer); else End(transfer, SyncTransferPhase.Failed, SyncError.RelayQuota);
        }
    }

    private void Hold(SyncTransfer transfer)
    {
        // 收到了一些才重新计时，免得一直没有进展还没完没了地等。
        if (transfer.Held?.Received != transfer.Arrived)
        {
            Log($"today's data is used up, holding at {transfer.Arrived} of {transfer.Draft.TransferSize} bytes");
            Keep(transfer);
        }
        Pause(transfer);
    }

    private void Pause(SyncTransfer transfer)
    {
        transfer.Fallback?.Cancel();
        transfer.WaitingSince = null;
        Report(transfer, SyncTransferPhase.Paused);
        TellHold(transfer);
    }

    /// <summary>请发送的一方留着原文件的位置。</summary>
    private void TellHold(SyncTransfer transfer, bool isOver = false)
    {
        if (_peers.GetValueOrDefault(transfer.PeerId)?.Main is not { } link) return;
        foreach (var id in transfer.Directs.Append(transfer.Event.Id).Distinct()) Send(new SyncHold(id, isOver ? true : null), link);
    }

    /// <summary>在磁盘上记下收到了哪里。</summary>
    private void Keep(SyncTransfer transfer)
    {
        if (transfer.Jobs.Count == 0) return;
        var sink = transfer.Jobs[0].Sink;
        var held = new SyncHeldTransfer(
            transfer.Event, transfer.Body, transfer.PeerId, SyncClock.WallMillis, transfer.Folder, transfer.Arrived, [.. transfer.Directs], transfer.IsRequested);
        transfer.Held = held;
        // 排在前面的几块都写完了，写到哪里以磁盘上的为准。
        _files.Post(() => TrySave(held with { Received = sink.Settle() }));
    }

    /// <summary>退出应用或关掉同步：写好的留着，下次接着收。</summary>
    private void Suspend(SyncTransfer transfer)
    {
        if (transfer.IsOver) return;
        Keep(transfer);
        transfer.IsOver = true;
        transfer.Fallback?.Cancel();
        _transfers.Remove(transfer.Event.Id);
        var jobs = transfer.Jobs;
        _files.Post(() =>
        {
            foreach (var job in jobs) job.Sink.Suspend();
        });
        Report(transfer, SyncTransferPhase.Cancelled);
    }

    /// <summary>上次停在半路的，重开以后接着等。</summary>
    private bool Restore(SyncHeldTransfer held)
    {
        if (_transfers.ContainsKey(held.Event.Id)) return true;
        if (held is not { Folder: { } folder, Received: >= 0 and var received } || !FolderName().IsMatch(folder)
            || SyncClipDraft.Read(held.Event, held.Body) is not { Kind: SyncClipKind.Files, Parts: [{ Blob: { } blob, Files: { } items } part] } draft
            || received >= blob.Size) return false;
        var chunks = received / SyncProtocol.ChunkSize;
        SyncFileReceiver receiver;
        try
        {
            receiver = _files.Invoke(() => Receiver(items, folder, chunks * SyncProtocol.ChunkSize));
        }
        catch (Exception error) when (error is SyncException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        var transfer = new SyncTransfer(held.Event, draft, held.Device, OriginOf(held.Event), held.IsRequested ?? false)
        {
            Body = held.Body, Folder = folder, Held = held, NextArrival = chunks, Arrived = chunks * SyncProtocol.ChunkSize,
            Jobs = [new SyncTransfer.PendingBlob(blob, part, new SyncTransferSink(receiver))],
        };
        transfer.Directs.AddRange(held.Directs ?? []);
        transfer.Status = transfer.Status with { IsDirect = transfer.Directs.Count > 0, Completed = transfer.Arrived };
        _transfers[held.Event.Id] = transfer;
        Report(transfer, SyncTransferPhase.Paused);
        return true;
    }

    /// <summary>有结果了，磁盘上不用再记着，发送的一方也不用再留着。</summary>
    private void LetGo(SyncTransfer transfer)
    {
        if (transfer.Held is not { } held) return;
        transfer.Held = null;
        Forget(held);
        TellHold(transfer, isOver: true);
    }

    [GeneratedRegex("^[0-9a-f-]+$")]
    private static partial Regex FolderName();

    // MARK: 流量恢复

    /// <summary>流量用完或恢复都会走到这里。新的一天开始时大家同时恢复，各自随机晚几分钟，免得一起挤上去。</summary>
    private void ReviewQuota()
    {
        if (_relay.State != SyncRelayState.Online) return;
        if (_relay.Exhaustion == SyncRelayExhaustion.Day)
        {
            _exhaustedAt = _relay.Usage.Day;
            return;
        }
        if (_exhaustedAt is not { } used) return;
        _exhaustedAt = null;
        var isNewDay = _relay.Usage.Day < used;
        _isSpreading = true;
        Queue.PostDelayed(isNewDay ? Random.Shared.NextDouble() * Configuration.Timing.QuotaSpread : 0, () =>
        {
            _isSpreading = false;
            foreach (var id in _transfers.Values.Select(item => item.PeerId).Distinct().ToList()) ResumeTransfers(id);
        });
    }

    /// <summary>经过服务器连着，而今天的流量用完了，或者刚恢复、还没轮到本机。</summary>
    private bool WaitsForQuota(SyncLink link) => link.IsRelayed && (_relay.Exhaustion == SyncRelayExhaustion.Day || _isSpreading);

    /// <summary>今天剩下的流量传不完这么多，但明天可以接着传。</summary>
    private bool ExceedsToday(long size, string device) =>
        _peers.GetValueOrDefault(device)?.Main is { IsRelayed: true } && _relay.Usage is { DayLimit: > 0 } usage
        && size > Math.Max(usage.DayLimit - usage.Day, 0) && (usage.MonthLimit == 0 || usage.MonthLimit - usage.Month >= size);
}
