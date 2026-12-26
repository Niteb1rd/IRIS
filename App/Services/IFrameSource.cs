using System;
using System.Collections.Generic;
using System.Threading;
using Iris.Core.Pipeline;
using OpenCvSharp;

namespace Iris.App.Services;

public interface IFrameSource : IDisposable
{
    string Name { get; }

    FrameArrival AcquireNextFrame(IntPtr hwnd, int timeoutMs);

    WaitHandle? ArrivalHandle { get; }

    WaitHandle? CompletionHandle { get; }

    bool CanTakeFrame { get; }

    bool CanTakeScan { get; }

    void ReleaseHeldFrame();

    void LetGo();

    bool Rests { get; }

    CopyIssue IssueHeldFrameCopies(IReadOnlyList<Rect> regions, bool firstIsScan);

    ReadbackState Poll(ReadbackTicket ticket);

    ReadbackState ReadInto(ReadbackTicket ticket, IReadOnlyList<Mat> destinations, bool raw, out string? problem);

    void Abandon(ReadbackTicket ticket);

    void Release();

    ReadbackInfo LastRead => ReadbackInfo.None;
}

public readonly record struct ReadbackInfo(bool CopyQueue, double MarkMs, int EarlyDiffers = -1, int EarlyTest = -1, bool Early = false, int Compared = 0,
    int ComparedDiffered = 0, int ComparedTests = 0, double ComparedMarkMs = double.NaN)
{
    public static ReadbackInfo None => new(false, double.NaN);
}

public readonly record struct CopyIssue(GrabStatus Status, string? Message, ReadbackTicket Patches, ReadbackTicket Scan, double IssueMs, bool RegionOutside = false)
{
    public static CopyIssue Unavailable(string message) => new(GrabStatus.Unavailable, message, default, default, 0.0);

    public static CopyIssue Outside(string message) => Unavailable(message) with { RegionOutside = true };
}
