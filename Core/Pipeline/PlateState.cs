using Iris.Core.Detection;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public enum PlateStatus
{
    Unconfirmed,
    Unclear,
    Confirmed,
    Stopped,
}

public enum ReadKind
{
    Name,
    Excluded,
    Contact,
    Stop,
    Unclear,
}

public enum ObservationClass
{
    Name,
    Stop,
    Unclear,
}

public readonly record struct ReadRecord(double Ms, long Frame, ReadKind Kind, string? Name, double NameWidth);

public sealed record ReadObservation(
    double Ms,
    long Frame,
    ObservationClass Class,
    string? Name,
    IReadOnlyList<O0Glyph> O0,
    double NameWidth,
    PlateColor? Color,
    PixelRect? NameBox,
    string Reason,
    double LineHeight,
    LabelSign Label = LabelSign.None,
    int Rows = 1);

public sealed class PlateState
{
    private readonly List<ReadRecord> _recent = new();

    public PlateState(int id, double bornMs)
    {
        Id = id;
        BornMs = bornMs;
    }

    public int Id { get; }

    public double BornMs { get; }

    public PlateStatus Status { get; set; } = PlateStatus.Unconfirmed;

    public string? Name { get; set; }

    public bool EverNamed { get; set; }

    public int ReadsTotal { get; set; }

    public int IgnoredReads { get; set; }

    public double LastReadMs { get; set; } = double.NegativeInfinity;

    public O0EvidenceTable Evidence { get; } = new();

    public List<(PixelRect NameRel, PixelRect PlateRel)> Offsets { get; } = new();

    public int NameRows { get; set; }

    public int DisagreeRun { get; set; }

    public bool Disputed { get; set; }

    public double LastVoteMs { get; set; } = double.NegativeInfinity;

    public int LabelReads { get; private set; }

    public bool HeldBack { get; set; }

    private double _countedMs = double.NegativeInfinity;
    private double _labelMs = double.NegativeInfinity;
    private double _aboveMs = double.NegativeInfinity;
    private int _aboveRows;
    private double _signMs = double.NegativeInfinity;

    public void Note(LabelSign sign, double ms, int rows, PipelineSettings settings)
    {
        if (sign == LabelSign.None || ms <= _signMs)
            return;
        _signMs = ms;
        if (sign == LabelSign.Rows)
            _labelMs = ms;
        if (sign == LabelSign.RowAbove)
        {
            (_aboveMs, _aboveRows) = (ms, rows);
            return;
        }

        var since = ms - _countedMs;
        if (since < (sign == LabelSign.Rows ? settings.LabelRowsApartMs : settings.LabelOneRowApartMs))
            return;
        LabelReads = since <= settings.LabelWithinMs ? LabelReads + 1 : 1;
        _countedMs = ms;
    }

    public bool Holds(double ms, int rows, double holdMs) => ms - _labelMs < holdMs || (ms - _aboveMs < holdMs && rows < _aboveRows);

    public PlateState BackToReading(double lastReadMs) => new(Id, BornMs)
    {
        EverNamed = true,
        ReadsTotal = ReadsTotal,
        IgnoredReads = IgnoredReads,
        LastReadMs = lastReadMs,
        LabelReads = LabelReads,
        HeldBack = HeldBack,
        _countedMs = _countedMs,
        _labelMs = _labelMs,
        _aboveMs = _aboveMs,
        _aboveRows = _aboveRows,
        _signMs = _signMs,
    };

    public IReadOnlyList<ReadRecord> Recent => _recent;

    public ReadProgress? SentProgress { get; set; }

    public void Record(ReadRecord record, int keep)
    {
        _recent.Add(record);
        while (_recent.Count > keep)
            _recent.RemoveAt(0);
    }
}
