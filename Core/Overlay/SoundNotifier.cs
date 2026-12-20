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

    public string? Due(double nowMs, bool busy = false)
    {
        if (_pending.Count == 0 || nowMs - _firstPendingMs < BurstWaitMs)
            return null;
        if (nowMs - _firstPendingMs > StaleMs)
        {
            _pending.Clear();
            _firstPendingMs = double.NaN;
            return null;
        }
        var rules = Volatile.Read(ref _rules);
        var candidates = _pending.ToList();
        _pending.Clear();
        _firstPendingMs = double.NaN;
        if (busy || nowMs < _blockedUntilMs)
            return null;
        foreach (var candidate in candidates.OrderBy(c => c.Priority).ThenBy(c => c.AtMs))
        {
            if (_ruleSilentUntil.TryGetValue(candidate.RuleKey, out var until) && nowMs < until)
                continue;
            var length = rules.DurationMs(candidate.Sound);
            if (length is null)
                continue;
            _ruleSilentUntil[candidate.RuleKey] = nowMs + rules.CooldownMs(candidate.RuleKey);
            _blockedUntilMs = nowMs + Math.Max(GapMs, length.Value);
            return candidate.Sound;
        }
        return null;
    }

    private void Add(Candidate candidate, double nowMs)
    {
        if (_pending.Count == 0)
            _firstPendingMs = nowMs;
        _pending.Add(candidate);
    }

    private readonly record struct Candidate(string RuleKey, string Sound, int Priority, double AtMs);

    private sealed record Rule(string Key, string Sound, int Priority);

    private sealed class Rules
    {
        public static readonly Rules None = new(SoundConfig.Defaults, new SocialConfig(), new Dictionary<string, double>());

        private const int KindStep = 100;
        private const int MiningPriority = 1000;

        private readonly Dictionary<(MatchKind, OverlayColor), Rule> _name = new();
        private readonly List<(string Ore, Rule Rule)> _mining = new();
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
                _mining.Add((rule.Ore, new Rule("mining:" + rule.Ore, rule.Sound, MiningPriority)));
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

        public double? DurationMs(string sound) => _durations.TryGetValue(sound, out var ms) ? ms : null;

        public double CooldownMs(string ruleKey) => ruleKey.StartsWith("mining:", StringComparison.Ordinal) ? _miningCooldownMs : _nameCooldownMs;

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
