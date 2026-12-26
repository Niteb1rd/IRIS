using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Iris.Core.Telemetry;

public static class TelemetryDecoder
{
    private const int ResponseHeader = 1;
    private const int ResponseVehicle = 3;
    private const int ResponseActor = 6;
    private const int ResponseGame = 9;

    private const int HeaderSequence = 1;

    private const int VehicleState = 2;
    private const int VehiclePower = 9;
    private const int VehicleShields = 10;
    private const int VehicleHealth = 11;
    private const int PowerShieldGenerators = 8;
    private const int ShieldsLevel = 1;
    private const int ShieldsFaces = 2;

    private const int ActorState = 2;
    private const int ActorOperatorMode = 5;
    private const int ActorLocation = 6;
    private const int ActorTrackedContract = 7;
    private const int ActorCrimeStat = 8;

    private const int LocationHierarchy = 1;
    private const int LocationJurisdiction = 2;
    private const int LocationArmisticeZone = 3;
    private const int LocationDisplayName = 2;

    private const int ContractRevision = 1;
    private const int ContractDetails = 2;
    private const int DetailsTitle = 2;
    private const int DetailsCurrentObjective = 4;
    private const int DetailsObjectivesCompleted = 5;
    private const int DetailsObjectivesTotal = 6;
    private const int ObjectiveText = 1;

    private const int GameState = 1;
    private const int GameMenuOpen = 2;
    private const int GameMode = 3;
    private const int GameDebug = 5;

    private const int DebugFps = 1;
    private const int DebugFrameTimeMs = 2;
    private const int DebugMainThreadMs = 3;
    private const int DebugRenderThreadMs = 4;
    private const int DebugGpuMs = 5;
    private const int DebugVram = 6;
    private const int DebugNetwork = 7;
    private const int DebugServer = 8;
    private const int DebugUniverseTimeMs = 9;
    private const int DebugShardId = 10;
    private const int DebugShardName = 11;

    private const int VramUsedMb = 1;
    private const int VramBudgetMb = 2;

    private const int NetworkRoundTripMs = 1;
    private const int NetworkPacketLossPercent = 2;

    private const int ServerFps = 1;

    public static bool TryDecode(ReadOnlySpan<byte> message, out TelemetrySnapshot snapshot)
    {
        ulong sequence = 0;
        var hasGame = false;
        var state = GameSessionState.Unknown;
        var menuOpen = false;
        var mode = string.Empty;
        var hasActor = false;
        var actor = new Actor();
        var ship = new Ship();
        TelemetryDebug? debug = null;

        var reader = new ProtoReader(message);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case ResponseHeader:
                    if (reader.TryBytes(out var header) && !ReadHeader(header, out sequence))
                        return Bad(out snapshot);
                    break;
                case ResponseVehicle:
                    if (reader.TryBytes(out var vehicle) && !ReadVehicle(vehicle, ref ship))
                        return Bad(out snapshot);
                    break;
                case ResponseActor:
                    if (reader.TryBytes(out var player))
                    {
                        hasActor = true;
                        if (!ReadActor(player, ref actor))
                            return Bad(out snapshot);
                    }
                    break;
                case ResponseGame:
                    if (reader.TryBytes(out var game))
                    {
                        hasGame = true;
                        if (!ReadGame(game, out state, out menuOpen, out mode, out debug))
                            return Bad(out snapshot);
                    }
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        if (reader.Failed)
            return Bad(out snapshot);

        snapshot = new TelemetrySnapshot
        {
            Sequence = sequence, HasGame = hasGame, State = state, MenuOpen = menuOpen, GameMode = mode, Debug = debug,
            HasActor = hasActor, OperatorMode = actor.Mode, CrimeStat = actor.CrimeStat, Place = actor.Place, Contract = actor.Contract,
            Shields = ship.Shields, ShieldSides = ship.Sides ?? [], ShieldSidesMayHoldMore = ship.SidesMayHoldMore, ShieldsOff = ship.ShieldsOff, Hull = ship.Hull,
        };
        return true;
    }

    public static string Clean(string text) => Clean(text, TelemetrySettings.MaxTextChars);

