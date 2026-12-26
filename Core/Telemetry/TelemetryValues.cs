using System.Globalization;
using System.Text;

namespace Iris.Core.Telemetry;

public enum TelemetryValue
{
    Fps,
    FpsLimit,
    VideoMemory,
    Latency,
    PacketLoss,
    ServerFps,
    Shard,
    SessionState,
    GameMode,
    GameTime,
    Location,
    Jurisdiction,
    ArmisticeZone,
    CrimeStat,
    Contract,
    Shields,
    Hull,
}

public enum TelemetrySection
{
    Performance,
    Connection,
    Session,
    Place,
    Ship,
}

public enum TelemetryValueKind
{
    Text,
    Bar,
    Contract,
}

public sealed record TelemetryValueInfo(TelemetryValue Value, TelemetrySection Section, string PageName, string ScreenName, string Key, TelemetryValueKind Kind = TelemetryValueKind.Text, string Room = "", string UnitRoom = "");

public readonly record struct TelemetrySides(int Count, int Front = 0, int Back = 0, int Left = 0, int Right = 0, int More = 0)
{
    public const string Letters = "FBLR";

    public int this[int side] => side switch { 0 => Front, 1 => Back, 2 => Left, _ => Right };

    public bool MayHoldMore => More != 0;

    public string Text(int side) => this[side].ToString(CultureInfo.InvariantCulture) + ((More >> side & 1) != 0 ? "+" : "");
}

public readonly record struct TelemetryReading(string Text, string Unit = "", bool Bad = false, double Share = 0, string Detail = "", TelemetrySides Sides = default, bool Off = false)
{
    public static readonly TelemetryReading None = new("—");
}

public static class TelemetryValues
{
    public const int BadServerFps = 10;

    public const int BadPercent = 25;

    public const double LimitShare = 0.7;

    public static readonly IReadOnlyList<TelemetryValueInfo> All =
    [
        new(TelemetryValue.Fps, TelemetrySection.Performance, "FPS", "FPS", "fps", Room: "000"),
        new(TelemetryValue.FpsLimit, TelemetrySection.Performance, "FPS Limited By", "LIMITED BY", "fps_limited_by", Room: "FPS cap", UnitRoom: "00.0 ms"),
        new(TelemetryValue.VideoMemory, TelemetrySection.Performance, "Video Memory", "VIDEO MEMORY", "video_memory", Room: "00.0"),
        new(TelemetryValue.Latency, TelemetrySection.Connection, "Ping", "PING", "ping", Room: "000"),
        new(TelemetryValue.PacketLoss, TelemetrySection.Connection, "Packet Loss", "PACKET LOSS", "packet_loss", Room: "0.0"),
        new(TelemetryValue.ServerFps, TelemetrySection.Connection, "Server FPS", "SERVER FPS", "server_fps", Room: "00"),
        new(TelemetryValue.Shard, TelemetrySection.Connection, "Shard", "SHARD", "shard"),
        new(TelemetryValue.SessionState, TelemetrySection.Session, "Session State", "SESSION", "session_state"),
        new(TelemetryValue.GameMode, TelemetrySection.Session, "Game Mode", "MODE", "game_mode"),
        new(TelemetryValue.GameTime, TelemetrySection.Session, "In-game Time", "IN-GAME TIME", "in_game_time", Room: "00:00"),
        new(TelemetryValue.Location, TelemetrySection.Place, "Location", "LOCATION", "location"),
        new(TelemetryValue.Jurisdiction, TelemetrySection.Place, "Jurisdiction", "JURISDICTION", "jurisdiction"),
        new(TelemetryValue.ArmisticeZone, TelemetrySection.Place, "Armistice Zone", "ARMISTICE ZONE", "armistice_zone", Room: "Yes"),
        new(TelemetryValue.CrimeStat, TelemetrySection.Place, "CrimeStat", "CRIMESTAT", "crimestat", Room: "0"),
        new(TelemetryValue.Contract, TelemetrySection.Place, "Tracked Contract", "CONTRACT", "tracked_contract", TelemetryValueKind.Contract),
        new(TelemetryValue.Shields, TelemetrySection.Ship, "Ship Shields", "SHIELDS", "ship_shields", TelemetryValueKind.Bar, "000"),
        new(TelemetryValue.Hull, TelemetrySection.Ship, "Ship Health", "HEALTH", "ship_health", TelemetryValueKind.Bar, "000"),
    ];

    public static TelemetryValueInfo Of(TelemetryValue value) => All[(int)value];

    public static TelemetryValue? FromKey(string key)
    {
        foreach (var info in All)
        {
            if (string.Equals(info.Key, key, StringComparison.OrdinalIgnoreCase))
                return info.Value;
        }
        return null;
    }

