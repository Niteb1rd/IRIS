using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Iris.Core.Telemetry;

public sealed class TelemetryClient : IDisposable
{
    private const string StreamPath = "/sc.game.telemetry.v1.GameTelemetryService/TelemetryStream";

    private const int StatusOk = 0;
    private const int StatusResourceExhausted = 8;
    private const int StatusUnimplemented = 12;
    private const int StatusUnavailable = 14;
    private const int StatusUnauthenticated = 16;

    private readonly HttpClient _http;

    public TelemetryClient()
        : this(CreateHandler())
    {
    }

    public TelemetryClient(HttpMessageHandler handler) => _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<TelemetryEnd> RunAsync(int port, string passphrase, Action onConnected, Action<TelemetrySnapshot, ReadOnlyMemory<byte>, long> onFrame, CancellationToken cancel)
    {
        long frames = 0;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + StreamPath)
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            };
            request.Headers.TryAddWithoutValidation("authorization", "Bearer " + passphrase);
            request.Headers.TryAddWithoutValidation("te", "trailers");
            request.Headers.TryAddWithoutValidation("grpc-accept-encoding", "identity");
            var body = new ByteArrayContent(new byte[GrpcMessageReader.PrefixBytes]);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            request.Content = body;

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                return new TelemetryEnd(TelemetryEndKind.NotTelemetry, null, "HTTP status " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture), 0);
            if (TryStatus(response.Headers, passphrase, out var early, out var earlyText))
                return FromStatus(early, earlyText, 0);
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is null || !mediaType.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase))
                return new TelemetryEnd(TelemetryEndKind.NotTelemetry, null, "the answer is not gRPC", 0);

            onConnected();
            await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            var reader = new GrpcMessageReader(stream);
            while (true)
            {
                var read = await reader.ReadAsync(cancel).ConfigureAwait(false);
                if (read == GrpcRead.End)
                    break;
                if (read != GrpcRead.Message)
                    return new TelemetryEnd(TelemetryEndKind.Malformed, null, "a frame was " + ReadText(read), frames);

                var started = Stopwatch.GetTimestamp();
                if (!TelemetryDecoder.TryDecode(reader.Message.Span, out var snapshot))
                    return new TelemetryEnd(TelemetryEndKind.Malformed, null, "a frame could not be decoded", frames);
                var ticks = Stopwatch.GetTimestamp() - started;
                frames++;
                onFrame(snapshot, reader.Message, ticks);
            }

            return TryStatus(response.TrailingHeaders, passphrase, out var status, out var text)
                ? FromStatus(status, text, frames)
                : new TelemetryEnd(TelemetryEndKind.Ended, null, "the stream ended without a status", frames);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new TelemetryEnd(TelemetryEndKind.Stopped, null, "stopped", frames);
        }
        catch (OperationCanceledException)
        {
            return new TelemetryEnd(TelemetryEndKind.Unreachable, null, "no connection within the time limit", frames);
        }
        catch (HttpRequestException ex)
        {
            var kind = frames > 0
                ? TelemetryEndKind.Dropped
                : ex.HttpRequestError is HttpRequestError.HttpProtocolError or HttpRequestError.ResponseEnded or HttpRequestError.InvalidResponse or HttpRequestError.VersionNegotiationError
                    ? TelemetryEndKind.NotTelemetry
                    : TelemetryEndKind.Unreachable;
            return new TelemetryEnd(kind, null, ex.HttpRequestError.ToString(), frames);
        }
        catch (IOException)
        {
            return new TelemetryEnd(TelemetryEndKind.Dropped, null, "the connection broke", frames);
        }
    }

    public void Dispose() => _http.Dispose();

    private static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectTimeout = TelemetrySettings.ConnectTimeout,
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionIdleTimeout = TelemetrySettings.IdleConnectionTimeout,
    };

    private static bool TryStatus(HttpHeaders headers, string passphrase, out int status, out string text)
    {
        status = 0;
        text = string.Empty;
        if (!headers.TryGetValues("grpc-status", out var values))
            return false;
        var first = values.FirstOrDefault();
        if (!int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out status))
            status = -1;
        if (headers.TryGetValues("grpc-message", out var messages))
        {
            var raw = messages.FirstOrDefault() ?? string.Empty;
            try
            {
                raw = Uri.UnescapeDataString(raw);
            }
            catch (UriFormatException)
            {
            }
            if (!TelemetryPassphrase.IsIn(TelemetryDecoder.Clean(raw, int.MaxValue), passphrase, int.MaxValue))
                text = TelemetryDecoder.Clean(raw);
        }
        return true;
    }

    private static TelemetryEnd FromStatus(int status, string text, long frames)
    {
        var kind = status switch
        {
            StatusOk => TelemetryEndKind.Ended,
            StatusUnauthenticated => TelemetryEndKind.Unauthenticated,
            StatusResourceExhausted => TelemetryEndKind.Throttled,
            StatusUnavailable => TelemetryEndKind.Unavailable,
            StatusUnimplemented => TelemetryEndKind.NotTelemetry,
            _ => TelemetryEndKind.Refused,
        };
        return new TelemetryEnd(kind, status, text, frames);
    }

    private static string ReadText(GrpcRead read) => read switch
    {
        GrpcRead.Cut => "cut off",
        GrpcRead.Compressed => "compressed",
        GrpcRead.TooLarge => "too large",
        _ => "unreadable",
    };
}