    public static string Clean(string text, int maxChars)
    {
        var sb = new StringBuilder(Math.Min(text.Length, maxChars));
        foreach (var c in text)
        {
            if (char.IsControl(c) || char.IsSurrogate(c)
                || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                continue;
            if (sb.Length >= maxChars)
                break;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static bool Bad(out TelemetrySnapshot snapshot)
    {
        snapshot = new TelemetrySnapshot();
        return false;
    }

    private static bool ReadHeader(ReadOnlySpan<byte> bytes, out ulong sequence)
    {
        sequence = 0;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            if (reader.Field == HeaderSequence)
            {
                if (reader.TryVarint(out var value))
                    sequence = value;
            }
            else
            {
                reader.Skip();
            }
        }
        return !reader.Failed;
    }

    private struct Ship
    {
        public float? Shields;
        public float[]? Sides;
        public bool SidesMayHoldMore;
        public bool ShieldsOff;
        public float? Hull;
    }

    private static bool ReadVehicle(ReadOnlySpan<byte> bytes, ref Ship ship)
    {
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            if (reader.Field == VehicleState)
            {
                if (reader.TryBytes(out var state) && !ReadVehicleState(state, ref ship))
                    return false;
            }
            else
            {
                reader.Skip();
            }
        }
        return !reader.Failed;
    }

    private static bool ReadVehicleState(ReadOnlySpan<byte> bytes, ref Ship ship)
    {
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case VehiclePower:
                    if (reader.TryBytes(out var power))
                    {
                        if (!ReadTwoVarints(power, PowerShieldGenerators, 0, out var generators, out _))
                            return false;
                        ship.ShieldsOff = generators == 0;
                    }
                    break;
                case VehicleShields:
                    if (reader.TryBytes(out var part) && !ReadShields(part, ref ship))
                        return false;
                    break;
                case VehicleHealth:
                    if (reader.TryFloat(out var health))
                        ship.Hull = Math.Clamp(Finite(health), 0f, 1f);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        return !reader.Failed;
    }

    private static bool ReadShields(ReadOnlySpan<byte> bytes, ref Ship ship)
    {
        var level = 0f;
        var sides = new List<float>(4);
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case ShieldsLevel:
                    if (reader.TryFloat(out var whole))
                        level = Finite(whole);
                    break;
                case ShieldsFaces when reader.WireType == ProtoReader.WireBytes:
                    if (reader.TryBytes(out var run))
                    {
                        if (run.Length % 4 != 0)
                            return false;
                        for (; run.Length > 0 && sides.Count < TelemetrySettings.MaxShieldSides; run = run[4..])
                            sides.Add(Math.Clamp(Finite(BinaryPrimitives.ReadSingleLittleEndian(run)), 0f, TelemetrySettings.MaxShieldSides));
                    }
                    break;
                case ShieldsFaces:
                    if (reader.TryFloat(out var one) && sides.Count < TelemetrySettings.MaxShieldSides)
                        sides.Add(Math.Clamp(Finite(one), 0f, TelemetrySettings.MaxShieldSides));
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        if (reader.Failed)
            return false;
        var shields = Math.Clamp(level, 0f, 1f);
        ship.Shields = shields;
        (ship.Sides, ship.SidesMayHoldMore) = TelemetryShields.Raise(shields, sides.ToArray());
        return true;
    }

    private struct Actor
    {
        public OperatorMode Mode;
        public int CrimeStat;
        public TelemetryPlace? Place;
        public TelemetryContract? Contract;
    }

    private static bool ReadActor(ReadOnlySpan<byte> bytes, ref Actor actor)
    {
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            if (reader.Field == ActorState)
            {
                if (reader.TryBytes(out var state) && !ReadActorState(state, ref actor))
                    return false;
            }
            else
            {
                reader.Skip();
            }
        }
        return !reader.Failed;
    }

    private static bool ReadActorState(ReadOnlySpan<byte> bytes, ref Actor actor)
    {
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case ActorOperatorMode:
                    if (reader.TryVarint(out var raw))
                        actor.Mode = raw is <= 9 or 11 ? (OperatorMode)(int)raw : OperatorMode.Other;
                    break;
                case ActorLocation:
                    if (reader.TryBytes(out var place) && !ReadPlace(place, out actor.Place))
                        return false;
                    break;
                case ActorTrackedContract:
                    if (reader.TryBytes(out var contract) && !ReadContract(contract, out actor.Contract))
                        return false;
                    break;
                case ActorCrimeStat:
                    if (reader.TryVarint(out var stat))
                        actor.CrimeStat = ToInt(stat);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        return !reader.Failed;
    }

