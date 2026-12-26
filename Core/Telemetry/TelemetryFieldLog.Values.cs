using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Iris.Core.Telemetry;

public sealed partial class TelemetryFieldLog
{
    private sealed class Node(string path, ulong topBit, ulong topHigh)
    {
        public string Path { get; } = path;

        public ulong TopBit { get; } = topBit;

        public ulong TopHigh { get; } = topHigh;

        public SortedDictionary<int, Node>? Children { get; set; }

        public long Frames { get; set; }

        public long Frame { get; set; }

        public int InFrame { get; set; }

        public int MostInFrame { get; set; }

        public int Kinds { get; private set; }

        public bool Said { get; set; }

        public Values? Varints { get; set; }

        public Values? Fixed32s { get; set; }

        public Values? Fixed64s { get; set; }

        public Texts? Texts { get; set; }

        public Blobs? Blobs { get; set; }

        public long Parts { get; set; }

        public long Empty { get; set; }

        public bool Mark(Kind kind)
        {
            var bit = 1 << (int)kind;
            if ((Kinds & bit) != 0)
                return false;
            Kinds |= bit;
            return true;
        }
    }

    private sealed class Values(Kind kind)
    {
        private readonly List<ulong> _seen = new(TelemetrySettings.FieldExamples);
        private bool _more;
        private bool _ranged;
        private ulong _least;
        private ulong _most;
        private ulong _last;

        public long Count { get; private set; }

        public void Add(ulong raw)
        {
            Count++;
            _last = raw;
            if (Ordered(raw))
            {
                if (!_ranged || Compare(raw, _least) < 0)
                    _least = raw;
                if (!_ranged || Compare(raw, _most) > 0)
                    _most = raw;
                _ranged = true;
            }
            if (_seen.Contains(raw))
                return;
            if (_seen.Count < TelemetrySettings.FieldExamples)
                _seen.Add(raw);
            else
                _more = true;
        }

        public string Text()
        {
            if (_more)
                return (_ranged ? Value(kind, _least) + " to " + Value(kind, _most) + ", last " : "many values, last ") + Value(kind, _last);
            var sorted = new List<ulong>(_seen);
            sorted.Sort(Compare);
            return string.Join(", ", sorted.Select(raw => Value(kind, raw)));
        }

        private bool Ordered(ulong raw) => kind switch
        {
            Kind.Fixed32 => !float.IsNaN(BitConverter.UInt32BitsToSingle((uint)raw)),
            Kind.Fixed64 => !double.IsNaN(BitConverter.UInt64BitsToDouble(raw)),
            _ => true,
        };

        private int Compare(ulong a, ulong b) => kind switch
        {
            Kind.Number => unchecked((long)a).CompareTo(unchecked((long)b)),
            Kind.Fixed32 => BitConverter.UInt32BitsToSingle((uint)a).CompareTo(BitConverter.UInt32BitsToSingle((uint)b)),
            _ => BitConverter.UInt64BitsToDouble(a).CompareTo(BitConverter.UInt64BitsToDouble(b)),
        };
    }

    private sealed class Texts
    {
        private readonly List<byte[]> _seen = new();
        private bool _more;
        private bool _control;

        public long Count { get; private set; }

        public void Add(ReadOnlySpan<byte> utf8, bool control)
        {
            Count++;
            _control |= control;
            var kept = utf8[..Math.Min(utf8.Length, TextBytes)];
            foreach (var seen in _seen)
            {
                if (kept.SequenceEqual(seen))
                    return;
            }
            if (_seen.Count < TelemetrySettings.FieldExamples)
                _seen.Add(kept.ToArray());
            else
                _more = true;
        }

        public string Text() =>
            string.Join(", ", _seen.Select(bytes => Quote(bytes))) + (_more ? ", and more" : string.Empty) + (_control ? " (some with control characters)" : string.Empty);
    }

    private sealed class Blobs
    {
        private readonly byte[] _last = new byte[TelemetrySettings.FieldBytesShown];
        private int _lastKept;
        private int _lastLength;
        private int _shortest = int.MaxValue;
        private int _longest;

        public long Count { get; private set; }

        public void Add(ReadOnlySpan<byte> bytes)
        {
            Count++;
            _shortest = Math.Min(_shortest, bytes.Length);
            _longest = Math.Max(_longest, bytes.Length);
            _lastLength = bytes.Length;
            _lastKept = Math.Min(bytes.Length, _last.Length);
            bytes[.._lastKept].CopyTo(_last);
        }

        public string Text() =>
            "of " + (_shortest == _longest ? _longest.ToString(Inv) : _shortest.ToString(Inv) + " to " + _longest.ToString(Inv))
            + ", last " + Convert.ToHexString(_last, 0, _lastKept) + (_lastLength > _lastKept ? "..." : string.Empty);
    }
}
