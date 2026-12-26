using System.Diagnostics;
using System.Globalization;
using Iris.Core.Detection;

namespace Iris.Core.Pipeline;

public sealed partial class MarkerIndex
{
    public const int LatencyWindow = 64;

    private readonly PipelineSettings _settings;
    private readonly List<MarkerRecord> _records = new();
    private readonly List<CaptureRequest> _requests = new();
    private readonly List<SessionMemoryEntry> _session = new();
    private readonly List<EndedMarker> _endedUnlisted = new();
    private readonly List<MarkerRecord> _recentlyEnded = new();
    private readonly Lock _subscriberGate = new();
    private IndexSubscription[] _subscribers = Array.Empty<IndexSubscription>();
    private IndexSnapshot _current = IndexSnapshot.Empty;
    private int _epoch;
    private int _nextId = 1;
    private long _nextRequestId = 1;
    private long _version;
    private double _newFrameMs = double.NegativeInfinity;
    private double _trackedFrameMs = double.NegativeInfinity;
    private double _prevTrackedFrameMs = double.NaN;
    private double _medianFrameIntervalMs = double.NaN;
    private double _trackingP95Ms;
    private readonly List<double> _latencies = new();
    private double _framePublishedP95Ms;
    private PipelineGroup? _newFrameBy;
    private PipelineGroup? _trackedFrameBy;
    private int _measuredInBatch;
    private TrackingBoundary? _boundary;
    private int _windowWidth;
    private int _windowHeight;
    private bool _lateNote;
    private bool _blankNote;
    private Iris.Core.Mining.MiningState? _mining;
    private double _miningMs = double.NegativeInfinity;
    private PipelineGroup? _miningBy;
    private Iris.Core.Assay.AssayState? _assay;
    private double _assayMs = double.NegativeInfinity;

    public ITraceSink? Trace { get; set; }

    private double _traceNowMs;

    public MarkerIndex(PipelineSettings settings, IndexCounters? counters = null)
    {
        _settings = settings;
        Counters = counters ?? new IndexCounters();
    }

    public IndexCounters Counters { get; }

    public IndexSnapshot Current => Volatile.Read(ref _current);

    public IndexSubscription Subscribe(IndexTrigger triggers)
    {
        var subscription = new IndexSubscription(this, triggers);
        lock (_subscriberGate)
            _subscribers = _subscribers.Append(subscription).ToArray();
        return subscription;
    }

    internal void Unsubscribe(IndexSubscription subscription)
    {
        lock (_subscriberGate)
            _subscribers = _subscribers.Where(s => !ReferenceEquals(s, subscription)).ToArray();
    }

    public IndexSnapshot Apply(IReadOnlyList<IndexUpdate> updates, double nowMs)
    {
        var started = Stopwatch.GetTimestamp();
        _measuredInBatch = 0;
        _traceNowMs = nowMs;
        var fired = IndexTrigger.None;
        if (updates.Count > 0 && Trace.Line(nowMs, "idx", "batch") is { } batch)
        {
            var first = updates[0];
            batch.Str("grp", first.Group.ToString()).Int("n", updates.Count).Num("fms", first.FrameMs).Num("sent", first.SentMs).Num("workStart", first.WorkStartMs).Array("types");
            foreach (var group in updates.GroupBy(u => u.GetType().Name))
                batch.Item().Str("type", group.Key).Int("n", group.Count());
            Trace!.Write(batch.EndArray().Text());
        }

        foreach (var update in updates)
            fired |= ApplyOne(update, nowMs);
        EndLostDuplicates();
        ExpireRequests(nowMs);
        _recentlyEnded.RemoveAll(m => nowMs - m.LastFoundMs > Math.Max(_settings.PanelStaleMs, _settings.PanelKeepMaxMs));
        if (_endedUnlisted.Count > 0)
            _endedUnlisted.RemoveAll(e => nowMs - e.EndedMs > _settings.DiagnosticKeepMs);
        _version++;
        var snapshot = BuildSnapshot();
        var applyMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        snapshot.PublishedMs = nowMs + applyMs;
        Volatile.Write(ref _current, snapshot);
        for (var i = 0; i < _measuredInBatch; i++)
            Counters.AddApply(applyMs);
        Signal(fired);
        return snapshot;
    }

