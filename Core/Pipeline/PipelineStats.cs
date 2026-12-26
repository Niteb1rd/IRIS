using System.Globalization;
using Iris.Core.Detection;

namespace Iris.Core.Pipeline;

public enum PipelineGroup
{
    Tracking,
    Stopped,
    Reads,
    Scan,
    Render,
    Capture,
    Index,
    Cache,
    Mining,
    Assay,
}

public sealed class PipelineStats
{
    public const int GroupCount = 10;

    private readonly double[] _busyMs = new double[GroupCount];
    private readonly int[] _skipped = new int[GroupCount];
    private readonly Lock _gate = new();
    private readonly List<double> _scanMs = new();
    private readonly List<double> _miningSearchMs = new();
    private readonly List<double> _miningReadMs = new();
    private int _miningLocks;
    private int _miningLowerLocks;
    private int _miningNoNumber;
    private int _lossMining, _lossMiningUnsure, _lossOverCap;
    private readonly List<double> _assayLookMs = new();
    private int _assayPanels;
    private int _assayNumbers;
    private int _assayCounted;
    private int _assayPassedOver;
    private readonly List<double> _scanReadMs = new();
    private readonly List<double> _scanChecksMs = new();
    private readonly List<double> _checkEachMs = new();
    private int _checksMost;
    private readonly List<double> _trackFindMs = new();
    private readonly List<double> _trackRestMs = new();
    private int _scanUnavailable;
    private int _scanPaused;
    private readonly List<double> _readMs = new();
    private readonly List<double> _trackMs = new();
    private readonly List<double> _captureDelayMs = new();
    private int _plateTicks;
    private int _readTicks;
    private int _pixelReads, _readsSlowed;
    private int _birthReads, _birthCropsDropped, _birthRefused, _newbornMissed;
    private int _pixelChecks, _pixelChecksFound, _pixelChecksOwn, _pixelChecksDistanceFailed, _pixelChecksDistanceFailedFound, _pixelChecksDistanceFailedOwn;
    private readonly List<double> _pixelCheckMs = new();
    private int _pxDistPass, _pxDistFormat, _pxDistMargin, _pxDistNoRead;
    private int _plateChecks, _plateChecksPassed, _stoppedChecks, _stoppedChecksPassed, _checksSkipped;
    private readonly List<double> _plateCheckMs = new();
    private int _identityPixelReads, _backReads, _backAgreed, _backWaiting, _backUnconfirmed;
    private readonly List<double> _identityPixelMs = new();
    private int _labelReads, _rowsAbove, _labelStopped, _labelNamed, _labelHeld;

    private int _ftSteps, _ftHits, _ftLostSkipped, _takeBacks, _voteRead, _voteShape;
    private readonly List<double> _ftMs = new();
    private readonly List<double> _pixelFinderMs = new(), _pixelReaderMs = new();
    private int _reads;
    private int _saturated;
    private int _unavailable;
    private int _endConfirmedReads;
    private int _endConfirmedNoTracking;
    private int _endUnconfirmed;
    private int _restored;
    private int _identityReads;
    private int _identityDisproved;
    private int _boundaryEnds;
    private int _confirmed;
    private int _stopped;
    private long _markerSum;
    private int _markerMax;
    private int _markerSamples;
    private long _attempts;
    private long _found;
    private long _confirmedAttempts;
    private long _confirmedFound;
    private string _captureMethodText = "window (WGC)";
    private int _follows, _followEligible;
    private const int Bands = 5;
    private readonly int[] _bandReads = new int[Bands], _bandReadNames = new int[Bands];
    private readonly int[] _bandTracks = new int[Bands], _bandTracksFound = new int[Bands];
    private readonly int[] _bandChecks = new int[Bands], _bandChecksPassed = new int[Bands];
    private double _windowStartMs;
    private readonly double[] _wishMs = new double[Enum.GetValues<PictureWish>().Length];
    private PictureWish _wish;
    private double _wishSinceMs = double.NaN;
    private int _gameFrames;
    private double _firstGameFrameMs;
    private double _lastGameFrameMs;
    private int _trackedFrames;
    private int _lateFrames;
    private int _readbackFull, _readbackFramesGivenUp, _readbackScansSkipped, _readbackScansGivenUp;
    private double _lateWorstMs;

    public PipelineStats(double startMs) => _windowStartMs = startMs;

