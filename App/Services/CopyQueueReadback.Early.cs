
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Iris.Core.Pipeline;
using OpenCvSharp;
using SharpGen.Runtime;
using Vd = Vortice.Direct3D11;
using Vd12 = Vortice.Direct3D12;

namespace Iris.App.Services;

internal sealed partial class CopyQueueReadback
{
    private bool EarlyReady()
    {
        if (_fastQueue is not null)
            return true;
        if (s_fastBroken)
            return false;
        var made = new List<IDisposable>();
        try
        {
            var queue = _device.CreateCommandQueue(Vd12.CommandListType.Copy, Vd12.CommandQueuePriority.Normal);
            made.Add(queue);
            var fence = _device.CreateFence(0);
            made.Add(fence);
            _lates = NewBatches(LateBatches, made);
            _fastQueue = queue;
            _fastDone = fence;
            if (!s_earlyLogged)
            {
                s_earlyLogged = true;
                _log?.Invoke($"Window capture: early copies are on (capture_early_copies): every region is read from a copy made before the D3D11 mark; a sample is compared with copies made after it, at most every {LiveSettings.ReadbackEarlyCompareMs:0} ms until {LiveSettings.ReadbackEarlyProofTests} comparisons were tests without a difference, then every {LiveSettings.ReadbackEarlyCompareLaterMs / 1000:0} s, and less often after a slow mark");
            }

            return true;
        }
        catch (Exception ex) when (ex is SharpGenException or COMException)
        {
            for (var i = made.Count - 1; i >= 0; i--)
                TryDispose(made[i]);
            _lates = Array.Empty<Batch>();
            s_fastBroken = true;
            _log?.Invoke("Window capture: the second copy queue for early copies could not be made (" + ex.Message + "); every copy waits for the D3D11 mark");
            return false;
        }
    }

    private Batch? LateDue() => s_pacing.Due(StopwatchClock.Shared.NowMs) ? FreeBatch(_lates) : null;

    private (ReadbackTicket Patches, ReadbackTicket Scan) IssueEarly(Batch patchBatch, Batch? scanBatch, Batch? lateBatch, Vd12.ID3D12Resource resource,
        Vd.ID3D11Texture2D texture, IReadOnlyList<Rect> patches, Rect? scan, Source source)
    {
        var now = StopwatchClock.Shared.NowMs;
        var patchTicket = Fill(patchBatch, resource, patches, source, 0, now, true);
        var scanTicket = default(ReadbackTicket);
        if (scanBatch is not null)
            scanTicket = Fill(scanBatch, resource, new[] { scan!.Value }, source, 0, now, true);
        if (lateBatch is null)
            return (patchTicket, scanTicket);

        var read = patches.Count > 0 ? patchBatch : scanBatch!;
        var syncValue = Mark(texture);
        Fill(lateBatch, resource, patches.Count > 0 ? patches : new[] { CompareSample.Of(scan!.Value) }, source, syncValue, now, false);
        read.LateTicket = lateBatch.Ticket;
        read.MarkValue = syncValue;
        s_pacing.Issued(now);
        return (patchTicket, scanTicket);
    }

    public bool TendComparisons()
    {
        if (_disposed || !AnyLate())
            return false;
        Sweep();
        return AnyLate();
    }

    private bool AnyLate()
    {
        foreach (var batch in _lates)
            if (batch.Ticket != 0)
                return true;
        return false;
    }

    private void TakeCompared(bool patches)
    {
        if (!patches)
        {
            LastCompared = 0;
            LastComparedDiffered = 0;
            LastComparedTests = 0;
            LastComparedMarkMs = double.NaN;
            return;
        }

        LastCompared = _comparedSince;
        LastComparedDiffered = _comparedDifferedSince;
        LastComparedTests = _comparedTestsSince;
        LastComparedMarkMs = _comparedSince > 0 ? _comparedMarkMs : double.NaN;
        _comparedSince = 0;
        _comparedDifferedSince = 0;
        _comparedTestsSince = 0;
        _comparedMarkMs = double.NaN;
    }