    private static bool ReadPlace(ReadOnlySpan<byte> bytes, out TelemetryPlace? place)
    {
        place = null;
        var names = new List<string>();
        string? jurisdiction = null;
        var armistice = false;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case LocationHierarchy:
                    if (reader.TryBytes(out var one))
                    {
                        if (!ReadText(one, LocationDisplayName, TelemetrySettings.MaxTextChars, out var name))
                            return false;
                        if (name.Length > 0 && names.Count < TelemetrySettings.MaxPlaceNames)
                            names.Add(name);
                    }
                    break;
                case LocationJurisdiction:
                    if (reader.TryBytes(out var law))
                    {
                        if (!ReadText(law, LocationDisplayName, TelemetrySettings.MaxTextChars, out var name))
                            return false;
                        jurisdiction = name.Length == 0 ? null : name;
                    }
                    break;
                case LocationArmisticeZone:
                    if (reader.TryVarint(out var zone))
                        armistice = zone != 0;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        if (reader.Failed)
            return false;
        place = new TelemetryPlace(names, jurisdiction, armistice);
        return true;
    }

    private static bool ReadContract(ReadOnlySpan<byte> bytes, out TelemetryContract? contract)
    {
        contract = null;
        uint revision = 0;
        TelemetryContractDetails? details = null;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case ContractRevision:
                    if (reader.TryVarint(out var number))
                        revision = unchecked((uint)number);
                    break;
                case ContractDetails:
                    if (reader.TryBytes(out var part) && !ReadContractDetails(part, out details))
                        return false;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        if (reader.Failed)
            return false;
        contract = new TelemetryContract(revision, details);
        return true;
    }

    private static bool ReadContractDetails(ReadOnlySpan<byte> bytes, out TelemetryContractDetails? details)
    {
        details = null;
        string title = string.Empty, objective = string.Empty;
        int completed = 0, total = 0;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case DetailsTitle:
                    if (reader.TryBytes(out var text))
                        title = Text(text, TelemetrySettings.MaxLongTextChars);
                    break;
                case DetailsCurrentObjective:
                    if (reader.TryBytes(out var current) && !ReadText(current, ObjectiveText, TelemetrySettings.MaxLongTextChars, out objective))
                        return false;
                    break;
                case DetailsObjectivesCompleted:
                    if (reader.TryVarint(out var done))
                        completed = ToInt(done);
                    break;
                case DetailsObjectivesTotal:
                    if (reader.TryVarint(out var all))
                        total = ToInt(all);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        if (reader.Failed)
            return false;
        details = new TelemetryContractDetails(title, objective, completed, total);
        return true;
    }