    public int Scans
    {
        get
        {
            lock (_gate)
                return _scanMs.Count;
        }
    }

    public int Reads
    {
        get
        {
            lock (_gate)
                return _reads;
        }
    }

    public int Restored
    {
        get
        {
            lock (_gate)
                return _restored;
        }
    }

    public int Confirmed
    {
        get
        {
            lock (_gate)
                return _confirmed;
        }
    }

    public int Skipped(PipelineGroup group)
    {
        lock (_gate)
            return _skipped[(int)group];
    }

    public double BusyMs(PipelineGroup group)
    {
        lock (_gate)
            return _busyMs[(int)group];
    }

    public static double CpuShare(double busyMs, double windowMs) => windowMs > 0.0 ? 100.0 * busyMs / windowMs : 0.0;

    public void AddMiningSearch(double ms)
    {
        lock (_gate)
            _miningSearchMs.Add(ms);
    }

    public void AddMiningRead(double ms)
    {
        lock (_gate)
            _miningReadMs.Add(ms);
    }

    public void AddMiningLock(int rank)
    {
        lock (_gate)
        {
            _miningLocks++;
            if (rank > 1)
                _miningLowerLocks++;
        }
    }

    public void AddMiningFindWithoutNumber()
    {
        lock (_gate)
            _miningNoNumber++;
    }

    public void AddAssayLook(double ms, bool panel, bool number)
    {
        lock (_gate)
        {
            _assayLookMs.Add(ms);
            if (panel)
                _assayPanels++;
            if (number)
                _assayNumbers++;
        }
    }

    public void AddAssayCounted()
    {
        lock (_gate)
            _assayCounted++;
    }

    public void AddAssayPassedOver()
    {
        lock (_gate)
            _assayPassedOver++;
    }

    public void AddLossGroup(bool unsure, bool written)
    {
        lock (_gate)
        {
            if (!written)
                _lossOverCap++;
            else if (unsure)
                _lossMiningUnsure++;
            else
                _lossMining++;
        }
    }

    public void AddWish(PictureWish wish, double nowMs)
    {
        lock (_gate)
        {
            CloseWish(nowMs);
            _wish = wish;
        }
    }

    private void CloseWish(double nowMs)
    {
        if (nowMs > _wishSinceMs)
            _wishMs[(int)_wish] += nowMs - _wishSinceMs;
        _wishSinceMs = nowMs;
    }

    private string WishText()
    {
        var all = _wishMs.Sum();
        if (!(all > 0.0))
            return string.Empty;
        double Share(PictureWish wish) => 100.0 * _wishMs[(int)wish] / all;
        return string.Create(CultureInfo.InvariantCulture,
            $"pictures wanted: every frame {Share(PictureWish.Every):0} % of the time, the next one {Share(PictureWish.Next):0} %, at a thread's rate {Share(PictureWish.AtRate):0} %, none {Share(PictureWish.None):0} %; ");
    }

    public void AddGameFrame(double frameMs)
    {
        lock (_gate)
        {
            if (_gameFrames == 0)
                _firstGameFrameMs = frameMs;
            _lastGameFrameMs = frameMs;
            _gameFrames++;
        }
    }

