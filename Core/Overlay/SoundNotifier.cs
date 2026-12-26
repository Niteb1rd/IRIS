using Iris.Core.Config;

namespace Iris.Core.Overlay;

public sealed class SoundNotifier
{
    public const double GapMs = 1000;
    public const double BurstWaitMs = 50;
    public const double ForgetMs = 10_000;
    public const double StaleMs = 500;

    public const double SameSignalMs = 5_000;

    private readonly Dictionary<int, double> _seenMarkers = new();
    private readonly List<Candidate> _pending = new();
    private readonly Dictionary<string, double> _ruleSilentUntil = new(StringComparer.OrdinalIgnoreCase);
    private Rules _rules = Rules.None;
    private double _firstPendingMs = double.NaN;
    private double _blockedUntilMs = double.NegativeInfinity;
    private double _lockMs = double.NaN;
    private double _lockEndedMs = double.NegativeInfinity;
    private string? _lastLabel;
    private double _forgetCheckMs = double.NegativeInfinity;
    private readonly HashSet<string> _oresThisSignal = new(StringComparer.OrdinalIgnoreCase);
    private (double ScanMs, int Quality, double ConfirmedMs)? _readingTaken;

    public void Use(SoundConfig config, SocialConfig list, IReadOnlyDictionary<string, double> durationsMs) =>
        Volatile.Write(ref _rules, new Rules(config, list, durationsMs));

    public void Brackets(IReadOnlyList<BracketItem> brackets, double nowMs)
    {
        var rules = Volatile.Read(ref _rules);
        foreach (var bracket in brackets)
        {
            if (bracket.Underline || bracket.MarkerId == 0 || bracket.Pending && bracket.Kind != MatchKind.PlayerList)
                continue;
            var known = _seenMarkers.ContainsKey(bracket.MarkerId);
            _seenMarkers[bracket.MarkerId] = nowMs;
            if (known || rules.NameRule(bracket.Kind, bracket.Color) is not { } rule)
                continue;
            Add(new Candidate(rule.Key, rule.Sound, rule.Priority, nowMs), nowMs);
        }
        if (_seenMarkers.Count > 0 && nowMs - _forgetCheckMs >= 1000)
        {
            _forgetCheckMs = nowMs;
            foreach (var id in _seenMarkers.Where(kv => nowMs - kv.Value > ForgetMs).Select(kv => kv.Key).ToList())
                _seenMarkers.Remove(id);
        }
    }

    public void Mining(double lockMs, string? label, double nowMs)
    {
        if (double.IsNaN(lockMs))
        {
            if (!double.IsNaN(_lockMs))
                _lockEndedMs = nowMs;
            _lockMs = double.NaN;
            return;
        }
        if (lockMs != _lockMs)
        {
            if (double.IsNaN(_lockMs) && nowMs - _lockEndedMs > SameSignalMs)
                _oresThisSignal.Clear();
            _lockMs = lockMs;
            _lastLabel = null;
        }
        var rules = Volatile.Read(ref _rules);
        if (string.IsNullOrEmpty(label) || label == _lastLabel || !rules.HasMiningRules)
            return;
        _lastLabel = label;
        foreach (var rule in rules.MiningRulesIn(label))
        {
            if (_oresThisSignal.Add(rule.Key))
                Add(new Candidate(rule.Key, rule.Sound, rule.Priority, nowMs), nowMs);
        }
    }

    public void Quality(double scanMs, int quality, double confirmedMs, double nowMs, bool busy = false)
    {
        if (double.IsNaN(scanMs))
            return;
        var reading = (scanMs, quality, confirmedMs);
        var rules = Volatile.Read(ref _rules);
        if (reading == _readingTaken || !rules.HasQualityRules || busy || nowMs < _blockedUntilMs)
            return;
        _readingTaken = reading;
        if (rules.QualityRule(quality) is { } rule)
            Add(new Candidate(rule.Key, rule.Sound, rule.Priority, nowMs, Reading: true), nowMs);
    }

