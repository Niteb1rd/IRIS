namespace Iris.Core.Telemetry;

public enum GameSessionState
{
    Unknown = 0,
    FrontEnd = 1,
    Loading = 2,
    InGame = 3,
}

public enum OperatorMode
{
    Other = -1,
    None = 0,
    Inactive = 1,
    Flight = 2,
    Combat = 3,
    Turret = 4,
    Missile = 5,
    Scanning = 6,
    Mining = 7,
    QuantumNavigation = 8,
    Refuel = 9,
    Salvage = 11,
}

public sealed record TelemetrySnapshot
{
    public ulong Sequence { get; init; }

    public bool HasGame { get; init; }

    public GameSessionState State { get; init; }

    public bool MenuOpen { get; init; }

    public string GameMode { get; init; } = string.Empty;

    public bool HasActor { get; init; }

    public OperatorMode OperatorMode { get; init; }

    public int CrimeStat { get; init; }

    public TelemetryPlace? Place { get; init; }

    public TelemetryContract? Contract { get; init; }

    public float? Shields { get; init; }

    public IReadOnlyList<float> ShieldSides { get; init; } = [];

    public bool ShieldSidesMayHoldMore { get; init; }

    public bool ShieldsOff { get; init; }

    public float? Hull { get; init; }

    public TelemetryDebug? Debug { get; init; }
}

public sealed record TelemetryDebug
{
    public float Fps { get; init; }

    public float FrameTimeMs { get; init; }

    public float? LatencyMs { get; init; }

    public float? PacketLossPercent { get; init; }

    public float? ServerFps { get; init; }

    public int? VideoMemoryUsedMb { get; init; }

    public int? VideoMemoryBudgetMb { get; init; }

    public string? ShardName { get; init; }

    public string? ShardId { get; init; }

    public float MainThreadMs { get; init; }

    public float RenderThreadMs { get; init; }

    public float? GpuMs { get; init; }

    public long UniverseTimeMs { get; init; }
}

public sealed record TelemetryPlace(IReadOnlyList<string> Names, string? Jurisdiction, bool Armistice);

public sealed record TelemetryContract(uint Revision, TelemetryContractDetails? Details);

public sealed record TelemetryContractDetails(string Title, string Objective, int Completed, int Total);

public sealed class TelemetryContractMemory
{
    private uint _revision;
    private TelemetryContractDetails? _details;
    private bool _tracked;

    public TelemetrySnapshot Complete(TelemetrySnapshot frame)
    {
        if (frame.Contract is not { } contract)
        {
            _tracked = false;
            return frame;
        }

        if (contract.Details is not null)
            (_revision, _details) = (contract.Revision, contract.Details);
        else if (!_tracked && contract.Revision != _revision)
            _details = null;
        _tracked = true;
        return contract.Details is not null || _details is null ? frame : frame with { Contract = contract with { Details = _details } };
    }

    public void Clear() => (_details, _tracked) = (null, false);
}
