namespace Iris.Core.Telemetry;

public enum TelemetryEndKind
{
    Stopped,

    Unreachable,

    NotTelemetry,

    Unauthenticated,

    Throttled,

    Unavailable,

    Ended,

    Dropped,

    Malformed,

    Refused,
}

public sealed record TelemetryEnd(TelemetryEndKind Kind, int? GrpcStatus, string Detail, long Frames);
