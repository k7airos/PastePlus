using PastePlus.Core.Presentation;

namespace PastePlus.Tests;

public class CaptureFastExportTests
{
    [Fact]
    public void SetOpaqueAlphaInPlaceSetsEveryAlphaByteWithoutChangingRgb()
    {
        var pixels = new byte[]
        {
            10, 20, 30, 0,
            40, 50, 60, 128,
            70, 80, 90, 255,
        };

        CaptureExportLayout.SetOpaqueAlphaInPlace(pixels);

        Assert.Equal(new byte[]
        {
            10, 20, 30, 255,
            40, 50, 60, 255,
            70, 80, 90, 255,
        }, pixels);
    }

    [Fact]
    public void SetOpaqueAlphaInPlaceRejectsInvalidBufferLength()
    {
        Assert.Throws<ArgumentException>(() => CaptureExportLayout.SetOpaqueAlphaInPlace([1, 2, 3]));
    }

    [Fact]
    public void UnpremultiplyBgraInPlaceFastPathsOpaqueAndConvertsTranslucentPixels()
    {
        var opaque = new byte[]
        {
            12, 34, 56, 255,
            98, 76, 54, 255,
        };
        Assert.True(CaptureExportLayout.UnpremultiplyBgraInPlace(opaque));
        Assert.Equal(new byte[] { 12, 34, 56, 255, 98, 76, 54, 255 }, opaque);

        // Premultiplied pixels:
        // [0]: alpha=0 with stale RGB -> cleared to 0
        // [1]: alpha=128 (~50%), premul (64, 32, 128) -> straight (128, 64, 255)
        // [2]: alpha=255 -> untouched
        // [3]: alpha=64, over-range premul (100, 16, 0) -> clamped to 255
        var mixed = new byte[]
        {
            11, 22, 33, 0,
            64, 32, 128, 128,
            200, 150, 100, 255,
            100, 16, 0, 64,
        };

        Assert.False(CaptureExportLayout.UnpremultiplyBgraInPlace(mixed));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, mixed[0..4]);
        Assert.Equal(new byte[] { 128, 64, 255, 128 }, mixed[4..8]);
        Assert.Equal(new byte[] { 200, 150, 100, 255 }, mixed[8..12]);
        Assert.Equal(new byte[] { 255, 64, 0, 64 }, mixed[12..16]);
    }

    [Fact]
    public void ApplyOutputDirectReusesBufferWhenStyleIsIdentity()
    {
        var source = new byte[4 * 3 * 4];
        CaptureExportLayout.SetOpaqueAlphaInPlace(source);
        var identity = new ScreenshotOutput(Radius: 0, Padding: 0, Shadow: false, Background: 0);

        Assert.True(identity.IsIdentity);
        var result = CaptureExportLayout.ApplyOutputDirect(source, 4, 3, identity, scale: 1.5, sourceOpaque: true);

        Assert.Same(source, result.Pixels);
        Assert.Equal(4, result.Width);
        Assert.Equal(3, result.Height);
    }

    [Theory]
    [InlineData(1.0, 0, 24, false, 0u)]
    [InlineData(1.25, 12, 16, true, 0u)]
    [InlineData(1.5, 18, 24, true, 0xFF1E293Bu)]
    [InlineData(2.0, 10, 0, false, 0u)]
    public void OpaqueFastPathMatchesGeneralScreenshotOutputBitForBit(
        double scale,
        double radius,
        int padding,
        bool shadow,
        uint background)
    {
        const int width = 97, height = 63;
        var source = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = (y * width + x) * 4;
            source[offset] = (byte)((x * 7 + y * 3) & 0xFF);
            source[offset + 1] = (byte)((x * 5 + y * 11) & 0xFF);
            source[offset + 2] = (byte)((x * 13 + y * 2) & 0xFF);
            source[offset + 3] = 255;
        }

        var output = new ScreenshotOutput(radius, padding, shadow, background);
        var general = output.Apply(source, width, height, scale, sourceOpaque: false);
        var fast = CaptureExportLayout.ApplyOutputDirect(source, width, height, output, scale, sourceOpaque: true);

        Assert.Equal(general.Width, fast.Width);
        Assert.Equal(general.Height, fast.Height);
        Assert.Equal(general.Pixels, fast.Pixels);
    }

    [Fact]
    public void ResolveOutputStyleStripsPaddingShadowAndBackgroundForPin()
    {
        var pinStyle = CaptureExportLayout.ResolveOutputStyle(forPin: true, radius: 14, padding: 24, shadow: true, background: 0xFF112233u);
        Assert.Equal(new ScreenshotOutput(Radius: 14, Padding: 0, Shadow: false, Background: 0), pinStyle);
        Assert.False(pinStyle.IsIdentity);

        var pinNoRadius = CaptureExportLayout.ResolveOutputStyle(forPin: true, radius: 0, padding: 24, shadow: true, background: 0xFF112233u);
        Assert.True(pinNoRadius.IsIdentity);

        var copyStyle = CaptureExportLayout.ResolveOutputStyle(forPin: false, radius: 14, padding: 24, shadow: true, background: 0xFF112233u);
        Assert.Equal(new ScreenshotOutput(Radius: 14, Padding: 24, Shadow: true, Background: 0xFF112233u), copyStyle);
    }

    [Fact]
    public async Task CopyOrderGateSkipsStaleCopyWhenNewerCopyAlreadySucceeded()
    {
        var gate = new CaptureCopyOrderGate();
        var written = new List<long>();

        var gen1 = gate.BeginCopy();
        var gen2 = gate.BeginCopy();

        // Newer copy (gen2) finishes rendering first and writes to clipboard.
        var wrote2 = await gate.RunOrderedAsync(gen2, () =>
        {
            written.Add(gen2);
            return Task.CompletedTask;
        });

        // Older slow copy (gen1) finishes later and must not overwrite gen2.
        var wrote1 = await gate.RunOrderedAsync(gen1, () =>
        {
            written.Add(gen1);
            return Task.CompletedTask;
        });

        Assert.True(wrote2);
        Assert.False(wrote1);
        Assert.Equal([gen2], written);
        Assert.Equal(gen2, gate.LastSucceededGeneration);
    }

    [Fact]
    public async Task CopyOrderGateAllowsOlderCopyWhenNewerCopyFails()
    {
        var gate = new CaptureCopyOrderGate();
        var written = new List<long>();

        var gen1 = gate.BeginCopy();
        var gen2 = gate.BeginCopy();

        await Assert.ThrowsAsync<IOException>(() => gate.RunOrderedAsync(gen2, () => Task.FromException(new IOException("clipboard busy"))));
        Assert.Equal(0, gate.LastSucceededGeneration);

        var wrote1 = await gate.RunOrderedAsync(gen1, () =>
        {
            written.Add(gen1);
            return Task.CompletedTask;
        });

        Assert.True(wrote1);
        Assert.Equal([gen1], written);
        Assert.Equal(gen1, gate.LastSucceededGeneration);
    }

    [Fact]
    public async Task CopyOrderGateSerializesConcurrentClipboardWrites()
    {
        var gate = new CaptureCopyOrderGate();
        var active = 0;
        var maxConcurrent = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new List<long>();

        var gen1 = gate.BeginCopy();
        var gen2 = gate.BeginCopy();

        var task1 = gate.RunOrderedAsync(gen1, async () =>
        {
            var current = Interlocked.Increment(ref active);
            maxConcurrent = Math.Max(maxConcurrent, current);
            firstEntered.TrySetResult();
            await releaseFirst.Task;
            written.Add(gen1);
            Interlocked.Decrement(ref active);
        });

        await firstEntered.Task;

        var task2 = gate.RunOrderedAsync(gen2, () =>
        {
            var current = Interlocked.Increment(ref active);
            maxConcurrent = Math.Max(maxConcurrent, current);
            written.Add(gen2);
            Interlocked.Decrement(ref active);
            return Task.CompletedTask;
        });

        Assert.False(task2.IsCompleted);
        releaseFirst.TrySetResult();

        Assert.True(await task1);
        Assert.True(await task2);
        Assert.Equal(1, maxConcurrent);
        Assert.Equal([gen1, gen2], written);
    }

    [Fact]
    public async Task SavePrerenderSlotDetachProtectsConfirmedSaveFromDismissCancel()
    {
        var slot = new CaptureSavePrerenderSlot();
        var gate = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;

        slot.Start(token =>
        {
            observedToken = token;
            return gate.Task;
        });
        Assert.True(slot.HasActive);

        using var detached = slot.Detach();
        Assert.NotNull(detached);
        Assert.False(slot.HasActive);

        // Simulates ScreenshotWindow.Dismiss() right after SaveFileDialog confirms path.
        slot.Cancel();
        Assert.False(observedToken.IsCancellationRequested);

        var expected = new byte[] { 1, 2, 3, 4 };
        gate.TrySetResult(expected);
        Assert.Equal(expected, await detached.Task);
    }

    [Fact]
    public async Task SavePrerenderSlotCancelAbortsPendingPrerenderAndObservesFaults()
    {
        var slot = new CaptureSavePrerenderSlot();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        slot.Start(token => Task.Run(async () =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<byte>();
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        }, token));

        await started.Task;
        slot.Cancel();
        Assert.False(slot.HasActive);
        Assert.Null(slot.Detach());

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Replacing an active prerender cancels the old one cleanly.
        var firstCancelled = false;
        slot.Start(token =>
        {
            token.Register(() => firstCancelled = true);
            return Task.FromException<byte[]>(new InvalidOperationException("simulated prerender error"));
        });
        slot.Start(_ => Task.FromResult(new byte[] { 9 }));
        Assert.True(firstCancelled);

        using var second = slot.Detach();
        Assert.NotNull(second);
        Assert.Equal(new byte[] { 9 }, await second.Task);
    }

    [Fact]
    public async Task DetachedSavePrerenderAbortCancelsInFlightTaskSafely()
    {
        var slot = new CaptureSavePrerenderSlot();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        slot.Start(token => Task.Run(async () =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<byte>();
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
        }, token));

        await started.Task;
        var detached = slot.Detach();
        Assert.NotNull(detached);
        detached.Abort();

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => detached.Task);
        detached.Dispose();
    }
}