    private void Signal(IndexTrigger fired)
    {
        if (fired == IndexTrigger.None)
            return;
        foreach (var subscriber in Volatile.Read(ref _subscribers))
            if ((subscriber.Mask & fired) != IndexTrigger.None)
                subscriber.Signal();
    }

    private IndexSnapshot BuildSnapshot() => new()
    {
        Version = _version,
        Epoch = _epoch,
        Markers = _records.ToArray(),
        Requests = _requests.ToArray(),
        SessionMemory = _session.ToArray(),
        RecentlyEnded = _recentlyEnded.ToArray(),
        EndedUnlisted = _endedUnlisted.Count == 0 ? Array.Empty<EndedMarker>() : _endedUnlisted.ToArray(),
        NewFrameMs = _newFrameMs,
        TrackedFrameMs = _trackedFrameMs,
        PrevTrackedFrameMs = _prevTrackedFrameMs,
        MedianFrameIntervalMs = _medianFrameIntervalMs,
        TrackingP95Ms = _trackingP95Ms,
        FramePublishedP95Ms = _framePublishedP95Ms,
        Boundary = _boundary,
        WindowWidth = _windowWidth,
        WindowHeight = _windowHeight,
        LateFrameNote = _lateNote,
        BlankPictureNote = _blankNote,
        Mining = _mining,
        Assay = _assay,
        CarriesTrackedFrame = _measuredInBatch > 0,
    };

    private static bool IsEpochFree(IndexUpdate update) => update is ResetUpdate or NewFrameUpdate or SettingsUpdate or LateNoteUpdate or BlankNoteUpdate;

    private IndexTrigger ApplyOne(IndexUpdate update, double nowMs)
    {
        if (!IsEpochFree(update) && update.Epoch != _epoch)
        {
            RejectEpoch(update, nowMs);
            return IndexTrigger.None;
        }

        switch (update)
        {
            case ResetUpdate:
                Reset();
                return IndexTrigger.None;
            case NewMarkerUpdate marker:
                AddMarker(marker);
                return IndexTrigger.PictureWanted;
            case TrackingHitUpdate hit:
                ApplyHit(hit, nowMs);
                return IndexTrigger.None;
            case PositionUpdate position:
                ApplyPosition(position, nowMs);
                return IndexTrigger.None;
            case StatusUpdate status:
                ApplyStatus(status, nowMs);
                return IndexTrigger.None;
            case ConfirmUpdate confirm:
                return ApplyConfirm(confirm, nowMs);
            case IdentityUpdate identity:
                ApplyIdentity(identity, nowMs);
                return IndexTrigger.None;
            case RemeasureUpdate remeasure:
                ApplyRemeasure(remeasure, nowMs);
                return IndexTrigger.None;
            case UnconfirmUpdate unconfirm:
                ApplyUnconfirm(unconfirm, nowMs);
                return IndexTrigger.None;
            case AgreedUpdate agreed:
                ApplyAgreed(agreed.Id, agreed.FrameMs, nowMs);
                return IndexTrigger.None;
            case VoteUpdate vote:
                ApplyVote(vote.Id, vote.FrameMs, vote.Amount, vote.Kind, nowMs);
                return IndexTrigger.None;
            case PlateColourUpdate colour:
                ApplyColour(colour, nowMs);
                return IndexTrigger.None;
            case ProgressUpdate progress:
                ApplyProgress(progress, nowMs);
                return IndexTrigger.None;
            case EndUpdate end:
                ApplyEnd(end);
                return IndexTrigger.None;
            case RequestUpdate request:
                if (Find(request.MarkerId) >= 0 || request.MarkerId == 0)
                    AddRequest(request.MarkerId, request.Spec);
                return request.Spec.OneTime ? IndexTrigger.PictureWanted : IndexTrigger.None;
            case NewFrameUpdate frame:
                return ApplyNewFrame(frame, nowMs);
            case FrameTrackedUpdate tracked:
                ApplyFrameTracked(tracked, nowMs);
                return IndexTrigger.None;
            case LateNoteUpdate note:
                _lateNote = note.Active;
                return IndexTrigger.None;
            case BlankNoteUpdate blank:
                _blankNote = blank.Active;
                return IndexTrigger.None;
            case MiningUpdate mining:
                var locked = _mining is not null;
                ApplyMining(mining, nowMs);
                return !locked && _mining is not null ? IndexTrigger.PictureWanted : IndexTrigger.None;
            case AssayUpdate assay:
                ApplyAssay(assay, nowMs);
                return IndexTrigger.None;
            case SettingsUpdate settings:
                _boundary = settings.Boundary;
                _windowWidth = settings.WindowWidth;
                _windowHeight = settings.WindowHeight;
                return IndexTrigger.SettingsChanged;
            default:
                return IndexTrigger.None;
        }
    }