    public static TelemetryReading Read(TelemetryValue value, TelemetrySnapshot? frame)
    {
        if (frame is null)
            return TelemetryReading.None;
        var debug = frame.Debug;
        return value switch
        {
            TelemetryValue.Fps => debug is null ? TelemetryReading.None : new(Whole(debug.Fps)),
            TelemetryValue.FpsLimit => debug is null ? TelemetryReading.None : Limit(debug),
            TelemetryValue.VideoMemory => debug?.VideoMemoryUsedMb is not { } used ? TelemetryReading.None
                : new(Gigabytes(used), debug.VideoMemoryBudgetMb is > 0 and { } budget ? "of " + Gigabytes(budget) + " GB" : "GB"),
            TelemetryValue.Latency => debug?.LatencyMs is > 0 and { } latency ? new(Whole(latency), "ms") : TelemetryReading.None,
            TelemetryValue.PacketLoss => debug?.PacketLossPercent is { } loss ? Loss(loss) : TelemetryReading.None,
            TelemetryValue.ServerFps => debug?.ServerFps is { } server ? new(Whole(server), Bad: Round(server) < BadServerFps) : TelemetryReading.None,
            TelemetryValue.Shard => debug is null ? TelemetryReading.None : Shard(debug.ShardName, debug.ShardId),
            TelemetryValue.SessionState => State(frame),
            TelemetryValue.GameMode => frame.GameMode.Length == 0 ? TelemetryReading.None : new(ModeName(frame.GameMode)),
            TelemetryValue.GameTime => debug is null ? TelemetryReading.None : Clock(debug.UniverseTimeMs),
            TelemetryValue.Location => frame.Place is { Names.Count: > 0 } place ? Location(place.Names) : TelemetryReading.None,
            TelemetryValue.Jurisdiction => frame.Place?.Jurisdiction is { } law ? new(law) : TelemetryReading.None,
            TelemetryValue.ArmisticeZone => frame.Place is { } zone ? new(zone.Armistice ? "Yes" : "No") : TelemetryReading.None,
            TelemetryValue.CrimeStat => frame.HasActor ? new(frame.CrimeStat.ToString(CultureInfo.InvariantCulture), Bad: frame.CrimeStat > 0) : TelemetryReading.None,
            TelemetryValue.Contract => frame.Contract?.Details is { Title.Length: > 0 } contract ? Contract(contract) : TelemetryReading.None,
            TelemetryValue.Shields => Shields(frame),
            TelemetryValue.Hull => Percent(frame.Hull),
            _ => TelemetryReading.None,
        };
    }

    public static TelemetryReading Example(TelemetryValue value) => Read(value, ExampleFrame);

    public static TelemetryReading ReadOrExample(TelemetryValue value, TelemetrySnapshot? frame)
        => Read(value, frame) is var reading && reading == TelemetryReading.None ? Example(value) : reading;

    private static readonly TelemetrySnapshot ExampleFrame = new()
    {
        HasGame = true, State = GameSessionState.InGame, GameMode = "SC_Default", HasActor = true, Shields = 0.82f, ShieldSides = [0.96f, 1f, 0.52f, 0.8f], Hull = 1f,
        Place = new TelemetryPlace(["Stanton System", "microTech", "New Babbage"], "microTech", Armistice: false),
        Contract = new TelemetryContract(1, new TelemetryContractDetails("Cargo run to New Babbage", "Deliver 4 crates to the spaceport", 1, 3)),
        Debug = new TelemetryDebug
        {
            Fps = 87f, FrameTimeMs = 11.5f, MainThreadMs = 9.1f, RenderThreadMs = 2.4f, GpuMs = 11.2f, LatencyMs = 42f, PacketLossPercent = 0f, ServerFps = 18f,
            VideoMemoryUsedMb = 10035, VideoMemoryBudgetMb = 16384, ShardId = "pub_use1b_13459838_070", UniverseTimeMs = 32248673412000,
        },
    };

    public static string PageText(TelemetryValue value, TelemetryReading reading)
    {
        if (reading.Unit.Length == 0)
            return reading.Text;
        return value switch
        {
            TelemetryValue.FpsLimit or TelemetryValue.Shard => reading.Text + ", " + reading.Unit,
            TelemetryValue.Location => reading.Unit + ", " + reading.Text,
            TelemetryValue.GameTime => reading.Unit + " " + reading.Text,
            TelemetryValue.Contract => reading.Unit + " objectives",
            _ => reading.Text + " " + reading.Unit,
        };
    }

    private static TelemetryReading Limit(TelemetryDebug debug)
    {
        var cpu = Math.Max(debug.MainThreadMs, debug.RenderThreadMs);
        var gpu = debug.GpuMs ?? 0f;
        var most = Math.Max(cpu, gpu);
        if (most <= 0f || debug.FrameTimeMs <= 0f)
            return TelemetryReading.None;
        if (most < LimitShare * debug.FrameTimeMs)
            return debug.GpuMs is null ? TelemetryReading.None : new("FPS cap", Tenths(debug.FrameTimeMs) + " ms");
        return new(gpu >= cpu ? "GPU" : "CPU", Tenths(most) + " ms");
    }

