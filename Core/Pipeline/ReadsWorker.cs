using System.Diagnostics;
using Iris.Core.Config;
using Iris.Core.Detection;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed class ReadsWorker
{
    private sealed record PendingTick(long Tick, double PostedMs, double ExpiresMs);

    private readonly record struct ReadFrame(long Sequence, double FrameMs, int WindowWidth, int WindowHeight)
    {
        public static ReadFrame Of(CapturedFrame frame) => new(frame.Sequence, frame.FrameMs, frame.WindowWidth, frame.WindowHeight);
    }

    private readonly List<BirthCrop> _birthHeld = new();

    private sealed record KeptRead(OpenCvSharp.Mat Image, string Text, string? Name, OpenCvSharp.Rect Region, int WindowWidth, int WindowHeight);

    private PipelineSettings _settings;
    private readonly PlateNameJudge _judge;
    private readonly ReadPolicy _policy;
    private readonly WhiteDuplicateRule _duplicates;
    private readonly SessionExclusions _session;
    private readonly SessionNames _names;
    private readonly PipelineStats? _stats;
    private readonly ILog _log;

    public ILog? FaultLog { get; set; }

    private ILog Faults => FaultLog ?? _log;
    private readonly IClock _wall;
    private readonly IUpdateSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly Dictionary<int, PlateState> _states = new();
    private readonly Dictionary<int, List<KeptRead>> _kept = new();
    private readonly Dictionary<string, int> _verifiedHanded = new(StringComparer.OrdinalIgnoreCase);
    private int _unknownCropsHanded;
    private readonly HashSet<string> _confirmedLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pixelErrors = new(StringComparer.Ordinal);
    private IReadOnlyList<SessionMemoryEntry> _memory = Array.Empty<SessionMemoryEntry>();
    private IndexSnapshot? _snapshot;
    private PendingTick? _pending;
    private long _tick;
    private int _epoch = int.MinValue;

    public ReadsWorker(
        PipelineSettings settings, PlateNameJudge judge, SessionExclusions session, IUpdateSink sink, IMonotonicClock clock,
        SessionNames? names = null, PipelineStats? stats = null, ILog? log = null, IClock? wallClock = null, INameResolver? resolver = null)
    {
        _settings = settings;
        _judge = judge;
        _session = session;
        _sink = sink;
        _clock = clock;
        _names = names ?? new SessionNames();
        _stats = stats;
        _log = log ?? NullLog.Instance;
        _wall = wallClock ?? SystemClock.Instance;
        _duplicates = new WhiteDuplicateRule(settings.DuplicateWindowTicks);
        _policy = new ReadPolicy(settings, resolver ?? new EvidenceNameResolver(), judge, _duplicates, _names);
    }

    public void UseRates(PipelineSettings settings)
    {
        _settings = settings;
        _duplicates.WindowTicks = settings.DuplicateWindowTicks;
        _policy.UseRates(settings);
    }

    public PixelReadPath? Pixel { get; set; }

    public BirthCrops? BirthCrops { get; set; }

    public ITraceSink? Trace { get; set; }

    public IReadOnlyDictionary<int, PlateState> States => _states;

    public bool PublishProgress { get; set; }

    public Action<OpenCvSharp.Mat, string>? KeepCrop { get; set; }

    public Action<OpenCvSharp.Mat, string>? KeepVerifiedCrop { get; set; }

    public bool HasPending => _pending is not null;

    public bool Accepts(CapturedFrame frame)
    {
        if (_pending is not { } pending)
            return false;
        foreach (var region in frame.Regions)
            if (region.Requester == PipelineGroup.Reads && region.Tag == pending.Tick && region.OneTime)
                return true;
        return false;
    }

    public bool Prepare(IndexSnapshot snapshot, PipelineEnvironment env, double nowMs, SocialConfig config)
    {
        var workStartMs = _clock.NowMs;
        SyncEpoch(snapshot);
        _judge.Config = config;
        _judge.NowMs = nowMs;
        ForgetEnded(snapshot);
        if (_pending is { } waiting)
        {
            _stats?.AddSkipped(PipelineGroup.Reads);
            if (nowMs - waiting.PostedMs < _settings.ReadPendingMaxMs && !(snapshot.NewFrameMs > waiting.ExpiresMs))
            {
                if (Trace.Line(_clock.NowMs, "rd", "wait") is { } wait)
                    Trace!.Write(wait.Int("tick", waiting.Tick).Num("ageMs", nowMs - waiting.PostedMs, 1).Text());
                return false;
            }
        }

        _tick++;
        _stats?.AddPlateTick();

        _memory = snapshot.SessionMemory;
        _snapshot = snapshot;
        var epoch = snapshot.Epoch;
        var stamp = Stamp(snapshot, nowMs);
        var updates = new List<IndexUpdate>();
        ReturnNotFoundToReading(snapshot, stamp, epoch, updates);
        var width = env.WindowWidth;
        var height = env.WindowHeight;
        var scale = height / 1440.0;
        var (centreX, centreY) = RegionPlanner.ScanCentre(env.Geometry, env.Boundary, _settings);
        var list = new List<ReadCandidate>();
        var confirmed = new List<(int Id, bool Urgent, double LastReadMs)>();
        var pixel = Pixel is not null;
        var slowed = 0;
        var birthRead = ReadBirthCrops(snapshot, nowMs, pixel, updates);
        foreach (var marker in snapshot.Markers)
        {
            if (marker.Identity is { Rsi: RsiState.Verified } verified)
            {
                if (IsVerified(marker) && _states.TryGetValue(marker.Id, out var own) && own.Status == PlateStatus.Confirmed
                    && string.Equals(own.Name, verified.Handle, StringComparison.OrdinalIgnoreCase))
                    HandOverVerified(marker.Id, verified.Handle);
                else
                    DropKept(marker.Id);
            }

            if (marker.Status == PlateStatus.Confirmed && _states.TryGetValue(marker.Id, out var held))
            {
                if (ConfirmedReadDue(held, marker, nowMs) is { } due)
                    confirmed.Add((marker.Id, due, held.LastReadMs));
            }
            if (marker.Status is not (PlateStatus.Unconfirmed or PlateStatus.Unclear) || birthRead.Contains(marker.Id))
                continue;
            var dx = marker.X + marker.Width / 2.0 - centreX;
            var dy = marker.Y - centreY;
            var last = _states.TryGetValue(marker.Id, out var state) ? state.LastReadMs : double.NegativeInfinity;
            if (pixel && state is not null && Slowed(state, nowMs))
            {
                slowed++;
                continue;
            }

            list.Add(new ReadCandidate(marker.Id, marker.Status == PlateStatus.Unclear, Math.Sqrt(dx * dx + dy * dy), last));
        }

        _stats?.AddReadsSlowed(slowed);
        var slots = Math.Max(0, _settings.MaxReadsPerTick - birthRead.Count);
        var waitingFirst = _settings.ReadBacked
            ? confirmed.Where(c => c.Urgent).OrderBy(c => c.LastReadMs).ThenBy(c => c.Id).Take(slots).Select(c => c.Id).ToList()
            : new List<int>();
        var selected = ReadScheduler.Select(list, slots - waitingFirst.Count).ToList();
        var rereads = confirmed.Where(c => !waitingFirst.Contains(c.Id)).OrderByDescending(c => c.Urgent).ThenBy(c => c.LastReadMs).ThenBy(c => c.Id)
            .Take(Math.Max(0, slots - waitingFirst.Count - selected.Count)).Select(c => c.Id).ToHashSet();
        rereads.UnionWith(waitingFirst);
        selected.AddRange(rereads);
        var madeFrom = snapshot.NewFrameMs;
        var target = snapshot.NextFrameMs(nowMs);
        var readExpiryMs = RegionPlanner.OneTimeExpiryMs(_settings.ReadRequestMs, snapshot.NominalFrameIntervalMs, _settings);
        foreach (var id in selected)
        {
            if (snapshot.Find(id) is not { } marker)
                continue;
            if (_states.TryGetValue(id, out var known) && known.Status is PlateStatus.Confirmed or PlateStatus.Stopped && !rereads.Contains(id))
                continue;
            if (RegionPlanner.Crop(marker, target, _settings.ReadMarginPx * scale, width, height, _settings) is not { } crop)
                continue;
            var spec = new RequestSpec(PipelineGroup.Reads, RequestKind.ReadCrop, RegionPlanner.ToPixelRect(crop), _tick, madeFrom, nowMs, nowMs + readExpiryMs, true);
            updates.Add(new RequestUpdate(PipelineGroup.Reads, stamp, epoch, id, spec));
        }

        _pending = updates.Any(u => u is RequestUpdate) ? new PendingTick(_tick, nowMs, nowMs + readExpiryMs) : null;
        if (Trace.Line(_clock.NowMs, "rd", "prep") is { } prep)
        {
            prep.Int("tick", _tick).Int("candidates", list.Count).Int("slowed", slowed).Num("madeFrom", madeFrom).Array("asked");
            foreach (var update in updates)
                if (update is RequestUpdate asked)
                    prep.Item().Int("mid", asked.MarkerId).Box("crop", asked.Spec.Region);
            Trace!.Write(prep.EndArray().Text());
        }
        UpdateTiming.Send(_sink, updates, _clock, workStartMs, snapshot.NewFrameMs);
        return true;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060", Justification = "same Process signature as the other workers")]
    public void Process(IndexSnapshot snapshot, CapturedFrame frame, PipelineEnvironment env, SocialConfig config)
    {
        var workStartMs = _clock.NowMs;
        SyncEpoch(snapshot);
        if (_pending is not { } pending)
            return;
        _pending = null;
        ForgetEnded(snapshot);
        _judge.Config = config;
        _judge.NowMs = frame.FrameMs;
        _memory = snapshot.SessionMemory;
        _snapshot = snapshot;

        var updates = new List<IndexUpdate>();
        var freshnessMs = IndexModel.FreshnessLimitMs(snapshot, _settings);
        var readStart = Stopwatch.GetTimestamp();
        var reads = 0;
        var pixel = Pixel is not null;
        foreach (var region in frame.Regions)
        {
            if (region.Requester != PipelineGroup.Reads || region.Kind != RequestKind.ReadCrop || region.Tag != pending.Tick || !region.OneTime || region.Image.Empty())
                continue;
            if (snapshot.Find(region.MarkerId) is not { } marker)
                continue;
            var (px, py, _, _) = marker.Predict(frame.FrameMs, _settings);
            var item = new ReadItem(marker.Id, new CropImage(region.Image, region.Region, false), new PixelRect(px, py, marker.Width, marker.Height), marker.Height);
            ReadOne(ReadFrame.Of(frame), pending.Tick, item, marker, freshnessMs, updates, pixel ? env.WindowHeight : 0);
            reads++;
        }

        if (reads > 0)
            _stats?.AddReadTick(reads, _settings.MaxReadsPerTick, Elapsed(readStart));

        UpdateTiming.Send(_sink, updates, _clock, workStartMs, snapshot.NewFrameMs);
    }

    private HashSet<int> ReadBirthCrops(IndexSnapshot snapshot, double nowMs, bool pixel, List<IndexUpdate> updates)
    {
        var read = new HashSet<int>();
        if (BirthCrops is not { } crops)
            return read;
        _birthHeld.AddRange(crops.TakeAll());
        if (_birthHeld.Count == 0)
            return read;
        var freshnessMs = IndexModel.FreshnessLimitMs(snapshot, _settings);
        _snapshot = snapshot;
        for (var k = 0; k < _birthHeld.Count; k++)
        {
            var crop = _birthHeld[k];
            var usable = crop.Epoch == snapshot.Epoch && nowMs - crop.HandedMs <= _settings.BirthCropHoldMs;
            var marker = usable ? BirthMarker(snapshot, crop, read) : null;
            if (marker is null && usable)
                continue;
            _birthHeld.RemoveAt(k--);
            using (crop.Image)
            {
                if (marker is null || read.Count >= _settings.MaxReadsPerTick || marker.Status is not (PlateStatus.Unconfirmed or PlateStatus.Unclear)
                    || _states.TryGetValue(marker.Id, out var known) && known.ReadsTotal > 0
                    || snapshot.Requests.Any(r => r.MarkerId == marker.Id && r.Requester == PipelineGroup.Reads && r.Kind == RequestKind.ReadCrop))
                {
                    _stats?.AddBirthCropDropped();
                    continue;
                }

                var item = new ReadItem(marker.Id, new CropImage(crop.Image, crop.Region, false), crop.Line, crop.Line.Height);
                ReadOne(new ReadFrame(crop.Sequence, crop.FrameMs, crop.WindowWidth, crop.WindowHeight), _tick, item, marker, freshnessMs, updates, pixel ? crop.WindowHeight : 0, birth: true);
                read.Add(marker.Id);
            }
        }

        if (read.Count > 0)
            _stats?.AddBirthReads(read.Count);
        return read;
    }

    private static MarkerRecord? BirthMarker(IndexSnapshot snapshot, BirthCrop crop, HashSet<int> taken)
    {
        foreach (var marker in snapshot.Markers)
            if (marker.BornMs == crop.FrameMs && marker.BornLine == crop.Line && !taken.Contains(marker.Id))
                return marker;
        return null;
    }

    public void DropBirthCrops()
    {
        foreach (var crop in _birthHeld)
            crop.Image.Dispose();
        _birthHeld.Clear();
    }

    private bool Slowed(PlateState state, double nowMs) =>
        !state.EverNamed && state.ReadsTotal >= _settings.UnnamedFastReads && nowMs - state.LastReadMs < 1000.0 / _settings.UnnamedReadHz - 500.0 / _settings.PlateHz;

    private void ReadOne(
        ReadFrame frame, long tick, ReadItem item, MarkerRecord marker, double freshnessMs, List<IndexUpdate> updates, int pixelHeight, bool birth = false)
    {
        var frameMs = frame.FrameMs;
        if (!_states.TryGetValue(item.Id, out var state))
            _states[item.Id] = state = new PlateState(item.Id, frameMs);
        if (state.Status == PlateStatus.Confirmed && marker.Status == PlateStatus.Confirmed)
        {
            ReadConfirmed(state, item, marker, frameMs, updates, pixelHeight);
            return;
        }

        if (state.Status is PlateStatus.Confirmed or PlateStatus.Stopped)
            return;

        var onPixel = pixelHeight > 0 && Pixel is not null;
        var px = PixelReadTrace.None;
        ReadResult result;
        if (onPixel)
        {
            try
            {
                result = Pixel!.Read(item, pixelHeight, _settings, out px);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_pixelErrors.Add(ex.GetType().Name + ": " + ex.Message))
                    Faults.Write(_wall.UtcNow, "Pixel read path failed: " + ex.GetType().Name + ": " + ex.Message);
                px = PixelReadTrace.None;
                result = new ReadResult(ObservationClass.Unclear, PixelReadPath.Failed);
            }

            _stats?.AddPixelRead(px.FinderMs, px.ReaderMs);
        }
        else
        {
            result = new ReadResult(ObservationClass.Unclear, PixelReadPath.Failed);
        }

        if (onPixel && TakeBack(state, marker, result, frameMs, updates))
            return;
        KeepRead(frame, item, result);
        var background = _stats is not null || Trace is { Enabled: true }
            ? PlateBackground.Measure(item.Crop.Image, marker.Line.X - item.Crop.Origin.X, marker.Line.Y - item.Crop.Origin.Y, marker.Line.Width, marker.Line.Height)
            : null;
        if (background is { } bg)
            _stats?.AddBandRead(PlateBackground.BandOf(bg), result.Class == ObservationClass.Name);
        if (onPixel)
            _stats?.AddPixelDistance(px.Distance.Verdict);
        _stats?.AddLabelSign(result.Label);
        var nameBox = result.Rows is { Count: > 0 } rows ? rows[^1] : (PixelRect?)null;
        var observation = new ReadObservation(
            frameMs, frame.Sequence, result.Class, result.Name, result.O0 ?? Array.Empty<Detection.O0Glyph>(),
            nameBox?.Width ?? 0.0, result.Color, nameBox, result.Reason, item.LineHeight, result.Label, px.Rows);
        var counts = state.Recent.Count == 0 || state.Recent[^1].Frame != frame.Sequence;
        var ignoredBefore = state.IgnoredReads;
        var outcome = _policy.Apply(state, observation, tick, _memory);
        var progress = PublishProgress && counts ? ProgressOf(state, result, outcome, state.IgnoredReads != ignoredBefore) : null;
        if (progress is not null && progress != state.SentProgress)
        {
            state.SentProgress = progress;
            updates.Add(new ProgressUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, progress));
        }

        if (Trace.Line(_clock.NowMs, "rd", "read") is { } traced)
        {
            traced.Int("seq", frame.Sequence).Num("fms", frameMs).Int("tick", tick).Bool("birth", birth).Int("mid", item.Id).Str("st", marker.Status.ToString())
                .Box("line", marker.Line).Str("class", result.Class.ToString()).Str("name", result.Name).Str("reason", result.Reason)
                .Str("colour", result.Color?.ToString()).Int("rows", result.Rows?.Count ?? 0).Str("policy", outcome.Event.ToString()).Str("kind", outcome.Kind.ToString()).Str("decided", outcome.Name)
                .Bool("restored", outcome.Restored).Str("stateNow", state.Status.ToString()).Num("bg", background ?? double.NaN, 0)
                .Bool("everNamed", state.EverNamed).Int("readsTotal", state.ReadsTotal);
            if (pixelHeight > 0)
            {
                traced.Num("score", px.Score, 3).Int("fRows", px.Rows).Str("pxText", px.Text).Num("lp", px.LogP, 2).Num("pxMargin", px.Margin, 2)
                    .Num("finderMs", px.FinderMs, 2).Num("readerMs", px.ReaderMs, 2)
                    .Str("dist", px.Distance.Verdict).Str("distText", px.Distance.Text).Num("distMargin", px.Distance.Margin, 2).Num("distMs", px.Distance.Ms, 2);
                if (px.FinderRow is { } finderRow)
                    traced.Box("fRow", finderRow);
            }
            TraceLabel(traced, state, result);
            if (outcome.HeldBack)
                traced.Bool("heldBack", true);
            if (progress is not null)
                traced.Str("shown", progress.Letters).Int("agree", progress.Agreeing);
            if (result.Anchor is { } anchor)
                traced.Box("anchor", anchor);
            if (nameBox is { } box)
                traced.Box("nameBox", box);
            if (outcome.DuplicateOf is { } other)
                traced.Int("duplicateOf", other);
            Trace!.Write(traced.Text());
        }

        if (outcome.DuplicateOf is not null && outcome.Name is { } duplicate)
            ExcludeDuplicate(duplicate, outcome.DuplicateOf.Value, frameMs, updates);

        if (birth && onPixel && result.Class == ObservationClass.Unclear && result.Reason is ReadResult.NoDistanceLine or PixelReadPath.NoRows or PixelReadPath.NoPixelDistance)
        {
            updates.Add(new EndUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, EndReason.BirthRead));
            _states.Remove(state.Id);
            DropKept(state.Id);
            _stats?.AddBirthRefused();
            return;
        }

        if (!KeepsCrops(state))
            DropKept(state.Id);

        if (outcome.HeldBack && !state.HeldBack)
        {
            state.HeldBack = true;
            _stats?.AddLabelHeld();
        }

        if (outcome.Event == PolicyEvent.Stopped)
        {
            updates.Add(new StatusUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, PlateStatus.Stopped));
            _stats?.AddStopped();
            if (state.LabelReads >= _settings.LabelReads)
                _stats?.AddLabelStopped(named: false);
        }
        else if (outcome.Event == PolicyEvent.Confirmed && result.Anchor is { } anchor && result.Rows is { Count: > 0 } nameRows)
        {
            if (outcome.Restored)
            {
                _log.Write(_wall.UtcNow, $"Restored: {outcome.Name}");
                _stats?.AddRestored();
            }
            else if (_confirmedLogged.Add(outcome.Name!))
                _log.Write(_wall.UtcNow, $"Confirmed: {outcome.Name}");

            Confirm(state, outcome.Name!, item, anchor, nameRows, frameMs, updates);
            _stats?.AddConfirmed();
            if (outcome.Restored)
            {
                state.Disputed = true;
                state.LastVoteMs = frameMs;
            }
        }
        else if (state.Status is PlateStatus.Unconfirmed or PlateStatus.Unclear)
        {
            if (marker.Status != state.Status)
                updates.Add(new StatusUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, state.Status));
            if (result.Anchor is { } found && marker.Status != PlateStatus.Confirmed && frameMs - marker.LastFoundMs > freshnessMs)
                updates.Add(new PositionUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, found));
        }

        if (result.Color is { } colour && colour != marker.PlateColour)
            updates.Add(new PlateColourUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, colour));
    }

    private ReadProgress ProgressOf(PlateState state, ReadResult result, PolicyResult outcome, bool ignored)
    {
        var agreeing = 0;
        var recent = state.Recent;
        if (!ignored && outcome.Kind == ReadKind.Name && recent.Count > 0 && recent[^1] is { Kind: ReadKind.Name, Name: { } last })
        {
            for (var i = recent.Count - 1; i >= 0 && recent[i].Kind == ReadKind.Name && string.Equals(recent[i].Name, last, StringComparison.Ordinal); i--)
                agreeing++;
        }

        return new ReadProgress(
            ReadProgress.Mark(result.Name, result.LetterMargins, _settings.UnsureLetterMarginNats), outcome.Kind, string.IsNullOrEmpty(result.Reason) ? null : result.Reason,
            agreeing, _settings.ConfirmReads, ignored, outcome.HeldBack);
    }

    private void Confirm(PlateState state, string name, ReadItem item, PixelRect anchor, IReadOnlyList<PixelRect> rows, double frameMs, List<IndexUpdate> updates)
    {
        var (line, offset, rel) = MeasureOffsets(item, anchor, rows);
        updates.Add(new PositionUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, line));
        updates.Add(new ConfirmUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, name, offset, rel));
        state.Offsets.Clear();
        state.Offsets.Add((offset, rel));
        state.NameRows = rows.Count;
        if (Trace.Line(_clock.NowMs, "rd", "confirm") is { } traced)
            Trace!.Write(traced.Num("fms", frameMs).Int("mid", state.Id).Str("name", name).Box("line", line).Box("nameRel", offset).Box("plateRel", rel).Text());
    }

    private static (PixelRect Line, PixelRect NameRel, PixelRect PlateRel) MeasureOffsets(ReadItem item, PixelRect anchor, IReadOnlyList<PixelRect> rows)
    {
        var plate = Union(rows.Append(anchor));
        var nameBox = ClipToCrop(Union(rows), item.Crop);
        var centreX = anchor.X + anchor.Width / 2.0;
        var top = anchor.Y;
        var offset = new PixelRect(nameBox.X - centreX, nameBox.Y - top, nameBox.Width, nameBox.Height);
        var rel = new PixelRect(plate.X - centreX, plate.Y - top, plate.Width, plate.Height);
        return (anchor, offset, rel);
    }

    private bool? ConfirmedReadDue(PlateState state, MarkerRecord marker, double nowMs)
    {
        if (state.Status != PlateStatus.Confirmed)
            return null;
        if (!IsVerified(marker) && !_settings.ReadBacked)
            return null;
        var urgent = state.Disputed || (_settings.ReadBacked && !IndexModel.ReadBackedOk(marker, nowMs, _settings));
        var hz = urgent ? _settings.DisputedReadHz : _settings.ConfirmedReadHz;
        return nowMs - state.LastReadMs >= 1000.0 / hz - 500.0 / _settings.PlateHz ? urgent : null;
    }

    private static bool IsVerified(MarkerRecord marker) =>
        marker.Status == PlateStatus.Confirmed && marker.Name is { } name && marker.Identity is { Rsi: RsiState.Verified } identity
        && string.Equals(identity.Handle, name, StringComparison.OrdinalIgnoreCase);

    private void ReadConfirmed(PlateState state, ReadItem item, MarkerRecord marker, double frameMs, List<IndexUpdate> updates, int pixelHeight)
    {
        state.LastReadMs = frameMs;
        var onPixel = pixelHeight > 0 && Pixel is not null;
        var px = PixelReadTrace.None;
        ReadResult result;
        if (onPixel)
        {
            try
            {
                result = Pixel!.ReadIdentityByFinder(item, marker, NameplateDetectorSettings.Default.MinNameLength, state.NameRows, pixelHeight, _settings, out px);
                _stats?.AddIdentityPixelRead(px.FinderMs + px.ReaderMs);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_pixelErrors.Add(ex.GetType().Name + ": " + ex.Message))
                    Faults.Write(_wall.UtcNow, "Pixel identity read failed: " + ex.GetType().Name + ": " + ex.Message);
                result = new ReadResult(ObservationClass.Unclear, PixelReadPath.Failed);
            }
        }
        else
        {
            result = new ReadResult(ObservationClass.Unclear, PixelReadPath.Failed);
        }

        state.Note(result.Label, frameMs, px.Rows, _settings);
        _stats?.AddLabelSign(result.Label);
        if (_settings.ReadBacked && BackRead(state, marker, result, px, frameMs, updates))
            return;
        if (state.LabelReads >= _settings.LabelReads)
        {
            TakeNameOff(state, marker, frameMs, updates);
            return;
        }

        FollowOffsets(state, item, marker, result, frameMs, updates);
        if (result.Class == ObservationClass.Name && !(result.MinLetterMargin >= _settings.PixelNameMinMarginNats))
            result = result with { Class = ObservationClass.Unclear, Reason = PixelReadPath.LowMargin };
        if (IsVerified(marker))
            Weigh(state, marker, result, frameMs, updates);
    }

    private void FollowOffsets(PlateState state, ReadItem item, MarkerRecord marker, ReadResult result, double frameMs, List<IndexUpdate> updates)
    {
        if (!PixelReadPath.Agrees(marker, result) || !(result.MinLetterMargin >= _settings.PixelNameMinMarginNats)
            || result.Anchor is not { } anchor || result.Rows is not { Count: > 0 } rows || rows.Count != state.NameRows || marker.Name is not { } name || marker.NameRel is not { } stored)
            return;
        var (_, offset, rel) = MeasureOffsets(item, anchor, rows);
        var kept = state.Offsets;
        kept.Add((offset, rel));
        while (kept.Count > _settings.OffsetMedianReads)
            kept.RemoveAt(0);
        var nameRel = MedianBox(kept.Select(k => k.NameRel));
        var plateRel = MedianBox(kept.Select(k => k.PlateRel));
        if (Moved(nameRel, stored) < _settings.OffsetMoveMinPx && (marker.PlateRel is not { } plate || Moved(plateRel, plate) < _settings.OffsetMoveMinPx))
            return;
        updates.Add(new RemeasureUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, name, nameRel, plateRel));

        static PixelRect MedianBox(IEnumerable<PixelRect> boxes)
        {
            var list = boxes.ToList();
            return new PixelRect(Median(list.Select(b => b.X)), Median(list.Select(b => b.Y)), Median(list.Select(b => b.Width)), Median(list.Select(b => b.Height)));
        }

        static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            var mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        }

        static double Moved(PixelRect a, PixelRect b) =>
            Math.Max(Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)), Math.Max(Math.Abs(a.Width - b.Width), Math.Abs(a.Height - b.Height)));
    }

    private void TakeNameOff(PlateState state, MarkerRecord marker, double frameMs, List<IndexUpdate> updates)
    {
        _log.Write(_wall.UtcNow, $"Label: {marker.Name} was the last row of a label, not a player");
        var label = state.BackToReading(frameMs);
        label.Status = PlateStatus.Stopped;
        _states[state.Id] = label;
        updates.Add(new UnconfirmUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, Forget: true));
        updates.Add(new StatusUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, PlateStatus.Stopped));
        if (PublishProgress)
            updates.Add(new ProgressUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, new ReadProgress(null, ReadKind.Unclear, PixelReadPath.MultiWord, 0, _settings.ConfirmReads)));
        _stats?.AddStopped();
        _stats?.AddLabelStopped(named: true);
    }

    private static void TraceLabel(TraceLine traced, PlateState state, ReadResult result)
    {
        if (result.Label != LabelSign.None)
            traced.Str("label", result.Label.ToString());
        if (state.LabelReads > 0)
            traced.Int("labelReads", state.LabelReads);
    }

    private bool TakeBack(PlateState state, MarkerRecord marker, ReadResult result, double frameMs, List<IndexUpdate> updates)
    {
        if (_snapshot is not { } snapshot || result.Name is not { Length: > 0 } text || !(result.MinLetterMargin >= _settings.PixelNameMinMarginNats)
            || result.Class != ObservationClass.Name)
            return false;
        var folded = Detection.LookAlikes.FoldIdentity(text);
        var adapted = _settings.Adapt(snapshot.NominalFrameIntervalMs);
        MarkerRecord? lost = null;
        foreach (var other in snapshot.Markers)
        {
            if (other.Id == marker.Id || other.Status != PlateStatus.Confirmed || other.Name is not { } name || Detection.LookAlikes.FoldIdentity(name) != folded)
                continue;
            if (!other.IsLost(frameMs, adapted) || other.MissedFrames <= 0 || lost is not null)
                return false;
            lost = other;
        }

        if (lost is null)
            return false;
        updates.Add(new PositionUpdate(PipelineGroup.Reads, frameMs, _epoch, lost.Id, marker.Line, marker.DistanceWidth));
        updates.Add(new AgreedUpdate(PipelineGroup.Reads, frameMs, _epoch, lost.Id));
        updates.Add(new EndUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, EndReason.TakenBack));
        _states.Remove(state.Id);
        DropKept(state.Id);
        _stats?.AddTakeBack();
        if (Trace.Line(_clock.NowMs, "rd", "takeback") is { } traced)
            Trace!.Write(traced.Num("fms", frameMs).Int("mid", state.Id).Int("lostMid", lost.Id).Str("name", lost.Name).Num("margin", result.MinLetterMargin, 2)
                .Str("reason", result.Reason).Box("line", marker.Line).Box("from", lost.Line).Num("lostMs", frameMs - lost.LastFoundMs, 1).Text());
        return true;
    }

    private bool BackRead(PlateState state, MarkerRecord marker, ReadResult result, PixelReadTrace px, double frameMs, List<IndexUpdate> updates)
    {
        var cut = _settings.PixelNameMinMarginNats;
        var agrees = PixelReadPath.Agrees(marker, result) && result.MinLetterMargin >= cut;
        var waiting = !IndexModel.ReadBackedOk(marker, frameMs, _settings);
        if (agrees)
        {
            state.DisagreeRun = 0;
            updates.Add(new AgreedUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id));
        }
        else if (waiting)
        {
            state.DisagreeRun++;
        }

        var contradicts = _settings.FinderVotes && !agrees && result.MinLetterMargin >= cut && PixelReadPath.Contradicts(marker, result);
        if (contradicts)
        {
            updates.Add(new VoteUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id, _settings.VoteRead, "read"));
            _stats?.AddVoteEvidence("read");
        }

        _stats?.AddBackRead(agrees, waiting);
        if (Trace.Line(_clock.NowMs, "rd", "back") is { } traced)
        {
            traced.Num("fms", frameMs).Int("mid", state.Id).Str("confirmed", marker.Name).Str("class", result.Class.ToString()).Str("name", result.Name)
                .Str("reason", result.Reason).Num("margin", result.MinLetterMargin, 2).Bool("agrees", agrees).Bool("waiting", waiting)
                .Int("run", state.DisagreeRun).Bool("vote", contradicts).Int("fRows", px.Rows);
            if (px.Rows > 1)
                traced.Str("pxText", px.Text);
            TraceLabel(traced, state, result);
            Trace!.Write(traced.Text());
        }

        if (agrees || state.DisagreeRun < _settings.ReadBackedDisagreeReads || state.LabelReads >= _settings.LabelReads)
            return false;
        _states[state.Id] = state.BackToReading(frameMs);
        updates.Add(new UnconfirmUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id));
        _stats?.AddBackUnconfirmed();
        return true;
    }

    private void Weigh(PlateState state, MarkerRecord marker, ReadResult result, double frameMs, List<IndexUpdate> updates)
    {
        _stats?.AddIdentityRead();
        var strong = StrongLetters(marker, result);
        var disproved = strong >= _settings.StrongDisproofLetters;
        var ended = false;
        if (!disproved && state.Disputed && frameMs - state.LastVoteMs > _settings.DisputeEndMs)
        {
            state.Disputed = false;
            ended = true;
        }

        if (Trace.Line(_clock.NowMs, "rd", "belief") is { } traced)
            Trace!.Write(traced.Num("fms", frameMs).Int("mid", state.Id).Str("confirmed", marker.Name).Str("class", result.Class.ToString()).Str("name", result.Name)
                .Num("margin", result.MinLetterMargin, 2).Bool("disputed", state.Disputed).Bool("ended", ended).Int("strong", strong)
                .Str("margins", MarginsText(result.LetterMargins)).Str("disproved", disproved ? LookAlikes.FoldIdentity(result.Name!) : null).Text());

        if (!disproved)
            return;
        _log.Write(_wall.UtcNow, $"Identity: {marker.Name} disproved by one strong read ({strong} strong letters), read as {result.Name} on its plate");
        _states[state.Id] = state.BackToReading(frameMs);
        updates.Add(new UnconfirmUpdate(PipelineGroup.Reads, frameMs, _epoch, state.Id));
        _stats?.AddIdentityDisproved();
    }

    private int StrongLetters(MarkerRecord marker, ReadResult result)
    {
        if (marker.Name is null || result.Class != ObservationClass.Name || result.Name is not { Length: > 0 } read || result.LetterMargins is not { } margins
            || LookAlikes.FoldIdentity(read) == LookAlikes.FoldIdentity(marker.Name) || _names.IsNotFound(read) || _judge.Classify(read) != NameClass.Valid)
            return 0;
        return IdentityEvidence.StrongDifferences(marker.Name, read, margins, _settings.StrongLetterMarginNats);
    }

    private static string? MarginsText(IReadOnlyList<double>? margins) =>
        margins is null ? null : string.Join(" ", margins.Select(m => double.IsFinite(m) ? m.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "nan"));

    private void ExcludeDuplicate(string name, int otherId, double frameMs, List<IndexUpdate> updates)
    {
        if (_session.TryAdd(name))
            _log.Write(_wall.UtcNow, $"Session exclusion: {name} (seen on 2+ white nameplates)");
        foreach (var other in _states.Values)
        {
            var named = other.Status == PlateStatus.Confirmed && other.Name is { } known && string.Equals(known, name, StringComparison.OrdinalIgnoreCase);
            if (!named && !(other.Id == otherId && other.Status == PlateStatus.Confirmed))
                continue;
            other.Status = PlateStatus.Stopped;
            updates.Add(new StatusUpdate(PipelineGroup.Reads, frameMs, _epoch, other.Id, PlateStatus.Stopped));
            _stats?.AddStopped();
        }
    }

    private void ReturnNotFoundToReading(IndexSnapshot snapshot, double stamp, int epoch, List<IndexUpdate> updates)
    {
        foreach (var marker in snapshot.Markers)
        {
            if (marker.Status != PlateStatus.Confirmed || marker.Name is not { } name || marker.Identity is not { Rsi: RsiState.NotFound } identity)
                continue;
            if (!string.Equals(identity.Handle, name, StringComparison.OrdinalIgnoreCase))
                continue;
            var known = _states.TryGetValue(marker.Id, out var state);
            if (known && state!.Status == PlateStatus.Stopped)
                continue;
            _states[marker.Id] = known ? state!.BackToReading(double.NegativeInfinity) : new PlateState(marker.Id, stamp) { EverNamed = true };
            updates.Add(new UnconfirmUpdate(PipelineGroup.Reads, stamp, epoch, marker.Id));
        }
    }

    private static double Stamp(IndexSnapshot snapshot, double nowMs) => double.IsFinite(snapshot.NewFrameMs) ? snapshot.NewFrameMs : nowMs;

    private void SyncEpoch(IndexSnapshot snapshot)
    {
        if (snapshot.Epoch == _epoch)
            return;
        _epoch = snapshot.Epoch;
        foreach (var id in _kept.Keys.ToList())
            FlushKept(id);
        _states.Clear();
        _duplicates.Clear();
        _judge.ForgetMemo();
        _pending = null;
    }

    private void ForgetEnded(IndexSnapshot snapshot)
    {
        if (_states.Count == 0)
            return;
        foreach (var id in _states.Keys.ToList())
        {
            if (snapshot.Find(id) is not null)
                continue;
            FlushKept(id);
            _states.Remove(id);
            _duplicates.Forget(id);
        }
    }

    private void KeepRead(ReadFrame frame, ReadItem item, ReadResult result)
    {
        if ((KeepCrop is null && KeepVerifiedCrop is null) || item.Crop.Image.Empty())
            return;
        if (!_kept.TryGetValue(item.Id, out var list))
            _kept[item.Id] = list = new List<KeptRead>();
        if (list.Count >= _settings.ReadCropsPerPlate)
            return;
        var text = result.Name is { Length: > 0 } name ? name : string.IsNullOrEmpty(result.Reason) ? result.Class.ToString() : result.Class + "-" + result.Reason;
        list.Add(new KeptRead(item.Crop.Image.Clone(), text, result.Name is { Length: > 0 } ? result.Name : null, item.Crop.Origin, frame.WindowWidth, frame.WindowHeight));
    }

    private bool KeepsCrops(PlateState state) =>
        state.Status != PlateStatus.Stopped || state.IgnoredReads >= _settings.IgnoredReadsLimit || (state.EverNamed && state.LabelReads >= _settings.LabelReads);

    private void FlushKept(int id)
    {
        if (!_kept.Remove(id, out var list))
            return;
        var handOver = list.Count > 0 && (!_states.TryGetValue(id, out var state) || KeepsCrops(state));
        if (handOver && list.Exists(kept => kept.Name is { } name && IsUnknown(name, _settings.UnknownReadDistance)))
        {
            handOver = _unknownCropsHanded < _settings.ReadCropsUnknownPerRun;
            if (handOver)
                _unknownCropsHanded += list.Count;
        }

        for (var i = 0; i < list.Count; i++)
        {
            var kept = list[i];
            if (handOver && KeepCrop is { } keep)
            {
                var text = FileText(kept.Text);
                var r = kept.Region;
                keep(kept.Image, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{id}_{i + 1}_{text}_x{r.X}y{r.Y}w{r.Width}h{r.Height}_win{kept.WindowWidth}x{kept.WindowHeight}"));
            }

            kept.Image.Dispose();
        }
    }

    private void HandOverVerified(int id, string handle)
    {
        if (!_kept.Remove(id, out var list))
            return;
        _verifiedHanded.TryGetValue(handle, out var handed);
        var label = FileText(handle);
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var kept = list[i];
                if (KeepVerifiedCrop is not { } keep || kept.Name is null || handed >= _settings.VerifiedCropsPerName)
                    continue;
                if (string.Equals(kept.Name, handle, StringComparison.OrdinalIgnoreCase) != (pass == 0))
                    continue;
                var r = kept.Region;
                keep(kept.Image, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{label}~{id}_{i + 1}_{FileText(kept.Text)}_x{r.X}y{r.Y}w{r.Width}h{r.Height}_win{kept.WindowWidth}x{kept.WindowHeight}"));
                handed++;
            }
        }

        foreach (var kept in list)
            kept.Image.Dispose();
        _verifiedHanded[handle] = handed;
    }

    private static string FileText(string text) => new(text.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());

    public static bool IsUnknown(string name, int maxEdits)
    {
        const string unknown = "UNKNOWN";
        if (Math.Abs(name.Length - unknown.Length) > maxEdits)
            return false;
        var row = new int[unknown.Length + 1];
        for (var j = 0; j < row.Length; j++)
            row[j] = j;
        for (var i = 1; i <= name.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= unknown.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (char.ToUpperInvariant(name[i - 1]) == unknown[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[unknown.Length] <= maxEdits;
    }

    public void DropAllKept()
    {
        foreach (var id in _kept.Keys.ToList())
            DropKept(id);
    }

    private void DropKept(int id)
    {
        if (!_kept.Remove(id, out var list))
            return;
        foreach (var kept in list)
            kept.Image.Dispose();
    }

    private static PixelRect ClipToCrop(PixelRect box, CropImage crop)
    {
        var left = Math.Max(0, (int)Math.Round(box.X - crop.Origin.X));
        var top = Math.Max(0, (int)Math.Round(box.Y - crop.Origin.Y));
        var right = Math.Min(crop.Image.Width, (int)Math.Round(box.X - crop.Origin.X) + (int)Math.Round(box.Width));
        var bottom = Math.Min(crop.Image.Height, (int)Math.Round(box.Y - crop.Origin.Y) + (int)Math.Round(box.Height));
        if (right <= left || bottom <= top)
            return box;
        return new PixelRect(left + crop.Origin.X, top + crop.Origin.Y, right - left, bottom - top);
    }

    private static PixelRect Union(IEnumerable<PixelRect> rects)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var r in rects)
        {
            left = Math.Min(left, r.X);
            top = Math.Min(top, r.Y);
            right = Math.Max(right, r.Right);
            bottom = Math.Max(bottom, r.Bottom);
        }

        return PixelRect.FromEdges(left, top, right, bottom);
    }

    private static double Elapsed(long startTicks) => (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
}