    private void Reset()
    {
        _epoch++;
        _lateNote = false;
        _blankNote = false;
        _mining = null;
        _miningMs = double.NegativeInfinity;
        _miningBy = null;
        _assay = null;
        _assayMs = double.NegativeInfinity;
        _records.Clear();
        _recentlyEnded.Clear();
        _endedUnlisted.Clear();
        _requests.Clear();
        _trackedFrameMs = double.NegativeInfinity;
        _prevTrackedFrameMs = double.NaN;
        _newFrameMs = double.NegativeInfinity;
    }

    private void ApplyAssay(AssayUpdate update, double nowMs)
    {
        if (update.FrameMs < _assayMs)
        {
            Reject(update, "assay", 0, update.FrameMs, _assayMs, PipelineGroup.Assay, nowMs);
            return;
        }

        _assayMs = update.FrameMs;
        _assay = update.State;
        if (Trace.Line(_traceNowMs, "idx", "assay") is { } t)
        {
            t.Num("fms", update.FrameMs).Bool("read", update.State is not null);
            if (update.State is { } state)
                t.Num("scanMs", state.ScanMs).Int("quality", state.Quality);
            Trace!.Write(t.Text());
        }
    }

    private void ApplyMining(MiningUpdate update, double nowMs)
    {
        if (update.FrameMs < _miningMs)
        {
            Reject(update, "mining", 0, update.FrameMs, _miningMs, _miningBy, nowMs);
            return;
        }

        _miningMs = update.FrameMs;
        _miningBy = update.Group;
        _mining = update.State;
        if (update.State is null)
            _requests.RemoveAll(r => r.Requester == PipelineGroup.Mining && !r.OneTime);
        if (Trace.Line(_traceNowMs, "idx", "mining") is { } t)
        {
            t.Str("grp", update.Group.ToString()).Num("fms", update.FrameMs).Bool("locked", update.State is not null)
                .Str("label", update.State?.Label).Num("value", update.State?.Value ?? double.NaN, 0);
            if (update.State is { } state)
                t.Num("turn", state.Corners.TurnDegrees, 2).Str("from", state.Placed ? "pose" : "lock").Numbers("corners", state.Corners.Coordinates());
            Trace!.Write(t.Text());
        }
    }

    private int Find(int id)
    {
        for (var i = 0; i < _records.Count; i++)
            if (_records[i].Id == id)
                return i;
        return -1;
    }