    private static bool ReadText(ReadOnlySpan<byte> bytes, int field, int maxChars, out string text)
    {
        text = string.Empty;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            if (reader.Field == field)
            {
                if (reader.TryBytes(out var value))
                    text = Text(value, maxChars);
            }
            else
            {
                reader.Skip();
            }
        }
        return !reader.Failed;
    }

    private static bool ReadGame(ReadOnlySpan<byte> bytes, out GameSessionState state, out bool menuOpen, out string mode, out TelemetryDebug? debug)
    {
        state = GameSessionState.Unknown;
        menuOpen = false;
        mode = string.Empty;
        debug = null;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case GameState:
                    if (reader.TryVarint(out var raw))
                        state = raw is >= 1 and <= 3 ? (GameSessionState)(int)raw : GameSessionState.Unknown;
                    break;
                case GameMenuOpen:
                    if (reader.TryVarint(out var open))
                        menuOpen = open != 0;
                    break;
                case GameMode:
                    if (reader.TryBytes(out var text))
                        mode = Text(text);
                    break;
                case GameDebug:
                    if (reader.TryBytes(out var info) && !ReadDebug(info, out debug))
                        return false;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        return !reader.Failed;
    }

    private static bool ReadDebug(ReadOnlySpan<byte> bytes, out TelemetryDebug? debug)
    {
        debug = null;
        float fps = 0, frameTimeMs = 0, mainMs = 0, renderMs = 0;
        float? latencyMs = null, packetLoss = null, serverFps = null, gpuMs = null;
        int? usedMb = null, budgetMb = null;
        string? shard = null, shardId = null;
        long universeMs = 0;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            switch (reader.Field)
            {
                case DebugFps:
                    if (reader.TryFloat(out var f))
                        fps = Finite(f);
                    break;
                case DebugFrameTimeMs:
                    if (reader.TryFloat(out var t))
                        frameTimeMs = Finite(t);
                    break;
                case DebugMainThreadMs:
                    if (reader.TryFloat(out var main))
                        mainMs = Finite(main);
                    break;
                case DebugRenderThreadMs:
                    if (reader.TryFloat(out var render))
                        renderMs = Finite(render);
                    break;
                case DebugGpuMs:
                    if (reader.TryFloat(out var gpu))
                        gpuMs = Finite(gpu);
                    break;
                case DebugUniverseTimeMs:
                    if (reader.TryVarint(out var clock))
                        universeMs = unchecked((long)clock);
                    break;
                case DebugShardId:
                    if (reader.TryBytes(out var id))
                    {
                        var cleaned = Text(id);
                        shardId = cleaned.Length == 0 ? null : cleaned;
                    }
                    break;
                case DebugVram:
                    if (reader.TryBytes(out var vram))
                    {
                        if (!ReadTwoVarints(vram, VramUsedMb, VramBudgetMb, out var used, out var budget))
                            return false;
                        usedMb = ToInt(used);
                        budgetMb = ToInt(budget);
                    }
                    break;
                case DebugNetwork:
                    if (reader.TryBytes(out var network))
                    {
                        if (!ReadTwoFloats(network, NetworkRoundTripMs, NetworkPacketLossPercent, out var roundTrip, out var loss))
                            return false;
                        latencyMs = roundTrip;
                        packetLoss = loss;
                    }
                    break;
                case DebugServer:
                    if (reader.TryBytes(out var server))
                    {
                        if (!ReadTwoFloats(server, ServerFps, 0, out var rate, out _))
                            return false;
                        serverFps = rate;
                    }
                    break;
                case DebugShardName:
                    if (reader.TryBytes(out var name))
                    {
                        var cleaned = Text(name);
                        shard = cleaned.Length == 0 ? null : cleaned;
                    }
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        if (reader.Failed)
            return false;
        debug = new TelemetryDebug
        {
            Fps = fps,
            FrameTimeMs = frameTimeMs,
            LatencyMs = latencyMs,
            PacketLossPercent = packetLoss,
            ServerFps = serverFps,
            VideoMemoryUsedMb = usedMb,
            VideoMemoryBudgetMb = budgetMb,
            ShardName = shard,
            ShardId = shardId,
            MainThreadMs = mainMs,
            RenderThreadMs = renderMs,
            GpuMs = gpuMs,
            UniverseTimeMs = universeMs,
        };
        return true;
    }

    private static bool ReadTwoFloats(ReadOnlySpan<byte> bytes, int firstField, int secondField, out float first, out float second)
    {
        first = 0;
        second = 0;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            if (reader.Field == firstField)
            {
                if (reader.TryFloat(out var value))
                    first = Finite(value);
            }
            else if (reader.Field == secondField)
            {
                if (reader.TryFloat(out var value))
                    second = Finite(value);
            }
            else
            {
                reader.Skip();
            }
        }
        return !reader.Failed;
    }

    private static bool ReadTwoVarints(ReadOnlySpan<byte> bytes, int firstField, int secondField, out ulong first, out ulong second)
    {
        first = 0;
        second = 0;
        var reader = new ProtoReader(bytes);
        while (reader.Next())
        {
            if (reader.Field == firstField)
            {
                if (reader.TryVarint(out var value))
                    first = value;
            }
            else if (reader.Field == secondField)
            {
                if (reader.TryVarint(out var value))
                    second = value;
            }
            else
            {
                reader.Skip();
            }
        }
        return !reader.Failed;
    }

    private static float Finite(float value) => float.IsFinite(value) ? value : 0;

    private static int ToInt(ulong value) => value > int.MaxValue ? int.MaxValue : (int)value;

    private static string Text(ReadOnlySpan<byte> utf8) => Text(utf8, TelemetrySettings.MaxTextChars);

    private static string Text(ReadOnlySpan<byte> utf8, int maxChars)
    {
        var limit = Math.Min(utf8.Length, maxChars * 4);
        return Clean(Encoding.UTF8.GetString(utf8[..limit]), maxChars);
    }
}