    public string? Due(double nowMs, bool busy = false)
    {
        if (_pending.Count == 0 || nowMs - _firstPendingMs < BurstWaitMs)
            return null;
        var candidates = _pending.OrderBy(c => c.Priority).ThenBy(c => c.AtMs).ToList();
        _pending.Clear();
        var stale = nowMs - _firstPendingMs > StaleMs;
        _firstPendingMs = double.NaN;
        if (stale || busy || nowMs < _blockedUntilMs)
        {
            OfferAgain(candidates, 0);
            return null;
        }
        var rules = Volatile.Read(ref _rules);
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (_ruleSilentUntil.TryGetValue(candidate.RuleKey, out var until) && nowMs < until)
                continue;
            var length = rules.DurationMs(candidate.Sound);
            if (length is null)
                continue;
            _ruleSilentUntil[candidate.RuleKey] = nowMs + rules.CooldownMs(candidate.RuleKey);
            _blockedUntilMs = nowMs + Math.Max(GapMs, length.Value);
            OfferAgain(candidates, i + 1);
            return candidate.Sound;
        }
        return null;
    }

    private void OfferAgain(List<Candidate> dropped, int from)
    {
        for (var i = from; i < dropped.Count; i++)
        {
            if (dropped[i].Reading)
                _readingTaken = null;
        }
    }

    private void Add(Candidate candidate, double nowMs)
    {
        if (_pending.Count == 0)
            _firstPendingMs = nowMs;
        _pending.Add(candidate);
    }

    private readonly record struct Candidate(string RuleKey, string Sound, int Priority, double AtMs, bool Reading = false);

    private sealed record Rule(string Key, string Sound, int Priority);

    private sealed class Rules
    {
        public static readonly Rules None = new(SoundConfig.Defaults, new SocialConfig(), new Dictionary<string, double>());

        private const int KindStep = 100;
        private const int MiningPriority = 1000;
        private const string QualityKey = "quality:";

        private readonly Dictionary<(MatchKind, OverlayColor), Rule> _name = new();
        private readonly List<(string Ore, Rule Rule)> _mining = new();
        private readonly List<(int AtLeast, Rule Rule)> _quality = new();
        private readonly IReadOnlyDictionary<string, double> _durations;
        private readonly double _nameCooldownMs;
        private readonly double _miningCooldownMs;

        public Rules(SoundConfig config, SocialConfig list, IReadOnlyDictionary<string, double> durationsMs)
        {
            _durations = durationsMs;
            _nameCooldownMs = config.NameCooldownSeconds * 1000.0;
            _miningCooldownMs = config.MiningCooldownSeconds * 1000.0;
            var players = list.Players.Select(p => p.Color).Distinct().ToList();
            var orgs = ColorRanks.OrgRanking(list);
            var attributes = ColorRanks.RuleRanking(list).ToList();
            foreach (var rule in config.NameRules)
            {
                var (order, kindIndex) = rule.Kind switch
                {
                    SoundRuleKind.Player => ((IReadOnlyList<OverlayColor>)players, 0),
                    SoundRuleKind.Org => (orgs, 1),
                    _ => (attributes, 2),
                };
                var rank = IndexOf(order, rule.Color);
                var entry = new Rule($"name:{rule.Kind}:{rule.Color}", rule.Sound, kindIndex * KindStep + (rank < 0 ? KindStep - 1 : rank));
                foreach (var kind in Kinds(rule.Kind))
                    _name[(kind, rule.Color)] = entry;
            }
            foreach (var rule in config.MiningRules)
            {
                if (rule.QualityAtLeast is { } atLeast)
                    _quality.Add((atLeast, new Rule(QualityKey + atLeast.ToString(System.Globalization.CultureInfo.InvariantCulture), rule.Sound, MiningPriority)));
                else
                    _mining.Add((rule.Ore, new Rule("mining:" + rule.Ore, rule.Sound, MiningPriority)));
            }
            _quality.Sort((a, b) => b.AtLeast.CompareTo(a.AtLeast));
        }

        public Rule? NameRule(MatchKind kind, OverlayColor color) => _name.GetValueOrDefault((kind, color));

        public bool HasMiningRules => _mining.Count > 0;

        public IEnumerable<Rule> MiningRulesIn(string label)
        {
            foreach (var part in label.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                foreach (var (ore, rule) in _mining)
                {
                    if (part.Equals(ore, StringComparison.OrdinalIgnoreCase) || part.StartsWith(ore + " ", StringComparison.OrdinalIgnoreCase))
                        yield return rule;
                }
            }
        }

        public bool HasQualityRules => _quality.Count > 0;

        public Rule? QualityRule(int quality)
        {
            foreach (var (atLeast, rule) in _quality)
            {
                if (quality >= atLeast)
                    return rule;
            }
            return null;
        }

        public double? DurationMs(string sound) => _durations.TryGetValue(sound, out var ms) ? ms : null;

        public double CooldownMs(string ruleKey) =>
            ruleKey.StartsWith("mining:", StringComparison.Ordinal) || ruleKey.StartsWith(QualityKey, StringComparison.Ordinal) ? _miningCooldownMs : _nameCooldownMs;

        private static IEnumerable<MatchKind> Kinds(SoundRuleKind kind) => kind switch
        {
            SoundRuleKind.Player => [MatchKind.PlayerList],
            SoundRuleKind.Org => [MatchKind.OrgList],
            _ => [MatchKind.OrgAttribute, MatchKind.NoMatch],
        };

        private static int IndexOf(IReadOnlyList<OverlayColor> order, OverlayColor color)
        {
            for (var i = 0; i < order.Count; i++)
            {
                if (order[i] == color)
                    return i;
            }
            return -1;
        }
    }
}
