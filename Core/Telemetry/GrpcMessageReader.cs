using System.Buffers.Binary;

namespace Iris.Core.Telemetry;

public enum GrpcRead
{
    Message,

    End,

    Cut,

    Compressed,

    TooLarge,
}

public sealed class GrpcMessageReader
{
    public const int PrefixBytes = 5;

    private readonly Stream _stream;
    private readonly byte[] _prefix = new byte[PrefixBytes];
    private byte[] _buffer = new byte[4096];

    public GrpcMessageReader(Stream stream) => _stream = stream;

    public ReadOnlyMemory<byte> Message { get; private set; }

    public async ValueTask<GrpcRead> ReadAsync(CancellationToken cancel)
    {
        Message = default;
        var got = await _stream.ReadAtLeastAsync(_prefix, PrefixBytes, throwOnEndOfStream: false, cancel).ConfigureAwait(false);
        if (got == 0)
            return GrpcRead.End;
        if (got < PrefixBytes)
            return GrpcRead.Cut;
        if (_prefix[0] != 0)
            return GrpcRead.Compressed;
        var length = BinaryPrimitives.ReadUInt32BigEndian(_prefix.AsSpan(1));
        if (length > TelemetrySettings.MaxMessageBytes)
            return GrpcRead.TooLarge;

        var size = (int)length;
        if (_buffer.Length < size)
            _buffer = new byte[Math.Max(size, _buffer.Length * 2)];
        if (size > 0)
        {
            got = await _stream.ReadAtLeastAsync(_buffer.AsMemory(0, size), size, throwOnEndOfStream: false, cancel).ConfigureAwait(false);
            if (got < size)
                return GrpcRead.Cut;
        }
        Message = _buffer.AsMemory(0, size);
        return GrpcRead.Message;
    }
}