    private void RejectEpoch(IndexUpdate update, double nowMs)
    {
        TraceReject(update, "epoch", 0, update.Epoch, _epoch, double.NaN);
        if (!Counters.Enabled)
            return;
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"Index rejected a stale {update.GetType().Name} from {update.Group} (epoch, marker 0): epoch {update.Epoch}, current {_epoch}; {TimingText(update, nowMs)}");
        Counters.Reject(update.Group, text);
    }

    private void Reject(IndexUpdate update, string field, int id, double got, double current, PipelineGroup? writer, double nowMs, double pxFromCurrent = double.NaN)
    {
        TraceReject(update, field, id, got, current, pxFromCurrent);
        if (!Counters.Enabled)
            return;
        var by = writer is { } group ? group.ToString() : "n/a";
        var px = double.IsFinite(pxFromCurrent) ? string.Create(CultureInfo.InvariantCulture, $"; {pxFromCurrent:0} px from current") : string.Empty;
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"Index rejected a stale {update.GetType().Name} from {update.Group} ({field}, marker {id}): frame {Ms(got)}, current {Ms(current)} written by {by}; {TimingText(update, nowMs)}{px}");
        Counters.Reject(update.Group, text);
    }

    private void TraceReject(IndexUpdate update, string field, int id, double got, double current, double pxFromCurrent)
    {
        if (Trace.Line(_traceNowMs, "idx", "reject") is { } t)
            Trace!.Write(t.Str("type", update.GetType().Name).Str("grp", update.Group.ToString()).Str("field", field).Int("mid", id).Num("fms", got).Num("current", current)
                .Num("px", pxFromCurrent, 1).Text());
    }

    private static string TimingText(IndexUpdate update, double nowMs) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"wait {Ms(update.WorkStartMs - update.FrameMs)} ms, work {Ms(update.SentMs - update.WorkStartMs)} ms, delivery {Ms(nowMs - update.SentMs)} ms; newest frame at start {Ms(update.NewestFrameAtStartMs)}");

    private static string Ms(double value) => double.IsFinite(value) ? value.ToString("0.0", CultureInfo.InvariantCulture) : "n/a";

    private static double Distance(double x0, double y0, double x1, double y1) => Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));

    private void AddMarker(NewMarkerUpdate update)
    {
        if (_records.Count >= _settings.MaxTrackedMarkers)
        {
            TraceNew(update, 0, "cap");
            return;
        }

        foreach (var other in _records)
            if (BoxMath.Overlap(update.Line, other.Line) > _settings.NewMarkerOverlap)
            {
                TraceNew(update, other.Id, "overlaps");
                return;
            }

        var record = MarkerRecord.Born(_nextId++, update.Line, update.FrameMs, update.Group) with { MovedUnseen = update.Unseen };
        TraceNew(update, record.Id, null);
        _records.Add(record);
        if (update.FirstRequest is { } spec)
            AddRequest(record.Id, spec);
    }

    private void TraceNew(NewMarkerUpdate update, int id, string? dropped)
    {
        if (Trace.Line(_traceNowMs, "idx", "new") is { } t)
            Trace!.Write(t.Int("mid", id).Num("fms", update.FrameMs).Box("b", update.Line).Bool("speed", update.SpeedGroup).Str("dropped", dropped).Text());
    }

    private void ApplyHit(TrackingHitUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        var lineRejected = update.FrameMs < record.LineMs;
        if (lineRejected)
            Reject(update, "Line", update.Id, update.FrameMs, record.LineMs, record.LineBy, nowMs, Distance(update.CentreX, update.Top, record.CentreX, record.Top));
        else
            record = record.WithLine(update.FrameMs, update.CentreX, update.Top, update.Width, update.DistanceWidth, update.Group);
        if (update.FrameMs < record.SamplesMs)
            Reject(update, "Samples", update.Id, update.FrameMs, record.SamplesMs, record.SamplesBy, nowMs);
        else
            record = record.WithSamples(update.FrameMs, update.CentreX, update.Top, update.Group, nameChecked: update.NameChecked);
        if (update.FrameMs >= record.LastFoundMs)
        {
            record = record with { MissedFrames = 0, MissKnownMs = double.NaN, MovedUnseen = record.MovedUnseen && lineRejected };
            if (double.IsFinite(update.PredictionErrorPx))
                record = record with
                {
                    PredictionErrorPx = record.PredictionErrorPx + _settings.PredictionErrorSmoothing * (update.PredictionErrorPx - record.PredictionErrorPx),
                };
        }

        _records[index] = record.WithFound(update.FrameMs);
    }

    private void ApplyPosition(PositionUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (update.FrameMs < record.LineMs)
        {
            Reject(update, "Line", update.Id, update.FrameMs, record.LineMs, record.LineBy, nowMs,
                Distance(update.Line.X + update.Line.Width / 2.0, update.Line.Y, record.CentreX, record.Top));
            return;
        }

        var moved = record.WithLineBox(update.FrameMs, update.Line, update.Group);
        if (double.IsFinite(update.DistanceWidth))
            moved = moved with { DistanceWidth = update.DistanceWidth };
        _records[index] = record.MarkedConfirmed ? Unseen(moved) : moved;
        if (Trace.Line(nowMs, "idx", "move") is { } t)
            Trace!.Write(t.Int("mid", update.Id).Str("grp", update.Group.ToString()).Num("fms", update.FrameMs).Box("from", record.Line).Box("to", update.Line)
                .Num("dist", Distance(record.CentreX, record.Top, update.Line.X + update.Line.Width / 2.0, update.Line.Y), 1).Num("lastFound", record.LastFoundMs).Text());
    }

    private MarkerRecord Unseen(MarkerRecord record) =>
        record with { MovedUnseen = true, MissedFrames = Math.Max(record.MissedFrames, _settings.MovedUnseenMissedFrames + 1) };

    private void ApplyStatus(StatusUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (update.FrameMs < record.StatusMs)
        {
            Reject(update, "Status", update.Id, update.FrameMs, record.StatusMs, record.StatusBy, nowMs);
            return;
        }

        var open = record.Status is PlateStatus.Unconfirmed or PlateStatus.Unclear;
        if (update.Status == PlateStatus.Stopped)
        {
            if (record.Status == PlateStatus.Stopped)
                return;
        }
        else if (!open || update.Status is not (PlateStatus.Unconfirmed or PlateStatus.Unclear))
        {
            return;
        }

        _records[index] = record with { Status = update.Status, StatusMs = update.FrameMs, StatusBy = update.Group };
        if (update.Status == PlateStatus.Stopped)
            _requests.RemoveAll(r => r.MarkerId == update.Id && !r.OneTime && r.Requester == PipelineGroup.Tracking);
    }

    private IndexTrigger ApplyConfirm(ConfirmUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return IndexTrigger.None;
        var record = _records[index];
        if (record.MarkedConfirmed)
        {
            Reject(update, "Offset", update.Id, update.FrameMs, record.OffsetMs, record.OffsetBy, nowMs);
            return IndexTrigger.None;
        }

        if (record.Status == PlateStatus.Stopped)
            return IndexTrigger.None;
        if (update.FrameMs < record.StatusMs)
        {
            Reject(update, "Status", update.Id, update.FrameMs, record.StatusMs, record.StatusBy, nowMs);
            return IndexTrigger.None;
        }

        _records[index] = record with
        {
            Status = PlateStatus.Confirmed,
            StatusMs = update.FrameMs,
            StatusBy = update.Group,
            OffsetBy = update.Group,
            MarkedConfirmed = true,
            Name = update.Name,
            NameMs = update.FrameMs,
            NameRel = update.NameRel,
            PlateRel = update.PlateRel,
            OffsetMs = update.FrameMs,
            ConfirmedMs = update.FrameMs,
            Post0 = null,
            Post1 = null,
            AgreedMs = update.FrameMs,
            VoteSum = 0.0,
            VoteMs = double.NegativeInfinity,
            VoteFrameMs = double.NegativeInfinity,
            VoteFrameAdded = 0.0,
            VoteHidden = false,
        };
        if (Trace.Line(nowMs, "idx", "confirm") is { } t)
            Trace!.Write(t.Int("mid", update.Id).Str("name", update.Name).Num("fms", update.FrameMs).Box("line", record.Line).Text());
        EndDuplicates(_records[index], update);
        EndPastPlateLimit(update);
        return IndexTrigger.NameConfirmed;
    }

    private void EndPastPlateLimit(ConfirmUpdate update)
    {
        if (_windowWidth <= 0 || _windowHeight <= 0)
            return;
        var confirmed = 0;
        MarkerRecord? farthest = null;
        var farthestDistance = double.NegativeInfinity;
        foreach (var record in _records)
        {
            if (record.Status != PlateStatus.Confirmed)
                continue;
            confirmed++;
            var distance = CentreDistance(record.CentreX, record.Top + record.Height / 2.0, _windowWidth, _windowHeight);
            if (distance > farthestDistance)
                (farthest, farthestDistance) = (record, distance);
        }

        if (confirmed > _settings.MaxConfirmedPlates && farthest is not null)
            ApplyEnd(new EndUpdate(update.Group, update.FrameMs, _epoch, farthest.Id, EndReason.PlateLimit));
    }

    public static double CentreDistance(double x, double y, int windowWidth, int windowHeight)
    {
        double dx = x - windowWidth / 2.0, dy = y - windowHeight / 2.0;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private void EndDuplicates(MarkerRecord confirmed, ConfirmUpdate update)
    {
        var referenceMs = double.IsFinite(_trackedFrameMs) ? Math.Max(_trackedFrameMs, update.FrameMs) : update.FrameMs;
        if (referenceMs - confirmed.LastFoundMs >= _settings.LostDuplicateEndMs)
            return;
        List<int>? older = null;
        var greenNear = false;
        var confirmedGreen = confirmed.PlateColour == PlateColor.Green;
        foreach (var other in _records)
        {
            if (other.Id == confirmed.Id || other.Status != PlateStatus.Confirmed || !other.MarkedConfirmed
                || !string.Equals(other.Name, confirmed.Name, StringComparison.OrdinalIgnoreCase)
                || referenceMs - other.LastFoundMs >= _settings.LostDuplicateEndMs)
                continue;
            var reach = _settings.DuplicateNameReachLines * Math.Max(other.Height, confirmed.Height);
            if (Distance(other.CentreX, other.Top, confirmed.CentreX, confirmed.Top) > reach)
                continue;
            (older ??= new List<int>()).Add(other.Id);
            greenNear |= other.PlateColour == PlateColor.Green;
        }

        if (older is null)
            return;
        if (!confirmedGreen && greenNear)
        {
            ApplyEnd(new EndUpdate(update.Group, update.FrameMs, _epoch, confirmed.Id, EndReason.Duplicate));
            return;
        }

        foreach (var id in older)
            ApplyEnd(new EndUpdate(update.Group, update.FrameMs, _epoch, id, EndReason.Duplicate));
    }

    private void EndLostDuplicates()
    {
        if (!double.IsFinite(_trackedFrameMs))
            return;
        List<int>? ended = null;
        foreach (var lost in _records)
        {
            if (lost.Status != PlateStatus.Confirmed || lost.Name is null || _trackedFrameMs - lost.LastFoundMs < _settings.LostDuplicateEndMs)
                continue;
            foreach (var live in _records)
            {
                if (live.Id != lost.Id && live.Status == PlateStatus.Confirmed && live.LastFoundMs > lost.LastFoundMs
                    && _trackedFrameMs - live.LastFoundMs < _settings.LostDuplicateEndMs && string.Equals(live.Name, lost.Name, StringComparison.OrdinalIgnoreCase))
                {
                    (ended ??= new List<int>()).Add(lost.Id);
                    break;
                }
            }
        }

        if (ended is null)
            return;
        foreach (var id in ended)
            ApplyEnd(new EndUpdate(PipelineGroup.Index, _trackedFrameMs, _epoch, id, EndReason.LostDuplicate));
    }

    private void ApplyIdentity(IdentityUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (update.FrameMs < record.IdentityMs)
        {
            Reject(update, "Identity", update.Id, update.FrameMs, record.IdentityMs, record.IdentityBy, nowMs);
            return;
        }

        _records[index] = record with { Identity = update.Identity, IdentityMs = update.FrameMs, IdentityBy = update.Group };
    }

    private void ApplyRemeasure(RemeasureUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (record.Status != PlateStatus.Confirmed || !record.MarkedConfirmed || !string.Equals(record.Name, update.Name, StringComparison.OrdinalIgnoreCase))
            return;
        if (update.FrameMs < record.OffsetMs)
        {
            Reject(update, "Offset", update.Id, update.FrameMs, record.OffsetMs, record.OffsetBy, nowMs);
            return;
        }

        _records[index] = record with
        {
            NameRel = update.NameRel,
            PlateRel = update.PlateRel,
            OffsetMs = update.FrameMs,
            OffsetBy = update.Group,
        };
        if (Trace.Line(nowMs, "idx", "remeasure") is { } t)
            Trace!.Write(t.Int("mid", update.Id).Num("fms", update.FrameMs).Box("from", record.NameRel ?? default).Box("nameRel", update.NameRel).Box("plateRel", update.PlateRel)
.Text());
    }

    private void ApplyAgreed(int id, double frameMs, double nowMs)
    {
        var index = Find(id);
        if (index < 0)
            return;
        var record = _records[index];
        if (record.Status != PlateStatus.Confirmed || !record.MarkedConfirmed)
            return;
        if (frameMs > record.AgreedMs)
            _records[index] = record with { AgreedMs = frameMs };
        if (_settings.FinderVotes)
            ApplyVote(id, frameMs, -_settings.VoteAgree, "agree", nowMs);
    }

    private void ApplyVote(int id, double frameMs, double amount, string kind, double nowMs)
    {
        var index = Find(id);
        if (index < 0)
            return;
        var record = _records[index];
        if (record.Status != PlateStatus.Confirmed || !record.MarkedConfirmed)
            return;
        var at = Math.Max(frameMs, record.VoteMs);
        var sum = record.VoteSumAt(at, _settings);
        var added = record.VoteFrameMs == frameMs ? record.VoteFrameAdded : 0.0;
        if (amount > 0)
        {
            amount = Math.Min(amount, Math.Max(0.0, _settings.VoteCapFrame - added));
            added += amount;
        }

        sum = Math.Max(0.0, sum + amount);
        var hidden = record.VoteHidden;
        if (!hidden && amount > 0 && sum >= _settings.VoteHide)
            hidden = true;
        else if (hidden && amount < 0 && sum < _settings.VoteShow)
            hidden = false;
        _records[index] = record with { VoteSum = sum, VoteMs = at, VoteFrameMs = frameMs, VoteFrameAdded = added, VoteHidden = hidden };
        if (hidden != record.VoteHidden || amount > 0)
        {
            if (Trace.Line(nowMs, "idx", "vote") is { } t)
                Trace!.Write(t.Int("mid", id).Num("fms", frameMs).Str("kind", kind).Num("amount", amount, 3).Num("sum", sum, 3).Bool("hidden", hidden)
                    .Bool("changed", hidden != record.VoteHidden).Text());
        }
    }

    private void ApplyUnconfirm(UnconfirmUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (record.Status != PlateStatus.Confirmed || !record.MarkedConfirmed)
            return;
        if (update.FrameMs < record.StatusMs)
        {
            Reject(update, "Status", update.Id, update.FrameMs, record.StatusMs, record.StatusBy, nowMs);
            return;
        }

        if (update.Forget && record.Name is { } name)
        {
            _session.RemoveAll(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            _recentlyEnded.RemoveAll(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        _records[index] = record with
        {
            Status = PlateStatus.Unconfirmed,
            StatusMs = update.FrameMs,
            StatusBy = update.Group,
            OffsetBy = null,
            MarkedConfirmed = false,
            AgreedMs = double.NegativeInfinity,
            VoteSum = 0.0,
            VoteMs = double.NegativeInfinity,
            VoteFrameMs = double.NegativeInfinity,
            VoteFrameAdded = 0.0,
            VoteHidden = false,
            Name = null,
            NameMs = double.NegativeInfinity,
            NameRel = null,
            PlateRel = null,
            OffsetMs = double.NegativeInfinity,
            ConfirmedMs = double.NegativeInfinity,
            Identity = null,
            IdentityMs = update.FrameMs,
            IdentityBy = update.Group,
            Post0 = null,
            Post1 = null,
            Progress = null,
        };
    }

    private void ApplyColour(PlateColourUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (update.FrameMs < record.PlateColourMs)
        {
            Reject(update, "PlateColour", update.Id, update.FrameMs, record.PlateColourMs, record.PlateColourBy, nowMs);
            return;
        }

        _records[index] = record with { PlateColour = update.Colour, PlateColourMs = update.FrameMs, PlateColourBy = update.Group };
    }

    private void ApplyProgress(ProgressUpdate update, double nowMs)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (update.FrameMs < record.ProgressMs)
        {
            Reject(update, "Progress", update.Id, update.FrameMs, record.ProgressMs, record.ProgressBy, nowMs);
            return;
        }

        _records[index] = record with { Progress = update.Progress, ProgressMs = update.FrameMs, ProgressBy = update.Group };
    }

    private void ApplyEnd(EndUpdate update)
    {
        var index = Find(update.Id);
        if (index < 0)
            return;
        var record = _records[index];
        if (update.UnconfirmedOnly && record.Status == PlateStatus.Confirmed && record.StatusMs >= update.FrameMs)
        {
            Reject(update, "Status", update.Id, update.FrameMs, record.StatusMs, record.StatusBy, _traceNowMs);
            return;
        }

        _records.RemoveAt(index);
        _requests.RemoveAll(r => r.MarkerId == update.Id);
        if (Trace.Line(_traceNowMs, "idx", "end") is { } t)
            Trace!.Write(t.Int("mid", update.Id).Str("grp", update.Group.ToString()).Str("why", update.Reason.ToString()).Num("fms", update.FrameMs).Str("name", record.Name)
                .Box("line", record.Line).Num("lastFound", record.LastFoundMs).Text());
        if (IndexModel.IsListed(record))
        {
            _recentlyEnded.RemoveAll(m => string.Equals(m.Identity!.Handle, record.Identity!.Handle, StringComparison.OrdinalIgnoreCase));
            _recentlyEnded.Add(record);
        }
        else
            _endedUnlisted.Add(new EndedMarker(record, update.Reason, _traceNowMs));
        if (!record.MarkedConfirmed || record.Name is not { } name)
            return;
        _session.RemoveAll(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        _session.Add(new SessionMemoryEntry(name, update.FrameMs, update.Reason, record.Height, record.Identity));
        while (_session.Count > _settings.MaxSessionMemory)
            _session.RemoveAt(0);
    }
}
