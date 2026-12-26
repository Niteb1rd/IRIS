using System.Buffers.Binary;

namespace Iris.Core.Telemetry;

public ref struct ProtoReader
{
    public const int WireVarint = 0;
    public const int WireFixed64 = 1;
    public const int WireBytes = 2;
    public const int WireFixed32 = 5;

    private ReadOnlySpan<byte> _rest;

    public ProtoReader(ReadOnlySpan<byte> message)
    {
        _rest = message;
        Field = 0;
        WireType = 0;
        Failed = false;
    }

    public int Field { get; private set; }

    public int WireType { get; private set; }

    public bool Failed { get; private set; }

    public bool Next()
    {
        if (Failed || _rest.IsEmpty)
            return false;
        if (!ReadVarint(out var tag) || tag >> 3 == 0 || tag >> 3 > int.MaxValue)
            return Fail();
        Field = (int)(tag >> 3);
        WireType = (int)(tag & 7);
        return true;
    }

    public bool TryVarint(out ulong value)
    {
        value = 0;
        if (WireType != WireVarint)
            return SkipWrongType();
        return ReadVarint(out value) || Fail();
    }

    public bool TryFloat(out float value)
    {
        value = 0;
        if (WireType != WireFixed32)
            return SkipWrongType();
        if (_rest.Length < 4)
            return Fail();
        value = BinaryPrimitives.ReadSingleLittleEndian(_rest);
        _rest = _rest[4..];
        return true;
    }

    public bool TryFixed32(out uint value)
    {
        value = 0;
        if (WireType != WireFixed32)
            return SkipWrongType();
        if (_rest.Length < 4)
            return Fail();
        value = BinaryPrimitives.ReadUInt32LittleEndian(_rest);
        _rest = _rest[4..];
        return true;
    }

    public bool TryFixed64(out ulong value)
    {
        value = 0;
        if (WireType != WireFixed64)
            return SkipWrongType();
        if (_rest.Length < 8)
            return Fail();
        value = BinaryPrimitives.ReadUInt64LittleEndian(_rest);
        _rest = _rest[8..];
        return true;
    }

    public bool TryBytes(out ReadOnlySpan<byte> value)
    {
        value = default;
        if (WireType != WireBytes)
            return SkipWrongType();
        if (!ReadVarint(out var length) || length > (ulong)_rest.Length)
            return Fail();
        value = _rest[..(int)length];
        _rest = _rest[(int)length..];
        return true;
    }

    public void Skip()
    {
        switch (WireType)
        {
            case WireVarint:
                if (!ReadVarint(out _))
                    Fail();
                break;
            case WireFixed64:
                Advance(8);
                break;
            case WireBytes:
                if (!ReadVarint(out var length) || length > (ulong)_rest.Length)
                    Fail();
                else
                    _rest = _rest[(int)length..];
                break;
            case WireFixed32:
                Advance(4);
                break;
            default:
                Fail();
                break;
        }
    }

    private bool SkipWrongType()
    {
        Skip();
        return false;
    }

    private void Advance(int count)
    {
        if (_rest.Length < count)
            Fail();
        else
            _rest = _rest[count..];
    }

    private bool ReadVarint(out ulong value)
    {
        value = 0;
        for (var i = 0; i < 10; i++)
        {
            if (i >= _rest.Length)
                return false;
            var b = _rest[i];
            value |= (ulong)(b & 0x7F) << (7 * i);
            if ((b & 0x80) == 0)
            {
                _rest = _rest[(i + 1)..];
                return true;
            }
        }
        return false;
    }

    private bool Fail()
    {
        Failed = true;
        _rest = default;
        return false;
    }
}
