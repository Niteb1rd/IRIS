namespace Iris.Core.Telemetry;

public enum TelemetryState
{
    Off,

    NoGame,

    NoProfile,

    NoPassphrase,

    BadPassphrase,

    NoAnswer,

    NotTelemetry,

    Unreadable,

    Connecting,

    NoFrames,

    Receiving,
}

public enum TelemetryMark
{
    Good,
    Bad,
    Open,
}

public readonly record struct TelemetryCheck(TelemetryMark Mark, string Text);

public sealed record TelemetryStatus(TelemetryCheck Telemetry, TelemetryCheck DebugInfo, string Hint, bool Works)
{
    public const string OptionsPlace = "Options > Comms, FOIP, VR & Head Tracking";

    private const string Unknown = "not known yet";

    private const string TurnBothOn = "Turn both on in Star Citizen: " + OptionsPlace + ", at the end of the list. IRIS connects by itself as soon as they are on.";

    public static TelemetryStatus Of(TelemetryState state, bool hasDebug) => state switch
    {
        TelemetryState.Receiving when hasDebug => new(Good("connected"), Good("on"),
            "Choose what to show on the Telemetry page. Its button is now in the left bar.", true),
        TelemetryState.Receiving => new(Good("connected"), Bad("off in the game"),
            "Without it the game sends no FPS, video memory, ping, packet loss, server FPS, shard or in-game time. Turn it on in the same list in the game.", false),
        TelemetryState.NoFrames => new(Good("connected"), Open(Unknown), "The game sends no values at the moment. They come by themselves.", false),
        TelemetryState.NoAnswer or TelemetryState.NoPassphrase => new(Bad("off in the game"), Open(Unknown), TurnBothOn, false),
        TelemetryState.BadPassphrase => new(Bad("its passphrase was refused"), Open(Unknown),
            "The game may have made a new passphrase that it has not saved yet. If this stays, turn Game Telemetry off and on again in Star Citizen: " + OptionsPlace + ".", false),
        TelemetryState.NoProfile => new(Bad("the game's profile could not be read"), Open(Unknown),
            "IRIS takes the passphrase of Game Telemetry from the game's own profile file, and could not open it. It tries again by itself.", false),
        TelemetryState.NotTelemetry => new(Bad("another program answers in its place"), Open(Unknown),
            "Something else on this PC uses the port of the game's telemetry. If you changed the port in the game, set the same one as telemetry_port in Config\\settings.txt.", false),
        TelemetryState.Unreadable => new(Bad("its answer cannot be used"), Open(Unknown),
            "The game may have changed its telemetry with an update. IRIS tries again by itself; if this stays, look for a newer version of IRIS.", false),
        TelemetryState.NoGame => new(Open("Star Citizen is not running"), Open(Unknown),
            "IRIS connects by itself once the game runs, if both options are on in it: " + OptionsPlace + ", at the end of the list.", false),
        _ => new(Open("connecting"), Open(Unknown), "This takes a few seconds.", false),
    };

    private static TelemetryCheck Good(string text) => new(TelemetryMark.Good, text);

    private static TelemetryCheck Bad(string text) => new(TelemetryMark.Bad, text);

    private static TelemetryCheck Open(string text) => new(TelemetryMark.Open, text);
}
