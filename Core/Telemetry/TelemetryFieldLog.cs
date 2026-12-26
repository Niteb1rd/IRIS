using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Iris.Core.Telemetry;

public sealed partial class TelemetryFieldLog
{
    private const int TextBytes = TelemetrySettings.FieldTextChars * 4;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] None = [];

    private readonly string _passphrase;
    private readonly byte[] _passphraseBytes;
    private readonly Node _root = new(string.Empty, 0, 0);
    private readonly HashSet<string> _partSets = new(StringComparer.Ordinal);
    private List<string>? _lines;
    private long _startedMs;
    private long _frame;
    private long _tableFrame;
    private long _tableMs;
    private int _fields;
    private bool _fieldsLeftOut;
    private ulong _frameParts;
    private ulong _frameHigh;
    private ulong _saidParts;
    private ulong _saidHigh;
    private string _saidText = string.Empty;
    private long _saidMs;
    private bool _partsSaid;

    private enum Kind
    {
        Number,
        Fixed32,
        Fixed64,
        Text,
        Bytes,
        Part,
        Empty,
    }

    public TelemetryFieldLog(string passphrase)
    {
        _passphrase = passphrase;
        _passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
    }

    public long Frames => _frame;

    public bool LeftOut { get; private set; }

    public IReadOnlyList<string> Add(ReadOnlySpan<byte> frame, long nowMs)
    {
        _lines = null;
        if (!IsPart(frame, top: true))
            return None;

        if (_frame == 0)
        {
            _startedMs = nowMs;
            _tableMs = nowMs;
        }
        _frame++;
        _frameParts = 0;
        _frameHigh = 0;
        Walk(frame, _root, 0);
        SayParts(nowMs);
        if (nowMs - _tableMs >= TelemetrySettings.FieldTableEveryMs)
            SayTable(nowMs);
        return Take();
    }

    public IReadOnlyList<string> Finish(long nowMs)
    {
        _lines = null;
        if (_frame > _tableFrame)
            SayTable(nowMs);
        return Take();
    }

    private IReadOnlyList<string> Take()
    {
        var lines = _lines;
        _lines = null;
        if (lines is null)
            return None;
        return lines;
    }

    private void Walk(ReadOnlySpan<byte> part, Node parent, int depth)
    {
        var reader = new ProtoReader(part);
        while (reader.Next())
        {
            var field = reader.Field;
            switch (reader.WireType)
            {
                case ProtoReader.WireVarint:
                    if (reader.TryVarint(out var number))
                        Number(parent, field, Kind.Number, number);
                    break;
                case ProtoReader.WireFixed32:
                    if (reader.TryFixed32(out var four))
                        Number(parent, field, Kind.Fixed32, four);
                    break;
                case ProtoReader.WireFixed64:
                    if (reader.TryFixed64(out var eight))
                        Number(parent, field, Kind.Fixed64, eight);
                    break;
                case ProtoReader.WireBytes:
                    if (reader.TryBytes(out var bytes))
                        Bytes(parent, field, bytes, depth);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
    }

    private void Number(Node parent, int field, Kind kind, ulong raw)
    {
        if (kind != Kind.Number && HoldsPassphrase(raw, kind == Kind.Fixed32 ? 4 : 8))
        {
            LeftOut = true;
            return;
        }
        if (Child(parent, field) is not { } node)
            return;
        Count(node);
        var values = kind switch
        {
            Kind.Number => node.Varints ??= new Values(Kind.Number),
            Kind.Fixed32 => node.Fixed32s ??= new Values(Kind.Fixed32),
            _ => node.Fixed64s ??= new Values(Kind.Fixed64),
        };
        values.Add(raw);
        if (node.Mark(kind))
            SayFirst(node, Word(kind) + " " + Value(kind, raw));
    }

    private void Bytes(Node parent, int field, ReadOnlySpan<byte> bytes, int depth)
    {
        var known = parent.Children is { } children && children.TryGetValue(field, out var found) ? found : null;
        var plain = false;
        var part = false;
        var text = false;
        if (!bytes.IsEmpty && known is not { Blobs: not null })
        {
            plain = IsPlainText(bytes);
            part = depth < TelemetrySettings.FieldMaxDepth && (!plain || known is { Parts: > 0, Texts: null }) && IsPart(bytes, top: false);
            text = !part && (plain || IsTextWithControls(bytes));
        }
        if (!part && HoldsPassphrase(bytes, text, plain))
        {
            LeftOut = true;
            return;
        }

        if ((known ?? Child(parent, field)) is not { } node)
            return;
        Count(node);
        if (bytes.IsEmpty)
        {
            node.Empty++;
            if (node.Mark(Kind.Empty))
                SayFirst(node, "empty");
        }
        else if (part)
        {
            node.Parts++;
            if (node.Mark(Kind.Part))
                SayFirst(node, "part");
            Walk(bytes, node, depth + 1);
        }
        else if (text)
        {
            var texts = node.Texts ??= new Texts();
            texts.Add(bytes, control: !plain);
            if (node.Mark(Kind.Text))
                SayFirst(node, "text " + Quote(bytes) + (plain ? string.Empty : " (with control characters)"));
        }
        else
        {
            var blobs = node.Blobs ??= new Blobs();
            blobs.Add(bytes);
            if (node.Mark(Kind.Bytes))
                SayFirst(node, "bytes " + blobs.Text());
        }
    }

    private Node? Child(Node parent, int field)
    {
        var children = parent.Children ??= new SortedDictionary<int, Node>();
        if (children.TryGetValue(field, out var node))
            return node;
        if (_fields >= TelemetrySettings.FieldMaxFields)
        {
            _fieldsLeftOut = true;
            return null;
        }
        _fields++;
        var top = ReferenceEquals(parent, _root);
        node = new Node(
            top ? field.ToString(Inv) : parent.Path + "." + field.ToString(Inv),
            top && field < 63 ? 1UL << field : 0,
            top && field >= 63 ? Mix((ulong)field) : 0);
        children.Add(field, node);
        return node;
    }

    private static ulong Mix(ulong x)
    {
        unchecked
        {
            x *= 0x9E3779B97F4A7C15UL;
            x ^= x >> 29;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 32;
            return x;
        }
    }

    private void Count(Node node)
    {
        if (node.Frame != _frame)
        {
            node.Frame = _frame;
            node.Frames++;
            node.InFrame = 0;
            _frameParts |= node.TopBit;
            _frameHigh = unchecked(_frameHigh + node.TopHigh);
        }
        node.InFrame++;
        if (node.InFrame > node.MostInFrame)
            node.MostInFrame = node.InFrame;
    }

    private void SayFirst(Node node, string what)
    {
        Say(node.Said ? node.Path + " also: " + what : "new " + node.Path + ": " + what);
        node.Said = true;
    }

    private void SayParts(long nowMs)
    {
        if (_partsSaid && ((_frameParts == _saidParts && _frameHigh == _saidHigh) || nowMs - _saidMs < TelemetrySettings.FieldPartsLineMs))
            return;
        var text = PartsText();
        var first = _partSets.Count < TelemetrySettings.FieldPartSets && _partSets.Add(text);
        if (!first && _partsSaid && nowMs - _saidMs < TelemetrySettings.FieldPartsRepeatMs)
            return;
        Say(_partsSaid ? "top-level parts " + text + " (before: " + _saidText + ")" : "top-level parts " + text);
        _saidParts = _frameParts;
        _saidHigh = _frameHigh;
        _saidText = text;
        _saidMs = nowMs;
        _partsSaid = true;
    }

    private string PartsText()
    {
        var sb = new StringBuilder();
        var shown = 0;
        if (_root.Children is { } children)
        {
            foreach (var (field, node) in children)
            {
                if (node.Frame != _frame)
                    continue;
                if (shown == TelemetrySettings.FieldPartsShown)
                {
                    sb.Append(" and more");
                    break;
                }
                if (sb.Length > 0)
                    sb.Append(' ');
                sb.Append(field.ToString(Inv));
                shown++;
            }
        }
        return sb.Length == 0 ? "none" : sb.ToString();
    }

    private void SayTable(long nowMs)
    {
        _tableMs = nowMs;
        _tableFrame = _frame;
        var seconds = Math.Max(0, (nowMs - _startedMs) / 1000);
        Say("table: " + _fields.ToString(Inv) + " fields in " + _frame.ToString(Inv) + (_frame == 1 ? " frame over " : " frames over ") + seconds.ToString(Inv) + " s"
            + (_fieldsLeftOut ? "; more fields came than the " + TelemetrySettings.FieldMaxFields.ToString(Inv) + " kept" : string.Empty));
        SayRows(_root);
    }

    private void SayRows(Node parent)
    {
        if (parent.Children is not { } children)
            return;
        foreach (var node in children.Values)
        {
            Say(Row(node));
            SayRows(node);
        }
    }

    private static string Row(Node node)
    {
        var sb = new StringBuilder(node.Path);
        sb.Append(": in ").Append(node.Frames.ToString(Inv)).Append(node.Frames == 1 ? " frame" : " frames");
        if (node.MostInFrame > 1)
            sb.Append(", up to ").Append(node.MostInFrame.ToString(Inv)).Append(" a frame");
        var mixed = int.PopCount(node.Kinds) > 1;
        if (node.Varints is { } varints)
            sb.Append("; number ").Append(varints.Text()).Append(Times(varints.Count, mixed));
        if (node.Fixed32s is { } fixed32s)
            sb.Append("; 32-bit ").Append(fixed32s.Text()).Append(Times(fixed32s.Count, mixed));
        if (node.Fixed64s is { } fixed64s)
            sb.Append("; 64-bit ").Append(fixed64s.Text()).Append(Times(fixed64s.Count, mixed));
        if (node.Texts is { } texts)
            sb.Append("; text ").Append(texts.Text()).Append(Times(texts.Count, mixed));
        if (node.Blobs is { } blobs)
            sb.Append("; bytes ").Append(blobs.Text()).Append(Times(blobs.Count, mixed));
        if (node.Parts > 0)
            sb.Append("; part").Append(Times(node.Parts, mixed));
        if (node.Empty > 0)
            sb.Append("; empty").Append(Times(node.Empty, mixed));
        return sb.ToString();
    }

    private static string Times(long count, bool show) => !show ? string.Empty : count == 1 ? " (once)" : " (" + count.ToString(Inv) + " times)";

    private void Say(string line)
    {
        if (TelemetryPassphrase.IsIn(line, _passphrase, TelemetrySettings.FieldTextChars))
        {
            LeftOut = true;
            return;
        }
        (_lines ??= new List<string>()).Add(line);
    }

    private static bool IsPart(ReadOnlySpan<byte> bytes, bool top)
    {
        var reader = new ProtoReader(bytes);
        var fields = 0;
        while (reader.Next())
        {
            if (!top && reader.Field > TelemetrySettings.FieldMaxNumber)
                return false;
            reader.Skip();
            fields++;
        }
        return !reader.Failed && (top || fields > 0);
    }

    private static bool IsPlainText(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (b < 0x20 || b == 0x7F)
                return false;
        }
        return Utf8.IsValid(bytes);
    }

    private static bool IsTextWithControls(ReadOnlySpan<byte> bytes)
    {
        var controls = 0;
        foreach (var b in bytes)
        {
            if ((b < 0x20 && b is not (0x09 or 0x0A or 0x0D)) || b == 0x7F)
                controls++;
        }
        return controls * 2 < bytes.Length && Utf8.IsValid(bytes);
    }

    private static string Word(Kind kind) => kind switch
    {
        Kind.Number => "number",
        Kind.Fixed32 => "32-bit",
        _ => "64-bit",
    };

    private static string Value(Kind kind, ulong raw) => kind switch
    {
        Kind.Number => raw > (ulong)long.MaxValue ? unchecked((long)raw).ToString(Inv) + " (signed)" : raw.ToString(Inv),
        Kind.Fixed32 => Text32((uint)raw),
        _ => Text64(raw),
    };

    private static string Text32(uint bits)
    {
        var value = BitConverter.UInt32BitsToSingle(bits);
        return float.IsFinite(value) && (value == 0 || MathF.Abs(value) >= 1e-30f) ? value.ToString(Inv) : "0x" + bits.ToString("X8", Inv);
    }

    private static string Text64(ulong bits)
    {
        var value = BitConverter.UInt64BitsToDouble(bits);
        return double.IsFinite(value) && (value == 0 || Math.Abs(value) >= 1e-200) ? value.ToString(Inv) : "0x" + bits.ToString("X16", Inv);
    }

    private bool HoldsPassphrase(ReadOnlySpan<byte> bytes, bool text, bool plain)
    {
        if (_passphraseBytes.Length == 0)
            return false;
        if (bytes.IndexOf(_passphraseBytes) >= 0)
            return true;
        return text && !(plain && Ascii.IsValid(bytes)) && TelemetryPassphrase.IsIn(Shown(bytes), _passphrase, TelemetrySettings.FieldTextChars);
    }

    private bool HoldsPassphrase(ulong raw, int size)
    {
        if (_passphraseBytes.Length == 0 || _passphraseBytes.Length > size)
            return false;
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, raw);
        return bytes[..size].IndexOf(_passphraseBytes) >= 0;
    }

    private static string Shown(ReadOnlySpan<byte> utf8)
    {
        var kept = utf8[..Math.Min(utf8.Length, TextBytes)];
        return TelemetryDecoder.Clean(Encoding.UTF8.GetString(kept), TelemetrySettings.FieldTextChars);
    }

    private static string Quote(ReadOnlySpan<byte> utf8) =>
        "\"" + Shown(utf8).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