    public void AddCaptureDelay(double milliseconds)
    {
        if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds))
            return;
        lock (_gate)
            _captureDelayMs.Add(milliseconds);
    }

    public void AddLateFrame(double delayMs)
    {
        if (!double.IsFinite(delayMs))
            return;
        lock (_gate)
        {
            _lateFrames++;
            _lateWorstMs = Math.Max(_lateWorstMs, delayMs);
        }
    }

    public void AddReadbackFull()
    {
        lock (_gate)
            _readbackFull++;
    }

    public void AddReadbackFrameGivenUp()
    {
        lock (_gate)
            _readbackFramesGivenUp++;
    }

    public void AddReadbackScanSkipped()
    {
        lock (_gate)
            _readbackScansSkipped++;
    }

    public void AddReadbackScanGivenUp()
    {
        lock (_gate)
            _readbackScansGivenUp++;
    }

    public void AddTrackedFrame()
    {
        lock (_gate)
            _trackedFrames++;
    }

    public void AddPlateTick()
    {
        lock (_gate)
            _plateTicks++;
    }

    public void AddSkipped(PipelineGroup group)
    {
        lock (_gate)
            _skipped[(int)group]++;
    }

    public void AddBusy(PipelineGroup group, double milliseconds)
    {
        if (!(milliseconds > 0.0))
            return;
        lock (_gate)
            _busyMs[(int)group] += milliseconds;
    }

    public void AddUnavailable()
    {
        lock (_gate)
            _unavailable++;
    }

    public void AddScan(double milliseconds)
    {
        lock (_gate)
            _scanMs.Add(milliseconds);
    }

    public void AddScanChecks(double milliseconds, IReadOnlyCollection<double> eachMs)
    {
        lock (_gate)
        {
            _scanChecksMs.Add(milliseconds);
            _checkEachMs.AddRange(eachMs);
            _checksMost = Math.Max(_checksMost, eachMs.Count);
        }
    }

    public void AddTrackParts(double findMs, double restMs)
    {
        lock (_gate)
        {
            _trackFindMs.Add(findMs);
            _trackRestMs.Add(restMs);
        }
    }

    public IReadOnlyList<(string Stage, int Count, double AverageMs, double P95Ms)> TimingRows()
    {
        lock (_gate)
        {
            (string, int, double, double) Row(string stage, List<double> values) => (stage, values.Count, Average(values), LiveStats.Percentile95(values));
            return new[]
            {
                Row("scan", _scanMs), Row("scan checks", _scanChecksMs), Row("scan check each", _checkEachMs), Row("reads", _readMs), Row("tracking", _trackMs), Row("tracking find", _trackFindMs),
                Row("tracking rest", _trackRestMs),
            };
        }
    }

    public void AddFollows(int follows, int eligible)
    {
        if (eligible <= 0)
            return;
        lock (_gate)
        {
            _follows += follows;
            _followEligible += eligible;
        }
    }

    public void AddScanRead(double milliseconds)
    {
        if (!double.IsFinite(milliseconds))
            return;
        lock (_gate)
        {
            if (_scanReadMs.Count < IndexCounters.MaxSamples)
                _scanReadMs.Add(milliseconds);
        }
    }

    public void AddScanUnavailable()
    {
        lock (_gate)
            _scanUnavailable++;
    }

    public void AddScanPaused()
    {
        lock (_gate)
            _scanPaused++;
    }

    public void AddReadTick(int reads, int budget, double milliseconds)
    {
        if (reads <= 0)
            return;
        lock (_gate)
        {
            _readTicks++;
            _reads += reads;
            if (reads >= budget)
                _saturated++;
            _readMs.Add(milliseconds);
        }
    }

    public void AddPixelRead(double finderMs, double readerMs)
    {
        lock (_gate)
        {
            _pixelReads++;
            if (finderMs > 0)
                _pixelFinderMs.Add(finderMs);
            if (readerMs > 0)
                _pixelReaderMs.Add(readerMs);
        }
    }

    public void AddBirthReads(int count)
    {
        lock (_gate)
            _birthReads += count;
    }

    public void AddBirthRefused()
    {
        lock (_gate)
            _birthRefused++;
    }

    public void AddNewbornMissed()
    {
        lock (_gate)
            _newbornMissed++;
    }

    public int NewbornMissed
    {
        get
        {
            lock (_gate)
                return _newbornMissed;
        }
    }

    public void AddPixelCheck(bool found, bool passed, bool distanceRead, double ms)
    {
        lock (_gate)
        {
            _pixelChecks++;
            _pixelChecksFound += found ? 1 : 0;
            _pixelChecksOwn += passed ? 1 : 0;
            if (!distanceRead)
            {
                _pixelChecksDistanceFailed++;
                _pixelChecksDistanceFailedFound += found ? 1 : 0;
                _pixelChecksDistanceFailedOwn += passed ? 1 : 0;
            }

            _pixelCheckMs.Add(ms);
        }
    }

    public void AddPixelDistance(string verdict)
    {
        lock (_gate)
        {
            switch (verdict)
            {
                case "pass":
                    _pxDistPass++;
                    break;
                case "format":
                    _pxDistFormat++;
                    break;
                case "margin":
                    _pxDistMargin++;
                    break;
                case "noread":
                    _pxDistNoRead++;
                    break;
            }

        }
    }

    public void AddPlateCheck(PlateStatus status, bool passed, double ms)
    {
        lock (_gate)
        {
            if (status == PlateStatus.Stopped)
            {
                _stoppedChecks++;
                _stoppedChecksPassed += passed ? 1 : 0;
            }
            else
            {
                _plateChecks++;
                _plateChecksPassed += passed ? 1 : 0;
            }

            _plateCheckMs.Add(ms);
        }
    }

    public void AddCheckSkipped()
    {
        lock (_gate)
            _checksSkipped++;
    }

    public void AddIdentityPixelRead(double ms)
    {
        lock (_gate)
        {
            _identityPixelReads++;
            _identityPixelMs.Add(ms);
        }
    }

    public void AddBackRead(bool agreed, bool waiting)
    {
        lock (_gate)
        {
            _backReads++;
            _backAgreed += agreed ? 1 : 0;
            _backWaiting += waiting ? 1 : 0;
        }
    }

    public void AddFinderTrack(int steps, int hits, int lostSkipped, double ms)
    {
        lock (_gate)
        {
            _ftSteps += steps;
            _ftHits += hits;
            _ftLostSkipped += lostSkipped;
            if (steps > 0)
                _ftMs.Add(ms);
        }
    }

    public void AddTakeBack()
    {
        lock (_gate)
            _takeBacks++;
    }

    public void AddVoteEvidence(string kind)
    {
        lock (_gate)
        {
            if (kind == "read")
                _voteRead++;
            else
                _voteShape++;
        }
    }

    public void AddBackUnconfirmed()
    {
        lock (_gate)
            _backUnconfirmed++;
    }

    public void AddLabelSign(LabelSign sign)
    {
        if (sign == LabelSign.None)
            return;
        lock (_gate)
        {
            if (sign == LabelSign.RowAbove)
                _rowsAbove++;
            else
                _labelReads++;
        }
    }

    public void AddLabelStopped(bool named)
    {
        lock (_gate)
        {
            _labelStopped++;
            if (named)
                _labelNamed++;
        }
    }

    public void AddLabelHeld()
    {
        lock (_gate)
            _labelHeld++;
    }

    public void AddBirthCropDropped()
    {
        lock (_gate)
            _birthCropsDropped++;
    }

    public void AddReadsSlowed(int count)
    {
        if (count <= 0)
            return;
        lock (_gate)
            _readsSlowed += count;
    }

    public void AddEndConfirmedReads()
    {
        lock (_gate)
            _endConfirmedReads++;
    }

    public void AddEndConfirmedNoTracking()
    {
        lock (_gate)
            _endConfirmedNoTracking++;
    }

    public void AddEndUnconfirmed()
    {
        lock (_gate)
            _endUnconfirmed++;
    }

    public void AddRestored()
    {
        lock (_gate)
            _restored++;
    }

    public void AddIdentityRead()
    {
        lock (_gate)
            _identityReads++;
    }

    public void AddIdentityDisproved()
    {
        lock (_gate)
            _identityDisproved++;
    }

    public void AddBoundaryEnd()
    {
        lock (_gate)
            _boundaryEnds++;
    }

    public void AddConfirmed()
    {
        lock (_gate)
            _confirmed++;
    }

    public void AddStopped()
    {
        lock (_gate)
            _stopped++;
    }

    public void AddMarkers(int tracked)
    {
        lock (_gate)
        {
            _markerSum += tracked;
            _markerSamples++;
            _markerMax = Math.Max(_markerMax, tracked);
        }
    }

    public void AddTrackTick(double milliseconds, int attempts, int found, int confirmedAttempts = 0, int confirmedFound = 0)
    {
        lock (_gate)
        {
            _trackMs.Add(milliseconds);
            _attempts += Math.Max(0, attempts);
            _found += Math.Max(0, found);
            _confirmedAttempts += Math.Max(0, confirmedAttempts);
            _confirmedFound += Math.Max(0, confirmedFound);
        }
    }

    public string CaptureMethodText
    {
        get
        {
            lock (_gate)
                return _captureMethodText;
        }
        set
        {
            lock (_gate)
                _captureMethodText = value;
        }
    }

    public void AddBandRead(BackgroundBand band, bool name)
    {
        lock (_gate)
        {
            _bandReads[(int)band]++;
            if (name)
                _bandReadNames[(int)band]++;
        }
    }

    public void AddBandTrack(BackgroundBand band, bool found)
    {
        lock (_gate)
        {
            _bandTracks[(int)band]++;
            if (found)
                _bandTracksFound[(int)band]++;
        }
    }

    public void AddBandCheck(BackgroundBand band, bool passed)
    {
        lock (_gate)
        {
            _bandChecks[(int)band]++;
            if (passed)
                _bandChecksPassed[(int)band]++;
        }
    }

    public void Restart(double nowMs)
    {
        TakeSummary(nowMs, 0, 0, 0);
        lock (_gate)
            _wishSinceMs = double.NaN;
    }

    public bool IsDue(double nowMs, double everyMs)
    {
        lock (_gate)
            return nowMs - _windowStartMs >= everyMs;
    }

    public string TakeSummary(double nowMs, int markersNow, int confirmedNow, int budget, IndexCounts? index = null)
    {
        lock (_gate)
        {
            var seconds = Math.Max(0.0, nowMs - _windowStartMs) / 1000.0;
            var inv = CultureInfo.InvariantCulture;
            var use = _readTicks == 0 ? 0.0 : (double)_reads / _readTicks;
            var markerAverage = _markerSamples == 0 ? 0.0 : (double)_markerSum / _markerSamples;
            var share = _attempts == 0 ? 0.0 : 100.0 * _found / _attempts;
            var confirmedShare = _confirmedAttempts == 0 ? 0.0 : 100.0 * _confirmedFound / _confirmedAttempts;
            var gameRate = LiveStats.FrameRate(_gameFrames, _firstGameFrameMs, _lastGameFrameMs);
            var trackedRate = seconds > 0 ? _trackedFrames / seconds : 0.0;
            CloseWish(nowMs);
            var line = string.Concat(
                string.Create(inv, $"Live detection: {_scanMs.Count} scans in {seconds:0} s (average {Average(_scanMs):0.0} ms, p95 {LiveStats.Percentile95(_scanMs):0.0} ms, longest scan {Max(_scanMs):0.0} ms; scan region read after publish: average {Average(_scanReadMs):0.0} ms, p95 {LiveStats.Percentile95(_scanReadMs):0.0} ms, {_scanUnavailable} scan ticks without the scan region, {_scanPaused} paused while newborn markers were undecided), scan marker checks (average / p95) {Average(_scanChecksMs):0.0} / {LiveStats.Percentile95(_scanChecksMs):0.0} ms "),
                string.Create(inv, $"(one check {Average(_checkEachMs):0.00} / {LiveStats.Percentile95(_checkEachMs):0.00} ms, at most {_checksMost} checks a tick), "),
                string.Create(inv, $"{_reads} plate reads in {_readTicks} of {_plateTicks} plate ticks (budget use {use:0.0} of {budget} per tick, {_saturated} ticks at the budget, average {Average(_readMs):0.0} ms, p95 {LiveStats.Percentile95(_readMs):0.0} ms, longest read tick {Max(_readMs):0.0} ms), "),
                _birthReads + _birthCropsDropped == 0 ? string.Empty
                    : string.Create(inv, $"first reads from the birth frame {_birthReads} ({_birthCropsDropped} birth crops not used, {_birthRefused} births refused); "),
                _newbornMissed == 0 ? string.Empty : string.Create(inv, $"newborn markers ended by a missed first tracking step {_newbornMissed}; "),
                _pixelChecks == 0 ? string.Empty
                    : string.Create(inv, $"pixel checks of confirmed plates {_pixelChecks}: plate found {_pixelChecksFound}, passed (own name read, every letter past the cut) {_pixelChecksOwn}; where the distance read failed {_pixelChecksDistanceFailed}: plate found {_pixelChecksDistanceFailedFound}, passed {_pixelChecksDistanceFailedOwn}; time average {Average(_pixelCheckMs):0.0} ms, p95 {LiveStats.Percentile95(_pixelCheckMs):0.0} ms; "),
                _pxDistPass + _pxDistFormat + _pxDistMargin + _pxDistNoRead == 0 ? string.Empty
                    : string.Create(inv, $"pixel distance reads: {_pxDistPass} passed, {_pxDistFormat} not in the format, {_pxDistMargin} under the margin cut, {_pxDistNoRead} not read; "),
                _plateChecks + _stoppedChecks + _checksSkipped == 0 ? string.Empty
                    : string.Create(inv, $"pixel checks of other markers {_plateChecks} ({_plateChecksPassed} passed), of stopped markers {_stoppedChecks} ({_stoppedChecksPassed} passed), time average {Average(_plateCheckMs):0.0} ms, p95 {LiveStats.Percentile95(_plateCheckMs):0.0} ms; confirmed checks skipped (tracked and read-backed) {_checksSkipped}; "),
                _backReads == 0 ? string.Empty
                    : string.Create(inv, $"read-backed brackets: {_backReads} reads of confirmed plates ({_identityPixelReads} on the pixel path, average {Average(_identityPixelMs):0.0} ms), {_backAgreed} agreed, {_backWaiting} while the bracket waited, {_backUnconfirmed} plates un-confirmed; "),
                _labelReads + _rowsAbove + _labelStopped + _labelHeld == 0 ? string.Empty
                    : string.Create(inv, $"labels: {_labelReads} label reads, {_rowsAbove} reads with a row above that was not the name's, {_labelStopped} plates stopped as labels ({_labelNamed} with a confirmed name), {_labelHeld} plates whose name waited; "),
                _ftSteps + _ftLostSkipped + _takeBacks == 0 ? string.Empty
                    : string.Create(inv, $"finder tracking: {_ftSteps} finder steps of tracked plates, {_ftHits} placed, {_ftLostSkipped} lost plates not searched, {_takeBacks} taken back by a read; finder per tick average {Average(_ftMs):0.0} ms, p95 {LiveStats.Percentile95(_ftMs):0.0} ms; contradiction votes: {_voteRead} reads, {_voteShape} shapes; "),
                _pixelReads + _readsSlowed == 0 ? string.Empty
                    : string.Create(inv, $"pixel read path: {_pixelReads} reads, {_readsSlowed} unnamed markers not read (slowed); step times (average / p95): finder window {Average(_pixelFinderMs):0.0} / {LiveStats.Percentile95(_pixelFinderMs):0.0} ms, reader {Average(_pixelReaderMs):0.0} / {LiveStats.Percentile95(_pixelReaderMs):0.0} ms; "),
                string.Create(inv, $"ticks skipped (worker busy): reads {_skipped[(int)PipelineGroup.Reads]}, scan {_skipped[(int)PipelineGroup.Scan]}; {_unavailable} without a picture; "),
                string.Create(inv, $"markers tracked {markerAverage:0.0} on average, at most {_markerMax}, {markersNow} now; ended by the marker check: {_endConfirmedReads} confirmed plates by failed distance reads, {_endConfirmedNoTracking} confirmed plates by no tracking hits, {_endUnconfirmed} unconfirmed markers by checks; {_boundaryEnds} left the boundary, {_confirmed} confirmed ({confirmedNow} now), {_restored} restored, {_stopped} stopped; "),
                string.Create(inv, $"identity: {_identityReads} reads of verified plates, {_identityDisproved} disproved by a strong read; "),
                string.Create(inv, $"tracking: {_trackMs.Count} ticks, average {Average(_trackMs):0.000} ms, p95 {LiveStats.Percentile95(_trackMs):0.000} ms, {share:0.0} % of {_attempts} distance lines found; tracking parts (average / p95): follows and finder steps {Average(_trackFindMs):0.000} / {LiveStats.Percentile95(_trackFindMs):0.000} ms, rest {Average(_trackRestMs):0.000} / {LiveStats.Percentile95(_trackRestMs):0.000} ms; "),
                string.Create(inv, $"confirmed plates: distance line found {confirmedShare:0.0} % of {_confirmedAttempts} tracking attempts; template follows {_follows} of {_followEligible} plates' frames that could take one; "),
                BandText(),
                string.Create(inv, $"capture: {_captureMethodText}, delay average {Average(_captureDelayMs):0.0} ms, p95 {LiveStats.Percentile95(_captureDelayMs):0.0} ms, late frames {_lateFrames}, worst {_lateWorstMs:0} ms; region readback: {_readbackFull} pictures dropped with every copy batch busy, {_readbackFramesGivenUp} frames given up, {_readbackScansSkipped} scan regions skipped, {_readbackScansGivenUp} given up; "),
                WishText(),
                string.Create(inv, $"captured ~{gameRate:0}/s, tracked ~{trackedRate:0}/s; "),
                string.Create(inv, $"mining: {_miningSearchMs.Count} searches (average {Average(_miningSearchMs):0.00} ms, p95 {LiveStats.Percentile95(_miningSearchMs):0.00} ms), {_miningLocks} locks ({_miningLowerLocks} on the 2nd or 3rd candidate), {_miningNoNumber} finds without a number, {_miningReadMs.Count} tracking looks (average {Average(_miningReadMs):0.00} ms, p95 {LiveStats.Percentile95(_miningReadMs):0.00} ms); "),
                string.Create(inv, $"scan panel: {_assayLookMs.Count} looks (average {Average(_assayLookMs):0.00} ms, p95 {LiveStats.Percentile95(_assayLookMs):0.00} ms), {_assayPanels} with a panel, {_assayNumbers} with a sure number, {_assayCounted} numbers counted, {_assayPassedOver} pictures passed over; "),
                string.Create(inv, $"loss crops: mining {_lossMining} (unsure {_lossMiningUnsure}), {_lossOverCap} over the folder cap; "),
                IndexText(index),
                CpuText(seconds * 1000.0));
            _scanMs.Clear();
            _scanChecksMs.Clear();
            _checkEachMs.Clear();
            _checksMost = 0;
            _trackFindMs.Clear();
            _trackRestMs.Clear();
            _follows = _followEligible = 0;
            _miningSearchMs.Clear();
            _miningReadMs.Clear();
            _miningLocks = 0;
            _miningLowerLocks = 0;
            _miningNoNumber = 0;
            _lossMining = _lossMiningUnsure = _lossOverCap = 0;
            _assayLookMs.Clear();
            _assayPanels = _assayNumbers = _assayCounted = _assayPassedOver = 0;
            _scanReadMs.Clear();
            _scanUnavailable = 0;
            _scanPaused = 0;
            _readMs.Clear();
            _trackMs.Clear();
            _captureDelayMs.Clear();
            _plateTicks = _readTicks = _reads = _saturated = _unavailable = 0;
            _pixelReads = _readsSlowed = 0;
            _birthReads = _birthCropsDropped = _birthRefused = _newbornMissed = 0;
            _pixelChecks = _pixelChecksFound = _pixelChecksOwn = _pixelChecksDistanceFailed = _pixelChecksDistanceFailedFound = _pixelChecksDistanceFailedOwn = 0;
            _pixelCheckMs.Clear();
            _pxDistPass = _pxDistFormat = _pxDistMargin = _pxDistNoRead = 0;
            _plateChecks = _plateChecksPassed = _stoppedChecks = _stoppedChecksPassed = _checksSkipped = 0;
            _plateCheckMs.Clear();
            _identityPixelReads = _backReads = _backAgreed = _backWaiting = _backUnconfirmed = 0;
            _labelReads = _rowsAbove = _labelStopped = _labelNamed = _labelHeld = 0;
            _identityPixelMs.Clear();
            _ftSteps = _ftHits = _ftLostSkipped = _takeBacks = _voteRead = _voteShape = 0;
            _ftMs.Clear();
            _pixelFinderMs.Clear();
            _pixelReaderMs.Clear();
            Array.Clear(_skipped);
            Array.Clear(_busyMs);
            _endConfirmedReads = _endConfirmedNoTracking = _endUnconfirmed = _restored = 0;
            _identityReads = _identityDisproved = 0;
            _boundaryEnds = _confirmed = _stopped = 0;
            _markerSum = 0;
            _markerSamples = 0;
            _markerMax = 0;
            _attempts = _found = 0;
            _confirmedAttempts = _confirmedFound = 0;
            Array.Clear(_bandReads);
            Array.Clear(_bandReadNames);
            Array.Clear(_bandTracks);
            Array.Clear(_bandTracksFound);
            Array.Clear(_bandChecks);
            Array.Clear(_bandChecksPassed);
            Array.Clear(_wishMs);
            _gameFrames = 0;
            _trackedFrames = 0;
            _lateFrames = 0;
            _lateWorstMs = 0.0;
            _readbackFull = _readbackFramesGivenUp = _readbackScansSkipped = _readbackScansGivenUp = 0;
            _windowStartMs = nowMs;
            return line;
        }
    }

    private string BandText()
    {
        var inv = CultureInfo.InvariantCulture;
        static double Share(int part, int whole) => whole == 0 ? 0.0 : 100.0 * part / whole;
        var parts = new List<string>(Bands);
        for (var b = 0; b < Bands; b++)
        {
            parts.Add(string.Create(inv,
                $"{PlateBackground.Label((BackgroundBand)b)}: reads {_bandReads[b]} ({Share(_bandReadNames[b], _bandReads[b]):0} % names), tracking {_bandTracks[b]} ({Share(_bandTracksFound[b], _bandTracks[b]):0.0} % found), checks {_bandChecks[b]} ({Share(_bandChecksPassed[b], _bandChecks[b]):0} % passed)"));
        }

        return "plate background: " + string.Join(", ", parts) + "; ";
    }

    private static string IndexText(IndexCounts? counts)
    {
        var inv = CultureInfo.InvariantCulture;
        if (counts is null)
            return string.Empty;
        var latencies = counts.LatenciesMs.ToList();
        return string.Create(inv,
            $"index: updates rejected as older than the stored value: tracking {counts.RejectedBy(PipelineGroup.Tracking)}, stopped {counts.RejectedBy(PipelineGroup.Stopped)}, reads {counts.RejectedBy(PipelineGroup.Reads)}, scan {counts.RejectedBy(PipelineGroup.Scan)}, capture {counts.RejectedBy(PipelineGroup.Capture)}, cache {counts.RejectedBy(PipelineGroup.Cache)}, mining {counts.RejectedBy(PipelineGroup.Mining)}, assay {counts.RejectedBy(PipelineGroup.Assay)}; "
            + $"requests expired unfulfilled: tracking {counts.ExpiredBy(PipelineGroup.Tracking)}, stopped {counts.ExpiredBy(PipelineGroup.Stopped)}, reads {counts.ExpiredBy(PipelineGroup.Reads)}, scan {counts.ExpiredBy(PipelineGroup.Scan)}; "
            + $"frame to published: average {Average(latencies):0.00} ms, p95 {LiveStats.Percentile95(latencies):0.00} ms over {latencies.Count} frames; "
            + $"{BreakdownText(counts.Breakdown)}");
    }

    private static string BreakdownText(FrameBreakdown? parts)
    {
        var inv = CultureInfo.InvariantCulture;
        static string Pair(IReadOnlyList<double> values) =>
            string.Create(CultureInfo.InvariantCulture, $"{(values.Count == 0 ? 0.0 : values.Average()):0.00} / {LiveStats.Percentile95(values):0.00}");
        parts ??= new FrameBreakdown(Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>());
        return string.Create(inv,
            $"breakdown (average / p95): capture handover {Pair(parts.CaptureHandoverMs)} ms, copy regions {Pair(parts.CopyMs)} ms, hand-over to tracking {Pair(parts.TrackingHandOverMs)} ms, tracking work {Pair(parts.WorkMs)} ms, delivery to index {Pair(parts.DeliveryMs)} ms, index apply {Pair(parts.ApplyMs)} ms, render pickup {Pair(parts.RenderPickupMs)} ms; ");
    }

    private string CpuText(double windowMs)
    {
        var inv = CultureInfo.InvariantCulture;
        double Share(PipelineGroup g) => CpuShare(_busyMs[(int)g], windowMs);
        var total = Share(PipelineGroup.Capture) + Share(PipelineGroup.Tracking) + Share(PipelineGroup.Index) + Share(PipelineGroup.Stopped) + Share(PipelineGroup.Reads)
            + Share(PipelineGroup.Scan) + Share(PipelineGroup.Render) + Share(PipelineGroup.Cache) + Share(PipelineGroup.Mining) + Share(PipelineGroup.Assay);
        return string.Create(inv,
            $"CPU: capture {Share(PipelineGroup.Capture):0.0}%, tracking {Share(PipelineGroup.Tracking):0.0}%, index {Share(PipelineGroup.Index):0.0}%, stopped {Share(PipelineGroup.Stopped):0.0}%, reads {Share(PipelineGroup.Reads):0.0}%, cache {Share(PipelineGroup.Cache):0.0}%, scan {Share(PipelineGroup.Scan):0.0}%, render {Share(PipelineGroup.Render):0.0}%, mining {Share(PipelineGroup.Mining):0.0}%, assay {Share(PipelineGroup.Assay):0.0}%, total {total:0.0}% of one core");
    }

    private static double Max(List<double> values) => values.Count == 0 ? 0.0 : values.Max();

    private static double Average(List<double> values) => values.Count == 0 ? 0.0 : values.Average();
}
