using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace Iris.App.Services;

internal sealed class MemoryReport
{
    private static readonly string Conserve = AppContext.GetData("System.GC.ConserveMemory")?.ToString() ?? "not set";

    private int _all = GC.CollectionCount(0);
    private int _gen1 = GC.CollectionCount(1);
    private int _gen2 = GC.CollectionCount(2);
    private TimeSpan _paused = GC.GetTotalPauseDuration();
    private long _stamp = Stopwatch.GetTimestamp();
    private long _fullIndex = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;
    private readonly Lock _gate = new();

    public string Take()
    {
        lock (_gate)
            return TakeLocked();
    }

    private string TakeLocked()
    {
        var all = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var paused = GC.GetTotalPauseDuration();
        var stamp = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(_stamp, stamp).TotalSeconds;
        var pausedMs = (paused - _paused).TotalMilliseconds;
        var share = seconds > 0 ? pausedMs / (seconds * 10.0) : 0.0;
        var heap = GC.GetGCMemoryInfo();
        var full = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var fullText = "none";
        if (full.Index != _fullIndex)
        {
            var fullMs = 0.0;
            foreach (var part in full.PauseDurations)
                fullMs += part.TotalMilliseconds;
            fullText = fullMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
        }

        long workingSet = 0, peak = 0, commit = 0;
        try
        {
            using var process = Process.GetCurrentProcess();
            workingSet = process.WorkingSet64;
            peak = process.PeakWorkingSet64;
            commit = process.PrivateMemorySize64;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }

        var line = string.Create(CultureInfo.InvariantCulture,
            $"Memory: working set {Mb(workingSet):0} MB (peak {Mb(peak):0} MB), commit {Mb(commit):0} MB; managed heap {Mb(GC.GetTotalMemory(false)):0} MB in use, {Mb(heap.TotalCommittedBytes):0} MB committed at the last collection; garbage collections in {seconds:0} s: {all - _all} ({gen1 - _gen1} of generation 1 or 2, {gen2 - _gen2} of generation 2), paused {pausedMs:0.0} ms in all ({share:0.00} % of the time), last blocking full collection: {fullText}; conserve memory setting {Conserve}");

        _all = all;
        _gen1 = gen1;
        _gen2 = gen2;
        _paused = paused;
        _stamp = stamp;
        _fullIndex = full.Index;
        return line;
    }

    private static double Mb(long bytes) => bytes / (1024.0 * 1024.0);
}