    private static TelemetryReading Loss(float percent)
    {
        var text = percent < 0.05f ? "0" : percent < 9.95f ? Tenths(percent) : Whole(percent);
        return new(text, "%", Bad: text != "0");
    }

    private static TelemetryReading State(TelemetrySnapshot frame) => frame.State switch
    {
        _ when !frame.HasGame => TelemetryReading.None,
        GameSessionState.FrontEnd => new("Main menu"),
        GameSessionState.Loading => new("Loading"),
        GameSessionState.InGame => new("In game"),
        _ => TelemetryReading.None,
    };

    private static TelemetryReading Shard(string? name, string? id)
    {
        if (name is not null)
            return new(name);
        if (id is null || id.StartsWith("local", StringComparison.OrdinalIgnoreCase))
            return TelemetryReading.None;
        var parts = id.Split('_');
        return parts.Length == 4 && parts[1].Length > 0 && parts[3].Length > 0 ? new(Region(parts[1]), parts[3]) : new(id);
    }

    private static string Region(string code)
    {
        var letters = new string(code.ToLowerInvariant().TakeWhile(char.IsAsciiLetter).ToArray());
        return letters switch
        {
            "use" => "US East",
            "usw" => "US West",
            "usc" => "US Central",
            "euw" => "EU West",
            "euc" => "EU Central",
            "eun" => "EU North",
            "eus" => "EU South",
            "apse" when code.Contains('2') => "Australia",
            "apse" => "Asia Southeast",
            "ape" => "Asia East",
            "apne" => "Asia Northeast",
            "aps" => "Asia South",
            "sae" => "South America",
            _ => code.ToUpperInvariant(),
        };
    }

    private static string ModeName(string id)
    {
        if (id.Equals("SC_Default", StringComparison.OrdinalIgnoreCase))
            return "Persistent Universe";
        if (id.Equals("SC_Frontend", StringComparison.OrdinalIgnoreCase))
            return "Main menu";
        var rest = id.Length > 3 && id[2] == '_' ? id[3..] : id;
        var text = new StringBuilder(rest.Length + 4);
        for (var i = 0; i < rest.Length; i++)
        {
            var c = rest[i] == '_' ? ' ' : rest[i];
            if (char.IsAsciiLetterUpper(c) && i > 0 && char.IsAsciiLetterLower(rest[i - 1]))
                text.Append(' ');
            text.Append(c);
        }
        var name = text.ToString().Trim();
        return name.Length == 0 ? id : name;
    }

    private static TelemetryReading Clock(long milliseconds)
    {
        if (milliseconds <= 0 || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return TelemetryReading.None;
        var time = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        return new(time.ToString("HH:mm", CultureInfo.InvariantCulture), time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static TelemetryReading Location(IReadOnlyList<string> names)
        => names.Count == 1 ? new(names[0]) : new(names[^1], names[^2]);

    private static TelemetryReading Contract(TelemetryContractDetails contract)
        => new(contract.Title, contract.Total > 0 ? string.Create(CultureInfo.InvariantCulture, $"{contract.Completed} of {contract.Total}") : "", Detail: contract.Objective);

    private static TelemetryReading Shields(TelemetrySnapshot frame)
    {
        if (frame.Shields is not null && frame.ShieldsOff)
            return new("Off", Off: true);
        var whole = Percent(frame.Shields);
        if (frame.Shields is null || frame.ShieldSides is not { Count: 2 or 4 } sides)
            return whole;
        int Of(int side) => side < sides.Count ? Round(sides[side] * 100f) : 0;
        var more = frame.ShieldSidesMayHoldMore ? Enumerable.Range(0, sides.Count).Where(side => sides[side] == 1f).Sum(side => 1 << side) : 0;
        return whole with { Sides = new TelemetrySides(sides.Count, Of(0), Of(1), Of(2), Of(3), more) };
    }

    private static TelemetryReading Percent(float? ratio)
    {
        if (ratio is not { } share)
            return TelemetryReading.None;
        var percent = Round(share * 100f);
        return new(percent.ToString(CultureInfo.InvariantCulture), "%", Bad: percent < BadPercent, Share: percent / 100.0);
    }

    private static int Round(float value) => (int)Math.Round(Math.Clamp(value, 0f, 1_000_000f), MidpointRounding.AwayFromZero);

    private static string Whole(float value) => Round(value).ToString(CultureInfo.InvariantCulture);

    private static string Tenths(float value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Gigabytes(int megabytes) => (megabytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture);
}