    private void KeepForLate(Batch batch, ReadOnlySpan<byte> mapped)
    {
        Batch? late = null;
        foreach (var candidate in _lates)
            if (candidate.Ticket == batch.LateTicket && !candidate.Abandoned)
                late = candidate;
        if (late is null || late.Regions.Count != batch.Regions.Count)
            return;
        var total = 0;
        foreach (var region in late.Regions)
            total += region.Width * 4 * region.Height;
        if (late.Kept.Length < total)
            late.Kept = new byte[Align(total, BufferStep)];

        var offsets = new List<ulong>(late.Regions.Count);
        var pitches = new List<int>(late.Regions.Count);
        Span<byte> keep = late.Kept;
        var at = 0;
        for (var i = 0; i < late.Regions.Count; i++)
        {
            var region = late.Regions[i];
            var first = CompareSample.FirstByte((int)batch.Offsets[i], batch.Pitches[i], batch.Regions[i], region);
            var rowBytes = region.Width * 4;
            offsets.Add((ulong)at);
            pitches.Add(rowBytes);
            for (var y = 0; y < region.Height; y++)
            {
                mapped.Slice(first + y * batch.Pitches[i], rowBytes).CopyTo(keep.Slice(at, rowBytes));
                at += rowBytes;
            }
        }

        late.Changed = ChangedSinceLast(late.Regions, offsets, pitches, late.Kept);
        late.EarlyBeforeMark = batch.OrderSeen && batch.BeforeMark;
        late.KeptValid = true;
    }

    private void SweepLates(double now, ulong synced, ulong done)
    {
        foreach (var batch in _lates)
        {
            if (batch.Ticket == 0)
                continue;
            if (double.IsNaN(batch.SyncSeenMs) && synced >= batch.SyncValue)
            {
                batch.SyncSeenMs = now;
                s_pacing.MarkEnded(now, batch.IssuedMs, _sweptMs);
            }

            if (done < batch.DoneValue)
                continue;
            if (_logStats && !batch.Timed)
            {
                batch.Timed = true;
                var syncMs = double.IsNaN(batch.SyncSeenMs) ? now - batch.IssuedMs : batch.SyncSeenMs - batch.IssuedMs;
                _syncTimes.Add(syncMs);
                _copyTimes.Add(now - batch.IssuedMs - syncMs);
            }

            ReleaseSource(batch);
            if (batch.Abandoned)
            {
                Free(batch);
                continue;
            }

            if (!batch.KeptValid)
                continue;
            CompareLate(batch);
            Free(batch);
        }
    }

    private void CompareLate(Batch batch)
    {
        var total = 0;
        for (var i = 0; i < batch.Regions.Count; i++)
            total += batch.Regions[i].Width * 4 * batch.Regions[i].Height;
        if (batch.Kept.Length < total)
            return;

        var differs = false;
        try
        {
            ReadOnlySpan<byte> mapped = batch.Buffer!.Map<byte>(0, (int)batch.BufferBytes);
            try
            {
                ReadOnlySpan<byte> kept = batch.Kept;
                var at = 0;
                for (var i = 0; i < batch.Regions.Count && !differs; i++)
                {
                    var region = batch.Regions[i];
                    var pitch = batch.Pitches[i];
                    var rowBytes = region.Width * 4;
                    for (var y = 0; y < region.Height; y++)
                    {
                        if (!mapped.Slice((int)batch.Offsets[i] + y * pitch, rowBytes).SequenceEqual(kept.Slice(at, rowBytes)))
                        {
                            differs = true;
                            break;
                        }

                        at += rowBytes;
                    }
                }
            }
            finally
            {
                batch.Buffer.Unmap(0);
            }
        }
        catch (Exception ex) when (ex is SharpGenException or COMException)
        {
            return;
        }

        var test = batch.Changed && batch.EarlyBeforeMark;
        _lateChecked++;
        _comparedSince++;
        _comparedMarkMs = batch.SyncSeenMs - batch.IssuedMs;
        if (test)
        {
            _lateTests++;
            _comparedTestsSince++;
        }

        if (!differs)
        {
            if (test)
                s_pacing.Passed();
            return;
        }

        _lateDiffered++;
        _comparedDifferedSince++;
        if (test)
            _lateTestsDiffered++;
        if (EarlyCopiesFailed)
            return;
        EarlyCopiesFailed = true;
        _log?.Invoke("Window capture: pixels copied before the D3D11 mark differed from the copies made after it; every copy waits for the mark again until IRIS starts again");
    }
}
